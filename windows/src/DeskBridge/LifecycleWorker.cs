namespace DeskBridge;

internal sealed record LifecycleBootstrap(string Ledger,string? LabRoot);

internal sealed class LifecycleWorker(RecoveryChannel wire,string ledger) : IDisposable
{
    private readonly System.Windows.Forms.Timer timer=new(){Interval=45};
    private bool quitting,initialReady,requireSharing;
    private System.Threading.Timer? probe;
    private int posted;
    internal (long,long) Enter(Op op){
        var prior=(wire[RecoveryField.LastOwnerOp],wire[RecoveryField.OwnerEntered]);
        wire[RecoveryField.LastOwnerOp]=(long)op;wire[RecoveryField.OwnerEntered]=Environment.TickCount64;return prior;
    }
    internal void Leave(Op op,(long,long) previous){
        wire[RecoveryField.UiLastOp]=(long)op;wire[RecoveryField.UiLastDone]=Environment.TickCount64;
        wire[RecoveryField.LastOwnerOp]=previous.Item1;wire[RecoveryField.OwnerEntered]=previous.Item2;
    }
    internal long LastCompletedOperation=>wire[RecoveryField.UiLastOp];
    internal bool CanArm=>wire[RecoveryField.LifeQuit]==0&&RecoveryChannel.Fresh(wire[RecoveryField.LifeSupervisor],Environment.TickCount64,5000);
    internal bool ExitRequested=>wire[RecoveryField.LifeUserExit]!=0||wire[RecoveryField.LifeQuit]!=0;
    internal bool StartupNotRevoked=>wire[RecoveryField.LifeStopSharing]==0;
    internal bool RestoreSharing=>wire[RecoveryField.LifeRestoreSharing]!=0;
    internal string Ledger=>ledger;
    internal Func<bool> PermitSharing()
    {
        long ticket=wire[RecoveryField.LifeStopSharing];
        return ()=>CanArm&&wire[RecoveryField.LifeStopSharing]==ticket;
    }
    internal void Attach(SettingsForm view,Settings settings,Action? step=null)
    {
        requireSharing=settings.AutoConnect||RestoreSharing;
        wire[RecoveryField.UiTid]=FlightRecorder.GetCurrentThreadId();
        if(FlightRecorder.Current is not null){
            probe=new System.Threading.Timer(_=>{
                long ticket=wire[RecoveryField.ProbeIssued];
                if(ticket==wire[RecoveryField.ProbeDone]||Interlocked.CompareExchange(ref posted,1,0)!=0)return;
                try{
                    wire[RecoveryField.ProbePosted]=Environment.TickCount64;
                    view.BeginInvoke(()=>{wire[RecoveryField.ProbeDone]=ticket;Volatile.Write(ref posted,0);});
                }catch(InvalidOperationException){Volatile.Write(ref posted,0);}
            },null,100,100);
        }
        view.OwnerExit=()=>wire[RecoveryField.LifeUserExit]=1;
        timer.Tick+=(_,_)=>{
            var engine=view.Engine;
            if(engine is null||view.IsDisposed)return;
            if(engine.UiProgressAllowed)wire[RecoveryField.LifeUi]=Environment.TickCount64;
            wire[RecoveryField.LifeSharing]=engine.Started?1:0;
            bool ready=engine.StartupReady(initialReady||!StartupNotRevoked?engine.Started:requireSharing);
            if(ready)initialReady=true;
            wire[RecoveryField.LifeReady]=ready?1:0;
            if(!CanArm&&!quitting){quitting=true;view.Exit(fromRecovery:true);}
            else if(!quitting)step?.Invoke();
        };
        timer.Start();
    }
    public void Dispose(){probe?.Dispose();timer.Dispose();}
}

internal static class LifecycleTray
{
    // The real owner and the disposable qualification both use this loop.
    internal static int Run(bool background,string? labRoot=null,RecoveryChannel? labWire=null)
    {
        Environment.SetEnvironmentVariable("DESKBRIDGE_FLIGHT_STARTED",Environment.TickCount64.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Environment.SetEnvironmentVariable("DESKBRIDGE_FLIGHT_RUN",Guid.NewGuid().ToString("N"));
        FlightRecorder.Start(labRoot??Settings.Folder,FlightRole.Supervisor);
        using var manager=new HostLifecycle(labRoot??Settings.Folder,labRoot is not null,background);
        using var app=new ApplicationContext();
        using var closeWindow=new LifetimeWindow(manager.RequestApplicationExit);
        using var menu=labWire is null?new ContextMenuStrip():null;
        using var tray=menu is null?null:new NotifyIcon{Text="DeskBridge Recovery",Icon=SystemIcons.Warning,ContextMenuStrip=menu,Visible=true};
        var status=new ToolStripMenuItem(manager.Detail){Enabled=false};
        menu?.Items.Add(status);
        var health=menu?.Items.Add("Diagnostic status");
        if(health is not null)health.Enabled=false;
        var arm=menu?.Items.Add("Arm one sensitive snapshot for this Host…",null,(_,_)=>{
            if(manager.Armed){manager.Disarm();return;}
            if(MessageBox.Show("Allow one local stack minidump if this exact Host stops responding? It can contain typed text, clipboard data and secrets. Capture can briefly pause the Host. Sharing and restart remain under your control.","DeskBridge sensitive diagnostics",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)manager.Arm();
        });
        menu?.Items.Add("Diagnostics…",null,(_,_)=>DiagnosticsView.Open(labRoot??Settings.Folder));
        var stopSharing=menu?.Items.Add("Stop Sharing",null,(_,_)=>manager.StopSharing());
        var stop=menu?.Items.Add("Stop DeskBridge",null,(_,_)=>manager.Stop(false));
        var restart=menu?.Items.Add("Restart DeskBridge",null,(_,_)=>manager.Stop(true));
        var exit=menu?.Items.Add("Exit Recovery",null,(_,_)=>manager.RequestApplicationExit());
        using var timer=new System.Windows.Forms.Timer{Interval=50};
        void Update()
        {
            manager.Tick();status.Text=manager.Detail;
            if(health is not null)health.Text=manager.DiagnosticStatus;
            if(arm is not null){arm.Enabled=manager.CanArmSnapshot;arm.Text=manager.Armed?"Disarm sensitive snapshot":"Arm one sensitive snapshot for this Host…";}
            if(tray is not null)tray.Text="DeskBridge Recovery · "+manager.Phase;
            if(menu is not null){
                bool ownsHost=manager.Pid!=0;
                stopSharing!.Enabled=ownsHost;stop!.Enabled=ownsHost;
                restart!.Enabled=manager.Phase is HostPhase.Stopped or HostPhase.Blocked or HostPhase.Ready or HostPhase.Unresponsive;
                restart.Text=ownsHost?"Restart DeskBridge":"Retry Host launch";
                exit!.Text=ownsHost?"Exit DeskBridge":"Exit Recovery";
            }
            if(labWire is not null){
                labWire[RecoveryField.LifeReady]=manager.Phase==HostPhase.Ready?1:0;
                labWire[RecoveryField.AppPhase]=(long)manager.Phase;
                labWire[RecoveryField.AppWindow]=closeWindow.Handle.ToInt64();
                if(manager.Phase==HostPhase.Ready&&labWire[RecoveryField.AppInnerMembership]==0)
                    labWire[RecoveryField.AppInnerMembership]=manager.ValidateTestInnerJob()?1:0;
                if(manager.TestWire is {} child){
                    labWire[RecoveryField.AppHostWindow]=child[RecoveryField.AppHostWindow];
                    labWire[RecoveryField.LifeClient]=child[RecoveryField.LifeClient];
                    child[RecoveryField.TestTraffic]=labWire[RecoveryField.TestTraffic];labWire[RecoveryField.TestTrafficDone]=child[RecoveryField.TestTrafficDone];
                    child[RecoveryField.LifeFault]=labWire[RecoveryField.LifeFault];
                    labWire[RecoveryField.LifeFaultEntered]=child[RecoveryField.LifeFaultEntered];
                    labWire[RecoveryField.LifeIo]=child[RecoveryField.LifeIo];
                    if(labWire[RecoveryField.LifeHold]==1)child[RecoveryField.LifeHold]=1;
                    if(labWire[RecoveryField.LifeHold]==3&&child[RecoveryField.LifeHold]!=4)child[RecoveryField.LifeHold]=3;
                    if(child[RecoveryField.LifeHold]==2)labWire[RecoveryField.LifeHold]=2;
                }
            }
            // Windows' external termination provides no reliable owner-intent
            // flag. An uncommanded Host exit ends the app without respawning.
            if(manager.CloseRequested||manager.Phase==HostPhase.ExitedUnexpectedly)app.ExitThread();
        }
        if(menu is not null)menu.Opening+=(_,_)=>Update();timer.Tick+=(_,_)=>Update();
        manager.Start();Update();timer.Start();Application.Run(app);return 0;
    }

    private sealed class LifetimeWindow : NativeWindow,IDisposable
    {
        private readonly Action close;
        internal LifetimeWindow(Action close){this.close=close;CreateHandle(new CreateParams{Caption="DeskBridge Recovery"});}
        protected override void WndProc(ref Message message)
        {
            if(message.Msg==0x10){close();message.Result=0;return;}
            base.WndProc(ref message);
        }
        public void Dispose()=>DestroyHandle();
    }
}
