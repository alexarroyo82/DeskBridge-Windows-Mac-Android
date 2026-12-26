using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunHostMonitorRoutes(string output)
    {
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(output);
        var results=new List<object>();
        int failed=0;
        int caseIndex=0;
        int? selected=int.TryParse(Environment.GetEnvironmentVariable("DESKBRIDGE_MONITOR_CASE"),out int value)?value:null;
        var primary=new DisplayInfo("host-primary","Fixture primary",new(0,0,2560,1440),120,120,true);
        var right=new DisplayInfo("host-secondary","Fixture portrait",new(2560,-480,1080,1920),144,144,false);
        var above=right with {Bounds=new(0,-1920,1080,1920)};
        var separated=right with {Bounds=new(-1480,0,1080,1920)};
        var tablet=new DisplayInfo("surface","Fixture Surface",new(0,0,2880,1920),192,192,true);
        void Test(string name,DisplayInfo second,double surfaceY,Action<MonitorRouteScenario> test,Box? secondPlacement=null,
            DisplayInfo? first=null)
        {
            int index=++caseIndex;
            if(selected is not null&&selected!=index)return;
            try {
                using var fixture=new MonitorRouteScenario(Path.Combine(output,"case-"+index),
                    first??primary,second,tablet,surfaceY,secondPlacement);
                test(fixture);
                fixture.VerifyPeers();
                results.Add(new{Name=name,Passed=true});
                Console.WriteLine("PASS "+name);
            } catch(Exception e) {
                failed++;
                results.Add(new{Name=name,Passed=false,Error=e.ToString()});
                Console.WriteLine("FAIL "+name+": "+e.Message);
            } finally{debug=null;}
        }
        Test("Custom virtual Host and Surface scales keep physical entry, return and local ownership",right,100,s=>{
            s.ResizeForTest();
            s.LocalMoves(new(2800,420),new(2559,420),new(2,420));
            s.Enter(new(0,420),primary);
            s.ReleaseFromSurface(20,0,primary);
            s.CheckHeight();
        });
        Test("Portrait right → primary → Surface → primary → portrait right",right,100,s=>{
            s.LocalMoves(new(2800,420),new(2559,420),new(2,420));
            s.Enter(new(0,420),primary);
            s.ReleaseFromSurface(20,0,primary);
            s.LocalMoves(new(2000,420),new(2560,420),new(2800,420));
        });
        Test("Negative portrait → primary → Surface → negative portrait and back",above,-820,s=>{
            s.LocalMoves(new(410,-420),new(410,0),new(2,70));
            s.Enter(new(0,70),primary);
            s.ReleaseFromSurface(20,-400,above);
            s.WaitForReturnCooldown();
            s.LocalMoves(new(100,-330),new(2,-330));
            s.Enter(new(0,-330),above);
            s.ReleaseFromSurface(20,500,primary);
        });
        Test("Expired or retired motion at the seam cannot route or retire peers",right,100,s=>{
            long local=s.Route;
            s.LocalMoves(new(2800,420),new(2560,420));
            s.Move(new(-9,420),age:280);
            s.Move(new(-9,420));
            s.VerifyLocal(local);
            s.LocalMoves(new(20,420),new(2,420));
            s.Enter(new(0,420),primary);
            int receiverMoves=s.ReceiverMoves;
            s.Move(new(180,700),route:local);
            PumpFor(60);
            Expect(s.ReceiverMoves==receiverMoves,"Retired local motion reached Surface.");
            s.ReleaseFromSurface(20,0,primary);
        });
        Test("An unrelated local monitor cannot enter another monitor's left portal",separated,100,s=>{
            s.LocalMoves(new(-800,420),new(-810,420));
            s.LocalMoves(new(20,420),new(2,420));
            s.Enter(new(0,420),primary);
            s.ReleaseFromSurface(20,0,primary);
        },secondPlacement:right.Bounds);
        Test("Topology refresh replaces the router's physical monitor bounds",right,100,s=>{
            s.ChangeSecondDisplay(above);
            Expect(s.Router.LocalDisplays.Any(d=>d.Id==above.Id&&d.Bounds==above.Bounds),
                "The arrangement refreshed while the router retained old physical bounds.");
            s.LocalMoves(new(410,-120),new(410,0),new(430,100));
        });
        Test("Surface display change releases the old route without replacing authenticated peers",right,100,s=>{
            s.LocalMoves(new(2800,420),new(2559,420),new(2,420));
            s.Enter(new(0,420),primary);
            s.ChangeSurfaceDisplay(tablet with {Bounds=new(0,0,3072,1920),DpiX=168,DpiY=168});
            s.WaitForReturnCooldown();
            s.LocalMoves(new(20,420),new(2,420));
            s.Enter(new(0,420),primary);
            s.ReleaseFromSurface(20,0,primary);
        });
        var ownerPrimary=primary with {Bounds=new(0,0,1920,1080),DpiX=96,DpiY=96};
        var ownerPortrait=right with {Bounds=new(1920,0,1080,1920),DpiX=120,DpiY=120};
        Test("Owner Host bounds: portrait → primary → Surface on an edge-skipping sample",ownerPortrait,100,s=>{
            s.EnterBurst(ownerPrimary,new(2300,440),new(1920,440),new(1919,440),new(9,440),new(-12,440));
            s.ReleaseFromSurface(20,0,ownerPrimary);
            s.LocalMoves(new(1919,440),new(1920,440),new(2300,440));
        },first:ownerPrimary);
        Test("Owner Host bounds: ordinary clamped Surface edge and stable receiver",ownerPortrait,100,s=>{
            s.LocalMoves(new(2300,440),new(1919,440),new(9,440));
            s.Enter(new(0,440),ownerPrimary);
            s.CheckSteadySurface();
            s.ReleaseFromSurface(20,0,ownerPrimary);
        },first:ownerPrimary);
        Test("An off-screen sample from a foreign physical monitor cannot enter the Surface portal",separated,100,s=>{
            s.LocalMoves(new(-800,420),new(-1485,420));
            s.LocalMoves(new(20,420),new(8,420));
            s.Enter(new(-9,420),primary);
            s.ReleaseFromSurface(20,0,primary);
        },secondPlacement:right.Bounds);
        Test("A diagonal sample outside the monitor uses the actual crossed edge span",ownerPortrait,400,s=>{
            s.LocalMoves(new(20,349),new(10,350),new(-10,430));
            s.LocalMoves(new(20,460),new(10,460));
            s.Enter(new(-10,460),ownerPrimary);
            s.ReleaseFromSurface(20,0,ownerPrimary);
        },first:ownerPrimary);
        Test("A fast sample landing on a physical neighbor stays local",separated,100,s=>{
            s.LocalMoves(new(15,440),new(-405,440),new(-800,440));
            s.LocalMoves(new(20,440),new(8,440));
            s.Enter(new(0,440),primary);
            s.ReleaseFromSurface(20,0,primary);
        },secondPlacement:right.Bounds);
        Test("Owner Host bounds: above-edge sample enters Mac and returns locally",ownerPortrait,100,s=>{
            s.LocalMoves(new(2300,440),new(1919,440),new(1550,9));
            s.EnterAndReturnFromMac(ownerPrimary,new(1550,-12));
        },first:ownerPrimary);
        File.WriteAllText(Path.Combine(output,"host-monitor-routes.json"),JsonSerializer.Serialize(new{
            Passed=results.Count-failed,Failed=failed,Results=results},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0&&results.Count>0?0:1;
    }

    private sealed class MonitorRouteScenario : IDisposable
    {
        private readonly Node host,client;
        private readonly StrictMac mac;
        private readonly HostEngine hub;
        private readonly RecoverySession broker;
        private readonly PeerConnection surface,apple;
        private readonly DisplayInfo primary;
        private readonly ConcurrentQueue<string> macRoutes=new();
        private List<DisplayInfo> displays;
        private List<DisplayInfo> surfaceDisplays;
        private Vec cursor;
        internal InputCapture Router=>hub.RouterForTest!;
        private RecoveryChannel Channel=>broker.Channel;
        internal long Route=>Channel[RecoveryField.Route];
        internal int ReceiverMoves=>client.InputEvents.Count(p=>p.Kind=="move");

        internal MonitorRouteScenario(string root,DisplayInfo primary,DisplayInfo secondary,DisplayInfo tablet,double surfaceY,Box? secondPlacement)
        {
            this.primary=primary;
            displays=[primary,secondary];surfaceDisplays=[tablet];cursor=new(800,400);
            double surfaceWidth=tablet.Bounds.Width*primary.DpiX/tablet.DpiX;
            var macDisplay=LabDisplays[0];
            double macScale=primary.DpiX/macDisplay.DpiX;
            var settings=new Settings {TopologySignature=Controller.Signature(displays),
                Placements=[new(primary.Id,primary.Bounds),new(secondary.Id,secondPlacement??secondary.Bounds)],
                RemoteMap=new(-surfaceWidth,surfaceY,surfaceWidth,1200),
                MacMap=new(1320,-macDisplay.Bounds.Height*macScale,macDisplay.Bounds.Width*macScale,macDisplay.Bounds.Height*macScale)};
            // Mint the disposable certificate before the Host starts its
            // recovery lease. Certificate creation is not part of routing.
            SetUpHost(settings);
            client=new("Client",Path.Combine(root,"surface"),false,fixtureDisplays:[tablet],displaySource:()=>surfaceDisplays);
            client.Config.Host="127.0.0.1";client.Config.Port=settings.Port;client.Config.PairingCode=settings.PairingCode;
            host=new("Host",Path.Combine(root,"host"),false,recovery:true,configured:settings,
                input:new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=_=>{}},
                displaySource:()=>displays);
            host.Controller.Connect();client.Controller.Connect();
            hub=host.Controller.HostForTest;
            var waitingHub=hub;
            debug=()=>$"Surface attach, available={waitingHub.Surface.Available}, recovery={waitingHub.RecoveryForTest?.Channel.Stop}, {waitingHub.DebugState}";
            PumpUntil(()=>hub.Surface.Available&&hub.RecoveryForTest?.Operational==true||
                hub.RecoveryForTest?.Channel.Stop is not (RecoveryStop.None or null));
            Expect(hub.RecoveryForTest?.Channel.Stop==RecoveryStop.None,"Sharing stopped during fixture setup: "+hub.RecoveryForTest?.Channel.Stop);
            broker=hub.RecoveryForTest!;surface=hub.Surface.Connection!;
            mac=new(host,p=>{if(p.Kind is "enter" or "release")macRoutes.Enqueue(p.Kind);});
            debug=()=>$"Mac attach, available={waitingHub.Mac.Available}, {waitingHub.DebugState}";
            PumpUntil(()=>hub.Mac.Available);
            apple=hub.Mac.Connection!;
            debug=()=>$"Monitor route, {waitingHub.DebugState}";
            PumpUntil(()=>Router.Portals.Any(p=>p.Target==DeviceSlots.Surface));
        }

        internal void VerifyPeers()
        {
            Expect(Channel.Stop==RecoveryStop.None&&broker.Operational&&
                ReferenceEquals(hub.Surface.Connection,surface)&&surface.Connected&&client.Controller.Connected&&
                ReferenceEquals(hub.Mac.Connection,apple)&&apple.Connected,
                "Authenticated peers or broker changed. Safety decision: "+Channel.Stop);
        }

        internal void Move(Vec point,int age=0,long? route=null)
        {
            QueueMove(point,age,route);
            WaitForMoves();
        }

        private void QueueMove(Vec point,int age=0,long? route=null)
        {
            long generation=route??Route;
            int flags=(generation&1)!=0?BrokerFrame.Forwarded:0;
            if(flags==0&&age==0&&generation==Route)cursor=point;
            Expect(Channel.Write(new(BrokerEvent.Move,(int)point.X,(int)point.Y,0,flags,generation,
                Environment.TickCount64-age)),"Cannot queue physical pointer sample.");
        }

        private void WaitForMoves()
        {
            long written=Channel[RecoveryField.PhysicalHead];
            PumpUntil(()=>Channel[RecoveryField.PhysicalTail]==written||Channel.Stop!=RecoveryStop.None);
            VerifyPeers();
        }

        internal void VerifyLocal(long generation)
        {
            Expect(Route==generation&&(Route&1)==0&&!Router.Remote,
                "Local monitor motion changed route or activated a remote portal.");
        }

        internal void LocalMoves(params Vec[] points)
        {
            long generation=Route;
            foreach(var point in points){Move(point);VerifyLocal(generation);}
        }

        internal void Enter(Vec point,DisplayInfo entering)
        {
            long local=Route;
            int prior=ReceiverMoves;
            Move(point);
            VerifyEntry(entering,local,prior);
        }

        internal void EnterBurst(DisplayInfo entering,params Vec[] points)
        {
            long local=Route;
            int prior=ReceiverMoves;
            foreach(var point in points)QueueMove(point,route:local);
            WaitForMoves();
            VerifyEntry(entering,local,prior);
        }

        internal void ResizeForTest()
        {
            var panel=host.View.Arrangement;
            Expect(panel.SetVirtual(0,.75,0,0)&&panel.SetVirtual(-1,.75,-1350,100),"Scale rejected");
            hub.ApplyLayout(false);
        }
        internal void CheckHeight()=>Expect(Math.Abs(cursor.Y-420)<=1,"Scaled return changed physical height");

        private void VerifyEntry(DisplayInfo entering,long local,int prior)
        {
            Expect(Router.RemoteTarget==DeviceSlots.Surface&&(Route&1)==1&&(Route>>1)==(local>>1)+1,
                "Valid exposed edge did not establish exactly one Surface generation.");
            PumpUntil(()=>client.InputLedger.Active&&ReceiverMoves>prior,2000);
            Expect(entering.Bounds.Contains(cursor),"Host recentered on the wrong physical monitor.");
            var last=client.InputEvents.Last(p=>p.Kind=="move");
            var bounds=surfaceDisplays[0].Bounds;
            Expect(last.X>bounds.Right-16&&last.X<bounds.Right,"Surface did not receive entry near its right edge.");
        }

        internal void ReleaseFromSurface(int dx,int dy,DisplayInfo expected)
        {
            long remote=Route;
            Vec anchor=cursor;
            Move(new(anchor.X+dx,anchor.Y+dy));
            PumpUntil(()=>!client.InputLedger.Active,2000);
            Expect(!Router.Remote&&(Route&1)==0&&(Route>>1)==(remote>>1)+1&&expected.Bounds.Contains(cursor),
                "Surface return did not land on the expected physical monitor with a fresh local generation.");
            Expect(!client.InputLedger.PendingRelease,"Receiver retained input after return.");
        }

        internal void EnterAndReturnFromMac(DisplayInfo entering,Vec point)
        {
            Expect(Router.Portals.Any(p=>p.Target==DeviceSlots.Mac&&p.Edge==Edge.Top&&p.Local.Id==entering.Id),
                "The fixture has no Mac portal at the intended Host top edge.");
            long local=Route;
            Move(point);
            Expect(Router.RemoteTarget==DeviceSlots.Mac&&(Route&1)==1&&(Route>>1)==(local>>1)+1,
                "Valid exposed edge did not establish exactly one Mac generation.");
            PumpUntil(()=>macRoutes.TryPeek(out _),2000);
            Expect(macRoutes.TryDequeue(out string? enter)&&enter=="enter","Mac did not receive route entry.");
            Expect(entering.Bounds.Contains(cursor),"Mac entry recentered on the wrong physical monitor.");
            Move(new(cursor.X,cursor.Y+20));
            PumpUntil(()=>macRoutes.TryPeek(out _),2000);
            Expect(macRoutes.TryDequeue(out string? release)&&release=="release"&&
                !Router.Remote&&(Route&1)==0&&(Route>>1)==(local>>1)+2&&entering.Bounds.Contains(cursor),
                "Mac return did not release its route and land on the expected Host monitor.");
        }

        internal void WaitForReturnCooldown()=>PumpFor(530);

        internal void CheckSteadySurface()
        {
            long route=Route;
            var timer=ClientSafetyTimer();
            timer.Start();
            try {
                for(int i=0;i<14;i++){
                    int moves=ReceiverMoves;
                    Move(new(cursor.X,cursor.Y+1));
                    PumpUntil(()=>ReceiverMoves>moves);
                    PumpFor(160);
                    Expect(Route==route&&client.InputLedger.Active,"Unchanged Surface geometry interrupted an active route.");
                }
            } finally{timer.Stop();}
        }

        private System.Windows.Forms.Timer ClientSafetyTimer()=>
            (System.Windows.Forms.Timer)typeof(Controller).GetField("safety",
                BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client.Controller)!;

        internal void ChangeSecondDisplay(DisplayInfo secondary)
        {
            displays=[primary,secondary];
            var timer=(System.Windows.Forms.Timer)typeof(HostEngine).GetField("timer",
                BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(hub)!;
            timer.Start();
            PumpUntil(()=>host.View.Arrangement.DescribeLayout().Any(d=>d.Display.Id==secondary.Id&&
                d.Display.Bounds==secondary.Bounds));
        }

        internal void ChangeSurfaceDisplay(DisplayInfo display)
        {
            long retired=Route;
            Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=162,Down=true})&&
                hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1,Down=true}),"Could not stage receiver holds.");
            PumpUntil(()=>client.InputEvents.Any(e=>e.Kind=="key"&&e.Code==162&&e.Down)&&
                client.InputEvents.Any(e=>e.Kind=="mouse"&&e.Flags==2));
            surfaceDisplays=[display];
            var timer=ClientSafetyTimer();
            timer.Start();
            try{PumpUntil(()=>hub.Surface.Displays.SequenceEqual(surfaceDisplays));}
            finally{timer.Stop();}
            VerifyPeers();
            Expect(!client.InputLedger.Active&&!client.InputLedger.PendingRelease&&
                client.InputEvents.Any(e=>e.Kind=="key"&&e.Code==162&&!e.Down)&&
                client.InputEvents.Any(e=>e.Kind=="mouse"&&e.Flags==4),"Receiver held state did not clear on the display change.");
            if(!Router.Remote)PumpUntil(()=>(Route&1)==0);
            Expect(!Router.Remote&&(Route&1)==0&&(Route>>1)==(retired>>1)+1,
                "Surface released its receiver while Host still owned the old route.");
            int moves=ReceiverMoves;
            Move(new(700,480),route:retired);
            PumpFor(50);
            Expect(ReceiverMoves==moves,"The old Surface generation delivered motion after the display change.");
        }

        public void Dispose()
        {
            mac.Dispose();client.Dispose();host.Dispose();
        }
    }
}
