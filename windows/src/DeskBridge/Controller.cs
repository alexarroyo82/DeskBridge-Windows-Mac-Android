using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed partial class Controller : IDisposable
{
    private enum ClientInputTransition { Attached=1, Retired, Entered, Released, Suspended, Resumed, DisplayChanged, Rejected }
    private readonly Settings settings;
    private readonly HostEngine? hostEngine;
    private readonly SettingsForm view;
    private readonly ControllerServices services;
    private readonly DiagnosticLog log;
    private readonly ClipboardGate clipboardGate=new();
    private readonly ClipboardImageReceiver imageReceiver=new();
    private readonly SemaphoreSlim imageCodec=new(1);
    private readonly InputInjector injector=new();
    private readonly SessionGate session=new();
    // One ordered dispatch consumer. UI revocation and native ledger updates
    // serialize here. No UI calls or waits for window work inside this lock.
    private readonly object receiver=new();
    private readonly ReceiverReceipts receipts=new();
    private bool receiptCapable;
    private long receiverFence;
    private bool RouteActive {get {lock(receiver)return session.Active;}}
    internal bool FixtureHoldsInput {get {lock(receiver)return injector.PendingRelease;}}
    private void ResetReceiver()
    {
        Debug.Assert(Monitor.IsEntered(receiver));
        receiverFence=Stopwatch.GetTimestamp();
        receipts.EndRoute();
        session.Reset();
        injector.Release();
    }
    private readonly ShortcutCommandGate shortcutCommands=new();
    private readonly ShortcutActionQueue shortcutQueue=new();
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer safety=new() {Interval=100};
    private readonly System.Windows.Forms.Timer clipboardRetry=new() {Interval=75};
    private volatile CancellationTokenSource? running;
    private volatile PeerConnection? peer;
    private InputCapture? capture;
    private volatile bool suspended,peerSuspended,paused,disposed;
    private int clipAttempts;
    private ClipboardContent? incomingClipboard;
    private CancellationTokenSource? clipboardJob;
    private long clipboardEpoch,clipboardRevision;
    private bool peerImages,peerIdentify;
    private bool peerActions,pendingLocalCapture;
    private uint clipboardSequence;
    private bool readingClipboard;
    private int safetyTicks;
    private List<DisplayInfo> locals;
    internal bool Started=>hostEngine?.Started??(running is not null);
    internal bool Connected=>hostEngine?.Connected??(peer?.Connected==true);
    internal bool UiProgressAllowed=>hostEngine?.UiProgressAllowed??true;
    internal bool StartupReady(bool requiresSharing)=>hostEngine?.StartupReady(requiresSharing)??true;
    internal bool Paused=>hostEngine?.Paused??(paused || capture is {Enabled:false});
    internal bool CanChangeMode=>hostEngine?.CanChangeMode??!CollectionBusy;
    internal void RevokeMobile()=>hostEngine?.RevokeMobile();
    internal void PairMobile()=>hostEngine?.PairMobile();
    internal Controller RecreateForMode()
    {
        Dispose();view.TrayUpdated=null;return new(settings,view,services);
    }
    internal Controller(Settings settings,SettingsForm view,ControllerServices? services=null)
    {
        this.settings=settings;this.view=view;this.services=services??new();injector=this.services.Injector??new();
        log=new(Path.Combine(this.services.VaultRoot??Settings.Folder,"diagnostics.jsonl")) {Enabled=settings.Diagnostics};
        if(settings.Mode=="Host") {locals=this.services.Displays();hostEngine=new(settings,view,this.services);return;}
        view.TrayUpdated=count=>log.Record("tray-count",settings.Mode,count:count);
        locals=this.services.Displays();view.Arrangement.SetDisplays(locals,settings.LastRemote,settings);
        if(this.services.NativeInput) {Native.AddClipboardFormatListener(view.Handle);Native.WTSRegisterSessionNotification(view.Handle,0);}
        clipboardSequence=this.services.Sequence();
        view.ConnectionChanged(settings.Mode=="Host"?$"Disconnected · Host address: {Environment.MachineName} · TCP {settings.Port}":"Disconnected",false);
        safety.Tick+=(_,_)=>SafetyTick();if(this.services.NativeInput)safety.Start();
        clipboardRetry.Tick+=(_,_)=>RetryClipboard();
        InitializeCollection();
        EnsureHostCapture();
    }
    internal void Connect()
    {
        if(hostEngine is not null){hostEngine.Connect();return;}
        Disconnect();
        paused=false;peerSuspended=false;suspended=!services.Interactive();
        string mode=settings.Mode,host=settings.Host;int port=settings.Port;
        if(!settings.ValidPort(port)||!Settings.ValidAddress(host))
            throw new InvalidOperationException("Check the saved Host address and TCP port before connecting.");
        settings.NoteEndpoint(3);
        string code=settings.PairingCode;_=Pairing.Parse(code);
        running=new();var owner=running;
        var permit=services.Lifecycle?.PermitSharing();
        bool SharingAllowed(){lock(receiver)return running==owner&&permit?.Invoke()!=false;}
        view.ConnectionChanged("Starting…",true);
        _=Task.Run(async()=> {
            bool failed=false;
            try {
                if(mode=="Host")throw new InvalidOperationException("Reopen DeskBridge to change mode.");
                {
                    int failures=0;
                    const int maxAttempts=6;
                    bool SafeToRetry(){
                        if(!SharingAllowed()||disposed||paused||suspended||!services.Interactive())return false;
                        lock(receiver)return peer==null&&!injector.Active&&!injector.PendingRelease;
                    }
                    while(!owner.IsCancellationRequested && SharingAllowed()) {
                        bool authenticating=false;
                        long authenticatedAt=0;
                        try {
                            if(failures>0&&!SafeToRetry())throw new InvalidOperationException("Reconnect stopped · check local control before connecting.");
                            await UI(()=>view.ConnectionChanged("Connecting to "+host+"…",true),owner);
                            using var tcp=new TcpClient(AddressFamily.InterNetwork);
                            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner.Token)) {
                                timeout.CancelAfter(5000);
                                var addresses=await Dns.GetHostAddressesAsync(host,timeout.Token);
                                var address=addresses.FirstOrDefault(a=>a.AddressFamily==AddressFamily.InterNetwork && Lan.Allowed(a)) ?? throw new InvalidOperationException("Host must resolve to a private IPv4 LAN address.");
                                await tcp.ConnectAsync(address,port,timeout.Token);
                            }
                            authenticating=true;
                            using var p=await PeerConnection.Authenticate(tcp,false,code,null,owner.Token);
                            authenticating=false;authenticatedAt=Environment.TickCount64;
                            if(failures>0&&!SafeToRetry())throw new InvalidOperationException("Reconnect cancelled · check local control.");
                            await RunPeer(p,owner,permit);
                            break;
                        } catch(Exception e) when(!owner.IsCancellationRequested) {
                            // RunPeer's finally and the socket's using scope have
                            // already completed. Never retry a rejected handshake,
                            // protocol violation, expired command or input fault.
                            bool transient=e is SocketException or PeerHeartbeatTimeoutException or EndOfStreamException or
                                IOException {InnerException:SocketException} ||(authenticatedAt==0&&e is OperationCanceledException);
                            if(authenticating||!transient||!SafeToRetry())throw;
                            if(authenticatedAt!=0&&Environment.TickCount64-authenticatedAt>=30000)failures=0;
                            if(++failures>maxAttempts)throw new IOException("Reconnect limit reached · select Connect when ready.");
                            int delay=Math.Min(500<<(failures-1),5000);
                            FlightRecorder.Note(FlightId.SharingRecovery,7,failures,delay,e.HResult);
                            await UI(()=>view.ConnectionChanged($"Reconnecting · {Explain(e)} ({failures}/{maxAttempts})",true),owner);
                            await Task.Delay(delay,owner.Token);
                        }
                    }
                }
            } catch(OperationCanceledException) when(owner.IsCancellationRequested) { }
              catch(Exception e) {failed=true;FlightRecorder.Note(FlightId.SharingRecovery,8,e.HResult);await UI(()=>{if(running==owner)view.ConnectionChanged("Stopped · "+Explain(e),false);},owner);}
            finally {await UI(()=> {if(running==owner) {CleanupPeer();running=null;if(!failed)view.ConnectionChanged("Disconnected",false);}},owner);}
        });
    }
    private async Task RunPeer(PeerConnection p,CancellationTokenSource owner,Func<bool>? permit)
    {
        var attached=UI(()=> {
            if(running!=owner||!p.Connected)return;
            if(permit?.Invoke()==false)throw new OperationCanceledException("Sharing stopped by supervisor.");
            lock(receiver){
                if(injector.PendingRelease)throw new InvalidOperationException("Waiting for Windows input cleanup");
                peer=p;session.Reset();toolbarCapable=false;receiptCapable=false;receipts.EndRoute();
            }
            shortcutCommands.Reset();peerSuspended=false;clipboardGate.Reset();imageReceiver.Reset();clipboardRevision=0;peerImages=false;peerActions=false;peerIdentify=false;
            RecordClientInput(ClientInputTransition.Attached);
            if(settings.Mode=="Host") {
                EnsureHostCapture();capture?.RefreshPhysicalState();
            } else injector.Display=locals.FirstOrDefault(d=>d.Primary)??locals.FirstOrDefault();
            if(settings.Mode=="Client")view.Arrangement.PresentHostLayout(null,true);
            if(this.services.ClientSlot!=DeviceSlots.Mac)Send(new() {Kind="hello",CollectionCapacity=ScreenshotCollection.MaxCount,FilesVersion=1,Displays=locals,Code=ScreenshotCollection.ProtocolVersion,LayoutVersion=LayoutView.Version,IdentifyVersion=LayoutView.IdentifyVersion,InputReceiptVersion=InputReceipts.Version});
            if(paused||suspended)Send(new() {Kind="suspend"});
            view.ConnectionChanged("Connected — "+(settings.Mode=="Host"?"controlling desktop":"ready for desktop input"),true);
        },owner);
        long nextLateNote=0;
        bool Expired(long at)=>Stopwatch.GetElapsedTime(at).TotalMilliseconds>RecoveryChannel.EventMs;
        void NoteLate(long at,bool stateful)
        {
            long now=Environment.TickCount64;
            if(!stateful&&now<nextLateNote)return;
            nextLateNote=now+1000;
            FlightRecorder.Note(FlightId.ClientDispatchDelay,p.DiagnosticId,(long)Stopwatch.GetElapsedTime(at).TotalMilliseconds,stateful?1:0);
        }
        // The read-only layout and collection snapshots carry no route authority.
        // Admit them in sequence, retaining only bounded view data. Keep one
        // UI callback at a time and never let a command overtake its snapshot.
        Task projections=Task.CompletedTask;
        int outstanding=0;
        Task? collectionApplied=null;
        async Task Project(Task prior,Packet snapshot,CancellationToken token,TaskCompletionSource? applied)
        {
            try{
                await prior.ConfigureAwait(false);
                await UI(()=>{
                    if(peer!=p||running!=owner||!p.Connected)return;
                    if(snapshot.Kind=="layout-view")view.Arrangement.PresentHostLayout(snapshot.LayoutDisplays,true);
                    else ReceiveCollection(snapshot,applied);
                },owner,token).ConfigureAwait(false);
            }catch(OperationCanceledException) when(token.IsCancellationRequested||owner.IsCancellationRequested){}
            catch{p.Retire();throw;}
        }
        async Task Dispatch(Packet packet,long at,CancellationToken token)
        {
            await attached.WaitAsync(token).ConfigureAwait(false);
            // Windows screenshot staging and clipboard lease cleanup have no
            // route authority. Serialize them with the snapshots they depend
            // on without stranding a following enter behind presentation.
            bool receipt=packet.Kind=="collection-ack"&&settings.Mode=="Client";
            bool windowsClient=settings.Mode=="Client"&&services.ClientSlot==DeviceSlots.Surface;
            bool batchRelease=windowsClient&&packet.Kind=="batch-release"&&packet.Id is {Length:<=64};
            bool staging=windowsClient&&packet.Kind is ("collection-image-start" or "collection-image-chunk" or "collection-image-end")
                &&packet.Id is {Length:<=64}&&packet.Text is null or {Length:<=64};
            bool snapshot=receipt||batchRelease||staging||packet.Kind is "collection-state" or "layout-view";
            bool down=packet.Kind is ("key" or "button")&&packet.Down;
            // Downs still wait for logical state, including prior layout changes.
            // All receiver packets stay on this single ordered dispatch path.
            if(down&&collectionApplied is {} ready&&!ready.IsCompleted)
                await Task.WhenAny(ready,projections).ConfigureAwait(false);
            bool routeOnly=IsReceiverPacket(packet)&&(!down||collectionApplied?.IsCompletedSuccessfully==true);
            if(packet.Kind=="suspend")lock(receiver){if(peer==p){receipts.EndRoute();injector.Release();}}
            bool barrier=snapshot?outstanding>=15:!routeOnly;
            if(outstanding!=0&&(projections.IsCompleted||barrier)){
                await projections.ConfigureAwait(false);
                collectionApplied=null;
                outstanding=0;
            }
            if(snapshot){
                lock(receiver){
                    if(peer!=p||running!=owner||!p.Connected||token.IsCancellationRequested||!session.Accept(packet))return;
                }
                Packet viewData;
                if(packet.Kind=="layout-view"){
                    if(settings.Mode!="Client"||services.ClientSlot!=DeviceSlots.Surface||
                        packet.LayoutVersion!=LayoutView.Version||!LayoutView.Valid(packet.LayoutDisplays))return;
                    viewData=new(){Kind="layout-view",LayoutDisplays=packet.LayoutDisplays};
                }else if(staging){
                    // Framing has already limited each chunk to 32 KiB. Keep
                    // only the fields used by the normal verified receiver.
                    viewData=new(){Kind=packet.Kind,Id=packet.Id,Revision=packet.Revision,Code=packet.Code,
                        Width=packet.Width,Height=packet.Height,TotalBytes=packet.TotalBytes,Text=packet.Text,
                        Hash=packet.Kind=="collection-image-start"?packet.Hash:null,
                        Payload=packet.Kind=="collection-image-chunk"?packet.Payload:null};
                }else if(batchRelease)viewData=new(){Kind="batch-release",Id=packet.Id};
                else if(receipt)viewData=new(){Kind="collection-ack",Id=packet.Id,Code=packet.Code};
                else viewData=new(){Kind="collection-state",Text=packet.Text,Id=packet.Id is {Length:<=36}?packet.Id:null};
                TaskCompletionSource? applied=packet.Kind=="collection-state"?
                    new(TaskCreationOptions.RunContinuationsAsynchronously):null;
                // Staging and release reset the early-down allowance. New
                // presses and subsequent commands wait for the ordered work.
                if(!receipt)collectionApplied=applied?.Task;
                projections=Project(projections,viewData,token,applied);
                outstanding++;
                return;
            }
            if(IsReceiverPacket(packet)){
                var fault=DeliverInput(packet,p,owner,token,at,permit,out bool late);
                if(late){
                    bool stateful=packet.Kind is "enter" or "key" or "button";
                    NoteLate(at,stateful);
                    if(stateful)throw new IOException("Remote input expired before delivery; local control restored.");
                }
                if(fault is not null)await UI(()=>{if(peer==p&&running==owner)ReceiverFault(fault);},owner,token).ConfigureAwait(false);
                return;
            }
            // Commands, unlike passive view snapshots, remain barriers.
            await UI(()=>{
                if(running!=owner||peer!=p||!p.Connected)return;
                if(Expired(at)){
                    if(packet.Kind=="action"){NoteLate(at,false);return;}
                    if(packet.Kind is "batch-prepare" or "batch-begin"){
                        NoteLate(at,false);
                        preparedBatches.Remove(packet.Id!);
                        if(packet.Kind=="batch-prepare")Send(new(){Kind="batch-ready",Id=packet.Id,Code=0});
                        else SendProgress(packet.Id!,new(){State="Failed",Issued=Math.Clamp(packet.Code,0,ScreenshotCollection.MaxCount),
                            Prepared=Math.Clamp(packet.Code,0,ScreenshotCollection.MaxCount),Detail="Client window was delayed. Collection retained."});
                        return;
                    }
                }
                Receive(packet);
            },owner,token).ConfigureAwait(false);
        }
        try {
            var wire=p.RunClient(Dispatch,owner.Token);
            try {await attached.WaitAsync(owner.Token).ConfigureAwait(false);}
            catch {p.Retire();try{await wire.ConfigureAwait(false);}catch{}throw;}
            await wire.ConfigureAwait(false);
        }
        catch(Exception e) when(!owner.IsCancellationRequested){
            FlightRecorder.Note(FlightId.ClientWireClosed,p.DiagnosticId,p.ReceiveAgeMs,e is PeerHeartbeatTimeoutException?1:0,e.HResult);
            throw;
        }
        finally {
            // The transport cancels the projected UI wait before returning.
            // Observe a failure even if no further application frame arrived.
            try{await projections.ConfigureAwait(false);}catch when(!p.Connected){}
            // A dead wire must release held input even while the form cannot pump.
            lock(receiver){if(peer==p)injector.Release();}
            await UI(()=> {if(peer==p)CleanupPeer();},owner);
        }
    }
    private static string Explain(Exception e)=>e switch {
        System.Security.Authentication.AuthenticationException=>"Authentication failed; check the full pairing code and Host certificate.",
        SocketException=>"LAN connection unavailable; check address, private network, and firewall.",
        PeerHeartbeatTimeoutException=>"Peer heartbeat lost; local control restored.",
        TimeoutException=>"Connection operation timed out; local control restored.",
        OperationCanceledException=>"Connection timed out.",
        _=>e.Message
    };
    private Task UI(Action action,CancellationTokenSource owner,CancellationToken dispatch=default)
    {
        if(disposed || owner.IsCancellationRequested || dispatch.IsCancellationRequested || view.IsDisposed) return Task.CompletedTask;
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try {view.BeginInvoke(()=> {try {if(!disposed && !owner.IsCancellationRequested&&!dispatch.IsCancellationRequested)action();done.TrySetResult();} catch(Exception e) {done.TrySetException(e);}});}
        catch(InvalidOperationException e) {
            if(dispatch.CanBeCanceled)done.TrySetException(e);else done.TrySetResult();
        }
        return dispatch.CanBeCanceled?done.Task.WaitAsync(dispatch):done.Task;
    }
    private bool Send(Packet p)=>peer?.Send(p)==true;
    private void RecordClientInput(ClientInputTransition transition)
    {
        if(settings.Mode=="Client")
            FlightRecorder.Note(FlightId.ClientInputState,(long)transition,peer?.DiagnosticId??0,
                injector.Active?1:0,peer?.Connected==true?1:0);
    }
    private static bool IsReceiverPacket(Packet p)=>p.Kind is "enter" or "move" or "key" or "button" or "wheel" or "release";
    // Empty fault denotes desktop suspension. Native rejection requires a pause.
    private string? DeliverInput(Packet packet,PeerConnection connection,CancellationTokenSource owner,
        CancellationToken token,long at,Func<bool>? permit,out bool late)
    {
        late=false;
        // A slow desktop query must not prevent pause, disconnect or a
        // generation change. Recheck authority and age after it returns.
        if(token.IsCancellationRequested||owner.IsCancellationRequested||!connection.Connected)return null;
        bool Current()=>!disposed&&!owner.IsCancellationRequested&&!token.IsCancellationRequested&&
            running==owner&&peer==connection&&connection.Connected;
        bool interactive=services.Interactive();
        bool heldBefore=false;
        if(interactive&&services.NativeInput&&packet.Down&&packet.Kind is "key" or "button"){
            int vk=packet.Kind=="key"?packet.Code:packet.Code switch {1=>1,2=>2,3=>4,4=>5,_=>6};
            heldBefore=(Native.GetAsyncKeyState(vk)&0x8000)!=0;
        }
        Packet? receipt=null;
        lock(receiver){
            if(!Current()||at<=receiverFence||paused||suspended||peerSuspended)return null;
            if(!services.NativeInput&&services.Injector is null){session.Accept(packet);return null;}
            if(!interactive){receipts.EndRoute();injector.Release();return "";}
            // Enter can reconcile previous holds. If that needs a slow
            // native release, validate again before moving the pointer.
            if(packet.Kind=="enter"&&injector.PendingRelease){
                injector.Release();
                if(!Current())return null;
                if(injector.PendingRelease)return "Waiting for Windows input cleanup";
                if(!services.Interactive())return "";
                if(!Current())return null;
            }
            if(permit?.Invoke()==false)throw new IOException("Sharing stopped by supervisor.");
            if(packet.Kind!="release"&&Stopwatch.GetElapsedTime(at).TotalMilliseconds>RecoveryChannel.EventMs){
                late=true;return null;
            }
            if(!session.Accept(packet))return null;
            try{
                if(packet.Kind is "enter" or "move"&&packet.Text is {} id)
                    injector.Display=locals.FirstOrDefault(d=>d.Id==id)??throw new InvalidOperationException("Requested display is unavailable");
                bool transition=receiptCapable&&packet.Kind is "key" or "button";
                if(transition){
                    bool owned=injector.Owns(packet);
                    // An observed local hold is a veto. A zero key-state reading
                    // never serves as proof that an injected input was released.
                    receipts.Before(packet,owned,heldBefore&&!owned);
                }
                injector.Receive(packet);
                if(packet.Kind=="enter"&&receiptCapable)receipts.Enter(packet.Route);
                if(packet.Kind=="release")receipts.EndRoute();
                if(transition&&!packet.Down)receipt=receipts.AfterRelease(packet,injector);
                if(packet.Kind is "key" or "button" or "enter" or "release")
                {
                    toolbarRelease=packet is {Kind:"button",Code:1,Down:false,ToolbarVersion:1}?receipt:null;
                    toolbarReleasedAt=at;
                }
                if(packet.Kind=="enter")RecordClientInput(ClientInputTransition.Entered);
                else if(packet.Kind=="release")RecordClientInput(ClientInputTransition.Released);
            }catch(InvalidOperationException e){
                receipts.EndRoute();
                injector.Release();RecordClientInput(ClientInputTransition.Rejected);
                return e.Message;
            }
        }
        // Query the desktop outside the receiver lock. Recheck the same
        // connection, pause fence and ledger before a single bounded offer.
        if(receipt!=null&&Current()){
            bool eligible=services.Interactive()&&permit?.Invoke()!=false;
            lock(receiver){
                if(Current()&&at>receiverFence&&!paused&&!suspended&&!peerSuspended){
                    if(eligible&&injector.Active&&!injector.PendingRelease)connection.TryQueue(receipt);
                    else receipts.EndRoute();
                }
            }
        }
        return null;
    }
    private void ReceiverFault(string fault)
    {
        if(fault.Length==0)SetSuspended(true);
        else {SetPaused(true);view.ConnectionChanged(fault,true);}
    }
    private void Receive(Packet p)
    {
        // The direct in-process protocol fixture has no transport consumer.
        if(IsReceiverPacket(p)){
            if(peer!=null&&running!=null&&DeliverInput(p,peer,running,default,Stopwatch.GetTimestamp(),null,out _) is {} fault)
                ReceiverFault(fault);
            return;
        }
        lock(receiver){if(!session.Accept(p))return;}
        if(p.Kind=="pool-offer"){DropFiles();if(p.Code!=0&&peer!=null&&!paused&&!suspended)fileOffer=(peer.RemoteAddress,p.Code,p.Text!,new());return;}
        if(p.Kind.StartsWith("collection-",StringComparison.Ordinal)||p.Kind.StartsWith("batch-",StringComparison.Ordinal)) {ReceiveCollection(p);return;}
        switch(p.Kind) {
            case "layout-view":
                if(settings.Mode=="Client"&&services.ClientSlot==DeviceSlots.Surface&&
                    p.LayoutVersion==LayoutView.Version&&LayoutView.Valid(p.LayoutDisplays))
                    view.Arrangement.PresentHostLayout(p.LayoutDisplays,true);
                break;
            case "hello":
                if(services.ClientSlot==DeviceSlots.Mac){if(p.Code!=10||!Guid.TryParse(p.Session,out _))throw new InvalidDataException("Mac session-aware Host required");peer!.SessionToken=p.Session;Send(new(){Kind="hello",CollectionCapacity=ScreenshotCollection.MaxCount,FilesVersion=1,Displays=locals,Code=10,Text="DB2:Mac",Id=services.ClientProfile});}
                peerIdentify=p.IdentifyVersion==LayoutView.IdentifyVersion;
                toolbarCapable=services.ClientSlot==DeviceSlots.Surface&&p.ToolbarVersion==1;
                lock(receiver){
                    receiptCapable=settings.Mode=="Client"&&services.ClientSlot==DeviceSlots.Surface&&
                        p.InputReceiptVersion==InputReceipts.Version;
                    if(!receiptCapable)receipts.EndRoute();
                }
                peerImages=p.Code>=ClipboardImages.ProtocolVersion;
                peerActions=p.Code>=ShortcutCommandGate.ProtocolVersion;
                peerCollections=p.Code>=ScreenshotCollection.ProtocolVersion;
                if(settings.Mode=="Host") {
                    settings.LastRemote=p.Displays!.FirstOrDefault(d=>d.Primary)??p.Displays![0];
                    view.Arrangement.SetDisplays(locals,settings.LastRemote,settings);ApplyLayout(false);
                    if(capture is not null)capture.Enabled=!paused&&!suspended&&!peerSuspended;
                    settings.Save();
                } else view.Arrangement.SetDisplays(p.Displays!,injector.Display,new Settings());
                CollectionConnected();
                break;
            case "suspend":lock(receiver){peerSuspended=true;injector.Release();}view.DismissIdentification();CancelBatch("Peer paused or locked");CancelClipboardWork();imageReceiver.Cancel();capture?.ReturnLocal();if(capture is not null)capture.Enabled=false;view.ConnectionChanged("Peer paused or locked — local control",true);break;
            case "resume":peerSuspended=false;if(capture is not null)capture.Enabled=!paused&&!suspended;view.ConnectionChanged("Connected — local control",true);break;
            case "clip-intent":case "clip-applied":case "clip-empty":case "clip-probe":case "clip-ready":
            case "clip":case "image-start":case "image-chunk":case "image-end":
                ReceiveClipboard(p);break;
            case "identify":ReceiveIdentification(p);break;
            case "action":
                if(settings.Mode=="Client" && shortcutCommands.Accept(p,services.NativeInput?injector.Active:session.Active,!paused&&!suspended&&!peerSuspended))
                {
                    if(p.ToolbarClick!=null&&p.Code==(int)ShortcutAction.CaptureScreen){
                        if(CaptureDisplay(p) is {} selected)ExecuteShortcut(ShortcutAction.CaptureScreen,selected);
                        break;
                    }
                    if(p.ToolbarClick is {} click){
                        try {
                            if(p.Code!=(int)ShortcutAction.Paste||shortcutQueue.Capturing)return;
                            TakeToolbarPaste(click);
                        }catch(InvalidOperationException){view.CollectionNotification("Paste refused. Check the active window and route.");return;}
                    }
                    ExecuteShortcut((ShortcutAction)p.Code,injector.Display);
                }
                break;
        }
    }
    private void CleanupPeer(){DropFiles();CleanupPeerInternal();}
    private void CleanupPeerInternal()
    {
        toolbarCapable=false;toolbarPaste=null;toolbarBatch=null;toolbarCaptures.Clear();
        peerIdentify=false;view.DismissIdentification();
        if(settings.Mode=="Client")view.Arrangement.PresentHostLayout(null,false);
        ResetClipboardFlow();
        CollectionDisconnected();
        capture?.ReturnLocal();if(capture is not null) {capture.Enabled=false;capture.Portals=[];capture.Shortcuts.ReturnLocal();}
        lock(receiver)ResetReceiver();
        shortcutCommands.Reset();
        if(peer is not null)RecordClientInput(ClientInputTransition.Retired);
        peer=null;peerSuspended=false;
        CancelClipboardWork();imageReceiver.Reset();peerImages=false;peerActions=false;clipboardRetry.Stop();
    }
    internal void Disconnect()
    {
        if(hostEngine is not null){hostEngine.Disconnect();return;}
        var old=running;running=null;capture?.ReturnLocal();peer?.Dispose();old?.Cancel();CleanupPeer();
        view.ConnectionChanged("Disconnected",false);
    }
    internal void SetPaused(bool value)
    {
        if(hostEngine is not null){hostEngine.SetPaused(value);return;}
        lock(receiver){
            if(paused!=value){paused=value;ResetReceiver();}
        }
        if(value) {view.DismissIdentification();CancelBatch("Sharing paused");capture?.ReturnLocal();CancelClipboardWork();imageReceiver.Cancel();}
        if(capture is not null)capture.Enabled=!value&&!suspended&&!peerSuspended;
        Send(new() {Kind=value||suspended?"suspend":"resume"});
        view.ConnectionChanged(value?"Sharing paused — local control":"Connected — local control",Started);
    }
    internal void TogglePause()=>SetPaused(!Paused);
    private void SetSuspended(bool value)
    {
        if(suspended==value)return;
        lock(receiver){suspended=value;ResetReceiver();}
        if(value)DropFiles();
        if(value) {view.DismissIdentification();CancelBatch("Session locked or changed");capture?.ReturnLocal();CancelClipboardWork();imageReceiver.Cancel();}
        if(capture is not null)capture.Enabled=!value&&!paused&&!peerSuspended;
        if(!value)capture?.RefreshPhysicalState();
        Send(new() {Kind=value||paused?"suspend":"resume"});
        RecordClientInput(value?ClientInputTransition.Suspended:ClientInputTransition.Resumed);
        // Do not copy clipboard contents collected while locked.
        clipboardSequence=services.Sequence();
    }
    internal void SessionChanged(int reason)
    {
        if(hostEngine is not null){hostEngine.SessionChanged(reason);return;}
        if(reason is 2 or 4 or 6 or 7)SetSuspended(true);
        else if(reason is 8 or 5 or 1 or 3)SetSuspended(!services.Interactive());
    }
    private void SafetyTick()
    {
        CollectionTick();
        if(imageReceiver.Expire(TimeSpan.FromSeconds(30)))view.ConnectionChanged("Clipboard image transfer timed out; copy again.",Started);
        if(peer is {Connected:false}) {capture?.ReturnLocal();lock(receiver)injector.Release();}
        if(++safetyTicks%3==0) {
            SetSuspended(!services.Interactive());
            if(Monitor.TryEnter(receiver)){
                try{if(!injector.Active && injector.PendingRelease && !suspended)injector.Release();}
                finally{Monitor.Exit(receiver);}
            }
        }
        if(safetyTicks%20==0 && Started) {
            var current=services.Displays();
            if(Signature(current)!=Signature(locals)) {
                capture?.ReturnLocal();
                lock(receiver){
                    ResetReceiver();locals=current;
                    injector.Display=locals.FirstOrDefault(d=>d.Primary)??locals.FirstOrDefault();
                }
                RecordClientInput(ClientInputTransition.DisplayChanged);
                view.Arrangement.SetDisplays(locals,settings.LastRemote,settings);ApplyLayout(false);
                Send(new() {Kind="hello",CollectionCapacity=ScreenshotCollection.MaxCount,FilesVersion=1,Displays=locals,Code=this.services.ClientSlot==DeviceSlots.Mac?9:ScreenshotCollection.ProtocolVersion,Text=this.services.ClientSlot==DeviceSlots.Mac?"DB2:Mac":null,
                    InputReceiptVersion=services.ClientSlot==DeviceSlots.Surface?InputReceipts.Version:0,
                    LayoutVersion=services.ClientSlot==DeviceSlots.Surface?LayoutView.Version:0,
                    IdentifyVersion=services.ClientSlot==DeviceSlots.Surface?LayoutView.IdentifyVersion:0});
                view.ConnectionChanged("Display geometry changed — layout refreshed",true);
            }
        }
    }
    internal static string Signature(IEnumerable<DisplayInfo> displays)=>string.Join(";",displays.Select(d=>$"{d.Id}:{d.Bounds}:{d.DpiX}:{d.DpiY}"));
    internal void ApplyLayout(bool save=true)
    {
        if(hostEngine is not null){hostEngine.ApplyLayout(save);return;}
        capture?.ReturnLocal();
        settings.Placements=view.Arrangement.Placements.ToList();settings.RemoteMap=view.Arrangement.RemoteBox;
        settings.TopologySignature=Signature(locals);UpdatePortals();if(save)settings.Save();
    }
    internal void ApplyPreferences()
    {
        if(hostEngine is not null){hostEngine.Preferences();return;}
        log.Enabled=settings.Diagnostics;
        EnsureHostCapture();
        ApplyCollectionPreferences();
        if(capture is not null)capture.EmergencyKey=settings.EmergencyKey;
        if(!settings.Clipboard) {CancelClipboardWork();imageReceiver.Cancel();clipboardRetry.Stop();}
    }
    private void UpdatePortals()
    {
        if(capture is not null && settings.RemoteMap is {} map)capture.Portals=Layout.Portals(locals,settings.Placements,map);
    }
    internal void ClipboardChanged()
    {
        if(hostEngine is not null){hostEngine.ClipboardChanged();return;}
        uint number=services.Sequence();if(number==clipboardSequence)return;clipboardSequence=number;
        if(services.Owns(view.Handle))return; // Own write or later Windows format synthesis.
        // Our own batch publication/materialized formats are not user copies.
        if(batchDelivery is {Running:true,HasPublished:true,OwnsClipboard:true})return;
        OrdinaryIntent(collectionView.LastCaptureSequence,true);
        SupersedeClipboardIntent();
        incomingApplied?.TrySetResult(false);incomingApplied=null;expectedClipboardId=null;applyingClipboardId=null;
        outgoingApplied?.TrySetResult(false);outgoingApplied=null;
        CancelClipboardWork();imageReceiver.Cancel();
        if(!ClipboardReady)return;
        outgoingClipboardId=Guid.NewGuid().ToString();outgoingApplied=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Send(new(){Kind="clip-intent",Id=outgoingClipboardId,Revision=collectionView.LastCaptureSequence});
        log.Record("clipboard-change",id:outgoingClipboardId);
        readingClipboard=true;clipAttempts=0;RetryClipboard();
    }    private void RetryClipboard()
    {
        clipboardRetry.Stop();
        if(!ClipboardReady && !pendingLocalCapture&&!collectionClipboardWrite) {CancelClipboardWork();return;}
        try {
            if(incomingClipboard is {} content) {
                if(batchDelivery?.Running==true) {clipboardRetry.Start();return;}
                if(pendingLocalCapture && (suspended||!services.Interactive())) {CancelClipboardWork();return;}
                bool share=pendingLocalCapture;
                services.Write(view.Handle,content);
                captureClipboardStamp=content.ScreenshotId is {} screenshotId?(screenshotId,services.Sequence()):null;
                clipboardSequence=services.Sequence();incomingClipboard=null;pendingLocalCapture=false;collectionClipboardWrite=false;
                if(applyingClipboardId is {} applied) {AppliedClipboard(applied);applyingClipboardId=null;}
                if(content.Image is not null)view.ConnectionChanged("Clipboard image ready to paste",Started);
                if(share && content.Image is {} picture && ClipboardReady && peerImages) {
                    outgoingClipboardId=Guid.NewGuid().ToString();outgoingApplied=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    Send(new(){Kind="clip-intent",Id=outgoingClipboardId,Revision=collectionView.LastCaptureSequence});
                    clipboardJob=new();_ = SendImage(picture.Png,picture.Width,picture.Height,peer!,++clipboardRevision,clipboardJob.Token,outgoingClipboardId);
                }
                if(share) {
                    shortcutQueue.CaptureReady();
                    while(shortcutQueue.Take(out var request))ExecuteShortcut(request!.Action,request.Display);
                }
            } else if(readingClipboard) {
                var snapshot=services.Read(view.Handle);readingClipboard=false;
                long revision=++clipboardRevision;
                if(snapshot?.Image is {} image) {
                    if(peerImages)QueueImage(()=>ClipboardImageCodec.FromCapture(image),null,revision);
                    else view.ConnectionChanged("Image sharing needs DeskBridge 1.1 on both computers.",Started);
                } else if(snapshot?.Text is {} text) {Send(new() {Kind="clip",Id=outgoingClipboardId??Guid.NewGuid().ToString(),Text=text,Revision=revision});log.Record("clipboard-send","text",outgoingClipboardId);}
                else {outgoingApplied?.TrySetResult(false);Send(new(){Kind="clip-empty",Id=outgoingClipboardId});}
            }
        } catch(ExternalException) {
            if(++clipAttempts<20) {readingClipboard=incomingClipboard is null;clipboardRetry.Start();}
            else {incomingApplied?.TrySetResult(false);outgoingApplied?.TrySetResult(false);if(applyingClipboardId is {} id)Send(new(){Kind="clip-applied",Id=id,Code=0});CancelClipboardWork();view.ConnectionChanged("Clipboard busy; copy again to retry",Started);log.Record("clipboard-error",state:"Busy");}
        } catch(Exception e) when(e is InvalidDataException or ArgumentException or OutOfMemoryException) {
            CancelClipboardWork();view.ConnectionChanged("Image clipboard skipped: "+e.Message,Started);
        }
    }
    private bool ClipboardReady=>Connected&&settings.Clipboard&&!paused&&!suspended&&!peerSuspended;
    private void CancelClipboardWork(bool keepShortcutQueue=false)
    {
        clipboardEpoch++;clipboardJob?.Cancel();clipboardJob?.Dispose();clipboardJob=null;incomingClipboard=null;readingClipboard=false;pendingLocalCapture=false;collectionClipboardWrite=false;
        if(!keepShortcutQueue)shortcutQueue.Cancel();
    }
    private void QueueImage(Func<ClipboardPicture> convert,string? remoteId,long revision)
    {
        var owner=running;var connection=peer;if(owner is null || connection is null)return;
        long epoch=clipboardEpoch;clipboardJob?.Cancel();clipboardJob?.Dispose();var job=new CancellationTokenSource();clipboardJob=job;var token=job.Token;
        _=Task.Run(async()=> {
            try {
                ClipboardPicture picture;
                await imageCodec.WaitAsync(token);
                try {token.ThrowIfCancellationRequested();picture=convert();}finally {imageCodec.Release();}
                token.ThrowIfCancellationRequested();
                await UI(()=> {
                    if(epoch!=clipboardEpoch || peer!=connection || !ClipboardReady)return;
                    if(remoteId is not null) {
                        applyingClipboardId=remoteId;incomingClipboard=new(Image:picture);clipAttempts=0;RetryClipboard();
                    } else {_ = SendImage(picture.Png,picture.Width,picture.Height,connection,revision,token,outgoingClipboardId);log.Record("clipboard-send","image",outgoingClipboardId);}
                },owner);
            } catch(OperationCanceledException) { }
              catch(Exception e) when(e is InvalidDataException or ArgumentException or ExternalException or OutOfMemoryException) {
                await UI(()=> {if(epoch==clipboardEpoch && peer==connection) {if(remoteId is not null) {incomingApplied?.TrySetResult(false);Send(new(){Kind="clip-applied",Id=remoteId,Code=0});}else {outgoingApplied?.TrySetResult(false);Send(new(){Kind="clip-empty",Id=outgoingClipboardId});}view.ConnectionChanged("Image clipboard skipped: "+e.Message,Started);log.Record("clipboard-error","image",remoteId??outgoingClipboardId,error:e);}},owner);
            }
        });
    }
    private static async Task SendImage(byte[] png,int width,int height,PeerConnection connection,long revision,CancellationToken ct,string? id=null)
    {
        foreach(var packet in ClipboardImages.Packets(png,width,height,revision)) {
            if(ct.IsCancellationRequested || !await connection.SendBulkAsync(id is null?packet:packet with {Id=id},ct))break;
        }
    }
    private void EnsureHostCapture()
    {
        if(!services.NativeInput)return;
        if(settings.Mode!="Host" || !settings.MouseShortcuts&&!Connected) {capture?.Dispose();capture=null;return;}
        capture??=new(Send,s=> {if(capture is {Enabled:false}&&Connected&&!paused&&!suspended&&!peerSuspended)SetPaused(true);view.ConnectionChanged(s,Started);},RouteShortcut) {Enabled=false};
        capture.EmergencyKey=settings.EmergencyKey;capture.LocalDisplays=locals;
        capture.Shortcuts.Enabled=settings.MouseShortcuts;capture.Shortcuts.SoftwareShortcuts=settings.SoftwareMouseShortcuts;
        capture.Shortcuts.MiddlePaste=settings.MiddleButtonPaste;capture.Shortcuts.CaptureKey=settings.CaptureShortcutKey;capture.Shortcuts.PasteKey=settings.PasteShortcutKey;
        capture.Shortcuts.BatchPastePending=ScreenshotPasteSelected;capture.Shortcuts.RouteLocalPaste=true;
        if(!settings.MouseShortcuts)capture.Shortcuts.ReturnLocal();
    }
    private void RouteShortcut(ShortcutAction action,bool remote)
    {
        if(!settings.MouseShortcuts||suspended)return;
        if(action==ShortcutAction.Paste) {DecidePaste(remote);return;}
        if(CollectionShortcut(action,remote))return;
        bool sent=ShortcutDispatch.Route(action,remote,Connected&&peerActions&&!paused&&!peerSuspended,Send,a=> {
            Native.GetCursorPos(out var point);
            var display=locals.FirstOrDefault(d=>d.Bounds.Contains(new(point.X,point.Y)))??locals.FirstOrDefault(d=>d.Primary);
            view.BeginInvoke(()=>ExecuteShortcut(a,display));
        });
        if(!sent)view.BeginInvoke(()=>view.ConnectionChanged("Shortcut not sent. Use DeskBridge 1.2 on both computers; no desktop action was run.",Started));
    }
    private void ExecuteShortcut(ShortcutAction action,DisplayInfo? display)
    {
        if(disposed||suspended||!services.Interactive()) {shortcutQueue.Cancel();return;}
        var scheduled=shortcutQueue.Offer(new(action,display));
        if(scheduled==ShortcutSchedule.Queued)return;
        if(scheduled==ShortcutSchedule.Rejected) {view.ConnectionChanged("Mouse shortcut queue is busy; wait for capture to finish.",Started);return;}
        if(action!=ShortcutAction.CaptureScreen) {
            try {
                ShortcutActions.Execute(action,display?.Bounds??new Box(0,0,1,1),services.Capture,_=>{},services.Keys);
                view.ConnectionChanged($"Mouse shortcut: {action} on {Environment.MachineName}",Started);
            } catch(InvalidOperationException e) {view.ConnectionChanged(e.Message,Started);}
            return;
        }
        if(display is null) {shortcutQueue.Cancel();return;}
        CancelClipboardWork(true);imageReceiver.Cancel();long epoch=clipboardEpoch;
        clipboardJob=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var token=clipboardJob.Token;
        _=Task.Run(async()=> {
            try {
                await imageCodec.WaitAsync(token);ClipboardPicture picture;
                try {
                    token.ThrowIfCancellationRequested();ClipboardPicture? captured=null;
                    ShortcutActions.Execute(action,display.Bounds,services.Capture,p=>captured=p,services.Keys);
                    picture=captured??throw new InvalidOperationException("Screenshot did not complete.");
                } finally {imageCodec.Release();}
                token.ThrowIfCancellationRequested();
                await UI(()=> {
                    if(epoch!=clipboardEpoch||suspended||!services.Interactive())return;
                    incomingClipboard=new(Image:picture);pendingLocalCapture=true;clipAttempts=0;RetryClipboard();
                },lifetime);
            } catch(OperationCanceledException) { }
              catch(Exception e) when(e is InvalidOperationException or ExternalException or ArgumentException or OutOfMemoryException or InvalidDataException) {
                await UI(()=> {if(epoch==clipboardEpoch) {shortcutQueue.Cancel();view.ConnectionChanged("Screenshot skipped: "+e.Message,Started);}},lifetime);
            }
        });
    }
    internal void Identify()
    {
        if(hostEngine is not null){hostEngine.Identify();return;}
        if(!services.Interactive())return;
        if(peerIdentify&&peer is {Connected:true}){
            if(!paused&&!suspended&&!peerSuspended)peer.TryQueue(new(){Kind="identify"});
            return;
        }
        view.ShowIdentification(services.ClientSlot,services.Displays());
    }
    private void ReceiveIdentification(Packet packet)
    {
        if(peer?.Connected!=true||paused||suspended||peerSuspended||!services.Interactive())return;
        if(packet.Code==0&&packet.LayoutDisplays is null)
            view.ShowIdentification(services.ClientSlot,services.Displays(),view.Arrangement.ReceivedLayout());
        else if(peerIdentify&&packet.Code==LayoutView.IdentifyVersion&&packet.LayoutVersion==LayoutView.Version&&
            LayoutView.Valid(packet.LayoutDisplays))
            view.ShowIdentification(services.ClientSlot,services.Displays(),packet.LayoutDisplays);
    }
    public void Dispose()
    {
        if(hostEngine is not null){hostEngine.Dispose();disposed=true;return;}
        if(disposed)return;StopCollection();Disconnect();lifetime.Cancel();capture?.Dispose();capture=null;disposed=true;
        safety.Dispose();clipboardRetry.Dispose();if(services.NativeInput) {Native.RemoveClipboardFormatListener(view.Handle);Native.WTSUnRegisterSessionNotification(view.Handle);}
    }
}




