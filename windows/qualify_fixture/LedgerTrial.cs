using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DeskBridge;

internal static class LedgerTrial
{
    private static Process Launch(string path,string mode){
        var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
        info.ArgumentList.Add("ledger-child");info.ArgumentList.Add(path);info.ArgumentList.Add(mode);
        return Process.Start(info)!;
    }
    // The ACL belongs only to this short-lived test process. No external PID or
    // object can be supplied. It terminates normally even if its observer dies.
    internal static int Child(string path,string mode){
        using var self=Process.GetCurrentProcess();
        if(mode=="exit")return 0;
        long created=self.StartTime.ToFileTimeUtc();
        if(mode is "query" or "deny"){
            string sddl=mode=="deny"?"D:P":"D:P(A;;0x1000;;;"+WindowsIdentity.GetCurrent().User!.Value+")";
            if(!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl,1,out var sd,out _))throw new Win32Exception();
            try{if(!SetKernelObjectSecurity(GetCurrentProcess(),4,sd))throw new Win32Exception();}
            finally{LocalFree(sd);}
        }
        File.WriteAllText(path+".tmp",created.ToString(CultureInfo.InvariantCulture));
        File.Move(path+".tmp",path+".ready");
        long end=Environment.TickCount64+45000;
        while(!File.Exists(path+".finish")&&Environment.TickCount64<end)Thread.Sleep(20);
        return 0;
    }
    internal static int Run(string folder){
        if(Directory.Exists(folder))return 64;
        Directory.CreateDirectory(folder);
        string fence=Path.Combine(folder,"host-generation.open");
        var checks=new List<string>();
        void Check(bool value,string name){if(!value)throw new IOException(name);checks.Add(name);}
        const string header="DeskBridge-owned-generation-v1\n";
        using var previous=Launch(Path.Combine(folder,"original-owner"),"exit");
        long oldTime=previous.StartTime.ToFileTimeUtc();
        if(!previous.WaitForExit(5000))throw new TimeoutException();
        var old=new OwnedProcess("supervisor",previous.Id,oldTime);
        string Row(OwnedProcess r)=>FormattableString.Invariant($"{r.Role} {r.Pid} {r.Created}\n");
        string? error=null;
        try{
            foreach(string mode in new[]{"query","deny"}){
                string control=Path.Combine(folder,mode);
                using var child=Launch(control,mode);
                try{
                    if(!SpinWait.SpinUntil(()=>File.Exists(control+".ready")||child.HasExited,6000)||child.HasExited)throw new IOException("Fixture child failed to start");
                    long created=long.Parse(File.ReadAllText(control+".ready"),CultureInfo.InvariantCulture);
                    var actual=new OwnedProcess("host",child.Id,created);
                    var recycled=actual with{Created=created-TimeSpan.TicksPerDay}; // legacy row from an earlier generation
                    Check(created>0&&child.Id!=previous.Id,"Native fixture identity recorded: "+mode);
                    using(var full=OpenProcess(0x101000,false,child.Id)){
                        int win32=Marshal.GetLastWin32Error();Check(full.IsInvalid&&win32==5,"Combined wait/query denied by Windows: "+mode);
                    }
                    using(var limited=OpenProcess(0x1000,false,child.Id))Check(limited.IsInvalid==(mode=="deny"),"Query-only access matches fixture: "+mode);
                    string rows=header+Row(old)+Row(recycled);
                    File.WriteAllText(fence,rows);
                    bool refused=false;
                    try{Baseline.GenerationLedger.Claim(fence);}catch(Win32Exception e) when(e.NativeErrorCode==5){refused=true;}
                    Check(refused&&File.ReadAllText(fence)==rows,"Original sealed source reproduced Win32 5 and preserved stale fence: "+mode);
                    GenerationLedger.Claim(fence);
                    Check(GenerationLedger.Read(fence).Single().Pid==Environment.ProcessId&&!child.HasExited,"New claim accepted stale identity while foreign process survived: "+mode);
                    Check(Baseline.GenerationLedger.Read(fence).Single().Pid==Environment.ProcessId,"Prior release reads the revised supervisor's ledger: "+mode);
                    bool oldBlocked=false;
                    try{Baseline.GenerationLedger.Claim(fence);}catch(IOException){oldBlocked=true;}
                    Check(oldBlocked,"Rollback release also refuses a live new supervisor: "+mode);
                    refused=false;
                    try{using var h=GenerationLedger.OpenExact(actual);}catch(Win32Exception e) when(e.NativeErrorCode==5){refused=true;}
                    Check(refused&&!child.HasExited,"Same live child identity remains fenced: "+mode);
                    refused=false;
                    if(mode=="deny"){
                        try{using var h=GenerationLedger.OpenExact(actual with{Created=created-9});}catch(Win32Exception e) when(e.NativeErrorCode==5){refused=true;}
                        Check(refused,"CIM precision ambiguity blocks the claim");
                        using(var allowed=new RecoveryChannel())allowed.VerifyStartup(Path.Combine(folder,"stale"),header+Row(old)+Row(recycled),false);
                        Check(!child.HasExited,"Published supervisor launched a responsive Host over the stale legacy row, then its entire job exited; unrelated process survived");
                        using(var blocked=new RecoveryChannel())blocked.VerifyStartup(Path.Combine(folder,"surviving"),header+Row(old)+Row(actual),true);
                        Check(!child.HasExited,"Published blocked supervisor exited cleanly without launching a Host, clearing its fence or disturbing the survivor");
                        File.WriteAllText(fence,header+Row(recycled with{Role="supervisor"}));
                        GenerationLedger.Claim(fence);
                        Check(GenerationLedger.Read(fence).Single().Pid==Environment.ProcessId&&!child.HasExited,"Protected recycled supervisor PID handled without any parent assumption");
                    }
                }finally{File.WriteAllText(control+".finish","");if(!child.WaitForExit(5000))throw new IOException("Child did not exit normally");}
            }
            long? utc=ProcessBirth.ParseDate("20261128220000.123456+000");
            Check(utc>0&&utc==ProcessBirth.ParseDate("20261128160000.123456-360"),"Explicit CIM time zones give identical UTC birth times");
            Check(ProcessBirth.ParseDate("20261128******.******+***")==null&&!ProcessBirth.Different(oldTime,null),"Partial or missing birth times cannot release a fence");
            Check(!ProcessBirth.Different(oldTime,oldTime+TimeSpan.TicksPerSecond),"Conservative provider precision boundary blocks");
            foreach(string broken in new[]{header+Row(old).TrimEnd('\n'),header+Row(old)+Row(old with{Role="broker"})}){
                File.WriteAllText(fence,broken);bool blocked=false;
                try{GenerationLedger.Claim(fence);}catch(IOException){blocked=true;}
                Check(blocked&&File.ReadAllText(fence)==broken,"Incomplete or inconsistent ledger preserved");
            }
        }catch(Exception e){error=e.ToString();}
        File.WriteAllText(Path.Combine(folder,"result.json"),JsonSerializer.Serialize(new{checks,error},new JsonSerializerOptions{WriteIndented=true}));
        return error==null?0:1;
    }
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint p);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int pid);
    [DllImport("advapi32.dll",SetLastError=true)] private static extern bool SetKernelObjectSecurity(nint handle,uint info,nint descriptor);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text,uint version,out nint sd,out uint bytes);
}
