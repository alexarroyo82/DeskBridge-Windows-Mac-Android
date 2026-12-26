using System.ComponentModel;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed partial class HostEngine
{
    private RecoverySession? recovery;
    private readonly System.Windows.Forms.Timer physicalPump=new(){Interval=15};
    private BrokerWake? physicalWake;
    private bool pumpingPhysical;
    private bool warnedRecovery;
    private int nativeClipboardDepth;
    private long nextPhysicalDiscardNote;
    private bool UsesRecovery=>os.NativeInput||os.SyntheticRecovery;
    // One opportunity per explicit/startup connection. No saved retry state.
    private bool recoveryAvailable,hadDesktop;
    private readonly InputReceipts inputReceipts=new();
    internal bool RemoteReleaseVerified=>inputReceipts.Neutral;
    private RecoverySession? pendingRestart;
    private Task retiringGrants=Task.CompletedTask;
    private long lastRestartCheck;
    private int restartProgress;
    private bool restartPrepared;

    // No broker, listener or input authority until real UI turns have
    // occurred. Reuse the UI timer and keep the original supervisor ticket.
    private sealed class ArmRequest(bool connect,Func<bool>? permit){
        internal readonly bool Connect=connect;
        internal readonly Func<bool>? Permit=permit;
        internal readonly long Requested=Environment.TickCount64;
        internal long Last;
        internal int Progress;
    }
    private ArmRequest? arm;
    private void RequestArm(bool connect,Func<bool>? permit=null){
        if(disposed||closingFiles||os.Lifecycle?.ExitRequested==true)return;
        if(!connect&&os.Lifecycle?.StartupNotRevoked==false)return;
        arm=new(connect,permit??os.Lifecycle?.PermitSharing());
        physicalPump.Start();
        if(connect)Status("Preparing sharing · Disconnect to cancel");
    }
    private void CancelArm(){
        if(arm==null)return;
        arm=null;
        physicalPump.Stop();
    }
    private void CheckArm(){
        if(arm is not {} request||pumpingPhysical||nativeClipboardDepth!=0)return;
        long now=Environment.TickCount64;
        if(disposed||closingFiles||os.Lifecycle?.ExitRequested==true||request.Permit?.Invoke()==false||
            (!request.Connect&&(paused||suspended||os.Lifecycle?.StartupNotRevoked==false))||
            !os.Interactive()||now-request.Requested>5000){
            CancelArm();
            if(!disposed)Status("Sharing unavailable · check local control before selecting Connect.");
            return;
        }
        // Wait out initial settings presentation. Do not count a long
        // interruption, or any time spent here, as broker progress.
        if(timer.Enabled&&connectionStatusPending!=null){request.Progress=0;return;}
        request.Progress=now-request.Last is >0 and <=200?request.Progress+1:1;
        request.Last=now;
        if(request.Progress<3)return;
        CancelArm();
        if(request.Connect)OpenConnection(false,request.Permit);
        else if(StartRecovery(false,requestedPermit:request.Permit))Preferences();
    }
    private bool EligibleStop(RecoverySession run)=>
        run.Channel.Stop==RecoveryStop.UiExpired&&recoveryAvailable&&network!=null&&hadDesktop&&
        RemoteReleaseVerified&&!Paused&&!disposed&&!closingFiles&&os.Lifecycle?.ExitRequested!=true&&
        !Busy&&captureJobs.Count==0&&nativeClipboardDepth==0&&mobile==null&&
        input is {Enabled:true,NeutralForRestart:true}&&run.OriginalPermit?.Invoke()!=false&&
        (os.SyntheticRecovery||run.OriginalPermit!=null)&&os.Interactive();

    private void CancelRestart(){
        if(pendingRestart==null)return;
        pendingRestart=null;
        FlightRecorder.Note(FlightId.SharingRecovery,3);
    }
    private void CheckRestart(){
        if(pendingRestart is not {} old||pumpingPhysical)return;
        long now=Environment.TickCount64;
        void Refuse(int reason){
            pendingRestart=null;
            FlightRecorder.Note(FlightId.SharingRecovery,4,reason);
            Status("UiExpired · automatic restart unavailable. Check local input and select Connect.");
        }
        if(disposed||closingFiles||recovery!=old||suspended||os.Lifecycle?.ExitRequested==true||
            old.OriginalPermit?.Invoke()==false||network!=null||!os.Interactive()){Refuse(1);return;}
        // This is an expiry on the opportunity, not an extension of any lease.
        if(now-(old.Channel[RecoveryField.Stop]>>16)>5000){Refuse(2);return;}
        if(!old.Shutdown.IsCompleted||!networkTask.IsCompleted||!mobileTask.IsCompleted||!retiringGrants.IsCompleted)return;
        if(!old.CleanUiExit||!networkTask.IsCompletedSuccessfully||!mobileTask.IsCompletedSuccessfully||!retiringGrants.IsCompletedSuccessfully||
            Volatile.Read(ref listening)!=0||Sessions.Any(s=>s.Connection!=null||s.FileGrant!=null)||
            input is not {NeutralForRestart:true}||mobile!=null||Busy||captureJobs.Count!=0){
            Refuse(3);return;
        }
        // Qualify after retirement and credential preparation, never while
        // shutdown is still in progress. The original five-second cap applies.
        if(!restartPrepared){
            try{PrepareConnection();}
            catch(Exception ex){FlightRecorder.Note(FlightId.SharingRecovery,6,ex.HResult);Refuse(6);return;}
            restartPrepared=true;
            return;
        }
        restartProgress=now-lastRestartCheck is >=50 and <=200?restartProgress+1:1;
        lastRestartCheck=now;
        if(restartProgress<3)return;
        // Reject a new physical chord during the owner gap too. This check
        // supplements the broker's positive retirement record, never replaces it.
        if(os.NativeInput){
            for(int key=1;key<=255;key++)if((Native.GetAsyncKeyState(key)&0x8000)!=0){Refuse(4);return;}
        }
        if(!os.Interactive()||old.OriginalPermit?.Invoke()==false||os.Lifecycle?.ExitRequested==true||
            Environment.TickCount64-(old.Channel[RecoveryField.Stop]>>16)>5000){Refuse(5);return;}
        pendingRestart=null;
        FlightRecorder.Note(FlightId.SharingRecovery,5,old.Channel[RecoveryField.BrokerPid]);
        try{ConnectCore(true);}
        catch(Exception ex){
            FlightRecorder.Note(FlightId.SharingRecovery,6,ex.HResult);
            DisconnectCore(false,GrantReason.SharingStopped);paused=true;
            if(input!=null)input.Enabled=false;
            Status("Recovery failed · check pairing and select Connect.");
        }
    }
    internal RecoverySession? RecoveryForTest=>os.SyntheticRecovery?recovery:null;
    private bool SharingLease()=>!UsesRecovery||Volatile.Read(ref recovery)?.Live()==true;
    private long PhysicalRoute=>unchecked((routeGeneration<<1)|(input?.Remote==true?1L:0L));

    private bool StartRecovery(bool explicitStart,bool automatic=false,Func<bool>? requestedPermit=null)
    {
        if(!UsesRecovery)return true;
        var priorPermit=automatic?recovery?.OriginalPermit:null;
        if(automatic&&(recovery?.CleanUiExit!=true||priorPermit?.Invoke()==false))return false;
        if(os.Lifecycle?.CanArm==false||requestedPermit?.Invoke()==false)return false;
        if(!explicitStart&&recovery is null&&os.Lifecycle?.StartupNotRevoked==false)return false;
        if(recovery is {} old){
            if(old.Channel.Stop==RecoveryStop.None)return true;
            if(!explicitStart||!old.CanReplace)return false;
            old.ScheduleDispose();recovery=null;
            input?.Dispose();input=null;
        }
        try {
            // A posted wake can be dispatched while normal window work keeps
            // WM_TIMER pending. Only the same UI owner may drain or pulse.
            physicalWake??=new BrokerWake(RecoveryTick,false,interval:25,overdue:60);
            // A supervisor Stop Sharing ticket can never be recaptured as permission
            // by an automatic replacement, even if it changes during startup.
            recovery=new RecoverySession(os.SyntheticRecovery,automatic?priorPermit:requestedPermit??os.Lifecycle?.PermitSharing(),os.Lifecycle?.Ledger);
            warnedRecovery=false;physicalPump.Start();
            return true;
        }catch(Exception e) when(e is Win32Exception or IOException or UnauthorizedAccessException) {
            StopPhysicalPump();
            Status("Sharing unavailable · independent input owner could not start");
            return false;
        }
    }

    private InputEnvironment BrokeredInput()
    {
        var native=os.Input??new InputEnvironment();
        return new InputEnvironment{Hooks=false,BrokeredLocal=true,Cursor=native.Cursor,Warp=p=>{using var warp=UiOperation(Op.RecenterTagged);native.Warp(p);},Text=native.Text,
            AtRemoteAnchor=os.Input is null
                ? p=>Native.GetCursorPos(out var point)&&point.X==p.X&&point.Y==p.Y
                : p=>native.Cursor()==p,
            PhysicalHold=()=>recovery is {} run&&run.Live()&&run.Channel[RecoveryField.PhysicalHeld]>0,
            Local=packet=>{if((packet.Kind=="wheel"&&mobile==null)||recovery?.Local(packet,PhysicalRoute,mobile)!=true)throw new InvalidOperationException("Sharing lease is unavailable");}};
    }

    private void RecoveryTick()
    {
        if(pumpingPhysical)return;
        pumpingPhysical=true;
        try{DrainPhysical();}
        finally{
            physicalWake?.Completed();
            pumpingPhysical=false;
        }
    }

    private void StopPhysicalPump()
    {
        physicalPump.Stop();
        physicalWake?.Dispose();
        physicalWake=null;
    }

    private void DrainPhysical()
    {
        using var operation=UiOperation(Op.InputPump);
        if(recovery is not {} run||disposed)return;
        var channel=run.Channel;
        if(channel.Stop!=RecoveryStop.None){
            if(warnedRecovery)return;
            warnedRecovery=true;
            StopPhysicalPump();
            bool retry=EligibleStop(run);
            if(channel.Stop==RecoveryStop.UiExpired&&!RemoteReleaseVerified)
                FlightRecorder.Note(FlightId.SharingRecovery,9);
            if(retry)retiringGrants=Task.WhenAll(Sessions.Select(s=>s.FileGrant?.Completion??Task.CompletedTask));
            DisconnectCore(true, GrantReason.SharingStopped);paused=true;
            if(input is not null)input.Enabled=false;
            if(retry){
                pendingRestart=run;
                restartPrepared=false;restartProgress=0;lastRestartCheck=0;
                FlightRecorder.Note(FlightId.SharingRecovery,1,channel[RecoveryField.BrokerPid]);
                Status("UiExpired · sharing stopped. Checking safe restart once. Disconnect to cancel.");
            }else {
                FlightRecorder.Note(FlightId.SharingRecovery,2,channel[RecoveryField.BrokerPid],(int)channel.Stop);
                Status($"Sharing stopped independently · {channel.Stop}. Connect to start a fresh session.");
            }
            return;
        }
        if(nativeClipboardDepth>0)return;
        if(input is not {} router){run.Pulse();return;}
        long features=(router.Enabled?PhysicalInputOwner.Enabled:0)
            |(router.Shortcuts.Enabled?PhysicalInputOwner.ShortcutsEnabled:0)
            |(router.Shortcuts.SoftwareShortcuts?PhysicalInputOwner.SoftwareShortcuts:0)
            |(router.Shortcuts.MiddlePaste?PhysicalInputOwner.MiddlePaste:0)
            |(router.Shortcuts.BatchPastePending?PhysicalInputOwner.BatchPaste:0);
        features|=((long)router.EmergencyKey<<8)|((long)router.Shortcuts.CaptureKey<<16)|((long)router.Shortcuts.PasteKey<<24);
        channel[RecoveryField.Features]=features;
        channel[RecoveryField.Route]=PhysicalRoute;
        for(int i=0;i<64&&channel.Read(out var frame);i++){
            if(channel.Stop!=RecoveryStop.None||!run.Live())return;
            bool current=frame.Route==PhysicalRoute;
            long now=Environment.TickCount64;
            if(!RecoveryChannel.Fresh(frame.Time,now,RecoveryChannel.EventMs)){
                // Motion and wheel frames never change held-input ownership.
                // Consume them without running the router. Every later frame
                // still gets its own freshness and lease checks.
                bool discard=frame.Time>0&&frame.Kind is (BrokerEvent.Move or BrokerEvent.Wheel);
                if(FlightRecorder.Current is {} recorder){
                    if(discard)channel[RecoveryField.StaleFrames]++;
                    if(!discard||now>=nextPhysicalDiscardNote){
                        if(discard)nextPhysicalDiscardNote=now+1000;
                        recorder.Emit(discard?FlightId.PhysicalDiscard:FlightId.PhysicalExpiry,(int)frame.Kind,now-frame.Time,
                            channel[RecoveryField.PhysicalHead]-channel[RecoveryField.PhysicalTail],current?1:0);
                        long window=recorder.LastWindowAction;
                        recorder.Emit(FlightId.PhysicalExpiryContext,frame.Route,operation.EnclosingOperation,
                            os.Lifecycle?.LastCompletedOperation??0,window==0?-1:now-window);
                    }
                }
                if(discard){
                    if(current&&frame.Kind==BrokerEvent.Move)router.FencePhysicalMotion(frame.Route);
                    continue;
                }
                run.Revoke(RecoveryStop.InputExpired);return;
            }
            if(!router.Enabled)continue;
            try {
                if(channel[RecoveryField.FlightEnabled]!=0){channel[RecoveryField.FrameAge]=now-frame.Time;if(!current)channel[RecoveryField.StaleFrames]++;}
                if(frame.Kind==BrokerEvent.Shortcut){if(current)Shortcut((ShortcutAction)frame.A);}
                else router.AcceptPhysical(frame,current);
                channel[RecoveryField.Route]=PhysicalRoute;
            }catch(InvalidOperationException){run.Revoke(RecoveryStop.InputFault);return;}
        }
        // Acknowledges actual input/UI progress, rather than renewing from a
        // worker that would continue to report health if this pump got stuck.
        run.FinishInputPump();
    }

    private ClipboardSnapshot? ReadClipboard()
    {
        nativeClipboardDepth++;
        try{return os.Read(view.Handle);}
        finally{nativeClipboardDepth--;}
    }

    private void RequireSharingLease(RecoverySession? scope)
    {
        if(UsesRecovery&&(!ReferenceEquals(recovery,scope)||scope?.Live()!=true))
            throw new IOException("Sharing lease retired; pending action discarded");
    }
}
