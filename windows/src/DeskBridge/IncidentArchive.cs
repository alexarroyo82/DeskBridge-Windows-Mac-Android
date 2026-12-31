namespace DeskBridge;

// Called exclusively by the existing background recorder writer. Two independently
// rotating incident segments per role preserve evidence across routine rotations.
internal sealed class IncidentArchive(string prefix,int limit,Guid run)
{
    private readonly Queue<byte[]> recent=new(16);
    private int following;
    internal static bool Important(FlightId id,long b,long c)=>id switch {
        FlightId.Health=>b==3,
        FlightId.BrokerDecision=>(RecoveryStop)(c&255) is RecoveryStop.UiExpired or RecoveryStop.BrokerExpired
            or RecoveryStop.CoordinatorExpired or RecoveryStop.InputFault or RecoveryStop.InputExpired or RecoveryStop.Overflow,
        FlightId.WorkerExit or FlightId.SlowOutput=>true,
        _=>false
    };
    internal void Observe(FlightRecorder.Row row,byte[] bytes)
    {
        bool trigger=Important(row.Id,row.B,row.C);
        if(trigger || following>0 || row.Group!=0 || row.Id is FlightId.FileGrant or FlightId.PeerSuspend or FlightId.Endpoint or FlightId.UiExpiryContext or FlightId.SharingRecovery){
            string path=prefix+".incidents.jsonl";
            using(var batch=new MemoryStream()){
                void Add(byte[] line){batch.Write(line);batch.WriteByte(10);}
                if(trigger && following==0)foreach(var prior in recent)Add(prior);
                if(row.Id==FlightId.WorkerExit || row.Id==FlightId.Health && row.B==3){
                    foreach(var prior in DiagnosticBundle.HostTail(Path.GetDirectoryName(prefix)!,run,row.A))Add(prior);
                }
                Add(bytes);
                if(batch.Length>limit){batch.SetLength(0);batch.Position=0;Add(bytes);}
                var info=new FileInfo(path);
                if(info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Unsafe incident file");
                if(info.Exists && info.Length+batch.Length>limit)File.Move(path,prefix+".incidents.previous.jsonl",true);
                using var output=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);
                batch.Position=0;batch.CopyTo(output);
            }
            following=trigger?20:Math.Max(0,following-1);
        }
        if(recent.Count==16)recent.Dequeue();
        recent.Enqueue(bytes);
    }
}
