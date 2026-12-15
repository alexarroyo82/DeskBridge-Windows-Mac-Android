using System.Text.Json;
using System.Threading.Channels;

namespace DeskBridge;

// Always available for mobile lifecycle failures. Fixed labels and numeric
// metadata only; no addresses, identities, leases, exception messages or payloads.
internal enum MobileEvent { ListenerStarting,ListenerReady,ListenerFault,NoPrivateAddress,AdmissionBusy,AdmissionRate,AuthenticationFailed,AuthenticationTimeout,IdentityRejected,SessionBound,SessionBusy,SessionRetired,SessionClosed,SessionFault,UiTimeout,Stopping }
internal sealed class MobileDiagnostics : IDisposable
{
    private readonly Channel<string> lines=Channel.CreateBounded<string>(new BoundedChannelOptions(256){SingleReader=true,FullMode=BoundedChannelFullMode.Wait});
    private readonly Task writer;
    private long ordinal,dropped;
    internal long Dropped=>Interlocked.Read(ref dropped);
    internal Task Completion=>writer;
    internal MobileDiagnostics(string path)
    {
        writer=Task.Run(async()=>{
            await foreach(var line in lines.Reader.ReadAllAsync())try {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if(File.Exists(path)&&new FileInfo(path).Length>512*1024)File.Move(path,path+".previous",true);
                await File.AppendAllTextAsync(path,line+Environment.NewLine).ConfigureAwait(false);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        });
    }
    internal void Record(MobileEvent kind,Exception? error=null,int count=0)
    {
        var line=JsonSerializer.Serialize(new{Utc=DateTime.UtcNow,Ordinal=Interlocked.Increment(ref ordinal),Event=kind.ToString(),ErrorType=error?.GetType().Name,ErrorCode=error?.HResult,NativeCode=error is System.ComponentModel.Win32Exception native?(int?)native.NativeErrorCode:null,Count=count,Dropped=Interlocked.Read(ref dropped)});
        if(!lines.Writer.TryWrite(line))Interlocked.Increment(ref dropped);
    }
    public void Dispose()=>lines.Writer.TryComplete(); // Never join disk I/O on UI.
}
