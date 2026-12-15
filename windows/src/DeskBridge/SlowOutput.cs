using System.Diagnostics;
namespace DeskBridge;

internal sealed unsafe partial class RecoveryChannel
{
    private const int TrialOffset=30000;
    private struct TrialData
    {
        internal OutputIntervals Sample;
        internal long Entry, Started, Route, ServiceTicks, FrameTime, Depth, OldestAge;
    }
    internal bool TryPublishSlow(in OutputIntervals sample,in LocalTurn turn,long frameTime)
    {
        var slot=(TrialData*)((byte*)view+TrialOffset);
        if(this[RecoveryField.TrialStatus]!=this[RecoveryField.TrialAck])return false;
        slot->Sample=sample;
        slot->Entry=turn.Entry;slot->FrameTime=frameTime;
        LocalQueueState(Environment.TickCount64,out slot->Depth,out slot->OldestAge);
        slot->Started=turn.Started;
        slot->Route=turn.Route;
        this[RecoveryField.TrialStatus]=sample.Start; // QPC identifies one operation within this broker generation
        return true;
    }
    internal void CompleteTrialTurn(long elapsed)
    {
        ((TrialData*)((byte*)view+TrialOffset))->ServiceTicks=elapsed;
        this[RecoveryField.TrialCompleted]=this[RecoveryField.TrialStatus];
    }
    internal void RecordTrial(long pid,long created)
    {
        var slot=(TrialData*)((byte*)view+TrialOffset);
        var s=slot->Sample;
        var h=s.Hooks;
        long us(long ticks)=>(long)(ticks*(1000000.0/Stopwatch.Frequency));
        void pair(FlightId id,long c,long d)=>FlightRecorder.Current?.Emit(id,pid,created,c,d,s.Start);
        pair(FlightId.TrialOwner,s.SenderTid!=0?s.SenderTid:this[RecoveryField.HookTid],slot->Route);
        pair(FlightId.TrialEntry,slot->Entry,slot->Started);
        pair(FlightId.SampleQueue,slot->Depth,slot->OldestAge);
        pair(FlightId.SampleWait,slot->FrameTime,Math.Max(0,slot->Entry-slot->FrameTime));
        pair(FlightId.NativeSample,s.Ordinal,(long)s.Category);
        pair(FlightId.NativeSpan,s.Start,s.End);
        pair(FlightId.NativeWrapper,us(s.End-s.Start),s.Cpu100ns<0?-1:s.Cpu100ns/10);
        pair(FlightId.NativeSend,us(s.SendTicks),s.SendCpu100ns<0?-1:s.SendCpu100ns/10);
        pair(FlightId.NativeCalls,s.Sends,Stopwatch.Frequency);
        pair(FlightId.NativeSendSpan,s.FirstSend,s.LastSendReturn);
        // -1 means the hooks ran on another thread and weren't measured in this span.
        void hookPair(FlightId id,long first,long second)=>pair(id,s.SenderTid==0?first:-1,s.SenderTid==0?second:-1);
        hookPair(FlightId.NativeHookSpan,h.FirstEntry,h.LastReturn);
        hookPair(FlightId.NativeNextSpan,h.FirstNext,h.LastNextReturn);
        hookPair(FlightId.NativeHookKinds,h.Mouse,h.Key);
        hookPair(FlightId.NativeHookFlags,h.Tagged,h.Injected);
        hookPair(FlightId.NativeHookReturns,h.Returned,h.PeakDepth);
        hookPair(FlightId.NativeHookTimes,us(h.HookTicks),us(h.NextTicks));
    }
    internal void RecordTrialCompletion(long pid,long created)
    {
        var slot=(TrialData*)((byte*)view+TrialOffset);
        FlightRecorder.Current?.Emit(FlightId.TrialServiceEnd,pid,created,slot->Started,slot->ServiceTicks,slot->Sample.Start);
    }
}

// Called by the Host's existing background watcher. Each broker publishes at most
// one immutable operation at a time and a separately committed end-of-turn observation.
internal sealed class NativeTrialReader
{
    private long status;

    internal void Flush(RecoveryChannel c)
    {
        long state=c[RecoveryField.TrialStatus];
        if(state==0)return;
        long pid=c[RecoveryField.BrokerPid], created=c[RecoveryField.BrokerCreated];
        if(pid==0 || created==0)return;
        if(state!=status){
            status=state;
            FlightRecorder.Current?.Emit(FlightId.SlowOutput,pid,created,c[RecoveryField.TrialSuppressed],0,state);
            c.RecordTrial(pid,created);
        }
        if(c[RecoveryField.TrialAck]!=state && c[RecoveryField.TrialCompleted]==state){
            c.RecordTrialCompletion(pid,created);
            c[RecoveryField.TrialAck]=state;
        }
    }
}
