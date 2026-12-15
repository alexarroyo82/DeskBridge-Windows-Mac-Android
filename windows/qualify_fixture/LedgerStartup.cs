using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace DeskBridge;

// Compiled into the separate fixture only. The subject is the adjacent published
// candidate, started through its private synthetic supervisor bootstrap.
internal sealed partial class RecoveryChannel
{
    internal void VerifyStartup(string store,string original,bool blocked)
    {
        string exe=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","portable","DeskBridge.exe"));
        if(FileVersionInfo.GetVersionInfo(exe).ProductVersion?.StartsWith("2.4.0-recovery.1",StringComparison.Ordinal)!=true)
            throw new IOException("Wrong isolated subject");
        Directory.CreateDirectory(store);
        string fence=Path.Combine(store,"host-generation.open");
        File.WriteAllText(fence,original);
        using var job=new HostJob();
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,WorkingDirectory=store};
        start.ArgumentList.Add("--exit-test-supervisor");start.ArgumentList.Add("--synthetic");
        using var subject=Process.Start(start)!;
        job.Assign(subject);
        if(!DuplicateHandle(GetCurrentProcess(),section,subject.SafeHandle,out var duplicate,0,false,2))throw new Win32Exception();
        subject.StandardInput.WriteLine(duplicate.ToInt64().ToString(CultureInfo.InvariantCulture));
        subject.StandardInput.WriteLine(store);subject.StandardInput.Close();
        var phase=blocked?HostPhase.Blocked:HostPhase.Ready;
        if(!SpinWait.SpinUntil(()=>(HostPhase)this[RecoveryField.AppPhase]==phase||subject.HasExited,12000)||subject.HasExited)
            throw new IOException("Expected private supervisor state "+phase+"; observed "+(HostPhase)this[RecoveryField.AppPhase]);
        if(blocked){
            if(job.Active()!=1||File.ReadAllText(fence)!=original)throw new IOException("Surviving generation was disturbed");
        }else if(!GenerationLedger.Read(fence).Any(x=>x.Role=="host")||job.Active()<2)throw new IOException("New Host did not start");
        var window=new nint(this[RecoveryField.AppWindow]);
        _=GetWindowThreadProcessId(window,out var pid);
        if(pid!=subject.Id||!PostMessageW(window,0x10,0,0))throw new IOException("Unable to close verified test window");
        if(!subject.WaitForExit(10000)||subject.ExitCode!=0||job.Active()!=0)throw new IOException("Supervisor or Host exit incomplete");
        if(blocked?File.ReadAllText(fence)!=original:File.Exists(fence))throw new IOException("Incorrect final fence");
    }
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll",ExactSpelling=true)] private static extern bool PostMessageW(nint window,uint msg,nint w,nint l);
}
