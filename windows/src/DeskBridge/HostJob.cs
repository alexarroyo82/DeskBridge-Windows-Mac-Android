using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskBridge;

// An unnamed, non-inherited job contains exactly one launched generation.
// Never attach to a running installation or a process supplied by a caller.
internal sealed class HostJob : IDisposable
{
    private readonly SafeFileHandle handle=CreateJobObject(0,null);
    internal HostJob()
    {
        if(handle.IsInvalid)throw new Win32Exception();
        var limits=new ExtendedLimits {Basic=new(){Flags=0x2000}}; // KILL_ON_JOB_CLOSE
        if(!SetInformationJobObject(handle,9,ref limits,(uint)Marshal.SizeOf<ExtendedLimits>())){
            var error=new Win32Exception();handle.Dispose();throw error;
        }
    }
    internal void Assign(Process child)
    {
        if(!AssignProcessToJobObject(handle,child.SafeHandle))throw new Win32Exception();
    }
    internal uint Active()
    {
        if(!QueryInformationJobObject(handle,1,out var counts,(uint)Marshal.SizeOf<Accounting>(),out _))throw new Win32Exception();
        return counts.Active;
    }
    internal bool RetireDescendants()=>TerminateJobObject(handle,1);
    internal bool Contains(SafeProcessHandle process)
    {
        if(!IsProcessInJob(process,handle,out bool present))throw new Win32Exception();
        return present;
    }
    public void Dispose()=>handle.Dispose();

    [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
    {
        public long ProcessTime,JobTime;
        public uint Flags;
        public nuint MinWorkingSet,MaxWorkingSet;
        public uint MaxProcesses;
        public nuint Affinity;
        public uint Priority,Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;
        public nuint ProcessMemory,JobMemory,PeakProcess,PeakJob;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Accounting
    {
        public long TotalUser,TotalKernel,PeriodUser,PeriodKernel;
        public uint Faults,Total,Active,Terminated;
    }
    [DllImport("kernel32.dll",EntryPoint="CreateJobObjectW",SetLastError=true)]
    private static extern SafeFileHandle CreateJobObject(nint security,string? name);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job,int info,ref ExtendedLimits value,uint size);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job,int info,out Accounting values,uint size,out uint returned);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle child);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool TerminateJobObject(SafeFileHandle job,uint code);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool IsProcessInJob(SafeProcessHandle process,SafeFileHandle job,out bool result);
}
