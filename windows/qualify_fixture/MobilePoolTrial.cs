using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;
using QRCoder;
namespace DeskBridge;
internal static class MobilePoolTrial {
    [STAThread] static int Main(string[] args){
        if(Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")!="1")return 64;
        if(args is ["ledger-tests",var lab])return LedgerTrial.Run(lab);
        if(args is ["ledger-child",var controls,var rights])return LedgerTrial.Child(controls,rights);
        if(args is [var mode,var folder]&&mode is "seed" or "reload"){ApplicationConfiguration.Initialize();return ClipboardPipelineTests.ConsentFixture(mode,Path.GetFullPath(folder));}
        if(args.Length!=1)return 64;
        ApplicationConfiguration.Initialize();
        return ClipboardPipelineTests.MobilePoolTrial(Path.GetFullPath(args[0]));
    }
}
internal sealed partial class HostEngine {
    internal MobileControllerSession? FixturePhone=>mobile;
    internal void FixtureRevoke()=>ForgetFiles(FileDevice.Android);
    partial void FileIssueError(FileDevice d,Exception e)=>Console.WriteLine($"file grant {d}: {e.GetType().Name} {e.StackTrace}");
    internal string ConsentState(FileDevice d)=>$"{d} peer={Peer(d)?.Connected} eligible={Eligible(d)} matching={settings.MatchesCredential(d,Peer(d)?.AuthenticatedCredentialId??"")} capable={Desktop(d)?.FilesCapable} remembered={settings.RememberedFiles.Get(d).Length>0} granted={Grant(d)!=null} revision={settings.CredentialRevision(d)}";
    internal void Choose(FileDevice d,bool always)=>_=IssueFiles(d,always?FileChoice.Always:FileChoice.Once);
    internal void Forget(FileDevice d)=>ForgetFiles(d);
}
internal static partial class ClipboardPipelineTests{
    internal static int MobilePoolTrial(string dir){
        Directory.CreateDirectory(dir);
        string PathOf(string name)=>Path.Combine(dir,name);
        void Until(Func<bool> condition,int limit=20000){PumpUntil(condition,limit);if(!condition())throw new TimeoutException("Fixture transition timed out");}
        using var rsa=RSA.Create(2048);
        using var cert=new CertificateRequest("CN=DeskBridge disposable fixture",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
        Vec cursor=new(400,300);
        using var host=new Node("Host",PathOf("node"),false,persistPeerLayout:x=>x.SaveTo(PathOf("profile")),input:new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=_=>{},Text=_=>{}});
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        string pin=PeerConnection.Fingerprint(cert);
        string pfx=Convert.ToBase64String(cert.Export(X509ContentType.Pfx));
        host.Config.Certificate=pfx;host.Config.PairingCode=Pairing.Create(pin);host.Config.MacPairingCode=Pairing.Create(pin);host.Config.MobilePairingCode=Pairing.Create(pin);
        int Port(){using var server=new TcpListener(IPAddress.Loopback,0);server.Start();return ((IPEndPoint)server.LocalEndpoint).Port;}
        var ports=new HashSet<int>();while(ports.Count<3)ports.Add(Port());
        var a=ports.ToArray();host.Config.Port=a[0];host.Config.MacPort=a[1];host.Config.MobilePort=a[2];host.Config.MobileEnabled=true;
        var hub=host.Controller.HostForTest;host.Controller.Connect();
        using var invite=new MobileInvitation(IPAddress.Loopback,pin);
        using var deny=new MobileInvitation(IPAddress.Loopback,pin);
        Task Serve(MobileInvitation value,bool allow)=>value.Serve(PeerConnection.LoadCertificate(Convert.FromBase64String(pfx)),s=>{
            if(!IPAddress.IsLoopback(((IPEndPoint)s.Client.RemoteEndPoint!).Address))throw new IOException();
        },(id,address,ct)=>{
            if(!allow)throw new IOException("Owner rejected");
            HostEngine.ApproveIdentity(host.Config,id,()=>{});
            return Task.FromResult(new Packet{Kind="enrolled-mobile",Id=id,Code=a[2],Text=host.Config.MobilePairingCode});
        });
        try{
            using(var expired=new MobileInvitation(IPAddress.Loopback,pin,TimeSpan.FromMilliseconds(100))){
                int formerPort=expired.Port;
                try{Serve(expired,true).GetAwaiter().GetResult();}catch(OperationCanceledException){}
                using var check=new TcpClient();
                try{check.Connect(IPAddress.Loopback,formerPort);throw new IOException("Expired invitation accepted a connection");}catch(SocketException){}
            }
            var sample=new Settings();var first=Guid.NewGuid().ToString();
            try{HostEngine.ApproveIdentity(sample,first,()=>throw new IOException("Test write failure"));}catch(IOException){}
            if(sample.MobileIdentity!="")throw new IOException("Failed enrollment changed trust");
            HostEngine.ApproveIdentity(sample,first,()=>{});
            try{HostEngine.ApproveIdentity(sample,Guid.NewGuid().ToString(),()=>{});throw new InvalidOperationException("Existing controller replaced");}catch(IOException){}
            var accepted=Serve(invite,true);var rejected=Serve(deny,false);
            byte[] QR(MobileInvitation i){using var qr=QRCodeGenerator.GenerateQrCode(i.Encode(IPAddress.Parse("192.168.12.1"),a[2]),QRCodeGenerator.ECCLevel.M);using var png=new PngByteQRCode(qr);return png.GetGraphic(6);}
            File.WriteAllBytes(PathOf("invite.png"),QR(invite));File.WriteAllBytes(PathOf("deny.png"),QR(deny));File.WriteAllText(PathOf("ready"),"ready");
            Until(()=>accepted.IsCompleted&&rejected.IsCompleted,200000);
            accepted.GetAwaiter().GetResult();if(!rejected.IsFaulted)throw new IOException("Expected owner rejection");_=rejected.Exception;
            Until(()=>hub.FixturePhone is {Ready:true,FilesCapable:true} && File.Exists(PathOf("approve")));
            var s=hub.FixturePhone!;long epoch=Interlocked.Increment(ref s.FilesEpoch);
            
            PoolStore? store=null;
            hub.FileFixture=(catalog,live,identity)=>{store=catalog;return PoolGrant.Fixture(pfx,catalog,live,identity:identity);};
            hub.Choose(FileDevice.Android,false);
            Until(()=>cursor==new Vec(410,305)&&File.Exists(PathOf("transfer-open")),60000);File.WriteAllText(PathOf("input-seen"),"ok");
            Until(()=>File.Exists(PathOf("revoke")),60000);hub.FixtureRevoke();
            Until(()=>File.Exists(PathOf("done")));
            if(!hub.MobileConnected||s.FileGrant!=null||store!.Execute(Guid.NewGuid(),new("status"),null,true,default).Reply.Reserved!=0)throw new IOException("Revocation failed or controller retired.");
            hub.Choose(FileDevice.Android,true);
            Until(()=>s.Retired&&s.FileGrant==null);File.WriteAllText(PathOf("retired"),"ok");
            Until(()=>File.Exists(PathOf("reconnected")) && hub.FixturePhone is {Ready:true,FileGrant:not null});
            if(Settings.LoadFrom(PathOf("profile")).RememberedFiles.Android!=Pairing.CredentialId(host.Config.MobilePairingCode))throw new IOException("Mobile preference missing");
            File.WriteAllText(PathOf("verified-reconnect"),"yes");
            Until(()=>hub.FixturePhone is {Parked:true}&&File.Exists(PathOf("parked-revoke")));
            hub.FixtureRevoke();File.WriteAllText(PathOf("forgotten"),"yes");
            Until(()=>hub.FixturePhone is {Parked:false}&&File.Exists(PathOf("resume-denied")));
            if(hub.FixturePhone?.FileGrant!=null)throw new IOException("Revoked grant returned after picker");
            if(Settings.LoadFrom(PathOf("profile")).RememberedFiles.Android!="")throw new IOException("Mobile revoke not durable");
            File.WriteAllText(PathOf("passed"),"Production enrollment, real mobile transport and per-session pool revocation passed.");return 0;
        }catch(Exception e){File.WriteAllText(PathOf("failed"),e.GetType().Name+" "+e.StackTrace);return 1;}
    }
}
