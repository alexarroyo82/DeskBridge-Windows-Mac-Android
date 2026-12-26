using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    // The Mac wire endpoint is deliberately a C# surrogate, using the same real
    // Windows Client Controller with private native adapters. This validates the
    // production two-listener Host, not Swift compilation or macOS APIs.
    internal static int RunThree(string output)
    {
        ApplicationConfiguration.Initialize();int passed=0,failed=0;var results=new List<object>();
        void Check(bool ok,string text="Three-device assertion failed"){if(!ok)throw new Exception(text);}
        void Test(string name,Action body){Console.WriteLine("THREE "+name);try{body();passed++;results.Add(new{Name=name,Passed=true});}catch(Exception e){failed++;Console.WriteLine("FAIL "+e.Message);results.Add(new{Name=name,Passed=false,Error=e.ToString()});}}
        int Port(){using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();return ((IPEndPoint)listener.LocalEndpoint).Port;}
        try {
            string root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"three-fixture-"+Guid.NewGuid().ToString("N"));
            using var host=new Node("Host",Path.Combine(root,"host"),false);using var surface=new Node("Client",Path.Combine(root,"surface"),false);using var mac=new Node("Client",Path.Combine(root,"mac"),false,DeviceSlots.Mac);using var accountB=new Node("Client",Path.Combine(root,"mac-account-b"),false,DeviceSlots.Mac);
            debug=()=>host.Controller.HostForTest.DebugState;
            using var rsa=RSA.Create(2048);using var generated=new CertificateRequest("CN=DeskBridge isolated three-device",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
            byte[] certificateBytes=generated.Export(X509ContentType.Pfx);using var cert=PeerConnection.LoadCertificate(certificateBytes);string fingerprint=PeerConnection.Fingerprint(cert);
            host.Config.Certificate=Convert.ToBase64String(certificateBytes);host.Config.PairingCode=Pairing.Create(fingerprint);host.Config.MacPairingCode=Pairing.Create(fingerprint);host.Config.Port=Port();do{host.Config.MacPort=Port();}while(host.Config.MacPort==host.Config.Port);
            surface.Config.Host=mac.Config.Host="127.0.0.1";surface.Config.Port=host.Config.Port;surface.Config.PairingCode=host.Config.PairingCode;mac.Config.Port=host.Config.MacPort;mac.Config.PairingCode=host.Config.MacPairingCode;
            accountB.Config.Host="127.0.0.1";accountB.Config.Port=host.Config.MacPort;accountB.Config.PairingCode=host.Config.MacPairingCode;
            var hub=host.Controller.HostForTest;
            Test("Production Host accepts two simultaneous independently authenticated sessions",()=>{host.Controller.Connect();surface.Controller.Connect();mac.Controller.Connect();PumpUntil(()=>hub.Surface.Available&&hub.Mac.Available,15000);Check(hub.Surface.Connection!=hub.Mac.Connection&&surface.Controller.Connected&&mac.Controller.Connected);});
            Test("Independent authentication secrets retained for Surface and Mac",()=>Check(host.Config.PairingCode!=host.Config.MacPairingCode&&Pairing.Parse(host.Config.PairingCode).Fingerprint==Pairing.Parse(host.Config.MacPairingCode).Fingerprint));
            Test("Detected geometry initializes Surface left and Mac above without fixed pixel sizes",()=>{var regions=host.View.Arrangement.Regions.ToList();Check(regions.Count==2);var left=regions.Single(r=>r.Device==DeviceSlots.Surface);var above=regions.Single(r=>r.Device==DeviceSlots.Mac);Check(left.Map.Right==0&&above.Map.Bottom==0);Check(host.View.Arrangement.ValidateLayout() is null);});
            Test("Keyboard and button ledger goes only to selected Surface",()=>{hub.SelectForTest(DeviceSlots.Surface);hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=162,Down=true});hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1,Down=true});PumpUntil(()=>surface.InputLedger.PendingRelease);Check(!mac.InputLedger.PendingRelease);});
            Test("Direct client handoff releases old client before new client receives input",()=>{hub.SelectForTest(DeviceSlots.Mac);hub.SendInput(DeviceSlots.Mac,new(){Kind="key",Code=65,Down=true});PumpUntil(()=>mac.InputLedger.PendingRelease&&!surface.InputLedger.PendingRelease);Check(!surface.InputLedger.Active&&mac.InputLedger.Active);hub.SelectForTest(DeviceSlots.Desktop);PumpUntil(()=>!mac.InputLedger.PendingRelease);});
            foreach(var direction in new[]{("Host","Surface"),("Host","Mac"),("Surface","Host"),("Surface","Mac"),("Mac","Host"),("Mac","Surface")}) {
                Test("Unicode clipboard "+direction.Item1+" → "+direction.Item2,()=>{var source=direction.Item1=="Host"?host:direction.Item1=="Surface"?surface:mac;var destination=direction.Item2=="Host"?host:direction.Item2=="Surface"?surface:mac;string text=direction.Item1+" → "+direction.Item2+" 日本語\n"+Guid.NewGuid();source.Copy(new(Text:text));PumpUntil(()=>destination.Current().Text==text);Check(host.Current().Text==text);});
            }
            foreach(var source in new[]{host,surface,mac})Test("Lossless image fanout from "+source.Config.Mode+"/"+source.Config.Port,()=>{var image=Picture(30+passed);source.Copy(new(Image:image));PumpUntil(()=>new[]{host,surface,mac}.All(n=>n.Current().Image?.Fingerprint==image.Fingerprint));});
            Test("Mac image followed immediately by Surface mouse Paste waits for both transfer acknowledgments",()=>{
                hub.SelectForTest(DeviceSlots.Surface);int before=surface.Pastes.Count;mac.Copy(new(Image:Picture(213)));hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>surface.Pastes.Count>before);Check(surface.Pastes[^1].Image?.Fingerprint==Picture(213).Fingerprint);
            });
            Test("Host accepted intent ordering rejects delayed old image after newer text",()=>{string old=Guid.NewGuid().ToString();hub.Mac.Connection!.Send(new(){Kind="clip-probe",Id=Guid.NewGuid().ToString()});var p=new Packet{Kind="clip-intent",Id=old,Revision=hub.Snapshot.LastCaptureSequence,Session=hub.Mac.Lease,Sequence=1_000_000};hub.Receive(hub.Mac,p);surface.Copy(new(Text:"newest-wins"));PumpUntil(()=>host.Current().Text=="newest-wins"&&mac.Current().Text=="newest-wins");hub.Receive(hub.Mac,new(){Kind="clip",Id=old,Text="stale",Revision=1,Session=hub.Mac.Lease,Sequence=1_000_001});Check(host.Current().Text=="newest-wins");
                // Direct injection uses a fresh gate afterward; no production stream sequence is forged.
                hub.Mac.Gate.Reset();
            });
            host.Scene=10;surface.Scene=80;mac.Scene=150;
            Test("Mac cannot fail a pending Surface capture reservation",()=>{
                surface.CaptureGate.Reset();hub.SelectForTest(DeviceSlots.Surface);hub.Shortcut(ShortcutAction.CaptureScreen);PumpUntil(()=>hub.Slots==1);
                var e=hub.Snapshot.Entries[0];Check(e.State=="Pending");hub.Receive(hub.Mac,new(){Kind="collection-fail",Id=e.Id,Revision=e.Sequence,Text="wrong source",Session=hub.Mac.Lease,Sequence=1_000_000});
                Check(hub.Snapshot.Entries[0].State=="Pending");hub.Mac.Gate.Reset();surface.CaptureGate.Set();PumpUntil(()=>hub.Count==1);hub.Clear();PumpUntil(()=>hub.Slots==0);surface.Scene=80;
            });
            Test("Surface/Mac/Desktop/Mac/Surface capture requests reserve one FIFO collection",()=>{
                foreach(string slot in new[]{DeviceSlots.Surface,DeviceSlots.Mac,DeviceSlots.Desktop,DeviceSlots.Mac,DeviceSlots.Surface}){hub.SelectForTest(slot);hub.Shortcut(ShortcutAction.CaptureScreen);}
                PumpUntil(()=>hub.Count==5&&hub.Snapshot.Entries.All(e=>e.State=="Captured"));Check(hub.Snapshot.Entries.Select(e=>e.Device).SequenceEqual(new[]{"Surface","Mac","Host","Mac","Surface"}));Check(hub.Snapshot.Entries.Select(e=>e.Sequence).SequenceEqual(hub.Snapshot.Entries.Select(e=>e.Sequence).Order()));
            });
            Test("Wrong source session cannot complete another source's reserved capture",()=>{var e=hub.Snapshot.Entries.First(x=>x.Device==DeviceSlots.Surface);int before=hub.Count;hub.Receive(hub.Mac,new(){Kind="collection-fail",Id=e.Id,Text="forged failure",Session=hub.Mac.Lease,Sequence=1_000_000});Check(hub.Count==before&&hub.Snapshot.Entries.First(x=>x.Id==e.Id).State=="Captured");hub.Mac.Gate.Reset();});
            Test("Copy Selected waits for remote staging and publishes the chosen FIFO image",()=>{
                var e=hub.Snapshot.Entries[0];var copy=hub.CopySelected(e.Id,DeviceSlots.Mac);PumpUntil(()=>copy.IsCompleted);copy.GetAwaiter().GetResult();PumpUntil(()=>mac.Current().Image?.Pixels[0]==81);Check(hub.Count==5);
            });
            foreach(string slot in new[]{DeviceSlots.Mac,DeviceSlots.Surface,DeviceSlots.Desktop})Test("Mixed five-image batch to "+slot+" keeps identities and auto-clears",()=>{
                if(hub.Count==0)hub.Restore();hub.SelectForTest(slot);var destination=slot==DeviceSlots.Mac?mac:slot==DeviceSlots.Surface?surface:host;int before=destination.Pastes.Count;hub.Shortcut(ShortcutAction.Paste);hub.Shortcut(ShortcutAction.Paste);
                PumpUntil(()=>hub.Count==0&&!hub.Busy&&destination.Pastes.Count==before+5&&host.View.CounterForTest.Captured==0,25000);
                var actual=destination.Pastes.Skip(before).Select(p=>p.Image!.Pixels[0]).ToArray();Check(actual.SequenceEqual(new byte[]{81,151,11,152,82}),"Unexpected FIFO pixels: "+string.Join(',',actual));Check(hub.Snapshot.Recovery?.Entries.Count==5,"Missing five-image recovery copy");
            });
            Test("Fifteen mixed captures paste once in strict request order",()=>{var expected=new List<byte>();for(int i=0;i<15;i++){string slot=i%3==0?DeviceSlots.Desktop:i%3==1?DeviceSlots.Surface:DeviceSlots.Mac;hub.SelectForTest(slot);expected.Add((byte)(slot==DeviceSlots.Desktop?++host.Scene:slot==DeviceSlots.Surface?++surface.Scene:++mac.Scene));if(slot==DeviceSlots.Desktop)host.Scene--;else if(slot==DeviceSlots.Surface)surface.Scene--;else mac.Scene--;hub.Shortcut(ShortcutAction.CaptureScreen);PumpUntil(()=>hub.Count==i+1);}
                Check(hub.Count==15);hub.Shortcut(ShortcutAction.CaptureScreen);Check(hub.Slots==15);hub.SelectForTest(DeviceSlots.Mac);int before=mac.Pastes.Count;hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>hub.Count==0&&!hub.Busy,30000);Check(mac.Pastes.Count==before+15&&mac.Pastes.Skip(before).Select(p=>p.Image!.Pixels[0]).SequenceEqual(expected));
            });
            Test("20 mixed captures refuse a legacy target intact and deliver to a capable receiver",()=>{
                var peer=hub.Mac.Connection;
                var original=hub.Mac.CollectionCapacity;
                Check(original==20&&hub.Surface.CollectionCapacity==20);
                hub.Mac.CollectionCapacity=15;
                host.Config.CollectionLimit=20;hub.Preferences();
                try {
                    var expected=new List<byte>();
                    for(int i=0;i<20;i++){
                        if(i==15)PumpUntil(()=>mac.Controller.CollectionCount==15);
                        string slot=i>=15?DeviceSlots.Surface:i%3==0?DeviceSlots.Desktop:i%3==1?DeviceSlots.Surface:DeviceSlots.Mac;
                        hub.SelectForTest(slot);
                        expected.Add((byte)(1+(slot==DeviceSlots.Desktop?host.Scene:slot==DeviceSlots.Surface?surface.Scene:mac.Scene)));
                        hub.Shortcut(ShortcutAction.CaptureScreen);PumpUntil(()=>hub.Count==i+1);
                    }
                    hub.SelectForTest(DeviceSlots.Mac);int before=mac.Pastes.Count;
                    Check(mac.Controller.CollectionCount==15&&hub.Count==20);
                    hub.Shortcut(ShortcutAction.Paste);
                    PumpUntil(()=>!hub.Busy&&hub.DebugState.Contains("supports 15 images"));
                    Check(hub.Count==20&&mac.Pastes.Count==before&&hub.Mac.Connection==peer&&hub.Mac.Available);
                    hub.Mac.CollectionCapacity=original;
                    hub.Preferences();PumpUntil(()=>mac.Controller.CollectionCount==20);
                    hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>hub.Count==0&&!hub.Busy,40000);
                    Check(mac.Pastes.Skip(before).Select(p=>p.Image!.Pixels[0]).SequenceEqual(expected)&&hub.Mac.Connection==peer);
                } finally {
                    host.Config.CollectionLimit=15;hub.Mac.CollectionCapacity=original;hub.Preferences();
                }
            });
            Test("Inactive Mac disconnect leaves Surface connected and usable",()=>{hub.SelectForTest(DeviceSlots.Surface);mac.Controller.Disconnect();PumpUntil(()=>!hub.Mac.Available);Check(hub.Surface.Available&&surface.Controller.Connected);hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65,Down=true});PumpUntil(()=>surface.InputLedger.PendingRelease);hub.SelectForTest(DeviceSlots.Desktop);PumpUntil(()=>!surface.InputLedger.PendingRelease);});
            Test("Wrong Surface secret cannot enroll on Mac slot",()=>{mac.Config.PairingCode=host.Config.PairingCode;mac.Controller.Connect();var end=Environment.TickCount64+1600;while(Environment.TickCount64<end){Application.DoEvents();Thread.Sleep(2);}Check(!hub.Mac.Available&&hub.Surface.Available);mac.Controller.Disconnect();mac.Config.PairingCode=host.Config.MacPairingCode;});
            Test("Mac reconnect restores its own geometry without resetting Surface",()=>{mac.Controller.Connect();PumpUntil(()=>hub.Mac.Available,10000);Check(hub.Surface.Available&&host.View.Arrangement.Regions.Count()==2);});
            Test("Active-client disconnect releases input and restores Host destination",()=>{hub.SelectForTest(DeviceSlots.Mac);hub.SendInput(DeviceSlots.Mac,new(){Kind="key",Code=162,Down=true});PumpUntil(()=>mac.InputLedger.PendingRelease);mac.Controller.Disconnect();PumpUntil(()=>!hub.Mac.Available&&!mac.InputLedger.PendingRelease);Check(hub.DebugState.Contains("active=Desktop")&&hub.Surface.Available);});
            Test("Clipboard and screenshots still operate after other client fails",()=>{surface.Copy(new(Text:"surviving-client"));PumpUntil(()=>host.Current().Text=="surviving-client");hub.SelectForTest(DeviceSlots.Surface);hub.Shortcut(ShortcutAction.CaptureScreen);PumpUntil(()=>hub.Count==1);hub.SelectForTest(DeviceSlots.Desktop);int before=host.Pastes.Count;hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>hub.Count==0&&!hub.Busy);Check(host.Pastes.Count==before+1);});
            Test("Emergency/pause sends releases without disconnecting unaffected sessions",()=>{hub.SelectForTest(DeviceSlots.Surface);hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=162,Down=true});PumpUntil(()=>surface.InputLedger.PendingRelease);hub.SetPaused(true);PumpUntil(()=>!surface.InputLedger.PendingRelease);Check(hub.Surface.Available&&hub.Paused);hub.SetPaused(false);});
            Test("Disconnect during Mac paste retains collection and unlocks without affecting Surface",()=>{
                mac.Controller.Connect();PumpUntil(()=>hub.Mac.Available);hub.SelectForTest(DeviceSlots.Desktop);for(int i=0;i<3;i++)hub.Shortcut(ShortcutAction.CaptureScreen);PumpUntil(()=>hub.Count==3);
                hub.SelectForTest(DeviceSlots.Mac);int before=mac.Pastes.Count;hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>mac.Pastes.Count>before);mac.Controller.Disconnect();PumpUntil(()=>!hub.Mac.Available&&!hub.Busy);
                Check(hub.Count==3&&hub.Surface.Available&&mac.Pastes.Count==before+1);hub.SelectForTest(DeviceSlots.Surface);hub.Retry(hub.Snapshot.Entries[1].Id);int delivered=surface.Pastes.Count;hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>hub.Count==0&&!hub.Busy);Check(surface.Pastes.Count==delivered+2);
            });
            Test("Changing saved mode constructs the corresponding adapter without native input",()=>{
                using var node=new Node("Host",Path.Combine(root,"mode-switch"),false);node.Config.Mode="Client";using var client=node.Controller.RecreateForMode();node.Config.Mode="Host";using var again=client.RecreateForMode();Check(again.HostForTest is not null);
            });
            Test("Collection disabled retains native desktop screenshot and immediate ordinary Paste",()=>{
                host.Config.CollectScreenshots=false;hub.Preferences();hub.SelectForTest(DeviceSlots.Desktop);int before=host.Pastes.Count;hub.Shortcut(ShortcutAction.CaptureScreen);hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>host.Pastes.Count>before);Check(host.Pastes[^1].Image?.Pixels[0]==host.Scene&&hub.Count==0);host.Config.CollectScreenshots=true;hub.Preferences();
            });
            mac.Controller.Connect();PumpUntil(()=>hub.Mac.Available);string profileA=hub.Mac.Profile,retiredLease=hub.Mac.Lease;var originalMap=host.View.Arrangement.MacBox;host.Config.MacMap=originalMap;
            Test("Overlapping account activation cannot preempt the current Mac lease",()=>{
                accountB.Controller.Connect();long until=Environment.TickCount64+1400;while(Environment.TickCount64<until){Application.DoEvents();Thread.Sleep(2);}Check(hub.Mac.Profile==profileA&&hub.Mac.Lease==retiredLease&&hub.Surface.Available);accountB.Controller.Disconnect();
            });
            Test("Account B becomes the same Mac without replaying account A clipboard",()=>{
                mac.Copy(new(Text:"Account A shared before switch"));PumpUntil(()=>host.Current().Text=="Account A shared before switch");accountB.Copy(new(Text:"Account B own clipboard"));accountB.Controller.Connect();mac.Controller.Disconnect();PumpUntil(()=>hub.Mac.Available&&hub.Mac.Profile!=profileA);
                Check(hub.Mac.Lease!=retiredLease&&host.View.Arrangement.MacBox==originalMap&&host.View.Arrangement.Regions.Count(r=>r.Device==DeviceSlots.Mac)==1&&hub.Surface.Available);
                hub.SelectForTest(DeviceSlots.Mac);int before=accountB.Pastes.Count;hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>accountB.Pastes.Count==before+1);Check(accountB.Pastes[^1].Text=="Account B own clipboard");
            });
            Test("Retired account lease cannot publish clipboard or replace the active profile",()=>{
                string text=host.Current().Text!,profileB=hub.Mac.Profile;hub.Receive(hub.Mac,new(){Kind="clip-intent",Session=retiredLease,Id=Guid.NewGuid().ToString(),Sequence=2_000_000});hub.Receive(hub.Mac,new(){Kind="hello",Session=retiredLease,Code=10,Text="DB2:Mac",Id=profileA,Displays=hub.Mac.Displays,Sequence=2_000_001});Check(host.Current().Text==text&&hub.Mac.Profile==profileB&&hub.Mac.Available);
            });
            Test("Account A returns with a fresh lease and the original Mac display position",()=>{
                accountB.Controller.Disconnect();PumpUntil(()=>!hub.Mac.Available);mac.Controller.Connect();PumpUntil(()=>hub.Mac.Available&&hub.Mac.Profile==profileA);Check(hub.Mac.Lease!=retiredLease&&host.View.Arrangement.MacBox==originalMap&&hub.Surface.Available);
            });
            Test("A pending capture cannot be completed by the other account",()=>{
                mac.CaptureGate.Reset();hub.SelectForTest(DeviceSlots.Mac);hub.Shortcut(ShortcutAction.CaptureScreen);PumpUntil(()=>hub.Slots==1);var e=hub.Snapshot.Entries[0];Check(e.SourceProfile==profileA);mac.Controller.Disconnect();PumpUntil(()=>!hub.Mac.Available);accountB.Controller.Connect();PumpUntil(()=>hub.Mac.Available&&hub.Mac.Profile!=profileA);
                foreach(var packet in CollectionWire.Image(Picture(219).Png,e with {Width=3,Height=2},hub.Snapshot.CollectionId))hub.Receive(hub.Mac,packet with {Session=hub.Mac.Lease,Sequence=++forgedSequence});
                Check(hub.Count==0&&hub.Snapshot.Entries[0].State=="Failed");hub.Mac.Gate.Reset();mac.CaptureGate.Set();hub.Clear();PumpUntil(()=>hub.Slots==0);
            });
            Test("Switch during batch preserves work and blocks cross-account receipt or automatic suffix replay",()=>{
                accountB.Controller.Disconnect();PumpUntil(()=>!hub.Mac.Available);mac.Controller.Connect();PumpUntil(()=>hub.Mac.Available&&hub.Mac.Profile==profileA);hub.SelectForTest(DeviceSlots.Desktop);for(int i=0;i<3;i++)hub.Shortcut(ShortcutAction.CaptureScreen);PumpUntil(()=>hub.Count==3);hub.SelectForTest(DeviceSlots.Mac);int before=mac.Pastes.Count;hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>mac.Pastes.Count==before+1);mac.Controller.Disconnect();PumpUntil(()=>!hub.Mac.Available&&!hub.Busy);accountB.Controller.Connect();PumpUntil(()=>hub.Mac.Available&&hub.Mac.Profile!=profileA);var interrupted=hub.Snapshot.Batch!;Check(interrupted.TargetProfile==profileA&&hub.Count==3);
                hub.Receive(hub.Mac,new(){Kind="batch-progress",Session=hub.Mac.Lease,Id=interrupted.Id,Sequence=++forgedSequence,Text=JsonSerializer.Serialize(new BatchProgress{State="Completed",Issued=3,Prepared=3})});Check(hub.Count==3&&hub.Snapshot.Batch!.State!="Completed");hub.Mac.Gate.Reset();hub.SelectForTest(DeviceSlots.Mac);before=accountB.Pastes.Count;hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>!hub.Busy);Check(accountB.Pastes.Count==before&&hub.Count==3);hub.Retry(hub.Snapshot.Entries[1].Id);hub.Shortcut(ShortcutAction.Paste);PumpUntil(()=>hub.Count==0&&!hub.Busy);Check(accountB.Pastes.Count==before+2);
            });
            accountB.Controller.Disconnect();
            host.Controller.Disconnect();surface.Controller.Disconnect();mac.Controller.Disconnect();
        }catch(Exception e){failed++;results.Add(new{Name="Three-device fixture setup",Passed=false,Error=e.ToString()});}
        File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=passed,Failed=failed,Scope="Production Host listeners on loopback only; distinct TLS secrets; real Surface Client Controller plus a C# Mac wire surrogate; native input/clipboard/focus replaced by isolated memory adapters. Does not validate Swift/macOS, real input, physical devices or browser acceptance.",Tests=results},new JsonSerializerOptions{WriteIndented=true}));return failed==0?0:1;
    }
    private static long forgedSequence=3_000_000;
}
