using System.Security.Cryptography;
using System.Text.Json;

namespace DeskBridge.Core;

public sealed record ScreenshotEntry
{
    public string Id {get;init;}=Guid.NewGuid().ToString();
    public long Sequence {get;init;}
    public string Device {get;init;}="";
    public string SourceProfile {get;init;}="";
    public DateTime StartedUtc {get;init;}=DateTime.UtcNow;
    public string State {get;set;}="Pending";
    public string Error {get;set;}="";
    public string Hash {get;set;}="";
    public int Bytes {get;set;}
    public int Width {get;set;}
    public int Height {get;set;}
}
public sealed record CollectionBatch
{
    public string Id {get;init;}=Guid.NewGuid().ToString();
    public bool Remote {get;init;}
    public string Target {get;init;}="";
    public string TargetProfile {get;init;}="";
    public List<string> Entries {get;init;}=[];
    public string State {get;set;}="Waiting";
    public string Detail {get;set;}="Waiting for captures";
    public int Issued {get;set;}
    public int Prepared {get;set;}
    public int Read {get;set;}
    public bool Dispatched {get;set;}
    public int StartIndex {get;init;}
    public bool ReceiptConfirmed {get;set;}
}
public sealed record CollectionRecovery
{
    public string BatchId {get;init;}="";
    public DateTime CompletedUtc {get;init;}=DateTime.UtcNow;
    public List<ScreenshotEntry> Entries {get;init;}=[];
}
public sealed record CollectionState
{
    public string AuthoritySession {get;set;}="";
    public long StateRevision {get;set;}
    public string Origin {get;set;}="Fresh";
    public int CapturedCount=>Entries.Count(e=>e.State=="Captured");
    public int PendingCount=>Entries.Count(e=>e.State=="Pending");
    public int FailedCount=>Entries.Count(e=>e.State=="Failed");
    public string CollectionId {get;set;}=Guid.NewGuid().ToString();
    public long HighWater {get;set;}
    public List<ScreenshotEntry> Entries {get;set;}=[];
    public CollectionBatch? Batch {get;set;}
    public bool Enabled {get;set;}=true;
    public int Limit {get;set;}=15;
    public int BudgetMiB {get;set;}=256;
    public int PasteDelayMs {get;set;}=1000;
    public bool AutoClear {get;set;}=true;
    public CollectionRecovery? Recovery {get;set;}
    public string? RetryFromId {get;set;}
    public bool UseScreenshots {get;set;}
    public long LastCaptureSequence {get;set;}
    public IEnumerable<ScreenshotEntry> StoredEntries()=>Entries.Concat(Recovery?.Entries??[]).DistinctBy(e=>e.Id);
}
public sealed class ScreenshotCollection
{
    public const int MaxCount=20;
    public const int ProtocolVersion=8;
    public CollectionState State {get;}
    private long sequence;
    public ScreenshotCollection(CollectionState? state=null)
    {
        State=state??new();sequence=Math.Max(State.HighWater,State.Entries.Select(e=>e.Sequence).DefaultIfEmpty().Max());
    }
    // Persist the returned high-water mark before installing input hooks. Reserving
    // a large block avoids disk IO in a hook and prevents sequence reuse on restart.
    public void StartSession()
    {
        State.AuthoritySession=Guid.NewGuid().ToString();State.StateRevision=0;
        if(State.Entries.Count>0)State.Origin="Restart";
        ExpireRecovery(DateTime.UtcNow);
        sequence=Math.Max(sequence,State.HighWater);State.HighWater=checked(sequence+1_000_000);
        foreach(var entry in State.Entries.Where(e=>e.State=="Pending")) {entry.State="Failed";entry.Error="Capture interrupted before restart; waiting for cached result.";}
        if(State.Batch is {State:"Attempted"} old&&old.Issued==old.Entries.Count) {old.State="Completed";old.ReceiptConfirmed=true;old.Detail="Previous delivery sequence completed; application acceptance unverified.";}
        if(State.Batch is {State:"Waiting" or "Staging" or "Pasting"} batch) {batch.State="Uncertain";batch.Detail="Restart interrupted delivery; no automatic retry.";}
    }
    public bool Busy=>State.Batch?.State is "Waiting" or "Staging" or "Pasting";
    public ScreenshotEntry Reserve(string device)=>Reserve(device,"");
    public ScreenshotEntry Reserve(string device,string sourceProfile)
    {
        if(!State.Enabled)throw new InvalidOperationException("Screenshot collection is disabled.");
        if(Busy)throw new InvalidOperationException("A batch is pending. Cancel it before capturing more screenshots.");
        if(State.Entries.Count>=State.Limit)throw new InvalidOperationException($"Screenshots: {State.Entries.Count}/{State.Limit}. Clear the collection before capturing more.");
        if(sequence>=State.HighWater)throw new InvalidOperationException("Sequence reservation exhausted; restart DeskBridge safely.");
        var entry=new ScreenshotEntry {Sequence=++sequence,Device=device,SourceProfile=sourceProfile};State.Entries.Add(entry);State.UseScreenshots=true;State.LastCaptureSequence=entry.Sequence;return entry;
    }
    public ScreenshotEntry? Find(string id)=>State.Entries.FirstOrDefault(e=>e.Id==id);
    public bool Complete(string id,byte[] png)
    {
        var entry=Find(id)??throw new InvalidOperationException("Capture no longer belongs to this collection.");
        var size=ClipboardImages.PngDimensions(png);string hash=Convert.ToHexString(SHA256.HashData(png));
        if(entry.State=="Captured") {if(entry.Hash!=hash)throw new InvalidDataException("Conflicting duplicate screenshot.");return false;}
        long used=State.Entries.Where(e=>e.Id!=id).Sum(e=>(long)e.Bytes);
        if(used+png.Length>(long)State.BudgetMiB*1024*1024)throw new InvalidOperationException("Collection storage/memory budget reached; screenshot retained as a failed slot.");
        entry.State="Captured";entry.Error="";entry.Bytes=png.Length;entry.Width=size.Width;entry.Height=size.Height;entry.Hash=hash;return true;
    }
    public void Fail(string id,string error)
    {
        if(Find(id) is {State:not "Captured"} entry) {entry.State="Failed";entry.Error=error;}
    }
    public CollectionBatch? RequestBatch(bool remote,string target="",string targetProfile="")
    {
        if(State.Entries.Count==0)return null;
        if(Busy)throw new InvalidOperationException("A batch is active. Cancel Batch before retrying.");
        var ordered=State.Entries.OrderBy(e=>e.Sequence).Select(e=>e.Id).ToList();int offset=0;
        if(State.RetryFromId is {} selected) {
            offset=ordered.IndexOf(selected);if(offset<0)throw new InvalidOperationException("Retry selection is no longer available.");
        } else if(State.Batch is {} previous) {
            if(previous.TargetProfile.Length>0&&previous.TargetProfile!=targetProfile)throw new InvalidOperationException("Mac account changed. Review delivery and explicitly Set retry point before retargeting this batch.");
            if(!previous.Entries.SequenceEqual(ordered.Take(previous.Entries.Count)))throw new InvalidOperationException("Collection changed; choose a retry point in Settings.");
            if(previous.Remote&&previous.Dispatched&&!previous.ReceiptConfirmed)throw new InvalidOperationException("Delivery outcome uncertain. Reconnect to check its receipt, or choose Set retry point in Settings.");
            if(previous.Prepared>previous.Issued)throw new InvalidOperationException("One paste may have been partially issued. Review it and choose Set retry point in Settings.");
            offset=previous.Issued;
            if(offset>0&&(previous.Remote!=remote||previous.Target.Length>0&&previous.Target!=target))throw new InvalidOperationException("Previous attempt targeted the other computer. Choose Set retry point to intentionally retarget it.");
            if(offset>=ordered.Count)throw new InvalidOperationException("All paste commands were previously issued. Use Set retry point to intentionally paste again, or Restore Last Batch after clearing.");
        }
        var batch=new CollectionBatch {Remote=remote,Target=target,TargetProfile=targetProfile,Entries=ordered,StartIndex=offset,Issued=offset,Prepared=offset,ReceiptConfirmed=!remote};State.Batch=batch;State.RetryFromId=null;return batch;
    }
    public void ArmRetry(string id)
    {
        if(Busy)throw new InvalidOperationException("Cancel Batch first.");
        if(Find(id) is null)throw new InvalidOperationException("Screenshot no longer exists.");State.RetryFromId=id;State.UseScreenshots=true;
    }
    public bool ApplyProgress(string id,BatchProgress progress)
    {
        if(State.Batch is not {} b||b.Id!=id)return false;
        if(progress.Issued<b.StartIndex||progress.Issued>b.Entries.Count||progress.Prepared<0||progress.Prepared>b.Entries.Count||progress.Read<0||progress.Read>progress.Issued||progress.Detail.Length>2000)throw new InvalidDataException("Invalid batch progress.");
        if(progress.State is not ("Pasting" or "Completed" or "Attempted" or "Failed" or "Cancelled" or "Uncertain"))throw new InvalidDataException("Invalid batch state.");
        bool cancelled=b.State is "Cancelled" or "Uncertain",terminal=!IsActive(progress.State);
        // Late progress cannot revive a cancelled operation or a completed operation.
        if(b.State=="Completed")return false;
        b.Issued=Math.Max(b.Issued,progress.Issued);b.Prepared=terminal?Math.Max(b.Issued,progress.Prepared):Math.Max(b.Prepared,progress.Prepared);b.Read=Math.Max(b.Read,progress.Read);
        if(terminal)b.ReceiptConfirmed=true;
        if(cancelled) {if(b.Prepared>0||b.Dispatched)b.State="Uncertain";return false;}
        if(progress.State=="Completed"&&b.Issued!=b.Entries.Count)throw new InvalidDataException("Incomplete delivery cannot complete.");
        b.State=progress.State;b.Detail=progress.Detail;return b.State=="Completed";
    }
    public static bool IsActive(string state)=>state is "Waiting" or "Staging" or "Pasting";
    public bool ReconcileReceipt(string id,BatchProgress progress)
    {
        if(State.Batch is not {} b||b.Id!=id||IsActive(progress.State))throw new InvalidOperationException("A terminal receipt for the previous batch is required.");
        // A deliberate receipt query (or durable startup receipt) can resolve a
        // lost completion report. Unsolicited late progress never does this.
        if(progress.State=="Completed"&&progress.Issued==b.Entries.Count) {
            string oldState=b.State;b.State="Pasting";
            try {return ApplyProgress(id,progress);}catch {b.State=oldState;throw;}
        }
        return ApplyProgress(id,progress);
    }
    public bool ExpireRemoteProgress(long now,long lastProgress)
    {
        if(State.Batch is not {Remote:true,State:"Pasting",Dispatched:true}||now-lastProgress<=30000)return false;
        Cancel("Surface paste progress timed out; collection retained for retry");return true;
    }
    public bool ResetCompleted()
    {
        if(!State.AutoClear||State.Batch is not {State:"Completed"} b||b.Issued!=State.Entries.Count)return false;
        State.Recovery=new() {BatchId=b.Id,Entries=State.Entries.Select(e=>e with {}).ToList()};Clear();return true;
    }
    public void RestoreLast()
    {
        ExpireRecovery(DateTime.UtcNow);
        if(Busy||State.Entries.Count>0)throw new InvalidOperationException("Clear the active collection before restoring the last batch.");
        if(State.Recovery is not {} recovery)throw new InvalidOperationException("No recent completed batch is available.");
        State.Entries=recovery.Entries.Select(e=>e with {}).ToList();State.Batch=null;State.RetryFromId=null;State.CollectionId=Guid.NewGuid().ToString();State.UseScreenshots=true;State.Origin="Recovery";
    }
    public bool ExpireRecovery(DateTime now)
    {
        if(State.Recovery is {} r&&now-r.CompletedUtc>TimeSpan.FromHours(24)) {State.Recovery=null;return true;}return false;
    }
    public bool Ready(CollectionBatch batch)
    {
        foreach(string id in batch.Entries) {
            var e=Find(id)??throw new InvalidOperationException("Batch references a removed screenshot.");
            if(e.State=="Failed")throw new InvalidOperationException($"Capture #{e.Sequence} failed: {e.Error}. Later images will not be skipped.");
            if(e.State!="Captured")return false;
        }
        return true;
    }
    public void Cancel(string reason)
    {
        if(State.Batch is {} b && Busy) {b.State=b.Prepared>0||b.Issued>0||b.Dispatched?"Uncertain":"Cancelled";b.Detail=reason+" Collection retained; no automatic retry.";}
    }
    public void Clear()
    {
        if(Busy)throw new InvalidOperationException("Cancel the active batch first.");
        State.Entries.Clear();State.Batch=null;State.RetryFromId=null;State.CollectionId=Guid.NewGuid().ToString();State.UseScreenshots=false;State.Origin="Fresh";
    }
    public static void Validate(CollectionState state)
    {
        if(state.StoredEntries().Any(e=>e.SourceProfile.Length>0&&!Guid.TryParse(e.SourceProfile,out _))||state.Batch is {} profileBatch&&profileBatch.TargetProfile.Length>0&&!Guid.TryParse(profileBatch.TargetProfile,out _))throw new InvalidDataException("Invalid Mac account provenance");
        if(state.StateRevision<0||state.AuthoritySession.Length>0&&!Guid.TryParse(state.AuthoritySession,out _)||state.Origin is not ("Fresh" or "Restart" or "Recovery"))throw new InvalidDataException("Invalid collection provenance.");
        if(!Guid.TryParse(state.CollectionId,out _)||state.Entries.Count>MaxCount||state.Limit is <1 or >MaxCount||state.BudgetMiB is <64 or >1024||state.PasteDelayMs is <500 or >10000)throw new InvalidDataException("Invalid collection state.");
        if(state.Entries.Any(e=>!Guid.TryParse(e.Id,out _)||e.Sequence<=0||e.Device.Length>100||e.Error.Length>1000||e.State is not ("Pending" or "Captured" or "Failed")||e.Bytes is <0 or >ClipboardImages.MaxEncodedBytes)||state.Entries.Select(e=>e.Id).Distinct().Count()!=state.Entries.Count||state.Entries.Select(e=>e.Sequence).Distinct().Count()!=state.Entries.Count)throw new InvalidDataException("Invalid screenshot entries.");
        if(state.Batch is {} b&&(!Guid.TryParse(b.Id,out _)||b.Entries.Count>MaxCount||b.Entries.Distinct().Count()!=b.Entries.Count||b.Entries.Any(id=>!state.Entries.Any(e=>e.Id==id))||b.Issued<0||b.Issued>b.Entries.Count||b.Read<0||b.Read>b.Issued||b.Detail.Length>2000))throw new InvalidDataException("Invalid batch journal.");
        if(state.Recovery is {} r&&(!Guid.TryParse(r.BatchId,out _)||r.Entries.Count is <1 or >MaxCount||r.Entries.Any(e=>e.State!="Captured"||!Guid.TryParse(e.Id,out _)||e.Bytes>ClipboardImages.MaxEncodedBytes)||r.Entries.Select(e=>e.Id).Distinct().Count()!=r.Entries.Count))throw new InvalidDataException("Invalid recovery batch.");
        if(state.Batch is {} batch&&(batch.StartIndex<0||batch.StartIndex>=batch.Entries.Count||batch.Prepared<0||batch.Prepared>batch.Entries.Count))throw new InvalidDataException("Invalid retry progress.");
    }
}

public static class CollectionWire
{
    public static Packet State(CollectionState state)=>new() {Kind="collection-state",Id=state.CollectionId,Text=JsonSerializer.Serialize(state)};
    public static IEnumerable<Packet> Image(byte[] png,ScreenshotEntry entry,string collectionId)
    {
        foreach(var p in ClipboardImages.Packets(png,entry.Width,entry.Height,entry.Sequence))yield return p with {Kind="collection-"+p.Kind,Id=entry.Id,Text=p.Kind=="image-start"?collectionId:null};
    }
    public static Packet BaseImage(Packet p)=>p with {Kind=p.Kind[11..]};
}

public sealed class BatchProgress
{
    public string Cleanup {get;set;}="";
    public string State {get;set;}="Pasting";
    public int Issued {get;set;}
    public int Prepared {get;set;}
    public int Read {get;set;}
    public string Detail {get;set;}="";
}
