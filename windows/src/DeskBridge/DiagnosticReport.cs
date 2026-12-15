using System.Text.Json;

namespace DeskBridge;

// Explicit CLI export reads only bounded metadata logs, never collection journals,
// clipboard APIs, screenshots or credentials. Unknown properties are discarded.
internal static class DiagnosticReport
{
    internal static void Create(string folder,string output)
    {
        var events=new List<Dictionary<string,object?>>();int skipped=0;
        foreach(string logName in new[]{"diagnostics.jsonl.previous","diagnostics.jsonl","mobile-connections.jsonl.previous","mobile-connections.jsonl"}) {
            string path=Path.Combine(folder,logName);if(!File.Exists(path))continue;
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(stream.Length>1024*1024) {skipped++;continue;}
            using var reader=new StreamReader(stream);
            while(reader.ReadLine() is {} line) {
                if(line.Length>4000) {skipped++;continue;}
                try {
                    using var doc=JsonDocument.Parse(line);var root=doc.RootElement;var item=new Dictionary<string,object?>();
                    foreach(string field in new[]{"Utc","Event","Kind","Id","State","Count","Sequence","PreviousCount","ImageId","ClipboardSequence","Ordinal","ErrorType","ErrorCode","NativeCode","Dropped"}) {
                        string name=field;
                        if(!root.TryGetProperty(name,out var value))continue;
                        if(value.ValueKind==JsonValueKind.Null) {item[name]=null;continue;}
                        if(name is "Count" or "Sequence" or "PreviousCount" or "ClipboardSequence" or "Ordinal" or "ErrorCode" or "NativeCode" or "Dropped") {if(value.TryGetInt64(out long number))item[name]=number;continue;}
                        if(value.ValueKind!=JsonValueKind.String)continue;
                        string text=value.GetString()!;
                        if(name is "Id" or "ImageId") {if(Guid.TryParse(text,out var id))item[name]=id.ToString();}
                        else if(name=="Utc") {if(value.TryGetDateTime(out var time))item[name]=time;}
                        else if(text.Length<=80&&text.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_'))item[name]=text;
                    }
                    if(item.ContainsKey("Utc")&&item.ContainsKey("Event"))events.Add(item);
                }catch(JsonException) {skipped++;}catch(InvalidOperationException) {skipped++;}
            }
        }
        events=events.OrderBy(e=>(DateTime)e["Utc"]!).ThenBy(e=>e.GetValueOrDefault("Ordinal") is long n?n:0).ToList();
        string? batch=events.LastOrDefault(e=>e.GetValueOrDefault("Event") is "batch-request" or "batch-start")?.GetValueOrDefault("Id") as string;
        var batchEvents=events.Where(e=>batch is not null&&Equals(e.GetValueOrDefault("Id"),batch)).TakeLast(200).ToArray();
        var sync=events.Where(e=>e.GetValueOrDefault("Event") is string kind&&(kind.StartsWith("clipboard-",StringComparison.Ordinal)||kind=="paste-suppressed")).TakeLast(40).ToArray();
        var last=batchEvents.LastOrDefault(e=>e.GetValueOrDefault("State") is "Completed" or "Failed" or "Uncertain" or "Cancelled")??batchEvents.LastOrDefault();
        long issued=batchEvents.Select(e=>e.GetValueOrDefault("Count") is long n?n:0).DefaultIfEmpty().Max();
        File.WriteAllText(Path.GetFullPath(output),JsonSerializer.Serialize(new {
            Version="2.1.4",BatchId=batch,Status=last?.GetValueOrDefault("State")??"NoRecordedBatch",PasteCommandsReportedIssued=issued,BrowserAcceptance="UNVERIFIED",
            Notice="Metadata only. Enable Diagnostic event log before reproducing. Export separately on Host and Client; dispatch is not attachment acceptance.",
            SkippedRecords=skipped,BatchEvents=batchEvents,RecentSynchronization=sync,
            RecentMobile=events.Where(e=>e.GetValueOrDefault("Event") is string name&&Enum.TryParse<MobileEvent>(name,out _)).TakeLast(200).ToArray()
        },new JsonSerializerOptions {WriteIndented=true}));
    }
}
