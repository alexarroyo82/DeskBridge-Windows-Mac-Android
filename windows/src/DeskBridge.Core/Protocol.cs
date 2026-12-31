using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskBridge.Core;

public sealed record Packet
{
    public string Kind { get; init; } = "";
    public long Sequence { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public long Route {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int FilesVersion {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int CollectionCapacity {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int CollectionCount {get;init;}
    public string? Text { get; init; }
    public string? Id { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Session {get;init;}
    public double X { get; init; }
    public double Y { get; init; }
    public int Code { get; init; }
    public int Scan { get; init; }
    public int Flags { get; init; }
    public int Data { get; init; }
    public bool Down { get; init; }
    public List<DisplayInfo>? Displays { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int LayoutVersion {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int IdentifyVersion {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int ToolbarVersion {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? ToolbarClick {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int InputReceiptVersion {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public LayoutDisplay[]? LayoutDisplays {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public long Revision {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int TotalBytes {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int Width {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int Height {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public byte[]? Payload {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Hash {get;init;}
}
public static class Framing
{
    // JSON can escape each UTF-16 unit as six ASCII bytes (\uXXXX).
    // Honor the existing text limit even for fully escaped Unicode, plus metadata.
    public const int MaxBytes = ClipboardGate.MaxChars*6+4096;
    public static async Task Write(Stream s, Packet p, CancellationToken ct, Func<bool>? writeFence=null)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(p);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Packet too large");
        byte[] header = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        if(writeFence?.Invoke()==false)throw new IOException("File grant retired before header.");
        await s.WriteAsync(header, ct);
        if(writeFence?.Invoke()==false)throw new IOException("File grant retired before body.");
        await s.WriteAsync(bytes, ct);
    }
    public static Task<Packet> Read(Stream s, CancellationToken ct,int maxBytes=MaxBytes)=>Read(s,ct,maxBytes,null);
    internal static async Task<Packet> Read(Stream s,CancellationToken ct,int maxBytes,Action<int>? frameSize)
    {
        byte[] h = new byte[4]; await s.ReadExactlyAsync(h,ct);
        int n=BinaryPrimitives.ReadInt32BigEndian(h);
        if (n <= 0 || n > maxBytes) throw new InvalidDataException("Invalid frame length");
        byte[] b=new byte[n]; await s.ReadExactlyAsync(b,ct);
        frameSize?.Invoke(n);
        return JsonSerializer.Deserialize<Packet>(b) ?? throw new InvalidDataException("Empty packet");
    }
    public static void Validate(Packet p)
    {
        if(p.Session is not null&&!Guid.TryParse(p.Session,out _))throw new InvalidDataException("Invalid session lease");
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) throw new InvalidDataException("Nonfinite coordinates");
        if(p.ToolbarClick!=null&&(p.Kind is not ("batch-prepare" or "action" or "collection-capture")||!Guid.TryParseExact(p.ToolbarClick,"N",out _)))
            throw new InvalidDataException("Invalid toolbar binding");
        switch(p.Kind) {
            case "toolbar":
                if(p.Code is not (1 or 2)||p.Route<=0||!Guid.TryParseExact(p.Id,"N",out _))
                    throw new InvalidDataException("Invalid toolbar request");
                break;
            case "collection-image-start":case "collection-image-chunk":case "collection-image-end":Validate(CollectionWire.BaseImage(p));break;
            case "collection-state":
                if(p.Text is null||p.Text.Length>100000)throw new InvalidDataException("Invalid collection snapshot");ScreenshotCollection.Validate(JsonSerializer.Deserialize<CollectionState>(p.Text)??throw new InvalidDataException("Empty snapshot"));break;
            case "collection-capture":case "collection-query":case "collection-ack":case "collection-fail":case "collection-clear":case "collection-copy":
            case "collection-restore":case "collection-retry":case "collection-cleanup":case "batch-status":case "batch-receipt":
            case "clip-intent":case "clip-applied":case "clip-empty":case "clip-probe":case "clip-ready":
            case "batch-prepare":case "batch-ready":case "batch-begin":case "batch-progress":case "batch-cancel":case "batch-lease":case "batch-release":case "batch-request":
                if(!Guid.TryParse(p.Id,out _)||p.Text?.Length>50000||p.Revision<0)throw new InvalidDataException("Invalid collection command");break;
            case "pool-offer": if(p.Code!=0 && (p.Code is <1024 or >65535 || p.Text?.Length!=133))throw new InvalidDataException("Invalid file grant");break;
            case "input-released":
                if(p.Route<=0||p.Revision<=0||!Guid.TryParseExact(p.Id,"N",out _)||p.Down||p.Session!=null)
                    throw new InvalidDataException("Invalid input release receipt");
                break;
            case "layout-view": // Presentation validation is separate from the input session.
            case "ping": case "release": case "identify": case "suspend": case "resume": break;
            case "enter": case "move": if(p.X is < 0 or > 1 || p.Y is < 0 or > 1) throw new InvalidDataException("Coordinates out of range"); break;
            case "key": if(p.Code is < 1 or > 255 || p.Scan is < 0 or > 65535 || p.Flags is < 0 or > 1) throw new InvalidDataException("Invalid key"); break;
            case "button": if(p.Code is < 1 or > 5) throw new InvalidDataException("Invalid button"); break;
            case "wheel": if(p.Data is < -32768 or > 32767 || p.Code is < 0 or > 1) throw new InvalidDataException("Invalid wheel"); break;
            case "action":if(!Enum.IsDefined((ShortcutAction)p.Code)||!Guid.TryParse(p.Id,out _))throw new InvalidDataException("Invalid shortcut command");break;
            case "clip": if(p.Text is null || p.Text.Length > ClipboardGate.MaxChars || !Guid.TryParse(p.Id,out _) || p.Revision<0) throw new InvalidDataException("Invalid clipboard"); break;
            case "image-start":
                ClipboardImages.CheckDimensions(p.Width,p.Height);
                if(!Guid.TryParse(p.Id,out _) || p.Revision<=0 || p.TotalBytes is <33 or >ClipboardImages.MaxEncodedBytes || p.Hash?.Length!=64 || !p.Hash.All(Uri.IsHexDigit))throw new InvalidDataException("Invalid image metadata");
                break;
            case "image-chunk":
                if(!Guid.TryParse(p.Id,out _) || p.Revision<=0 || p.Code<0 || p.Code>=ClipboardImages.MaxEncodedBytes || p.Payload is null || p.Payload.Length is <1 or >ClipboardImages.ChunkBytes)throw new InvalidDataException("Invalid image chunk");
                break;
            case "image-end":if(!Guid.TryParse(p.Id,out _) || p.Revision<=0)throw new InvalidDataException("Invalid image end");break;
            case "hello": if(p.Displays is null || p.Displays.Count is < 1 or > 16 || p.Displays.Any(d=>!d.Bounds.Valid || d.Id.Length>256 || d.Name.Length>256 || d.DpiX is < 48 or > 960 || d.DpiY is < 48 or > 960)) throw new InvalidDataException("Invalid displays"); break;
            default: throw new InvalidDataException("Unknown packet kind");
        }
    }
}
public static class Pairing
{
    public static string Create(string fingerprint) => "DB1."+Convert.ToHexString(RandomNumberGenerator.GetBytes(32))+"."+fingerprint;
    public static (byte[] Secret,string Fingerprint) Parse(string token)
    {
        var a=token.Trim().Split('.');
        if(a.Length!=3 || a[0]!="DB1" || a[1].Length!=64 || a[2].Length!=64) throw new FormatException("Paste the complete DB1 pairing code from the Host.");
        var s=Convert.FromHexString(a[1]); _=Convert.FromHexString(a[2]);
        return(s,a[2].ToUpperInvariant());
    }
    public static string CredentialId(string code){var pair=Parse(code);return Convert.ToHexString(SHA256.HashData([..pair.Secret,..Convert.FromHexString(pair.Fingerprint)]));}
    public static string Proof(byte[] secret,string role,string nonce) => Convert.ToHexString(HMACSHA256.HashData(secret,Encoding.UTF8.GetBytes("DeskBridge/1/"+role+"/"+nonce)));
    public static bool Verify(byte[] secret,string role,string nonce,string? proof)
    {
        try { return proof is not null && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Proof(secret,role,nonce)),Convert.FromHexString(proof)); } catch(FormatException) { return false; }
    }
}
public static class Lan
{
    public static bool Allowed(IPAddress address)
    {
        if(address.IsIPv4MappedToIPv6) address=address.MapToIPv4();
        if(IPAddress.IsLoopback(address)) return true;
        var b=address.GetAddressBytes();
        return b.Length==4 && (b[0]==10 || b[0]==192 && b[1]==168 || b[0]==172 && b[1] is >=16 and <=31 || b[0]==169 && b[1]==254);
    }
}
public sealed class ClipboardGate
{
    public const int MaxChars=200_000;
    private readonly HashSet<string> seen=[];
    private readonly Queue<string> order=[];
    private string? last;
    private static string Hash(string text)=>"text:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private bool LocalHash(string hash) {if(hash==last)return false;last=hash;return true;}
    private bool RemoteHash(string id,string hash)
    {
        if(!Guid.TryParse(id,out _) || !seen.Add(id))return false;
        order.Enqueue(id);if(order.Count>256)seen.Remove(order.Dequeue());last=hash;return true;
    }
    public bool LocalImage(string fingerprint)=>LocalHash("image:"+fingerprint);
    public bool RemoteImage(string id,string fingerprint)=>RemoteHash(id,"image:"+fingerprint);
    public bool Local(string text)
    {
        if(text.Length>MaxChars) return false;
        return LocalHash(Hash(text));
    }
    public bool Remote(string id,string text)
    {
        return text.Length<=MaxChars && RemoteHash(id,Hash(text));
    }
    public void Reset() { last=null; seen.Clear(); order.Clear(); }
}
public sealed class SessionGate
{
    public bool Active {get;private set;}
    private long last;
    public bool Accept(Packet p)
    {
        if(p.Sequence<=last) return false; last=p.Sequence;
        if(p.Kind=="enter") { Active=true; return true; }
        if(p.Kind is "release" or "suspend") { Active=false; return true; }
        return p.Kind is not ("move" or "key" or "button" or "wheel" or "action" or "batch-prepare" or "batch-begin") || Active;
    }
    public void Reset() { Active=false;last=0; }
}
