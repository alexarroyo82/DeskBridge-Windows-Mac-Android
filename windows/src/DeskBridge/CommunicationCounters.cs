using System.Collections.Concurrent;
using System.Diagnostics;

namespace DeskBridge;

// Only aggregate timing and counts. Never retain an input event or a payload.
internal sealed class CommunicationCounters
{
    internal sealed class Bucket
    {
        internal int Posted,Started,Finished,Faulted,Pending,Peak;
        internal long QueueTicks,RunTicks;
    }
    private readonly ConcurrentDictionary<string,Bucket> categories=new();
    private readonly Dictionary<string,int> clipboardRejections=new();
    private readonly Dictionary<string,int> pasteFailures=new();
    private readonly ConcurrentQueue<object> probeTimeline=new();
    private int probeEvents;
    private int stale;
    internal Action<string>? AfterPostedForTest {get;set;}
    internal void Posted(string path)=>AfterPostedForTest?.Invoke(path);
    internal void Skipped()=>Interlocked.Increment(ref stale);
    internal int SkippedCount=>Volatile.Read(ref stale);
    internal int Pending(string path)=>categories.TryGetValue(path,out var bucket)?Volatile.Read(ref bucket.Pending):0;
    internal int Faulted(string path)=>categories.TryGetValue(path,out var bucket)?Volatile.Read(ref bucket.Faulted):0;
    internal void ClipboardRejection(string reason)=>clipboardRejections[reason]=clipboardRejections.GetValueOrDefault(reason)+1;
    internal IReadOnlyDictionary<string,int> ClipboardRejections=>clipboardRejections;
    internal void PasteFailure(string phase,Exception error)
    {
        string name=phase+" · "+error.GetType().Name;
        pasteFailures[name]=pasteFailures.GetValueOrDefault(name)+1;
    }
    internal IReadOnlyDictionary<string,int> PasteFailures=>pasteFailures;
    internal void Probe(string step)
    {
        if(Interlocked.Increment(ref probeEvents)<=64)probeTimeline.Enqueue(new{Utc=DateTime.UtcNow,Step=step});
    }
    internal IReadOnlyList<object> ProbeTimeline=>probeTimeline.ToArray();
    internal Ticket Post(string path)
    {
        var b=categories.GetOrAdd(path,_=>new());
        Interlocked.Increment(ref b.Posted);
        Maximum(ref b.Peak,Interlocked.Increment(ref b.Pending));
        return new(b);
    }
    internal object Snapshot()=>categories.ToDictionary(pair=>pair.Key,pair=>{
        var b=pair.Value;
        return new {b.Posted,b.Started,b.Finished,b.Faulted,b.Pending,b.Peak,
            MaxQueueMs=1000.0*b.QueueTicks/Stopwatch.Frequency,MaxRunMs=1000.0*b.RunTicks/Stopwatch.Frequency};
    });
    private static void Maximum(ref int location,int sample)
    {
        int old=Volatile.Read(ref location);
        while(sample>old){int prior=Interlocked.CompareExchange(ref location,sample,old);if(prior==old)return;old=prior;}
    }
    private static void Maximum(ref long location,long sample)
    {
        long old=Volatile.Read(ref location);
        while(sample>old){long prior=Interlocked.CompareExchange(ref location,sample,old);if(prior==old)return;old=prior;}
    }
    internal sealed class Ticket(Bucket bucket)
    {
        private readonly long enqueued=Stopwatch.GetTimestamp();
        private long started;
        internal void Start(){started=Stopwatch.GetTimestamp();Interlocked.Increment(ref bucket.Started);Maximum(ref bucket.QueueTicks,started-enqueued);}
        internal void Fault()=>Interlocked.Increment(ref bucket.Faulted);
        internal void Finish()
        {
            if(started!=0)Maximum(ref bucket.RunTicks,Stopwatch.GetTimestamp()-started);
            Interlocked.Increment(ref bucket.Finished);Interlocked.Decrement(ref bucket.Pending);
        }
    }
}
