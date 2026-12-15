using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunCommunicationTrace(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string mode=args[1], output=Path.GetFullPath(args[2]), sdk=args[4], archived=args[5];
        int seconds=int.Parse(args[3]);
        if(mode is not ("surface-only" or "quiet-paste" or "fresh-paste" or "no-input" or "disabled" or "idle" or "active" or "review-active" or "retirement" or "staged-retirement" or "mobile-retirement" or "handler-fault")||seconds is <0 or >900)return 64;
        string root=Path.Combine(Path.GetDirectoryName(output)!,"communication-"+Guid.NewGuid().ToString("N"));
        var trace=new CommunicationCounters();
        Vec cursor=new(400,300);
        int saves=0,localOutput=0;
        long saveTicks=0;
        bool rejectOnce=mode=="handler-fault";
        try {
            using var host=new Node("Host",root+"/host",false,backgroundClipboard:true,communicationTrace:trace,
                input:new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=_=>localOutput++,Text=_=>{}},
                persistPeerLayout:s=>{
                    if(rejectOnce&&s.LastRemote is not null){
                        rejectOnce=false;
                        throw new InvalidOperationException("Disposable UI handler failure");
                    }
                    var start=Stopwatch.GetTimestamp();
                    s.SaveTo(root+"/settings");
                    saves++;
                    saveTicks=Math.Max(saveTicks,Stopwatch.GetTimestamp()-start);
                });
            SetUpHost(host);
            host.Config.MobileEnabled=mode is "idle" or "active" or "review-active" or "mobile-retirement";
            host.Config.Diagnostics=false;
            host.Controller.Connect();
            var results=mode switch{
                "retirement"=>QueuedRetirement(host,trace),
                "staged-retirement"=>QueuedRetirement(host,trace,retireAfterReceive:true),
                "mobile-retirement"=>QueuedMobileRetirement(host,trace,()=>localOutput),
                "handler-fault"=>QualifyHandlerFailure(host,trace,sdk,archived,root),
                _=>Communicate(host,trace,sdk,archived,root,seconds,mode)
            };
            bool passed=true;
            if(mode=="review-active"){
                var metrics=JsonSerializer.SerializeToElement(results);
                passed=new[]{"surfaceMissed","macMissed","captureMissed","batchFailures","sessionLosses"}.All(name=>metrics.GetProperty(name).GetInt32()==0)
                    &&new[]{"batches","reconnects","moves","housekeeping"}.All(name=>metrics.GetProperty(name).GetInt32()>0)
                    &&new[]{"MacHealthy","SurfaceHealthy","MobileHealthy"}.All(name=>metrics.GetProperty(name).GetBoolean());
            }
            File.WriteAllText(output,JsonSerializer.Serialize(new {Mode=mode,Passed=passed,Results=results,SettingsWrites=saves,
                SettingsMaxMs=saveTicks*1000.0/Stopwatch.Frequency,Trace=trace.Snapshot(),FencedPosts=trace.SkippedCount,trace.ClipboardRejections,trace.PasteFailures,trace.ProbeTimeline},
                new JsonSerializerOptions{WriteIndented=true}));
            return passed?0:1;
        }catch(Exception e) {
            File.WriteAllText(output,JsonSerializer.Serialize(new {Mode=mode,Passed=false,Error=e.ToString(),Trace=trace.Snapshot()}));
            return 1;
        }
    }

    private static object QualifyHandlerFailure(Node host,CommunicationCounters trace,string sdk,string archived,string root)
    {
        var hub=host.Controller.HostForTest;
        using var mac=new Node("Client",root+"/mac",false,DeviceSlots.Mac);
        mac.Config.Host="127.0.0.1";mac.Config.Port=host.Config.MacPort;mac.Config.PairingCode=host.Config.MacPairingCode;
        mac.Controller.Connect();PumpUntil(()=>hub.Mac.Available);
        var stable=hub.Mac.Connection;
        using var probe=new UiProbe(host.View);
        using var surface=new SurfaceProcess(sdk,archived,root+"/surface",host);
        PumpUntil(()=>trace.Faulted("desktop hello")==1);
        PumpUntil(()=>hub.Surface.Available&&trace.Pending("desktop retirement")==0);
        var copy=surface.Copy();PumpUntil(()=>host.Cell.Content.Text==copy);
        Expect(ReferenceEquals(stable,hub.Mac.Connection)&&hub.Mac.Available,"The failing Surface handler affected the Mac session");
        return new{FaultedHellos=trace.Faulted("desktop hello"),SameMac=true,SurfaceRecovered=true,probe.MaxGapMs};
    }

    private static object QueuedMobileRetirement(Node host,CommunicationCounters trace,Func<int> localOutput)
    {
        var hub=host.Controller.HostForTest;
        using var phone=ConnectQualificationPhone(host);
        var field=typeof(HostEngine).GetField("mobile",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var session=(MobileControllerSession)field.GetValue(hub)!;
        int before=localOutput();
        phone.Send(new(){Kind="mobile-wheel",Code=0,Data=120});
        Expect(SpinWait.SpinUntil(()=>trace.Pending("mobile input")>0,1000),"No mobile callback was queued");
        session.Connection.Retire();
        PumpFor(340);
        PumpUntil(()=>!hub.MobileConnected);
        Expect(localOutput()==before,"Retired Mobile callback reached local input");
        return new{RetiredBeforeDispatch=true,LocalEventsAfterRetirement=localOutput()-before};
    }

    private static object QueuedRetirement(Node host,CommunicationCounters trace,bool retireAfterReceive=false)
    {
        var hub=host.Controller.HostForTest;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var tcp=new TcpClient();
        var connecting=Task.Run(async()=>{
            await tcp.ConnectAsync(IPAddress.Loopback,host.Config.Port,stop.Token);
            return await PeerConnection.Authenticate(tcp,false,host.Config.PairingCode,null,stop.Token);
        });
        PumpUntil(()=>connecting.IsCompleted);
        using var client=connecting.GetAwaiter().GetResult();
        var worker=client.Run(_=>Task.CompletedTask,stop.Token);
        client.Send(new(){Kind="hello",Code=8,Text="DB2:Surface",Displays=[..LabDisplays]});
        PumpUntil(()=>hub.Surface.Available);
        var peer=hub.Surface.Connection!;
        var work=typeof(HostEngine).GetField("clipboardIntent",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var id=Guid.NewGuid().ToString();
        client.Send(new(){Kind="clip-intent",Id=id});
        PumpUntil(()=>Equals(work.GetValue(hub),id));
        bool retiredAfterReceive=false;
        if(retireAfterReceive)trace.AfterPostedForTest=path=>{
            if(path!="host action")return;
            trace.AfterPostedForTest=null;
            peer.Retire();
            retiredAfterReceive=true;
        };
        client.Send(new(){Kind="clip",Id=id,Text="Disposable renderer test"});
        // Hold the fixture's message pump just until the network worker posts
        // its callback. Apply retirement before pumping that queued callback.
        Expect(SpinWait.SpinUntil(()=>trace.Pending("desktop clipboard")>0,1000),"No clipboard callback was queued");
        if(!retireAfterReceive)peer.Retire();
        PumpFor(340);
        Expect(!peer.Connected&&(!retireAfterReceive||retiredAfterReceive),"Retirement did not mark the exact connection at the requested stage");
        PumpUntil(()=>hub.Surface.Connection is null);
        Expect(host.WriteAttempts==0,"Retired desktop callback reached clipboard publication");
        return new{RetiredBeforeDispatch=!retireAfterReceive,RetiredAfterReceive=retiredAfterReceive,PublishedAfterRetirement=host.WriteAttempts>0,HostWrites=host.WriteAttempts,TransportFinished=worker.IsCompleted};
    }

    private static object Communicate(Node host,CommunicationCounters trace,string sdk,string archived,string root,int seconds,string mode)
    {
        bool review=mode=="review-active";
        bool activeMobile=mode=="active"||review,connectMac=mode is "disabled" or "idle" or "active"||review;
        var hub=host.Controller.HostForTest;
        using var surface=new SurfaceProcess(sdk,archived,root+"/surface",host);
        using var mac=connectMac?new Node("Client",root+"/mac",false,DeviceSlots.Mac):null;
        if(mac is not null){
            mac.Config.Host="127.0.0.1";mac.Config.Port=host.Config.MacPort;mac.Config.PairingCode=host.Config.MacPairingCode;
            mac.Controller.Connect();
        }
        using var phone=activeMobile?ConnectQualificationPhone(host):null;
        PumpUntil(()=>hub.Surface.Available&&(!connectMac||hub.Mac.Available));
        var router=hub.RouterForTest!;
        int housekeeping=0,moves=0;
        var maintenance=(System.Windows.Forms.Timer)typeof(HostEngine).GetField("timer",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(hub)!;
        if(review){maintenance.Tick+=(_,_)=>housekeeping++;maintenance.Start();}
        using var ui=new UiProbe(host.View);
        using var periodic=new System.Windows.Forms.Timer{Interval=10};
        using var process=Process.GetCurrentProcess();
        var watch=Stopwatch.StartNew();
        int input=0,inbound=0,rounds=0,reconnects=0,batches=0,queueControl=0,queueBulk=0,sessionLosses=0,batchFailures=0;
        var batchStates=new Dictionary<string,int>();
        int surfaceMissed=0,macMissed=0,captureMissed=0;
        var captureStates=new Dictionary<string,int>();
        bool drive=false;
        long nextPhone=0;
        var samples=new List<object>();
        void Sample(){
            process.Refresh();
            samples.Add(new{Ms=watch.ElapsedMilliseconds,process.HandleCount,Threads=process.Threads.Count,process.PrivateMemorySize64,ui.MaxGapMs});
        }
        periodic.Tick+=(_,_)=>{
            foreach(var s in new[]{hub.Surface,hub.Mac})if(s.Connection is {} c){
                var q=c.LabQueueDepth;queueControl=Math.Max(queueControl,q.Control);queueBulk=Math.Max(queueBulk,q.Bulk);
            }
            if(!drive||!router.Remote)return;
            for(int i=0;i<4&&mode!="no-input";i++){
                if(review&&i<2){
                    var region=router.Regions.First(r=>r.Device==router.RemoteTarget);
                    int dx=router.Pointer.X<region.Map.X+region.Map.Width/2?1:-1;
                    router.PointerMove(default,new(dx,0));moves++;
                }else router.Route(InputSource.Physical,new(){Kind="wheel",Code=i%2,Data=i%2==0?120:-120});
                input++;
            }
            if(phone is not null&&watch.ElapsedMilliseconds>=nextPhone){
                phone.Send(new(){Kind="mobile-wheel",Code=0,Data=120});nextPhone=watch.ElapsedMilliseconds+110;
            }
        };
        periodic.Start();Sample();
        bool Observed(Func<bool> ready,int limit) {
            try{PumpUntil(ready,limit);return true;}
            catch(TimeoutException){return false;}
        }
        while(watch.Elapsed.TotalSeconds<seconds){
            rounds++;
            router.ReturnLocal();
            var portal=router.Portals.First(p=>p.Target==DeviceSlots.Surface);
            var b=portal.Local.Bounds;
            var (position,delta)=portal.Edge switch {
                Edge.Left=>(new Vec(b.X,b.Y+b.Height/2),new Vec(-2,0)),
                Edge.Right=>(new Vec(b.Right-1,b.Y+b.Height/2),new Vec(2,0)),
                Edge.Top=>(new Vec(b.X+b.Width/2,b.Y),new Vec(0,-2)),
                _=>(new Vec(b.X+b.Width/2,b.Bottom-1),new Vec(0,2))
            };
            PumpFor(550);
            Expect(router.PointerMove(position,delta)&&router.RemoteTarget==DeviceSlots.Surface,"Could not switch the isolated route to Surface");
            var same=hub.Surface.Connection;
            drive=true;
            for(int i=0;i<4&&mode!="fresh-paste";i++){
                var copy=surface.Copy();
                if(Observed(()=>host.Cell.Content.Text==copy,1600))inbound++;else surfaceMissed++;
                if(i%2==0&&mac is not null){
                    string copied=$"Disposable Mac copy {rounds}-{i}";
                    mac.Copy(new(Text:copied));
                    if(Observed(()=>host.Cell.Content.Text==copied,1600))inbound++;else macMissed++;
                }
                PumpFor(240);
            }
            if(rounds%3==1){
                int before=hub.Count;
                hub.Shortcut(ShortcutAction.CaptureScreen);
                if(!Observed(()=>hub.Count>before,5000)){
                    captureMissed++;
                    var state=hub.Snapshot.Entries.LastOrDefault()?.State??"No reservation";
                    captureStates[state]=captureStates.GetValueOrDefault(state)+1;
                    hub.Clear();
                }else{
                    if(mode=="quiet-paste")drive=false;
                    hub.Shortcut(ShortcutAction.Paste);
                    // Shortcut posts Paste to the UI. Observe that post
                    // before treating an initially idle Host as completion.
                    Application.DoEvents();
                    PumpUntil(()=>!hub.Busy,35000);
                    if(hub.Count==0)batches++;
                    else {
                        batchFailures++;
                        string status=hub.DebugState;
                        var state=hub.Snapshot.Batch?.State??(status.Contains("Clipboard was not applied on destination",StringComparison.Ordinal)?"Clipboard apply rejected":
                            status.Contains("Destination clipboard is not ready",StringComparison.Ordinal)?"Clipboard probe rejected":
                            status.Contains("Incoming clipboard publication failed",StringComparison.Ordinal)?"Incoming publication rejected":
                            status.Contains("Paste target changed",StringComparison.Ordinal)?"Route changed":
                            hub.Snapshot.UseScreenshots?"Ended before batch started":"Ordinary clipboard selected");
                        batchStates[state]=batchStates.GetValueOrDefault(state)+1;
                        hub.Clear();
                    }
                }
            }
            if(!ReferenceEquals(same,hub.Surface.Connection))sessionLosses++;
            drive=false;
            if(rounds%3==2){
                router.Route(InputSource.Physical,new(){Kind="key",Code=162,Down=true});
                PumpUntil(()=>surface.Ask("state").GetProperty("Held").GetBoolean());
                surface.Ask("disconnect");
                PumpUntil(()=>!hub.Surface.Available&&!router.Remote);
                Expect(!surface.Ask("state").GetProperty("Held").GetBoolean(),"Receiver retained inputs after disconnect");
                surface.Ask("connect");
                PumpUntil(()=>hub.Surface.Available);
                reconnects++;
            }
            _=surface.Ask("state");
            mac?.InputEvents.Clear();
            if(rounds%4==0)Sample();
        }
        periodic.Stop();PumpFor(300);Sample();
        return new{Elapsed=watch.Elapsed.TotalSeconds,InputStimuli=input,moves,housekeeping,InboundCopies=inbound,surfaceMissed,macMissed,rounds,batches,batchFailures,batchStates,captureMissed,captureStates,reconnects,sessionLosses,
            queueControl,queueBulk,ui.MaxGapMs,PendingClipboard=trace.Pending("desktop clipboard"),MacHealthy=hub.Mac.Available,
            SurfaceHealthy=hub.Surface.Available,MobileHealthy=hub.MobileConnected,Samples=samples};
    }
}
