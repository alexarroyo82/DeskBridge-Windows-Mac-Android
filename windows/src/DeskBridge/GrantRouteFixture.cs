using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed partial class HostEngine
{
    internal async Task<PoolGrant> RouteFixtureGrant(HostSession slot)
    {
        var peer = slot.Connection;
        if (os.NativeInput || os.ListenAddress?.Equals(IPAddress.Loopback) != true ||
            Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY") != "1" ||
            peer is null || !IPAddress.IsLoopback(peer.RemoteAddress) || !slot.Available ||
            !slot.FilesCapable || slot.FileGrant != null) throw new InvalidOperationException();
        var store = await Files();
        long epoch = Interlocked.Increment(ref slot.FilesEpoch);
        var grant = PoolGrant.Fixture(settings.Certificate, store,
            () => epoch == Interlocked.Read(ref slot.FilesEpoch) && peer.Connected && SharingLease(), identity:new(slot==Surface?1:2,peer.DiagnosticId,epoch));
        slot.FileGrant = grant;
        return grant;
    }
}

internal static partial class ClipboardPipelineTests
{
    // The Mac's wire contract is exercised over TLS. Native checks and the Swift main loop
    // are modeled here. This peer has no hook, clipboard, Keychain or input injection.
    private sealed class MacRoutePeer : IDisposable
    {
        readonly TcpClient socket = new();
        readonly CancellationTokenSource stop = new();
        readonly string profile = Guid.NewGuid().ToString();
        readonly PeerConnection peer;
        readonly Task reader;
        internal int Display = 41, Active, Moves, Rejected;
        internal MacRoutePeer(Settings config)
        {
            socket.Connect(IPAddress.Loopback,config.MacPort);
            peer = Pump(PeerConnection.Authenticate(socket,false,config.MacPairingCode,null,stop.Token));
            reader = peer.Run(p => {
                switch (p.Kind) {
                    case "hello": peer.SessionToken=p.Session; Hello(); break;
                    case "release": Volatile.Write(ref Active,0); break;
                    case "enter":
                    case "move":
                        if (p.Kind=="enter") Volatile.Write(ref Active,1);
                        if (Volatile.Read(ref Active)==0) break;
                        if (p.Text!=Volatile.Read(ref Display).ToString() || !double.IsFinite(p.X) ||
                            !double.IsFinite(p.Y) || p.X<0 || p.X>1 || p.Y<0 || p.Y>1) {
                            Volatile.Write(ref Active,0);
                            Interlocked.Increment(ref Rejected);
                            peer.Send(new(){Kind="suspend"});
                        } else Interlocked.Increment(ref Moves);
                        break;
                }
                return Task.CompletedTask;
            },stop.Token);
        }
        internal void Hello() => peer.Send(new(){Kind="hello",Code=10,Text="DB2:Mac",Id=profile,FilesVersion=1,
            Displays=[new(Volatile.Read(ref Display).ToString(),"Fixture display",new(0,0,800,600),96,96,true)]});
        internal void AnnounceChange()
        {
            Volatile.Write(ref Active,0); // Client.tick releases input before publishing changed geometry
            Interlocked.Increment(ref Display);
            Hello();
        }
        public void Dispose()
        {
            stop.Cancel();peer.Dispose();socket.Dispose();
            try{reader.GetAwaiter().GetResult();}catch(Exception e) when(e is OperationCanceledException or IOException or ObjectDisposedException or SocketException){}
            stop.Dispose();
        }
    }

    internal static int GrantRouteFixture(string dir,bool expectFixed)
    {
        if(Directory.Exists(dir)||Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")!="1")return 64;
        Directory.CreateDirectory(dir);
        var checks=new List<string>();string? error=null;
        void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);checks.Add(label);}
        void Status(PoolGrant grant){
            using var data=Pump(PoolRemote.Open(IPAddress.Loopback,grant.Port,grant.Code,default,default));
            Check(Pump(data.Call(new("status"),null,default)).Reply.Limit==PoolStore.DefaultLimit,"Authenticated file status succeeds");
        }
        try{
            ApplicationConfiguration.Initialize();
            FlightRecorder.Start(dir,FlightRole.Host);
            Vec pos=new(400,300);
            using var host=new Node("Host",Path.Combine(dir,"host"),false,input:new(){Hooks=false,Cursor=()=>pos,Warp=p=>pos=p,Local=_=>{},Text=_=>{}});
            using var surface=new Node("Client",Path.Combine(dir,"surface"),false);
            SetUpHost(host);
            surface.Config.Host="127.0.0.1";surface.Config.Port=host.Config.Port;surface.Config.PairingCode=host.Config.PairingCode;
            host.Controller.Connect();surface.Controller.Connect();
            var hub=host.Controller.HostForTest;
            PumpUntil(()=>hub.Surface.Available);
            var surfaceConnection=hub.Surface.Connection;
            var sg=Pump(hub.RouteFixtureGrant(hub.Surface));
            void SurfaceStillWorks(){
                Check(hub.Surface.Connection==surfaceConnection && hub.Surface.Available && hub.Surface.FileGrant==sg,
                    "Original Surface desktop and grant survive"); Status(sg);
            }
            using(var mac=new MacRoutePeer(host.Config)){
                PumpUntil(()=>hub.Mac.Available);
                var mg=Pump(hub.RouteFixtureGrant(hub.Mac));
                var router=hub.RouterForTest!;
                void Enter()=>router.PointerMove(new(400,0),new(0,-5));
                Enter();PumpUntil(()=>Volatile.Read(ref mac.Moves)>0);
                Check(router.Remote && router.RemoteTarget==DeviceSlots.Mac,"Mac accepts ordinary entry");
                Status(mg);Status(mg);
                Check(hub.Mac.FileGrant==mg && hub.Mac.Available,"Closing data channel preserves Mac grant");
                mac.Hello();PumpFor(150);
                Check(router.Remote,"Identical HELLO preserves route");
                router.Route(InputSource.Mobile,new(){Kind="button",Code=1,Down=true});
                Check(router.MobileHeld,"Route owns a held mobile button before display refresh");
                mac.AnnounceChange();PumpUntil(()=>hub.Mac.Displays[0].Id=="42");
                Check((!router.Remote)==expectFixed,"Topology refresh routing expectation");
                Check(router.MobileHeld!=expectFixed,"Held route ownership follows topology correction");
                Check(hub.Mac.Available && hub.Mac.FileGrant==mg,"Authenticated refresh preserves identity and grant");
                if(!expectFixed){
                    int moves=mac.Moves;router.PointerMove(pos,new(1,0));PumpFor(150);
                    Check(router.Remote && mac.Active==0 && moves==mac.Moves,"Pre-fix Host owns route while Mac ignores movement");
                    router.ReturnLocal();
                }
                PumpFor(550);Enter();PumpUntil(()=>mac.Active==1);
                Check(router.Remote && mac.Rejected==0,"Fresh entry selects current display");
                router.ReturnLocal();PumpUntil(()=>mac.Active==0);
                Interlocked.Increment(ref mac.Display); // display disappears before updated HELLO can arrive
                PumpFor(550);Enter();PumpUntil(()=>!hub.Mac.Available && mg.Completion.IsCompleted);
                Check(mac.Rejected==1 && !router.Remote && hub.Mac.FileGrant==null,"Rejected entry sends suspend and retires only Mac");
                SurfaceStillWorks();
            }
            PoolGrant eofGrant;
            using(var mac=new MacRoutePeer(host.Config)){
                PumpUntil(()=>hub.Mac.Available);
                Check(hub.Mac.FileGrant==null,"Mac reconnect requires new approval");
                eofGrant=Pump(hub.RouteFixtureGrant(hub.Mac));Status(eofGrant);
            }
            PumpUntil(()=>!hub.Mac.Available && eofGrant.Completion.IsCompleted);
            Check(hub.Mac.FileGrant==null,"Ordinary desktop EOF retires Mac grant");SurfaceStillWorks();
            host.Controller.Disconnect();PumpUntil(()=>sg.Completion.IsCompleted);
            Check(hub.Surface.FileGrant==null,"Full disconnect retires surviving grant");
        }catch(Exception e){error=e.ToString();}
        File.WriteAllText(Path.Combine(dir,"result.json"),JsonSerializer.Serialize(new{checks,error}));
        return error==null?0:1;
    }
}
