using DeskBridge.Core;

namespace DeskBridge;

internal static class BatchReliabilityTests
{
    private sealed class Clipboard : IBatchClipboard
    {
        internal bool Owned=true;
        internal ClipboardPicture? Current;
        internal int Clears;
        internal int PublishLocks,ReadyLocks,ReadyChecks;
        internal string? fingerprint;
        internal Action? BeforePublish;
        public bool Owns=>Owned;
        public bool TargetRead=>false;
        public bool OtherRead=>false;
        public void SaveOriginal() { }
        public void Publish(ClipboardPicture image,uint process,string? screenshotId=null) {BeforePublish?.Invoke();if(PublishLocks-->0)throw new System.Runtime.InteropServices.ExternalException("Controlled publication lock");Current=image;fingerprint=image.Fingerprint;Owned=true;}
        public void PasteWillBeIssued() {ReadyChecks++;if(ReadyLocks-->0)throw new System.Runtime.InteropServices.ExternalException("Controlled readiness lock");if(!Owned||Current?.Fingerprint!=fingerprint)throw new InvalidOperationException("Controlled publication identity mismatch");}
        public bool ClearFinal() {if(!Owned)return false;Current=null;Clears++;return true;}
        public bool Restore()=>true;
        public bool RenderMessage(int m,nint p)=>false;
        public void Dispose() { }
    }
    internal static void Run(Action<string,Action> test)
    {
        static void Check(bool ok,string detail) {if(!ok)throw new Exception(detail);}
        static ClipboardPicture Picture(int value)=>ClipboardImageCodec.FromPixels((4,3,Enumerable.Range(0,12).SelectMany(_=>new byte[]{(byte)value,40,50,255}).ToArray()));
        static BatchProgress Run(BatchDelivery delivery,List<ScreenshotEntry> entries,Action<BatchProgress>? report=null)
        {
            var context=SynchronizationContext.Current;
            try {SynchronizationContext.SetSynchronizationContext(null);return delivery.Run(entries,e=>Picture((int)e.Sequence).Png,1000,default,report??(_=>{}),default).GetAwaiter().GetResult();}
            finally {SynchronizationContext.SetSynchronizationContext(context);}
        }
        static List<ScreenshotEntry> Entries(int count)=>Enumerable.Range(1,count).Select(i=>new ScreenshotEntry {Sequence=i,Device="Host",State="Captured"}).ToList();
        foreach(int count in new[]{1,2})test($"Clipboard changes while issued receipt is pending ({count} images)",()=> {
            var clip=new Clipboard();long now=0;int pastes=0;
            var services=new BatchServices {Clipboard=_=>clip,CheckFocus=_=>{},InputTime=()=>1,
                Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;},Paste=()=>pastes++};
            var delivery=new BatchDelivery(0,services);
            async Task Persist(BatchProgress progress) {
                if(progress.State!="Pasting" || progress.Issued!=1 || progress.Prepared!=1)return;
                await Task.Yield(); // A clipboard notification can run while the issued receipt is persisted.
                clip.Owned=false;
                if(!delivery.AllIssued)delivery.Cancel();
            }
            var context=SynchronizationContext.Current;
            try {
                SynchronizationContext.SetSynchronizationContext(null);
                var result=delivery.Run(Entries(count),e=>Picture((int)e.Sequence).Png,1000,default,_=>{},default,persist:Persist).GetAwaiter().GetResult();
                Check(pastes==1 && (count==1?result.State=="Completed"&&result.Cleanup=="PreservedNewer":result.State=="Uncertain"),
                    $"Issued={pastes}; state={result.State}; cleanup={result.Cleanup}");
            } finally {SynchronizationContext.SetSynchronizationContext(context);}
        });
        test("REPRO: unrelated last-input timestamp changes must not abort a same-focus batch after image one",()=> {
            var clipboard=new Clipboard();long now=0;List<int> received=[];
            var services=new BatchServices {Clipboard=_=>clipboard,CheckFocus=_=>{},InputTime=()=>now>400?2u:1u,Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;},Paste=()=>received.Add(clipboard.Current!.Pixels[0])};
            var result=Run(new(0,services),Entries(3));Check(result.State=="Completed"&&received.SequenceEqual(new[]{1,2,3}),$"State={result.State}, Issued={result.Issued}, receiver=[{string.Join(',',received)}], Detail={result.Detail}");
        });
        test("REPRO: changed clipboard between preparation receipt and dispatch must issue no Paste",()=> {
            var clipboard=new Clipboard();long now=0;int pastes=0;
            var services=new BatchServices {Clipboard=_=>clipboard,CheckFocus=_=>{},InputTime=()=>1,Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;},Paste=()=>pastes++};
            var result=Run(new(0,services),Entries(2),p=>{if(p.Prepared==1&&p.Issued==0) {clipboard.Owned=false;clipboard.Current=Picture(99);}});
            Check(pastes==0&&result.Issued==0,$"Issued={result.Issued}, wrong-content Paste count={pastes}");
        });
        foreach(int count in new[]{1,2,5,15})test($"Stress: 25 consecutive {count}-image batches verify every pixel identity under publication/readiness locks",()=> {
            var received=new List<int>();long now=0;int attempts=0,inputReads=0;Clipboard? current=null;
            var services=new BatchServices {Clipboard=_=>current=new(){PublishLocks=attempts++%4,ReadyLocks=attempts%3,BeforePublish=()=>Thread.SpinWait(1000)},CheckFocus=_=>{},InputTime=()=>{inputReads++;return (uint)now;},Now=()=>now,Delay=async(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;await Task.Yield();},Paste=()=>received.Add(current!.Current!.Pixels[0])};
            var delivery=new BatchDelivery(0,services);
            for(int cycle=0;cycle<25;cycle++) {int begin=received.Count;var p=Run(delivery,Entries(count));Check(p.State=="Completed"&&p.Issued==count&&!delivery.Running&&current!.Clears==1,"Incomplete stress cycle");Check(received.Skip(begin).SequenceEqual(Enumerable.Range(1,count)),"Wrong or repeated image identity in stress cycle");}
            Check(inputReads==0&&received.Count==count*25,"Session input idle clock was consulted or images missing");
        });
        test("Known interrupted prefix resumes at first unissued screenshot without duplicating image one",()=> {
            var received=new List<int>();long now=0;bool reject=true;Clipboard? current=null;
            var services=new BatchServices {Clipboard=_=>current=new(){BeforePublish=()=>{if(reject&&received.Count==1)throw new IOException("Controlled failure before second publication");}},CheckFocus=_=>{},Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;},Paste=()=>received.Add(current!.Current!.Pixels[0])};
            var delivery=new BatchDelivery(0,services);var entries=Entries(5);var p=Run(delivery,entries);Check(p.Issued==1&&p.Prepared==1&&received.SequenceEqual(new[]{1}),"Prefix receipt incorrect");reject=false;
            var context=SynchronizationContext.Current;
            try {SynchronizationContext.SetSynchronizationContext(null);var resumed=delivery.Run(entries,e=>Picture((int)e.Sequence).Png,1000,default,_=>{},default,p.Issued).GetAwaiter().GetResult();Check(resumed.State=="Completed"&&received.SequenceEqual(new[]{1,2,3,4,5}),"Retry repeated the issued prefix");}
            finally {SynchronizationContext.SetSynchronizationContext(context);}
        });
        test("A second operation cannot begin during decoding pacing or final cleanup grace",()=> {
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);long now=0;int issued=0;var clipboard=new Clipboard();
            var services=new BatchServices {Clipboard=_=>clipboard,CheckFocus=_=>{},Now=()=>now,Delay=async(ms,ct)=>{entered.TrySetResult();await release.Task.WaitAsync(ct);now+=ms;},Paste=()=>issued++};
            var context=SynchronizationContext.Current;
            try {SynchronizationContext.SetSynchronizationContext(null);var delivery=new BatchDelivery(0,services);var entries=Entries(2);var first=delivery.Run(entries,e=>Picture((int)e.Sequence).Png,1000,default,_=>{},default);entered.Task.GetAwaiter().GetResult();bool blocked=false;try {delivery.Run(entries,e=>Picture((int)e.Sequence).Png,1000,default,_=>{},default).GetAwaiter().GetResult();}catch(InvalidOperationException){blocked=true;}release.TrySetResult();var result=first.GetAwaiter().GetResult();Check(blocked&&issued==2&&result.State=="Completed"&&clipboard.Clears==1,"Concurrent run or cleanup overlap");}
            finally {release.TrySetResult();SynchronizationContext.SetSynchronizationContext(context);}
        });
        test("Focus change after image one retains suffix and never issues into another window",()=> {
            var clipboard=new Clipboard();long now=0;int issued=0;
            var services=new BatchServices {Clipboard=_=>clipboard,CheckFocus=_=>{if(issued>0)throw new InvalidOperationException("Controlled changed focus");},Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;},Paste=()=>issued++};
            var result=Run(new(0,services),Entries(5));Check(result.Issued==1&&issued==1&&result.State=="Uncertain"&&clipboard.Clears==0,"Focus guard failed");
        });
        test("Same-owner wrong image before readiness is rejected instead of dispatching stale pixels",()=> {
            var clipboard=new Clipboard();long now=0;int issued=0;var trace=new List<BatchTrace>();
            var services=new BatchServices {Clipboard=_=>clipboard,CheckFocus=_=>{},Now=()=>now,Delay=(ms,ct)=>{ct.ThrowIfCancellationRequested();now+=ms;return Task.CompletedTask;},Paste=()=>issued++};
            var delivery=new BatchDelivery(0,services) {Trace=trace.Add};var p=Run(delivery,Entries(2),p=>{if(p.Prepared==1&&p.Issued==0)clipboard.Current=Picture(99);});Check(issued==0&&p.Issued==0&&trace.Any(t=>t.Step=="Failure-Ready"),"Readback identity guard failed");
        });
        test("Metadata report preserves batch progression and drops non-schema payload fields",()=> {
            string folder=Path.Combine(Path.GetTempPath(),"DeskBridge-report-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try {
                string id=Guid.NewGuid().ToString(),image=Guid.NewGuid().ToString();var lines=new[]{System.Text.Json.JsonSerializer.Serialize(new{Utc=DateTime.UtcNow.AddSeconds(-1),Event="batch-request",Id=id,State="Waiting",Count=0,ClipboardText="PRIVATE CONTENT",Password="PRIVATE SECRET"}),System.Text.Json.JsonSerializer.Serialize(new{Utc=DateTime.UtcNow,Event="batch-item",Kind="Client",Id=id,ImageId=image,Sequence=7,ClipboardSequence=22,State="PasteIssued",Count=1}),"invalid partial record"};
                File.WriteAllLines(Path.Combine(folder,"diagnostics.jsonl"),lines);string output=Path.Combine(folder,"report.json");DiagnosticReport.Create(folder,output);string report=File.ReadAllText(output);Check(report.Contains(id)&&report.Contains(image)&&report.Contains("UNVERIFIED")&&report.Contains("PasteIssued")&&!report.Contains("PRIVATE")&&!report.Contains("Password"),"Unsafe or incomplete diagnostic export");
            }finally {foreach(string file in Directory.GetFiles(folder))File.Delete(file);Directory.Delete(folder);}
        });
    }
}
