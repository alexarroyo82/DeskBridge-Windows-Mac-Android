using System.Net;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed partial class HostEngine
{
    private CancellationTokenSource? mobileNetwork;
    private Task mobileTask=Task.CompletedTask;
    private MobileListener? mobileListener;
    private PoolBoundary.Binding[]? mobileBindings;
    private readonly MobileDiagnostics mobileDiagnostics;
    private MobileControllerSession? mobile;
    private string mobileCode="",mobileNotice="",mobileCertificate="";
    private int mobilePort;
    private readonly SemaphoreSlim mobileUiSlots=new(4);
    private Action? mobilePost;
    private int mobilePostPending;
    internal InputCapture? RouterForTest=>input;
    internal bool MobileConnected=>mobile is {Ready:true,Retired:false}&&mobile.Connection.Connected;
    internal MobileListener? MobileListenerForTest=>mobileListener;
    internal int MobilePendingUiForTest=>4-mobileUiSlots.CurrentCount+Volatile.Read(ref mobilePostPending);
    private void MobileStatus(string message){
        if(timer.Enabled)mobileStatusPending=message;
        else if(!disposed)view.MobileStatus(message);
    }
    private void UpdateMobileListener()
    {
        if(network is null||network.IsCancellationRequested||!settings.MobileEnabled||!SharingLease() || (os.ListenAddress.Equals(IPAddress.Any)&&mobileBindings is null)){StopMobile();return;}
        if(mobileNetwork is not null&&!mobileTask.IsCompleted&&mobileCode==settings.MobilePairingCode&&mobilePort==settings.MobilePort&&mobileCertificate==settings.Certificate)return;
        StopMobile();mobileCode=settings.EnsureMobilePairing();mobilePort=settings.MobilePort;mobileCertificate=settings.Certificate;
        // The recovery token is cancelled asynchronously off the input UI.
        var scope=recovery;
        mobileNetwork=CancellationTokenSource.CreateLinkedTokenSource(network.Token);
        var owner=mobileNetwork;string certificate=mobileCertificate;
        mobileListener=new(mobilePort,mobileCode,()=>PeerConnection.LoadCertificate(Convert.FromBase64String(certificate)),os.ListenAddress,os.MobileNetwork,
            (connection,ct)=>ServeMobile(connection,owner,ct,scope),(kind,error,count)=>{
                mobileDiagnostics.Record(kind,error,count);
                FlightRecorder.Note(FlightId.Listener,3,(int)kind,error?.HResult??0,count);
                if(kind is MobileEvent.ListenerReady or MobileEvent.ListenerFault or MobileEvent.NoPrivateAddress)
                    PostMobile(()=>{if(mobileNetwork==owner&&!MobileConnected)MobileStatus(kind==MobileEvent.ListenerReady?"Mobile waiting · TCP "+mobilePort:"Mobile listener retrying — see mobile connection diagnostics");});
            },owner.Token,mobileBindings);
        mobileTask=mobileListener.Completion;
        MobileStatus("Mobile listener starting");
    }
    private void StopMobile()
    {
        pairingWindow?.Close();var old=mobileNetwork;mobileNetwork=null;
        mobileListener?.Dispose();mobileListener=null;
        if(old is not null)_=Task.Run(()=>{try{old.Cancel();}catch(ObjectDisposedException){}finally{old.Dispose();}});
        if(mobile is {} session){session.Close();CleanupRetiredMobile();}
        MobileStatus(settings.MobileEnabled?"Mobile offline":"Mobile disabled");
    }
    private void CleanupRetiredMobile()
    {
        if(mobile is not {Retired:true} session)return;
        try{input?.ReleaseMobile();}
        catch(InvalidOperationException){mobileNotice="Windows rejected input cleanup";}
        finally{session.Keys.Clear();if(mobile==session)mobile=null;}
        mobileDiagnostics.Record(MobileEvent.SessionRetired);
    }
    // Fire-and-forget cleanup is guarded by the session/generation in its action.
    // Bounded network admission never waits for this queue to drain.
    private void PostMobile(Action action)
    {
        if(disposed||view.IsDisposed)return;
        Interlocked.Exchange(ref mobilePost,action);ScheduleMobilePost();
    }
    private void ScheduleMobilePost()
    {
        if(Interlocked.CompareExchange(ref mobilePostPending,1,0)!=0)return;
        try{view.BeginInvoke(()=>{
            try{var action=Interlocked.Exchange(ref mobilePost,null);if(!disposed){CleanupRetiredMobile();action?.Invoke();}}
            catch(Exception e){mobileDiagnostics.Record(MobileEvent.SessionFault,e);}
            finally{Volatile.Write(ref mobilePostPending,0);if(Volatile.Read(ref mobilePost) is not null)ScheduleMobilePost();}
        });}catch(InvalidOperationException){Interlocked.Exchange(ref mobilePost,null);Volatile.Write(ref mobilePostPending,0);}
    }
    private async Task MobileUI(Action action,CancellationToken token,string path="mobile dispatch")
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(1000));
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel=deadline.Token.Register(()=>done.TrySetCanceled(deadline.Token));
        if(disposed||view.IsDisposed)throw new OperationCanceledException();
        if(!mobileUiSlots.Wait(0)){mobileDiagnostics.Record(MobileEvent.UiTimeout);throw new IOException("Mobile UI admission full");}
        var trace=os.CommunicationTrace?.Post(path);
        var queued=FlightRecorder.Measure(Op.UiQueue);
        try{view.BeginInvoke(()=>{
            queued.Dispose();using var operation=UiOperation(Op.MobileDispatch);trace?.Start();
            var previous=SynchronizationContext.Current;
            try{if(deadline.IsCancellationRequested){os.CommunicationTrace?.Skipped();done.TrySetCanceled();return;}SynchronizationContext.SetSynchronizationContext(uiContext);if(!disposed)action();done.TrySetResult();}
            catch(Exception e){trace?.Fault();done.TrySetException(e);}
            finally{SynchronizationContext.SetSynchronizationContext(previous);mobileUiSlots.Release();trace?.Finish();}
        });}catch(InvalidOperationException){queued.Dispose();mobileUiSlots.Release();trace?.Finish();done.TrySetCanceled();}
        try{await done.Task.ConfigureAwait(false);}
        catch(OperationCanceledException)when(!token.IsCancellationRequested&&!lifetime.IsCancellationRequested){mobileDiagnostics.Record(MobileEvent.UiTimeout);throw new TimeoutException("Mobile UI dispatch deadline expired");}
    }
    internal void RevokeMobile()
    {
        StopMobile();using var cert=settings.HostCertificate();settings.MobilePairingCode=Pairing.Create(PeerConnection.Fingerprint(cert));settings.MobileIdentity="";if(os.NativeInput)settings.Save();UpdateMobileListener();
    }
    private async Task ServeMobile(PeerConnection connection,CancellationTokenSource owner,CancellationToken token,RecoverySession? scope)
    {
        if(scope?.Track(connection)==false)return;
        var session=new MobileControllerSession(connection,scope?.Wheels);connection.SessionToken=session.Lease;
        try {
            bool bound=false;
            await MobileUI(()=>{
                if(mobileNetwork!=owner||scope?.Live()==false)return;
                CleanupRetiredMobile();
                if(mobile is {} old){if(old.Connection.Connected){mobileDiagnostics.Record(MobileEvent.SessionBusy);return;}old.Retire();CleanupRetiredMobile();}
                if(!session.BindWheels())return;
                mobile=session;bound=true;WatchTransport(connection,3);PublishMobile(true);mobileDiagnostics.Record(MobileEvent.SessionBound);
            },token).ConfigureAwait(false);
            if(!bound)return;
            using var run=CancellationTokenSource.CreateLinkedTokenSource(token);
            var receive=connection.Run(p=>MobileUI(()=>{
                    if(connection.Connected&&mobile==session&&!session.Retired&&scope?.Live()!=false)ReceiveMobile(session,p);
                    else os.CommunicationTrace?.Skipped();
                },run.Token,"mobile input"),
                run.Token,MobileWire.Validate,MobileWire.MaxBytes,scope is null?null:scope.Live);
            async Task Pulse() {
                using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(500));
                while(await timer.WaitForNextTickAsync(run.Token).ConfigureAwait(false))
                    await MobileUI(()=>{if(mobile==session&&!session.Retired){if((session.Parked&&Environment.TickCount64>=session.ParkedUntil)||(!session.Ready&&Environment.TickCount64-session.Opened>5000))session.Close();else PublishMobile();}},run.Token).ConfigureAwait(false);
            }
            var pulse=Pulse();
            try{await await Task.WhenAny(receive,pulse).ConfigureAwait(false);}
            finally{session.Retire();run.Cancel();connection.Dispose();try{await Task.WhenAll(receive,pulse).ConfigureAwait(false);}catch(Exception){}}
        }finally {
            scope?.Untrack(connection);
            FlightRecorder.Note(FlightId.Session,3,connection.DiagnosticId,0);
            session.Retire();
            PostMobile(()=>{if(mobileNetwork==owner&&mobile is null)MobileStatus("Mobile disconnected — desktop clients unchanged; see connection diagnostics");});
        }
    }
    private void PublishMobile(bool welcome=false)
    {
        if(mobile is not {} s||s.Retired)return;
        bool attention=State.Batch is {State:"Failed" or "Uncertain" or "Cancelled"}||State.Entries.Any(e=>e.State=="Failed")||notice.StartsWith("Paste not completed:",StringComparison.Ordinal);
        s.Send(new(){Kind=welcome?"mobile-welcome":"mobile-status",Revision=s.Admission.Issue(),Code=Math.Min(Count,15),CollectionCount=Count,CollectionCapacity=State.Limit,Down=!s.Parked&&!Paused&&input is {Enabled:true,MobileCleanupPending:false},Text=active,Data=active==DeviceSlots.Desktop?1:0,Flags=(Busy?1:0)|(attention?2:0)|(s.PickerSupported?4:0)|(s.Parked?8:0),Id=routeGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture)});
        MobileStatus(s.Ready?"Mobile connected · "+active:"Mobile authenticating");
    }
    private void ReceiveMobile(MobileControllerSession s,Packet p)
    {
        if(!s.Check(p))return;
        if(p.Kind=="mobile-hello") {
            if(s.Ready)throw new InvalidDataException("Duplicate controller introduction");
            if(settings.MobileIdentity.Length>0&&settings.MobileIdentity!=p.Id){mobileDiagnostics.Record(MobileEvent.IdentityRejected);throw new InvalidDataException("Mobile identity is not authorized");}
            // Routine authenticated reconnects must not run DPAPI/disk writes
            // on the input owner. Persist only first-time identity enrollment.
            if(settings.MobileIdentity.Length==0){settings.MobileIdentity=p.Id!;if(os.NativeInput)settings.Save();}
            s.FilesCapable=p.FilesVersion==1;s.PickerSupported=s.FilesCapable&&(p.Flags&4)!=0;s.Ready=true;PublishMobile();RestoreFiles(FileDevice.Android);return;
        }
        if(!s.Ready)throw new InvalidDataException("Mobile introduction required");
        if(p.Kind=="mobile-bye"){s.Close();return;}
        if(p.Kind=="mobile-picker"){
            if(!s.PickerSupported||s.Parked==p.Down){s.Close();return;}
            if(p.Down){
                bool once=s.FileGrant!=null;
                Interlocked.Exchange(ref s.ParkedUntil,Environment.TickCount64+90000);
                RevokeMobileGrant(GrantReason.PeerSuspend);
                s.RotateWheels();input?.ReleaseMobile();s.Keys.Clear();
                if(input?.MobileCleanupPending==true){s.Close();return;}
                s.PickerOnce=once;
                PublishMobile();return;
            }
            if(Environment.TickCount64>=s.ParkedUntil||Paused||!SharingLease()||!os.Interactive()||input?.MobileCleanupPending!=false){s.Close();return;}
            Interlocked.Exchange(ref s.ParkedUntil,0);
            bool restoreOnce=s.PickerOnce;s.PickerOnce=false;
            PublishMobile();
            if(restoreOnce)_=IssueFiles(FileDevice.Android,FileChoice.ResumeOnce);else RestoreFiles(FileDevice.Android);
            return;
        }
        if(s.Parked)return;
        if(p.Kind=="mobile-reset"){s.RotateWheels();input?.ReleaseMobile();s.Keys.Clear();return;}
        if(Paused||!SharingLease()||input is null||!os.Interactive()||input.MobileCleanupPending) {input?.ReleaseMobile();return;}
        bool followingOwnMove=p.Kind!="mobile-text"&&s.CommandRoute==routeGeneration&&p.Route==s.PreviousRoute;
        if(p.Kind!="mobile-move"&&p.Route!=routeGeneration&&!followingOwnMove){input.ReleaseMobile();s.Keys.Clear();s.Send(new(){Kind="mobile-ack",Id=p.Id,Code=0,Text="Destination changed; pending input discarded"});return;}
        try {
        if(p.Kind=="mobile-key") {
            int key=p.Code;
            if(p.Down&&p.Code==46&&s.Keys.ContainsKey(162)&&s.Keys.ContainsKey(164))throw new InvalidDataException("Secure attention is not supported");
            if(p.Down){if(s.Keys.TryGetValue(p.Code,out int held))key=held;else {if(active==DeviceSlots.Mac&&settings.MobileMacSwap)key=key switch{91=>162,92=>163,162=>91,163=>92,_=>key};s.Keys[p.Code]=key;}}
            else {if(!s.Keys.Remove(p.Code,out key))return;}
            CountNavigation(false);
            input.Route(InputSource.Mobile,new(){Kind="key",Code=key,Down=p.Down,Flags=key is 91 or 92 or 163 or 165 or >=33 and <=46?1:0});
        }
        else if(p.Kind=="mobile-move") {
            long before=routeGeneration;input.RelativeMove(p.X,p.Y);
            if(before!=routeGeneration){s.PreviousRoute=p.Route;s.CommandRoute=routeGeneration;PublishMobile();}
        }
        else if(p.Kind=="mobile-button")input.Route(InputSource.Mobile,new(){Kind="button",Code=p.Code,Down=p.Down});
        else if(p.Kind=="mobile-wheel"){CountNavigation(true);input.Route(InputSource.Mobile,new(){Kind="wheel",Code=p.Code,Data=p.Data});}
        else if(p.Kind=="mobile-text") {
            // Composition belongs to the destination at its start, never a later
            // Mac account or computer. Android includes the advertised route ID.
            if(!input.TypeText(p.Text!,out var reason))mobileNotice=reason;
        }
        else if(p.Kind=="mobile-action")Shortcut((ShortcutAction)p.Code);
        if(p.Kind is "mobile-text" or "mobile-action"||mobileNotice.Length>0)s.Send(new(){Kind="mobile-ack",Id=p.Id,Code=mobileNotice.Length>0?0:1,Text=mobileNotice});mobileNotice="";
        }catch(InvalidOperationException){input.FailSafely();s.Close();}
    }
}
