using System.Security.Cryptography;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

// Encrypted temporary collection/cache files. Only exact GUID-owned files are
// deleted by Clear. Unknown files are never enumerated for cleanup.
internal sealed class ScreenshotVault
{
    private readonly string folder;
    private readonly object sync=new();
    internal ScreenshotVault(string folder)
    {
        this.folder=Path.GetFullPath(folder);Directory.CreateDirectory(this.folder);
        // Startup-only recovery: no capture worker exists yet. Our encrypted
        // ownership index identifies blobs orphaned by a crash after Clear.
        var retained=Load().StoredEntries().Select(e=>e.Id).ToHashSet();Delete(OwnedImages().Where(id=>!retained.Contains(id)).ToArray());
    }
    private string ImagePath(string id) {if(!Guid.TryParse(id,out _))throw new InvalidDataException("Invalid capture ID");return Path.Combine(folder,Guid.Parse(id).ToString("D")+".image.dpapi");}
    internal CollectionState Load()
    {
        lock(sync) {
            string path=Path.Combine(folder,"collection.dpapi");if(!File.Exists(path))return new();
            var json=Protection.Unprotect(File.ReadAllBytes(path));var state=JsonSerializer.Deserialize<CollectionState>(json)??throw new InvalidDataException("Empty screenshot journal.");
            using var document=JsonDocument.Parse(json);
            if(!document.RootElement.TryGetProperty(nameof(CollectionState.UseScreenshots),out _)) {state.UseScreenshots=state.Entries.Count>0;state.LastCaptureSequence=state.Entries.Select(e=>e.Sequence).DefaultIfEmpty().Max();}
            ScreenshotCollection.Validate(state);return state;
        }
    }
    internal void Save(CollectionState state)
    {
        byte[] json=JsonSerializer.SerializeToUtf8Bytes(state);
        lock(sync) {
            string pendingPath=Path.Combine(folder,"pending-delete.dpapi");
            var pending=File.Exists(pendingPath)?JsonSerializer.Deserialize<List<string>>(Protection.Unprotect(File.ReadAllBytes(pendingPath)))??[]:[];
            string statePath=Path.Combine(folder,"collection.dpapi");
            if(File.Exists(statePath))pending.AddRange(Load().StoredEntries().Select(e=>e.Id).Except(state.StoredEntries().Select(e=>e.Id)));
            pending=pending.Distinct().ToList();
            if(pending.Count>0)Atomic(pendingPath,Protection.Protect(JsonSerializer.SerializeToUtf8Bytes(pending)));
            Atomic(statePath,Protection.Protect(json));
            // Crash-safe exact-ID cleanup: only IDs removed from our own journal.
            var removed=pending.Except(state.StoredEntries().Select(e=>e.Id)).ToArray();Delete(removed);
            if(pending.Count>0)Atomic(pendingPath,Protection.Protect(JsonSerializer.SerializeToUtf8Bytes(pending.Except(removed).ToArray())));
        }
    }
    internal void SaveImage(ScreenshotEntry entry,byte[] png,int budgetMiB,IEnumerable<ScreenshotEntry> known)
    {
        ClipboardImages.PngDimensions(png);
        if(known.Where(e=>e.Id!=entry.Id).Sum(e=>(long)e.Bytes)+png.Length>(long)budgetMiB*1024*1024)throw new InvalidOperationException("Screenshot cache budget reached. No existing image was discarded.");
        lock(sync) {
            // Active and one recovery batch each have their own bounded pool.
            var active=Load().Entries.Concat(known).Select(e=>e.Id).Distinct();
            long stored=active.Where(id=>id!=entry.Id).Select(ImagePath).Where(File.Exists).Sum(p=>new FileInfo(p).Length);
            if(stored+png.Length+1024>(long)budgetMiB*1024*1024)throw new InvalidOperationException("Encrypted screenshot cache budget reached; existing images preserved.");
            var owned=OwnedImages();if(!owned.Contains(entry.Id)) {owned.Add(entry.Id);SaveOwnedImages(owned);}
            Atomic(ImagePath(entry.Id),Protection.Protect(png));
        }
    }
    internal bool Has(string id) {lock(sync)return File.Exists(ImagePath(id));}
    internal byte[] Read(ScreenshotEntry entry)
    {
        lock(sync) {
            var data=Protection.Unprotect(File.ReadAllBytes(ImagePath(entry.Id)));
            ClipboardImages.PngDimensions(data);
            if(entry.Hash.Length>0&&Convert.ToHexString(SHA256.HashData(data))!=entry.Hash)throw new InvalidDataException("Stored screenshot checksum mismatch.");return data;
        }
    }
    internal void Delete(IEnumerable<string> ids)
    {
        lock(sync) {var remove=ids.ToHashSet();if(remove.Count==0)return;foreach(string id in remove) {string path=ImagePath(id);if(File.Exists(path))File.Delete(path);if(File.Exists(path+".tmp"))File.Delete(path+".tmp");}SaveOwnedImages(OwnedImages().Where(id=>!remove.Contains(id)).ToList());}
    }
    private List<string> OwnedImages() {string p=Path.Combine(folder,"owned-images.dpapi");return File.Exists(p)?JsonSerializer.Deserialize<List<string>>(Protection.Unprotect(File.ReadAllBytes(p)))??throw new InvalidDataException("Invalid owned-image index."):[];}
    private void SaveOwnedImages(List<string> ids)=>Atomic(Path.Combine(folder,"owned-images.dpapi"),Protection.Protect(JsonSerializer.SerializeToUtf8Bytes(ids)));
    internal void SaveReceipt(string batchId,BatchProgress progress)
    {
        if(!Guid.TryParse(batchId,out _))throw new InvalidDataException("Invalid batch ID");
        lock(sync) {
            var receipts=LoadReceipts();receipts[batchId]=progress;
            while(receipts.Count>64)receipts.Remove(receipts.Keys.First(k=>k!=batchId));
            Atomic(Path.Combine(folder,"receipts.dpapi"),Protection.Protect(JsonSerializer.SerializeToUtf8Bytes(receipts)));
        }
    }
    internal BatchProgress? Receipt(string batchId)
    {
        if(!Guid.TryParse(batchId,out _))throw new InvalidDataException("Invalid batch ID");
        lock(sync)return LoadReceipts().GetValueOrDefault(batchId);
    }
    private Dictionary<string,BatchProgress> LoadReceipts() {string path=Path.Combine(folder,"receipts.dpapi");return File.Exists(path)?JsonSerializer.Deserialize<Dictionary<string,BatchProgress>>(Protection.Unprotect(File.ReadAllBytes(path)))??throw new InvalidDataException("Invalid delivery receipts."):[];}
    private static void Atomic(string path,byte[] bytes)
    {
        string tmp=path+".tmp";using(var file=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None)){file.Write(bytes);file.Flush(true);}File.Move(tmp,path,true);
    }
}
