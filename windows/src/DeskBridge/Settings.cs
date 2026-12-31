using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed class Settings
{
    private readonly long[] pairingRevisions=new long[4];
    private string surfaceCode="",macCode="",mobileCode="";
    internal long CredentialRevision(FileDevice d)=>Interlocked.Read(ref pairingRevisions[(int)d]);
    private void SetPairing(FileDevice d,ref string current,string value){
        value??="";
        if(current==value)return;
        Interlocked.Increment(ref pairingRevisions[(int)d]);
        if(current.Length>0)RememberedFiles=(RememberedFiles??new()).With(d,"");
        current=value;
    }
    public FileApprovals RememberedFiles {get;set;}=new();
    public string Mode {get;set;}="Host";
    public string Host {get;set;}="";
    internal const int DefaultPort=24871;
    public int Port {get;set;}=DefaultPort;
    // Port and PairingCode remain the active role's legacy-compatible fields.
    // Host always names the outbound destination. It is never the listener address.
    public sealed record RoleConnection(string Mode,int Port,string Pairing,bool Automatic);
    public RoleConnection? OtherConnection {get;set;}
    internal RoleConnection ForRole(string mode)=>mode==Mode?new(Mode,Port,PairingCode,AutoConnect):
        OtherConnection is {} saved&&saved.Mode==mode?saved:new(mode,DefaultPort,"",false);
    internal bool ValidPort(int value)=>value is >=1024 and <=65535&&value!=MacPort&&value!=MobilePort;
    internal static bool ValidAddress(string value)=>!string.IsNullOrWhiteSpace(value)&&
        Uri.CheckHostName(value) is UriHostNameType.IPv4 or UriHostNameType.Dns;
    internal void NoteEndpoint(int reason,int previous=0,bool addressChanged=false)=>
        FlightRecorder.Note(FlightId.Endpoint,reason,Mode=="Host"?1:2,previous,Port|(addressChanged?65536:0));
    public string PairingCode {get=>surfaceCode;set=>SetPairing(FileDevice.Surface,ref surfaceCode,value);}
    public string Certificate {get;set;}="";
    public string MacPairingCode {get=>macCode;set=>SetPairing(FileDevice.Mac,ref macCode,value);}
    public int MacPort {get;set;}=24872;
    public bool MobileEnabled {get;set;}
    public int MobilePort {get;set;}=24873;
    public string MobilePairingCode {get=>mobileCode;set=>SetPairing(FileDevice.Android,ref mobileCode,value);}
    public string MobileIdentity {get;set;}="";
    public bool MobileMacSwap {get;set;}
    public Box? MacMap {get;set;}
    public List<DisplayInfo> LastMac {get;set;}=[];
    public string LastMacProfile {get;set;}="";
    public bool Clipboard {get;set;}=true;
    public bool Diagnostics {get;set;}
    public bool AutoConnect {get;set;}
    public bool ShowCaptureBar {get;set;}
    public Point? CaptureBarPosition {get;set;}
    public Dictionary<string,Point> BarOffsets {get;set;}=[];
    public ThemePreference Appearance {get;set;}=ThemePreference.System;
    public int EmergencyKey {get;set;}=(int)Keys.F12;
    public bool MouseShortcuts {get;set;}=true;
    public bool SoftwareMouseShortcuts {get;set;}=true;
    public bool MiddleButtonPaste {get;set;}=true;
    public int CaptureShortcutKey {get;set;}=(int)Keys.F9;
    public int PasteShortcutKey {get;set;}=(int)Keys.F10;
    public bool CollectScreenshots {get;set;}=true;
    public bool AutoClearScreenshots {get;set;}=true;
    // Legacy collections with 1–4 slots are still readable on the wire and in journals.
    internal const int MinimumImages=5;
    private int collectionLimit=15;
    public int CollectionLimit {
        get=>collectionLimit;
        set=>collectionLimit=value is >=1 and <MinimumImages?MinimumImages:value;
    }
    public int CollectionBudgetMiB {get;set;}=256;
    public int BatchPasteDelayMs {get;set;}=1000;
    public Dictionary<string,double> DisplaySizes {get;set;}=[];
    public List<Placement> Placements {get;set;}=[];
    public Box? RemoteMap {get;set;}
    public DisplayInfo? LastRemote {get;set;}
    public string TopologySignature {get;set;}="";
    internal static string Folder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeskBridge22");
    internal string? TestFolder {get;set;}
    private static Settings ReadImport(Settings destination,string path)
    {
        var old=Parse(Protection.Unprotect(File.ReadAllBytes(path)),stored:true);
        if(!old.ValidPort(old.Port)||old.Port==destination.MobilePort||old.MacPort==destination.MobilePort||
            (old.Mode=="Client"&&!ValidAddress(old.Host)))
            throw new InvalidDataException("The imported connection is incomplete or conflicts with a local port.");
        return old;
    }
    internal static void Import20(Settings destination)
    {
        string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeskBridge2","settings.dpapi");
        var old=ReadImport(destination,file);
        // Deserialization copies every legacy setting. Never write the 2.0 store.
        foreach(var property in typeof(Settings).GetProperties().Where(p=>p.CanWrite&&!p.Name.StartsWith("Mobile",StringComparison.Ordinal)))property.SetValue(destination,property.GetValue(old));
        destination.RememberedFiles=new();destination.AutoConnect=false;destination.Save();
    }
    internal static void ImportLegacy(Settings destination)
    {
        string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeskBridge","settings.dpapi");
        var old=ReadImport(destination,path);
        destination.OtherConnection=old.OtherConnection;
        destination.RememberedFiles=new();destination.Mode=old.Mode;destination.Host=old.Host;destination.Port=old.Port;destination.PairingCode=old.PairingCode;destination.Certificate=old.Certificate;
        destination.Clipboard=old.Clipboard;destination.EmergencyKey=old.EmergencyKey;destination.MouseShortcuts=old.MouseShortcuts;destination.SoftwareMouseShortcuts=old.SoftwareMouseShortcuts;destination.MiddleButtonPaste=old.MiddleButtonPaste;
        destination.CaptureShortcutKey=old.CaptureShortcutKey;destination.PasteShortcutKey=old.PasteShortcutKey;destination.DisplaySizes=new(old.DisplaySizes);destination.Placements=old.Placements;destination.RemoteMap=old.RemoteMap;destination.LastRemote=old.LastRemote;destination.TopologySignature=old.TopologySignature;
        destination.CollectScreenshots=old.CollectScreenshots;destination.AutoClearScreenshots=old.AutoClearScreenshots;destination.CollectionLimit=old.CollectionLimit;destination.CollectionBudgetMiB=old.CollectionBudgetMiB;destination.BatchPasteDelayMs=old.BatchPasteDelayMs;destination.Save();
    }
    internal static Settings Load()=>LoadFrom(Folder);
    internal static Settings LoadFrom(string folder)
    {
        string path=Path.Combine(folder,"settings.dpapi");
        byte[] data;
        try{data=File.ReadAllBytes(path);}
        catch(FileNotFoundException){return new();}
        catch(DirectoryNotFoundException){return new();}
        var s=Parse(Protection.Unprotect(data),stored:true);
        s.NoteEndpoint(1);
        return s;
    }
    internal static Settings Parse(byte[] json,bool stored=false)
    {
        var s=JsonSerializer.Deserialize<Settings>(json) ?? throw new InvalidDataException("Empty settings");
        using var document=JsonDocument.Parse(json);
        // New mappings must not invalidate an older customized emergency shortcut.
        if(!document.RootElement.TryGetProperty(nameof(CaptureShortcutKey),out _) && s.CaptureShortcutKey==s.EmergencyKey)
            s.CaptureShortcutKey=Enumerable.Range(112,24).First(k=>k!=s.EmergencyKey&&k!=s.PasteShortcutKey);
        if(!document.RootElement.TryGetProperty(nameof(PasteShortcutKey),out _) && s.PasteShortcutKey==s.EmergencyKey)
            s.PasteShortcutKey=Enumerable.Range(112,24).First(k=>k!=s.EmergencyKey&&k!=s.CaptureShortcutKey);
        s.BarOffsets??=[];
        if(s.OtherConnection is {} other&&(other.Mode is not ("Client" or "Host")||other.Mode==s.Mode||
            !s.ValidPort(other.Port)||other.Pairing==null))throw new InvalidDataException("Invalid saved connection for the other role.");
        if(!s.ValidPort(s.Port))throw new InvalidDataException("Invalid TCP port in saved settings. Check the connection configuration.");
        if(s.DisplaySizes is null||s.DisplaySizes.Count>128||s.DisplaySizes.Values.Any(v=>v is not (>=0.25 and <=4)))throw new InvalidDataException("Invalid virtual display scale.");
        if(s.Mode is not ("Host" or "Client") || s.Port is <1024 or >65535 || s.MacPort is <1024 or >65535 || s.MacPort==s.Port || s.EmergencyKey is <112 or >135 || s.RemoteMap is {Valid:false} || s.MacMap is {Valid:false} || s.Placements.Any(p=>!p.Map.Valid)) throw new InvalidDataException("Invalid saved settings");
        // Defaults are for a new profile only. A legacy Client missing a port
        // must display an empty field and require an explicit choice.
        if(stored&&s.Mode=="Host"&&!document.RootElement.TryGetProperty(nameof(Port),out _))
            throw new InvalidDataException("Saved Host profile has no TCP port.");
        if(s.Mode=="Client"&&!document.RootElement.TryGetProperty(nameof(Port),out _)){
            s.Port=0;s.AutoConnect=false;
        }
        ValidateShortcuts(s);
        if(s.MobilePort is <1024 or >65535||s.MobilePort==s.Port||s.MobilePort==s.MacPort||s.MobileIdentity.Length>0&&!Guid.TryParse(s.MobileIdentity,out _))throw new InvalidDataException("Invalid mobile settings");
        if(s.CollectionLimit is <MinimumImages or >DeskBridge.Core.ScreenshotCollection.MaxCount||s.CollectionBudgetMiB is <64 or >1024||s.BatchPasteDelayMs is <500 or >10000)throw new InvalidDataException("Invalid collection limits.");
        s.PruneFileApprovals();return s;
    }
    internal static void ValidateShortcuts(Settings s)
    {
        if(s.CaptureShortcutKey is <112 or >135 || s.PasteShortcutKey is <112 or >135 || s.CaptureShortcutKey==s.PasteShortcutKey || s.CaptureShortcutKey==s.EmergencyKey || s.PasteShortcutKey==s.EmergencyKey)
            throw new InvalidDataException("Choose distinct screenshot/paste function keys, different from the emergency key.");
    }
    internal string PairingFor(FileDevice device)=>device switch { FileDevice.Surface=>PairingCode,FileDevice.Mac=>MacPairingCode,FileDevice.Android=>MobilePairingCode,_=>throw new ArgumentOutOfRangeException(nameof(device)) };
    private void PruneFileApprovals(){
        RememberedFiles??=new();
        foreach(var d in Enum.GetValues<FileDevice>()){
            if(RememberedFiles.Get(d).Length==0)continue;
            if(!MatchesCredential(d,RememberedFiles.Get(d)))RememberedFiles=RememberedFiles.With(d,"");
        }
    }
    internal bool MatchesCredential(FileDevice d,string id){
        if(id.Length!=64)return false;
        try{return Pairing.CredentialId(PairingFor(d))==id;}catch(FormatException){return false;}
    }
    internal void Save()=>SaveTo(TestFolder??Folder);
    internal void SaveTo(string folder)
    {
        using var operation=FlightRecorder.Measure(Op.Settings);
        if(!ValidPort(Port))throw new InvalidOperationException("Enter and save a valid TCP port first.");
        PruneFileApprovals();Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"settings.dpapi"),tmp=file+".tmp";
        File.WriteAllBytes(tmp,Protection.Protect(JsonSerializer.SerializeToUtf8Bytes(this)));
        File.Move(tmp,file,true);
    }
    internal string EnsureMacPairing()
    {
        using var cert=HostCertificate();
        bool match=false;try {match=Pairing.Parse(MacPairingCode).Fingerprint==PeerConnection.Fingerprint(cert);}catch(FormatException) {}
        if(!match){MacPairingCode=Pairing.Create(PeerConnection.Fingerprint(cert));Save();}
        return MacPairingCode;
    }
    internal string EnsureMobilePairing()
    {
        using var cert=HostCertificate();bool match=false;
        try{match=Pairing.Parse(MobilePairingCode).Fingerprint==PeerConnection.Fingerprint(cert);}catch(FormatException){}
        if(!match){MobilePairingCode=Pairing.Create(PeerConnection.Fingerprint(cert));MobileIdentity="";Save();}
        return MobilePairingCode;
    }
    internal X509Certificate2 HostCertificate()
    {
        if(Certificate.Length>0) {
            var existing=PeerConnection.LoadCertificate(Convert.FromBase64String(Certificate));
            string fingerprint=PeerConnection.Fingerprint(existing);
            bool matching=false;
            try {matching=Pairing.Parse(PairingCode).Fingerprint==fingerprint;}catch(FormatException) { }
            if(!matching) {PairingCode=Pairing.Create(fingerprint);Save();}
            return existing;
        }
        using var rsa=RSA.Create(2048);
        var req=new CertificateRequest("CN=DeskBridge",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
        using var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(10));
        Certificate=Convert.ToBase64String(cert.Export(X509ContentType.Pfx));
        PairingCode=Pairing.Create(PeerConnection.Fingerprint(cert));Save();
        return PeerConnection.LoadCertificate(Convert.FromBase64String(Certificate));
    }
}
internal static class Protection
{
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)] private static extern bool CryptProtectData(ref Blob input,string? description,nint entropy,nint reserved,nint prompt,uint flags,out Blob output);
    [DllImport("crypt32.dll",SetLastError=true)] private static extern bool CryptUnprotectData(ref Blob input,nint description,nint entropy,nint reserved,nint prompt,uint flags,out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint ptr);
    internal static byte[] Protect(byte[] data)=>Convert(data,true);
    internal static byte[] Unprotect(byte[] data)=>Convert(data,false);
    private static byte[] Convert(byte[] data,bool protect)
    {
        var input=new Blob {Size=data.Length,Data=Marshal.AllocHGlobal(data.Length)};
        try {
            Marshal.Copy(data,0,input.Data,data.Length);
            bool ok=protect?CryptProtectData(ref input,"DeskBridge",0,0,0,1,out var output):CryptUnprotectData(ref input,0,0,0,0,1,out output);
            if(!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try { byte[] result=new byte[output.Size];Marshal.Copy(output.Data,result,0,result.Length);return result; } finally {LocalFree(output.Data);}
        } finally {Marshal.FreeHGlobal(input.Data);}
    }
}
