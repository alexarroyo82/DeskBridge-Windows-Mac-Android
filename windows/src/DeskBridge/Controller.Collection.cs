using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed partial class Controller
{
    private ScreenshotCollection? collection;
    private CollectionState collectionView=new(),cacheState=new();
    private ScreenshotVault? vault;
    private string vaultRole="";
    private bool peerCollections,batchPreparing,batchRequestPending;
    private string? nativeBatchId;
    private long lastBatchProgress;
    private readonly Dictionary<string,TaskCompletionSource<BatchProgress?>> batchReceipts=[];
    private string? batchLease;
    private BatchDelivery? batchDelivery;
    private Task collectionSaves=Task.CompletedTask;
    private CancellationTokenSource? batchWork;
    private readonly Dictionary<string,(ClipboardImageReceiver Receiver,ScreenshotEntry Entry,string Collection)> collectionTransfers=[];
    private readonly Dictionary<string,TaskCompletionSource<bool>> collectionAcks=[];
    private readonly Dictionary<string,TaskCompletionSource<bool>> batchReady=[];
    private readonly Dictionary<string,BatchFocus> preparedBatches=[];
    private readonly HashSet<string> captureJobs=[];
    private readonly Dictionary<string,Task<bool>> collectionUploads=[];
    private readonly Dictionary<string,long> writingCollectionBytes=[];
    private string collectionNotice="";
    internal int CollectionCount=>hostEngine?.Count??collectionView.CapturedCount;
    internal int CollectionSlots=>hostEngine?.Slots??collectionView.Entries.Count;
    private string? lastCollectionSnapshotSession;
    private long lastCollectionSnapshotRevision=-1;
    private int lastLoggedCollectionCount=-1;
    internal bool CollectionBusy=>hostEngine?.Busy??collectionView.Batch?.State is "Waiting" or "Staging" or "Pasting"||batchPreparing||batchRequestPending||batchDelivery?.Running==true;
    private static string ErrorText(Exception e)=>e.Message[..Math.Min(800,e.Message.Length)];
    private static CollectionState Clone(CollectionState state)=>JsonSerializer.Deserialize<CollectionState>(JsonSerializer.Serialize(state))!;
    private void InitializeCollection()
    {
        try {
            vaultRole=settings.Mode;
            vault=new(Path.Combine(services.VaultRoot??Settings.Folder,settings.Mode=="Host"?"collection-host":"collection-client"));
            var state=vault.Load();
            if(settings.Mode=="Host") {
                collection=new(state);collection.StartSession();collectionView=collection.State;
                if(state.Batch is {Remote:false} interrupted&&vault.Receipt(interrupted.Id) is {} receipt) {if(ScreenshotCollection.IsActive(receipt.State))receipt.State="Uncertain";collection.ReconcileReceipt(interrupted.Id,receipt);}
                foreach(var entry in state.Entries.Where(e=>e.State!="Captured"&&vault.Has(e.Id)).ToArray()) {
                    try {collection.Complete(entry.Id,vault.Read(entry));}catch(Exception e){collection.Fail(entry.Id,ErrorText(e));}
                }
                state.Enabled=settings.CollectScreenshots;state.Limit=settings.CollectionLimit;state.BudgetMiB=settings.CollectionBudgetMiB;state.PasteDelayMs=settings.BatchPasteDelayMs;state.AutoClear=settings.AutoClearScreenshots;
                if(collection.ResetCompleted())collectionNotice="Previous completed sequence archived; collection cleared: 0. Restore Last Batch available.";
                vault.Save(state); // Durable sequence high-water before hooks are installed.
            } else {collection=null;if(state.Recovery is {} r&&DateTime.UtcNow-r.CompletedUtc>TimeSpan.FromHours(24)) {state.Recovery=null;vault.Save(state);}if(state.Batch is {State:"Waiting" or "Staging" or "Pasting"} oldBatch) {oldBatch.State="Uncertain";oldBatch.Detail="Client restarted; no automatic replay. Reconnect to Host for authoritative state.";vault.Save(state);}cacheState=state;collectionView=Clone(state);}
            if(state.Entries.Count>0)collectionNotice=$"Restored {(settings.Mode=="Host"?"active collection after restart":"cached collection; awaiting Host")}: {state.CapturedCount}/{state.Limit} captured, {state.PendingCount} pending, {state.FailedCount} failed. Clear Collection begins fresh; clipboard unchanged.";
            batchDelivery=new(view.Handle,services.Batch);batchDelivery.Published=InternalClipboardWrite;batchDelivery.Cleaned=InternalClipboardWrite;UpdateCollectionView();
        } catch(Exception e) {vault=null;collectionNotice="Collection storage unavailable: "+ErrorText(e);UpdateCollectionView();}
    }
    private Task SaveCollection()
    {
        if(vault is null)return Task.FromException(new IOException("Collection storage unavailable."));
        var copy=Clone(settings.Mode=="Host"?collectionView:cacheState);var storage=vault;
        collectionSaves=collectionSaves.ContinueWith(_=>storage.Save(copy),CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
        return collectionSaves;
    }
    private void ApplyCollectionPreferences()
    {
        if(vaultRole!=settings.Mode) {CancelBatch("Mode changed");InitializeCollection();}
        if(collection is not null&&settings.Mode=="Host") {
            if(!settings.CollectScreenshots&&collection.State.Enabled)CancelBatch("Automatic collection disabled");
            collection.State.Enabled=settings.CollectScreenshots;collection.State.Limit=settings.CollectionLimit;collection.State.BudgetMiB=settings.CollectionBudgetMiB;collection.State.PasteDelayMs=settings.BatchPasteDelayMs;collection.State.AutoClear=settings.AutoClearScreenshots;
            if(collection.ResetCompleted())collectionNotice="Completed sequence archived; collection cleared: 0. Restore Last Batch available.";
            _=SaveCollection();PublishCollection();
        }
    }
    private void UpdateCollectionView()
    {
        if(lastLoggedCollectionCount!=CollectionCount) {log.Record("collection-count",settings.Mode,state:collectionView.Origin,count:CollectionCount,sequence:collectionView.LastCaptureSequence,previousCount:lastLoggedCollectionCount);lastLoggedCollectionCount=CollectionCount;}
        if(capture is not null)capture.Shortcuts.BatchPastePending=ScreenshotPasteSelected;
        string detail=collectionNotice.Length>0?collectionNotice:collectionView.Batch?.Detail??$"Collecting: {CollectionCount}/{collectionView.Limit}. Physical Ctrl+V pastes ordinary clipboard content.";
        view.CollectionChanged(collectionView,detail,CollectionBusy);
    }
    private void PublishCollection()
    {
        if(settings.Mode=="Host")collectionView.StateRevision++;
        UpdateCollectionView();if(settings.Mode=="Host"&&peerCollections&&Connected)Send(CollectionWire.State(collectionView));
    }
    private void CollectionConnected()
    {
        if(!peerCollections||!Connected)return;
        if(settings.Mode=="Host") {
            PublishCollection();
            foreach(var e in collectionView.Entries.Where(e=>e.Device=="Client"&&e.State!="Captured"))Send(new() {Kind="collection-query",Id=e.Id,Revision=e.Sequence,Text=collectionView.CollectionId});
        }
    }
    private void CollectionDisconnected()
    {
        lastCollectionSnapshotSession=null;lastCollectionSnapshotRevision=-1;
        CancelBatch("Connection interrupted");peerCollections=false;collectionTransfers.Clear();collectionUploads.Clear();
        foreach(var a in collectionAcks.Values)a.TrySetResult(false);collectionAcks.Clear();preparedBatches.Clear();
        foreach(var a in batchReceipts.Values)a.TrySetResult(null);batchReceipts.Clear();
        if(settings.Mode=="Client"&&collectionView.Batch is {State:"Waiting" or "Staging" or "Pasting"} stale) {stale.State="Uncertain";stale.Detail="Disconnected; batch state uncertain. Collection retained, no automatic retry.";cacheState.Batch=stale;_ = SaveCollection();UpdateCollectionView();}
        if(settings.Mode=="Host"&&collection is not null) {
            foreach(var e in collectionView.Entries.Where(e=>e.Device=="Client"&&e.State=="Pending"))collection.Fail(e.Id,"Client disconnected; awaiting an already captured cached result. No automatic recapture.");
            _=SaveCollection();UpdateCollectionView();
        }
    }
    private bool CollectionShortcut(ShortcutAction action,bool remote)
    {
        if(settings.Mode!="Host")return false;
        if(action==ShortcutAction.CaptureScreen&&settings.CollectScreenshots) {
            if(vault is null||collection is null) {collectionNotice="Collection storage unavailable; capture refused without discarding anything.";UpdateCollectionView();return true;}
            if(remote&&(!Connected||!peerCollections)) {collectionNotice="Collection capture on Surface requires DeskBridge 1.3.4 on both machines and a connection.";UpdateCollectionView();return true;}
            try {
                if(CollectionBusy)throw new InvalidOperationException("Wait for batch cancellation / clipboard cleanup before capturing again.");
                if(captureJobs.Count>=ScreenshotCollection.MaxCount)throw new InvalidOperationException("Capture queue is full; wait briefly.");
                var entry=collection.Reserve(remote?"Client":"Host");collectionNotice="";var saved=SaveCollection();PublishCollection();
                ScreenshotIntentSelected();
                log.Record("capture-request",remote?"peer":"local",entry.Id,count:CollectionCount,sequence:entry.Sequence);
                if(remote)_=SendCaptureAfterJournal(entry,saved);
                else {var display=locals.FirstOrDefault(d=>d.Primary);if(services.NativeInput) {Native.GetCursorPos(out var p);display=locals.FirstOrDefault(d=>d.Bounds.Contains(new(p.X,p.Y)))??display;}StartCollectionCapture(entry,display,saved,collectionView.CollectionId);}
            } catch(Exception e) {collectionNotice=ErrorText(e);UpdateCollectionView();view.CollectionNotification(collectionNotice);}
            return true;
        }
        if(action==ShortcutAction.Paste&&ScreenshotPasteSelected) {RequestCollectionPaste(remote);return true;}
        return false;
    }
    private async Task SendCaptureAfterJournal(ScreenshotEntry entry,Task saved)
    {
        try {
            await saved;await UI(()=> {
                if(!Send(new() {Kind="collection-capture",Id=entry.Id,Revision=entry.Sequence,Text=collectionView.CollectionId})) {
                    collection!.Fail(entry.Id,"Capture request could not be sent; no Host substitute was captured.");_ = SaveCollection();PublishCollection();
                }
            },lifetime);
        } catch(Exception e) {await UI(()=> {collection?.Fail(entry.Id,ErrorText(e));PublishCollection();},lifetime);}
    }
    private void StartCollectionCapture(ScreenshotEntry entry,DisplayInfo? display,Task journal,string epoch,bool bound=false)
    {
        if(!captureJobs.Add(entry.Id))return;
        var storage=vault;var known=Clone(settings.Mode=="Host"?collectionView:cacheState).Entries;
        _=Task.Run(async()=> {
            try {
                await journal;await imageCodec.WaitAsync(lifetime.Token);byte[] png;
                try {
                    lifetime.Token.ThrowIfCancellationRequested();
                    if(display is null)throw new InvalidOperationException("No capture display is available.");
                    if(bound)ToolbarGesture.VerifyCapture(services,display);
                    png=services.Capture(display.Bounds).Png;
                    storage!.SaveImage(entry,png,collectionView.BudgetMiB,known);
                } finally {imageCodec.Release();}
                await UI(()=> {
                    if(epoch!=collectionView.CollectionId) {if(!collectionView.StoredEntries().Any(e=>e.Id==entry.Id))storage!.Delete([entry.Id]);return;}
                    if(settings.Mode=="Host")collection!.Complete(entry.Id,png);
                    else {
                        var dimensions=ClipboardImages.PngDimensions(png);entry.State="Captured";entry.Bytes=png.Length;entry.Width=dimensions.Width;entry.Height=dimensions.Height;
                        // Transport checksum is over PNG bytes, not canonical pixel hash.
                        entry.Hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png));
                    }
                    log.Record("capture-complete",entry.Device,entry.Id,count:CollectionCount,sequence:entry.Sequence);
                    _=SaveCollection();collectionNotice=$"Captured #{entry.Sequence} on {entry.Device}; {(settings.Mode=="Host"?"stored by Host":"cached on Surface; awaiting Host transfer")}.";
                    PublishCapturedClipboard(entry,png);
                    if(settings.Mode=="Host") {PublishCollection();if(Connected&&peerCollections)_=SendStoredImage(entry,epoch,lifetime.Token);}else {_=SendStoredImage(entry,epoch,lifetime.Token);UpdateCollectionView();}
                },lifetime);
            } catch(Exception e) {
                await UI(()=> {
                    if(epoch!=collectionView.CollectionId)return;
                    if(settings.Mode=="Host")collection?.Fail(entry.Id,ErrorText(e));else {entry.State="Failed";entry.Error=ErrorText(e);Send(new() {Kind="collection-fail",Id=entry.Id,Revision=entry.Sequence,Text=entry.Error});}
                    _=SaveCollection();collectionNotice=$"Capture #{entry.Sequence} failed: {ErrorText(e)}";PublishCollection();
                },lifetime);
            } finally {await UI(()=>captureJobs.Remove(entry.Id),lifetime);}
        });
    }
    private Task<bool> SendStoredImage(ScreenshotEntry entry,string epoch,CancellationToken ct)
    {
        string key=epoch+entry.Id;
        if(collectionUploads.TryGetValue(key,out var existing)&&!existing.IsCompleted)return existing;
        var upload=UploadStoredImage(entry,epoch,ct);collectionUploads[key]=upload;
        if(collectionUploads.Count>60)foreach(var old in collectionUploads.Where(p=>p.Value.IsCompleted).Select(p=>p.Key).ToArray())collectionUploads.Remove(old);
        return upload;
    }
    private async Task<bool> UploadStoredImage(ScreenshotEntry entry,string epoch,CancellationToken ct)
    {
        var connection=peer;var storage=vault;if(connection is null||storage is null)return false;
        try {
            byte[] bytes=await Task.Run(()=>storage.Read(entry),ct);
            foreach(var p in CollectionWire.Image(bytes,entry,epoch))if(!await connection.SendBulkAsync(p,ct))return false;
            return true;
        } catch(Exception e) {await UI(()=> {collectionNotice="Screenshot transfer failed: "+ErrorText(e);UpdateCollectionView();},lifetime);return false;}
    }
    private void ReceiveCollection(Packet p,TaskCompletionSource? applied=null)
    {
        try {
            if(!peerCollections)return;
            if(p.Kind.StartsWith("collection-image-",StringComparison.Ordinal)) {ReceiveCollectionImage(p);return;}
            switch(p.Kind) {
                case "collection-state":
                    if(settings.Mode!="Client")break;
                    var incoming=JsonSerializer.Deserialize<CollectionState>(p.Text!)!;
                    ScreenshotCollection.Validate(incoming);
                    if(incoming.AuthoritySession==lastCollectionSnapshotSession&&incoming.StateRevision<=lastCollectionSnapshotRevision) {log.Record("collection-deduplicated",id:p.Id,count:CollectionCount);break;}
                    lastCollectionSnapshotSession=incoming.AuthoritySession;lastCollectionSnapshotRevision=incoming.StateRevision;
                    if(incoming.UseScreenshots&&incoming.LastCaptureSequence>collectionView.LastCaptureSequence)ScreenshotIntentSelected();
                    var cachedEntries=cacheState.StoredEntries().Where(e=>e.State=="Captured"&&vault?.Has(e.Id)==true).ToDictionary(e=>e.Id);
                    cacheState=Clone(incoming);for(int i=0;i<cacheState.Entries.Count;i++)if(cachedEntries.TryGetValue(cacheState.Entries[i].Id,out var ready))cacheState.Entries[i]=ready;
                    collectionView=incoming;_ = SaveCollection();
                    // Intent, cache and collection state are installed. Painting the
                    // count and choices has no authority over receiver input.
                    applied?.TrySetResult();
                    UpdateCollectionView();break;
                case "collection-capture":
                    if(settings.Mode!="Client"||p.Text!=collectionView.CollectionId)break;
                    var request=cacheState.Entries.FirstOrDefault(e=>e.Id==p.Id&&e.Sequence==p.Revision);
                    if(request is null)break;
                    if(vault?.Has(request.Id)==true) {_ = SendStoredImage(request,p.Text,lifetime.Token);break;}
                    if(request.State=="Failed") {Send(new(){Kind="collection-fail",Id=request.Id,Revision=request.Sequence,Text=request.Error});break;}
                    if(suspended||paused) {Send(new(){Kind="collection-fail",Id=request.Id,Revision=request.Sequence,Text="Client is paused or locked."});break;}
                    StartCollectionCapture(request,CaptureDisplay(p),SaveCollection(),p.Text,p.ToolbarClick!=null);break;
                case "collection-query":
                    if(settings.Mode=="Client"&&p.Text==collectionView.CollectionId) {
                        var cached=cacheState.Entries.FirstOrDefault(e=>e.Id==p.Id);
                        if(cached is not null&&vault?.Has(cached.Id)==true) {
                            byte[] data=vault.Read(cached);var size=ClipboardImages.PngDimensions(data);cached.Width=size.Width;cached.Height=size.Height;cached.Bytes=data.Length;cached.Hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));cached.State="Captured";
                            _=SendStoredImage(cached,p.Text,lifetime.Token);
                        } else Send(new(){Kind="collection-fail",Id=p.Id,Revision=p.Revision,Text="No persisted captured result exists on Client. No automatic recapture."});
                    } break;
                case "collection-fail":if(settings.Mode=="Host") {collection?.Fail(p.Id!,p.Text??"Remote capture failed");_=SaveCollection();PublishCollection();}break;
                case "collection-ack":if(collectionAcks.Remove(p.Id!,out var ack))ack.TrySetResult(p.Code==1);break;
                case "collection-clear":if(settings.Mode=="Host"&&p.Id==collectionView.CollectionId)ClearCollection();break;
                case "collection-cleanup":
                    var cleanupIds=JsonSerializer.Deserialize<List<string>>(p.Text??"[]")??[];
                    if(cleanupIds.Count>ScreenshotCollection.MaxCount||cleanupIds.Any(id=>!Guid.TryParse(id,out _)))throw new InvalidDataException("Invalid cleanup references");
                    _=CleanupCaptureClipboard(cleanupIds,p.Id!);break;
                case "collection-restore":if(settings.Mode=="Host")RestoreLastBatch();break;
                case "collection-retry":if(settings.Mode=="Host")ArmCollectionRetry(p.Id!);break;
                case "collection-copy":
                    if(settings.Mode=="Host")CopyCollectionImage(p.Id!,true);
                    else if(vault is not null&&cacheState.Entries.FirstOrDefault(e=>e.Id==p.Id) is {} selected) {FenceCaptureClipboard();manualMirrorCollection=collectionView.CollectionId;manualMirrorThrough=collectionView.LastCaptureSequence;services.Write(view.Handle,new(Image:ClipboardImageCodec.DecodePng(vault.Read(selected))));clipboardSequence=services.Sequence();}
                    break;
                case "batch-request":if(settings.Mode=="Host")RequestCollectionPaste(p.Down);break;
                case "batch-prepare":
                    if(settings.Mode=="Client"&&!suspended&&!paused) {
                        if(vault?.Receipt(p.Id!) is not null) {SendProgress(p.Id!,vault.Receipt(p.Id!)!);break;}
                        var target=p.ToolbarClick is {} click?TakeToolbarPaste(click):null;
                        if(target!=null)toolbarBatch=(p.Id!,target);
                        preparedBatches[p.Id!]=target?.Focus??services.Focus();Send(new(){Kind="batch-ready",Id=p.Id,Code=1});
                    } break;
                case "batch-ready":if(batchReady.TryGetValue(p.Id!,out var prepared))prepared.TrySetResult(p.Code==1);break;
                case "batch-begin":if(settings.Mode=="Client")BeginClientBatch(p);break;
                case "batch-progress":if(settings.Mode=="Host"&&collectionView.Batch?.Id==p.Id) {ApplyBatchProgress(p.Id!,JsonSerializer.Deserialize<BatchProgress>(p.Text!)!);if(!collection!.Busy)ReleaseBatchLease(p.Id!);}break;
                case "batch-status":
                    if(settings.Mode=="Client") {var r=vault?.Receipt(p.Id!);if(r is not null&&nativeBatchId!=p.Id&&ScreenshotCollection.IsActive(r.State))r.State="Uncertain";Send(new(){Kind="batch-receipt",Id=p.Id,Code=r is null?0:1,Text=r is null?null:JsonSerializer.Serialize(r)});}break;
                case "batch-receipt":if(batchReceipts.TryGetValue(p.Id!,out var status))status.TrySetResult(p.Code==0?null:JsonSerializer.Deserialize<BatchProgress>(p.Text!));break;
                case "batch-lease":batchLease=p.Id;break;
                case "batch-release":if(toolbarBatch?.Id==p.Id)toolbarBatch=null;preparedBatches.Remove(p.Id!);if(batchLease==p.Id)ReleaseBatchLease(p.Id!,false);break;
                case "batch-cancel":if(p.Id==nativeBatchId||p.Id==collectionView.Batch?.Id||p.Id==batchLease)CancelBatch(p.Text??"Peer cancelled",false);break;
            }
        } catch(Exception e) {if(p.Kind=="batch-begin")SendProgress(p.Id!,new(){State="Failed",Issued=Math.Clamp(p.Code,0,ScreenshotCollection.MaxCount),Prepared=Math.Clamp(p.Code,0,ScreenshotCollection.MaxCount),Detail="Client batch refused before start: "+ErrorText(e)});if(p.Kind=="batch-prepare")Send(new(){Kind="batch-ready",Id=p.Id,Code=0});collectionNotice="Collection operation blocked: "+ErrorText(e);UpdateCollectionView();}
    }
    private void ReceiveCollectionImage(Packet p)
    {
        string id=p.Id!;
        if(p.Kind=="collection-image-start") {
            var expected=(settings.Mode=="Host"?collectionView:cacheState).Entries.FirstOrDefault(e=>e.Id==id&&e.Sequence==p.Revision);
            if(expected is null||p.Text!=collectionView.CollectionId) {Send(new(){Kind="collection-ack",Id=id,Code=0});return;}
            if(vault?.Has(id)==true&&expected.State=="Captured"&&expected.Hash==p.Hash) {log.Record("capture-deduplicated",expected.Device,id,count:CollectionCount,sequence:expected.Sequence);Send(new(){Kind="collection-ack",Id=id,Code=1});return;}
            var reserved=(settings.Mode=="Host"?collectionView:cacheState).Entries.Where(e=>vault?.Has(e.Id)==true).ToDictionary(e=>e.Id,e=>(long)e.Bytes);
            foreach(var t in collectionTransfers.Values)reserved[t.Entry.Id]=t.Entry.Bytes;
            foreach(var t in writingCollectionBytes)reserved[t.Key]=t.Value;reserved[id]=p.TotalBytes;long bytes=reserved.Values.Sum();
            if(bytes>(long)collectionView.BudgetMiB*1024*1024) {Send(new(){Kind="collection-fail",Id=id,Text="Collection transfer exceeds configured budget."});collection?.Fail(id,"Transfer budget exceeded; no existing image was discarded.");PublishCollection();return;}
            collectionTransfers[id]=(new(),expected with {Width=p.Width,Height=p.Height,Bytes=p.TotalBytes,Hash=p.Hash!},p.Text!);
        }
        if(!collectionTransfers.TryGetValue(id,out var transfer))return;
        byte[]? png=transfer.Receiver.Receive(CollectionWire.BaseImage(p));if(png is null)return;
        collectionTransfers.Remove(id);writingCollectionBytes[id]=png.Length;var storage=vault!;var known=Clone(settings.Mode=="Host"?collectionView:cacheState).Entries;
        _=Task.Run(async()=> {
            try {
                await imageCodec.WaitAsync(lifetime.Token);
                try {_=ClipboardImageCodec.DecodePng(png);storage.SaveImage(transfer.Entry,png,collectionView.BudgetMiB,known);}finally {imageCodec.Release();}
                await UI(()=> {
                    if(transfer.Collection!=collectionView.CollectionId) {if(!collectionView.StoredEntries().Any(e=>e.Id==id))storage.Delete([id]);return;}
                    if(settings.Mode=="Host") {bool added=collection!.Complete(id,png);log.Record(added?"capture-complete":"capture-deduplicated",transfer.Entry.Device,id,count:CollectionCount,sequence:transfer.Entry.Sequence);}
                    else {int index=cacheState.Entries.FindIndex(e=>e.Id==id);if(index>=0)cacheState.Entries[index]=transfer.Entry with {State="Captured",Error=""};}
                    _=SaveCollection();Send(new(){Kind="collection-ack",Id=id,Code=1});if(settings.Mode=="Host")PublishCollection();else UpdateCollectionView();
                    if(settings.Mode=="Host"&&collection!.Find(id) is {} captured)PublishCapturedClipboard(captured,png);
                    else if(settings.Mode=="Client"&&cacheState.Entries.FirstOrDefault(e=>e.Id==id&&e.Device=="Host") is {} cached)PublishCapturedClipboard(cached,png);
                },lifetime);
            } catch(Exception e) {await UI(()=> {collection?.Fail(id,ErrorText(e));Send(new(){Kind="collection-fail",Id=id,Text=ErrorText(e)});PublishCollection();},lifetime);}
            finally {await UI(()=>writingCollectionBytes.Remove(id),lifetime);}
        });
    }
    private void RequestCollectionPaste(bool remote)
    {
        try {
            if(collection is null)return;
            if(CollectionBusy)throw new InvalidOperationException("A batch or clipboard cleanup is already active. No duplicate paste was issued.");
            if(remote&&(!Connected||!peerCollections))throw new InvalidOperationException("Surface batch requires an authenticated DeskBridge 1.3.4 connection. No Host fallback.");
            var focus=remote?default:services.Focus();FenceCaptureClipboard();batchRequestPending=true;UpdateCollectionView();
            batchWork?.Dispose();batchWork=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);batchWork.CancelAfter(TimeSpan.FromMinutes(12));
            view.BeginInvoke(()=>_ = StartBatchRequest(remote,focus,batchWork.Token));
        } catch(Exception e) {collectionNotice=ErrorText(e);UpdateCollectionView();}
    }
    private async Task StartBatchRequest(bool remote,BatchFocus focus,CancellationToken token)
    {
        try {
            if(collectionView.RetryFromId is null&&collectionView.Batch is {Remote:true,Dispatched:true,ReceiptConfirmed:false} prior) {
                if(!Connected||!peerCollections)throw new IOException("Reconnect to Surface to check the previous receipt, or choose Set retry point after reviewing the destination.");
                Send(new(){Kind="batch-cancel",Id=prior.Id,Text="Checking previous attempt before user-requested retry"});
                var deadline=DateTime.UtcNow+TimeSpan.FromSeconds(8);BatchProgress? receipt=null;
                do {
                    var answer=new TaskCompletionSource<BatchProgress?>(TaskCreationOptions.RunContinuationsAsynchronously);batchReceipts[prior.Id]=answer;
                    try {if(!Send(new(){Kind="batch-status",Id=prior.Id}))throw new IOException("Receipt query could not be sent.");receipt=await answer.Task.WaitAsync(TimeSpan.FromSeconds(3),token);}
                    finally {batchReceipts.Remove(prior.Id);}
                    if(receipt is null)throw new IOException("No saved receipt. Choose Set retry point after checking what arrived.");
                    if(!ScreenshotCollection.IsActive(receipt.State))break;
                    await Task.Delay(200,token);
                } while(DateTime.UtcNow<deadline);
                if(receipt is null||ScreenshotCollection.IsActive(receipt.State))throw new TimeoutException("Previous Surface operation is still cleaning up. Retry shortly; collection retained.");
                bool done=collection!.ReconcileReceipt(prior.Id,receipt);
                if(done) {CompleteClipboardCleanup(prior.Id,prior.Entries,receipt.Cleanup);collectionNotice=collection.ResetCompleted()?"Saved receipt confirms delivery sequence completed; collection cleared: 0. Recovery available; acceptance unverified.":"Saved receipt confirms delivery sequence completed; auto-clear is off. No paste was replayed.";_=SaveCollection();PublishCollection();return;}
                _=SaveCollection();
            }
            token.ThrowIfCancellationRequested();var batch=collection!.RequestBatch(remote);if(batch is null)return;
            log.Record("batch-request",remote?"Client":"Host",batch.Id,state:"Waiting",count:batch.StartIndex);
            collectionNotice="";preparedBatches[batch.Id]=focus;var journal=SaveCollection();PublishCollection();
            // Anchor the new attempt ID and consume any reviewed retry point
            // durably before either computer can inject its first paste.
            await journal;token.ThrowIfCancellationRequested();
            if(remote) {batchReady[batch.Id]=new(TaskCreationOptions.RunContinuationsAsynchronously);Send(new(){Kind="batch-prepare",Id=batch.Id});}
            await PrepareBatch(batch);
        } catch(OperationCanceledException) {collection?.Cancel("Batch cancelled");collectionNotice="Batch cancelled. Collection retained.";}
          catch(Exception e) {collection?.Cancel("Paste preparation failed");collectionNotice=ErrorText(e);}
        finally {batchRequestPending=false;UpdateCollectionView();}
    }
    private async Task PrepareBatch(CollectionBatch batch)
    {
        if(batchPreparing)return;batchPreparing=true;var token=batchWork!.Token;
        try {
            if(batch.Remote&&!await batchReady[batch.Id].Task.WaitAsync(TimeSpan.FromSeconds(5),token))throw new InvalidOperationException("Surface focus preparation failed.");
            while(!collection!.Ready(batch)) {await Task.Delay(100,token);if(collectionView.Batch?.Id!=batch.Id||!collection.Busy)return;}
            if(batch.Remote) {
                if(!preparedBatches.ContainsKey(batch.Id))throw new InvalidOperationException("Target focus was not prepared.");
                // Readiness is a native focus snapshot, not destination acceptance.
                batch.State="Staging";batch.Detail="Transferring ordered screenshots to Surface before paste.";PublishCollection();
                foreach(string id in batch.Entries.Skip(batch.StartIndex)) {
                    if(!Connected||!ControlsRemote)throw new InvalidOperationException("Control/connection changed before Surface delivery.");
                    var entry=collection.Find(id)!;var ack=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);collectionAcks[id]=ack;
                    try {if(!await SendStoredImage(entry,collectionView.CollectionId,token)||!await ack.Task.WaitAsync(TimeSpan.FromSeconds(30),token))throw new IOException("Surface did not confirm screenshot transfer. No paste retry was made.");}
                    finally {collectionAcks.Remove(id);}
                }
                batch.State="Pasting";batch.Detail="Surface paste requested; awaiting per-image attempt reports.";batchLease=batch.Id;
                Send(new(){Kind="batch-lease",Id=batch.Id});
                batch.Dispatched=true;lastBatchProgress=Environment.TickCount64;await SaveCollection();
                token.ThrowIfCancellationRequested();
                if(!Connected||!ControlsRemote)throw new IOException("Surface control/connection changed; no Host fallback.");
                if(!Send(new(){Kind="batch-begin",Id=batch.Id,Code=batch.StartIndex,Text=JsonSerializer.Serialize(batch)}))throw new IOException("Surface delivery dispatch failed; no automatic retry.");
                PublishCollection();
            } else {
                batchLease=batch.Id;SendLease(batch.Id);batch.State="Pasting";PublishCollection();
                await RunNativeBatch(batch,collectionView.Entries,preparedBatches[batch.Id]);
            }
        } catch(Exception e) {
            if(collectionView.Batch?.Id==batch.Id) {batch.State=batch.Issued>0||batch.Dispatched?"Uncertain":"Failed";batch.Detail=ErrorText(e)+" Collection retained.";_=SaveCollection();PublishCollection();}
            ReleaseBatchLease(batch.Id);
        } finally {batchReady.Remove(batch.Id);batchPreparing=false;UpdateCollectionView();}
    }
    private void BeginClientBatch(Packet packet)
    {
        if(vault?.Receipt(packet.Id!) is {} previous) {log.Record("batch-suppressed","Client",packet.Id,state:"DuplicateBegin",count:previous.Issued);if(nativeBatchId!=packet.Id&&ScreenshotCollection.IsActive(previous.State))previous.State="Uncertain";SendProgress(packet.Id!,previous);return;}
        if(paused||suspended||peerSuspended||batchDelivery?.Running==true)throw new InvalidOperationException("Client is unavailable or another batch is active.");
        var batch=JsonSerializer.Deserialize<CollectionBatch>(packet.Text!)??throw new InvalidDataException("Missing batch manifest.");
        if(batch.Id!=packet.Id||batch.Entries.Count is <1 or >ScreenshotCollection.MaxCount||batch.StartIndex<0||batch.StartIndex>=batch.Entries.Count||batch.Entries.Distinct().Count()!=batch.Entries.Count||!preparedBatches.TryGetValue(batch.Id,out var focus))throw new InvalidDataException("Unprepared batch.");
        var entries=batch.Entries.Select(id=>cacheState.Entries.FirstOrDefault(e=>e.Id==id)??throw new InvalidDataException("Missing screenshot.")).ToList();
        if(!entries.Select(e=>e.Sequence).SequenceEqual(entries.Select(e=>e.Sequence).Order()))throw new InvalidDataException("Batch is not FIFO.");
        if(entries.Skip(batch.StartIndex).Any(e=>vault?.Has(e.Id)!=true))throw new InvalidDataException("Screenshot transfer incomplete.");
        FenceCaptureClipboard();batchLease=batch.Id;vault!.SaveReceipt(batch.Id,new(){State="Pasting",Issued=batch.StartIndex,Prepared=batch.StartIndex,Detail="Prepared batch; native paste not yet confirmed."});_ = RunNativeBatch(batch,entries,focus);
    }
    private async Task RunNativeBatch(CollectionBatch batch,IReadOnlyList<ScreenshotEntry> source,BatchFocus focus)
    {
        var toolbar=toolbarBatch is {} saved&&saved.Id==batch.Id?saved.Gesture:null;
        nativeBatchId=batch.Id;
        log.Record("batch-start",batch.Remote?"Client":"Host",batch.Id,state:"NativeDispatch",count:batch.StartIndex);
        batchDelivery!.Trace=step=>log.Record("batch-item",batch.Remote?"Client":"Host",step.BatchId,state:step.Step,count:step.Issued,sequence:step.CaptureSequence,imageId:step.ScreenshotId,clipboardSequence:step.ClipboardSequence,error:step.Error);
        try {
            var entries=batch.Entries.Select(id=>source.First(e=>e.Id==id)).ToList();
            await batchDelivery!.Run(entries,e=>vault!.Read(e),collectionView.PasteDelayMs,focus,p=> {
                if(p.State=="Pasting"&&p.Prepared>p.Issued&&((settings.Mode=="Host"&&batch.Remote!=(ControlsRemote))||(settings.Mode=="Client"&&!RouteActive)))throw new InvalidOperationException("Active computer changed before paste; collection retained.");
                vault!.SaveReceipt(batch.Id,p);
                if(settings.Mode=="Host")ApplyBatchProgress(batch.Id,p);else {collectionNotice=p.Detail;UpdateCollectionView();SendProgress(batch.Id,p);}
            },settings.Mode=="Host"?batchWork!.Token:lifetime.Token,batch.StartIndex,batch.Id,
                checkLease:toolbar==null?null:()=>CheckToolbarPaste(toolbar));
        } catch(Exception e) {var previous=vault?.Receipt(batch.Id);var p=new BatchProgress {State="Uncertain",Issued=previous?.Issued??batch.StartIndex,Prepared=previous?.Prepared??batch.StartIndex,Read=previous?.Read??0,Detail=ErrorText(e)+" Collection retained."};if(settings.Mode=="Host")ApplyBatchProgress(batch.Id,p);else SendProgress(batch.Id,p);}
        finally {nativeBatchId=null;ReleaseBatchLease(batch.Id);}
    }
    private void ApplyBatchProgress(string id,BatchProgress p)
    {
        log.Record("batch-state",id:id,state:p.State,count:p.Issued);
        if(collection is null||collectionView.Batch?.Id!=id)return;lastBatchProgress=Environment.TickCount64;
        bool completed=collection.ApplyProgress(id,p);
        if(completed)CompleteClipboardCleanup(id,collectionView.Batch!.Entries,p.Cleanup);
        if(completed&&collection.ResetCompleted())collectionNotice="Delivery sequence completed; collection cleared: 0. Acceptance unverified; Restore Last Batch available.";
        else if(completed)collectionNotice="Delivery sequence completed. Collection retained (auto-clear off); acceptance unverified.";
        else collectionNotice=p.Detail;
        if(completed&&p.Cleanup is "BusyPreserved" or "FailedPreserved")collectionNotice+=" Cleanup unavailable; final clipboard image preserved.";
        _=SaveCollection();PublishCollection();
    }
    private void CompleteClipboardCleanup(string id,IReadOnlyCollection<string> ids,string state)
    {
        _=CleanupCaptureClipboard(ids,id);
        if(peerCollections)Send(new(){Kind="collection-cleanup",Id=id,Text=JsonSerializer.Serialize(ids)});
        log.Record("clipboard-cleanup","batch",id,state:state);
    }
    private void SendProgress(string id,BatchProgress p)=>Send(new(){Kind="batch-progress",Id=id,Text=JsonSerializer.Serialize(p)});
    private void SendLease(string id) {if(peerCollections)Send(new(){Kind="batch-lease",Id=id});}
    private void ReleaseBatchLease(string id,bool notify=true)
    {
        if(batchLease==id)batchLease=null;
        if(notify&&peerCollections)Send(new(){Kind="batch-release",Id=id});
        preparedBatches.Remove(id);
        clipboardSequence=services.Sequence();
        if(incomingClipboard is not null) {clipAttempts=0;RetryClipboard();}
    }
    internal void CancelBatch(string reason="Cancelled by user",bool notify=true)
    {
        if(hostEngine is not null){hostEngine.CancelBatch(reason);return;}
        bool hadActive=CollectionBusy;
        batchWork?.Cancel();batchDelivery?.Cancel();collection?.Cancel(reason);
        if(hadActive)collectionNotice="Batch cancelled; collection retained. "+reason;
        string? id=collectionView.Batch?.Id??batchLease;if(notify&&id is not null&&peerCollections)Send(new(){Kind="batch-cancel",Id=id,Text=reason});
        if(id is not null&&batchDelivery?.Running!=true)ReleaseBatchLease(id);
        if(vault is not null)_=SaveCollection();UpdateCollectionView();
    }
    internal void ClearCollection()
    {
        if(hostEngine is not null){hostEngine.Clear();return;}
        if(settings.Mode=="Client") {if(Connected&&peerCollections)Send(new(){Kind="collection-clear",Id=collectionView.CollectionId});else {collectionNotice="Host disconnected; collection remains protected.";UpdateCollectionView();}return;}
        if(collection is null||vault is null)return;
        try {if(CollectionBusy)throw new InvalidOperationException("Wait for batch cancellation / clipboard cleanup before clearing.");collection.Clear();_=SaveCollection();collectionNotice="Collection cleared: 0. Ordinary clipboard unchanged.";PublishCollection();}
        catch(Exception e){collectionNotice=ErrorText(e);UpdateCollectionView();}
    }
    internal void CopyCollectionImage(string id,bool remote)
    {
        if(settings.Mode=="Client") {
            if(batchDelivery?.Running==true) {collectionNotice="Cancel the batch and wait for clipboard cleanup before Copy Selected.";UpdateCollectionView();return;}
            if(cacheState.Entries.FirstOrDefault(e=>e.Id==id) is {} cached&&vault?.Has(id)==true) {
                try {services.Write(view.Handle,new(Image:ClipboardImageCodec.DecodePng(vault.Read(cached))));clipboardSequence=services.Sequence();collectionNotice=$"Copied cached #{cached.Sequence}. Refocus destination and use physical Ctrl+V; collection retained.";}catch(Exception error) {collectionNotice=ErrorText(error);}UpdateCollectionView();
            } else if(Connected&&peerCollections)Send(new(){Kind="collection-copy",Id=id});else {collectionNotice="This image is not cached on Surface. Reconnect to Host to retrieve it.";UpdateCollectionView();}return;
        }
        if(collection?.Find(id) is not {State:"Captured"} e||vault is null||CollectionBusy) {collectionNotice="Select a captured screenshot and cancel any batch first.";UpdateCollectionView();return;}
        if(remote) {_=CopyRemote(e);return;}
        try {services.Write(view.Handle,new(Image:ClipboardImageCodec.DecodePng(vault.Read(e))));clipboardSequence=services.Sequence();collectionNotice=$"Copied #{e.Sequence}. Refocus the application and use ordinary Ctrl+V; collection retained.";UpdateCollectionView();}catch(Exception error){collectionNotice=ErrorText(error);UpdateCollectionView();}
    }
    internal void CopySelected(string id){if(hostEngine is not null){_=hostEngine.CopySelected(id);return;}CopyCollectionImage(id,ControlsRemote);}
    internal void ArmCollectionRetry(string id)
    {
        if(hostEngine is not null){hostEngine.Retry(id);return;}
        if(CollectionBusy) {collectionNotice="Cancel Batch and wait for clipboard cleanup first.";UpdateCollectionView();return;}
        if(settings.Mode=="Client") {if(Connected&&peerCollections)Send(new(){Kind="collection-retry",Id=id});else {collectionNotice="Reconnect to Host to set a shared retry point.";UpdateCollectionView();}return;}
        try {collection!.ArmRetry(id);_=SaveCollection();collectionNotice="Retry point set. Refocus destination, then press wheel Paste. Earlier images are treated as handled.";PublishCollection();}catch(Exception e){collectionNotice=ErrorText(e);UpdateCollectionView();}
    }

    internal void PrepareBatchResume()
    {
        if(hostEngine is not null)_=hostEngine.PrepareBatchResume();
    }
    internal void RestoreLastBatch()
    {
        if(hostEngine is not null){hostEngine.Restore();return;}
        if(CollectionBusy) {collectionNotice="Cancel Batch and wait for clipboard cleanup first.";UpdateCollectionView();return;}
        if(settings.Mode=="Client") {if(Connected&&peerCollections)Send(new(){Kind="collection-restore",Id=collectionView.CollectionId});else {collectionNotice="Reconnect to Host to restore the shared batch.";UpdateCollectionView();}return;}
        try {if(collectionView.Recovery is {} recovery&&recovery.Entries.Any(e=>vault?.Has(e.Id)!=true))throw new IOException("Recovery data is incomplete; active collection unchanged.");collection!.RestoreLast();_=SaveCollection();collectionNotice="Last batch restored. Refocus destination, then press wheel Paste; check for existing images first.";PublishCollection();}catch(Exception e){collectionNotice=ErrorText(e);UpdateCollectionView();}
    }
    private async Task CopyRemote(ScreenshotEntry e)
    {
        try {var ack=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);collectionAcks[e.Id]=ack;if(await SendStoredImage(e,collectionView.CollectionId,lifetime.Token)&&await ack.Task.WaitAsync(TimeSpan.FromSeconds(30),lifetime.Token))Send(new(){Kind="collection-copy",Id=e.Id});}
        catch(Exception error){collectionNotice=ErrorText(error);UpdateCollectionView();}
    }
    private void CollectionTick()
    {
        if(settings.Mode=="Client"&&collectionView.Recovery is {} r&&DateTime.UtcNow-r.CompletedUtc>TimeSpan.FromHours(24)) {collectionView.Recovery=null;cacheState.Recovery=null;_=SaveCollection();UpdateCollectionView();}
        if(collection?.Busy==true&&collectionView.Batch is {} activeBatch&&activeBatch.Remote!=(ControlsRemote))CancelBatch("Controlled computer changed / emergency return");
        if(collection?.ExpireRemoteProgress(Environment.TickCount64,lastBatchProgress)==true) {CancelBatch("Surface paste progress timed out; collection retained for retry");collectionNotice="Paste progress timeout. Collection retained; press Paste to check the remote receipt before retry.";UpdateCollectionView();}
        if(settings.Mode=="Host"&&collection is not null) {
            bool changed=collection.ExpireRecovery(DateTime.UtcNow);
            foreach(var e in collectionView.Entries.Where(e=>e.State=="Pending"&&(DateTime.UtcNow-e.StartedUtc).TotalSeconds>120)) {collection.Fail(e.Id,"Capture completion timed out. Cached results may recover after reconnect; no automatic recapture.");changed=true;}
            foreach(var t in collectionTransfers.Values.Where(t=>t.Receiver.Expire(TimeSpan.FromSeconds(30))).ToArray()) {collectionTransfers.Remove(t.Entry.Id);collection.Fail(t.Entry.Id,"Screenshot transfer stalled; retained capture slot.");changed=true;}
            if(changed){_=SaveCollection();PublishCollection();}
        }
    }
    internal bool CollectionMessage(int message,nint parameter)
    {
        if(hostEngine is not null)return hostEngine.Message(message,parameter);
        try {return batchDelivery?.HandleMessage(message,parameter)==true;}catch(Exception e){CancelBatch("Clipboard rendering failed: "+ErrorText(e));return true;}
    }
    internal Task FlushCollection()=>hostEngine?.Flush()??collectionSaves;
    internal async Task<bool> PrepareCollectionExit()
    {
        if(hostEngine is not null)return await hostEngine.PrepareExit();
        CancelBatch("Application closing; captured screenshots persist");
        for(int i=0;i<100&&(batchDelivery?.Running==true||captureJobs.Count>0||writingCollectionBytes.Count>0);i++)await Task.Delay(50);
        if(batchDelivery?.Running==true||captureJobs.Count>0||writingCollectionBytes.Count>0) {collectionNotice="Capture or clipboard cleanup is still running. Wait briefly and choose Exit again.";UpdateCollectionView();return false;}
        await FlushCollection();return true;
    }
    private void StopCollection() {CancelBatch("Application closing");batchDelivery?.Stop();try {collectionSaves.GetAwaiter().GetResult();}catch(Exception){} }
}




