using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunMobileReliability(string output)
    {
        ApplicationConfiguration.Initialize();int passed=0,failed=0;List<object> results=[];List<object> metrics=[];
        void Check(bool value,string detail="Reliability assertion failed"){if(!value)throw new Exception(detail);}
        void Test(string name,Action body){var clock=Stopwatch.StartNew();try{body();passed++;results.Add(new{Name=name,Passed=true,Milliseconds=clock.ElapsedMilliseconds});Console.WriteLine("PASS "+name);}catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString(),Milliseconds=clock.ElapsedMilliseconds});Console.WriteLine("FAIL "+name+": "+e.Message);}}
        void PumpFor(int ms){long until=Environment.TickCount64+ms;while(Environment.TickCount64<until){Application.DoEvents();Thread.Sleep(2);}}
        int Port(){using var l=new TcpListener(IPAddress.Loopback,0);l.Start();return ((IPEndPoint)l.LocalEndpoint).Port;}
        try {
            string folder=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"reliability-fixture-"+Guid.NewGuid().ToString("N"));
            int uiThread=Environment.CurrentManagedThreadId,starts=0,wrongContext=0;TcpListener? currentListener=null;
            var options=new MobileListenerOptions{Retry=TimeSpan.FromMilliseconds(100),MaxRetry=TimeSpan.FromMilliseconds(500),Start=l=>{
                Interlocked.Increment(ref starts);if(Environment.CurrentManagedThreadId==uiThread||SynchronizationContext.Current is WindowsFormsSynchronizationContext)Interlocked.Increment(ref wrongContext);
                if(starts==1)throw new SocketException((int)SocketError.AddressAlreadyInUse);l.Start(2);Volatile.Write(ref currentListener,l);
            }};
            Vec cursor=new(400,300);List<Packet> local=[];
            using var host=new Node("Host",folder+"/host",false,input:new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=local.Add},mobileNetwork:options);
            using var surface=new Node("Client",folder+"/surface",false);using var mac=new Node("Client",folder+"/mac",false,DeviceSlots.Mac);
            using var rsa=RSA.Create(2048);using var generated=new CertificateRequest("CN=DeskBridge isolated reliability",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
            byte[] pfx=generated.Export(X509ContentType.Pfx);using var cert=PeerConnection.LoadCertificate(pfx);string pin=PeerConnection.Fingerprint(cert);
            host.Config.Certificate=Convert.ToBase64String(pfx);host.Config.PairingCode=Pairing.Create(pin);host.Config.MacPairingCode=Pairing.Create(pin);host.Config.MobilePairingCode=Pairing.Create(pin);host.Config.MobileEnabled=true;
            var ports=new HashSet<int>();while(ports.Count<3)ports.Add(Port());var values=ports.ToArray();host.Config.Port=values[0];host.Config.MacPort=values[1];host.Config.MobilePort=values[2];host.Config.MacMap=new(-800,-600,800,600);
            surface.Config.Host=mac.Config.Host="127.0.0.1";surface.Config.Port=host.Config.Port;surface.Config.PairingCode=host.Config.PairingCode;mac.Config.Port=host.Config.MacPort;mac.Config.PairingCode=host.Config.MacPairingCode;
            var hub=host.Controller.HostForTest;host.Controller.Connect();surface.Controller.Connect();mac.Controller.Connect();PumpUntil(()=>hub.Surface.Available&&hub.Mac.Available);
            string identity=Guid.NewGuid().ToString();
            Phone Connect(){var p=new Phone(identity);_=p.Run(host.Config.MobilePort,host.Config.MobilePairingCode);PumpUntil(()=>hub.MobileConnected&&p.Messages.Any(m=>m.Kind=="mobile-status"));return p;}
            void Released(){PumpUntil(()=>!hub.MobileConnected&&hub.MobileListenerForTest?.Active==0);}
            void Peers(){Check(hub.Surface.Available&&hub.Mac.Available,"A desktop session was lost");}

            Test("Listener bind error recovers without settings change or Host restart",()=>{using var p=Connect();Check(starts>=2&&wrongContext==0);Peers();});Released();
            Test("Repeated authenticated reconnect keeps same controller identity",()=>{for(int i=0;i<20;i++){using(var p=Connect()){p.Send(new(){Kind="mobile-reset"});Peers();}Released();PumpFor(160);}Check(host.Config.MobileIdentity==identity);});
            Test("Accept socket error recovers automatically without disturbing desktop peers",()=>{var old=Volatile.Read(ref currentListener)!;old.Stop();PumpUntil(()=>Volatile.Read(ref currentListener)!=old);using var p=Connect();Peers();});Released();
            Test("Incomplete TLS expires while desktop traffic and UI remain responsive",()=>{
                using var p=Connect();using var raw=new TcpClient();raw.Connect(IPAddress.Loopback,host.Config.MobilePort);PumpUntil(()=>hub.MobileListenerForTest!.Active==2);
                var clock=Stopwatch.StartNew();host.View.BeginInvoke(()=>{clock.Stop();});PumpUntil(()=>!clock.IsRunning);Check(clock.ElapsedMilliseconds<500);
                PumpUntil(()=>hub.MobileListenerForTest!.Active==1,7000);Peers();Check(hub.MobileConnected);
            });Released();
            Test("Wrong secret is rejected and admission returns to zero",()=>{
                for(int i=0;i<3;i++){using var wrong=new Phone(identity);var task=wrong.Run(host.Config.MobilePort,host.Config.PairingCode);PumpUntil(()=>task.IsCompleted);Released();Peers();PumpFor(200);}
            });
            Test("Wrong authorized identity cannot replace existing pairing",()=>{using var wrong=new Phone();var task=wrong.Run(host.Config.MobilePort,host.Config.MobilePairingCode);PumpUntil(()=>task.IsCompleted);Released();Check(host.Config.MobileIdentity==identity);Peers();});
            Test("Duplicate live session is rejected without evicting active controller",()=>{using var first=Connect();using var duplicate=new Phone(identity);var task=duplicate.Run(host.Config.MobilePort,host.Config.MobilePairingCode);PumpUntil(()=>task.IsCompleted);Check(hub.MobileConnected&&first.Connection!.Connected);Peers();});Released();
            Test("Force-stop equivalent during input releases only mobile-owned state",()=>{
                using(var p=Connect()){var router=hub.RouterForTest!;router.Route(InputSource.Physical,new(){Kind="key",Code=162,Down=true});p.Send(new(){Kind="mobile-key",Code=162,Down=true});p.Send(new(){Kind="mobile-button",Code=1,Down=true});PumpUntil(()=>router.MobileHeld);}
                Released();Check(!hub.RouterForTest!.MobileHeld);Check(!local.Any(p=>p.Kind=="key"&&p.Code==162&&!p.Down));hub.RouterForTest.Route(InputSource.Physical,new(){Kind="key",Code=162,Down=false});Peers();
            });
            Test("Idle authenticated connection survives repeated heartbeat windows",()=>{using var p=Connect();PumpFor(6000);Check(hub.MobileConnected);Peers();});Released();
            Test("Stale freshness ticket disconnects and next session reconnects",()=>{using(var p=Connect()){p.Send(new(){Kind="mobile-move",Revision=long.MaxValue,X=1});PumpUntil(()=>!hub.MobileConnected);}Released();using var good=Connect();Peers();});Released();
            Test("Disconnection does not return cursor from Mac to Desktop",()=>{using(var p=Connect()){p.Send(new(){Kind="mobile-move",X=-900});PumpUntil(()=>hub.RouterForTest!.RemoteTarget==DeviceSlots.Surface);p.Send(new(){Kind="mobile-move",Y=-900});PumpUntil(()=>hub.RouterForTest!.RemoteTarget==DeviceSlots.Mac);}Released();Check(hub.RouterForTest!.RemoteTarget==DeviceSlots.Mac&&hub.DebugState.Contains("active=Mac"));Peers();});
            Test("Private UI stall expires network session without waiting for UI cleanup",()=>{
                using var p=Connect();var listener=hub.MobileListenerForTest!;PumpFor(100);
                Thread.Sleep(2400); // ONLY this detached test-process message pump.
                Check(listener.Active==0,"Network admission waited on the blocked UI");
                PumpFor(300);Released();PumpUntil(()=>hub.Surface.Available&&hub.Mac.Available,10000);using var again=Connect();Peers();
            });Released();
            Test("Reconnect attempts during stalled private UI cannot grow its mobile queue",()=>{
                var worker=hub.MobileListenerForTest!;
                var storm=Task.Run(async()=>{for(int i=0;i<10;i++){using var p=new Phone(identity);var attempt=p.Run(host.Config.MobilePort,host.Config.MobilePairingCode);await Task.WhenAny(attempt,Task.Delay(350));p.Dispose();await attempt.WaitAsync(TimeSpan.FromSeconds(7));}});
                Thread.Sleep(3500);Check(hub.MobilePendingUiForTest<=5&&worker.Active<=2);metrics.Add(new{Name="StalledUiQueue",Pending=hub.MobilePendingUiForTest,Active=worker.Active,Limit=5});
                PumpUntil(()=>storm.IsCompleted);Released();PumpUntil(()=>hub.Surface.Available&&hub.Mac.Available,10000);Peers();
            });
            Test("Rapid TCP attempts remain bounded and listener stays usable",()=>{
                using var process=Process.GetCurrentProcess();int handles=process.HandleCount,threads=process.Threads.Count;
                var clients=Enumerable.Range(0,32).Select(_=>new TcpClient()).ToArray();
                var attempts=Task.Run(async()=>{foreach(var c in clients)try{await c.ConnectAsync(IPAddress.Loopback,host.Config.MobilePort);}catch(SocketException){}});
                try{PumpUntil(()=>attempts.IsCompleted);PumpFor(300);Check(hub.MobileListenerForTest!.Active<=2&&hub.MobileListenerForTest.Peak<=2);Peers();}
                finally{foreach(var c in clients)c.Dispose();}
                Released();PumpFor(1100);using(var p=Connect())Peers();Released();process.Refresh();Check(process.HandleCount-handles<48,"Unexpected bounded-test handle growth");Check(process.Threads.Count-threads<24,"Unexpected thread growth");
                metrics.Add(new{Name="Rapid32Connections",BeforeHandles=handles,AfterHandles=process.HandleCount,BeforeThreads=threads,AfterThreads=process.Threads.Count,PeakAdmission=hub.MobileListenerForTest!.Peak,FinalAdmission=hub.MobileListenerForTest.Active});
            });
            Test("Disabling and re-enabling mobile leaves desktop sessions intact",()=>{using(var p=Connect()){host.Config.MobileEnabled=false;hub.Preferences();PumpUntil(()=>!hub.MobileConnected);Peers();}host.Config.MobileEnabled=true;hub.Preferences();using var again=Connect();Peers();});Released();
            Test("Independent listener retries certificate failure off the UI",()=>{
                int tries=0;using var stop=new CancellationTokenSource();
                using var listener=new MobileListener(Port(),host.Config.MobilePairingCode,()=>{if(Interlocked.Increment(ref tries)==1)throw new CryptographicException("synthetic");return PeerConnection.LoadCertificate(pfx);},IPAddress.Loopback,new(){Retry=TimeSpan.FromMilliseconds(100)},(_,_)=>Task.CompletedTask,(_,_,_)=>{},stop.Token);
                PumpUntil(()=>tries>=2);listener.Dispose();PumpUntil(()=>listener.Completion.IsCompleted);Check(listener.Active==0);
            });
            Test("Simulated overnight ticket expires and a fresh session admission works",()=>{long now=100;var old=new MobileAdmission(()=>now);long ticket=old.Issue();now+=(long)TimeSpan.FromHours(14).TotalMilliseconds;Check(!old.Fresh(ticket));var fresh=new MobileAdmission(()=>now);Check(fresh.Accept(new(){Kind="mobile-move",Sequence=1,Revision=fresh.Issue()}));});
            Test("Diagnostic writer is bounded and never records exception text",()=>{
                string path=folder+"/safe-log.jsonl";using var log=new MobileDiagnostics(path);
                for(int i=0;i<1000;i++)log.Record(MobileEvent.AuthenticationFailed,new IOException("DO-NOT-LOG-pairing-keystroke-clipboard"));
                log.Dispose();PumpUntil(()=>log.Completion.IsCompleted);string text=File.ReadAllText(path);Check(!text.Contains("DO-NOT-LOG")&&!text.Contains("pairing-keystroke"));Check(text.Contains("AuthenticationFailed")&&text.Contains("IOException"));
            });
            Test("Connection report exports only allowlisted mobile metadata",()=>{string path=folder+"/report.json";File.WriteAllText(folder+"/mobile-connections.jsonl","{\"Utc\":\"2026-11-18T12:00:00Z\",\"Event\":\"IdentityRejected\",\"NativeCode\":10013,\"Secret\":\"DO-NOT-EXPORT\"}\n");DiagnosticReport.Create(folder,path);string text=File.ReadAllText(path);Check(text.Contains("IdentityRejected")&&text.Contains("10013")&&!text.Contains("DO-NOT-EXPORT")&&!text.Contains("Secret"));});
            Test("Full mobile send queue requests close without blocking input thread",()=>{
                using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;
                var server=Task.Run(async()=>{var tcp=await listener.AcceptTcpClientAsync();return await PeerConnection.Authenticate(tcp,true,host.Config.MobilePairingCode,cert,default);});
                var client=Task.Run(async()=>{var tcp=new TcpClient();await tcp.ConnectAsync(IPAddress.Loopback,port);return await PeerConnection.Authenticate(tcp,false,host.Config.MobilePairingCode,null,default);});
                PumpUntil(()=>server.IsCompleted&&client.IsCompleted);using var peer=server.GetAwaiter().GetResult();using var phone=client.GetAwaiter().GetResult();var session=new MobileControllerSession(peer);
                var clock=Stopwatch.StartNew();for(int i=0;i<2049;i++)session.Send(new(){Kind="ping"});clock.Stop();Check(session.Retired&&clock.ElapsedMilliseconds<500);PumpUntil(()=>!peer.Connected);
            });
            host.Controller.Disconnect();surface.Controller.Disconnect();mac.Controller.Disconnect();
        }catch(Exception e){failed++;results.Add(new{Name="Reliability fixture",Passed=false,Error=e.ToString()});}
        File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=passed,Failed=failed,Scope="Isolated production Host, loopback-only TLS, detached WinForms message pump, disposable configuration, Surface/Mac protocol surrogates, memory input/clipboard/capture. No active applications, real hooks, physical devices or production settings.",Tests=results,Metrics=metrics},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }
}
