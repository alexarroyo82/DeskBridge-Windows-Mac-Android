using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DeskBridge;

internal readonly record struct OwnedProcess(string Role,int Pid,long Created);

// Persist only the PIDs and creation times of roles this coordinator launches.
// This is a read-only recovery fence after a crash, never termination authority.
internal static class GenerationLedger
{
    private const string Format="DeskBridge-owned-generation-v1";

    internal static void Claim(string path,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        using var self=Process.GetCurrentProcess();
        var owner=Identity(self,"supervisor");
        FileStream stream;
        try{stream=new(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException) when(File.Exists(path)){
            stream=new(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            try {
                var prior=Read(stream);
                // Records are appended in creation order. Once a parent is
                // known dead, it cannot publish any further child capability.
                foreach(var process in prior){
                    cancellation.ThrowIfCancellationRequested();
                    using var exact=OpenExact(process,cancellation);
                    if(exact is not null&&Wait(exact)!=0)
                        throw new IOException($"Previous DeskBridge {process.Role} has not signaled exit (PID {process.Pid}). Launch blocked.");
                }
                cancellation.ThrowIfCancellationRequested();
                stream.SetLength(0);
            }catch{stream.Dispose();throw;}
        }
        using(stream)Write(stream,Format+"\n"+Line(owner));
    }

    internal static void Add(string path,Process child,string role)
    {
        var item=Identity(child,role);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Write,FileShare.None);
        stream.Seek(0,SeekOrigin.End);Write(stream,Line(item));
    }
    internal static OwnedProcess[] Read(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        return Read(stream);
    }
    private static OwnedProcess[] Read(FileStream stream)
    {
        // A crash partway through the last FILETIME must not turn a shorter
        // but parseable number into apparent evidence of PID reuse.
        if(stream.Length==0 || stream.Seek(-1,SeekOrigin.End)<0 || stream.ReadByte()!='\n')
            throw new IOException("Previous generation record is incomplete. Launch blocked.");
        stream.Position=0;
        using var reader=new StreamReader(stream,Encoding.UTF8,leaveOpen:true);
        if(reader.ReadLine()!=Format)throw new IOException("Previous generation record is missing or unsupported. Exit could not be verified.");
        var result=new List<OwnedProcess>();
        while(reader.ReadLine() is {} line){
            var parts=line.Split(' ');
            if(parts.Length!=3||parts[0] is not ("supervisor" or "host" or "coordinator" or "broker")||
                !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int pid)||pid<=4||
                !long.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out long created)||created<=0)
                throw new IOException("Previous generation record is incomplete. Exit could not be verified.");
            result.Add(new(parts[0],pid,created));
        }
        if(result.Count==0||result[0].Role!="supervisor")throw new IOException("Previous supervisor identity is missing. Launch blocked.");
        bool host=false, coordinator=false;
        foreach(var item in result.Skip(1)){
            switch(item.Role){
                case "host" when !host: host=true;break;
                case "coordinator" when host: coordinator=true;break;
                case "broker" when coordinator: break;
                default: throw new IOException("Previous generation has an invalid launch hierarchy. Launch blocked.");
            }
        }
        return [..result];
    }
    private static string Line(OwnedProcess item)=>FormattableString.Invariant($"{item.Role} {item.Pid} {item.Created}\n");
    private static void Write(FileStream stream,string value)
    {
        stream.Write(Encoding.UTF8.GetBytes(value));stream.Flush(true);
    }
    private static OwnedProcess Identity(Process process,string role)
    {
        if(!GetProcessTimes(process.SafeHandle,out long created,out _,out _,out _))throw new Win32Exception();
        return new(role,process.Id,created);
    }
    internal static SafeProcessHandle? OpenExact(OwnedProcess item,CancellationToken cancellation=default)
    {
        var process=OpenProcess(0x00101000,false,item.Pid); // synchronize + query limited only
        if(process.IsInvalid){
            int error=Marshal.GetLastWin32Error();process.Dispose();
            if(error==87)return null;
            if(error==5){
                // Waiting and querying are different rights. A query-only match
                // cannot prove exit, but a different creation FILETIME proves reuse.
                using var query=OpenProcess(0x1000,false,item.Pid);
                if(!query.IsInvalid&&GetProcessTimes(query,out long observed,out _,out _,out _)){
                    if(observed>0&&observed!=item.Created)return null;
                    throw new Win32Exception(error,$"Previous {item.Role} identity matches PID {item.Pid}; Windows denied the exit wait. Launch blocked.");
                }
                if(ProcessBirth.ProvesDifferent(item.Pid,item.Created,cancellation))return null;
            }
            throw new Win32Exception(error,$"Cannot verify previous {item.Role} exit (PID {item.Pid}, Win32 {error}). Launch blocked.");
        }
        if(!GetProcessTimes(process,out long created,out _,out _,out _)){
            var error=new Win32Exception();process.Dispose();throw error;
        }
        if(created==item.Created)return process;
        process.Dispose();return null; // Same PID, different kernel process.
    }
    internal static uint Wait(SafeProcessHandle process)=>WaitForSingleObject(process,0);
    internal static uint Wait(SafeProcessHandle process,uint milliseconds)=>WaitForSingleObject(process,milliseconds);

    [DllImport("kernel32.dll",SetLastError=true)] private static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int pid);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetProcessTimes(SafeProcessHandle process,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint WaitForSingleObject(SafeProcessHandle process,uint ms);
}
