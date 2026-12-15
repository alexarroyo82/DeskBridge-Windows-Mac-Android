using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeskBridge;

// Owner-thread only. Inclusive hook/next intervals measure the union of nested
// calls at each level, so overlapping nested callbacks are counted once in time.
internal struct HookIntervals
{
    internal long Mouse, Key, Tagged, Injected, Returned, PeakDepth, HookTicks, NextTicks;
    internal long FirstEntry, LastReturn, FirstNext, LastNextReturn;
    private long depth, nextDepth, hookStart, nextStart;
    internal void Enter(bool mouse)
    {
        if(mouse)Mouse++;else Key++;
        if(depth++==0){hookStart=Stopwatch.GetTimestamp();if(FirstEntry==0)FirstEntry=hookStart;}
        PeakDepth=Math.Max(PeakDepth,depth);
    }
    internal void Leave()
    {
        if(--depth==0){LastReturn=Stopwatch.GetTimestamp();HookTicks+=LastReturn-hookStart;}
        Returned++;
    }
    internal void BeginNext(){if(nextDepth++==0){nextStart=Stopwatch.GetTimestamp();if(FirstNext==0)FirstNext=nextStart;}}
    internal void EndNext(){if(--nextDepth==0){LastNextReturn=Stopwatch.GetTimestamp();NextTicks+=LastNextReturn-nextStart;}}
}

internal struct OutputIntervals
{
    internal long SenderTid;
    internal long Start, End, Cpu100ns, SendTicks, SendCpu100ns, Sends, Ordinal;
    internal long FirstSend, LastSendReturn;
    internal LocalCategory Category;
    internal HookIntervals Hooks;
}

internal sealed class NativeInputTiming
{
    [ThreadStatic] internal static NativeInputTiming? Current;
    // Wall boundaries on every local submission. Sample CPU across one baseline
    // call per second and a bounded follow-up to an observed slow operation.
    private long nextCpu,followUntil;
    private int followBudget;
    private bool sampleCpu;
    [DllImport("kernel32.dll")] private static extern nint GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(nint thread,out long creation,out long exit,out long kernel,out long user);
    private static long Cpu()=>GetThreadTimes(GetCurrentThread(),out _,out _,out var k,out var u)?k+u:-1;
    private static long CpuDiff(long start,long end)=>start<0||end<start?-1:end-start;
    private OutputIntervals output;
    
    private long wrapperCpu,sendStart,sendCpu;
    internal bool InOutput { get; private set; }
    internal bool InSend { get; private set; }
    internal bool HookWindow=>InSend;
    private ref HookIntervals Hooks {get {return ref output.Hooks;}}
    internal void BeginOutput(LocalCategory category,long ordinal)
    {
        output=default;output.Category=category;output.Ordinal=ordinal;
        long now=Stopwatch.GetTimestamp();
        sampleCpu=now>=nextCpu || (now<followUntil && followBudget>0);
        if(sampleCpu){
            if(now>=nextCpu)nextCpu=now+Stopwatch.Frequency;else followBudget--;
        }
        wrapperCpu=sampleCpu?Cpu():-1;output.Start=Stopwatch.GetTimestamp();InOutput=true;
    }
    internal OutputIntervals FinishOutput()
    {
        output.End=Stopwatch.GetTimestamp();output.Cpu100ns=sampleCpu?CpuDiff(wrapperCpu,Cpu()):-1;
        if(output.End-output.Start>=Stopwatch.Frequency/10 && output.End>=followUntil){
            followUntil=output.End+2*Stopwatch.Frequency;followBudget=2;
        }
        InOutput=false;return output;
    }
    internal void BeginSend()
    {
        sendCpu=sampleCpu?Cpu():-1;sendStart=Stopwatch.GetTimestamp();if(output.Sends==0)output.FirstSend=sendStart;InSend=true;
    }
    internal void EndSend()
    {
        var end=Stopwatch.GetTimestamp();InSend=false;
        output.Sends++;output.SendTicks+=end-sendStart;output.LastSendReturn=end;
        long delta=sampleCpu?CpuDiff(sendCpu,Cpu()):-1;
        output.SendCpu100ns=delta<0||output.SendCpu100ns<0?-1:output.SendCpu100ns+delta;
    }
    internal void EnterHook(bool mouse)=>Hooks.Enter(mouse);
    internal void LeaveHook()=>Hooks.Leave();
    internal void Classify(bool own,bool injected){if(HookWindow){if(own)Hooks.Tagged++;if(injected)Hooks.Injected++;}}
    internal void BeginNext()=>Hooks.BeginNext();
    internal void EndNext()=>Hooks.EndNext();

}
