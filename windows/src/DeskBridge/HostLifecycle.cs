using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace DeskBridge;

internal enum HostPhase { Stopped, Launching, Starting, Ready, Unresponsive, Stopping, Terminating, OsPending, Blocked, ExitedUnexpectedly }

internal sealed record HostExitEvidence(int Pid, bool Orderly, long StopRequested, long ForceRequested,
    bool? ForceAccepted, int? ForceError, long ExitSignaled, long TreeEmpty, uint NativeWait, int ExitCode);

// Its caller is one coordinator message pump. Worker operations that can wait
// (launch, preflight and termination requests) return to that pump as tasks.
internal sealed partial class HostLifecycle(string store,bool synthetic,bool background,Func<Process,bool>? testTerminate=null) : IDisposable
{
    internal const int HealthMs=1300;
    private sealed record Generation(Process Host, HostJob Job, RecoveryChannel Wire);
    private Generation? current;
    private Task<Generation>? launch;
    private CancellationTokenSource? admission;
    private Task<(bool Accepted,int Error)>? force;
    private Task<bool>? retireTree;
    private Task? releaseFence;
    private bool restoreSharing,restartExpected,unexpected,ownerExit,everReady,stopOnLaunch,stopSharingOnLaunch,exitApplication;
    private long stopAt,forceAt,exitedAt,launchAt,releaseAt;
    private long lastJobSample;
    private const int OsWaitMs=1800;
    private string Fence=>Path.Combine(store,"host-generation.open");
    internal HostPhase Phase {get;private set;}=HostPhase.Stopped;
    internal string Detail {get;private set;}="DeskBridge stopped";
    internal HostExitEvidence? LastExit {get;private set;}
    internal bool CloseRequested {get;private set;}
    internal int Pid=>current?.Host.Id??0;
    internal int LaunchCount {get;private set;}
    internal RecoveryChannel? TestWire=>synthetic?current?.Wire:null;
    internal uint TestWait=>synthetic&&current is {} g?RecoveryChannel.Wait(g.Host):uint.MaxValue;
    internal bool ValidateTestInnerJob()
    {
        if(!synthetic||current is not {} g||g.Job.Active()!=3)return false;
        var rows=GenerationLedger.Read(Fence);
        if(rows.Length!=4)return false;
        foreach(var row in rows){
            using var exact=GenerationLedger.OpenExact(row);
            if(exact is null||g.Job.Contains(exact)!=(row.Role!="supervisor"))return false;
        }
        return true;
    }
    internal void RequestApplicationExit()
    {
        FlightRecorder.Note(FlightId.StopRequest,Pid,3);
        exitApplication=true;restartExpected=false;
        admission?.Cancel();
        if(current is null&&launch is null)CloseRequested=true;
        else Stop(false);
    }

    internal void StopSharing()
    {
        FlightRecorder.Note(FlightId.StopRequest,Pid,1);
        if(current is not {} item){if(launch is not null)stopSharingOnLaunch=true;return;}
        long command=item.Wire[RecoveryField.LifeStopSharing];
        item.Wire[RecoveryField.LifeStopSharing]=command+1;
        Detail="Stop Sharing requested";
    }

    internal void Start()
    {
        if(exitApplication||current is not null||launch is not null)return;
        Phase=HostPhase.Launching;Detail="Checking the previous generation and its resources";
        bool online=restoreSharing;
        var token=(admission=new()).Token;
        launch=Task.Run(()=>Launch(online,token));
    }

    internal void Stop(bool restart)
    {
        if(launch is not null){stopOnLaunch=true;Detail="Stop queued for the generation being launched.";return;}
        if(current is not {} item){if(restart)Start();return;}
        if(Phase==HostPhase.OsPending){Detail="Waiting for Windows to release the exact Host or its job. No replacement started.";return;}
        if(Phase==HostPhase.Blocked&&releaseFence is {IsFaulted:true}){
            releaseFence=null;restartExpected=restart;return;
        }
        if(stopAt!=0)return;
        FlightRecorder.Note(FlightId.StopRequest,Pid,restart?4:2);
        restoreSharing=item.Wire[RecoveryField.LifeSharing]!=0;
        restartExpected=restart;stopAt=Environment.TickCount64;
        StopSharing();item.Wire[RecoveryField.LifeQuit]=1;
        Phase=HostPhase.Stopping;Detail="Sharing revoked · requesting orderly Host shutdown";
    }

    private Generation Launch(bool online,CancellationToken token)
    {
        Directory.CreateDirectory(store);
        GenerationLedger.Claim(Fence,token);
        HostJob? job=null;RecoveryChannel? wire=null;
        try {
            token.ThrowIfCancellationRequested();
            CheckResources(store,synthetic,online);
            token.ThrowIfCancellationRequested();
            FlightRecorder.Note(FlightId.Cleanup,1,Environment.TickCount64);
            job=new HostJob();wire=new RecoveryChannel();
            wire[RecoveryField.LifeRestoreSharing]=online?1:0;
            wire[RecoveryField.LifeSupervisor]=Environment.TickCount64;
            var payload=JsonSerializer.Serialize(new LifecycleBootstrap(Fence,synthetic?store:null));
            var child=wire.Launch("--lifecycle-host",synthetic,process=>{job.Assign(process);GenerationLedger.Add(Fence,process,"host");},payload,quiet:background);
            return new(child,job,wire);
        }catch{
            // An unproven generation leaves its fence in place even if job
            // teardown has been requested. No fresh launch trusts that request.
            try{if(job is null||job.Active()==0)File.Delete(Fence);}
            finally{wire?.Dispose();job?.Dispose();}
            throw;
        }
    }

    private static void CheckResources(string store,bool synthetic,bool online)
    {
        foreach(var relative in new[]{"settings.dpapi","settings.dpapi.tmp",Path.Combine("collection-host","collection.dpapi"),
            Path.Combine("collection-host","collection.dpapi.tmp")}){
            string path=Path.Combine(store,relative);
            // Open without touching contents, and distinguish absence from a
            // sharing violation or denied access.
            try{using var check=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);}
            catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
        var settings=Settings.LoadFrom(store);
        if(settings.Mode!="Host"||!online&&!settings.AutoConnect)return;
        IPAddress address=synthetic?IPAddress.Loopback:IPAddress.Any;
        foreach(int port in settings.MobileEnabled?new[]{settings.Port,settings.MacPort,settings.MobilePort}:new[]{settings.Port,settings.MacPort}){
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){ExclusiveAddressUse=true};
            try{socket.Bind(new IPEndPoint(address,port));}
            catch(SocketException e){throw new IOException($"TCP {port} is still unavailable ({e.SocketErrorCode}).",e);}
        }
    }

    internal void Tick()
    {
        long now=Environment.TickCount64;
        if(launch is {IsCompleted:true} pending){
            launch=null;admission?.Dispose();admission=null;
            try {
                current=pending.GetAwaiter().GetResult();LaunchCount++;launchAt=now;unexpected=false;ownerExit=false;everReady=false;
                ResetProbe(current);Phase=HostPhase.Starting;Detail="Host launched · waiting for application readiness";
                if(stopSharingOnLaunch)StopSharing();
                if(stopOnLaunch)Stop(false);
            }catch(OperationCanceledException) when(exitApplication){
                Phase=HostPhase.Stopped;Detail="Host launch cancelled";
            }catch(Exception e) when(e is Win32Exception or IOException or UnauthorizedAccessException or InvalidDataException) {
                Phase=HostPhase.Blocked;Detail="Launch blocked · "+e.Message;
            }
            stopOnLaunch=stopSharingOnLaunch=false;
            if(exitApplication&&current is null)CloseRequested=true;
        }
        if(current is not {} g)return;
        g.Wire[RecoveryField.LifeSupervisor]=now;
        if(g.Wire[RecoveryField.LifeUserExit]!=0&&!exitApplication)RequestApplicationExit();
        uint wait=RecoveryChannel.Wait(g.Host);
        ObserveProgress(g,now,wait);
        if(wait!=0&&wait!=258){Phase=HostPhase.OsPending;Detail="Cannot verify process exit. Launch blocked.";restartExpected=false;return;}
        if(wait==0){Complete(g,now);return;}
        if(stopAt!=0){
            bool stale=!RecoveryChannel.Fresh(g.Wire[RecoveryField.LifeUi],now,HealthMs);
            if(force is null&&now-stopAt>=(stale?1600:8000)){
                forceAt=now;FlightRecorder.Note(FlightId.ForceRequest,g.Host.Id,now);
                force=Task.Run(()=>{
                    bool accepted=testTerminate is null?RecoveryChannel.TerminateOwnedHost(g.Host):testTerminate(g.Host);
                    int error=accepted?0:Marshal.GetLastWin32Error();
                    FlightRecorder.Note(FlightId.ForceResult,g.Host.Id,accepted?1:0,error,Environment.TickCount64);
                    return (accepted,error);
                });
                Phase=HostPhase.Terminating;Detail="Termination requested for the exact Host · waiting for Windows";
            }else if(force is not null&&now-forceAt>=OsWaitMs){
                Phase=HostPhase.OsPending;restartExpected=false;
                Detail=force.IsCompletedSuccessfully&&!force.Result.Accepted
                    ?$"Windows rejected termination ({force.Result.Error}). Host still present. Launch blocked."
                    :"Host handle still unsignaled. Windows has not completed exit. Launch blocked.";
            }
            return;
        }
        if(g.Wire[RecoveryField.LifeReady]==1&&RecoveryChannel.Fresh(g.Wire[RecoveryField.LifeUi],now,HealthMs)){
            everReady=true;
            if(Phase!=HostPhase.Ready){Phase=HostPhase.Ready;Detail=LaunchCount>1?"DeskBridge restarted · Host ready":"DeskBridge ready";}
            if(g.Wire[RecoveryField.LifeStopSharing]!=0&&Detail=="Stop Sharing requested"&&g.Wire[RecoveryField.LifeSharing]==0)
                Detail="DeskBridge responding · sharing stopped";
        }else if(everReady||now-launchAt>=5000){
            bool responding=RecoveryChannel.Fresh(g.Wire[RecoveryField.LifeUi],now,HealthMs);
            Phase=responding?HostPhase.Starting:HostPhase.Unresponsive;
            Detail=responding?"Host UI responding · configured services have not become ready":"Host UI progress expired · recovery controls available";
        }
    }

    private void Complete(Generation g,long now)
    {
        if(exitedAt==0){
            exitedAt=now;ownerExit=g.Wire[RecoveryField.LifeUserExit]!=0;unexpected=stopAt==0&&!ownerExit;
            if(unexpected)FlightRecorder.Note(FlightId.WorkerExit,g.Host.Id,g.Host.ExitCode,LaunchCount);
            if(unexpected)restoreSharing=g.Wire[RecoveryField.LifeSharing]!=0;
        }
        if(force is {IsCompleted:false}){
            if(now-forceAt>=OsWaitMs){Phase=HostPhase.OsPending;restartExpected=false;Detail="Host exit signaled · termination call still pending. Launch blocked.";}
            return; // Keep the exact handle alive until the worker returns.
        }
        uint active;
        try{active=g.Job.Active();}catch(Win32Exception){Phase=HostPhase.OsPending;restartExpected=false;Detail="Cannot verify job cleanup. Launch blocked.";return;}
        if(active!=0){
            if(now-lastJobSample>500){lastJobSample=now;FlightRecorder.Note(FlightId.Job,g.Host.Id,active,exitedAt,now);}
            if(now-exitedAt>=900&&retireTree is null)retireTree=Task.Run(g.Job.RetireDescendants);
            if(now-exitedAt>=2500){Phase=HostPhase.OsPending;restartExpected=false;Detail="Host exited · Windows still holds the old job. Launch blocked.";}
            return;
        }
        if(retireTree is {IsCompleted:false})return;
        var request=force?.IsCompletedSuccessfully==true?force.Result:((bool Accepted,int Error)?)null;
        if(releaseFence is null){
            LastExit=new(g.Host.Id,force is null&&g.Host.ExitCode==0,stopAt,forceAt,request?.Accepted,request?.Error,exitedAt,now,0,g.Host.ExitCode);
            FlightRecorder.Note(FlightId.Job,g.Host.Id,0,exitedAt,now);
            releaseAt=now;releaseFence=Task.Run(()=>File.Delete(Fence));
        }
        if(!releaseFence.IsCompleted){
            if(now-releaseAt>=OsWaitMs){Phase=HostPhase.Blocked;restartExpected=false;Detail="Exited · storage has not released the generation fence.";}
            return;
        }
        if(releaseFence.IsFaulted){
            _=releaseFence.Exception;
            Phase=HostPhase.Blocked;restartExpected=false;Detail="Exited but the generation fence could not be cleared. Launch blocked.";return;
        }
        g.Host.Dispose();g.Job.Dispose();g.Wire.Dispose();current=null;
        stopAt=forceAt=exitedAt=releaseAt=0;force=null;retireTree=null;releaseFence=null;
        Phase=unexpected?HostPhase.ExitedUnexpectedly:HostPhase.Stopped;
        Detail=unexpected?"Host exited unexpectedly · Restart is available":"Host and its generation exited";
        if(ownerExit||exitApplication)CloseRequested=true;
        bool relaunch=restartExpected&&!CloseRequested;restartExpected=false;if(relaunch)Start();
    }

    public void Dispose()
    {
        if(current is {} running){running.Job.Dispose();running.Host.Dispose();running.Wire.Dispose();}
        if(launch is {} task)_=task.ContinueWith(t=>{
            if(t.IsCompletedSuccessfully){t.Result.Job.Dispose();t.Result.Host.Dispose();t.Result.Wire.Dispose();}
        },TaskScheduler.Default);
    }
}
