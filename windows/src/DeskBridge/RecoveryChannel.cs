using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskBridge;

internal enum RecoveryField
{
    Identity, Stop, Ui, Coordinator, Broker, Route, Features, PhysicalHead, PhysicalTail,
    LocalHead, LocalTail, BrokerExited, PhysicalHeld, TestRequest, TestReply, TestResult,
    TestKind, TestA, TestB, TestC, TestD, TestBrokerStall, TestStop, TestLocalHolds, TestPasses,
    LifeUi, LifeSupervisor, LifeSharing, LifeReady, LifeQuit, LifeUserExit, LifeStopSharing,
    LifeRestoreSharing, LifeFault, LifeFaultEntered, LifeClient, LifeHold, LifeIo, LifeCapture,
    AppPhase, AppWindow, AppHostWindow, AppInnerMembership,
    ProbeIssued, ProbePosted, ProbeDone, UiTid, UiLastOp, UiLastDone, FlightEnabled,
    HookMaxTicks, HookStarted, HookTid, BrokerPid, BrokerCreated, CoordPid, CoordCreated, StaleFrames, MotionCount, WheelCount, FrameAge, LastOwnerOp, OwnerEntered,
    TestTraffic, TestTrafficDone, LastService, NativePhase, LastNative, LastHook, LastInjection,
    DecisionPulse, DecisionPhase, DecisionService, DecisionNative, DecisionInjection, DecisionHook,
    DecisionDepth, DecisionOldest, DecisionReady, FirstHandle, SignaledAt, BrokerExitCode,
    TestBrokerMode, TestBrokerLoadMs, TestWakeDisabled, TestWakePolls, TestWakePosts, TestWakeRuns, TestApplied, TestOrderFaults,
    ExpiredLocalWheels, MaxExpiredWheelAge, TurnSequence, OpenTurnEntry, OpenTurnPriorPulse, TrialAck, TrialStatus, TrialCompleted, TrialSuppressed, LatencySeq, LatencyCalls, LatencyPeak, WheelEpoch, WheelCleanupPending,
    NeutralExit
}

internal enum RecoveryStop { None, Manual, UiExpired, BrokerExpired, CoordinatorExpired, Overflow, InputFault, Closed, Emergency, InputExpired }
internal enum BrokerEvent { Move=1, Key, Button, Wheel, Shortcut }
internal enum StopObserver { Host=1, Coordinator, Broker, HostPulseExpired, CoordinatorPulseExpired, CoordinatorSawExit, BrokerPulseExpired }
internal enum BrokerPhase { Idle, DesktopCheck, KeyHook, MouseHook, Injection }

internal readonly record struct BrokerFrame(BrokerEvent Kind, int A, int B, int C, int D, long Route, long Time)
{
    internal long WheelEpoch {get;init;}
    internal const int Down=1, Extended=2, Forwarded=4, Injected=8;
}

// The section has no name, disk backing file, or local/network endpoint. Only
// exact new child handles get a duplicate. Each ring has one writer and one reader.
internal sealed unsafe partial class RecoveryChannel : IDisposable
{
    internal const int Capacity=256;
    internal const int LeaseMs=650, EventMs=250, BootstrapMs=4500;
    private const uint Bytes=32768;
    private const long Magic=0x4442524700020106;
    private readonly SafeFileHandle section;
    private readonly nint view;

    internal RecoveryChannel() : this(CreateFileMapping(new nint(-1),0,4,0,Bytes,null),true) { }
    private RecoveryChannel(SafeFileHandle section, bool owner)
    {
        CheckLayout();
        this.section=section;
        if(section.IsInvalid)throw new Win32Exception();
        view=MapViewOfFile(section,6,0,0,Bytes);
        if(view==0){section.Dispose();throw new Win32Exception();}
        if(owner)this[RecoveryField.Identity]=Magic;
        else if(this[RecoveryField.Identity]!=Magic){Dispose();throw new InvalidDataException("Invalid recovery section");}
    }

    internal long this[RecoveryField field]
    {
        get => Volatile.Read(ref ((long*)view)[(int)field]);
        set => Volatile.Write(ref ((long*)view)[(int)field],value);
    }
    internal StopObserver Observer {get;set;}=StopObserver.Host;
    internal RecoveryStop Stop => (RecoveryStop)(this[RecoveryField.Stop]&255);
    internal void SetBits(RecoveryField field,long bits)=>Interlocked.Or(ref ((long*)view)[(int)field],bits);
    internal void Revoke(RecoveryStop reason,StopObserver? witness=null,long? observedPulse=null)
    {
        long now=Environment.TickCount64;
        long decision=(now<<16)|((long)(witness??Observer)<<8)|(byte)reason;
        if(Interlocked.CompareExchange(ref ((long*)view)[(int)RecoveryField.Stop],decision,0)!=0 || this[RecoveryField.FlightEnabled]==0)return;
        this[RecoveryField.DecisionPulse]=observedPulse??this[RecoveryField.Broker];
        this[RecoveryField.DecisionPhase]=this[RecoveryField.NativePhase];
        this[RecoveryField.DecisionNative]=this[RecoveryField.LastNative];
        this[RecoveryField.DecisionService]=this[RecoveryField.LastService];
        this[RecoveryField.DecisionHook]=this[RecoveryField.LastHook];
        this[RecoveryField.DecisionInjection]=this[RecoveryField.LastInjection];
        long tail=this[RecoveryField.LocalTail],head=this[RecoveryField.LocalHead];
        long oldest=head>tail?Frames(true)[(int)(tail%Capacity)].Time:0;
        this[RecoveryField.DecisionOldest]=this[RecoveryField.LocalTail]==tail?oldest:-1;
        this[RecoveryField.DecisionDepth]=head-tail;
        this[RecoveryField.DecisionReady]=1;
    }
    internal static bool Fresh(long pulse, long time, int duration=LeaseMs) => pulse>0&&time-pulse<=duration;

    internal bool Write(BrokerFrame frame,bool local=false)
    {
        var headField=local?RecoveryField.LocalHead:RecoveryField.PhysicalHead;
        var tailField=local?RecoveryField.LocalTail:RecoveryField.PhysicalTail;
        long head=this[headField];
        if(head-this[tailField]>=Capacity){Revoke(RecoveryStop.Overflow);return false;}
        Frames(local)[(int)(head%Capacity)]=frame;
        this[headField]=head+1;
        return true;
    }

    internal bool Read(out BrokerFrame frame,bool local=false)
    {
        var headField=local?RecoveryField.LocalHead:RecoveryField.PhysicalHead;
        var tailField=local?RecoveryField.LocalTail:RecoveryField.PhysicalTail;
        long tail=this[tailField];
        if(tail==this[headField]){frame=default;return false;}
        frame=Frames(local)[(int)(tail%Capacity)];
        // The reader owns a copy before allowing the producer to reuse the slot.
        this[tailField]=tail+1;
        return true;
    }
    private BrokerFrame* Frames(bool local) => (BrokerFrame*)((byte*)view+1024)+(local?Capacity:0);

    // Only after the exact old broker handle has signaled. No dequeue or replay.
    internal bool NeutralRings(){
        if(this[RecoveryField.LocalHead]!=this[RecoveryField.LocalTail])return false;
        long head=this[RecoveryField.PhysicalHead],tail=this[RecoveryField.PhysicalTail];
        if(tail<0||head<tail||head-tail>Capacity)return false;
        for(;tail<head;tail++)
            if(Frames(false)[(int)(tail%Capacity)].Kind is not (BrokerEvent.Move or BrokerEvent.Wheel))return false;
        return true;
    }

    internal Process Launch(string role, bool synthetic,Action<Process>? admit=null,string? payload=null,bool quiet=false)
    {
        string executable=Environment.ProcessPath!;
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};
        if(Path.GetFileNameWithoutExtension(executable).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"DeskBridge.dll"));
        info.ArgumentList.Add(role);
        if(synthetic)info.ArgumentList.Add("--synthetic");
        if(quiet)info.ArgumentList.Add("--quiet");
        var child=Process.Start(info)??throw new IOException("Recovery child did not start");
        try {
            admit?.Invoke(child); // A Host joins its private job before reading any startup data.
            if(!DuplicateHandle(GetCurrentProcess(),section,child.SafeHandle,out nint duplicate,0,false,2))throw new Win32Exception();
            child.StandardInput.WriteLine(duplicate.ToInt64().ToString(CultureInfo.InvariantCulture));
            if(payload is not null)child.StandardInput.WriteLine(payload);
            child.StandardInput.Close();
            return child;
        }catch{
            // This process object came directly from this launch, never from a PID lookup.
            TerminateProcess(child.SafeHandle,1);child.Dispose();throw;
        }
    }
    internal static RecoveryChannel OpenChild()
    {
        if(!Console.IsInputRedirected)throw new InvalidDataException("Recovery launch requires a private bootstrap pipe");
        var read=Task.Run(Console.ReadLine);
        var line=read.WaitAsync(TimeSpan.FromMilliseconds(BootstrapMs)).GetAwaiter().GetResult();
        if(!long.TryParse(line,NumberStyles.None,CultureInfo.InvariantCulture,out long handle)||handle<=0)
            throw new InvalidDataException("Recovery capability missing");
        return new(new SafeFileHandle(new nint(handle),true),false);
    }
    internal static uint Wait(Process process) => WaitForSingleObject(process.SafeHandle,0);
    internal static bool Exited(Process process) => Wait(process)==0;
    internal static long CreationTime(Process process) =>
        GetProcessTimes(process.SafeHandle,out long created,out _,out _,out _)?created:0;
    internal static long ObservedExitCode(Process process) =>
        GetExitCodeProcess(process.SafeHandle,out uint code)?code:-1L;
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
    internal static bool TerminateOwnedBroker(Process process) => TerminateProcess(process.SafeHandle,1);
    internal static bool TerminateOwnedHost(Process process) => TerminateProcess(process.SafeHandle,1);
    public void Dispose(){UnmapViewOfFile(view);section.Dispose();}

    [DllImport("kernel32.dll",EntryPoint="CreateFileMappingW",SetLastError=true)]
    private static extern SafeFileHandle CreateFileMapping(nint file,nint attributes,uint protection,uint high,uint low,string? name);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern nint MapViewOfFile(SafeFileHandle mapping,uint access,uint high,uint low,nuint bytes);
    [DllImport("kernel32.dll")] private static extern bool UnmapViewOfFile(nint address);
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool DuplicateHandle(nint source,SafeFileHandle handle,SafeProcessHandle target,out nint duplicate,uint access,bool inherit,uint options);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle process,uint wait);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool TerminateProcess(SafeProcessHandle process,uint code);
}
