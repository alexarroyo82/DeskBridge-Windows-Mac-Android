using DeskBridge.Core;

namespace DeskBridge;

internal sealed partial class Controller
{
    private string? outgoingClipboardId,expectedClipboardId,applyingClipboardId;
    private TaskCompletionSource<bool>? outgoingApplied,incomingApplied;
    private readonly HashSet<string> appliedClipboardIds=[];
    private readonly Queue<string> appliedClipboardOrder=[];
    private bool clipboardPastePending;
    private bool pasteDecisionPending;
    private bool collectionClipboardWrite;
    private long captureClipboardGeneration;
    private (string Id,uint Sequence)? captureClipboardStamp;
    private string? manualMirrorCollection;
    private long manualMirrorThrough;
    private readonly HashSet<string> captureCleanupJobs=[];
    private readonly HashSet<string> supersededClipboardIds=[];
    private readonly Queue<string> supersededClipboardOrder=[];
    private readonly Dictionary<string,TaskCompletionSource<bool>> clipboardProbes=[];
    private void SupersedeClipboardIntent(string? id=null)
    {
        id??=expectedClipboardId;
        if(id is not null&&supersededClipboardIds.Add(id)) {supersededClipboardOrder.Enqueue(id);while(supersededClipboardOrder.Count>256)supersededClipboardIds.Remove(supersededClipboardOrder.Dequeue());}
    }
    private bool ControlsRemote=>services.NativeInput?capture?.Remote==true:services.Remote;
    private bool ScreenshotPasteSelected=>collectionView.Enabled&&collectionView.UseScreenshots&&CollectionSlots>0;
    private void InternalClipboardWrite()=>clipboardSequence=services.Sequence();
    private void OrdinaryIntent(long generation,bool local)
    {
        if(!local&&generation<collectionView.LastCaptureSequence&&collectionView.UseScreenshots)return;
        bool allIssued=batchDelivery?.AllIssued==true||collectionView.Batch is {} batch&&batch.Issued==batch.Entries.Count&&batch.Issued>0;
        if(CollectionBusy&&!allIssued)CancelBatch("New ordinary clipboard content copied");
        if(local||generation>=collectionView.LastCaptureSequence) {
            collectionView.UseScreenshots=false;
            collectionNotice="Mouse Paste: ordinary clipboard. Screenshots retained.";
            if(settings.Mode=="Host") {_=SaveCollection();PublishCollection();}else UpdateCollectionView();
        }
        log.Record("clipboard-intent",local?"local":"peer",state:"Ordinary");
    }
    private void ReceiveClipboard(Packet p)
    {
        if(p.Kind=="clip-ready") {if(clipboardProbes.Remove(p.Id!,out var probe))probe.TrySetResult(p.Code==1);return;}
        if(p.Kind=="clip-probe") {_=ReplyClipboardProbe(p.Id!);return;}
        if(p.Kind=="clip-applied") {
            if(p.Id==outgoingClipboardId)outgoingApplied?.TrySetResult(p.Code==1);
            log.Record("clipboard-ack",id:p.Id,state:p.Code==1?"Applied":"Failed");return;
        }
        if(!ClipboardReady)return;
        if(p.Kind=="clip-intent") {
            if(appliedClipboardIds.Contains(p.Id!)) {Send(new(){Kind="clip-applied",Id=p.Id,Code=1});log.Record("clipboard-suppressed","committed-intent",p.Id);return;}
            if(supersededClipboardIds.Contains(p.Id!)) {Send(new(){Kind="clip-applied",Id=p.Id,Code=0});return;}
            if(expectedClipboardId==p.Id) {log.Record("clipboard-suppressed","duplicate-intent",p.Id);return;}
            if(p.Revision<collectionView.LastCaptureSequence&&collectionView.UseScreenshots) {SupersedeClipboardIntent(p.Id);Send(new(){Kind="clip-applied",Id=p.Id,Code=0});return;}
            outgoingApplied?.TrySetResult(false);outgoingApplied=null;outgoingClipboardId=null;
            SupersedeClipboardIntent();CancelClipboardWork();imageReceiver.Cancel();expectedClipboardId=p.Id;incomingApplied=new(TaskCreationOptions.RunContinuationsAsynchronously);
            OrdinaryIntent(p.Revision,false);return;
        }
        if(p.Kind=="clip-empty") {if(expectedClipboardId==p.Id)incomingApplied?.TrySetResult(false);return;}
        if(supersededClipboardIds.Contains(p.Id!)) {log.Record("clipboard-suppressed","superseded",p.Id);return;}
        if(appliedClipboardIds.Contains(p.Id!)) {Send(new(){Kind="clip-applied",Id=p.Id,Code=1});return;}
        if(expectedClipboardId is not null&&p.Id!=expectedClipboardId)return; // Superseded bulk payload.
        if(expectedClipboardId is null) {
            // Current peers always announce an explicit intent first. An orphan
            // data packet can be the tail of a cancelled pre-capture transfer;
            // treating it as a fresh copy cancels a newer screenshot batch.
            if(peerCollections||CollectionBusy||ScreenshotPasteSelected) {log.Record("clipboard-suppressed","no-current-intent",p.Id);return;}
            expectedClipboardId=p.Id;incomingApplied=new(TaskCreationOptions.RunContinuationsAsynchronously);OrdinaryIntent(collectionView.LastCaptureSequence,false);
        }
        if(p.Kind=="clip") {
            if(imageReceiver.NoteText(p.Revision)) {CancelClipboardWork();applyingClipboardId=p.Id;incomingClipboard=new(Text:p.Text);clipAttempts=0;RetryClipboard();}
        } else if(p.Kind.StartsWith("image-",StringComparison.Ordinal)) {
            try {var png=imageReceiver.Receive(p);if(png is not null)QueueImage(()=>ClipboardImageCodec.DecodePng(png),p.Id!,p.Revision);}
            catch(Exception e) when(e is InvalidDataException or ArgumentException) {imageReceiver.Cancel();incomingApplied?.TrySetResult(false);Send(new(){Kind="clip-applied",Id=p.Id,Code=0});log.Record("clipboard-error",p.Kind,p.Id,error:e);}
        }
    }
    private void AppliedClipboard(string id)
    {
        appliedClipboardIds.Add(id);appliedClipboardOrder.Enqueue(id);while(appliedClipboardOrder.Count>256)appliedClipboardIds.Remove(appliedClipboardOrder.Dequeue());
        incomingApplied?.TrySetResult(true);Send(new(){Kind="clip-applied",Id=id,Code=1});log.Record("clipboard-write",id:id,state:"Applied");
        expectedClipboardId=null;
    }
    private void ResetClipboardFlow()
    {
        foreach(var p in clipboardProbes.Values)p.TrySetResult(false);clipboardProbes.Clear();
        outgoingApplied?.TrySetResult(false);incomingApplied?.TrySetResult(false);outgoingApplied=null;incomingApplied=null;
        outgoingClipboardId=null;expectedClipboardId=null;applyingClipboardId=null;appliedClipboardIds.Clear();appliedClipboardOrder.Clear();
        supersededClipboardIds.Clear();supersededClipboardOrder.Clear();
    }
    private void ScreenshotIntentSelected()
    {
        SupersedeClipboardIntent();
        incomingApplied?.TrySetResult(false);incomingApplied=null;expectedClipboardId=null;applyingClipboardId=null;
        outgoingApplied?.TrySetResult(false);outgoingApplied=null;outgoingClipboardId=null;CancelClipboardWork();imageReceiver.Cancel();
    }
    private void PublishCapturedClipboard(ScreenshotEntry entry,byte[] png)
    {
        if(CollectionBusy||!collectionView.UseScreenshots||collectionView.LastCaptureSequence!=entry.Sequence||manualMirrorCollection==collectionView.CollectionId&&entry.Sequence<=manualMirrorThrough)return;
        long generation=captureClipboardGeneration;
        _=Task.Run(async()=> {
            try {
                await imageCodec.WaitAsync(lifetime.Token);ClipboardPicture image;
                try {image=ClipboardImageCodec.DecodePng(png);}finally {imageCodec.Release();}
                await UI(()=> {
                    if(generation!=captureClipboardGeneration||CollectionBusy||!collectionView.UseScreenshots||entry.Sequence!=collectionView.LastCaptureSequence)return;
                    CancelClipboardWork();incomingClipboard=new(Image:image,ScreenshotId:entry.Id);collectionClipboardWrite=true;clipAttempts=0;RetryClipboard();
                },lifetime);
            } catch(Exception e) {log.Record("capture-clipboard-error",id:entry.Id,error:e);}
        });
    }
    private void FenceCaptureClipboard()
    {
        captureClipboardGeneration++;
        if(collectionClipboardWrite) {CancelClipboardWork();clipboardRetry.Stop();}
    }
    private async Task CleanupCaptureClipboard(IReadOnlyCollection<string> ids,string batchId)
    {
        if(captureClipboardStamp is not {} stamp||!ids.Contains(stamp.Id)||!captureCleanupJobs.Add(batchId))return;
        try {
            for(int n=0;n<21;n++) {
                if(captureClipboardStamp!=stamp)return;
                if(batchDelivery?.Running==true||collectionView.Batch is {} active&&active.Id!=batchId&&ScreenshotCollection.IsActive(active.State)) {log.Record("clipboard-cleanup","capture-mirror",batchId,state:"SkippedActiveBatch");return;}
                try {
                    bool cleared=services.ClearScreenshot(view.Handle,stamp.Id,stamp.Sequence);
                    if(cleared) {InternalClipboardWrite();captureClipboardStamp=null;}
                    log.Record("clipboard-cleanup","capture-mirror",batchId,state:cleared?"Cleared":"PreservedNewer",clipboardSequence:stamp.Sequence);return;
                } catch(System.Runtime.InteropServices.ExternalException e) {
                    if(n==20) {log.Record("clipboard-cleanup","capture-mirror",batchId,state:"BusyPreserved",error:e,clipboardSequence:stamp.Sequence);collectionNotice="Delivery completed; mirror clipboard busy. Existing data preserved.";UpdateCollectionView();return;}
                    await Task.Delay(75,lifetime.Token);
                }
            }
        }catch(OperationCanceledException) { }
        finally {captureCleanupJobs.Remove(batchId);}
    }
    private async Task ClipboardBarrier(bool remote)
    {
        // Control packets are prioritized over image chunks. A Paste action must
        // wait for the image's explicit successful write acknowledgment.
        for(int attempt=0;attempt<8;attempt++) {
            var incoming=incomingApplied;var outgoing=remote?outgoingApplied:null;
            if(incoming is not null&&!await incoming.Task.WaitAsync(TimeSpan.FromSeconds(12),lifetime.Token)) {
                if(incoming!=incomingApplied)continue;throw new IOException("Latest received clipboard could not be applied; copy again.");
            }
            if(outgoing is not null&&!await outgoing.Task.WaitAsync(TimeSpan.FromSeconds(12),lifetime.Token)) {
                if(outgoing!=outgoingApplied)continue;throw new IOException("Latest clipboard was not applied by peer; copy again.");
            }
            if(incoming==incomingApplied&&outgoing==(remote?outgoingApplied:null))return;
        }
        throw new IOException("Clipboard changed repeatedly; retry Paste.");
    }
    private async Task ProbeClipboard()
    {
        if(!Connected||!settings.Clipboard)return;
        var id=Guid.NewGuid().ToString();var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);clipboardProbes[id]=ready;
        try {if(!Send(new(){Kind="clip-probe",Id=id})||!await ready.Task.WaitAsync(TimeSpan.FromSeconds(12),lifetime.Token))throw new IOException("Peer clipboard not ready.");}
        finally {clipboardProbes.Remove(id);}
    }
    private void DecidePaste(bool remote)
    {
        if(pasteDecisionPending||clipboardPastePending||(CollectionBusy&&ScreenshotPasteSelected)) {log.Record("paste-suppressed",remote?"Client":"Host",collectionView.Batch?.Id,state:"OperationActive");return;}
        pasteDecisionPending=true;var focus=services.Focus();
        view.BeginInvoke(async()=> {
            try {
                ClipboardChanged();try {await ProbeClipboard();}catch when(!remote&&!Connected) {log.Record("paste-local-offline");}
                if(ControlsRemote!=remote||services.Focus()!=focus)throw new InvalidOperationException("Paste destination changed.");
                if(ScreenshotPasteSelected) {log.Record("paste-route",remote?"peer":"local",state:"Screenshots");RequestCollectionPaste(remote);}
                else OrdinaryPaste(remote);
            }catch(Exception e) {view.ConnectionChanged("Paste not issued: "+e.Message,Started);log.Record("paste-error",error:e);}
            finally {pasteDecisionPending=false;}
        });
    }
    private void OrdinaryPaste(bool remote)
    {
        if(clipboardPastePending)return;clipboardPastePending=true;
        var focus=services.Focus();
        view.BeginInvoke(async()=> {
            try {
                await ClipboardBarrier(remote);
                var end=Environment.TickCount64+12000;while(batchDelivery?.Running==true) {if(Environment.TickCount64>end)throw new TimeoutException("Previous paste is stopping.");await Task.Delay(10,lifetime.Token);}
                if(ControlsRemote!=remote||services.Focus()!=focus)throw new InvalidOperationException("Paste destination changed.");
                log.Record("paste-route",remote?"peer":"local",state:"Ordinary");
                if(remote) {if(!Connected||!peerActions||!Send(new(){Kind="action",Id=Guid.NewGuid().ToString(),Code=(int)ShortcutAction.Paste}))throw new IOException("Paste could not reach Surface.");}
                else ExecuteShortcut(ShortcutAction.Paste,locals.FirstOrDefault(d=>d.Primary));
            } catch(Exception e) {view.ConnectionChanged("Paste not issued: "+e.Message,Started);log.Record("paste-error",error:e);}
            finally {clipboardPastePending=false;}
        });
    }
    private async Task ReplyClipboardProbe(string id)
    {
        bool ready=false;
        try {
            ClipboardChanged(); // Observe a copy whose notification has not run yet.
            for(int n=0;n<8;n++) {var pending=outgoingApplied;if(pending is not null&&!await pending.Task.WaitAsync(TimeSpan.FromSeconds(10),lifetime.Token)) {if(pending!=outgoingApplied)continue;ready=ScreenshotPasteSelected;break;}if(pending==outgoingApplied){ready=true;break;}}
        } catch(Exception e) {log.Record("clipboard-probe-error",id:id,error:e);}
        Send(new(){Kind="clip-ready",Id=id,Code=ready?1:0});
    }
    // Only used by isolated pipeline tests. The production constructor never
    // exposes a way to replace input/clipboard dependencies on a running app.
    internal void AttachTestPeer(PeerConnection connection)
    {
        if(services.NativeInput)throw new InvalidOperationException("Test-only peer binding.");
        if(hostEngine is not null){hostEngine.Attach(hostEngine.Surface,connection);return;}
        peer=connection;running=new();peerImages=true;peerActions=true;peerCollections=true;injector.Display=locals.FirstOrDefault(d=>d.Primary);session.Reset();Send(new(){Kind="hello",Displays=locals,Code=ScreenshotCollection.ProtocolVersion});
    }
    internal Task ReceiveForTest(Packet packet)=>services.NativeInput?throw new InvalidOperationException():hostEngine is not null?ReceiveHostForTest(packet):UI(()=>Receive(packet),running!);
    private Task ReceiveHostForTest(Packet packet)=>hostEngine!.PostReceive(hostEngine.Surface,packet);
    internal HostEngine HostForTest=>!services.NativeInput&&hostEngine is not null?hostEngine:throw new InvalidOperationException();
    internal void ShortcutForTest(ShortcutAction action,bool remote) {if(services.NativeInput)throw new InvalidOperationException();if(hostEngine is not null)hostEngine.Shortcut(action,remote?DeviceSlots.Surface:DeviceSlots.Desktop);else RouteShortcut(action,remote);}
    internal void ControlForTest(bool remote) {if(services.NativeInput)throw new InvalidOperationException();if(hostEngine is not null){hostEngine.SelectForTest(remote?DeviceSlots.Surface:DeviceSlots.Desktop);return;}services.Remote=remote;Send(new(){Kind=remote?"enter":"release"});}
    internal CollectionState StateForTest=>hostEngine?.Snapshot??Clone(collectionView);
}

