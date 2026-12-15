using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed class BatchDelivery
{
    private readonly nint owner;
    private readonly BatchServices services;
    private CancellationTokenSource? cancel;
    private IBatchClipboard? clipboard;
    internal Action? Published;
    internal Action? Cleaned;
    internal Action<BatchTrace>? Trace;
    internal const int FinalImageGraceMs=3000;
    internal bool Running=>cancel is not null;
    internal bool HasPublished {get;private set;}
    internal bool AllIssued {get;private set;}
    internal bool OwnsClipboard=>clipboard?.Owns==true;
    internal bool ExternalClipboardChange=>Running&&HasPublished&&!OwnsClipboard;
    internal bool HandleMessage(int message,nint parameter)=>clipboard?.RenderMessage(message,parameter)==true;
    internal BatchDelivery(nint owner,BatchServices? services=null) {this.owner=owner;this.services=services??new();}
    internal async Task<BatchProgress> Run(IReadOnlyList<ScreenshotEntry> entries,Func<ScreenshotEntry,byte[]> read,int delay,BatchFocus expected,Action<BatchProgress> report,CancellationToken lifetime,int startIndex=0,string? batchId=null,Func<BatchProgress,Task>? persist=null,Action? checkLease=null)
    {
        if(Running)throw new InvalidOperationException("Another batch is active.");
        if(startIndex<0||startIndex>=entries.Count)throw new ArgumentOutOfRangeException(nameof(startIndex));
        cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime);var token=cancel.Token;
        HasPublished=false;AllIssued=false;
        var progress=new BatchProgress {Issued=startIndex,Prepared=startIndex};bool nativeStarted=false;
        string phase="Initial";ScreenshotEntry? current=null;
        void Note(string step,ScreenshotEntry? entry=null,Exception? error=null)=>Trace?.Invoke(new(batchId,step,entry?.Id,entry?.Sequence,progress.Issued,clipboard?.Sequence??0,error));
        async Task Report()
        {
            if(persist is not null)await persist(progress);
            report(progress);
        }
        try {
            clipboard=services.Clipboard(owner);
            // A delayed-rendering producer can block GetClipboardData. Keep
            // that wait off the UI/input-hook thread so emergency input stays live.
            for(int attempt=0;;attempt++)try {await Task.Run(()=>clipboard.SaveOriginal(),token);break;}
                catch(ExternalException) when(attempt<30) {await services.Delay(50,token);}
            for(int i=startIndex;i<entries.Count;i++) {
                current=entries[i];phase="Decode";token.ThrowIfCancellationRequested();Note("Decode",entries[i]);
                services.CheckFocus(expected);
                var picture=await Task.Run(()=>ClipboardImageCodec.DecodePng(read(entries[i])),token);
                phase="Publish";token.ThrowIfCancellationRequested();Note("PublishStart",entries[i]);
                services.CheckFocus(expected);await Retry(()=>clipboard.Publish(picture,expected.Process,entries[i].Id),token);HasPublished=true;Published?.Invoke();Note("Published",entries[i]);
                token.ThrowIfCancellationRequested();services.CheckFocus(expected);
                // Persist the attempt BEFORE injecting; a crash may leave acceptance
                // uncertain, so this batch ID must never be automatically replayed.
                phase="PreparationReceipt";progress.Prepared=i+1;progress.Detail=$"Paste command {i+1}/{entries.Count} prepared; acceptance unknown.";await Report();
                token.ThrowIfCancellationRequested();
                // Receipt persistence and other processes can run between Publish
                // and injection. Verify the exact locally readable publication,
                // not just the owner's HWND, immediately before dispatch.
                phase="Ready";services.CheckFocus(expected);
                await Retry(()=> {if(!clipboard.Owns)throw new InvalidOperationException("Clipboard publication changed before Paste; no command issued.");clipboard.PasteWillBeIssued();},token);
                token.ThrowIfCancellationRequested();services.CheckFocus(expected);Note("Ready",entries[i]);
                checkLease?.Invoke();phase="Inject";nativeStarted=true;services.Paste();nativeStarted=false;
                // Clipboard notifications can run while the issued receipt is being saved.
                // Only a successfully returned final dispatch can enter this state.
                AllIssued=i==entries.Count-1;
                phase="IssuedReceipt";progress.Issued=i+1;progress.Detail=$"Pasting: {i+1}/{entries.Count}. Application acceptance unverified.";await Report();
                Note("PasteIssued",entries[i]);Note("Advance",entries[i]);
                long started=services.Now();
                bool final=i==entries.Count-1;
                while(services.Now()-started<(final?Math.Max(delay,FinalImageGraceMs):delay)) {
                    await services.Delay(50,token);
                    // All commands have been issued after the last Paste. New
                    // focus/input/clipboard content cannot affect FIFO anymore.
                    // Retain the grace period, then skip cleanup if ownership changed.
                    if(final)continue;
                    phase="WaitFocus";services.CheckFocus(expected);
                    phase="WaitOwnership";if(!clipboard.Owns)throw new InvalidOperationException("External clipboard copy detected. New content preserved.");
                    // GetLastInputInfo includes injected input and ordinary mouse
                    // movement. It cannot distinguish cancellation from our own
                    // forwarding. Focus/session/target and explicit token changes
                    // remain authoritative cancellation signals.
                }
                if(clipboard.TargetRead)progress.Read++; // Diagnostic only; never an upload acknowledgment.
            }
            try {
                phase="Cleanup";Note("CleanupStart",entries[^1]);
                bool cleared=false;await Retry(()=>cleared=clipboard.ClearFinal(),token);
                progress.Cleanup=cleared?"Cleared":"PreservedNewer";if(cleared)Cleaned?.Invoke();
                Note(progress.Cleanup,entries[^1]);
            } catch(ExternalException e) {progress.Cleanup="BusyPreserved";Note(progress.Cleanup,current,e);}
              catch(Exception e) when(e is not OperationCanceledException) {progress.Cleanup="FailedPreserved";Note(progress.Cleanup,current,e);}
            progress.State="Completed";progress.Detail="Delivery sequence completed. Application acceptance unverified.";
            if(progress.Cleanup is "BusyPreserved" or "FailedPreserved")progress.Detail+=" Clipboard cleanup unavailable; final image may remain.";
        } catch(OperationCanceledException) {Note("Cancelled-"+phase,current);if(!nativeStarted)progress.Prepared=progress.Issued;progress.State=nativeStarted||progress.Issued>startIndex?"Uncertain":"Cancelled";progress.Detail="Batch cancelled. Already issued paste commands cannot be undone. Collection retained.";}
          catch(Exception e) {Note("Failure-"+phase,current,e);if(!nativeStarted)progress.Prepared=progress.Issued;progress.State=nativeStarted||progress.Issued>startIndex?"Uncertain":"Failed";progress.Detail="Paste failed: collection retained. "+e.Message;}
        finally {
            // Never restore stale clipboard content. Cleanup only removes our
            // exact marked final publication after the grace period.
            clipboard?.Dispose();clipboard=null;cancel?.Dispose();cancel=null;
        }
        Note(progress.State);await Report();return progress;
    }
    private async Task Retry(Action action,CancellationToken ct)
    {
        for(int n=0;;n++)try {ct.ThrowIfCancellationRequested();action();return;}catch(ExternalException) when(n<30) {await services.Delay(50,ct);}
    }
    internal void Cancel() {cancel?.Cancel();}
    internal void Stop()
    {
        cancel?.Cancel();
    }
}
internal sealed record BatchTrace(string? BatchId,string Step,string? ScreenshotId,long? CaptureSequence,int Issued,uint ClipboardSequence,Exception? Error);

// Test seam: safe tests replace every native focus/input/clipboard operation.
// Production uses the same sequential delivery loop with these native defaults.
internal sealed class BatchServices
{
    internal Func<nint,IBatchClipboard> Clipboard {get;init;}=owner=>new BatchClipboard(owner);
    internal Action<BatchFocus> CheckFocus {get;init;}=expected=> {if(!Native.InteractiveDesktop()||BatchEnvironment.Focus()!=expected)throw new InvalidOperationException("Destination focus/session changed. Remaining paste commands cancelled.");};
    // Retained for fault-injection tests proving timestamps are NOT consulted.
    internal Func<uint> InputTime {get;init;}=()=>0;
    internal Action Paste {get;init;}=()=>Native.ShortcutKeys(ShortcutAction.Paste);
    internal Func<long> Now {get;init;}=()=>Environment.TickCount64;
    internal Func<int,CancellationToken,Task> Delay {get;init;}=Task.Delay;
}

