using System.Text.Json;

namespace DeskBridge;

internal sealed class DiagnosticLog(string path)
{
    internal bool Enabled {get;set;}
    private readonly System.Threading.Channels.Channel<string> pending=System.Threading.Channels.Channel.CreateBounded<string>(256);
    private int draining;
    private long dropped;
    private void Schedule(){
        if(Interlocked.CompareExchange(ref draining,1,0)!=0)return;
        _=Task.Run(()=>{
            try{
                while(pending.Reader.TryRead(out var row)){
                    try{
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        if(File.Exists(path)&&new FileInfo(path).Length>512*1024)File.Move(path,path+".previous",true);
                        File.AppendAllText(path,row);
                    }catch(IOException){Interlocked.Increment(ref dropped);}catch(UnauthorizedAccessException){Interlocked.Increment(ref dropped);}
                }
            }finally{Volatile.Write(ref draining,0);if(pending.Reader.TryPeek(out _))Schedule();}
        });
    }
    private long ordinal;
    // Only fixed event/kind/state labels, random IDs, counts and exception type/
    // numeric code are accepted. Never pass payloads, text, keys or messages.
    internal void Record(string category,string kind="",string? id=null,string state="",int count=0,Exception? error=null,long? sequence=null,int? previousCount=null,string? imageId=null,uint? clipboardSequence=null)
    {
        if(!Enabled)return;
        var line=JsonSerializer.Serialize(new {Utc=DateTime.UtcNow,Ordinal=Interlocked.Increment(ref ordinal),Event=category,Kind=kind,Id=Guid.TryParse(id,out _)?id:null,State=state,Count=count,Sequence=sequence,PreviousCount=previousCount,ImageId=Guid.TryParse(imageId,out _)?imageId:null,ClipboardSequence=clipboardSequence,ErrorType=error?.GetType().Name,ErrorCode=error?.HResult})+Environment.NewLine;
        if(pending.Writer.TryWrite(line))Schedule();else if((Interlocked.Increment(ref dropped)&255)==1)FlightRecorder.Note(FlightId.Loss,Volatile.Read(ref dropped),1);
    }
}
