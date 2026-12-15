using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;
namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private sealed class Phone(string? identity=null):IDisposable
    {
        internal readonly ConcurrentQueue<Packet> Messages=new();
        private readonly CancellationTokenSource stop=new();
        internal PeerConnection? Connection;
        private long ticket,route;
        internal readonly string Identity=identity??Guid.NewGuid().ToString();
        internal Task Run(int port,string token)=>Task.Run(async()=>{
            try {
                using var tcp=new TcpClient();await tcp.ConnectAsync(IPAddress.Loopback,port,stop.Token);
                using var peer=Connection=await PeerConnection.Authenticate(tcp,false,token,null,stop.Token);
                Task Observe(Packet p){
                    Messages.Enqueue(p);
                    if(p.Kind is "mobile-welcome" or "mobile-status") {
                        Interlocked.Exchange(ref ticket,p.Revision);Interlocked.Exchange(ref route,long.Parse(p.Id!));peer.SessionToken=p.Session;
                        if(p.Kind=="mobile-welcome")peer.Send(new(){Kind="mobile-hello",Session=p.Session,Id=Identity,Revision=p.Revision,Code=1});
                    }
                    return Task.CompletedTask;
                }
                // MobileLink waits for the welcome lease before sending any
                // frames. The generic C# transport starts its ping timer as
                // soon as Run starts, so consume the welcome before starting it.
                var stream=(Stream)typeof(PeerConnection).GetField("stream",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(peer)!;
                using var welcomeDeadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                welcomeDeadline.CancelAfter(TimeSpan.FromSeconds(5));
                var welcome=await Framing.Read(stream,welcomeDeadline.Token,MobileWire.MaxBytes);
                if(welcome.Kind!="mobile-welcome"||!Guid.TryParse(welcome.Session,out _))throw new InvalidDataException("Missing controller welcome lease");
                await Observe(welcome);
                await peer.Run(Observe,stop.Token,p=>{if(p.Kind is not ("mobile-status" or "mobile-ack" or "ping"))throw new InvalidDataException("Controller received unexpected content");},MobileWire.MaxBytes);
            }catch(Exception){} // The tests assert connection state and outcomes.
        });
        internal void Send(Packet p)=>Connection!.Send(p with{Revision=p.Revision>0?p.Revision:Interlocked.Read(ref ticket),Route=Interlocked.Read(ref route)});
        public void Dispose(){stop.Cancel();Connection?.Dispose();}
    }
    internal static int RunMobile(string output)
    {
        ApplicationConfiguration.Initialize();int passed=0,failed=0;List<object> results=[];
        void Check(bool b){if(!b)throw new Exception("Mobile integration assertion failed");}
        void Test(string name,Action body){Console.WriteLine("MOBILE "+name);try{body();passed++;results.Add(new{Name=name,Passed=true});}catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString()});}}
        int Port(){using var l=new TcpListener(IPAddress.Loopback,0);l.Start();return ((IPEndPoint)l.LocalEndpoint).Port;}
        try {
            var directory=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"mobile-fixture-"+Guid.NewGuid().ToString("N"));
            Vec cursor=new(400,300);List<Packet> local=[];List<string> text=[];
            using var host=new Node("Host",directory+"/host",false,input:new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=local.Add,Text=text.Add});
            using var surface=new Node("Client",directory+"/surface",false);
            using var mac=new Node("Client",directory+"/mac",false,DeviceSlots.Mac);
            using var rsa=RSA.Create(2048);using var generated=new CertificateRequest("CN=DeskBridge mobile tests",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
            byte[] pfx=generated.Export(X509ContentType.Pfx);using var cert=PeerConnection.LoadCertificate(pfx);string pin=PeerConnection.Fingerprint(cert);
            host.Config.Certificate=Convert.ToBase64String(pfx);host.Config.PairingCode=Pairing.Create(pin);host.Config.MacPairingCode=Pairing.Create(pin);host.Config.MobilePairingCode=Pairing.Create(pin);
            var ports=new HashSet<int>();while(ports.Count<3)ports.Add(Port());var list=ports.ToArray();host.Config.Port=list[0];host.Config.MacPort=list[1];host.Config.MobilePort=list[2];host.Config.MobileEnabled=true;host.Config.MacMap=new(-800,-600,800,600);
            surface.Config.Host=mac.Config.Host="127.0.0.1";surface.Config.Port=host.Config.Port;surface.Config.PairingCode=host.Config.PairingCode;mac.Config.Port=host.Config.MacPort;mac.Config.PairingCode=host.Config.MacPairingCode;
            var hub=host.Controller.HostForTest;host.Controller.Connect();surface.Controller.Connect();mac.Controller.Connect();PumpUntil(()=>hub.Surface.Available&&hub.Mac.Available);
            using var phone=new Phone();_=phone.Run(host.Config.MobilePort,host.Config.MobilePairingCode);
            Test("Restricted controller coexists with two unchanged desktop protocol sessions",()=>{PumpUntil(()=>hub.MobileConnected);Check(hub.Surface.Available&&hub.Mac.Available&&host.View.Arrangement.Regions.Count()==2);});
            Test("No clipboard/images/collection journal transmitted to phone",()=>{PumpUntil(()=>phone.Messages.Any(p=>p.Kind=="mobile-status"));Check(phone.Messages.All(p=>p.Payload is null&&p.Displays is null&&p.Kind is "mobile-status" or "mobile-welcome"));});
            Test("Phone local Unicode uses isolated input adapter",()=>{phone.Send(new(){Kind="mobile-text",Text="Unicode 日本語😀"});PumpUntil(()=>text.Count==1);Check(local.Count==0&&host.Current().Text is null);});
            Test("Phone enters Surface through shared physical portals",()=>{phone.Send(new(){Kind="mobile-move",X=-900});PumpUntil(()=>hub.RouterForTest!.RemoteTarget==DeviceSlots.Surface);Check(hub.DebugState.Contains("active=Surface"));});
            Test("Legacy remote keyboard receives ordinary key messages",()=>{phone.Send(new(){Kind="mobile-text",Text="Ab!"});PumpUntil(()=>surface.InputEvents.Count(p=>p.Kind=="key")==10&&!surface.InputLedger.PendingRelease);Check(!mac.InputEvents.Any(p=>p.Kind=="key"));});
            Test("Remote unsupported Unicode rejected without clipboard substitution",()=>{int n=surface.InputEvents.Count;phone.Send(new(){Kind="mobile-text",Text="abc😀"});PumpUntil(()=>phone.Messages.Any(p=>p.Kind=="mobile-ack"&&p.Text?.Contains("Unicode")==true));Check(surface.InputEvents.Count==n&&surface.Current().Text is null);});
            Test("Capture uses Surface and one authoritative FIFO reservation",()=>{phone.Send(new(){Kind="mobile-action",Code=1,Id=Guid.NewGuid().ToString()});PumpUntil(()=>hub.Count==1);Check(hub.Snapshot.Entries[0].Device==DeviceSlots.Surface);});
            Test("Phone goes directly Surface to Mac with no desktop selector",()=>{phone.Send(new(){Kind="mobile-move",Y=-900});PumpUntil(()=>hub.RouterForTest!.RemoteTarget==DeviceSlots.Mac);Check(hub.DebugState.Contains("active=Mac"));});
            Test("Duplicate capture command executed once without disconnect",()=>{string id=Guid.NewGuid().ToString();phone.Send(new(){Kind="mobile-action",Code=1,Id=id});phone.Send(new(){Kind="mobile-action",Code=1,Id=id});PumpUntil(()=>hub.Count==2);Check(hub.MobileConnected&&hub.Snapshot.Entries[1].Device==DeviceSlots.Mac);});
            Test("Physical keyboard modifier survives phone drag cancellation",()=>{var router=hub.RouterForTest!;router.Route(InputSource.Physical,new(){Kind="key",Code=162,Down=true});phone.Send(new(){Kind="mobile-key",Code=162,Down=true});phone.Send(new(){Kind="mobile-button",Code=1,Down=true});PumpUntil(()=>router.MobileHeld);phone.Send(new(){Kind="mobile-reset"});PumpUntil(()=>!router.MobileHeld);Check(mac.InputLedger.PendingRelease&&router.RemoteTarget==DeviceSlots.Mac);router.Route(InputSource.Physical,new(){Kind="key",Code=162,Down=false});PumpUntil(()=>!mac.InputLedger.PendingRelease);});
            Test("Phone Paste dispatches existing ordered collection and auto-clears",()=>{var ids=hub.Snapshot.Entries.Select(e=>e.Id).ToList();phone.Send(new(){Kind="mobile-action",Code=2,Id=Guid.NewGuid().ToString()});PumpUntil(()=>hub.Count==0&&!hub.Busy,16000);Check(mac.Pastes.Count==2&&hub.Snapshot.Recovery!.Entries.Select(e=>e.Id).SequenceEqual(ids));});
            Test("Connection termination releases phone holds without returning cursor",()=>{phone.Send(new(){Kind="mobile-key",Code=160,Down=true});phone.Send(new(){Kind="mobile-button",Code=1,Down=true});PumpUntil(()=>hub.RouterForTest!.MobileHeld);phone.Dispose();PumpUntil(()=>!hub.MobileConnected&&!hub.RouterForTest!.MobileHeld&&!mac.InputLedger.PendingRelease);Check(hub.RouterForTest!.RemoteTarget==DeviceSlots.Mac&&hub.Surface.Available&&hub.Mac.Available);});
            Test("Same controller identity reconnects without resetting current Mac",()=>{using var again=new Phone(phone.Identity);_=again.Run(host.Config.MobilePort,host.Config.MobilePairingCode);PumpUntil(()=>hub.MobileConnected);Check(hub.RouterForTest!.RemoteTarget==DeviceSlots.Mac);again.Send(new(){Kind="mobile-reset"});});
            PumpUntil(()=>!hub.MobileConnected);
            Test("Desktop secret cannot authenticate a mobile controller",()=>{using var wrong=new Phone();_=wrong.Run(host.Config.MobilePort,host.Config.PairingCode);long until=Environment.TickCount64+800;while(Environment.TickCount64<until){Application.DoEvents();Thread.Sleep(2);}Check(!hub.MobileConnected&&hub.Surface.Available&&hub.Mac.Available);});
            Test("Controller clipboard capability rejected without affecting desktop peers",()=>{using var invalid=new Phone(phone.Identity);_=invalid.Run(host.Config.MobilePort,host.Config.MobilePairingCode);PumpUntil(()=>hub.MobileConnected);invalid.Send(new(){Kind="clip",Id=Guid.NewGuid().ToString(),Text="forbidden"});PumpUntil(()=>!hub.MobileConnected);Check(hub.Surface.Available&&hub.Mac.Available&&host.Current().Text!="forbidden");});
            Test("Revocation closes only mobile and rotates its secret",()=>{using var connected=new Phone(phone.Identity);_=connected.Run(host.Config.MobilePort,host.Config.MobilePairingCode);PumpUntil(()=>hub.MobileConnected);string old=host.Config.MobilePairingCode;hub.RevokeMobile();Check(!hub.MobileConnected&&old!=host.Config.MobilePairingCode&&hub.Surface.Available&&hub.Mac.Available);});
            host.Controller.Disconnect();surface.Controller.Disconnect();mac.Controller.Disconnect();
        }catch(Exception e){failed++;results.Add(new{Name="Mobile network fixture",Passed=false,Error=e.ToString()});}
        File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=passed,Failed=failed,Scope="Production Host, restricted controller and unchanged Surface/Mac protocol surrogates over loopback TLS. Input/cursor/clipboard/capture/focus use isolated memory adapters. No physical devices, native hooks, desktop clipboard or GUI interaction.",Tests=results},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"Mobile integration: {passed} passed, {failed} failed");return failed==0?0:1;
    }
}
