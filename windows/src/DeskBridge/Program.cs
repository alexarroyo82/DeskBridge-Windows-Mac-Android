using System.Runtime.InteropServices;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try{return Run(args);}
        finally{
            var recorder=FlightRecorder.Current;
            if(recorder is not null){
                recorder.Dispose();
                try{recorder.Completion.Wait(600);}catch(AggregateException){}
            }
        }
    }
    private static int Run(string[] args)
    {
        bool fixture=Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")=="1";
        if(args is ["--endpoint-test",var ep]&&fixture&&ClipboardPipelineTests.PrivateEndpointDesktop())return SettingsForm.TestEndpoint(ep);
        if(args is ["--visibility-test",var outputBar]&&fixture)return ClipboardPipelineTests.RunBarVisibility(outputBar);
        if(args is ["--toolbar-test",var toolbarOutput]&&fixture)return ClipboardPipelineTests.RunToolbar(toolbarOutput);
        if(args is ["--capture-route-test",var captureRoot,var captureMode] && captureMode is "normal" or "motion" or "press" or "bulk" or "large"
            or "local-0" or "local-6" or "local-12" or "surface-0" or "surface-6" or "surface-12"
            or "surface-20" or "local-20" or "surface-20-control" or "local-20-control"
            or "paste-0" or "paste-6" or "paste-12" or "paste-20" or "fifteen-6" or "twenty-6" or "cache-20"
            or "paste-6-cpu" or "paste-12-cpu" or "paste-20-cpu" or "surface-12-cpu-control" or "surface-20-cpu-control"
            or "paste-12-burst" or "surface-12-burst-control" or "paste-20-burst" or "surface-20-burst-control"
            or "loss-0-control" or "loss-12-burst-control" or "loss-20-burst-control"
            or "recover-ui" or "recover-wire" or "recover-lock" or "recover-stop" or "recover-pending"
            or "recover-limit" or "recover-supervisor" or "recover-released"
            or "turn-cancel" or "turn-ticket" or "turn-start" or "turn-stop" or "turn-cpu" or "recover-projection" or "recover-projection-order" or "recover-proof" or "recover-missing" or "recover-legacy" or "recover-newhold"
            or "recover-crossed" or "recover-rapid" or "recover-afterlock"
            or "recover-budget" or "recover-clientlock" or "recover-auth" or "recover-manual"
            or "surface-6-screen" or "local-6-screen" or "surface-watchdog"
            or "surface-0-wide-control" or "surface-12-wide-burst-control")
            return fixture?ClipboardPipelineTests.RunCaptureRoute(captureRoot,captureMode):64;
        if(args is ["--window-continuity-test",var windowOutput])
            return fixture?ClipboardPipelineTests.RunWindowContinuity(windowOutput):64;
        if(args is ["--physical-expiry-test",var physicalOutput])
            return fixture?ClipboardPipelineTests.RunPhysicalExpiry(physicalOutput):64;
        if(args is ["--host-monitor-route-test",var monitorOutput])
            return fixture?ClipboardPipelineTests.RunHostMonitorRoutes(monitorOutput):64;
        if(args is ["--window-process-test",var windowProcessOutput])
            return fixture?ClipboardPipelineTests.RunWindowProcesses(windowProcessOutput):64;
        if(args is ["--window-test-endpoint","--synthetic"] && fixture)
            return ClipboardPipelineTests.RunWindowEndpoint();
        if(args is ["--batch-recovery-test",var batchOutput,var phase] && phase is "baseline" or "candidate")
            return fixture?ClipboardPipelineTests.RunBatchRecovery(batchOutput,phase):64;
        if(args is ["--layout-view-test",var layoutOutput])
            return fixture?ClipboardPipelineTests.RunLayoutView(layoutOutput):64;
        if(fixture && args is ["--wheel-retirement-test",var wheelReport])
            return WheelRetirementTests.Run(wheelReport);
        if(fixture && args is ["--grant-route-test",var dir,var expectation] && expectation is "baseline" or "fixed")
            return ClipboardPipelineTests.GrantRouteFixture(dir,expectation=="fixed");
        if(fixture && args is ["--broker-qualification",var evidenceRoot]){
            ApplicationConfiguration.Initialize();
            return BrokerQualification.Run(evidenceRoot);
        }
        if(fixture && args is ["--broker-matrix",var root]){
            ApplicationConfiguration.Initialize();
            return ClipboardPipelineTests.BrokerMatrix(root);
        }
        if(fixture && args is ["--personal-transfer-test",var location,var strategy,var mib] && int.TryParse(mib,out var size))
            return PersonalTransferQualification.Run(location,strategy,size).GetAwaiter().GetResult();
        if(fixture && args is ["--pool-test",var poolRoot])return PoolQualification.Run(poolRoot).GetAwaiter().GetResult();
        if(fixture && args is ["--pool-interrupted-owner",var isolatedRoot])return PoolQualification.InterruptedOwner(isolatedRoot);
        if(fixture && args is ["--pool-traffic-test",var trafficRoot])return ClipboardPipelineTests.PoolTraffic(trafficRoot);
        if(args is ["--flight-test",var report])return FlightTests.Run(report);
        if(args is ["--flight-metadata"] && Console.IsInputRedirected)return HangSnapshot.Child(false);
        if(args is ["--flight-snapshot"] && Console.IsInputRedirected && !fixture)return HangSnapshot.Child(true);
        if(fixture&&(args.Length==0||args[0] is "--background" or "--flight-snapshot" or "--pipeline-native-test" or "--batch-report" or "--connection-report" or "--diagnostics" or "--recovery-clipboard-exercise"))return 64;
        if(fixture&&args.Length>0&&args[0] is "--recovery-coordinator" or "--recovery-broker" or "--lifecycle-host" && !args.Contains("--synthetic"))return 64;
        if(args.Length is >=1 and <=3&&args[0] is "--recovery-coordinator" or "--recovery-broker" or "--lifecycle-host"){
            if(args.Skip(1).Any(a=>a is not ("--synthetic" or "--quiet")))return 64;
            try {
                ApplicationConfiguration.Initialize();
                bool synthetic=args.Contains("--synthetic"),quiet=args.Contains("--quiet");
                // The worker has lease readers that can outlive its message
                // pump. The OS closes this capability when the worker exits.
                if(args[0]=="--lifecycle-host")return RunWorker(RecoveryChannel.OpenChild(),synthetic,quiet);
                using var channel=RecoveryChannel.OpenChild();
                return args[0]=="--recovery-broker"?new PhysicalInputOwner(channel,synthetic).Run():RecoveryCoordinator.Run(channel,synthetic,quiet,Console.ReadLine());
            }catch(Exception e) when(e is IOException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){return 65;}
        }
        if(args.Length==4&&args[0]=="--lifecycle-test")return ClipboardPipelineTests.RunLifecycleTests(args[1],args[2],args[3]);
        if(args.Length==4&&args[0]=="--application-exit-test")return ClipboardPipelineTests.RunApplicationExitTests(args[1],args[2],args[3]);
        if(args.Length==2&&args[0]=="--owner-boundary-review")return ClipboardPipelineTests.OwnerBoundaryReview(args[1]);
        if(args.Length==2&&args[0]=="--exit-test-supervisor"&&args[1]=="--synthetic"){
            using var wire=RecoveryChannel.OpenChild();
            var folder=Console.ReadLine()??throw new InvalidDataException("Missing disposable test store");
            ApplicationConfiguration.Initialize();return LifecycleTray.Run(true,folder,wire);
        }
        if(args.Length==4&&args[0]=="--recovery-test")return ClipboardPipelineTests.RunRecovery(args[1],args[2],args[3]);
        if(args.Length==1&&args[0]=="--recovery-clipboard-exercise"){
            if(Environment.GetEnvironmentVariable("DESKBRIDGE_RECOVERY_TEST_VM")!="DISPOSABLE-GUEST")return 64;
            ApplicationConfiguration.Initialize();
            using var exercise=new RecoveryClipboardExercise();Application.Run(exercise);return 0;
        }
        if(args.Length==1&&args[0]=="--recovery-test-pulse"){
            using var channel=RecoveryChannel.OpenChild();
            while(channel.Stop==RecoveryStop.None){channel[RecoveryField.Ui]=Environment.TickCount64;Thread.Sleep(15);}
            return 0;
        }
        if(args.Length==2&&args[0]=="--mobile-test")return MobileFeatureTests.Run(args[1]);
        if(args.Length==6&&args[0]=="--host-qualification")return ClipboardPipelineTests.QualifyHost(args);
        if(args.Length==6&&args[0]=="--communication-trace")return ClipboardPipelineTests.RunCommunicationTrace(args);
        if(args.Length==2&&args[0]=="--mobile-network-test")return ClipboardPipelineTests.RunMobile(args[1]);
        if(args.Length==2&&args[0]=="--mobile-reliability-test")return ClipboardPipelineTests.RunMobileReliability(args[1]);
        if(args.Length==2&&args[0]=="--mobile-interop-host")return ClipboardPipelineTests.ServeInterop(args[1]);
        if(args.Length==2&&args[0]=="--three-device-test")return ClipboardPipelineTests.RunThree(args[1]);
        if(args.Length==2&&args[0] is "--batch-report" or "--connection-report") {try {DiagnosticReport.Create(Settings.Folder,args[1]);return 0;}catch(IOException) {return 1;}catch(UnauthorizedAccessException) {return 1;}}
        if(args.Length==2&&args[0] is "--pipeline-test" or "--pipeline-native-test")return ClipboardPipelineTests.Run(args[1],args[0]=="--pipeline-native-test");
        if(args.Length==2&&args[0]=="--isolated-clipboard-test")return IsolatedClipboardTests.Run(args[1]);
        ApplicationConfiguration.Initialize();
        // Validation modes never create tray icons, hooks, listeners, startup entries, or runtime settings.
        if(args.Length==2 && args[0]=="--self-test")return SafeTests.Run(args[1]);
        if(args.Length==2 && args[0]=="--render-layouts") {UiFeatureTests.Render(args[1]);return 0;}
        if(args.Length==2 && args[0]=="--diagnostics") {
            byte[] original=System.Text.Encoding.UTF8.GetBytes("DeskBridge DPAPI roundtrip 日本語");
            bool dpapi=original.SequenceEqual(Protection.Unprotect(Protection.Protect(original)));
            var result=new {Windows=OperatingSystem.IsWindows(),Architecture=RuntimeInformation.ProcessArchitecture.ToString(),InputStructSize=Marshal.SizeOf<Native.INPUT>(),DpapiRoundtrip=dpapi,Displays=Native.Displays(),HooksInstalled=false,InputInjected=false,ClipboardAccessed=false};
            File.WriteAllText(args[1],JsonSerializer.Serialize(result,new JsonSerializerOptions {WriteIndented=true}));return dpapi&&Marshal.SizeOf<Native.INPUT>()==40?0:1;
        }
        if(args.Length==2 && args[0]=="--render-preview") {
            var s=new Settings {Mode="Host",PairingCode="DB1."+new string('A',64)+"."+new string('B',64)};
            using var f=new SettingsForm(s,true);
            var displays=new List<DisplayInfo> {new("DEMO1","Desktop · Display 1",new(0,0,2560,1440),120,120,true),new("DEMO2","Desktop · Display 2",new(-1920,0,1920,1080),96,96,false)};
            f.Arrangement.SetDisplays(displays,new("SURFACE","Surface · Display 1",new(0,0,2880,1920),192,192,true),s);
            // Render the detached content panel; no Form.Show/foreground window is involved.
            using var content=f.Controls[0];f.Controls.Remove(content);content.Dock=DockStyle.None;content.Size=f.ClientSize;
            content.CreateControl();content.PerformLayout();using var bitmap=new Bitmap(content.Width,content.Height);content.DrawToBitmap(bitmap,new Rectangle(Point.Empty,content.Size));bitmap.Save(args[1]);return 0;
        }
        if(fixture || !(args.Length==0 || args is ["--background"]))return 64;
        if(Mutex.TryOpenExisting(@"Local\DeskBridge-"+Environment.UserName,out var oldMutex)) {oldMutex.Dispose();MessageBox.Show("Another DeskBridge instance is running.","DeskBridge 2.2");return 1;}
        using var mutex=new Mutex(true,@"Local\DeskBridge2-"+Environment.UserName,out bool first);
        if(!first) {MessageBox.Show("DeskBridge is already running. Use the DeskBridge or DeskBridge Recovery tray icon.","DeskBridge");return 0;}
        return LifecycleTray.Run(args.Contains("--background"));
    }

    private static int RunWorker(RecoveryChannel channel,bool synthetic,bool background)
    {
        var payload=JsonSerializer.Deserialize<LifecycleBootstrap>(Console.ReadLine()??throw new InvalidDataException("Missing worker bootstrap"))
            ??throw new InvalidDataException("Invalid worker bootstrap");
        FlightRecorder.Start(Path.GetDirectoryName(payload.Ledger)!,FlightRole.Host);
        using var lifecycle=new LifecycleWorker(channel,payload.Ledger);
        if(synthetic){
            string root=payload.LabRoot??throw new InvalidDataException("Missing disposable settings root");
            return ClipboardPipelineTests.RunLifecycleWorker(channel,lifecycle,root);
        }
        try {
            var settings=Settings.Load();
            if(settings.Mode=="Host") {using var cert=settings.HostCertificate();}
            using var view=new SettingsForm(settings);_=view.Handle;
            using var engine=new Controller(settings,view,new ControllerServices {Lifecycle=lifecycle});view.Engine=engine;view.CreateTray();
            lifecycle.Attach(view,settings);
            Application.ApplicationExit+=(_,_)=>view.Engine?.Dispose();
            Application.ThreadException+=(_,e)=> {FlightRecorder.Note(FlightId.Exception,e.Exception.HResult,FlightRecorder.GetCurrentThreadId());view.Engine?.Disconnect();MessageBox.Show("Sharing stopped safely: "+e.Exception.Message,"DeskBridge");};
            if(settings.AutoConnect||lifecycle.RestoreSharing){
                if(settings.Mode=="Client"&&(!settings.ValidPort(settings.Port)||!Settings.ValidAddress(settings.Host)))
                    view.ConnectionChanged("Check the saved Host address and TCP port before connecting.",false);
                else engine.Connect();
            }
            if(background)Application.Run();else Application.Run(view);
            return 0;
        } catch(Exception e) {MessageBox.Show("DeskBridge could not start: "+e.Message+"\nSaved configuration was preserved.","DeskBridge",MessageBoxButtons.OK,MessageBoxIcon.Error);return 1;}
    }
}
