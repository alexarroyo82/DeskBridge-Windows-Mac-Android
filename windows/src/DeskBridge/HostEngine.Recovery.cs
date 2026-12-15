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
    internal RecoverySession? RecoveryForTest=>os.SyntheticRecovery?recovery:null;
    private bool SharingLease()=>!UsesRecovery||Volatile.Read(ref recovery)?.Live()==true;
    private long PhysicalRoute=>unchecked((routeGeneration<<1)|(input?.Remote==true?1L:0L));

    private bool StartRecovery(bool explicitStart)
    {
        if(!UsesRecovery)return true;
        if(os.Lifecycle?.CanArm==false)return false;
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
            recovery=new RecoverySession(os.SyntheticRecovery,os.Lifecycle?.PermitSharing(),os.Lifecycle?.Ledger);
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
            DisconnectCore(true, GrantReason.SharingStopped);paused=true;
            if(input is not null)input.Enabled=false;
            Status($"Sharing stopped independently · {channel.Stop}. Connect to start a fresh session.");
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
