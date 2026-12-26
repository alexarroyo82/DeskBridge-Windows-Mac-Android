using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private enum WindowCommand { Connect=1, EnterRoute, KeyPair, Grant, OpenFiles, Disconnect, Exit, KeyDown, DelayedKeys, HeldPair, RightPair, Suspend, Resume, Wheel, Snapshot }

    private static bool WindowFixtureDesktop()
    {
        var name=new StringBuilder(128);
        return GetUserObjectInformation(GetThreadDesktop((uint)FlightRecorder.GetCurrentThreadId()),2,name,
            name.Capacity*2,out _)&&name.ToString().StartsWith("DeskBridgeFixture-",StringComparison.Ordinal);
    }

    internal static int RunWindowEndpoint()
    {
        if(!WindowFixtureDesktop())return 64;
        using var wire=RecoveryChannel.OpenChild();
        string root=Console.ReadLine()??throw new InvalidDataException("Missing disposable store.");
        var config=Settings.LoadFrom(root);
        FlightRecorder.Start(root,FlightRole.Host);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException+=(_,_)=>wire[RecoveryField.LifeFaultEntered]++;
        ApplicationConfiguration.Initialize();
        bool host=config.Mode=="Host";
        Vec cursor=new(400,300);
        using var node=new Node(config.Mode,root,false,input:host?new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=_=>{}}:null,
            recovery:host,configured:config,fixtureDisplays:[new("window-fixture","Synthetic display",new(0,0,800,600),96,96,true)]);
        int ownerThread=Environment.CurrentManagedThreadId;
        if(!host)node.TestDesktop=()=>{
            if(Environment.CurrentManagedThreadId!=ownerThread&&wire[RecoveryField.TrialStatus]==4){
                wire[RecoveryField.TrialStatus]=5;
                if(!SpinWait.SpinUntil(()=>wire[RecoveryField.TrialStatus]==6,5000))
                    throw new TimeoutException("Old peer callback was not released.");
                wire[RecoveryField.TrialStatus]=7;
            }
            if(Environment.CurrentManagedThreadId!=ownerThread&&wire[RecoveryField.TrialStatus]==1){
                wire[RecoveryField.TrialStatus]=2;
                Thread.Sleep(350); // A genuine receiver delay, independent of the UI regression control.
            }
            return wire[RecoveryField.TrialStatus]!=3;
        };
        var engine=node.Controller;
        var hub=host?engine.HostForTest:null;
        var maintenance=host
            ?typeof(HostEngine).GetField("timer",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(hub)
            :typeof(Controller).GetField("safety",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(engine);
        ((System.Windows.Forms.Timer)maintenance!).Start();
        var peerField=typeof(Controller).GetField("peer",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var statusLabel=(Label)typeof(SettingsForm).GetField("status",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(node.View)!;
        var pressure=new WindowPressure(wire,()=>hub?.RecoveryForTest,
            ()=>node.InputEvents.Count(p=>p.Kind=="mouse"&&p.Flags==0x800));
        using var mainProbe=new WindowSizeProbe(node.View.Handle,wire,1);
        mainProbe.Pressure=pressure;
        if(!host)mainProbe.Minimized=()=>{
            if(wire[RecoveryField.TestLocalHolds]!=1)return;
            wire[RecoveryField.TestLocalHolds]=0;
            var original=(PeerConnection?)peerField.GetValue(engine);
            wire[RecoveryField.TestTrafficDone]=node.InputEvents.Count(p=>p.Kind=="mouse"&&(p.Flags&0x800)!=0);
            wire[RecoveryField.ProbeIssued]=Environment.TickCount64;
            int start=node.InputEvents.Count;
            Thread.Sleep(1950);
            // Snapshot the adapter before the UI can dispatch even one queued callback.
            var during=node.InputEvents.Skip(start).ToArray();
            wire[RecoveryField.TestWakePolls]=during.Count(p=>p.Kind=="mouse"&&p.Flags==0x800);
            wire[RecoveryField.TestWakePosts]=during.Where(p=>p.Kind=="key").Select(p=>(p.Code,p.Down))
                .SequenceEqual(new[]{(66,true),(65,false),(66,false)})?1:0;
            wire[RecoveryField.ProbeDone]=during.Count(p=>p.Kind=="mouse"&&p.Flags is 8 or 16);
            wire[RecoveryField.TrialCompleted]=node.InputEvents.Count(p=>p.Kind=="mouse"&&p.Flags==0x800);
            wire[RecoveryField.WheelCleanupPending]=during.Any(p=>p.Kind=="key"&&!p.Down&&p.Code==65)&&
                during.Any(p=>p.Kind=="mouse"&&p.Flags==4)?1:0;
            wire[RecoveryField.TestBrokerStall]=original?.ReceiveAgeMs??-1;
            wire[RecoveryField.TestStop]=original?.Connected==true?0:1;
            wire[RecoveryField.ProbePosted]=Environment.TickCount64;
        };
        var viewport=node.View.Controls[0];
        using var clientAreaProbe=new WindowSizeProbe(viewport.Handle,wire,2);
        using var poll=new System.Windows.Forms.Timer{Interval=15};
        WindowSizeProbe? filesProbe=null;
        PoolView? observedFiles=null;
        ListView? fileList=null;
        long fileColumnChanges=0;
        void FileColumnChanged(object? sender,ColumnWidthChangedEventArgs e)=>fileColumnChanges++;
        long observed=0,keyEvents=0,wheelEvents=0,lastPoll=0;
        int scanned=0;
        poll.Tick+=async(_,_)=>{
            wire[RecoveryField.LifeUi]=Environment.TickCount64;
            if(lastPoll!=0)wire[RecoveryField.TestPasses]=Math.Max(wire[RecoveryField.TestPasses],wire[RecoveryField.LifeUi]-lastPoll);
            lastPoll=wire[RecoveryField.LifeUi];
            wire[RecoveryField.AppHostWindow]=node.View.IsHandleCreated?node.View.Handle.ToInt64():0;
            var files=node.View.OwnedForms.OfType<PoolView>().FirstOrDefault(form=>!form.IsDisposed&&form.IsHandleCreated);
            if(!ReferenceEquals(files,observedFiles)){
                filesProbe?.Dispose();observedFiles=files;filesProbe=files is null?null:new(files.Handle,wire,3);
                if(filesProbe is not null)filesProbe.Pressure=pressure;
                if(fileList is not null)fileList.ColumnWidthChanged-=FileColumnChanged;
                fileList=files?.Controls[0].Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<ListView>()).Single();
                if(fileList is not null)fileList.ColumnWidthChanged+=FileColumnChanged;
            }
            wire[RecoveryField.TestA]=fileColumnChanges;
            wire[RecoveryField.TestB]=files?.Width??0;
            if(fileList is not null){
                int type=Math.Min(fileList.ClientSize.Width/3,150*files!.DeviceDpi/96);
                int name=Math.Max(32,fileList.ClientSize.Width-type-SystemInformation.VerticalScrollBarWidth-3);
                wire[RecoveryField.TestC]=fileList.Columns[0].Width==name&&fileList.Columns[1].Width==type?1:0;
            }else wire[RecoveryField.TestC]=0;
            wire[RecoveryField.AppWindow]=files?.Handle.ToInt64()??0;
            wire[RecoveryField.AppPhase]=(long)node.View.WindowState|(node.View.Visible?4L:0);
            wire[RecoveryField.AppInnerMembership]=files is null?-1:(long)files.WindowState|(files.Visible?4L:0);
            wire[RecoveryField.LifeReady]=1;
            wire[RecoveryField.LifeIo]=viewport.Bounds==node.View.ClientRectangle&&viewport.Controls[0].Width==
                Math.Max(1,viewport.ClientSize.Width-SystemInformation.VerticalScrollBarWidth)?1:0;
            wire[RecoveryField.LifeSharing]=engine.Started?1:0;
            var peer=host?hub!.Surface.Connection:(PeerConnection?)peerField.GetValue(engine);
            wire[RecoveryField.LifeClient]=peer?.Connected==true&&(!host||hub!.Surface.Available)?peer.DiagnosticId:0;
            wire[RecoveryField.LifeCapture]=peer?.ReceiveAgeMs??-1;
            if(!host&&statusLabel.Text.Contains("Peer heartbeat lost",StringComparison.Ordinal))wire[RecoveryField.TestD]=1;
            if(!host&&statusLabel.Text.Contains("Remote input expired",StringComparison.Ordinal))wire[RecoveryField.TestOrderFaults]=1;
            wire[RecoveryField.LifeHold]=engine.FixtureHoldsInput?1:0;
            foreach(var input in node.InputEvents.Skip(scanned)){
                scanned++;
                if(input.Kind=="key"&&input.Code==65)keyEvents++;
                if(input.Kind=="key"&&input.Code==66)wire[RecoveryField.TestWakeDisabled]++;
                if(input.Kind=="mouse"&&(input.Flags&0x800)!=0)wheelEvents++;
            }
            wire[RecoveryField.TrialAck]=node.InputEvents.Count(p=>p.Kind=="mouse"&&p.Flags==2);
            wire[RecoveryField.TrialSuppressed]=node.InputEvents.Count(p=>p.Kind=="mouse"&&p.Flags==4);
            wire[RecoveryField.TestApplied]=keyEvents;
            wire[RecoveryField.TestResult]=wheelEvents;
            wire[RecoveryField.TestBrokerLoadMs]=mainProbe.SizeMessages+(filesProbe?.SizeMessages??0);
            wire[RecoveryField.TestWakeRuns]=Math.Max(mainProbe.MaxSizeUs,filesProbe?.MaxSizeUs??0);
            if(hub?.RecoveryForTest is {} broker){
                var ring=broker.Channel;
                // A preliminary watchdog trip is a failed window run even if
                // later Connect replaces the owner and appears healthy.
                if(wire[RecoveryField.TestBrokerMode]!=(long)RecoveryStop.UiExpired)
                    wire[RecoveryField.TestBrokerMode]=(long)ring.Stop;
                wire[RecoveryField.BrokerPid]=ring[RecoveryField.BrokerPid];
                wire[RecoveryField.FrameAge]=Environment.TickCount64-ring[RecoveryField.Ui];
                wire[RecoveryField.Route]=ring[RecoveryField.Route];
                wire[RecoveryField.MotionCount]=ring[RecoveryField.MotionCount];
                wire[RecoveryField.StaleFrames]=ring[RecoveryField.StaleFrames];
                ring[RecoveryField.TestBrokerMode]=PhysicalInputOwner.WindowTrafficMode;
                ring[RecoveryField.TestTraffic]=wire[RecoveryField.TestTraffic];
            }
            long request=wire[RecoveryField.TestRequest];
            if(request==observed)return;
            observed=request;
            try{
                switch((WindowCommand)wire[RecoveryField.TestKind]){
                    case WindowCommand.Connect:engine.Connect();break;
                    case WindowCommand.EnterRoute:hub!.RouterForTest!.RelativeMove(-900,0);break;
                    case WindowCommand.KeyPair:
                        Expect(hub!.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65,Down=true})&&
                               hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65}),"The key pair did not queue.");
                        break;
                    case WindowCommand.Suspend:wire[RecoveryField.TrialStatus]=3;engine.SessionChanged(7);break;
                    case WindowCommand.Resume:wire[RecoveryField.TrialStatus]=0;engine.SessionChanged(8);break;
                    case WindowCommand.HeldPair:
                        Expect(hub!.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65,Down=true})&&
                               hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1,Down=true}),"Could not hold button and key.");
                        break;
                    case WindowCommand.Snapshot:
                        var layout=node.View.Arrangement.DescribeLayout();
                        Expect(LayoutView.Valid(layout)&&hub!.Surface.Send(new(){Kind="layout-view",LayoutVersion=LayoutView.Version,LayoutDisplays=layout}),
                            "Valid Host layout did not queue.");
                        Expect(hub!.Surface.Send(CollectionWire.State(hub.Snapshot)),"Snapshot did not queue.");
                        break;
                    case WindowCommand.Wheel:
                        Expect(hub!.SendInput(DeviceSlots.Surface,new(){Kind="wheel",Data=120}),"Wheel did not queue.");
                        break;
                    case WindowCommand.RightPair:
                        Expect(hub!.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=2,Down=true})&&
                               hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=2}),"Button pair did not queue.");
                        break;
                    case WindowCommand.KeyDown:
                        Expect(hub!.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65,Down=true}),"Held key did not queue.");
                        break;
                    case WindowCommand.DelayedKeys:
                        Expect(hub!.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=66,Down=true})&&
                               hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65})&&
                               hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=66}),"Delayed transitions did not queue.");
                        break;
                    case WindowCommand.Grant:await hub!.FixtureGrantSurface();break;
                    case WindowCommand.OpenFiles:await engine.OpenFiles();break;
                    case WindowCommand.Disconnect:engine.Disconnect();break;
                    case WindowCommand.Exit:node.View.Exit();break;
                }
            }catch(Exception){wire[RecoveryField.LifeFaultEntered]++;}
            finally{wire[RecoveryField.TestReply]=request;}
        };
        poll.Start();
        try{Application.Run(node.View);}
        finally{filesProbe?.Dispose();}
        return 0;
    }

    internal static int RunWindowProcesses(string output)
    {
        if(!WindowFixtureDesktop())return 64;
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(output);
        var hostRoot=Path.Combine(output,"host");
        var clientRoot=Path.Combine(output,"client");
        var hostSettings=new Settings{Mode="Host",AutoConnect=false,Port=FreePort()};
        do{hostSettings.MacPort=FreePort();}while(hostSettings.MacPort==hostSettings.Port);
        using(var key=RSA.Create(2048)){
            var request=new CertificateRequest("CN=DeskBridge isolated window lifecycle",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
            hostSettings.Certificate=Convert.ToBase64String(certificate.Export(X509ContentType.Pfx));
            string pin=PeerConnection.Fingerprint(certificate);
            hostSettings.PairingCode=Pairing.Create(pin);hostSettings.MacPairingCode=Pairing.Create(pin);
        }
        hostSettings.SaveTo(hostRoot);
        new Settings{Mode="Client",AutoConnect=false,Host="127.0.0.1",Port=hostSettings.Port,
            PairingCode=hostSettings.PairingCode}.SaveTo(clientRoot);
        using var job=new HostJob();
        using var host=new RecoveryChannel();
        using var client=new RecoveryChannel();
        using var hp=host.Launch("--window-test-endpoint",true,job.Assign,hostRoot);
        using var cp=client.Launch("--window-test-endpoint",true,job.Assign,clientRoot);
        var rows=new List<object>();
        int resizeSteps=int.TryParse(Environment.GetEnvironmentVariable("DESKBRIDGE_WINDOW_TEST_RESIZES"),out int steps)
            ?Math.Clamp(steps,1,30):30;
        string? pressureTarget=Environment.GetEnvironmentVariable("DESKBRIDGE_WINDOW_TEST_PRESSURE");
        string? heartbeatMode=Environment.GetEnvironmentVariable("DESKBRIDGE_WINDOW_HEARTBEAT");
        var pressureSamples=new List<object>();
        var heartbeatSamples=new List<object>();
        var localMotionRuns=new List<object>();
        var fileResizeRuns=new List<object>();
        try{
            PumpUntil(()=>host[RecoveryField.LifeReady]==1&&client[RecoveryField.LifeReady]==1);
            var hostWindow=new nint(host[RecoveryField.AppHostWindow]);
            var clientWindow=new nint(client[RecoveryField.AppHostWindow]);
            long hostPeer=0,clientPeer=0,broker=0,route=0;

            void Command(RecoveryChannel wire,WindowCommand command)
            {
                wire[RecoveryField.TestKind]=(long)command;
                long request=wire[RecoveryField.TestRequest]+1;
                wire[RecoveryField.TestRequest]=request;
                PumpUntil(()=>wire[RecoveryField.TestReply]==request);
                Expect(wire[RecoveryField.LifeFaultEntered]==0,"Endpoint reported an exception after "+command);
            }

            void Verify(string action,bool connected)
            {
                Console.WriteLine(action);
                Expect(RecoveryChannel.Wait(hp)==258&&RecoveryChannel.Wait(cp)==258&&
                    host[RecoveryField.AppHostWindow]==hostWindow.ToInt64()&&client[RecoveryField.AppHostWindow]==clientWindow.ToInt64(),
                    "A process signaled or the main HWND changed after "+action);
                Expect(host[RecoveryField.LifeFaultEntered]==0&&client[RecoveryField.LifeFaultEntered]==0,"A UI callback failed after "+action);
                Expect(host[RecoveryField.TestBrokerMode]==0,"Input authority stopped during "+action);
                if(connected){
                    long before=client[RecoveryField.TestApplied];
                    Command(host,WindowCommand.KeyPair);
                    PumpUntil(()=>client[RecoveryField.TestApplied]>=before+2&&client[RecoveryField.LifeHold]==0);
                    Expect(host[RecoveryField.LifeClient]==hostPeer&&client[RecoveryField.LifeClient]==clientPeer&&
                        host[RecoveryField.BrokerPid]==broker&&host[RecoveryField.TestBrokerMode]==0&&(host[RecoveryField.Route]&1)!=0&&
                        host[RecoveryField.Route]==route,
                        "Authenticated peer, input route or broker generation changed after "+action);
                }else{
                    Expect(host[RecoveryField.LifeClient]==0&&client[RecoveryField.LifeClient]==0,"A standalone window unexpectedly authenticated.");
                }
                rows.Add(new{Action=action,Connected=connected,HostPeer=host[RecoveryField.LifeClient],ClientPeer=client[RecoveryField.LifeClient],
                    Route=host[RecoveryField.Route],Broker=host[RecoveryField.BrokerPid],Stop=(RecoveryStop)host[RecoveryField.TestBrokerMode],
                    Keys=client[RecoveryField.TestApplied],Wheels=client[RecoveryField.TestResult],
                    HostReceiveAge=host[RecoveryField.LifeCapture],ClientReceiveAge=client[RecoveryField.LifeCapture],
                    HostSizeMessages=host[RecoveryField.TestBrokerLoadMs],ClientSizeMessages=client[RecoveryField.TestBrokerLoadMs],
                    HostMaxSizeUs=host[RecoveryField.TestWakeRuns],ClientMaxSizeUs=client[RecoveryField.TestWakeRuns],
                    HostUiPollMaxGapMs=host[RecoveryField.TestPasses],ClientUiPollMaxGapMs=client[RecoveryField.TestPasses]});
            }

            void Cycle(RecoveryChannel wire,Process owner,string label,bool files,bool connected)
            {
                var handle=new nint(wire[files?RecoveryField.AppWindow:RecoveryField.AppHostWindow]);
                RecoveryField state=files?RecoveryField.AppInnerMembership:RecoveryField.AppPhase;
                GetWindowThreadProcessId(handle,out uint pid);
                Expect(handle!=0&&pid==owner.Id,"Window did not belong to the exact disposable process.");
                foreach(var (verb,command,value) in new[]{("minimize",0xf020,1),("restore",0xf120,0),("maximize",0xf030,2),("restore again",0xf120,0)}){
                    Expect(PostMessage(handle,0x0112,command,0),"Could not post window system command.");
                    PumpUntil(()=>(wire[state]&3)==value);
                    PumpFor(connected&&files&&value==1?1750:120);
                    Verify(label+" "+verb,connected);
                }
                if(files){
                    long initialColumns=wire[RecoveryField.TestA];
                    int finalWidth=730+(resizeSteps-1)%9*15;
                    for(int i=0;i<resizeSteps;i++){
                        Expect(ResizeFixtureWindow(handle,0,0,0,730+i%9*15,570,0x4016),"Could not resize Shared Files.");
                        Thread.Sleep(16);
                    }
                    PumpUntil(()=>wire[RecoveryField.TestB]==finalWidth&&wire[RecoveryField.TestC]==1||
                        host[RecoveryField.TestBrokerMode]!=0);
                    fileResizeRuns.Add(new{Window=label,ResizeCommands=resizeSteps,
                        ColumnChanges=wire[RecoveryField.TestA]-initialColumns,FitSettled=wire[RecoveryField.TestC]==1,
                        FinalWidth=wire[RecoveryField.TestB]});
                    Verify(label+" resize burst",connected);
                    Expect(PostMessage(handle,0x0112,0xf060,0),"Could not post Shared Files Close.");
                    PumpUntil(()=>wire[RecoveryField.AppWindow]==0);
                    Verify(label+" close",connected);
                }else{
                    int count=connected?resizeSteps:1;
                    for(int i=0;i<count;i++){
                        Expect(ResizeFixtureWindow(handle,0,0,0,790+i%9*15,620,0x4016),"Could not resize the main window.");
                        Thread.Sleep(16);
                    }
                    PumpUntil(()=>wire[RecoveryField.LifeIo]==1);
                    PumpFor(120);
                    Expect(wire[RecoveryField.LifeIo]==1,"Settings viewport did not settle to the final client rectangle");
                    Verify(label+" native resize",connected);
                }
            }

            void HideShow(RecoveryChannel wire,string label,bool connected)
            {
                var handle=new nint(wire[RecoveryField.AppHostWindow]);
                Expect(handle==hostWindow||handle==clientWindow,"Hide/show target changed.");
                _=ShowFixtureWindow(handle,0);
                PumpUntil(()=>(wire[RecoveryField.AppPhase]&4)==0);Verify(label+" hide",connected);
                _=ShowFixtureWindow(handle,4);
                PumpUntil(()=>(wire[RecoveryField.AppPhase]&4)!=0&&wire[RecoveryField.LifeIo]==1);Verify(label+" show",connected);
            }

            Cycle(host,hp,"Standalone Host",false,false);Cycle(client,cp,"Standalone Client",false,false);
            HideShow(host,"Standalone Host",false);HideShow(client,"Standalone Client",false);
            Command(host,WindowCommand.Connect);Command(client,WindowCommand.Connect);
            PumpUntil(()=>host[RecoveryField.LifeClient]>0&&client[RecoveryField.LifeClient]>0&&host[RecoveryField.BrokerPid]>0);
            hostPeer=host[RecoveryField.LifeClient];clientPeer=client[RecoveryField.LifeClient];broker=host[RecoveryField.BrokerPid];
            if(pressureTarget is null&&heartbeatMode is null){
                foreach(int rate in new[]{125,500}){
                    long produced=host[RecoveryField.MotionCount],discarded=host[RecoveryField.StaleFrames];
                    long nativeSizes=host[RecoveryField.TestBrokerLoadMs],localRoute=host[RecoveryField.Route];
                    Expect((localRoute&1)==0,"Host must own the local pointer for the motion test.");
                    host[RecoveryField.TestTraffic]=rate;
                    PumpUntil(()=>host[RecoveryField.MotionCount]>=produced+8);
                    host[RecoveryField.ProbeIssued]=host[RecoveryField.ProbePosted]=0;
                    Expect(PostMessage(hostWindow,WindowPressure.Message,2,0),"Couldn't post the controlled UI delay.");
                    PumpUntil(()=>host[RecoveryField.ProbeIssued]!=0);
                    Expect(ResizeFixtureWindow(hostWindow,0,0,0,760+rate/10,600,0x4016),"Couldn't resize the real Host window.");
                    PumpUntil(()=>host[RecoveryField.ProbePosted]!=0&&host[RecoveryField.TestBrokerLoadMs]>nativeSizes&&
                        (host[RecoveryField.StaleFrames]>discarded||host[RecoveryField.TestBrokerMode]!=0));
                    host[RecoveryField.TestTraffic]=0;
                    Expect(host[RecoveryField.StaleFrames]>discarded&&host[RecoveryField.LifeClient]==hostPeer&&
                        client[RecoveryField.LifeClient]==clientPeer&&host[RecoveryField.Route]==localRoute&&
                        host[RecoveryField.BrokerPid]==broker&&host[RecoveryField.TestBrokerMode]==0&&
                        RecoveryChannel.Wait(hp)==258&&RecoveryChannel.Wait(cp)==258,
                        "Expired physical motion did not preserve the original authenticated peers and local route.");
                    localMotionRuns.Add(new{Hz=rate,SampledMoves=host[RecoveryField.MotionCount]-produced,
                        Discarded=host[RecoveryField.StaleFrames]-discarded,UiWorkMs=host[RecoveryField.ProbePosted]-host[RecoveryField.ProbeIssued],
                        Resizes=host[RecoveryField.TestBrokerLoadMs]-nativeSizes,SameAuthenticatedPeers=true});
                    Console.WriteLine($"PASS local {rate} Hz motion during a native resize and controlled UI delay");
                }
            }
            Command(host,WindowCommand.EnterRoute);
            PumpUntil(()=>(host[RecoveryField.Route]&1)!=0);
            host[RecoveryField.TestTraffic]=1;
            route=host[RecoveryField.Route];
            if(heartbeatMode is not null){
                Expect(heartbeatMode=="receiver","Unknown heartbeat expectation.");
                PumpUntil(()=>client[RecoveryField.TestResult]>1);
                long before=client[RecoveryField.TestResult];
                client[RecoveryField.TestLocalHolds]=1;
                Expect(PostMessage(clientWindow,0x0112,0xf020,0),"Could not request a native Client minimize.");
                PumpUntil(()=>client[RecoveryField.ProbeIssued]!=0);
                long lastOriginal=0;
                while(client[RecoveryField.ProbePosted]==0&&Environment.TickCount64-client[RecoveryField.ProbeIssued]<3000){
                    long now=Environment.TickCount64;
                    if(now-client[RecoveryField.ProbeIssued]>=900)host[RecoveryField.TestTraffic]=0;
                    if(host[RecoveryField.LifeClient]==hostPeer)lastOriginal=now;
                    heartbeatSamples.Add(new{At=now,HostPeer=host[RecoveryField.LifeClient],
                        HostReceiveAge=host[RecoveryField.LifeCapture],HostStop=host[RecoveryField.TestBrokerMode],
                        ClientUiPulse=client[RecoveryField.LifeUi]});
                    Thread.Sleep(40);
                }
                PumpUntil(()=>client[RecoveryField.ProbePosted]!=0&&(client[RecoveryField.AppPhase]&3)==1);
                heartbeatSamples.Add(new{WindowStallMs=client[RecoveryField.ProbePosted]-client[RecoveryField.ProbeIssued],
                    ClientReceiveAgeAtResume=client[RecoveryField.TestBrokerStall],
                    ClientOriginalRetired=client[RecoveryField.TestStop]!=0,LastOriginalHostPeerAt=lastOriginal,
                    Before=before,During=client[RecoveryField.TestWakePolls],Route=route,After=client[RecoveryField.TestResult],HostPeer=host[RecoveryField.LifeClient],
                    ClientPeer=client[RecoveryField.LifeClient],HostStop=host[RecoveryField.TestBrokerMode]});
                Expect(client[RecoveryField.TestStop]==0&&client[RecoveryField.TestBrokerStall]<750&&
                    client[RecoveryField.TestWakePolls]>2,"A healthy Client stopped reading or injecting during minimize.");
                PumpFor(150);
                Expect(client[RecoveryField.TestResult]==client[RecoveryField.TrialCompleted],"Replayed queued wheels after minimize.");
                host[RecoveryField.TestTraffic]=1;
                PumpUntil(()=>client[RecoveryField.TestResult]>client[RecoveryField.TrialCompleted]);
                Verify("Same route receives new input while minimized",true);
                Expect(PostMessage(clientWindow,0x0112,0xf120,0),"Could not restore Client.");
                PumpUntil(()=>(client[RecoveryField.AppPhase]&3)==0);
                Verify("Restore without local interaction",true);

                long keys=client[RecoveryField.TestApplied];
                Command(host,WindowCommand.KeyDown);
                PumpUntil(()=>client[RecoveryField.LifeHold]==1&&client[RecoveryField.TestApplied]==keys+1);
                client[RecoveryField.ProbeIssued]=client[RecoveryField.ProbePosted]=0;
                client[RecoveryField.TestLocalHolds]=1;
                Expect(PostMessage(clientWindow,0x0112,0xf020,0),"Could not minimize with held input.");
                PumpUntil(()=>client[RecoveryField.ProbeIssued]!=0);
                Command(host,WindowCommand.DelayedKeys);
                Command(host,WindowCommand.RightPair);
                PumpUntil(()=>client[RecoveryField.ProbePosted]!=0&&(client[RecoveryField.AppPhase]&3)==1);
                Expect(client[RecoveryField.TestWakePosts]==1&&client[RecoveryField.ProbeDone]==2&&
                    client[RecoveryField.TestStop]==0&&client[RecoveryField.TestD]==0&&client[RecoveryField.LifeHold]==0,
                    "The receiver failed to deliver ordered transitions inside WM_SIZE.");
                heartbeatSamples.Add(new{DuringSecondMinimizeMs=client[RecoveryField.ProbePosted]-client[RecoveryField.ProbeIssued],
                    KeysInOrder=true,ButtonTransitions=client[RecoveryField.ProbeDone],Wheels=client[RecoveryField.TestWakePolls],
                    Peer=client[RecoveryField.LifeClient],Route=host[RecoveryField.Route]});
                Verify("Held-key release, key and button activity during blocked WM_SIZE",true);
                Expect(PostMessage(clientWindow,0x0112,0xf120,0),"Could not restore after key checks.");
                PumpUntil(()=>(client[RecoveryField.AppPhase]&3)==0);

                // Only slow the next receiver desktop check. A fresh wire and a
                // live UI must not make a truly expired key safe to deliver.
                host[RecoveryField.TestTraffic]=0;PumpFor(200);
                keys=client[RecoveryField.TestApplied];
                long otherKeys=client[RecoveryField.TestWakeDisabled];
                Command(host,WindowCommand.HeldPair);
                PumpUntil(()=>client[RecoveryField.TrialAck]==1&&client[RecoveryField.TestApplied]==keys+1);
                client[RecoveryField.TrialStatus]=1;
                Command(host,WindowCommand.DelayedKeys);
                PumpUntil(()=>client[RecoveryField.TestOrderFaults]==1);
                Expect(client[RecoveryField.TrialStatus]==2&&client[RecoveryField.TestD]==0&&
                    client[RecoveryField.TestApplied]==keys+2&&client[RecoveryField.TestWakeDisabled]==otherKeys&&
                    client[RecoveryField.TrialSuppressed]==1&&client[RecoveryField.LifeHold]==0,
                    "Stale stateful input was replayed, misdiagnosed, or left held input.");
                PumpUntil(()=>host[RecoveryField.LifeClient]>0&&host[RecoveryField.LifeClient]!=hostPeer&&
                    client[RecoveryField.LifeClient]>0&&client[RecoveryField.LifeClient]!=clientPeer);
                Expect((host[RecoveryField.Route]&1)==0,"The retired input route was automatically restored.");
                heartbeatSamples.Add(new{StaleStatefulRetired=true,RetiredClientPeer=clientPeer,
                    NewClientPeer=client[RecoveryField.LifeClient],OldKeyReleased=true,OldButtonReleased=true,StaleKeyInjected=false});
                hostPeer=host[RecoveryField.LifeClient];clientPeer=client[RecoveryField.LifeClient];
                Command(host,WindowCommand.EnterRoute);PumpUntil(()=>(host[RecoveryField.Route]&1)!=0);
                route=host[RecoveryField.Route];
                Verify("Expired stateful input requires a fresh authenticated connection and route",true);

                Command(client,WindowCommand.Suspend);
                PumpUntil(()=>(host[RecoveryField.Route]&1)==0);
                Expect(client[RecoveryField.LifeHold]==0&&client[RecoveryField.LifeClient]==clientPeer,"Suspension changed identity or held state.");
                Command(client,WindowCommand.Resume);
                // ReturnLocal inhibits re-entry for 500 ms. Wait for the
                // original peer to become eligible, then respect that fence.
                PumpUntil(()=>host[RecoveryField.LifeClient]==hostPeer);
                PumpFor(600);
                Expect((host[RecoveryField.Route]&1)==0,"Unlock automatically rearmed input.");
                Console.WriteLine("Original peer eligible after unlock, requesting a new crossing.");
                client[RecoveryField.ProbeIssued]=client[RecoveryField.ProbePosted]=0;
                client[RecoveryField.TestLocalHolds]=1;
                Expect(PostMessage(clientWindow,0x0112,0xf020,0),"Could not minimize before snapshot and entry.");
                PumpUntil(()=>client[RecoveryField.ProbeIssued]!=0);
                Command(host,WindowCommand.Snapshot);
                Command(host,WindowCommand.EnterRoute);PumpUntil(()=>(host[RecoveryField.Route]&1)!=0);
                route=host[RecoveryField.Route];
                Command(host,WindowCommand.Wheel);
                PumpUntil(()=>client[RecoveryField.ProbePosted]!=0);
                Expect(client[RecoveryField.TestWakePolls]==1&&client[RecoveryField.TestStop]==0,
                    "Pending layout or collection projection blocked a fresh crossing.");
                heartbeatSamples.Add(new{LayoutBeforeEntry=true,SnapshotBeforeEntry=true,WheelBeforeUiResume=true,Route=route,OriginalPeer=clientPeer});
                Verify("Simulated lock and unlock require fresh entry",true);
                Expect(PostMessage(clientWindow,0x0112,0xf120,0),"Could not restore after snapshot.");
                PumpUntil(()=>(client[RecoveryField.AppPhase]&3)==0);
                // Expired motion must be dropped even though an ordered key
                // sent after the delay should be deliverable on this peer.
                long priorWheels=client[RecoveryField.TestResult];
                client[RecoveryField.TrialStatus]=1;
                Command(host,WindowCommand.Wheel);
                PumpUntil(()=>client[RecoveryField.TrialStatus]==2);
                PumpFor(500);
                Expect(client[RecoveryField.TestResult]==priorWheels,"Expired wheel replayed.");
                Verify("Expired receiver wheel discarded on same route",true);
                host[RecoveryField.TestTraffic]=1;
            }
            // The fixture process owns the cover. Hidden helper HWNDs may
            // legally sit between two visible forms in the Z order.
            Console.WriteLine("Covering Client from the fixture process.");
            Expect(FixtureRect(clientWindow,out var bounds),"Cannot read the fixture window bounds.");
            using(var cover=new Form{TopMost=true,StartPosition=FormStartPosition.Manual,FormBorderStyle=FormBorderStyle.None,
                Bounds=Rectangle.FromLTRB(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom)}){
                cover.Show();cover.BringToFront();
                bool AboveClient(){
                    nint hwnd=clientWindow;
                    for(int i=0;i<128&&hwnd!=0;i++){
                        hwnd=PreviousWindow(hwnd,3);
                        if(hwnd==cover.Handle)return true;
                    }
                    return false;
                }
                PumpUntil(AboveClient);
                Verify("Client behind a different process",true);
                Expect(AboveClient(),"Client resurfaced while receiving input.");
            }
            if(pressureTarget is not null){
                Expect(pressureTarget is "host-main" or "client-main" or "host-files" or "client-files","Unknown pressure target.");
                if(pressureTarget.EndsWith("-files",StringComparison.Ordinal)){
                    Command(host,WindowCommand.Grant);
                    Command(host,WindowCommand.OpenFiles);Command(client,WindowCommand.OpenFiles);
                    PumpUntil(()=>host[RecoveryField.AppWindow]!=0&&client[RecoveryField.AppWindow]!=0);
                }
                var target=pressureTarget.StartsWith("host-",StringComparison.Ordinal)?host:client;
                bool files=pressureTarget.EndsWith("-files",StringComparison.Ordinal);
                var handle=new nint(target[files?RecoveryField.AppWindow:RecoveryField.AppHostWindow]);
                PumpUntil(()=>client[RecoveryField.TestResult]>1);
                long wheels=client[RecoveryField.TestResult];
                long wheelDuringPressure=wheels;
                Expect(PostMessage(handle,WindowPressure.Message,1,0),"Could not post competing UI work.");
                PumpUntil(()=>target[RecoveryField.ProbeIssued]!=0);
                for(int i=0;i<48;i++){
                    if(i>=2&&i<9)
                        Expect(ResizeFixtureWindow(handle,0,0,0,790+i%9*15,620,0x4016),"Could not post a native resize.");
                    pressureSamples.Add(new{
                        At=Environment.TickCount64,Work=target[RecoveryField.ProbeDone],
                        HostPeer=host[RecoveryField.LifeClient],ClientPeer=client[RecoveryField.LifeClient],
                        Wheels=client[RecoveryField.TestResult],
                        HostPump=target==host?target[RecoveryField.TurnSequence]:0,
                        PhysicalQueued=target==host?target[RecoveryField.LocalHead]:0,
                        BrokerPulse=target==host?target[RecoveryField.Broker]:0,
                        Stop=target==host?target[RecoveryField.Stop]:0});
                    if(target[RecoveryField.ProbePosted]==0)wheelDuringPressure=client[RecoveryField.TestResult];
                    Thread.Sleep(12);
                }
                PumpUntil(()=>target[RecoveryField.ProbePosted]!=0);
                long keyBaseline=client[RecoveryField.TestApplied];
                var observedStop=(RecoveryStop)host[RecoveryField.TestBrokerMode];
                if(observedStop!=RecoveryStop.None){
                    PumpUntil(()=>host[RecoveryField.LifeClient]==0&&client[RecoveryField.LifeClient]==0);
                    pressureSamples.Add(new{Stopped=observedStop,HostPeer=host[RecoveryField.LifeClient],
                        ClientPeer=client[RecoveryField.LifeClient],HostProcess=RecoveryChannel.Wait(hp),
                        ClientProcess=RecoveryChannel.Wait(cp),Keys=keyBaseline});
                }
                Verify("Connected "+pressureTarget+" under competing window activity",true);
                Expect(wheelDuringPressure>wheels,"No wheel reached the Client during competing work.");
                Expect(client[RecoveryField.TestResult]>wheels&&client[RecoveryField.TestApplied]>=keyBaseline+2,
                    "Wheel stream or key pair did not continue under window pressure.");
                if(files){
                    foreach(var side in new[]{host,client}){
                        Expect(PostMessage(new nint(side[RecoveryField.AppWindow]),0x0112,0xf060,0),"Could not close Shared Files.");
                        PumpUntil(()=>side[RecoveryField.AppWindow]==0);
                        Verify("Close Shared Files after competing work",true);
                    }
                }
            }
            Cycle(host,hp,"Connected Host",false,true);Cycle(client,cp,"Connected Client",false,true);
            Command(host,WindowCommand.Grant);
            Command(host,WindowCommand.OpenFiles);
            Command(client,WindowCommand.OpenFiles);
            PumpUntil(()=>host[RecoveryField.AppWindow]!=0&&client[RecoveryField.AppWindow]!=0);
            Cycle(host,hp,"Host main with Shared Files open",false,true);
            Cycle(client,cp,"Client main with Shared Files open",false,true);
            Cycle(host,hp,"Host Shared Files",true,true);Cycle(client,cp,"Client Shared Files",true,true);
            Expect(client[RecoveryField.TestResult]>0,"The real broker ring did not deliver the independent fixture wheel stream.");
            HideShow(client,"Connected Client",true);
            for(int i=0;i<3;i++)HideShow(host,"Connected Host",true);
            host[RecoveryField.TestTraffic]=0;
            long queuedKeys=client[RecoveryField.TestApplied];
            if(heartbeatMode=="receiver"){
                PumpFor(180);
                client[RecoveryField.TrialStatus]=4;
                Command(host,WindowCommand.KeyPair);
                PumpUntil(()=>client[RecoveryField.TrialStatus]==5);
            }
            Command(client,WindowCommand.Disconnect);
            PumpUntil(()=>host[RecoveryField.LifeClient]==0&&client[RecoveryField.LifeClient]==0);
            Verify("Client explicit Disconnect",false);
            Command(client,WindowCommand.Connect);
            PumpUntil(()=>host[RecoveryField.LifeClient]>0&&client[RecoveryField.LifeClient]>0);
            if(heartbeatMode=="receiver"){
                Expect(client[RecoveryField.LifeClient]!=clientPeer,"No new identity after explicit Disconnect.");
                PumpFor(600); // same ReturnLocal cooldown after explicit disconnect
                Command(host,WindowCommand.EnterRoute);PumpUntil(()=>(host[RecoveryField.Route]&1)!=0);
                client[RecoveryField.TrialStatus]=6;
                PumpUntil(()=>client[RecoveryField.TrialStatus]==7);
                PumpFor(150);
                Expect(client[RecoveryField.TestApplied]==queuedKeys&&client[RecoveryField.LifeHold]==0,
                    "Old peer input crossed an explicit disconnect.");
                heartbeatSamples.Add(new{OldPeer=clientPeer,NewPeer=client[RecoveryField.LifeClient],LateOldKeyDelivered=false});
                Command(host,WindowCommand.HeldPair);
                PumpUntil(()=>client[RecoveryField.TrialAck]==2&&client[RecoveryField.LifeHold]==1);
                client[RecoveryField.ProbeIssued]=client[RecoveryField.ProbePosted]=0;
                client[RecoveryField.TestLocalHolds]=1;
                Expect(PostMessage(clientWindow,0x0112,0xf020,0),"Could not minimize for transport closure.");
                PumpUntil(()=>client[RecoveryField.ProbeIssued]!=0);
            }
            Command(host,WindowCommand.Disconnect);
            if(heartbeatMode=="receiver"){
                PumpUntil(()=>client[RecoveryField.ProbePosted]!=0);
                Expect(client[RecoveryField.TestStop]==1&&client[RecoveryField.WheelCleanupPending]==1,
                    "Wire closure failed to release held input while minimized.");
                heartbeatSamples.Add(new{WireRetiredDuringMinimize=true,ReleasedBeforeUiResume=true});
            }
            PumpUntil(()=>host[RecoveryField.LifeClient]==0&&client[RecoveryField.LifeClient]==0);
            Verify("Host explicit Disconnect",false);
            foreach(var (wire,process) in new[]{(client,cp),(host,hp)}){
                wire[RecoveryField.TestKind]=(long)WindowCommand.Exit;
                wire[RecoveryField.TestRequest]++;
                PumpUntil(()=>RecoveryChannel.Wait(process)==0);
                Expect(process.ExitCode==0,"Explicit Exit did not complete normally.");
            }
            PumpUntil(()=>job.Active()==0);
            File.WriteAllText(Path.Combine(output,"window-process.json"),JsonSerializer.Serialize(new{
                Passed=rows.Count+localMotionRuns.Count,Failed=0,ExitProcessesSignaled=true,JobEmpty=true,Results=rows,
                PressureTarget=pressureTarget,Pressure=pressureSamples,LocalMotion=localMotionRuns,FileResizes=fileResizeRuns,
                HeartbeatMode=heartbeatMode,Heartbeat=heartbeatSamples,ClientHeartbeatLossLabel=client[RecoveryField.TestD]!=0
            },new JsonSerializerOptions{WriteIndented=true}));
            return 0;
        }catch(Exception e){
            File.WriteAllText(Path.Combine(output,"window-process.json"),JsonSerializer.Serialize(new{
                Passed=rows.Count+localMotionRuns.Count,Failed=1,Error=e.ToString(),Results=rows,
                PressureTarget=pressureTarget,Pressure=pressureSamples,LocalMotion=localMotionRuns,FileResizes=fileResizeRuns,
                HeartbeatMode=heartbeatMode,Heartbeat=heartbeatSamples,ClientHeartbeatLossLabel=client[RecoveryField.TestD]!=0,
                HostStop=(RecoveryStop)host[RecoveryField.TestBrokerMode],HostErrors=host[RecoveryField.LifeFaultEntered],
                ClientErrors=client[RecoveryField.LifeFaultEntered],
                HostUiPollMaxGapMs=host[RecoveryField.TestPasses],ClientUiPollMaxGapMs=client[RecoveryField.TestPasses],
                HostLongestWindowUs=host[RecoveryField.OwnerEntered],HostLongestMessage=host[RecoveryField.UiLastOp],
                HostLongestWindowCpuUs=host[RecoveryField.HookMaxTicks],HostLongestWindow=host[RecoveryField.UiLastDone],
                ClientLongestWindowUs=client[RecoveryField.OwnerEntered],ClientLongestWindowCpuUs=client[RecoveryField.HookMaxTicks],
                ClientLongestMessage=client[RecoveryField.UiLastOp],ClientLongestWindow=client[RecoveryField.UiLastDone]
            },new JsonSerializerOptions{WriteIndented=true}));
            return 1;
        }
    }

    // A single self-posted message at a time. Each slice is bounded so the
    // window can dispatch other queued work even while WM_TIMER is starved.
    private sealed class WindowPressure(RecoveryChannel wire,Func<RecoverySession?> broker,Func<int> wheels)
    {
        internal const int Message=0x8043;
        private long stopAt;
        internal void Process(nint handle,int command)
        {
            long now=Environment.TickCount64;
            if(command==2){
                wire[RecoveryField.ProbeIssued]=now;
                // Fixture only. The broker keeps supplying position samples
                // while this WinForms thread cannot drain the physical ring.
                Thread.Sleep(340);
                wire[RecoveryField.ProbePosted]=Environment.TickCount64;
                return;
            }
            if(command==1){wire[RecoveryField.ProbeIssued]=now;stopAt=now+360;}
            if(now>=stopAt){wire[RecoveryField.ProbePosted]=now;return;}
            long stamp=Stopwatch.GetTimestamp();
            while(Stopwatch.GetElapsedTime(stamp).TotalMicroseconds<1300)Thread.SpinWait(40);
            if(broker()?.Channel is {} ring){
                wire[RecoveryField.TurnSequence]=ring[RecoveryField.Ui];
                wire[RecoveryField.LocalHead]=ring[RecoveryField.PhysicalHead]-ring[RecoveryField.PhysicalTail];
                wire[RecoveryField.Broker]=ring[RecoveryField.Broker];
                wire[RecoveryField.Stop]=(long)ring.Stop;
            }
            else wire[RecoveryField.TestResult]=wheels();
            wire[RecoveryField.ProbeDone]++;
            PostMessage(handle,Message,0,0);
        }
    }

    private sealed class WindowSizeProbe : NativeWindow,IDisposable
    {
        internal long SizeMessages {get;private set;}
        internal long MaxSizeUs {get;private set;}
        private readonly RecoveryChannel wire;
        private readonly int window;
        internal WindowPressure? Pressure {get;set;}
        internal Action? Minimized {get;set;}
        internal WindowSizeProbe(nint handle,RecoveryChannel wire,int window)
        {
            this.wire=wire;this.window=window;
            AssignHandle(handle);
        }
        protected override void WndProc(ref Message message)
        {
            int code=message.Msg;
            if(code==WindowPressure.Message&&Pressure is {} pressure){pressure.Process(Handle,(int)message.WParam);return;}
            if(code is not (5 or 15 or 20 or 24 or 70 or 71 or 133 or 274)){
                base.WndProc(ref message);return;
            }
            long start=Stopwatch.GetTimestamp();
            long cpu=CpuTime();
            base.WndProc(ref message);
            if(code==5&&message.WParam==1)Minimized?.Invoke();
            long us=(long)Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            if(code==5){SizeMessages++;MaxSizeUs=Math.Max(MaxSizeUs,us);}
            if(us>wire[RecoveryField.OwnerEntered]){
                wire[RecoveryField.OwnerEntered]=us;
                wire[RecoveryField.UiLastOp]=code;
                wire[RecoveryField.UiLastDone]=window;
                wire[RecoveryField.HookMaxTicks]=(CpuTime()-cpu)/10;
            }
            if(us>=35000)FlightRecorder.Note(FlightId.WindowAction,window,code,us,(CpuTime()-cpu)/10);
        }
        public void Dispose(){if(Handle!=0)ReleaseHandle();}
        private static long CpuTime()=>FixtureThreadTimes(FixtureCurrentThread(),out _,out _,out long kernel,out long user)
            ?kernel+user:0;
    }

    [DllImport("user32.dll",EntryPoint="GetWindowRect")] private static extern bool FixtureRect(nint handle,out Native.RECT bounds);
    [DllImport("user32.dll",EntryPoint="GetWindow")] private static extern nint PreviousWindow(nint handle,uint command);
    [DllImport("user32.dll",EntryPoint="ShowWindowAsync")] private static extern bool ShowFixtureWindow(nint handle,int command);
    [DllImport("user32.dll",EntryPoint="SetWindowPos")] private static extern bool ResizeFixtureWindow(nint handle,nint z,int x,int y,int w,int h,uint flags);
    [DllImport("kernel32.dll",EntryPoint="GetCurrentThread")] private static extern nint FixtureCurrentThread();
    [DllImport("kernel32.dll",EntryPoint="GetThreadTimes")] private static extern bool FixtureThreadTimes(nint thread,out long created,out long exited,out long kernel,out long user);
}
