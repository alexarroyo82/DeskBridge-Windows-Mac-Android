using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge;

internal static class BatchFeatureTests
{
    private sealed class FakeClipboard : IBatchClipboard
    {
        public bool Owns {get;set;}=true;
        public bool TargetRead {get;set;}
        public bool OtherRead {get;set;}
        internal bool ReadOnPaste=true,WriteFails,Restored,Disposed;
        internal int Writes,Clears,ClearLocks;
        internal List<string> Hashes=[];
        internal Action? BeforeSave;
        public void SaveOriginal() {BeforeSave?.Invoke();}
        public void Publish(ClipboardPicture p,uint process,string? screenshotId=null) {if(WriteFails)throw new InvalidOperationException("Injected clipboard write failure");Owns=true;Writes++;Hashes.Add(p.Fingerprint);TargetRead=false;}
        public bool ClearFinal() {if(ClearLocks-->0)throw new ExternalException("Controlled lock");if(!Owns)return false;Clears++;return true;}
        public void PasteWillBeIssued() {TargetRead=ReadOnPaste;}
        public bool Restore() {Restored=Owns;return Owns;}
        public bool RenderMessage(int m,nint p)=>false;
        public void Dispose() {Disposed=true;}
    }
    internal static void Run(Action<string,Action> test,string scratch)
    {
        static void Check(bool ok) {if(!ok)throw new Exception("Batch assertion failed");}
        byte[] pixels=Enumerable.Range(0,16*12*4).Select(i=>(byte)i).ToArray();for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
        var picture=ClipboardImageCodec.FromPixels((16,12,pixels));
        List<ScreenshotEntry> Entries(int count)=>Enumerable.Range(1,count).Select(i=>new ScreenshotEntry {Sequence=i,Device=i%2==0?"Client":"Host",State="Captured"}).ToList();
        void Scenario(string name,int count,Action<FakeClipboard,BatchDelivery>? step,Action<BatchProgress,FakeClipboard,int> verify,bool read=true,bool failure=false,bool focusFail=false,bool inputChange=false,bool reportFail=false)
        {
            test(name,()=> {
                var clip=new FakeClipboard {ReadOnPaste=read,WriteFails=failure};long now=0;int pastes=0;BatchDelivery? delivery=null;var reads=new List<long>();bool reportRejected=false;
                var services=new BatchServices {
                    Clipboard=_=>clip,CheckFocus=_=> {if(focusFail)throw new InvalidOperationException("Focus moved");},InputTime=()=>inputChange&&now>400?2u:1u,
                    Paste=()=>{pastes++;step?.Invoke(clip,delivery!);},Now=()=>now,Delay=(ms,ct)=> {ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;}
                };
                delivery=new(0,services);BatchProgress result;var context=SynchronizationContext.Current;
                try {SynchronizationContext.SetSynchronizationContext(null);result=delivery.Run(Entries(count),e=> {reads.Add(e.Sequence);return picture.Png;},500,default,p=> {if(reportFail&&p.Prepared>0&&!reportRejected) {reportRejected=true;throw new IOException("Receipt persistence rejected");}},default).GetAwaiter().GetResult();}
                finally {SynchronizationContext.SetSynchronizationContext(context);}
                Check(!delivery.Running&&clip.Disposed);Check(reads.SequenceEqual(reads.Order()));verify(result,clip,pastes);
            });
        }
        Scenario("Single image uses publication and one Paste without requiring acceptance acknowledgment",1,null,(p,c,n)=>Check(n==1&&c.Writes==1&&!c.Restored&&p.Issued==1&&p.Read==1&&p.State=="Completed"));
        Scenario("Three images publish and issue Paste in FIFO order",3,null,(p,c,n)=>Check(n==3&&c.Writes==3&&p.Issued==3&&p.Read==3&&p.State=="Completed"));
        Scenario("Fifteen images complete without blind acceptance claims",15,null,(p,c,n)=>Check(n==15&&c.Writes==15&&p.Issued==15&&p.State=="Completed"));
        Scenario("Clipboard write failure issues no Paste and never restores stale content",3,null,(p,c,n)=>Check(n==0&&p.Issued==0&&p.State=="Failed"&&!c.Restored),failure:true);
        Scenario("Missing target read signal no longer causes timeout or prevents batch completion",3,null,(p,c,n)=>Check(n==3&&p.Issued==3&&p.Read==0&&p.State=="Completed"&&!c.Restored),read:false);
        Scenario("Foreign clipboard copy cancels remaining Paste and preserves new content",3,(c,_)=>c.Owns=false,(p,c,n)=>Check(n==1&&p.State=="Uncertain"&&!c.Restored));
        Scenario("Emergency cancellation during first Paste prevents remaining commands",3,(_,d)=>d.Cancel(),(p,c,n)=>Check(n==1&&p.State=="Uncertain"&&!c.Restored));
        Scenario("Focus mismatch before batch issues no Paste",3,null,(p,c,n)=>Check(n==0&&p.State=="Failed"&&!c.Restored),focusFail:true);
        Scenario("Unrelated session input timestamps cannot cancel a stable-focus batch",3,null,(p,c,n)=>Check(n==3&&p.State=="Completed"&&!c.Restored),inputChange:true);
        Scenario("Receipt write failure before injection is recoverable as known unissued",3,null,(p,c,n)=>Check(n==0&&p.Prepared==0&&p.Issued==0&&p.State=="Failed"&&!c.Restored),reportFail:true);
        Scenario("Completion clears only final publication after grace and never restores stale data",1,null,(p,c,n)=>Check(n==1&&p.State=="Completed"&&!c.Restored&&c.Clears==1&&p.Cleanup=="Cleared"));
        Scenario("New copy during final grace preserves newer content and completes all issued commands",1,(c,_)=>c.Owns=false,(p,c,n)=>Check(n==1&&p.State=="Completed"&&c.Clears==0&&p.Cleanup=="PreservedNewer"));
        Scenario("Temporary cleanup locks retry without replaying Paste",1,(c,_)=>c.ClearLocks=2,(p,c,n)=>Check(n==1&&p.State=="Completed"&&c.Clears==1));
        Scenario("Exhausted cleanup locks preserve data without holding active batch forever",1,(c,_)=>c.ClearLocks=100,(p,c,n)=>Check(n==1&&p.State=="Completed"&&c.Clears==0&&p.Cleanup=="BusyPreserved"));
        test("Final publication survives at least three seconds before cleanup and completion",()=> {
            var clip=new FakeClipboard();long now=0,issuedAt=-1;bool lateRead=false,completed=false;int pastes=0;
            var delivery=new BatchDelivery(0,new BatchServices {Clipboard=_=>clip,CheckFocus=_=>{},InputTime=()=>1,Paste=()=>{pastes++;issuedAt=now;},Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;if(now-issuedAt<BatchDelivery.FinalImageGraceMs)Check(clip.Clears==0&&!completed);if(now-issuedAt==2500)lateRead=clip.Clears==0;return Task.CompletedTask;}});
            var context=SynchronizationContext.Current;
            try {SynchronizationContext.SetSynchronizationContext(null);var p=delivery.Run(Entries(1),_=>picture.Png,500,default,p=>completed=p.State=="Completed",default).GetAwaiter().GetResult();Check(lateRead&&now-issuedAt>=3000&&clip.Clears==1&&completed&&pastes==1&&p.State=="Completed");}
            finally {SynchronizationContext.SetSynchronizationContext(context);}
        });
        test("Encrypted collection journal and PNG survive reopening vault with native dimensions",()=> {
            string path=Path.Combine(scratch,"DeskBridge-collection-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);
            try {var v=new ScreenshotVault(path);var c=new ScreenshotCollection();c.StartSession();var entry=c.Reserve("Client");v.SaveImage(entry,picture.Png,256,c.State.Entries);c.Complete(entry.Id,picture.Png);var b=c.RequestBatch(true)!;b.State="Pasting";v.Save(c.State);v.SaveReceipt(b.Id,new(){Issued=1,State="Uncertain"});
                var reopened=new ScreenshotVault(path);var recovered=new ScreenshotCollection(reopened.Load());recovered.StartSession();Check(recovered.State.Entries.Single().Sequence==entry.Sequence&&recovered.State.Batch!.State=="Uncertain");Check(reopened.Read(entry).SequenceEqual(picture.Png));Check(reopened.Receipt(b.Id)!.Issued==1);Check(!File.ReadAllBytes(Path.Combine(path,entry.Id+".image.dpapi")).SequenceEqual(picture.Png));v.Delete([entry.Id]);Check(!v.Has(entry.Id));
            }finally {foreach(string file in Directory.GetFiles(path))File.Delete(file);Directory.Delete(path);}
        });
        test("Collection and auto-clear default on without altering prior shortcut assignments",()=> {var s=Settings.Parse("{\"Mode\":\"Host\"}"u8.ToArray());Check(s.CollectScreenshots&&s.AutoClearScreenshots&&s.CollectionBudgetMiB==256&&s.BatchPasteDelayMs==1000&&s.CaptureShortcutKey==120&&s.PasteShortcutKey==121);});
        test("Encrypted recovery PNGs survive auto-clear reopen restore and bounded replacement",()=> {
            string path=Path.Combine(scratch,"DeskBridge-recovery-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);
            try {
                var vault=new ScreenshotVault(path);var c=new ScreenshotCollection();c.StartSession();var originals=new List<string>();
                for(int i=0;i<3;i++) {var e=c.Reserve(i%2==0?"Host":"Client");vault.Save(c.State);vault.SaveImage(e,picture.Png,256,c.State.Entries);c.Complete(e.Id,picture.Png);originals.Add(e.Id);}vault.Save(c.State);
                var b=c.RequestBatch(false)!;c.ApplyProgress(b.Id,new(){State="Completed",Issued=3,Prepared=3});c.ResetCompleted();vault.Save(c.State);
                var reopened=new ScreenshotVault(path);var restored=new ScreenshotCollection(reopened.Load());restored.StartSession();Check(restored.State.Entries.Count==0&&restored.State.Recovery!.Entries.All(e=>reopened.Read(e).SequenceEqual(picture.Png)));
                restored.RestoreLast();vault.Save(restored.State);Check(restored.State.Entries.Select(e=>e.Id).SequenceEqual(originals));restored.Clear();vault.Save(restored.State);Check(originals.All(vault.Has));
                var fresh=restored.Reserve("Host");vault.Save(restored.State);vault.SaveImage(fresh,picture.Png,256,restored.State.Entries);restored.Complete(fresh.Id,picture.Png);var next=restored.RequestBatch(false)!;restored.ApplyProgress(next.Id,new(){State="Completed",Issued=1,Prepared=1});restored.ResetCompleted();vault.Save(restored.State);
                Check(originals.All(id=>!vault.Has(id))&&vault.Has(fresh.Id));Check(restored.ExpireRecovery(DateTime.UtcNow.AddHours(25)));vault.Save(restored.State);Check(!vault.Has(fresh.Id));
            } finally {foreach(string file in Directory.GetFiles(path))File.Delete(file);Directory.Delete(path);}
        });
        foreach(bool remote in new[]{false,true})test($"Delivery to simulated {(remote?"Surface":"desktop")} completes clears and keeps native PNG recovery",()=> {
            var collection=new ScreenshotCollection();collection.StartSession();for(int i=0;i<3;i++)collection.Complete(collection.Reserve(i%2==0?"Host":"Client").Id,picture.Png);
            var batch=collection.RequestBatch(remote)!;var clip=new FakeClipboard {ReadOnPaste=false};long now=0;int injected=0;
            var delivery=new BatchDelivery(0,new BatchServices {Clipboard=_=>clip,CheckFocus=_=>{},InputTime=()=>1,Paste=()=>injected++,Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;}});
            var entries=collection.State.Entries.ToArray();var context=SynchronizationContext.Current;
            try {SynchronizationContext.SetSynchronizationContext(null);delivery.Run(entries,_=>picture.Png,500,default,p=> {if(collection.ApplyProgress(batch.Id,p))collection.ResetCompleted();},default).GetAwaiter().GetResult();}
            finally {SynchronizationContext.SetSynchronizationContext(context);}
            Check(injected==3&&collection.State.Entries.Count==0&&collection.State.Recovery!.Entries.Count==3&&clip.Hashes.All(h=>h==picture.Fingerprint));
        });
        test("Resumed production loop issues only the unissued suffix in order",()=> {
            var entries=Entries(3);var seen=new List<long>();var clip=new FakeClipboard {ReadOnPaste=false};long now=0;int injected=0;
            var delivery=new BatchDelivery(0,new BatchServices {Clipboard=_=>clip,CheckFocus=_=>{},InputTime=()=>1,Paste=()=>injected++,Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;}});
            BatchProgress result;var context=SynchronizationContext.Current;
            try {SynchronizationContext.SetSynchronizationContext(null);result=delivery.Run(entries,e=>{seen.Add(e.Sequence);return picture.Png;},500,default,_=>{},default,1).GetAwaiter().GetResult();}
            finally {SynchronizationContext.SetSynchronizationContext(context);}
            Check(injected==2&&seen.SequenceEqual(new long[]{2,3})&&result.Issued==3&&result.State=="Completed");
        });
        test("Preparation is distinct from foreign copy after publication",()=> {
            var clip=new FakeClipboard {Owns=false,ReadOnPaste=false};long now=0;bool before=false,after=false;BatchDelivery? delivery=null;
            clip.BeforeSave=()=>before=delivery!.Running&&!delivery.HasPublished&&!delivery.ExternalClipboardChange;
            delivery=new(0,new BatchServices {Clipboard=_=>clip,CheckFocus=_=>{},InputTime=()=>1,Paste=()=>{clip.Owns=false;after=delivery!.ExternalClipboardChange;delivery.Cancel();},Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;}});
            var context=SynchronizationContext.Current;
            try {SynchronizationContext.SetSynchronizationContext(null);var p=delivery.Run(Entries(1),_=>picture.Png,500,default,_=>{},default).GetAwaiter().GetResult();Check(before&&after&&p.State=="Uncertain"&&!clip.Restored);}
            finally {SynchronizationContext.SetSynchronizationContext(context);}
        });
    }
}


