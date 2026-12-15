using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;
namespace DeskBridge;
internal static partial class ClipboardPipelineTests
{
    // Test-only process: accepts the actual Kotlin Wire.connect client on loopback.
    // Every input, cursor, screenshot, clipboard and focus operation is an adapter.
    internal static int ServeInterop(string output)
    {
        ApplicationConfiguration.Initialize();int failed=0;List<object> results=[];
        void Check(string name,bool ok){results.Add(new{Name=name,Passed=ok});if(!ok)failed++;}
        int Port(){using var l=new TcpListener(IPAddress.Loopback,0);l.Start();return ((IPEndPoint)l.LocalEndpoint).Port;}
        try {
            string folder=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"interop-fixture-"+Guid.NewGuid().ToString("N"));
            Vec cursor=new(400,300);List<Packet> input=[];List<string> text=[];
            using var host=new Node("Host",folder,false,input:new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=input.Add,Text=text.Add});
            using var rsa=RSA.Create(2048);using var cert=new CertificateRequest("CN=DeskBridge interop fixture",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
            string pin=PeerConnection.Fingerprint(cert);host.Config.Certificate=Convert.ToBase64String(cert.Export(X509ContentType.Pfx));host.Config.PairingCode=Pairing.Create(pin);host.Config.MacPairingCode=Pairing.Create(pin);host.Config.MobilePairingCode=Pairing.Create(pin);
            var ports=new HashSet<int>();while(ports.Count<3)ports.Add(Port());var list=ports.ToArray();host.Config.Port=list[0];host.Config.MacPort=list[1];host.Config.MobilePort=list[2];host.Config.MobileEnabled=true;
            var hub=host.Controller.HostForTest;host.Controller.Connect();
            File.WriteAllText(output+".endpoint.json",JsonSerializer.Serialize(new{Host="127.0.0.1",Port=host.Config.MobilePort,Code=host.Config.MobilePairingCode}));
            PumpUntil(()=>hub.MobileConnected,120000);
            PumpUntil(()=>input.Any(p=>p.Kind=="key"&&p.Code==160&&p.Down)&&!hub.MobileConnected,60000);
            // Network retirement precedes UI-owned key release.
            PumpUntil(()=>!hub.RouterForTest!.MobileHeld&&input.Any(p=>p.Kind=="key"&&p.Code==160&&!p.Down),2500);
            Check("Actual Kotlin TLS pinning/HMAC/framing authenticated to production Host",host.Config.MobileIdentity.Length>0);
            Check("Actual Kotlin relative move reached shared router",cursor==new Vec(410,305));
            Check("Actual Kotlin text reached only isolated text adapter",text.SequenceEqual(new[]{"interop"}));
            Check("Duplicate Kotlin Capture reserved one image and existing Paste auto-cleared",host.Pastes.Count==1&&hub.Count==0&&hub.Snapshot.Recovery?.Entries.Count==1);
            Check("Kotlin socket close released only its modifier",input.Count(p=>p.Kind=="key"&&p.Code==160&&p.Down)==1&&input.Count(p=>p.Kind=="key"&&p.Code==160&&!p.Down)==1);
        }catch(Exception e){failed++;results.Add(new{Name="Interop fixture",Passed=false,Error=e.ToString()});}
        File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=results.Count-failed,Failed=failed,Scope="Actual Android Kotlin Wire client in JVM to production C# Host using loopback TLS; all native OS operations are isolated adapters.",Tests=results},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }
}
