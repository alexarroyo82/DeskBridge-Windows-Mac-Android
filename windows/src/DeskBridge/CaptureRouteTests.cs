using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunCaptureRoute(string root,string mode)
    {
        bool display=mode.Contains('-');
        if(display&&!WindowFixtureDesktop())return 64;
        Directory.CreateDirectory(root);
        if(mode=="cache-20")return FullSizeCache(root);
        if(display)FlightRecorder.Start(root,FlightRole.Host);
        ApplicationConfiguration.Initialize();
        var first=new DisplayInfo("main","Primary",new(0,0,1920,1080),96,96,true);
        var second=new DisplayInfo("second","Portrait",new(1920,0,1080,1920),120,120,false);
        var tablet=new DisplayInfo("tablet","Surface",new(0,0,2880,1920),192,192,true);
        var config=new Settings {Mode="Host",TopologySignature=Controller.Signature([first,second]),
            Placements=[new(first.Id,first.Bounds),new(second.Id,second.Bounds)],RemoteMap=new(-1440,100,1440,960)};
        SetUpHost(config);
        if(mode=="twenty-6")config.CollectionLimit=20;
        bool pressure=mode is "motion" or "press" or "bulk";
        ClipboardPicture? image=null;
        if(mode.EndsWith("-screen",StringComparison.Ordinal)){
            // Synthetic window-like flat areas with a deterministic noisy
            // banner. Exercise the actual PNG, cache and wire paths.
            var size=mode.StartsWith("local-",StringComparison.Ordinal)?first.Bounds:tablet.Bounds;
            int w=(int)size.Width,h=(int)size.Height;
            var pixels=new byte[w*h*4];
            new Random(456).NextBytes(pixels.AsSpan(0,w*56*4));
            for(int i=0;i<pixels.Length;i+=4){
                int row=i/4/w;
                if(row>=56)pixels[i]=pixels[i+1]=pixels[i+2]=(byte)(row%29<3?120:245);
                pixels[i+3]=255;
            }
            image=ClipboardImageCodec.FromPixels((w,h,pixels));
        }
        if(mode is "bulk" or "large"){
            // A legal, high-entropy Surface-sized synthetic capture.
            byte[] pixels=new byte[2880*1920*4];
            new Random(123).NextBytes(pixels);
            for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
            image=ClipboardImageCodec.FromPixels((2880,1920,pixels));
        }
        var start=new TaskCompletionSource<Node>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var done=new ManualResetEventSlim();
        using var blocked=new ManualResetEventSlim();
        using var resume=new ManualResetEventSlim();
        int moves=0,wheels=0,delivered=0,buttons=0;
        bool same=false,remote=false;
        long generation=0;
        Vec cursor=new(800,500);
        var worker=new Thread(()=>{
            try {
                using var client=new Node("Client",Path.Combine(root,"surface"),false,fixtureDisplays:[tablet]);
                client.FixtureCapture=image;
                client.Config.Host="127.0.0.1";client.Config.Port=config.Port;client.Config.PairingCode=config.PairingCode;
                client.View.TrayUpdated+=count=>{
                    if(pressure&&count==1&&!blocked.IsSet){
                        blocked.Set();resume.Wait(3000);
                    }
                };
                var safety=(System.Windows.Forms.Timer)typeof(Controller).GetField("safety",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client.Controller)!;
                safety.Start();
                start.SetResult(client);
                while(!done.IsSet){Application.DoEvents();Thread.Sleep(1);}
                safety.Stop();
            }catch(Exception e){start.TrySetException(e);File.WriteAllText(Path.Combine(root,"client-error.txt"),e.ToString());}
        }){IsBackground=true};
        worker.SetApartmentState(ApartmentState.STA);worker.Start();
        string? failure=null;
        try{
            var client=Pump(start.Task);
            using var supervisor=mode is "recover-supervisor" or "turn-ticket"?new RecoveryChannel():null;
            string ledger=Path.Combine(root,"fixture-ledger");
            if(supervisor!=null){
                GenerationLedger.Claim(ledger);
                supervisor[RecoveryField.LifeSupervisor]=Environment.TickCount64;
            }
            using var life=supervisor==null?null:new LifecycleWorker(supervisor,ledger);
            using var supervisorTimer=new System.Windows.Forms.Timer{Interval=100};
            if(supervisor!=null){
                supervisorTimer.Tick+=(_,_)=>supervisor[RecoveryField.LifeSupervisor]=Environment.TickCount64;
                supervisorTimer.Start();
            }
            using var host=new Node("Host",Path.Combine(root,"host"),false,recovery:true,configured:config,
                input:new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=_=>{}},fixtureDisplays:[first,second],lifecycle:life);
            var hub=host.Controller.HostForTest;
            var timer=(System.Windows.Forms.Timer)typeof(HostEngine).GetField("timer",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(hub)!;
            if(mode.StartsWith("turn-",StringComparison.Ordinal)){
                timer.Start();
                RunTurnProbe(root,host,client,mode,supervisor);
                return 0;
            }
            if(display){host.FixtureCapture=image;host.View.Show();PumpFor(200);}
            if(mode.Contains("-wide-",StringComparison.Ordinal)){
                // Match the observed Host client area, including the visible
                // pairing section. Allow the resize to settle before connecting.
                host.View.ClientSize=new Size(1920,1009);
                PumpFor(800);
                Expect(host.View.ClientSize==new Size(1920,1009),"Window geometry mismatch");
            }
            timer.Start();
            host.Controller.Connect();client.View.BeginInvoke(()=>client.Controller.Connect());
            PumpUntil(()=>hub.Surface.Available&&hub.RecoveryForTest?.Operational==true&&hub.RouterForTest!.Portals.Any(p=>p.Target==DeviceSlots.Surface));
            var ring=hub.RecoveryForTest!.Channel;
            var peer=hub.Surface.Connection!;
            var router=hub.RouterForTest!;
            long Route()=>ring[RecoveryField.Route];
            void Frame(BrokerEvent kind,int a,int b=0,int extra=0){
                Expect(ring.Write(new(kind,a,b,0,extra|((Route()&1)==1?BrokerFrame.Forwarded:0),Route(),Environment.TickCount64)),"Queue rejected frame");
            }
            if(display){
                bool paste=mode.StartsWith("paste-",StringComparison.Ordinal);
                bool full=mode.StartsWith("fifteen-",StringComparison.Ordinal)||mode=="twenty-6";
                using var mac=mode.StartsWith("loss-",StringComparison.Ordinal)?new StrictMac(host):null;
                if(mac!=null)PumpUntil(()=>hub.Mac.Available);
                if(paste){
                    // Field sequence: two completed local captures, then enter Surface.
                    for(int i=1;i<=2;i++){
                        Frame(BrokerEvent.Shortcut,(int)ShortcutAction.CaptureScreen);
                        PumpUntil(()=>hub.Count==i&&hub.Snapshot.UseScreenshots);
                        PumpFor(500);
                    }
                }
                bool recoveryCase=mode.StartsWith("recover-",StringComparison.Ordinal);
                if(paste||full||mac!=null||recoveryCase||mode.StartsWith("surface-",StringComparison.Ordinal)){
                    Frame(BrokerEvent.Move,2,500);Frame(BrokerEvent.Move,0,500);
                    PumpUntil(()=>client.InputLedger.Active);
                    Frame(BrokerEvent.Move,(int)cursor.X-630,(int)cursor.Y);
                    PumpUntil(()=>client.InputEvents.Count>=2);
                }
                PumpFor(380);
                if(recoveryCase){
                    ExerciseRestart(root,mode,host,client,supervisor);
                }else if(mode=="surface-watchdog"){
                    // Negative control on the private desktop. A genuinely
                    // blocked presentation must still release both holds.
                    Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=162,Down=true})&&
                        hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1,Down=true}),"Holds failed");
                    PumpUntil(()=>client.InputEvents.Any(e=>e.Kind=="key"&&e.Down)&&client.InputEvents.Any(e=>e.Flags==2));
                    bool entered=false,expired=false;
                    host.View.TrayUpdated+=_=>{
                        if(entered||hub.Slots==0)return;
                        entered=true;
                        expired=SpinWait.SpinUntil(()=>ring.Stop!=RecoveryStop.None,2000)&&ring.Stop==RecoveryStop.UiExpired;
                    };
                    Frame(BrokerEvent.Shortcut,(int)ShortcutAction.CaptureScreen);
                    PumpUntil(()=>entered&&!peer.Connected&&!client.InputLedger.PendingRelease);
                    bool released=client.InputEvents.Any(e=>e.Kind=="key"&&!e.Down)&&client.InputEvents.Any(e=>e.Flags==4);
                    File.WriteAllText(Path.Combine(root,"watchdog.json"),JsonSerializer.Serialize(new{
                        expired,stop=ring.Stop.ToString(),released,retired=!peer.Connected}));
                    Expect(expired&&released,"A stalled UI did not fail safely");
                    PumpFor(1300);
                    Expect(hub.RecoveryForTest?.Channel==ring&&!hub.Started&&!client.InputLedger.Active,"Unsafe held-input restart");
                }else {
                    ExerciseHostDisplay(root,mode,host,client,cursor,mac);
                    if(mac!=null){
                        Expect(mac.End.IsCompleted&&hub.Mac.Connection==null&&!hub.Mac.Available&&
                            !router.Portals.Any(p=>p.Target==DeviceSlots.Mac),"Mac was not retired");
                        using var replacement=new StrictMac(host);
                        PumpUntil(()=>hub.Mac.Available);
                        Expect(peer.Connected&&hub.Surface.Connection==peer&&router.Remote,"Surface changed on Mac reconnect");
                    }
                    if(paste||full||mac!=null){
                        Frame(BrokerEvent.Move,(int)cursor.X+700,(int)cursor.Y);
                        PumpUntil(()=>!router.Remote&&!client.InputLedger.Active);
                        Expect(cursor.X==10&&Math.Abs(cursor.Y-500)<=1&&peer.Connected&&hub.Surface.Connection==peer&&
                            ring.Stop==RecoveryStop.None&&!client.InputLedger.PendingRelease,"Post-paste return failed");
                    }
                }
                timer.Stop();
                done.Set();
                Expect(worker.Join(5000),"Client did not exit after display fixture");
                Expect(!File.Exists(Path.Combine(root,"client-error.txt")),"Display fixture client error");
                return 0;
            }
            Frame(BrokerEvent.Move,2,500);Frame(BrokerEvent.Move,0,500);
            PumpUntil(()=>client.InputLedger.Active);
            generation=Route();
            var anchor=cursor;
            Frame(BrokerEvent.Move,(int)anchor.X-630,(int)anchor.Y);
            PumpUntil(()=>client.InputEvents.Count>=2);
            int captures=mode=="normal"?15:1;
            var clock=Stopwatch.StartNew();
            long next=0,interrupted=-1;
            bool pressed=false;
            int requested=0;
            // At 630 logical pixels inside Surface this alternating motion
            // never reaches a portal. Gate only the completion paint, after
            // the real upload. No artificial delay in normal or large mode.
            while(clock.ElapsedMilliseconds<30000){
                Application.DoEvents();
                if(!peer.Connected||!router.Remote)break;
                long now=clock.ElapsedMilliseconds;
                if((blocked.IsSet||mode=="large"&&hub.Count==1)&&interrupted<0)interrupted=now;
                if(interrupted>=0&&now-interrupted>=(mode=="bulk"?1150:420))resume.Set();
                if(interrupted>=0&&mode=="press"&&!pressed&&now-interrupted>65){
                    Frame(BrokerEvent.Button,1,0,BrokerFrame.Down);Frame(BrokerEvent.Button,1);pressed=true;
                }
                if(now>=next){
                    next=now+8;
                    Frame(BrokerEvent.Move,(int)anchor.X+(moves%2==0?2:-2),(int)anchor.Y+(moves%2==0?1:-1));moves++;
                    if(moves%4==1){Frame(BrokerEvent.Wheel,0,wheels%2==0?120:-120);wheels++;}
                }
                if(requested<captures&&now>=requested*350&&hub.Count==requested){
                    Frame(BrokerEvent.Shortcut,(int)ShortcutAction.CaptureScreen);requested++;
                }
                if(hub.Count==captures&&(mode=="normal"?now>captures*350+300:
                    interrupted>=0&&now-interrupted>=(mode switch {"large"=>2200,"bulk"=>1500,_=>550})))break;
                Thread.Sleep(1);
            }
            resume.Set();
            PumpFor(340);
            same=peer.Connected&&hub.Surface.Connection==peer;
            remote=router.Remote&&Route()==generation;
            var received=client.InputEvents.ToArray();
            delivered=received.Count(p=>p.Kind=="mouse"&&p.Flags==0x800);
            buttons=received.Count(p=>p.Kind=="mouse"&&p.Flags is 2 or 4);
            int moved=received.Count(p=>p.Kind=="move")-2;
            var report=new {mode,bytes=image?.Png.Length,captures=hub.Count,requested,blocked=blocked.IsSet,moves,moved,wheels,delivered,buttons,same,remote,generation,final=Route(),stop=ring.Stop.ToString(),cursor,router.Pointer,elapsed=clock.ElapsedMilliseconds};
            File.WriteAllText(Path.Combine(root,"route.json"),JsonSerializer.Serialize(report));
            Expect(ring.Stop==RecoveryStop.None&&requested==captures&&hub.Count==captures&&(!pressure||blocked.IsSet),"Capture or lease failure");
            Expect(same&&remote&&client.InputLedger.Active,"Lost original session or active route during capture");
            Expect(moved==moves&&wheels==delivered&&delivered>0&&received.Where(p=>p.Kind=="mouse"&&p.Flags==0x800).Select(p=>p.Data).SequenceEqual(Enumerable.Range(0,wheels).Select(i=>i%2==0?120:-120)),"Movement or wheel loss");
            Expect(!client.InputLedger.PendingRelease&&buttons==(mode=="press"?2:0),"Button transition or held state");
            if(pressed)Expect(received.Where(p=>p.Kind=="mouse"&&p.Flags is 2 or 4).Select(p=>p.Flags).SequenceEqual(new[]{2,4}),"Button order");
            var checkedCache=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entries=hub.Snapshot.Entries;
            client.View.BeginInvoke(()=>{
                try{
                    var vault=(ScreenshotVault)typeof(Controller).GetField("vault",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client.Controller)!;
                    checkedCache.SetResult(client.Controller.CollectionCount==captures&&entries.All(e=>vault.Read(e).Length==e.Bytes));
                }catch(Exception e){checkedCache.TrySetException(e);}
            });
            Expect(Pump(checkedCache.Task),"Surface capture cache missing or inconsistent");
            Frame(BrokerEvent.Move,(int)anchor.X+700,(int)anchor.Y);
            PumpUntil(()=>!router.Remote&&!client.InputLedger.Active);
            Expect(cursor.X==10&&Math.Abs(cursor.Y-500)<=1&&peer.Connected&&hub.Surface.Connection==peer,"Intentional mapped return failed");
            timer.Stop();
        }catch(Exception e){failure=e.ToString();}
        finally{resume.Set();done.Set();if(!worker.Join(5000))failure??="Client did not exit";}
        if(failure!=null){File.WriteAllText(Path.Combine(root,"failure.txt"),failure);return 1;}
        File.WriteAllText(Path.Combine(root,"pass.txt"),"PASS including intentional return and cleanup");return 0;
    }
}
