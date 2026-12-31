using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

// The 2.0 Host coordinator reuses the 1.3.4 native adapters and collection/batch
// engines. Surface client behavior remains in Controller. All authority changes
// are serialized on the existing UI thread, including messages from both peers.
internal sealed partial class HostEngine : IDisposable
{
    private readonly Settings settings;
    private readonly SettingsForm view;
    private readonly SynchronizationContext uiContext=new WindowsFormsSynchronizationContext();
    private readonly ControllerServices os;
    private readonly ClipboardSnapshotReader? clipboardReader;
    internal readonly HostSession Surface=new(DeviceSlots.Surface),Mac=new(DeviceSlots.Mac);
    private IEnumerable<HostSession> Sessions=>[Surface,Mac];
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? network,batchCancel;
    private Task networkTask=Task.CompletedTask,saves=Task.CompletedTask,incomingWork=Task.CompletedTask;
    private ScreenshotVault vault=null!;
    private ScreenshotCollection collection=new();
    private bool ready,connectWhenReady;
    private readonly Task initialization;
    private CollectionState State=>collection.State;
    private readonly BatchDelivery delivery;
    private readonly System.Windows.Forms.Timer timer=new(){Interval=100};
    private bool collectionPending;
    private string? routeStatusPending,connectionStatusPending,mobileStatusPending;
    private InputCapture? input;
    private List<DisplayInfo> locals;
    private bool paused,suspended,pasting;
    private bool peerSettingsDirty;
    private volatile bool disposed;
    private string active=DeviceSlots.Desktop,notice="";
    private string? clipboardIntent;
    private HostSession? clipboardSource;
    private ClipboardContent? ordinary;
    private long clipboardEpoch,capturePublicationEpoch,routeGeneration;
    private long localClipboardReadFailure=-1;
    private TaskCompletionSource<bool>? incomingApplied;
    private readonly Dictionary<string,int> reservedImages=[];
    private Task captureTail=Task.CompletedTask;
    private uint clipboardSequence;
    private (string Id,uint Sequence)? mirror;
    private readonly HashSet<string> applied=[];
    private readonly Queue<string> appliedOrder=[];
    private readonly HashSet<string> captureJobs=[];
    private readonly SemaphoreSlim codec=new(1);
    private int ticks;
    private int listening;
    private string? executingBatch;
    private long pasteGeneration;
    private long manualMirrorThrough;
    private readonly DiagnosticLog diagnostics;
    internal bool Started=>network is not null||connectWhenReady||pendingRestart!=null||arm is {Connect:true};
    internal bool Connected=>Sessions.Any(s=>s.Available);
    internal bool UiProgressAllowed=>nativeClipboardDepth==0;
    internal bool StartupReady(bool needsNetwork)=>ready&&(!needsNetwork||(Started&&Volatile.Read(ref listening)==3&&
        (!settings.MobileEnabled||mobileListener?.Listening==true)))&&(!UsesRecovery||recovery?.Operational==true||!needsNetwork&&recovery is not null);
    internal bool Paused=>paused||suspended||input is {Enabled:false};
    internal bool Busy=>collection.Busy||pasting||delivery.Running;
    internal int Count=>State.CapturedCount;
    internal int Slots=>State.Entries.Count;
    internal Task Initialization=>initialization;
    internal bool CanChangeMode=>initialization.IsCompleted&&saves.IsCompletedSuccessfully&&!Busy&&captureJobs.Count==0&&
        (recovery is null||recovery.Channel.Stop==RecoveryStop.None||recovery.Finished);
    internal CollectionState Snapshot=>Clone(State);
    internal string DebugState=>$"active={active}; busy={Busy}; pasting={pasting}; batch={State.Batch?.State}; issued={State.Batch?.Issued}; entries={Slots}; notice={notice}";
    private HostSession? Find(string slot)=>slot==DeviceSlots.Surface?Surface:slot==DeviceSlots.Mac?Mac:null;
    private static CollectionState Clone(CollectionState s)=>JsonSerializer.Deserialize<CollectionState>(JsonSerializer.Serialize(s))!;
    private static string Error(Exception e)=>e.Message[..Math.Min(e.Message.Length,800)];
    internal HostEngine(Settings settings,SettingsForm view,ControllerServices os)
    {
        this.settings=settings;this.view=view;this.os=os;diagnostics=new(Path.Combine(os.VaultRoot??Settings.Folder,"diagnostics.jsonl")){Enabled=settings.Diagnostics};
        var backgroundRead=os.BackgroundClipboardRead;
        if(backgroundRead is null&&os.NativeInput)backgroundRead=WindowsClipboard.ReadVersion;
        if(backgroundRead is not null)clipboardReader=new(backgroundRead);
        mobileDiagnostics=new(Path.Combine(os.VaultRoot??Settings.Folder,"mobile-connections.jsonl"));
        locals=os.Displays();clipboardSequence=os.Sequence();
        delivery=new(view.Handle,os.Batch);delivery.Published=()=>clipboardSequence=os.Sequence();delivery.Cleaned=()=>clipboardSequence=os.Sequence();
        physicalPump.Tick+=(_,_)=>{if(arm!=null)CheckArm();else RecoveryTick();};
        if(os.NativeInput) {Native.AddClipboardFormatListener(view.Handle);Native.WTSRegisterSessionNotification(view.Handle,0);}
        RefreshLayout();view.ConnectionChanged("Opening screenshot collection…",false);
        timer.Tick+=(_,_)=>Tick();
        initialization=InitializeVault(Path.Combine(os.VaultRoot??Settings.Folder,"collection-host"));
    }
    private async Task InitializeVault(string path)
    {
        bool enabled=settings.CollectScreenshots,autoClear=settings.AutoClearScreenshots;
        int limit=settings.CollectionLimit,budget=settings.CollectionBudgetMiB,delay=settings.BatchPasteDelayMs;
        try {
            var restored=await Task.Run(()=>{
                var storage=new ScreenshotVault(path);
                var loaded=new ScreenshotCollection(storage.Load());
                loaded.StartSession();
                var state=loaded.State;
                state.Enabled=enabled;state.AutoClear=autoClear;state.Limit=limit;state.BudgetMiB=budget;state.PasteDelayMs=delay;
                if(state.Batch is {Remote:false} batch&&storage.Receipt(batch.Id) is {} receipt) {
                    if(ScreenshotCollection.IsActive(receipt.State))receipt.State="Uncertain";
                    loaded.ReconcileReceipt(batch.Id,receipt);
                }
                loaded.ResetCompleted();
                storage.Save(state);
                return (storage,loaded);
            }).ConfigureAwait(false);
            await UI(()=>{
                vault=restored.storage;collection=restored.loaded;ready=true;
                if(os.NativeInput||os.SyntheticRecovery&&os.Lifecycle is not null)timer.Start();
                if(connectWhenReady&&os.Lifecycle?.StartupNotRevoked!=false)Connect();
                else {connectWhenReady=false;Preferences();Status("Disconnected");}
            }).ConfigureAwait(false);
        } catch(Exception e) {
            await UI(()=>{connectWhenReady=false;view.ConnectionChanged("Screenshot collection could not be opened: "+Error(e),false);}).ConfigureAwait(false);
        }
    }
    private Task UI(Action action,string path="host action")
    {
        if(disposed||view.IsDisposed)return Task.CompletedTask;
        var t=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var trace=os.CommunicationTrace?.Post(path);
        var queued=FlightRecorder.Measure(Op.UiQueue);
        try {
            view.BeginInvoke(()=>{
                queued.Dispose();
                using var execution=UiOperation(path switch{
                    "desktop attach"=>Op.DesktopAttach,"desktop hello"=>Op.DesktopHello,
                    "clipboard probe reply" or "desktop clipboard"=>Op.DesktopClipboard,
                    "desktop other"=>Op.DesktopReceive,"desktop retirement"=>Op.DesktopRetire,_=>Op.Ui});
                trace?.Start();var previous=SynchronizationContext.Current;
                try {SynchronizationContext.SetSynchronizationContext(uiContext);if(!disposed)action();t.TrySetResult();}
                catch(Exception e){FlightRecorder.Note(FlightId.Exception,(int)Op.Ui,e.HResult);trace?.Fault();t.TrySetException(e);}
                finally{SynchronizationContext.SetSynchronizationContext(previous);trace?.Finish();}
            });
            os.CommunicationTrace?.Posted(path);
        }catch(InvalidOperationException){queued.Dispose();trace?.Finish();t.TrySetResult();}
        return t.Task;
    }
    private async Task Dispatch(Func<Task> work)
    {
        if(disposed||view.IsDisposed)return;
        Task? started=null;
        // A closing form can discard its posted delegate. Its caller must still
        // finish. Once started, each operation retains its own cleanup lifetime.
        var posted=UI(()=>started=work());
        await posted.WaitAsync(lifetime.Token).ConfigureAwait(false);
        if(started is not null)await started.ConfigureAwait(false);
    }
    // Enqueue writes on the owner in journal order. A fault is returned to
    // its caller; subsequent operations still run and can persist newer state.
    private Task Persist(Action write)
    {
        var trace=os.CommunicationTrace?.Post("journal worker");
        return saves=saves.ContinueWith(_=>{
            trace?.Start();
            using var operation=FlightRecorder.Measure(Op.Journal);
            try{write();}catch{trace?.Fault();throw;}finally{trace?.Finish();}
        },CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
    }
    private Task Save()
    {
        if(!ready)return Task.CompletedTask;
        var snapshot=Clone(State);
        return Persist(()=>vault.Save(snapshot));
    }
    private void Publish()
    {
        FlightRecorder.Note(FlightId.Collection,Count,reservedImages.Count,captureJobs.Count,State.LastCaptureSequence);
        diagnostics.Record("collection-count","Host",count:Count,sequence:State.LastCaptureSequence);
        State.StateRevision++;
        // Publish authority and wire revisions immediately. Only the Host's
        // visual projection can be superseded by a more recent revision.
        view.SetCollectionState(State,Busy);
        collectionPending=true;
        // Waiting, staging and receipts are on the paste path too. Render
        // only the latest view on the maintenance tick, even during a batch.
        if(!timer.Enabled)PresentCollection();
        if(input is not null)input.Shortcuts.BatchPastePending=State.Enabled&&State.UseScreenshots&&Slots>0;
        foreach(var s in Sessions.Where(s=>s.Hello))SendSnapshot(s);
        PublishMobile();
    }
    private void PresentCollection()
    {
        collectionPending=false;
        using var operation=UiOperation(Op.Status);
        view.CollectionChanged(State,notice.Length>0?notice:State.Batch?.Detail??
            (State.Enabled?"Collecting screenshots.":"Automatic screenshot collection is off."),Busy);
    }
    private void SendSnapshot(HostSession s)
    {
        // Protocol 8's Client/Host labels are a per-recipient projection. The
        // durable Host journal retains the real source slot, IDs and sequences.
        // Legacy clients reject larger journals. Never advertise a partial batch.
        if(State.Entries.Count>s.CollectionCapacity)return;
        var snapshot=Clone(State);
        if(snapshot.Recovery?.Entries.Count>s.CollectionCapacity)snapshot.Recovery=null;
        snapshot.Entries=snapshot.Entries.Select(e=>e with {Device=e.Device==s.Slot?"Client":"Host"}).ToList();
        if(snapshot.Recovery is {} r)snapshot.Recovery=r with {Entries=r.Entries.Select(e=>e with {Device=e.Device==s.Slot?"Client":"Host"}).ToList()};
        s.Send(CollectionWire.State(snapshot));
    }
    private void Status(string? detail=null)
    {
        routeStatusPending=null;
        string message=detail??$"Connected · Desktop · Surface: {(Surface.Available?"ready":"offline")} · Mac: {(Mac.Available?"ready":"offline")} · Active: {active}";
        if(timer.Enabled)connectionStatusPending=message;
        else if(!disposed)view.ConnectionChanged(message,Started);
    }
    internal void Connect()=>ConnectCore(false);
    private void ConnectCore(bool automatic)
    {
        CancelRestart();
        if(!ready){connectWhenReady=!initialization.IsCompleted;return;}
        if(!automatic){
            if(arm is {Connect:true})return;
            if(UsesRecovery&&recovery is {} prior&&prior.Channel.Stop!=RecoveryStop.None&&!prior.CanReplace){
                Status(prior.Finished?"Sharing stopped · input release could not be verified. Check local key and button state before manually restarting DeskBridge."
                    :"Sharing stopped · previous input owner is retiring. Retry Connect after it exits.");
                return;
            }
            var permit=os.Lifecycle?.PermitSharing();
            DisconnectCore(true, GrantReason.Reconnect);
            PrepareConnection();
            if(UsesRecovery&&(recovery is null||recovery.Channel.Stop!=RecoveryStop.None)){
                RequestArm(true,permit);
                return;
            }
        }
        OpenConnection(automatic);
    }
    private void PrepareConnection(){
        using(var cert=settings.HostCertificate()){}settings.EnsureMacPairing();
    }
    private void OpenConnection(bool automatic,Func<bool>? permit=null)
    {
        if(!StartRecovery(true,automatic,permit)){
            Status(recovery is {Finished:true,CanReplace:false}
                ?"Sharing stopped · input release could not be verified. Check local key and button state before manually restarting DeskBridge."
                :"Sharing stopped · previous input owner is retiring. Retry Connect after it exits.");
            return;
        }
        paused=false;suspended=!os.Interactive();
        if(automatic&&suspended){paused=true;Status("Session unavailable · sharing stopped");return;}
        recoveryAvailable=!automatic;
        hadDesktop=false;
        inputReceipts.ResetForConnect();
        var scope=recovery;
        network=scope is null?new():CancellationTokenSource.CreateLinkedTokenSource(scope.Token);var owner=network;
        int surfacePort=settings.Port,macPort=settings.MacPort;
        string surfaceCode=settings.PairingCode,macCode=settings.MacPairingCode,certificate=settings.Certificate;
        var previous=networkTask;
        networkTask=Task.Run(async()=>{
            try {
                await previous.WaitAsync(TimeSpan.FromSeconds(3),owner.Token);
                owner.Token.ThrowIfCancellationRequested();
                bool physical=os.ListenAddress.Equals(IPAddress.Any);
                var bindings=physical?PoolBoundary.LocalBindings():new[]{new PoolBoundary.Binding(os.ListenAddress,"fixture")};
                if(!physical && (os.NativeInput || !IPAddress.IsLoopback(os.ListenAddress)))throw new IOException("Invalid fixture binding.");
                if(bindings.Length==0)throw new IOException("No eligible Private Ethernet or Wi-Fi interface.");
                void RetireNetwork(){
                    try{_=owner.CancelAsync();}catch(ObjectDisposedException){}
                    _=UI(()=>{if(network==owner){DisconnectCore(false, GrantReason.NetworkEligibility);Status("LAN changed. Check the Private network and select Connect.");}});
                }
                using var monitor=physical?new LanMonitor(()=>bindings.ToHashSet().IsSubsetOf(PoolBoundary.LocalBindings()),RetireNetwork,true,retireOnNotice:false):null;
                owner.Token.ThrowIfCancellationRequested();
                if(physical)await UI(()=>{
                    if(network==owner&&!owner.IsCancellationRequested){mobileBindings=bindings;UpdateMobileListener();}
                },"private LAN ready");
                await Task.WhenAll(Listen(Surface,surfacePort,surfaceCode,certificate,owner,scope,bindings,physical),
                    Listen(Mac,macPort,macCode,certificate,owner,scope,bindings,physical));
            }catch(OperationCanceledException)when(owner.IsCancellationRequested){}
            catch(Exception e){_=UI(()=>{if(network==owner){DisconnectCore(false, GrantReason.DesktopListener);Status($"Desktop listener unavailable · {Error(e)}");}});}
        });
        Status("Waiting for Surface and Mac on private LAN");
        Preferences();
    }
    private async Task Listen(HostSession slot,int port,string code,string certificate,CancellationTokenSource owner,
        RecoverySession? scope,PoolBoundary.Binding[] bindings,bool physical)
    {
        using var admission=new SemaphoreSlim(2);
        using var certificateValue=PeerConnection.LoadCertificate(Convert.FromBase64String(certificate));
        var listeners=new List<(TcpListener Socket,PoolBoundary.Binding Binding)>();
        using var localStop=CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
        int bit=slot==Surface?1:2;
        int attempts=0;long window=Environment.TickCount64;
        async Task Accept(TcpListener listener,PoolBoundary.Binding binding){
            var workers=new List<Task>();
            try{
                while(!localStop.IsCancellationRequested){
                    var tcp=await listener.AcceptTcpClientAsync(localStop.Token);
                    bool allowed;
                    lock(listeners){
                        long now=Environment.TickCount64;
                        if(now-window>=1000){window=now;attempts=0;}
                        allowed=attempts++<8;
                    }
                    if(!allowed||!admission.Wait(0)){tcp.Dispose();continue;}
                    workers.RemoveAll(t=>t.IsCompleted);
                    workers.Add(Task.Run(()=>Serve(tcp,slot,code,certificateValue,owner,scope,admission,physical?binding:null)));
                }
            }finally{
                await localStop.CancelAsync();
                if(!owner.IsCancellationRequested)await owner.CancelAsync();
                await Task.WhenAll(workers);
            }
        }
        try{
            foreach(var binding in bindings){
                var listener=new TcpListener(binding.Address,port){ExclusiveAddressUse=true};
                listeners.Add((listener,binding));listener.Start(2);
            }
            Interlocked.Or(ref listening,bit);
            await Task.WhenAll(listeners.Select(x=>Accept(x.Socket,x.Binding)));
        }catch{
            if(!owner.IsCancellationRequested)await owner.CancelAsync();
            throw;
        }finally{
            Interlocked.And(ref listening,~bit);
            foreach(var x in listeners)x.Socket.Stop();
        }
    }
    private async Task Serve(TcpClient tcp,HostSession slot,string code,System.Security.Cryptography.X509Certificates.X509Certificate2 cert,CancellationTokenSource owner,RecoverySession? scope,SemaphoreSlim admission,PoolBoundary.Binding? binding)
    {
        var token=owner.Token;
        PeerConnection? connection=null;bool bound=false;
        int retiring=0;
        bool Current()=>connection is {Connected:true}&&Volatile.Read(ref retiring)==0&&!token.IsCancellationRequested&&scope?.Live()!=false;
        try {
            using var accepted=tcp;
            if(binding!=null)PoolBoundary.CheckPeer(tcp,binding);
            using(connection=await PeerConnection.Authenticate(tcp,true,code,cert,token)) {
                if(scope?.Track(connection)==false||!Current())return;
                if(os.CommunicationTrace is {} transportTrace)connection.LabProbe=transportTrace.Probe;
                await UI(()=> {if(network!=owner||!Current()||slot.Connection is {Connected:true}){os.CommunicationTrace?.Skipped();return;}Attach(slot,connection);bound=true;},"desktop attach")
                    .WaitAsync(TimeSpan.FromSeconds(2),token);
                if(!bound)return;
                await connection.Run(p=>{
                    // Run has already verified framing and increasing wire sequence.
                    // No UI queue, no callback on the physical owner and no retry.
                    if(p.Kind=="input-released"){
                        if(slot==Surface&&Current())inputReceipts.Accept(connection,p);
                        return Task.CompletedTask;
                    }
                    return UI(()=>{if(network==owner&&Current()&&slot.Connection==connection)Receive(slot,p);else os.CommunicationTrace?.Skipped();},p.Kind switch {"hello"=>"desktop hello","clip-ready"=>"clipboard probe reply","clip" or "clip-intent" or "clip-applied" or "image-chunk"=>"desktop clipboard",_=>"desktop other"})
                        .WaitAsync(TimeSpan.FromSeconds(2),token);
                },token,lease:Current);
            }
        }catch(Exception e) {
            // A bound peer gets one retirement notification. Do not run an
            // extra settings layout ahead of revocation or overwrite a newer peer.
            if(bound)FlightRecorder.Note(FlightId.DesktopWireClosed,slot==Surface?1:2,connection?.DiagnosticId??0,
                token.IsCancellationRequested?1:e is PeerHeartbeatTimeoutException?2:e is EndOfStreamException?3:
                e is SocketException?4:e is IOException?5:e is TimeoutException?6:7,e.HResult);
            else if(!token.IsCancellationRequested)_=UI(()=>{if(network==owner&&slot.Connection==null)Status($"{slot.Slot}: {Error(e)}");});
        }
        finally {
            Volatile.Write(ref retiring,1);
            if(connection is not null)scope?.Untrack(connection);
            _=UI(()=>{if(bound&&slot.Connection==connection)Lost(slot);else os.CommunicationTrace?.Skipped();},"desktop retirement");admission.Release();
        }
    }
    internal void Attach(HostSession s,PeerConnection p)
    {
        if(s.Connection is not null)Lost(s, GrantReason.Replaced);
        s.Connection=p;WatchTransport(p,s==Surface?1:2);
        if(s==Mac){s.Lease=Guid.NewGuid().ToString();p.SessionToken=s.Lease;}
        SendHello(s);
    }
    private void SendHello(HostSession s)=>s.Send(new(){Kind="hello",Displays=locals,Code=s==Mac?10:8,Text="DB2:"+s.Slot,IdentifyVersion=LayoutView.IdentifyVersion,
        ToolbarVersion=s==Surface?1:0,InputReceiptVersion=s==Surface?InputReceipts.Version:0});
    private void ReleaseCapture(HostSession s,string id)
    {
        s.Captures.Remove(id);
        if(s.CaptureReservations.Remove(id))reservedImages.Remove(id);
    }
    private void ReleaseCaptures(HostSession s)
    {
        foreach(string id in s.CaptureReservations.ToArray())ReleaseCapture(s,id);
    }
    private void AdvanceRoute()
    {
        toolbarRelease=default;
        inputReceipts.EndRoute();
        routeStatusPending=null;
        mobile?.RotateWheels();
        routeGeneration++;
    }
    private void Lost(HostSession s, GrantReason reason=GrantReason.DesktopEnded)
    {
        if(s==Surface)inputReceipts.EndRoute();
        FlightRecorder.Note(FlightId.Session,s==Surface?1:2,s.Connection?.DiagnosticId??0,0,routeGeneration);
        RevokeFiles(s,reason);s.CollectionCapacity=15;s.FilesCapable=false;
        if(active==s.Slot){input?.ReturnLocal();active=DeviceSlots.Desktop;AdvanceRoute();}
        if(State.Batch is {} b&&Target(b)==s.Slot&&Busy)CancelBatch(s.Slot+" disconnected");
        if(clipboardSource==s){incomingApplied?.TrySetResult(false);incomingApplied=null;incomingWork=Task.CompletedTask;clipboardEpoch++;clipboardIntent=null;clipboardSource=null;}
        bool changed=false;
        foreach(var e in State.Entries.Where(e=>e.Device==s.Slot&&e.State=="Pending")){
            collection.Fail(e.Id,"Source disconnected; reconnect to recover a cached result.");changed=true;
        }
        ReleaseCaptures(s);s.Reset();
        // The applied geometry did not change. Fence only this target now.
        // Do not rebuild other portals from uncommitted editor positions.
        input?.Regions.RemoveAll(r=>r.Device==s.Slot);
        input?.Portals.RemoveAll(p=>p.Target==s.Slot);
        if(changed){_=Save();Publish();}
        else PublishMobile();
        pendingLayoutView=null;
        retirementPending=true;
        if(!timer.Enabled)PresentRetirement();
    }
    private bool retirementPending;
    private void PresentRetirement()
    {
        retirementPending=false;
        PublishLayoutView();
        Status();
    }
    internal void Disconnect()=>DisconnectCore(true, GrantReason.Disconnect);
    private void DisconnectCore(bool persist, GrantReason reason)
    {
        CancelArm();CancelRestart();recoveryAvailable=false;
        retirementPending=false;
        RevokeMobileGrant(reason);foreach(var slot in Sessions)RevokeFiles(slot,reason);connectWhenReady=false;
        if(!ready)return;
        mobileBindings=null;StopMobile();
        var old=network;network=null;
        if(old is not null){var pending=networkTask;_=Task.Run(async()=>{try{await old.CancelAsync();await pending;}catch(Exception){}finally{old.Dispose();}});}
        CancelBatchCore("Sharing disconnected",persist,false);input?.ReturnLocal();active=DeviceSlots.Desktop;AdvanceRoute();
        foreach(var s in Sessions){
            ReleaseCaptures(s);
            foreach(var e in State.Entries.Where(e=>e.Device==s.Slot&&e.State=="Pending"))
                collection.Fail(e.Id,"Source disconnected; reconnect to recover a cached result.");
            s.Connection?.Retire();s.Reset();
        }
        if(persist)_=Save();
        // Session authority and applied targets are already gone. Never
        // rebuild or measure the settings layout from the physical pump.
        input?.Regions.Clear();input?.Portals.Clear();pendingLayoutView=null;
        if(!disposed){
            if(timer.Enabled)availabilityPending=true;
            else view.Arrangement.SetAvailability(false,false);
            Publish();Status("Disconnected");
        }
    }
    internal void SetPaused(bool value)
    {
        if(value)CancelArm();
        if(value&&recovery?.Channel.Stop==RecoveryStop.UiExpired)recoveryAvailable=false;
        if(pendingRestart!=null){CancelRestart();Status("Sharing stopped · select Connect to resume");return;}
        if(!value&&UsesRecovery&&recovery?.Channel.Stop!=RecoveryStop.None){Connect();return;}
        if(value)input?.ReleaseMobile();
        if(value){RevokeMobileGrant(GrantReason.HostPause);foreach(var slot in Sessions)RevokeFiles(slot,GrantReason.HostPause);}paused=value;if(value){CancelBatch("Sharing paused");input?.ReturnLocal();active=DeviceSlots.Desktop;AdvanceRoute();}
        input?.ResetBrokerShadow();
        foreach(var s in Sessions)s.Send(new(){Kind=value||suspended?"suspend":"resume"});Preferences();if(!value)RestoreAllFiles();Status(value?"Sharing paused — local control":null);
    }
    internal void SessionChanged(int reason)
    {
        if(reason is 2 or 4 or 6 or 7)Suspend(true);else if(reason is 8 or 5 or 1 or 3)Suspend(!os.Interactive());
    }
    private void Suspend(bool value)
    {
        if(value&&recovery?.Channel.Stop==RecoveryStop.UiExpired)recoveryAvailable=false;
        if(value)CancelArm();
        if(value&&pendingRestart!=null){CancelRestart();Status("Session unavailable · sharing stopped");}
        if(suspended==value)return;if(value){RevokeMobileGrant(GrantReason.HostSuspend);foreach(var slot in Sessions)RevokeFiles(slot,GrantReason.HostSuspend);}suspended=value;clipboardSequence=os.Sequence();
        if(value)input?.ReleaseMobile();
        if(value){CancelBatch("Host session unavailable");input?.ReturnLocal();active=DeviceSlots.Desktop;clipboardEpoch++;capturePublicationEpoch++;}
        input?.ResetBrokerShadow();
        foreach(var s in Sessions)s.Send(new(){Kind=value||paused?"suspend":"resume"});Preferences();if(!value)RestoreAllFiles();
    }
    internal void Preferences()
    {
        if(paused||suspended||!settings.Clipboard)CancelIncomingClipboard();
        if(!ready)return;
        State.Enabled=settings.CollectScreenshots;State.AutoClear=settings.AutoClearScreenshots;State.PasteDelayMs=settings.BatchPasteDelayMs;State.Limit=settings.CollectionLimit;State.BudgetMiB=settings.CollectionBudgetMiB;
        if(UsesRecovery&&recovery==null&&arm==null&&!paused&&!suspended)RequestArm(false);
        if((os.NativeInput||os.Input is not null)&&arm==null&&(!UsesRecovery||recovery is not null)&&StartRecovery(false)) {
            input??=new(_=>false,ReportInput,(action,_)=>Shortcut(action),UsesRecovery?BrokeredInput():os.Input) {TargetSend=SendInput};
            input.Enabled=!paused&&!suspended;input.EmergencyKey=settings.EmergencyKey;
            input.Shortcuts.Enabled=settings.MouseShortcuts;input.Shortcuts.SoftwareShortcuts=settings.SoftwareMouseShortcuts;input.Shortcuts.MiddlePaste=settings.MiddleButtonPaste;
            input.Shortcuts.CaptureKey=settings.CaptureShortcutKey;input.Shortcuts.PasteKey=settings.PasteShortcutKey;input.Shortcuts.RouteLocalPaste=true;
        }
        RefreshRoutes();_=Save();Publish();
        UpdateMobileListener();
    }
    private void ReportInput(string text)
    {
        using var operation=UiOperation(Op.Status);
        if(input is {Enabled:false}&&!paused&&!suspended)SetPaused(true);
        else if(pumpingPhysical&&timer.Enabled&&input is {Enabled:true})routeStatusPending=text;
        else Status(text);
    }
    private void CancelUnfinishedPasteOnCrossing()
    {
        if(!Busy)return;
        // During the final clipboard grace period no command remains to route.
        // Keep the original operation alive for its terminal receipt. Only a
        // completed receipt can clear the collection. Explicit stops still cancel.
        if(State.Batch is {State:"Pasting"} batch && batch.Id==executingBatch &&
            (batch.Remote ? batch.Dispatched && batch.Issued==batch.Entries.Count
                          : delivery.Running && delivery.AllIssued))return;
        CancelBatch("Controlled computer changed");
    }
    internal bool SendInput(string slot,Packet p)
    {
        var s=Find(slot);if(s?.Available!=true||paused||suspended||!SharingLease())return false;
        if(p.Kind=="enter"){
            if(active!=slot)CancelUnfinishedPasteOnCrossing();
            active=slot;AdvanceRoute();
            if(s.ReceiptCapable)p=p with {Route=routeGeneration};
        }
        if(p.Kind is "button" or "key"){
            if(s==Surface&&s.ReceiptCapable&&active==slot&&s.Connection is {} wire)
            {
                p=inputReceipts.Prepare(wire,routeGeneration,p);
                // Only a click released while the Host has opted in can authorize
                // a request. An older or disabled Host supplies no such marker.
                if(settings.ShowCaptureBar&&p is {Kind:"button",Down:false,Code:1,Id:not null})
                    p=p with {ToolbarVersion=1};
            }
            else inputReceipts.Unverified();
        }
        if(p.Kind is "enter" or "release")FlightRecorder.Note(FlightId.Route,s==Surface?1:2,p.Kind=="enter"?1:0,routeGeneration,s.Connection?.DiagnosticId??0);
        bool sent=s.Send(p);
        if(s==Surface&&p.Kind is "button" or "key")
            toolbarRelease=sent&&p.ToolbarVersion==1
                ?(s.Connection,p.Id,Environment.TickCount64):default;
        if(p.Kind=="release"&&active==slot){active=DeviceSlots.Desktop;AdvanceRoute();CancelUnfinishedPasteOnCrossing();}
        if(!sent){
            if(p.Kind is "button" or "key")inputReceipts.Unverified();
            active=DeviceSlots.Desktop;AdvanceRoute();
        }
        return sent;
    }
    internal void SelectForTest(string slot)
    {
        if(os.NativeInput)throw new InvalidOperationException("Test-only selection");
        if(active!=DeviceSlots.Desktop)Find(active)?.Send(new(){Kind="release"});
        if(active!=slot)CancelUnfinishedPasteOnCrossing();active=slot;AdvanceRoute();
        Find(slot)?.Send(new(){Kind="enter"});
    }
    private void RefreshLayout()
    {
        view.Arrangement.SetDisplays(locals,settings.LastRemote,settings,true);view.Arrangement.SetMacDisplays(settings.LastMac,settings);RefreshRoutes(capture:true);
        PublishLayoutView(capture:true);
    }
    private LayoutDisplay[] appliedLayout=[];
    private Packet? pendingLayoutView;
    private LayoutDisplay[] CurrentLayout()=>appliedLayout.Select(item=>item with {Available=item.Device switch {
        DeviceSlots.Surface=>Surface.Available,DeviceSlots.Mac=>Mac.Available,_=>true
    }}).ToArray();
    private void PublishLayoutView(bool capture=false)
    {
        if(capture)appliedLayout=view.Arrangement.DescribeLayout();
        if(timer.Enabled)availabilityPending=true;
        else view.Arrangement.SetAvailability(Surface.Available,Mac.Available);
        pendingLayoutView=null;
        if(!Surface.LayoutCapable||Surface.Connection?.Connected!=true)return;
        var snapshot=CurrentLayout();
        if(LayoutView.Valid(snapshot))
            pendingLayoutView=new(){Kind="layout-view",LayoutVersion=LayoutView.Version,LayoutDisplays=snapshot};
        FlushLayoutView();
    }
    private void FlushLayoutView()
    {
        if(pendingLayoutView is not {} packet)return;
        // Presentation updates can wait. Keep one latest snapshot instead
        // of retiring the input session when its control queue is full.
        if(!Surface.LayoutCapable||Surface.Connection is not {Connected:true} peer||peer.TryQueue(packet))
            pendingLayoutView=null;
    }
    private List<Placement> appliedPlacements=[];
    private List<RemoteRegion> appliedRegions=[];
    private void RefreshRoutes(bool capture=false)
    {
        // A resume or preferences change must not activate a half-edited layout.
        if(capture){appliedPlacements=view.Arrangement.Placements.ToList();appliedRegions=view.Arrangement.Regions.ToList();}
        if(input is null)return;
        input.LocalDisplays=locals;
        var regions=appliedRegions.Where(r=>Find(r.Device)?.Available==true).ToList();input.Regions=regions;
        input.Portals=regions.SelectMany(r=>Layout.Portals(locals,appliedPlacements,r.Map).Select(p=>p with {Target=r.Device,RemoteDisplayId=r.Display.Id})).ToList();
    }
    internal void ApplyLayout(bool save=true)
    {
        input?.ReturnLocal();active=DeviceSlots.Desktop;CancelBatch("Layout changed");
        settings.Placements=view.Arrangement.Placements.ToList();settings.RemoteMap=view.Arrangement.RemoteBox;settings.MacMap=view.Arrangement.MacBox;settings.TopologySignature=Controller.Signature(locals);
        settings.DisplaySizes=view.Arrangement.SavedSizes();
        RefreshRoutes(capture:true);if(save)settings.Save();
        PublishLayoutView(capture:true);
    }
    private long nextIdentification;
    internal void Identify()
    {
        long now=Environment.TickCount64;
        if(now<nextIdentification||!os.Interactive())return;
        nextIdentification=now+IdentifyOverlay.DurationMs;
        var snapshot=CurrentLayout();
        bool valid=LayoutView.Valid(snapshot);
        view.ShowIdentification(DeviceSlots.Desktop,os.Displays(),valid?snapshot:null);
        if(paused||suspended||!SharingLease())return;
        if(Surface.Available&&Surface.Connection is {} windowsPeer){
            if(!Surface.IdentifyCapable)windowsPeer.TryQueue(new(){Kind="identify"});
            else if(valid)windowsPeer.TryQueue(new(){Kind="identify",Code=LayoutView.IdentifyVersion,
                LayoutVersion=LayoutView.Version,LayoutDisplays=snapshot});
        }
        // Keep the retained Mac client's account-lease-protected command.
        if(Mac.Available)Mac.Connection?.TryQueue(new(){Kind="identify"});
    }
    private bool availabilityPending;
    private void Tick()
    {
        using var operation=UiOperation(Op.Maintenance);
        if((ticks%30)==0)SampleFlight();
        CleanupRetiredMobile();
        Suspend(!os.Interactive());
        if(input?.MobileCleanupPending==true&&os.Interactive())input.ReleaseMobile();
        foreach(var s in Sessions.Where(s=>s.Connection is {Connected:false}).ToArray())Lost(s);
        FlushLayoutView();
        if(++ticks%20==0){using var display=UiOperation(Op.Display);var now=os.Displays();if(Controller.Signature(now)!=Controller.Signature(locals)){input?.ReturnLocal();active=DeviceSlots.Desktop;locals=now;RefreshLayout();foreach(var s in Sessions)SendHello(s);}}
        bool changed=collection.ExpireRecovery(DateTime.UtcNow);
        foreach(var e in State.Entries.Where(e=>e.State=="Pending"&&(DateTime.UtcNow-e.StartedUtc).TotalSeconds>120)){
            if(Find(e.Device) is {} peer)ReleaseCapture(peer,e.Id);
            collection.Fail(e.Id,"Capture timed out; cached result may recover after reconnect.");changed=true;
        }
        foreach(var s in Sessions)foreach(var item in s.Captures.ToArray())if(item.Value.Expire(TimeSpan.FromSeconds(30))){ReleaseCapture(s,item.Key);collection.Fail(item.Key,"Screenshot transfer timed out.");changed=true;}
        if(changed){_=Save();Publish();}
        // Reuse the existing maintenance turn. Never post a callback per
        // capture, or do layout from a reentrant tick inside DrainPhysical.
        if(!pumpingPhysical&&!disposed){
            if(retirementPending)PresentRetirement();
            if(routeStatusPending is {} text){
                using var rendering=UiOperation(Op.Status);
                Status(text);
            }
            if(availabilityPending){
                availabilityPending=false;
                view.Arrangement.SetAvailability(Surface.Available,Mac.Available);
            }
            if(connectionStatusPending is {} message){
                connectionStatusPending=null;
                using var rendering=UiOperation(Op.Status);
                view.ConnectionChanged(message,Started);
            }
            if(mobileStatusPending is {} mobileText){
                mobileStatusPending=null;
                view.MobileStatus(mobileText);
            }
            if(collectionPending)PresentCollection();
            // Costly final layout for the retired generation must not fall
            // inside the replacement's first lease.
            CheckRestart();
        }
    }
    internal Task PostReceive(HostSession s,Packet p)=>UI(()=>Receive(s,p));
    internal void Receive(HostSession s,Packet p)
    {
        if(s==Mac&&(s.Lease.Length==0||p.Session!=s.Lease))return;
        if(!s.Gate.Accept(p))return;
        if(p.Kind=="hello") {
            if(p.Code<8||s==Mac&&(p.Code!=10||p.Text!="DB2:Mac"||!Guid.TryParse(p.Id,out _))||s==Surface&&p.Text=="DB2:Mac"){s.Connection?.Retire();notice="Client protocol/slot mismatch";Publish();return;}
            if(s==Mac){if(s.Hello&&s.Profile!=p.Id){s.Connection?.Retire();return;}s.Profile=p.Id!;}
            // Both receivers release held input when their display geometry changes.
            // Retire the matching route before installing the replacement map.
            if(s.Hello && input?.RemoteTarget==s.Slot && !s.Displays.SequenceEqual(p.Displays!))
                input.ReturnLocal();
            bool needsFileCheck=!s.Hello||!s.FilesCapable;
            hadDesktop=true;
            s.CollectionCapacity=p.CollectionCapacity==ScreenshotCollection.MaxCount?ScreenshotCollection.MaxCount:15;
            s.FilesCapable=p.FilesVersion==1;if(!s.FilesCapable)RevokeFiles(s,GrantReason.CapabilityWithdrawn);s.Hello=true;s.Displays=p.Displays!;
            s.LayoutCapable=s==Surface&&p.LayoutVersion==LayoutView.Version;
            s.IdentifyCapable=s.LayoutCapable&&p.IdentifyVersion==LayoutView.IdentifyVersion;
            s.ReceiptCapable=s==Surface&&p.InputReceiptVersion==InputReceipts.Version;
            if(s==Surface&&!s.ReceiptCapable)inputReceipts.EndRoute();
            bool cacheSaved=UpdatePeerSettings(s);
            RefreshLayout();SendSnapshot(s);
            foreach(var e in State.Entries.Where(e=>e.Device==s.Slot&&e.State!="Captured"&&(s!=Mac||e.SourceProfile==s.Profile)))s.Send(new(){Kind="collection-query",Id=e.Id,Revision=e.Sequence,Text=State.CollectionId});
            // Never replay the previous account's ordinary clipboard on Mac activation.
            if(s!=Mac&&ordinary is {} content)_=SendOrdinary(s,content,Guid.NewGuid().ToString());
            if(paused||suspended)s.Send(new(){Kind="suspend"});
            if(needsFileCheck)RestoreFiles(s==Surface?FileDevice.Surface:FileDevice.Mac);
            Status(cacheSaved?null:$"{s.Slot} connected · using live layout. Could not save the layout cache.");return;
        }
        if(!s.Hello)return;
        switch(p.Kind) {
            case "toolbar":ReceiveToolbar(s,p);return;
            case "identify":
                if(p.Code==0&&p.LayoutDisplays is null&&s.Available&&(s==Mac||s.IdentifyCapable)&&
                    !paused&&!suspended&&SharingLease())Identify();
                return;
            case "suspend":
                if(s==Mac){
                    FlightRecorder.Note(FlightId.PeerSuspend,2,s.Connection?.DiagnosticId??0,s.FilesEpoch,routeGeneration);
                    s.FileGrant?.EndAuthority(GrantReason.PeerSuspend);
                    s.Connection?.Retire();Lost(s, GrantReason.PeerSuspend);return;
                }
                inputReceipts.EndRoute();
                RevokeFiles(s,GrantReason.PeerSuspend);s.Suspended=true;
                if(clipboardSource==s)CancelIncomingClipboard();
                if(active==s.Slot){input?.ReturnLocal();active=DeviceSlots.Desktop;}
                if(State.Batch is {} b&&Target(b)==s.Slot)CancelBatch("Destination paused/locked");
                RefreshRoutes();PublishLayoutView();Status();return;
            case "resume":s.Suspended=false;RefreshRoutes();PublishLayoutView();RestoreFiles(s==Surface?FileDevice.Surface:FileDevice.Mac);Status();return;
            case "clip-applied":if(s.OutgoingId==p.Id){if(p.Code!=1)os.CommunicationTrace?.ClipboardRejection("destination apply");s.Applied?.TrySetResult(p.Code==1);}return;
            case "clip-ready":
                if(s.Probes.TryGetValue(p.Id!,out var probe)){os.CommunicationTrace?.Probe("matched reply");probe.TrySetResult(p.Code==1);}
                else os.CommunicationTrace?.Probe("reply after request removed");
                return;
            case "clip-probe":ClipboardChanged();s.Send(new(){Kind="clip-ready",Id=p.Id,Code=1});return;
            case "clip-intent":case "clip":case "clip-empty":case "image-start":case "image-chunk":case "image-end":ReceiveClipboard(s,p);return;
            case "collection-image-start":case "collection-image-chunk":case "collection-image-end":ReceiveCapture(s,p);return;
            case "collection-ack":if(s.ImageAcks.TryGetValue(p.Id!,out var ack))ack.TrySetResult(p.Code==1);return;
            case "collection-fail":if(collection.Find(p.Id!) is {} failed&&failed.Device==s.Slot&&(s!=Mac||failed.SourceProfile==s.Profile)){ReleaseCapture(s,failed.Id);collection.Fail(failed.Id,p.Text??"Capture failed");_=Save();Publish();}return;
            case "collection-clear":if(p.Id==State.CollectionId)Clear();return;
            case "collection-restore":Restore();return;
            case "collection-retry":Retry(p.Id!);return;
            case "collection-copy":_=CopySelected(p.Id!,s.Slot);return;
            case "batch-ready":if(s.Ready.TryGetValue(p.Id!,out var ready))ready.TrySetResult(p.Code==1);return;
            case "batch-progress":
                if(State.Batch is {} batch&&batch.Id==p.Id&&Target(batch)==s.Slot&&(s!=Mac||batch.TargetProfile==s.Profile)){var progress=JsonSerializer.Deserialize<BatchProgress>(p.Text!)!;s.LastProgress=Environment.TickCount64;if(ScreenshotCollection.IsActive(progress.State))ApplyProgress(batch,progress);else s.BatchDone?.TrySetResult(progress);}return;
            case "batch-receipt":if(s.Receipts.TryGetValue(p.Id!,out var receipt))receipt.TrySetResult(p.Code==0?null:JsonSerializer.Deserialize<BatchProgress>(p.Text!));return;
            case "batch-cancel":if(State.Batch is {} cancelled&&cancelled.Id==p.Id&&Target(cancelled)==s.Slot&&(s!=Mac||cancelled.TargetProfile==s.Profile))CancelBatch(p.Text??"Destination cancelled");return;
        }
    }
    private bool UpdatePeerSettings(HostSession s)
    {
        if(s==Surface) {
            var display=s.Displays.FirstOrDefault(d=>d.Primary)??s.Displays[0];
            peerSettingsDirty|=settings.LastRemote!=display;
            settings.LastRemote=display;
        } else {
            peerSettingsDirty|=settings.LastMacProfile!=s.Profile||!settings.LastMac.SequenceEqual(s.Displays);
            settings.LastMacProfile=s.Profile;
            settings.LastMac=s.Displays;
        }
        if(!peerSettingsDirty)return true;
        try {
            if(os.PersistPeerLayout is {} persist)persist(settings);
            else if(os.NativeInput)settings.Save();
            peerSettingsDirty=false;
            return true;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            // Keep the negotiated topology and lease live. A later HELLO can
            // retry saving this cache. Pairing operations still require a save.
            diagnostics.Record("peer-layout-persist",s.Slot,error:e);
            return false;
        }
    }
    private void Remember(string id){if(applied.Add(id)){appliedOrder.Enqueue(id);while(appliedOrder.Count>256)applied.Remove(appliedOrder.Dequeue());}}
    private bool Intent(string id,HostSession? source)
    {
        if(applied.Contains(id))return false;
        incomingApplied?.TrySetResult(false);incomingApplied=source is null?null:new(TaskCreationOptions.RunContinuationsAsynchronously);
        clipboardEpoch++;clipboardIntent=id;clipboardSource=source;ordinary=null;
        foreach(var s in Sessions){s.IncomingId=null;s.ClipboardImage.Cancel();s.Applied?.TrySetResult(false);s.Applied=null;s.OutgoingId=null;}
        if(source is not null)source.IncomingId=id;
        bool issuedAll=delivery.Running&&delivery.AllIssued||State.Batch is {} b&&b.Issued==b.Entries.Count;
        if(Busy&&!issuedAll)CancelBatch("New ordinary clipboard copy");State.UseScreenshots=false;_=Save();Publish();return true;
    }
    internal void ClipboardChanged()
    {
        if(!ready)return;
        uint number=os.Sequence();if(number==clipboardSequence)return;clipboardSequence=number;
        if(os.Owns(view.Handle)||delivery is {Running:true,HasPublished:true,OwnsClipboard:true})return;
        var id=Guid.NewGuid().ToString();if(!Intent(id,null))return;long epoch=clipboardEpoch;
        incomingWork=Dispatch(()=>ReadLocalClipboard(id,epoch,number));
    }
    private async Task ReadLocalClipboard(string id,long epoch,uint sequence)
    {
        try {
            ClipboardSnapshot? snapshot;
            if(clipboardReader is not null) {
                var result=await ReadClipboardInBackground(clipboardReader,epoch,sequence);
                if(result is null||!ClipboardReadCurrent(epoch,result.Value.Sequence))return;
                sequence=result.Value.Sequence;
                clipboardSequence=sequence;
                snapshot=result.Value.Snapshot;
            } else {
                // Test adapter for legacy synchronous fault comparisons.
                for(int n=0;;n++) {
                    if(!ClipboardReadCurrent(epoch,sequence))return;
                    try{snapshot=ReadClipboard();break;}catch(ExternalException)when(n<20){await Task.Delay(75,lifetime.Token);}
                }
            }
            ClipboardContent? content=snapshot?.Text is {} t?new(Text:t):snapshot?.Image is {} image?new(Image:await Task.Run(()=>ClipboardImageCodec.FromCapture(image),lifetime.Token)):null;
            if(!ClipboardReadCurrent(epoch,sequence))return;
            if(content is null){foreach(var s in Sessions)s.Send(new(){Kind="clip-empty",Id=id});return;}
            ordinary=content;Remember(id);foreach(var s in Sessions.Where(s=>s.Available))_=SendOrdinary(s,content,id);
        }catch(Exception e){
            if(!disposed&&!suspended&&epoch==clipboardEpoch) {
                if(clipboardReader is not null)localClipboardReadFailure=epoch;
                notice="Clipboard copy skipped: "+Error(e);Publish();
            }
        }
    }
    private bool ClipboardReadCurrent(long epoch,uint sequence) =>
        !disposed&&!suspended&&epoch==clipboardEpoch&&os.Sequence()==sequence;
    private async Task<ClipboardReadResult?> ReadClipboardInBackground(ClipboardSnapshotReader reader,long epoch,uint sequence)
    {
        long deadline=Environment.TickCount64+3000;
        int busyRetries=0;
        while(ClipboardReadCurrent(epoch,sequence)) {
            long remaining=deadline-Environment.TickCount64;
            if(remaining<=0)throw new TimeoutException("Clipboard read timed out. Copy again after the clipboard owner responds.");
            try {
                if(reader.TryRead(sequence) is {} read)
                    return await read.WaitAsync(TimeSpan.FromMilliseconds(remaining),lifetime.Token);
            }catch(ExternalException)when(busyRetries++<20) { }
            catch(TimeoutException) {throw new TimeoutException("Clipboard read timed out. Copy again after the clipboard owner responds.");}
            await Task.Delay((int)Math.Min(75,remaining),lifetime.Token);
        }
        return null;
    }
    private void ReceiveClipboard(HostSession s,Packet p)
    {
        if(!settings.Clipboard||paused||suspended||s.Suspended)return;
        if(p.Kind=="clip-intent") {
            if(applied.Contains(p.Id!)){s.Send(new(){Kind="clip-applied",Id=p.Id,Code=1});return;}
            if(s.IncomingId==p.Id&&clipboardIntent==p.Id)return;
            if(State.UseScreenshots&&p.Revision<State.LastCaptureSequence){os.CommunicationTrace?.ClipboardRejection("capture revision");s.Send(new(){Kind="clip-applied",Id=p.Id,Code=0});return;}
            Intent(p.Id!,s);return;
        }
        if(applied.Contains(p.Id!)){s.Send(new(){Kind="clip-applied",Id=p.Id,Code=1});return;}
        if(s.IncomingId!=p.Id||clipboardIntent!=p.Id||clipboardSource!=s)return;
        if(s.Connection is not {Connected:true} connection)return;
        long epoch=clipboardEpoch;
        if(p.Kind=="clip")incomingWork=Dispatch(()=>CommitOrdinary(s,connection,new(Text:p.Text),p.Id!,epoch));
        else if(p.Kind=="clip-empty"){incomingApplied?.TrySetResult(false);s.IncomingId=null;return;}
        else try {var bytes=s.ClipboardImage.Receive(p);if(bytes is not null)incomingWork=Dispatch(()=>DecodeOrdinary(s,connection,bytes,p.Id!,epoch));}catch(Exception e){incomingApplied?.TrySetResult(false);s.ClipboardImage.Cancel();s.Send(new(){Kind="clip-applied",Id=p.Id,Code=0});notice=Error(e);Publish();}
    }
    private bool ClipboardReceiveCurrent(HostSession source,PeerConnection connection,long epoch) =>
        !disposed&&!paused&&!suspended&&settings.Clipboard&&epoch==clipboardEpoch&&source.Connection==connection&&source.Available;
    private void CancelIncomingClipboard()
    {
        if(clipboardSource is not {} source||source.IncomingId is not {} id)return;
        clipboardEpoch++;
        source.IncomingId=null;
        source.ClipboardImage.Cancel();
        incomingApplied?.TrySetResult(false);
        incomingApplied=null;
        clipboardSource=null;
        clipboardIntent=null;
        source.Send(new(){Kind="clip-applied",Id=id,Code=0});
    }
    private async Task DecodeOrdinary(HostSession s,PeerConnection connection,byte[] png,string id,long epoch)
    {
        if(!ClipboardReceiveCurrent(s,connection,epoch))return;
        try {var image=await Task.Run(()=>ClipboardImageCodec.DecodePng(png),lifetime.Token);await CommitOrdinary(s,connection,new(Image:image),id,epoch);}
        catch(Exception e){if(ClipboardReceiveCurrent(s,connection,epoch)){incomingApplied?.TrySetResult(false);s.Send(new(){Kind="clip-applied",Id=id,Code=0});notice=Error(e);Publish();}}
    }
    private async Task CommitOrdinary(HostSession source,PeerConnection connection,ClipboardContent content,string id,long epoch)
    {
        // The accepted receive can post later work before transport retirement.
        // Fence the publication itself, including after decode and busy retries.
        try {
            for(int n=0;;n++) {
                if(!ClipboardReceiveCurrent(source,connection,epoch))return;
                try {if(delivery.Running)throw new ExternalException("Batch cleanup pending");os.Write(view.Handle,content);clipboardSequence=os.Sequence();mirror=null;break;}
                catch(ExternalException)when(n<40){await Task.Delay(75,lifetime.Token);}
            }
            if(!ClipboardReceiveCurrent(source,connection,epoch))return;ordinary=content;Remember(id);incomingApplied?.TrySetResult(true);source.IncomingId=null;source.Send(new(){Kind="clip-applied",Id=id,Code=1});
            foreach(var s in Sessions.Where(s=>s!=source&&s.Available))_=SendOrdinary(s,content,id);
        }catch(Exception e){if(ClipboardReceiveCurrent(source,connection,epoch)){incomingApplied?.TrySetResult(false);source.Send(new(){Kind="clip-applied",Id=id,Code=0});notice="Clipboard not applied: "+Error(e);Publish();}}
    }
    private async Task SendOrdinary(HostSession s,ClipboardContent content,string id)
    {
        if(!settings.Clipboard||!s.Available)return;
        s.Applied?.TrySetResult(false);s.OutgoingId=id;var appliedAck=s.Applied=new(TaskCreationOptions.RunContinuationsAsynchronously);long revision=++s.OutRevision;
        var connection=s.Connection!;s.Send(new(){Kind="clip-intent",Id=id,Revision=State.LastCaptureSequence});
        if(content.Text is {} text){s.Send(new(){Kind="clip",Id=id,Text=text,Revision=revision});return;}
        try {if(content.Image is {} image)foreach(var p in ClipboardImages.Packets(image.Png,image.Width,image.Height,revision)){if(s.OutgoingId!=id||s.Connection!=connection)return;if(!await connection.SendBulkAsync(p with {Id=id},lifetime.Token))break;}}
        catch(Exception){appliedAck.TrySetResult(false);}
    }
    internal void Shortcut(ShortcutAction action,string? selected=null,ToolbarGesture? toolbar=null,string? click=null)
    {
        if(!SharingLease())return;
        if(!ready)return;
        string target=selected??active;
        if(paused||suspended)return;
        if(action==ShortcutAction.CaptureScreen&&State.Enabled){Capture(target,toolbar?.Display,click);return;}
        if(action==ShortcutAction.CaptureScreen&&target==DeviceSlots.Desktop){CaptureOrdinary(toolbar?.Display);return;}
        if(action==ShortcutAction.Paste){var scope=recovery;long route=routeGeneration;_=Dispatch(()=>Paste(target,scope,route,toolbar,click));return;}
        if(target==DeviceSlots.Desktop){os.Keys(action);return;}
        var s=Find(target);if(s?.Available==true)s.Send(new(){Kind="action",Id=Guid.NewGuid().ToString(),Code=(int)action,ToolbarClick=click});
    }
    private void SelectScreenshots()
    {
        incomingApplied?.TrySetResult(false);incomingApplied=null;clipboardEpoch++;clipboardIntent=null;clipboardSource=null;ordinary=null;
        foreach(var s in Sessions){s.IncomingId=null;s.ClipboardImage.Cancel();s.Applied?.TrySetResult(false);s.Applied=null;}
    }
    private Box CaptureBounds(DisplayInfo? bound)
    {
        if(bound!=null)return bound.Bounds;
        var display=locals.FirstOrDefault(d=>d.Primary)??locals[0];
        if(os.NativeInput&&Native.GetCursorPos(out var p))
            display=locals.FirstOrDefault(d=>d.Bounds.Contains(new(p.X,p.Y)))??display;
        return display.Bounds;
    }
    private void CaptureOrdinary(DisplayInfo? bound=null)
    {
        if(captureJobs.Count>=16){notice="Capture queue busy; wait for the pending screenshot.";Publish();return;}
        string id=Guid.NewGuid().ToString();Intent(id,null);long epoch=clipboardEpoch;
        var bounds=CaptureBounds(bound);
        captureJobs.Add(id);var previous=captureTail;
        incomingWork=captureTail=Dispatch(()=>CaptureOrdinaryWork(id,epoch,bounds,previous,bound));
    }
    private async Task CaptureOrdinaryWork(string id,long epoch,Box bounds,Task previous,DisplayInfo? bound)
    {
        try {
            await previous;var image=await Task.Run(()=>{ToolbarGesture.VerifyCapture(os,bound);return os.Capture(bounds);},lifetime.Token);var content=new ClipboardContent(Image:image);
            for(int n=0;;n++) {
                if(epoch!=clipboardEpoch||suspended||disposed)return;
                try{os.Write(view.Handle,content);clipboardSequence=os.Sequence();break;}catch(ExternalException)when(n<20){await Task.Delay(75,lifetime.Token);}
            }
            ordinary=content;Remember(id);foreach(var s in Sessions.Where(s=>s.Available))_=SendOrdinary(s,content,id);
        }catch(Exception e){notice="Screenshot skipped: "+Error(e);Publish();}
        finally{captureJobs.Remove(id);}
    }
    private void Capture(string target,DisplayInfo? bound=null,string? click=null)
    {
        try {
            if(Busy)throw new InvalidOperationException("Cancel the active batch before capturing.");
            var s=Find(target);if(s is not null&&!s.Available)throw new IOException("Capture destination is unavailable.");
            if(captureJobs.Count>=ScreenshotCollection.MaxCount)throw new IOException("Screenshot storage is busy; retry after pending captures finish.");
            if(Slots>=15&&Sessions.Any(peer=>peer.Available&&peer.CollectionCapacity==15&&State.Entries.Any(e=>e.Device==peer.Slot&&e.State=="Pending")))throw new IOException("Finish pending captures on the earlier receiver first.");
            if(s is not null&&Slots>=s.CollectionCapacity)throw new IOException($"This receiver supports {s.CollectionCapacity} images. Finish this batch or capture on an updated device.");
            var entry=collection.Reserve(s?.Slot??"Host",s==Mac?s.Profile:"");SelectScreenshots();notice="";var journal=Save();Publish();
            string epoch=State.CollectionId;
            if(s is not null){var connection=s.Connection;_=Dispatch(()=>RequestCapture(s,entry,journal,epoch,connection,click));return;}
            var bounds=CaptureBounds(bound);
            captureJobs.Add(entry.Id);var previous=captureTail;
            captureTail=Dispatch(()=>CaptureLocal(previous,journal,entry,epoch,bounds,bound));
        }catch(Exception e){notice=Error(e);Publish();}
    }
    private async Task CaptureLocal(Task previous,Task journal,ScreenshotEntry entry,string epoch,Box bounds,DisplayInfo? bound)
    {
        bool Current()=>!disposed&&State.CollectionId==epoch&&entry.State=="Pending";
        try {
            await previous;await journal;
            if(!Current())return;
            byte[] png;
            await codec.WaitAsync(lifetime.Token);
            try{png=await Task.Run(()=>{using var capture=FlightRecorder.Measure(Op.Capture);ToolbarGesture.VerifyCapture(os,bound);return os.Capture(bounds).Png;},lifetime.Token);}finally{codec.Release();}
            if(!Current())return;
            await PersistImage(entry,png);
            if(Current())FinishCapture(entry,png);
        }catch(Exception e){if(Current())FailCapture(entry,Error(e));}
        finally{captureJobs.Remove(entry.Id);}
    }
    private async Task RequestCapture(HostSession s,ScreenshotEntry entry,Task journal,string epoch,PeerConnection? connection,string? click)
    {
        bool Current()=>!disposed&&State.CollectionId==epoch&&entry.State=="Pending"&&connection==s.Connection;
        try {
            await journal;
            if(Current()&&(!s.Available||!s.Send(new(){Kind="collection-capture",Id=entry.Id,Revision=entry.Sequence,Text=epoch,ToolbarClick=click})))
                FailCapture(entry,"Capture request not delivered; no local substitute.");
        }catch(Exception e){if(Current())FailCapture(entry,Error(e));}
    }
    private Task PersistImage(ScreenshotEntry entry,byte[] png)
    {
        var image=entry with {};
        int budget=State.BudgetMiB;
        var known=State.Entries.Select(e=>e with {}).ToList();
        return Persist(()=>{
            if(image.State!="Captured"||!vault.Has(image.Id))vault.SaveImage(image,png,budget,known);
        });
    }
    private void FinishCapture(ScreenshotEntry entry,byte[] png,PeerConnection? cachedSource=null)
    {
        if(collection.Complete(entry.Id,png)){_=Save();Publish();PublishCapture(entry,png,cachedSource);}
    }
    private void FailCapture(ScreenshotEntry entry,string error)
    {
        collection.Fail(entry.Id,error);notice=error;_=Save();Publish();
    }
    private void ReceiveCapture(HostSession s,Packet p)
    {
        var entry=collection.Find(p.Id!);if(entry is null||entry.Device!=s.Slot||entry.Sequence!=p.Revision||s==Mac&&entry.SourceProfile!=s.Profile)return;
        try {
            if(p.Kind=="collection-image-start") {
                if(p.Text!=State.CollectionId)return;
                if(captureJobs.Contains(entry.Id))return;
                if(entry.State=="Captured"&&entry.Hash!=p.Hash)throw new InvalidDataException("Conflicting duplicate screenshot.");
                if(captureJobs.Count>=ScreenshotCollection.MaxCount)throw new IOException("Screenshot storage is busy.");
                if(State.Entries.Where(e=>e.Id!=entry.Id&&e.State=="Captured").Sum(e=>(long)e.Bytes)+reservedImages.Where(e=>e.Key!=entry.Id).Sum(e=>(long)e.Value)+p.TotalBytes>(long)State.BudgetMiB*1024*1024)throw new IOException("Capture exceeds collection budget.");
                reservedImages[entry.Id]=p.TotalBytes;s.CaptureReservations.Add(entry.Id);s.Captures[entry.Id]=new();
            }
            if(!s.Captures.TryGetValue(p.Id!,out var receiver))return;
            byte[]? png=receiver.Receive(CollectionWire.BaseImage(p));if(png is null)return;s.Captures.Remove(p.Id!);
            string epoch=State.CollectionId;var connection=s.Connection;
            captureJobs.Add(entry.Id);
            _=Dispatch(()=>StoreRemoteCapture(s,connection,entry,png,epoch));
        }catch(Exception e){ReleaseCapture(s,entry.Id);FailCapture(entry,Error(e));s.Send(new(){Kind="collection-ack",Id=p.Id,Code=0});}
    }
    private async Task StoreRemoteCapture(HostSession s,PeerConnection? connection,ScreenshotEntry entry,byte[] png,string epoch)
    {
        bool Current()=>!disposed&&State.CollectionId==epoch&&s.Connection==connection&&connection?.Connected==true&&s.CaptureReservations.Contains(entry.Id);
        try {
            if(!Current())return;
            await codec.WaitAsync(lifetime.Token);
            try{await Task.Run(()=>ClipboardImageCodec.DecodePng(png),lifetime.Token);}finally{codec.Release();}
            if(!Current())return;
            await PersistImage(entry,png);
            if(!Current())return;
            // Windows captures are saved in the Client vault before upload.
            // Skip only the unsolicited echo to that exact source connection.
            FinishCapture(entry,png,s==Surface?connection:null);
            s.Send(new(){Kind="collection-ack",Id=entry.Id,Code=1});
        }catch(Exception e){
            if(Current()){FailCapture(entry,Error(e));s.Send(new(){Kind="collection-ack",Id=entry.Id,Code=0});}
        }finally{
            ReleaseCapture(s,entry.Id);captureJobs.Remove(entry.Id);
            // A reconnect may have asked for the cached capture while the old
            // write still owned it. Ask again after that work releases the ID.
            if(!disposed&&epoch==State.CollectionId&&State.Entries.Contains(entry)&&entry.State=="Failed"
                &&connection!=s.Connection&&s.Available&&(s!=Mac||entry.SourceProfile==s.Profile))
                s.Send(new(){Kind="collection-query",Id=entry.Id,Revision=entry.Sequence,Text=epoch});
        }
    }
    private void PublishCapture(ScreenshotEntry entry,byte[] png,PeerConnection? cachedSource)
    {
        if(State.UseScreenshots&&State.LastCaptureSequence==entry.Sequence&&entry.Sequence>manualMirrorThrough&&!Busy){long generation=capturePublicationEpoch;_=MirrorCapture(entry,png,generation);}
        // Explicit staging and copy requests still transfer and require an ACK.
        foreach(var s in Sessions.Where(s=>s.Available&&s.Connection!=cachedSource&&Slots<=s.CollectionCapacity))_=SendStored(s,entry,lifetime.Token);
    }
    private async Task MirrorCapture(ScreenshotEntry entry,byte[] png,long generation)
    {
        try {var image=await Task.Run(()=>ClipboardImageCodec.DecodePng(png),lifetime.Token);for(int n=0;n<21;n++) {
            if(generation!=capturePublicationEpoch||Busy||!State.UseScreenshots||State.LastCaptureSequence!=entry.Sequence)return;
            try{os.Write(view.Handle,new(Image:image,ScreenshotId:entry.Id));clipboardSequence=os.Sequence();mirror=(entry.Id,clipboardSequence);return;}catch(ExternalException){await Task.Delay(75,lifetime.Token);}
        }}catch(Exception e){notice="Screenshot clipboard unavailable: "+Error(e);Publish();}
    }
    private async Task<bool> SendStored(HostSession s,ScreenshotEntry entry,CancellationToken ct)
    {
        var connection=s.Connection;if(connection is null)return false;bool held=false;
        string epoch=State.CollectionId;var snapshot=entry with {};
        var trace=os.CommunicationTrace?.Post("upload semaphore");
        try {await s.Upload.WaitAsync(ct);held=true;trace?.Start();if(s.Connection!=connection)return false;byte[] png=await Task.Run(()=>vault.Read(snapshot),ct);
            if(disposed||State.CollectionId!=epoch||s.Connection!=connection||Slots>s.CollectionCapacity)return false;
            foreach(var p in CollectionWire.Image(png,snapshot,epoch))if(!await connection.SendBulkAsync(p,ct))return false;return true;
        }catch(Exception){trace?.Fault();return false;}finally{if(held)s.Upload.Release();trace?.Finish();}
    }
    private static string Target(CollectionBatch b)=>b.Target.Length>0?b.Target:b.Remote?DeviceSlots.Surface:DeviceSlots.Desktop;
    private async Task Probe(HostSession s,CancellationToken ct)
    {
        string id=Guid.NewGuid().ToString();var answer=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);s.Probes[id]=answer;
        try{
            if(!s.Send(new(){Kind="clip-probe",Id=id}))throw new IOException("Destination clipboard is not ready.");
            os.CommunicationTrace?.Probe("request enqueued");
            if(!await answer.Task.WaitAsync(TimeSpan.FromSeconds(3),ct))throw new IOException("Destination clipboard is not ready.");
        }catch(TimeoutException){os.CommunicationTrace?.Probe("request expired");throw;}finally{s.Probes.Remove(id);}
    }
    private async Task Paste(string target,RecoverySession? scope,long route,ToolbarGesture? toolbar,string? click)
    {
        if(Busy)return;pasting=true;long operation=++pasteGeneration;BatchFocus focus=default;
        string phase="route and lease";
        try {
            RequireSharingLease(scope);
            if(route!=routeGeneration||target!=active)throw new IOException("Paste target changed.");CheckToolbar(toolbar);if(target==DeviceSlots.Desktop)focus=toolbar?.Focus??os.Focus();
            ClipboardChanged();var s=Find(target);
            // Flush pending source notifications. An unavailable inactive client
            // never blocks the other destination or destroys its state.
            phase="clipboard probe";
            foreach(var client in Sessions.Where(c=>c.Available))try{await Probe(client,lifetime.Token);}catch when(client!=s){}
            phase="clipboard application";
            for(int attempt=0;attempt<8;attempt++) {
                var pending=incomingApplied;
                if(pending is not null&&!await pending.Task.WaitAsync(TimeSpan.FromSeconds(12),lifetime.Token)){if(pending!=incomingApplied)continue;throw new IOException("Incoming clipboard publication failed.");}
                var work=incomingWork;
                await work.WaitAsync(TimeSpan.FromSeconds(12),lifetime.Token);
                if(clipboardReader is not null)ClipboardChanged();
                if(pending==incomingApplied&&work==incomingWork)break;
                if(attempt==7)throw new IOException("Clipboard changed during Paste. Try again.");
            }
            if(route!=routeGeneration||target!=active)throw new IOException("Paste target changed.");
            RequireSharingLease(scope);
            phase="paste dispatch";CheckToolbar(toolbar);
            if(State.Enabled&&State.UseScreenshots&&Slots>0){await PasteCollection(target,focus,scope,toolbar,click);return;}
            if(s is not null) {
                if(!s.Available)throw new IOException("Destination unavailable.");
                if(settings.Clipboard&&clipboardReader is not null&&localClipboardReadFailure==clipboardEpoch)
                    throw new IOException("Latest clipboard copy could not be read. Copy again before pasting remotely.");
                for(int n=0;n<4;n++){var ack=s.Applied;if(ack is not null&&!await ack.Task.WaitAsync(TimeSpan.FromSeconds(12),lifetime.Token))throw new IOException("Clipboard was not applied on destination.");if(ack==s.Applied)break;}
                RequireSharingLease(scope);
                if(route!=routeGeneration)throw new IOException("Destination changed before Paste.");CheckToolbar(toolbar);s.Send(new(){Kind="action",Id=Guid.NewGuid().ToString(),Code=(int)ShortcutAction.Paste,ToolbarClick=click});
            }else{if(os.Focus()!=focus)throw new IOException("Paste focus changed.");RequireSharingLease(scope);os.Keys(ShortcutAction.Paste);}
        }catch(Exception e){os.CommunicationTrace?.PasteFailure(phase,e);notice="Paste not completed: "+Error(e);if(collection.Busy)collection.Cancel(notice);_=Save();Publish();}
        finally {if(operation==pasteGeneration)pasting=false;Publish();}
    }
    private async Task PasteCollection(string target,BatchFocus focus,RecoverySession? scope,ToolbarGesture? toolbar,string? click)
    {
        using var batchOperation=FlightRecorder.Measure(Op.Batch);
        if(Find(target) is {} receiver&&Slots>receiver.CollectionCapacity)
            throw new IOException($"This receiver supports {receiver.CollectionCapacity} images. Batch retained. Choose an updated destination.");
        string profile=target==DeviceSlots.Mac?Mac.Profile:"";
        if(State.RetryFromId is null&&State.Batch is {} previousAttempt) {
            if(previousAttempt.State!="Completed"&&Target(previousAttempt)!=target)
                throw new IOException($"Return to {Target(previousAttempt)} to resume, or review and Set retry point to change targets.");
            if(previousAttempt.TargetProfile.Length>0&&previousAttempt.TargetProfile!=profile)
                throw new IOException("Mac account changed. Review the interrupted batch and Set retry point; no cross-account replay.");
            if(previousAttempt is {Remote:true,Dispatched:true,ReceiptConfirmed:false}) {
                await ResolveBatchReceipt(previousAttempt);
                if(previousAttempt.State!="Completed") {
                    notice=previousAttempt.Prepared>previousAttempt.Issued
                        ?"One paste may have been issued. Check the destination before setting a retry point."
                        :"Receipt checked. Refocus the original destination and press screenshot Paste again to resume.";
                    Publish();
                }
                // A receipt lookup can take time. Require a fresh user gesture
                // before a receiver snapshots its foreground window for Paste.
                return;
            }
        }
        RequireSharingLease(scope);
        var batch=collection.RequestBatch(target!=DeviceSlots.Desktop,target,profile)!;executingBatch=batch.Id;capturePublicationEpoch++;batchCancel?.Dispose();batchCancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,scope?.Token??CancellationToken.None);batchCancel.CancelAfter(TimeSpan.FromMinutes(12));var ct=batchCancel.Token;
        BatchProgress? terminal=null;
        try {
            await Save();
            var s=Find(target);
            if(s!=Surface)Publish();
            if(s is not null){
                var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                s.Ready[batch.Id]=ready;
                try{
                    ct.ThrowIfCancellationRequested();
                    RequireSharingLease(scope);
                    // Windows serializes commands behind prior view projections.
                    // Capture focus before posting this attempt's Waiting view.
                    // No input is issued until staging and focus revalidation.
                    CheckToolbar(toolbar);
                    if(active!=target||!s.Available||!s.Send(new(){Kind="batch-prepare",Id=batch.Id,ToolbarClick=click}))
                        throw new IOException("Destination unavailable during paste preparation.");
                    if(s==Surface)Publish();
                    if(!await ready.Task.WaitAsync(TimeSpan.FromSeconds(5),ct))throw new IOException("Destination focus not ready.");
                }finally{s.Ready.Remove(batch.Id);}
            }
            while(!collection.Ready(batch)){await Task.Delay(50,ct);if(active!=target)throw new IOException("Destination changed.");}
            if(s is not null) {
                batch.State="Staging";Publish();
                foreach(string id in batch.Entries.Skip(batch.StartIndex)){ct.ThrowIfCancellationRequested();if(!s.Available||active!=target)throw new IOException("Destination changed/disconnected.");var ack=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);s.ImageAcks[id]=ack;try{if(!await SendStored(s,collection.Find(id)!,ct)||!await ack.Task.WaitAsync(TimeSpan.FromSeconds(30),ct))throw new IOException("Screenshot staging failed.");}finally{s.ImageAcks.Remove(id);}}
                batch.State="Pasting";batch.Dispatched=true;s.LastProgress=Environment.TickCount64;s.BatchDone=new(TaskCreationOptions.RunContinuationsAsynchronously);await Save();
                foreach(var client in Sessions.Where(c=>c.Available))client.Send(new(){Kind="batch-lease",Id=batch.Id});
                ct.ThrowIfCancellationRequested();RequireSharingLease(scope);CheckToolbar(toolbar);if(active!=target||!s.Available||batch.Entries.Count>s.CollectionCapacity||!s.Send(new(){Kind="batch-begin",Id=batch.Id,Code=batch.StartIndex,Text=JsonSerializer.Serialize(batch)}))throw new IOException("Batch dispatch failed.");Publish();
                while(!s.BatchDone.Task.IsCompleted){await Task.Delay(100,ct);if(Environment.TickCount64-s.LastProgress>30000)throw new TimeoutException("Paste progress timed out; retain collection and reconcile before retry.");}
                terminal=await s.BatchDone.Task;
            }else {
                batch.State="Pasting";Publish();foreach(var client in Sessions.Where(c=>c.Available))client.Send(new(){Kind="batch-lease",Id=batch.Id});
                terminal=await delivery.Run(batch.Entries.Select(id=>collection.Find(id)! with {}).ToList(),vault.Read,State.PasteDelayMs,focus,
                    p=>{if(!ct.IsCancellationRequested&&ScreenshotCollection.IsActive(p.State))ApplyProgress(batch,p);},ct,batch.StartIndex,batch.Id,
                    persist:p=>{
                        if(p.Prepared>p.Issued&&active!=target)throw new IOException("Destination changed.");
                        return Persist(()=>vault.SaveReceipt(batch.Id,p));
                    },checkLease:()=>{RequireSharingLease(scope);CheckToolbar(toolbar);});
            }
        }catch(Exception e){
            collection.Cancel(Error(e));
            notice=batch.Detail;
            _=Save();Publish();
        }
        finally {foreach(var s in Sessions){s.Send(new(){Kind="batch-release",Id=batch.Id});s.BatchDone=null;}executingBatch=null;}
        if(terminal is not null&&State.Batch?.Id==batch.Id){pasting=false;ApplyProgress(batch,terminal);if(State.Batch?.State=="Completed")await Complete(batch,terminal);}
    }
    private CancellationTokenSource? receiptCheck;

    private async Task ResolveBatchReceipt(CollectionBatch batch)
    {
        var destination=Find(Target(batch));
        if(destination is not {Available:true,Connection:{} connection})
            throw new IOException($"Reconnect {Target(batch)} to check its previous delivery receipt.");
        if(destination==Mac&&destination.Profile!=batch.TargetProfile)
            throw new IOException("The original Mac account is unavailable. Review the destination before setting a retry point.");

        using var check=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(check.Token);
        receiptCheck=check;
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        void RequireSameDestination()
        {
            deadline.Token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(State.Batch,batch)||!destination.Available||destination.Connection!=connection||
                destination==Mac&&destination.Profile!=batch.TargetProfile)
                throw new IOException("The batch or its destination changed. Collection retained.");
        }

        // The receiver can still be cleaning up its previous clipboard
        // publication. Poll the same session briefly for a terminal receipt.
        try {
            if(!destination.Send(new(){Kind="batch-cancel",Id=batch.Id,Text="Checking saved delivery receipt"}))
                throw new IOException("Could not request receipt settlement. Collection retained.");
            while(true) {
                RequireSameDestination();
                var reply=new TaskCompletionSource<BatchProgress?>(TaskCreationOptions.RunContinuationsAsynchronously);
                destination.Receipts[batch.Id]=reply;
                if(!destination.Send(new(){Kind="batch-status",Id=batch.Id}))
                    throw new IOException("Could not check the saved receipt. Collection retained.");
                var receipt=await reply.Task.WaitAsync(deadline.Token);
                RequireSameDestination();
                if(receipt is null)
                    throw new IOException("No saved receipt. Check what arrived before choosing Set retry point.");
                if(ScreenshotCollection.IsActive(receipt.State)) {
                    await Task.Delay(200,deadline.Token);
                    continue;
                }
                if(collection.ReconcileReceipt(batch.Id,receipt))await Complete(batch,receipt);
                else await Save();
                return;
            }
        }catch(OperationCanceledException) when(!lifetime.IsCancellationRequested) {
            throw new IOException(check.IsCancellationRequested?"Receipt check cancelled. Collection retained.":
                "The destination has not settled its previous paste. Collection retained. Check the receipt again.");
        }finally{receiptCheck=null;destination.Receipts.Remove(batch.Id);}
    }

    internal Task PrepareBatchResume()=>Dispatch(PrepareBatchResumeCore);

    private async Task PrepareBatchResumeCore()
    {
        if(!ready||Busy||!SharingLease()||!State.Enabled||State.RetryFromId is not null||
            State.Batch is not {State:"Cancelled" or "Uncertain" or "Failed"} batch)return;
        pasting=true;
        var clipboardAtRequest=clipboardEpoch;
        Publish();
        try {
            if(batch is {Remote:true,Dispatched:true,ReceiptConfirmed:false})await ResolveBatchReceipt(batch);
            if(batch.State=="Completed")return;
            if(!ReferenceEquals(State.Batch,batch)||!SharingLease()||!State.Enabled||clipboardEpoch!=clipboardAtRequest)
                throw new IOException("Batch, sharing or clipboard changed. Review the collection and prepare again.");
            if(batch.Prepared>batch.Issued)
                throw new IOException("One paste may have been issued. Check the destination before setting a retry point.");
            if(batch.Issued>=batch.Entries.Count)
                throw new IOException("All paste commands were issued. Check the application before choosing a retry point.");
            if(!batch.Entries.SequenceEqual(State.Entries.OrderBy(entry=>entry.Sequence)
                    .Take(batch.Entries.Count).Select(entry=>entry.Id)))
                throw new IOException("Collection order changed. Review it before setting a retry point.");
            State.UseScreenshots=true;
            await Save();
            notice=$"Ready to resume on {Target(batch)}. Refocus the original application and use screenshot Paste.";
        }catch(Exception e){notice=Error(e);}
        finally{pasting=false;Publish();}
    }

    private void ApplyProgress(CollectionBatch batch,BatchProgress progress)
    {
        FlightRecorder.Note(FlightId.Delivery,progress.State switch{"Completed"=>1,"Attempted"=>2,"Failed"=>3,"Cancelled"=>4,"Uncertain"=>5,_=>0},progress.Prepared,progress.Issued,progress.Read);
        if(State.Batch?.Id!=batch.Id)return;
        try {
            bool interrupted=!collection.Busy;
            collection.ApplyProgress(batch.Id,progress);
            if(!interrupted)notice=progress.Detail;
            _=Save();Publish();
        }
        catch(Exception e){CancelBatch("Invalid destination progress: "+Error(e));}
    }
    private async Task Complete(CollectionBatch batch,BatchProgress progress)
    {
        if(mirror is {} stamp&&batch.Entries.Contains(stamp.Id))try{if(os.ClearScreenshot(view.Handle,stamp.Id,stamp.Sequence)){clipboardSequence=os.Sequence();mirror=null;}}catch(ExternalException){}
        foreach(var s in Sessions.Where(s=>s.Available))
            foreach(var ids in batch.Entries.Chunk(s.CollectionCapacity))
                s.Send(new(){Kind="collection-cleanup",Id=batch.Id,Text=JsonSerializer.Serialize(ids)});
        pasting=false;
        notice=collection.ResetCompleted()?"Delivery sequence completed; collection cleared: 0. Recovery available; application acceptance unverified.":"Delivery sequence completed; auto-clear is off. Application acceptance unverified.";
        await Save();Publish();
    }
    internal void CancelBatch(string reason="Batch cancelled",bool persist=true)=>CancelBatchCore(reason,persist,true);
    private void CancelBatchCore(string reason,bool persist,bool publish)
    {
        if(!ready)return;
        receiptCheck?.Cancel();batchCancel?.Cancel();delivery.Cancel();collection.Cancel(reason);
        if(State.Batch is {} b){foreach(var s in Sessions)s.Send(new(){Kind="batch-cancel",Id=b.Id,Text=reason});}
        notice=reason+". Collection retained.";if(publish){if(persist)_=Save();Publish();}
    }
    internal void Clear(){if(!ready)return;try{if(Busy)throw new IOException("Cancel Batch and wait for cleanup first.");collection.Clear();foreach(var s in Sessions)ReleaseCaptures(s);notice="Collection cleared: 0.";_=Save();Publish();}catch(Exception e){notice=Error(e);Publish();}}
    internal void Restore(){try{collection.RestoreLast();notice="Last batch restored; review previous destination before repeating.";_=Save();Publish();}catch(Exception e){notice=Error(e);Publish();}}
    internal void Retry(string id){try{collection.ArmRetry(id);notice="Retry point set; refocus destination and press mouse Paste.";_=Save();Publish();}catch(Exception e){notice=Error(e);Publish();}}
    internal Task CopySelected(string id,string? target=null)=>Dispatch(()=>CopySelectedWork(id,target));
    private async Task CopySelectedWork(string id,string? target)
    {
        if(!ready||Busy||collection.Find(id) is not {State:"Captured"} e)return;
        long publication=++capturePublicationEpoch,route=routeGeneration;
        string epoch=State.CollectionId;
        manualMirrorThrough=State.LastCaptureSequence;
        try {
            bool Current()=>!disposed&&!Busy&&route==routeGeneration&&epoch==State.CollectionId&&publication==capturePublicationEpoch;
            var s=Find(target??active);
            if(s is not null&&Slots>s.CollectionCapacity)
                throw new IOException($"This receiver supports {s.CollectionCapacity} images. Select an updated destination to copy.");
            if(s is null){
                uint sequence=os.Sequence();var image=e with {};
                var picture=await Task.Run(()=>ClipboardImageCodec.DecodePng(vault.Read(image)),lifetime.Token);
                if(!Current()||sequence!=os.Sequence())return;
                os.Write(view.Handle,new(Image:picture));clipboardSequence=os.Sequence();
            }else{
                var connection=s.Connection;
                var ack=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);s.ImageAcks[id]=ack;
                try {
                    if(!await SendStored(s,e,lifetime.Token)||!await ack.Task.WaitAsync(TimeSpan.FromSeconds(30),lifetime.Token))
                        throw new IOException("Selected screenshot was not staged.");
                    if(Current()&&s.Connection==connection)s.Send(new(){Kind="collection-copy",Id=id});
                }finally{if(s.ImageAcks.GetValueOrDefault(id)==ack)s.ImageAcks.Remove(id);}
            }
        }
        catch(Exception ex){notice=Error(ex);Publish();}
    }
    internal bool Message(int message,nint parameter)=>delivery.HandleMessage(message,parameter);
    internal Task Flush()=>ready?saves:initialization;
    internal async Task<bool> PrepareExit()
    {
        CancelArm();CancelRestart();recoveryAvailable=false;
        foreach(var slot in Sessions)RevokeFiles(slot,GrantReason.HostExit);connectWhenReady=false;
        try{await initialization.WaitAsync(TimeSpan.FromSeconds(5));}catch(TimeoutException){return false;}
        CancelBatch("Application closing");
        for(int n=0;n<100&&(pasting||delivery.Running||captureJobs.Count>0);n++)await Task.Delay(50);
        if(pasting||delivery.Running||captureJobs.Count>0)return false;
        try{
            Task pending;
            long deadline=Environment.TickCount64+5000;
            do{pending=saves;await pending.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(0,deadline-Environment.TickCount64)));}while(pending!=saves);
        }catch(TimeoutException){return false;}
        await PrepareFilesExit();
        return true;
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        StopPhysicalPump();
        CancelArm();physicalPump.Dispose();
        if(recovery is {} run){run.Revoke(RecoveryStop.Closed);run.ScheduleDispose();}
        DisconnectCore(false, GrantReason.HostExit);lifetime.Cancel();input?.Dispose();timer.Dispose();
        if(os.NativeInput){Native.RemoveClipboardFormatListener(view.Handle);Native.WTSUnRegisterSessionNotification(view.Handle);}
        mobileDiagnostics.Dispose();
        if(files is {} opened){Volatile.Write(ref closingFiles,true);_=Task.Run(async()=>{try{(await opened).Dispose();}catch(IOException){}});}
    }
}
