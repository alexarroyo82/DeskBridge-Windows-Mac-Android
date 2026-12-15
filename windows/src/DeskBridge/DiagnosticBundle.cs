using System.IO.Compression;
using System.Text.Json;

namespace DeskBridge;

// Input files and every output column are independently allowlisted. In
// particular the profile, other reports and optional memory dumps are never zipped.
internal static class DiagnosticBundle
{
    internal sealed record Entry(DateTime Utc,long Tick,Guid Run,int Pid,long Created,string Role,
        int Event,long A,long B,long C,long D,long Group)
    {
        public string Build=>FlightRecorder.Build;
        public string Name=>((FlightId)Event).ToString();
    }
    private static readonly string[] roles=["host","supervisor"];
    private static readonly string[] suffixes=[".previous.jsonl",".jsonl",".incidents.previous.jsonl",".incidents.jsonl"];
    private const long FileLimit=8L*1024*1024;
    private static bool TryDecode(string line,string role,out Entry? entry)
    {
        entry=null;
        if(line.Length>2048)return false;
        try{
            using var doc=JsonDocument.Parse(line);var j=doc.RootElement;
            if(j.GetProperty("Build").GetString()!=FlightRecorder.Build ||
                !string.Equals(j.GetProperty("Role").GetString(),role,StringComparison.OrdinalIgnoreCase))return false;
            var id=(FlightId)j.GetProperty("Event").GetInt32();
            if(!Enum.IsDefined(id) || j.GetProperty("Name").GetString()!=id.ToString())return false;
            long N(string key)=>j.GetProperty(key).GetInt64();
            entry=new(j.GetProperty("Utc").GetDateTime().ToUniversalTime(),N("Tick"),j.GetProperty("Run").GetGuid(),
                j.GetProperty("Pid").GetInt32(),N("Created"),role,(int)id,N("A"),N("B"),N("C"),N("D"),N("Group"));
            return true;
        }catch(Exception e) when(e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or OverflowException){return false;}
    }
    // Only the supervisor writer uses this bounded best-effort lookback.
    internal static IEnumerable<byte[]> HostTail(string folder,Guid run,long hostPid)
    {
        var tail=new Queue<byte[]>(16);
        foreach(string name in new[]{"host.previous.jsonl","host.jsonl"}){
            try{
                var file=new FileInfo(Path.Combine(folder,name));
                if(!file.Exists||file.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                using var s=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                int length=(int)Math.Min(8192,s.Length);
                s.Seek(-length,SeekOrigin.End);byte[] buffer=new byte[length];
                int read=s.ReadAtLeast(buffer,length,false);
                using var lines=new StreamReader(new MemoryStream(buffer,0,read,false));
                while(lines.ReadLine() is {} line){
                    if(!TryDecode(line,"host",out var item)||item!.Run!=run||item.Pid!=hostPid)continue;
                    if(tail.Count==16)tail.Dequeue();
                    tail.Enqueue(JsonSerializer.SerializeToUtf8Bytes(item));
                }
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ }
        }
        return tail;
    }
    private static void Scan(string store,Action<string,Entry> consume,out long bytes,out int skipped)
    {
        string folder=Path.Combine(store,"flight-v1");bytes=0;skipped=0;
        if(!Directory.Exists(folder))return;
        FlightRecorder.EnsurePrivate(folder);
        foreach(string role in roles)foreach(string suffix in suffixes){
            var name=role+suffix;var info=new FileInfo(Path.Combine(folder,name));
            if(!info.Exists)continue;
            if(info.Attributes.HasFlag(FileAttributes.ReparsePoint)||info.Length>FileLimit){skipped++;continue;}
            FileStream stream;
            try{stream=new(info.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);}
            catch(FileNotFoundException){skipped++;continue;}
            using(stream){
                long size=stream.Length;
                if(size>FileLimit){skipped++;continue;}
                bytes+=size;
                // Snapshot a bounded prefix, even if the active writer appends or rotates.
                byte[] buffer=new byte[(int)size];int read=stream.ReadAtLeast(buffer,buffer.Length,false);
                using var lines=new StreamReader(new MemoryStream(buffer,0,read,false));
                while(lines.ReadLine() is {} line){
                    if(TryDecode(line,role,out var value) || role=="supervisor" && suffix.StartsWith(".incidents",StringComparison.Ordinal) && TryDecode(line,"host",out value))consume(name,value!);else skipped++;
                }
            }
        }
    }
    internal static string Export(string store)
    {
        string dir=Path.Combine(store,"diagnostic-exports");FlightRecorder.EnsurePrivate(dir);
        string path=Path.Combine(dir,$"DeskBridge-Diagnostics-{DateTime.UtcNow:yyyyMMdd-HHmmss'Z'}-{Guid.NewGuid():N}.zip");
        string pending=path+".partial";
        try{
            using(var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var zip=new ZipArchive(output,ZipArchiveMode.Create)){
                string current="";StreamWriter? writer=null;
                try{
                    Scan(store,(name,row)=>{
                        if(name!=current){writer?.Dispose();writer=new(zip.CreateEntry(name,CompressionLevel.Fastest).Open());current=name;}
                        writer!.WriteLine(JsonSerializer.Serialize(row));
                    },out var bytes,out var skipped);
                    writer?.Dispose();writer=null;
                    using var meta=new StreamWriter(zip.CreateEntry("summary.json").Open());
                    meta.Write(JsonSerializer.Serialize(new{Schema=1,Build=FlightRecorder.Build,ExaminedBytes=bytes,SkippedRowsOrFiles=skipped}));
                }finally{writer?.Dispose();}
            }
            File.Move(pending,path);return path;
        }finally{if(File.Exists(pending))File.Delete(pending);}
    }
    internal static string Status(string store)
    {
        var log=FlightRecorder.Current;
        Entry? incident=null,health=null,broker=null,latency=null,retired=null,process=null;
        static void Latest(ref Entry? last,Entry row){if(last==null||row.Tick>=last.Tick)last=row;}
        Scan(store,(_,r)=>{
            var id=(FlightId)r.Event;
            if(IncidentArchive.Important(id,r.B,r.C) && (incident==null||r.Utc>=incident.Utc))incident=r;
            if(log==null || r.Run!=log.RunId)return;
            if(id==FlightId.Process)Latest(ref process,r);
            if(id is FlightId.Health or FlightId.HealthSample)Latest(ref health,r);
            if(id==FlightId.BrokerHealth)Latest(ref broker,r);
            if(id==FlightId.BrokerDecision)Latest(ref retired,r);
            if(id==FlightId.LocalLatency && r.C>0)Latest(ref latency,r);
        },out var bytes,out var skipped);
        string reason=incident==null?"None retained":((FlightId)incident.Event switch{
            FlightId.Health=>"Sustained Host UI stall",FlightId.WorkerExit=>"Unexpected Host exit",
            FlightId.SlowOutput=>"Slow local output",_=>((RecoveryStop)(incident.C&255)).ToString()})+" · "+incident.Utc.ToLocalTime().ToString("g");
        string host=health==null || process!=null && process.Tick>health.Tick && process.A!=health.A?"Awaiting probe":health.B switch{1=>"Progressing",2=>"Delayed",3=>"Stalled",_=>"Starting"};
        if(health!=null && DateTime.UtcNow-health.Utc>TimeSpan.FromSeconds(7))host+=" (last observation "+health.Utc.ToLocalTime().ToString("T")+")";
        string owner=broker==null?"Awaiting sharing":retired!=null && retired.A==broker.A && retired.B==broker.B && retired.Tick>=broker.Tick?"Retired":
            $"PID {broker.A}, last observed pulse age {broker.C} ms at {broker.Utc.ToLocalTime():T}";
        string latencyText=latency==null?"No active window recorded":$"{latency.C} local calls, peak {latency.D/1000.0:F2} ms at {latency.Utc.ToLocalTime():T}";
        return $"Routine recorder  {(log==null?"Disabled":log.StorageHealthy?"Active":"Starting or storage unavailable")}\nBuild  {FlightRecorder.Build}\nApplication uptime  {(log==null?"—":TimeSpan.FromMilliseconds(Environment.TickCount64-log.Started).ToString(@"d\.hh\:mm\:ss"))}\nHost UI  {host}\nBroker  {owner}\nRecent local input  {latencyText}\nLatest incident  {reason}\nDiagnostic records  {bytes/1048576.0:F2} MiB · skipped {skipped} legacy or unreadable rows/files";
    }
}
