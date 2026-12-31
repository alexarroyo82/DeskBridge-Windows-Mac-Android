using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Diagnostics.Metrics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Channels;

namespace DeskBridge;

// The producer API accepts only schema IDs and integers. No arbitrary message,
// exception text, packet, path, HWND title, or device-supplied identifier is accepted.
internal enum FlightId
{
    Start=1, Stop, Resource, Runtime, Loss, Operation, Pending, Exception,
    Probe, Health, Process, StopRequest, ForceRequest, ForceResult, HandleWait, Job,
    Capture, WaitState, WaitChain, LastUi, Route, Session, Peer, Input, Broker, Collection,
    Delivery, Dispatch, Listener, Cleanup, Worker, Recenter, QueueAge, Build, InputTiming, OpBegin, OpEnd,
    BrokerDecision, BrokerProgress, BrokerLocalQueue, BrokerHandle, BrokerNative, LocalWheelExpiry,
    TurnIdentity,TurnEntry,TurnWait,TurnFrame,TurnDepth,TurnDrain,TurnChecks,TurnCalls,TurnReturn,
    TurnPulse,TurnStop,TurnEnd,TurnIncomplete,TurnCategories,TurnExpiryCalls,TurnExpiryReturn,TurnFrameWait,
    NativeSample,NativeWrapper,NativeSend,NativeSpan,NativeCalls,NativeHookKinds,NativeHookFlags,
    NativeHookReturns,NativeHookTimes,OutsideHookKinds,OutsideHookFlags,OutsideHookReturns,OutsideHookTimes,
    NativeSendSpan,NativeHookSpan,NativeNextSpan, TrialState, TrialOwner, TrialTurn, TrialServiceEnd, TrialEntry, SlowOutput, BrokerHealth, WorkerExit, LocalLatency, SampleQueue, SampleWait, MobileNavigation, HealthSample,
    FileSession,FileTraffic,FileGrant,PeerSuspend,PhysicalExpiry,WindowAction,
    PhysicalDiscard,PhysicalExpiryContext,ClientInputState,ClientDispatchDelay,ClientWireClosed,
    DesktopWireClosed,SharingRecovery,Endpoint,UiExpiryContext
}
internal enum Op { Ui=1, Maintenance, InputPump, Status, RecenterTagged, RecenterCursor, ClipboardRead,
    ClipboardWrite, Journal, Batch, TransportClose, Hook, ClipboardOpen, ClipboardClear, Display, Settings, Capture, UiQueue,
    DesktopAttach, DesktopHello, DesktopClipboard, DesktopReceive, DesktopRetire, MobileDispatch, WindowFit }
internal enum FlightRole { Supervisor=1, Host }
internal sealed record FlightOptions(bool Enabled=true,int StorageMiB=16,int HangSeconds=8)
{
    internal static FlightOptions Load(string store){
        try{
            using var file=File.OpenRead(Path.Combine(store,"flight-options.json"));
            if(file.Length>4096)return new();
            var o=JsonSerializer.Deserialize<FlightOptions>(file)??new();
            return o with{StorageMiB=Math.Clamp(o.StorageMiB,2,64),HangSeconds=Math.Clamp(o.HangSeconds,5,60)};
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return new();}
    }
}
[EventSource(Name="DeskBridge-Flight")]
internal sealed class FlightSource : EventSource
{
    internal static readonly FlightSource Log=new();
    [Event(1,Level=EventLevel.Informational)]
    public void Metadata(int id,long a,long b,long c,long d){if(IsEnabled())WriteEvent(1,id,a,b,c,d);}
}
internal sealed class FlightRecorder : IDisposable
{
    internal static volatile FlightRecorder? Current;
    internal static readonly string Build=System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(FlightRecorder).Assembly)?.InformationalVersion
        ?? typeof(FlightRecorder).Assembly.GetName().Version!.ToString();
    internal readonly long Started=long.TryParse(Environment.GetEnvironmentVariable("DESKBRIDGE_FLIGHT_STARTED"),out var boot) && boot>0 && boot<=Environment.TickCount64?boot:Environment.TickCount64;
    internal readonly Guid RunId=Guid.TryParseExact(Environment.GetEnvironmentVariable("DESKBRIDGE_FLIGHT_RUN"),"N",out var run)?run:Guid.NewGuid();
    internal readonly FlightOptions Options;
    internal volatile bool StorageHealthy;
    internal readonly string Folder;
    private readonly FlightRole role;
    private readonly Channel<Row> queue;
    private readonly Task writer;
    private long drops,sequence;
    private int closing;
    internal long Lost=>Interlocked.Read(ref drops);
    internal Task Completion=>writer;
    internal readonly record struct Row(DateTime Utc,long Tick,FlightId Id,long A,long B,long C,long D,long Group=0);
    private sealed class Counter { internal long Active,Calls,MaxUs; }
    private sealed class Slot { internal long Token,Start;internal int Kind,Tid; }
    private readonly Counter[] stats=Enum.GetValues<Op>().Select(_=>new Counter()).Prepend(new Counter()).ToArray();
    private readonly Slot[] pending=Enumerable.Range(0,64).Select(_=>new Slot()).ToArray();
    private readonly int capacityBytes;
    internal int SegmentBytes=>capacityBytes;
    private readonly Action? writerGate;
    internal FlightRecorder(string store,FlightRole role,FlightOptions options,int? testBytes=null,Action? testGate=null){
        Options=options;this.role=role;Folder=Path.Combine(store,"flight-v1");
        capacityBytes=testBytes??(options.StorageMiB*1024*1024-65536)/8;
        writerGate=testGate;
        queue=Channel.CreateBounded<Row>(new BoundedChannelOptions(256){SingleReader=true,FullMode=BoundedChannelFullMode.Wait,AllowSynchronousContinuations=false});
        writer=Task.Run(WriteLoop);
    }
    internal static FlightRecorder? Start(string store,FlightRole role){
        var options=FlightOptions.Load(store);
        if(!options.Enabled)return null;
        var r=new FlightRecorder(store,role,options);Current=r;
        TaskScheduler.UnobservedTaskException+=RecordUnobserved;
        r.Emit(FlightId.Start,(long)role,Environment.ProcessId,Stopwatch.Frequency);
        return r;
    }
    private static void RecordUnobserved(object? sender,UnobservedTaskExceptionEventArgs e)=>
        Note(FlightId.Exception,0,e.Exception.InnerException?.HResult??e.Exception.HResult);
    internal static void Note(FlightId id,long a=0,long b=0,long c=0,long d=0)=>Current?.Emit(id,a,b,c,d);
    internal long LastWindowAction {get;private set;}
    internal static void NoteWindowAction(int window,int message,nint parameter)
    {
        if(Current is not {} recorder)return;
        // Record state transitions and close requests. Ordinary WM_SIZE
        // notifications during live dragging do not enter the recorder.
        int command=message==0x0112?(int)parameter&0xfff0:0;
        if(command is 0xf020 or 0xf030 or 0xf060 or 0xf120 ||
           message is 0x0010 or 0x0018 or 0x0231 or 0x0232 ||
           message==0x0005&&parameter is 1 or 2){
            recorder.LastWindowAction=Environment.TickCount64;
            recorder.Emit(FlightId.WindowAction,window,message,command!=0?command:
                message is 0x0005 or 0x0018?(int)parameter:0);
        }
    }
    internal void Emit(FlightId id,long a=0,long b=0,long c=0,long d=0,long group=0){
        if(!queue.Writer.TryWrite(new(DateTime.UtcNow,Stopwatch.GetTimestamp(),id,a,b,c,d,group)))Interlocked.Increment(ref drops);
    }
    [DllImport("kernel32.dll")] internal static extern int GetCurrentThreadId();
    // Sample existing spans only after a real UI expiry. Zero means no
    // instrumented span was still active at observation, not an idle UI.
    internal void UiExpiry(int uiTid,long decision,long pulse)
    {
        long latest=0,elapsed=-1;
        int kind=0;
        foreach(var slot in pending){
            long id=Volatile.Read(ref slot.Token);
            if(id<=latest||slot.Tid!=uiTid)continue;
            long start=slot.Start;int op=slot.Kind;
            if(Volatile.Read(ref slot.Token)!=id)continue;
            latest=id;kind=op;elapsed=(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Emit(FlightId.UiExpiryContext,decision,pulse,kind,elapsed);
    }
    internal static Span Measure(Op op)=>Current?.Begin(op)??default;
    internal Span Begin(Op op){
        var counter=stats[(int)op];long start=Stopwatch.GetTimestamp();
        Interlocked.Increment(ref counter.Active);
        long id=Interlocked.Increment(ref sequence);
        bool pair=op is Op.ClipboardOpen or Op.ClipboardClear or Op.ClipboardWrite or Op.ClipboardRead or Op.TransportClose or Op.Capture;
        if(pair)Emit(FlightId.OpBegin,(int)op,id,GetCurrentThreadId());
        var s=pending[(int)((ulong)id%64)];
        if(Interlocked.CompareExchange(ref s.Token,-1,0)==0){
            s.Start=start;s.Kind=(int)op;s.Tid=GetCurrentThreadId();Volatile.Write(ref s.Token,id);
        }else s=null;
        return new(this,op,start,s is null?-1:(int)((ulong)id%64),pair?id:0);
    }
    internal readonly struct Span(FlightRecorder owner,Op op,long start,int index,long paired):IDisposable
    {
        public void Dispose(){
            if(owner is null)return;
            var stat=owner.stats[(int)op];
            long us=(long)Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            long prior=Volatile.Read(ref stat.MaxUs);
            while(us>prior){long seen=Interlocked.CompareExchange(ref stat.MaxUs,us,prior);if(prior==seen)break;prior=seen;}
            Interlocked.Increment(ref stat.Calls);Interlocked.Decrement(ref stat.Active);
            if(paired!=0)owner.Emit(FlightId.OpEnd,(int)op,paired,GetCurrentThreadId(),us);
            if(index>=0)Volatile.Write(ref owner.pending[index].Token,0);
        }
    }
    internal static void EnsurePrivate(string dir){
        var info=new DirectoryInfo(dir);
        var user=WindowsIdentity.GetCurrent().User??throw new UnauthorizedAccessException();
        var acl=new DirectorySecurity();acl.SetOwner(user);acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new FileSystemAccessRule(user,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        if(!info.Exists){info.Create(acl);info.Refresh();}
        if((info.Attributes&FileAttributes.ReparsePoint)!=0)throw new UnauthorizedAccessException();
        var actual=info.GetAccessControl();
        if(!actual.AreAccessRulesProtected||!user.Equals(actual.GetOwner(typeof(SecurityIdentifier)))||
            actual.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(r=>r.AccessControlType==AccessControlType.Allow&&!r.IdentityReference.Equals(user)))
            throw new UnauthorizedAccessException("Private diagnostic directory required");
    }
    private async Task WriteLoop(){
        using var process=Process.GetCurrentProcess();
        long exceptions=0;
        using var runtime=new MeterListener();
        runtime.InstrumentPublished=(i,l)=>{if(i.Meter.Name=="System.Runtime"&&i.Name=="dotnet.exceptions")l.EnableMeasurementEvents(i);};
        runtime.SetMeasurementEventCallback<long>((_,n,_,_)=>Interlocked.Add(ref exceptions,n));
        runtime.SetMeasurementEventCallback<int>((_,n,_,_)=>Interlocked.Add(ref exceptions,n));
        runtime.Start();
        long created=process.StartTime.ToUniversalTime().ToFileTimeUtc(),next=0,lastLost=0;
        string prefix=Path.Combine(Folder,role.ToString().ToLowerInvariant());
        FileStream? stream=null;
        var archive=new IncidentArchive(prefix,capacityBytes,RunId);
        void Write(Row r){
            if(stream is null){
                var active=new FileInfo(prefix+".jsonl");
                if(active.Exists&&(active.Attributes&FileAttributes.ReparsePoint)!=0)throw new UnauthorizedAccessException();
                stream=new FileStream(active.FullName,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);
            }
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new{r.Utc,r.Tick,Build,Run=RunId,r.Group,Pid=Environment.ProcessId,Created=created,Role=role.ToString(),Event=(int)r.Id,Name=r.Id.ToString(),r.A,r.B,r.C,r.D});
            if(stream.Length+bytes.Length+1>capacityBytes){
                stream.Dispose();stream=null;File.Move(prefix+".jsonl",prefix+".previous.jsonl",true);
                stream=new FileStream(prefix+".jsonl",FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);
            }
            stream.Write(bytes);stream.WriteByte(10);
            archive.Observe(r,bytes);
            if(FlightSource.Log.IsEnabled())FlightSource.Log.Metadata((int)r.Id,r.A,r.B,r.C,r.D);
        }
        void Sample(FlightId id,long a,long b,long c,long d)=>Write(new(DateTime.UtcNow,Stopwatch.GetTimestamp(),id,a,b,c,d));
        try{
            while(true){
                try{
                    if(stream is null)EnsurePrivate(Folder);
                    writerGate?.Invoke();
                    for(int i=0;i<256&&queue.Reader.TryRead(out var r);i++)Write(r);
                    if(Environment.TickCount64>=next){
                        next=Environment.TickCount64+3000;process.Refresh();
                        Sample(FlightId.Resource,(long)process.TotalProcessorTime.TotalMilliseconds,process.PrivateMemorySize64,process.HandleCount,process.Threads.Count);
                        Sample(FlightId.Runtime,GC.GetTotalMemory(false),GC.GetGCMemoryInfo().HeapSizeBytes,Interlocked.Read(ref exceptions),ThreadPool.PendingWorkItemCount);
                        for(int i=1;i<stats.Length;i++){
                            var s=stats[i];long calls=Interlocked.Exchange(ref s.Calls,0),max=Interlocked.Exchange(ref s.MaxUs,0),active=Volatile.Read(ref s.Active);
                            if(calls!=0||active!=0)Sample(FlightId.Operation,i,calls,active,max);
                        }
                        foreach(var slot in pending){
                            long token=Volatile.Read(ref slot.Token);if(token<=0)continue;
                            long started=slot.Start;int tid=slot.Tid,kind=slot.Kind;
                            if(Volatile.Read(ref slot.Token)==token)Sample(FlightId.Pending,kind,token,tid,(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        }
                    }
                    if(Lost!=lastLost){lastLost=Lost;Sample(FlightId.Loss,lastLost,0,0,0);}
                    stream?.Flush();StorageHealthy=true;
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException or InvalidOperationException){
                    StorageHealthy=false;Interlocked.Increment(ref drops);try{stream?.Dispose();}catch(IOException){}stream=null;
                    if(Volatile.Read(ref closing)!=0)break;
                    await Task.Delay(1000).ConfigureAwait(false);
                }
                if(Volatile.Read(ref closing)!=0&&!queue.Reader.TryPeek(out _))break;
                await Task.Delay(200).ConfigureAwait(false);
            }
        }finally{stream?.Dispose();}
    }
    public void Dispose(){
        if(ReferenceEquals(Current,this)){Current=null;TaskScheduler.UnobservedTaskException-=RecordUnobserved;}
        Emit(FlightId.Stop);Volatile.Write(ref closing,1);queue.Writer.TryComplete();
    }
}
