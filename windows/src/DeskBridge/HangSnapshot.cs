using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskBridge;

// The helper accepts only handles duplicated into it by the same-user supervisor.
// Its stdin is private. It never opens a target by name and cannot choose an output path.
internal static class HangSnapshot
{
    internal const long Limit=64L*1024*1024;
    internal static Task<int> Start(Process host,HostJob generation,FlightRecorder recorder,int ui,bool sensitive)
    {
        if(!generation.Contains(host.SafeHandle)||RecoveryChannel.Wait(host)!=258)throw new IOException("Generation retired");
        int pid=host.Id;long created=host.StartTime.ToUniversalTime().ToFileTimeUtc();
        nint self=GetCurrentProcess();
        if(!DuplicateHandle(self,host.SafeHandle,self,out nint pinned,sensitive?0x100410u:0x100400u,false,0))throw new Win32Exception();
        var target=new SafeProcessHandle(pinned,true);
        return Task.Run(async ()=>{
            using(target){
                try{
                    try{RetainHistory(recorder);}catch(Exception e){recorder.Emit(FlightId.Cleanup,2,e.HResult);}
                    return await Run(target,pid,created,ui,recorder,sensitive).ConfigureAwait(false);
                }
                catch(Exception e){return e.HResult;}
            }
        }).WaitAsync(TimeSpan.FromSeconds(20));
    }
    private static void RetainHistory(FlightRecorder recorder){
        FlightRecorder.EnsurePrivate(recorder.Folder);
        string incident=Path.Combine(recorder.Folder,"last-incident");FlightRecorder.EnsurePrivate(incident);
        // Fixed names only. Snapshot at most one segment per file; a concurrent
        // rotation can shorten history but cannot make a copy grow without bound.
        foreach(string role in new[]{"host","supervisor"})foreach(string suffix in new[]{".previous.jsonl",".jsonl"}){
            string source=Path.Combine(recorder.Folder,role+suffix),destination=Path.Combine(incident,role+suffix);
            File.Delete(destination);
            var info=new FileInfo(source);if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)continue;
            using var read=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            int remaining=(int)Math.Min(read.Length,recorder.SegmentBytes);
            using var write=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            var buffer=new byte[65536];
            while(remaining>0){int n=read.Read(buffer,0,Math.Min(buffer.Length,remaining));if(n==0)break;write.Write(buffer,0,n);remaining-=n;}
        }
    }
    private static async Task<int> Run(SafeProcessHandle target,int pid,long created,int ui,FlightRecorder recorder,bool sensitive)
    {
        string dir=Path.Combine(recorder.Folder,"sensitive"),partial=Path.Combine(dir,"hang.partial");
        FileStream? output=null;
        using var tree=new HostJob();
        var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
        if(Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"DeskBridge.dll"));
        info.ArgumentList.Add(sensitive?"--flight-snapshot":"--flight-metadata");
        bool ownPartial=false;
        try{
            if(sensitive){
                FlightRecorder.EnsurePrivate(recorder.Folder);FlightRecorder.EnsurePrivate(dir);
                // Refuse an interrupted capture until the owner reviews/removes the partial file.
                output=new FileStream(partial,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read);
                ownPartial=true;
            }
            using var p=Process.Start(info)??throw new IOException("Capture helper failed");
            tree.Assign(p);
            nint self=GetCurrentProcess();
            if(!DuplicateHandle(self,target,p.Handle,out nint remote,0,false,2))throw new Win32Exception();
            nint dest=0;
            if(output!=null&&!DuplicateHandle(self,output.SafeFileHandle,p.Handle,out dest,0,false,2))throw new Win32Exception();
            await p.StandardInput.WriteLineAsync(FormattableString.Invariant($"{remote.ToInt64()} {dest.ToInt64()} {pid} {created} {ui}"));
            p.StandardInput.Close();
            var read=p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(sensitive?15:5)).ConfigureAwait(false);
            var metadata=new List<object>();
            foreach(string line in (await read).Split('\n',StringSplitOptions.RemoveEmptyEntries).Take(67)){
                var a=line.Trim().Split(' ');
                if(a.Length==4&&a[0] is "W" or "T"&&int.TryParse(a[1],out int b)&&int.TryParse(a[2],out int c)&&int.TryParse(a[3],out int d)){
                    var id=a[0]=="W"?FlightId.WaitChain:FlightId.WaitState;
                    recorder.Emit(id,pid,b,c,d);
                    metadata.Add(new{Event=(int)id,A=pid,B=b,C=c,D=d});
                }
            }
            try{
                string incident=Path.Combine(recorder.Folder,"last-incident");FlightRecorder.EnsurePrivate(incident);
                string file=Path.Combine(incident,"threads.json");File.Delete(file);
                using var report=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                System.Text.Json.JsonSerializer.Serialize(report,new{Utc=DateTime.UtcNow,Pid=pid,Created=created,UiTid=ui,Exit=p.ExitCode,Threads=metadata});
            }catch(Exception e){recorder.Emit(FlightId.Cleanup,3,e.HResult);}
            if(p.ExitCode!=0)return p.ExitCode;
            if(output!=null){
                output.Position=0;var header=new byte[4];
                if(output.Length>Limit||output.Read(header)!=4||!header.AsSpan().SequenceEqual("MDMP"u8))return 65;
                output.Dispose();output=null;
                File.Move(partial,Path.Combine(dir,"hang.dmp"),true);ownPartial=false;
            }
            return 0;
        }finally{
            tree.Dispose();output?.Dispose();
            if(ownPartial)File.Delete(partial);
        }
    }
    internal static int Child(bool sensitive)
    {
        try{
            string? line=Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            var a=line?.Split(' ');if(a?.Length!=5)return 64;
            var n=a.Select(long.Parse).ToArray();
            using var target=new SafeProcessHandle((nint)n[0],true);
            int pid=GetProcessId(target);
            if(pid<=0||pid!=n[2]||!GetProcessTimes(target,out long created,out _,out _,out _)||created!=n[3]||
                GenerationLedger.Wait(target)!=258||sensitive!=(n[1]!=0))return 65;
            using var monitored=Process.GetProcessById(pid);
            var threads=monitored.Threads.Cast<ProcessThread>().ToArray();
            bool ownsUi=threads.Any(t=>t.Id==n[4]);
            try{
                foreach(var t in threads.OrderByDescending(t=>t.Id==n[4]).Take(64)){
                    try{var state=t.ThreadState;Console.WriteLine($"T {t.Id} {(int)state} {(state==System.Diagnostics.ThreadState.Wait?(int)t.WaitReason:-1)}");}
                    catch(InvalidOperationException){}
                }
                if(ownsUi)WaitChain((int)n[4]);
            }finally{foreach(var t in threads)t.Dispose();}
            if(!sensitive)return 0;
            using var file=new SafeFileHandle((nint)n[1],true);
            return Dump(target,pid,file);
        }catch(Exception e){return e.HResult;}
    }
    private static void WaitChain(int tid){
        var wct=OpenThreadWaitChainSession(0,0);
        if(wct==0){Console.WriteLine($"W 0 0 {Marshal.GetLastWin32Error()}");return;}
        var nodes=Marshal.AllocHGlobal(16*512);
        try{
            int count=16;bool ok=GetThreadWaitChain(wct,0,0,tid,ref count,nodes,out bool cycle);
            int error=ok?0:Marshal.GetLastWin32Error();
            Console.WriteLine($"W {(ok?count:0)} {(ok&&cycle?1:0)} {error}");
        }finally{Marshal.FreeHGlobal(nodes);CloseThreadWaitChainSession(wct);}
    }

    // MINIDUMP_CALLBACK_INPUT uses four-byte packing in minidumpapiset.h on x64.
    // Handle DbgHelp's alternate I/O callbacks to enforce the limit before each write.
    internal static bool Fits(long at,uint size)=>at>=0&&at<=Limit&&size<=Limit-at;
    private static unsafe int Dump(SafeProcessHandle target,int pid,SafeFileHandle file){
        if(IntPtr.Size!=8)return 64;
        Callback handler=(context,input,output)=>{
            try{
                switch(Marshal.ReadInt32(input,12)){
                    case 11: Marshal.WriteInt32(output,1);break; // IoStart, S_FALSE requests alternate output
                    case 12:
                        long at=Marshal.ReadInt64(input,24);uint bytes=(uint)Marshal.ReadInt32(input,40);
                        if(!Fits(at,bytes)){Marshal.WriteInt32(output,unchecked((int)0x80070070));return true;}
                        RandomAccess.Write(file,new ReadOnlySpan<byte>((void*)Marshal.ReadIntPtr(input,32),(int)bytes),at);
                        Marshal.WriteInt32(output,0);break;
                    case 13: Marshal.WriteInt32(output,0);break;
                }
                return true;
            }catch(Exception e){Marshal.WriteInt32(output,e.HResult);return true;}
        };
        var callback=new CallbackInfo{Routine=Marshal.GetFunctionPointerForDelegate(handler)};
        // Supplying no native output file prevents an unbounded fallback write.
        bool success=MiniDumpWriteDump(target,pid,0,0x1000,0,0,ref callback);
        int result=success?0:Marshal.GetLastWin32Error();GC.KeepAlive(handler);return result;
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]private delegate bool Callback(nint context,nint input,nint output);
    [StructLayout(LayoutKind.Sequential)] private struct CallbackInfo{public nint Routine,Context;}
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dbghelp.dll",SetLastError=true)]private static extern bool MiniDumpWriteDump(SafeProcessHandle process,int pid,nint file,uint type,nint exception,nint streams,ref CallbackInfo callback);
    [DllImport("kernel32.dll")]private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool DuplicateHandle(nint source,SafeHandle handle,nint destination,out nint duplicate,uint access,bool inherit,uint options);
    [DllImport("kernel32.dll")]private static extern int GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll")]private static extern bool GetProcessTimes(SafeProcessHandle h,out long creation,out long exit,out long kernel,out long user);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern nint OpenThreadWaitChainSession(uint flags,nint callback);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool GetThreadWaitChain(nint session,nint context,uint flags,int tid,ref int count,nint nodes,out bool cycle);
    [DllImport("advapi32.dll")]private static extern void CloseThreadWaitChainSession(nint session);
}
