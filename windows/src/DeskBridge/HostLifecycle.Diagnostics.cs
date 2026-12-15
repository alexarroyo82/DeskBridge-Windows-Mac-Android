using System.Diagnostics;

namespace DeskBridge;

internal sealed partial class HostLifecycle
{
    private long probeIssued,nextProbe,lastWait,lastHealth,sequence;
    private bool captured;
    private long nextStatus;
    private long lastObservation;
    private Task<int>? snapshot;
    private int snapshotPid;
    internal bool Armed {get;private set;}
    internal string DiagnosticStatus {get;private set;}="Flight recorder disabled";
    internal bool CanArmSnapshot=>!synthetic&&FlightRecorder.Current is not null&&current is not null&&stopAt==0&&!captured&&snapshot is null;
    internal void Arm(){if(CanArmSnapshot)Armed=true;}
    internal void Disarm()=>Armed=false;
    private void ResetProbe(Generation g){
        probeIssued=nextProbe=lastWait=sequence=0;lastHealth=-1;Armed=false;captured=false;
        FlightRecorder.Note(FlightId.Process,g.Host.Id,g.Host.StartTime.ToUniversalTime().ToFileTimeUtc(),LaunchCount);
    }
    private void ObserveProgress(Generation g,long now,uint wait){
        var log=FlightRecorder.Current;if(log is null)return;
        if(snapshot is {IsCompleted:true} done){
            int result=done.IsCompletedSuccessfully?done.Result:-1;_ =done.Exception;
            // The completion is recorded independently even if the Host exits first.
            if(snapshotPid==g.Host.Id)captureResult=result;snapshot=null;
        }
        if(wait!=258||stopAt!=0){
            if(now-lastWait>=250||wait!=258&&exitedAt==0){
                lastWait=now;
                log.Emit(FlightId.HandleWait,g.Host.Id,wait,stopAt,forceAt);
            }
            if(stopAt!=0||wait!=258)return;
        }
        if(sequence!=0&&g.Wire[RecoveryField.ProbeDone]==sequence&&probeIssued!=0){
            log.Emit(FlightId.Probe,g.Host.Id,sequence,now-probeIssued,g.Wire[RecoveryField.ProbePosted]-probeIssued);
            probeIssued=0;
        }
        if(probeIssued==0&&now>=nextProbe){
            nextProbe=now+1000;probeIssued=now;g.Wire[RecoveryField.ProbeIssued]=++sequence;
        }
        // A suspended supervisor cannot witness the intervening time. Require
        // a fresh uninterrupted interval after wake or supervisor starvation.
        if(lastObservation!=0&&now-lastObservation>HealthMs&&probeIssued!=0){
            probeIssued=now;g.Wire[RecoveryField.ProbeIssued]=++sequence;
        }
        lastObservation=now;
        long age=probeIssued==0?0:now-probeIssued;
        long tickAge=now-g.Wire[RecoveryField.LifeUi];
        bool late=age>=HealthMs;
        bool stalled=age>=log.Options.HangSeconds*1000L&&tickAge>=log.Options.HangSeconds*1000L;
        int health=!everReady&&g.Wire[RecoveryField.UiTid]==0?0:stalled?3:late?2:1;
        if(now>=nextStatus || health!=lastHealth){
            nextStatus=now+3000;
            log.Emit(FlightId.HealthSample,g.Host.Id,health,age,tickAge);
        }
        if(health!=lastHealth){
            lastHealth=health;
            log.Emit(FlightId.Health,g.Host.Id,health,age,tickAge);
            log.Emit(FlightId.LastUi,g.Wire[RecoveryField.UiLastOp],g.Wire[RecoveryField.UiLastDone],g.Wire[RecoveryField.LastOwnerOp],g.Wire[RecoveryField.OwnerEntered]);
        }
        DiagnosticStatus=health switch{0=>"Waiting for Host UI initialization",1=>"Host UI progressing",2=>"Delayed UI dispatch",_=>"Sustained UI stall"};
        if(health==3&&!captured&&snapshot is null){
            captured=true;bool sensitive=Armed&&!synthetic;Armed=false;captureResult=null;
            log.Emit(FlightId.Capture,g.Host.Id,1,sensitive?1:0,(long)age);
            try{
                int pid=snapshotPid=g.Host.Id;
                snapshot=HangSnapshot.Start(g.Host,g.Job,log,(int)g.Wire[RecoveryField.UiTid],sensitive).ContinueWith(t=>{
                    int result=t.IsCompletedSuccessfully?t.Result:t.Exception?.GetBaseException().HResult??-1;
                    log.Emit(FlightId.Capture,pid,2,result);return result;
                },CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
            }catch(Exception e){log.Emit(FlightId.Capture,g.Host.Id,2,e.HResult);captureResult=e.HResult;}
        }
        if(captured)DiagnosticStatus+=snapshot is not null?" · collecting local evidence":captureResult==0?" · evidence recorded":" · capture incomplete";
    }
    private int? captureResult;
}
