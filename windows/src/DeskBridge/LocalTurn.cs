using System.Diagnostics;

namespace DeskBridge;

internal enum LocalCategory { None, VerticalWheel, HorizontalWheel, KeyDown, KeyUp, ButtonDown, ButtonUp, Other }

// Accumulated on the broker thread. Durations are Stopwatch ticks until the Host
// serializes them. Entry and pulse times use the same millisecond clock as the lease.
internal struct LocalTurn
{
    internal long Entry, PriorPulse, EntryWait, End, Published, PublishObserved;
    internal long Drained, RejectedAge, Depth, OldestAge, SkippedTurns, StopWord;
    internal long DesktopTicks, InjectionTicks, MaxInjectionTicks, Injections, LastReturn, AfterReturnTicks, ServiceTicks;
    internal long Started, Route, AtDequeue, LargestDequeueGap, LastDequeue;
    internal LocalCategory Category;
    internal LocalCategory LastCategory,SlowestCategory;
    internal long CallsAtExpiry,TotalAtExpiry,MaxAtExpiry,ReturnGapAtExpiry;
    internal long RejectedPreService;

    internal void Begin(RecoveryChannel c,long now,long stamp)
    {
        this=default;
        Entry=now;Started=stamp;PriorPulse=c[RecoveryField.Broker];Route=c[RecoveryField.Route];
        c.LocalQueueState(now,out _,out EntryWait);
        c[RecoveryField.OpenTurnPriorPulse]=PriorPulse;
        c[RecoveryField.OpenTurnEntry]=now;
    }
    internal void Dequeue(BrokerFrame frame,long stamp)
    {
        LastCategory=Kind(frame);
        if(Drained>0)LargestDequeueGap=Math.Max(LargestDequeueGap,stamp-LastDequeue);
        LastDequeue=stamp;Drained++;
    }
    internal static LocalCategory Kind(BrokerFrame f)
    {
        bool down=(f.D&BrokerFrame.Down)!=0;
        return f.Kind switch{
            BrokerEvent.Wheel=>f.A==0?LocalCategory.VerticalWheel:LocalCategory.HorizontalWheel,
            BrokerEvent.Key=>down?LocalCategory.KeyDown:LocalCategory.KeyUp,
            BrokerEvent.Button=>down?LocalCategory.ButtonDown:LocalCategory.ButtonUp,_=>LocalCategory.Other};
    }
    internal void Rejected(RecoveryChannel c,BrokerFrame f,long now,long stamp)
    {
        if(Category!=LocalCategory.None&&f.Kind==BrokerEvent.Wheel)return;
        Category=Kind(f);
        RejectedAge=now-f.Time;Route=f.Route;AtDequeue=Drained;
        RejectedPreService=Math.Max(0,Entry-f.Time);
        c.LocalQueueState(now,out Depth,out OldestAge);
        CallsAtExpiry=Injections;TotalAtExpiry=InjectionTicks;MaxAtExpiry=MaxInjectionTicks;
        ReturnGapAtExpiry=LastReturn==0?-1:stamp-LastReturn;
    }
    internal void Returned(BrokerFrame frame,long began,long ended)
    {
        long elapsed=ended-began;
        if(Injections==0||elapsed>MaxInjectionTicks){MaxInjectionTicks=elapsed;SlowestCategory=Kind(frame);}
        Injections++;InjectionTicks+=elapsed;LastReturn=ended;
    }
    private static long Us(long ticks)=>(long)(ticks*(1_000_000.0/Stopwatch.Frequency));
    internal readonly void Record(long pid,long created,long sequence)
    {
        void Pair(FlightId id,long c,long d)=>FlightRecorder.Note(id,pid,sequence,c,d);
        Pair(FlightId.TurnIdentity,created,Route);
        Pair(FlightId.TurnEntry,Entry,PriorPulse);
        Pair(FlightId.TurnWait,EntryWait,Us(ServiceTicks));
        Pair(FlightId.TurnFrame,(long)Category,RejectedAge);
        Pair(FlightId.TurnDepth,Depth,OldestAge);
        Pair(FlightId.TurnDrain,AtDequeue,Drained);
        Pair(FlightId.TurnChecks,Us(DesktopTicks),Us(LargestDequeueGap));
        Pair(FlightId.TurnCategories,(long)LastCategory,(long)SlowestCategory);
        if(Category!=LocalCategory.None){
            Pair(FlightId.TurnFrameWait,RejectedPreService,RejectedAge-RejectedPreService);
            Pair(FlightId.TurnExpiryCalls,CallsAtExpiry,Us(TotalAtExpiry));
            Pair(FlightId.TurnExpiryReturn,Us(MaxAtExpiry),ReturnGapAtExpiry<0?-1:Us(ReturnGapAtExpiry));
        }
        Pair(FlightId.TurnCalls,Injections,Us(InjectionTicks));
        Pair(FlightId.TurnReturn,Us(MaxInjectionTicks),LastReturn==0?-1:Us(AfterReturnTicks));
        Pair(FlightId.TurnPulse,Published,PublishObserved);
        Pair(FlightId.TurnStop,StopWord,SkippedTurns);
        Pair(FlightId.TurnEnd,Entry,End);
    }
}

internal sealed unsafe partial class RecoveryChannel
{
    private const int TurnOffset=31744;
    private static void CheckLayout()
    {
        if(1024+2*Capacity*sizeof(BrokerFrame)>TrialOffset || TrialOffset+sizeof(TrialData)>TurnOffset || TurnOffset+sizeof(LocalTurn)>Bytes ||
            ((int)RecoveryField.NeutralExit+1)*sizeof(long)>1024)
            throw new InvalidOperationException("Invalid private input section layout");
    }
    internal void LocalQueueState(long now,out long depth,out long oldestAge)
    {
        long tail=this[RecoveryField.LocalTail];depth=this[RecoveryField.LocalHead]-tail;
        oldestAge=depth>0?Math.Max(0,now-Frames(true)[(int)(tail%Capacity)].Time):-1;
    }
    internal void PublishTurn(in LocalTurn turn)
    {
        ref long sequence=ref ((long*)view)[(int)RecoveryField.TurnSequence];
        Interlocked.Increment(ref sequence);
        *(LocalTurn*)((byte*)view+TurnOffset)=turn;
        Interlocked.Increment(ref sequence);
    }
    internal bool ReadTurn(ref long cursor,out LocalTurn value)
    {
        value=default;
        long seq=this[RecoveryField.TurnSequence];
        if(seq==cursor||(seq&1)!=0)return false;
        value=*(LocalTurn*)((byte*)view+TurnOffset);
        Thread.MemoryBarrier();
        if(seq!=this[RecoveryField.TurnSequence])return false;
        cursor=seq;return true;
    }
}
