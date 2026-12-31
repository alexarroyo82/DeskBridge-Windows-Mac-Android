using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private sealed class Cell
    {
        internal uint Sequence;
        internal ClipboardContent Content=new();
        internal object? Owner;
    }
    private sealed class Publication(Cell cell,Action changed,object owner,Func<bool>? publishLocked=null,Func<bool>? readyLocked=null) : IBatchClipboard
    {
        private uint initial;
        private uint published;
        private string? screenshotId;
        private string? fingerprint;
        public uint Sequence=>published;
        public bool Owns=>cell.Owner==owner;
        public bool TargetRead=>false;
        public bool OtherRead=>false;
        public void SaveOriginal()=>initial=cell.Sequence;
        public void Publish(ClipboardPicture image,uint process,string? screenshotId=null) {if(publishLocked?.Invoke()==true)throw new ExternalException("Controlled publication lock");if(cell.Owner!=owner&&cell.Sequence!=initial)throw new InvalidOperationException("Foreign copy");this.screenshotId=Guid.NewGuid().ToString();fingerprint=image.Fingerprint;cell.Owner=owner;cell.Content=new(Image:image,ScreenshotId:this.screenshotId);cell.Sequence++;published=cell.Sequence;changed();}
        public bool ClearFinal() {if(cell.Owner!=owner||cell.Sequence!=published||cell.Content.ScreenshotId!=screenshotId)return false;cell.Content=new();cell.Sequence++;changed();return true;}
        public void PasteWillBeIssued() {if(readyLocked?.Invoke()==true)throw new ExternalException("Controlled readiness lock");if(!Owns||cell.Content.ScreenshotId!=screenshotId||cell.Content.Image?.Fingerprint!=fingerprint)throw new InvalidOperationException("Controlled clipboard identity mismatch");published=cell.Sequence;}
        public bool Restore()=>true;
        public bool RenderMessage(int m,nint p)=>false;
        public void Dispose() { }
    }
    private sealed class Node : IDisposable
    {
        internal readonly Cell Cell=new();
        internal readonly SettingsForm View;
        internal readonly Controller Controller;
        internal readonly List<ClipboardContent> Pastes=[];
        internal readonly System.Collections.Concurrent.ConcurrentQueue<Packet> InputEvents=new();
        internal Func<bool>? TestDesktop;
        internal readonly InputInjector InputLedger;
        internal readonly Settings Config;
        internal int Scene;
        internal string? FocusDisplay;
        internal readonly List<int> Pages=[];
        internal readonly System.Collections.Concurrent.ConcurrentQueue<Box> CapturedBounds=new();
        internal ClipboardPicture? FixtureCapture {get;set;}
        internal int DisplayWidth=800;
        internal BatchFocus FixtureFocus=new(101,102,1);
        internal Func<int,CancellationToken,Task>? FixtureBatchDelay;
        internal Action? BeforeRead;
        internal Action? BeforeBatchPublication;
        internal bool FailNextPaste,LockWrites;
        internal int WriteAttempts;
        internal int PublicationLocks,ReadinessLocks;
        internal readonly ManualResetEventSlim CaptureGate=new(true);
        private readonly bool native;
        private readonly Control foreignOwner=new();
        internal Node(string mode,string folder,bool native,string slot="Surface",InputEnvironment? input=null,MobileListenerOptions? mobileNetwork=null,bool recovery=false,Settings? configured=null,LifecycleWorker? lifecycle=null,bool backgroundClipboard=false,Action<Settings>? persistPeerLayout=null,CommunicationCounters? communicationTrace=null,List<DisplayInfo>? fixtureDisplays=null,Func<List<DisplayInfo>>? displaySource=null)
        {
            int ownerThread=Environment.CurrentManagedThreadId;
            void OnOwnerThread(){if(Environment.CurrentManagedThreadId!=ownerThread)throw new InvalidOperationException("Native clipboard/input callback escaped its owning UI thread.");}
            this.native=native;View=new(fixtureDisplays is null?new Settings():new Settings{Mode=mode},true);_=View.Handle;
            Controller? controller=null;
            void Changed()=>View.BeginInvoke(()=>controller!.ClipboardChanged());
            ClipboardSnapshot Read() {
                BeforeRead?.Invoke();
                if(native)return WindowsClipboard.Read(View.Handle)??new();
                return Cell.Content.Image is {} image?new(Image:new(ClipboardImageFormat.Png,image.Png)):new(Text:Cell.Content.Text);
            }
            ClipboardReadResult? ReadVersion(uint sequence) {
                // Capture the simulated clipboard version and payload before
                // the test renderer waits, matching a native open clipboard.
                if(Cell.Sequence!=sequence)return null;
                var content=Cell.Content;
                BeforeRead?.Invoke();
                var snapshot=content.Image is {} image?new ClipboardSnapshot(Image:new(ClipboardImageFormat.Png,image.Png)):new(Text:content.Text);
                return new(sequence,snapshot);
            }
            InputLedger=new((code,scan,extended,down)=>InputEvents.Enqueue(new(){Kind="key",Code=code,Down=down}),(flags,data,x,y)=>InputEvents.Enqueue(new(){Kind="mouse",Flags=(int)flags,Data=data}),point=>InputEvents.Enqueue(new(){Kind="move",X=point.X,Y=point.Y}));
            var services=new ControllerServices {
                MobileNetwork=mobileNetwork,
                ListenAddress=IPAddress.Loopback,ClientSlot=slot,Injector=InputLedger,SyntheticRecovery=recovery,Lifecycle=lifecycle,
                NativeInput=false,Input=input,VaultRoot=folder,Displays=displaySource??(()=>fixtureDisplays??[new("test","Synthetic display",new(0,0,DisplayWidth,600),96,96,true)]),
                Interactive=()=>TestDesktop?.Invoke()??true,Sequence=()=>native?Native.GetClipboardSequenceNumber():Cell.Sequence,
                Owns=_=>native?WindowsClipboard.OwnedBy(View.Handle):Cell.Owner==View,
                BackgroundClipboardRead=backgroundClipboard?(native?WindowsClipboard.ReadVersion:ReadVersion):null,
                PersistPeerLayout=persistPeerLayout,
                CommunicationTrace=communicationTrace,
                Read=_=>Read(),Write=(owner,content)=> {OnOwnerThread();WriteAttempts++;if(LockWrites)throw new ExternalException("Controlled clipboard lock");if(native)WindowsClipboard.Write(owner,content);else {Cell.Content=content;Cell.Owner=View;Cell.Sequence++;}Changed();},
                ClearScreenshot=(owner,id,seq)=> {if(LockWrites)throw new ExternalException("Controlled clipboard lock");if(native)return WindowsClipboard.ClearScreenshot(owner,id,seq);if(Cell.Owner!=View||Cell.Sequence!=seq||Cell.Content.ScreenshotId!=id)return false;Cell.Content=new();Cell.Sequence++;Changed();return true;},
                OnDisplay=(_,display)=>FocusDisplay==display.Id,Page=k=>Pages.Add(k),
                Focus=()=>FixtureFocus,Keys=action=> {
                    OnOwnerThread();
                    if(action!=ShortcutAction.Paste)return;if(FailNextPaste){FailNextPaste=false;throw new InvalidOperationException("Controlled paste failure");}
                    var snapshot=Read();Pastes.Add(new(snapshot.Text,snapshot.Image is {} raw?ClipboardImageCodec.FromCapture(raw):null));
                },Capture=bounds=> {CapturedBounds.Enqueue(bounds);if(!CaptureGate.Wait(8000))throw new TimeoutException("Controlled capture gate");return FixtureCapture??Picture(++Scene);}
            };
            services.Batch=new BatchServices {Clipboard=owner=>native?new BatchClipboard(owner):new Publication(Cell,Changed,View,()=>{
                BeforeBatchPublication?.Invoke();return PublicationLocks-->0;
            },()=>ReadinessLocks-->0),CheckFocus=expected=>{
                if(expected!=FixtureFocus)throw new InvalidOperationException("Destination focus/session changed.");
            },InputTime=()=>1, Paste=()=>services.Keys(ShortcutAction.Paste),
                Delay=(ms,ct)=>FixtureBatchDelay?.Invoke(ms,ct)??Task.Delay(ms,ct)};
            var settings=Config=configured??new Settings {Mode=mode,Diagnostics=true,BatchPasteDelayMs=500};
            Controller=controller=new(settings,View,services);View.Engine=Controller;
            if(mode=="Host")PumpUntil(()=>Controller.HostForTest.Initialization.IsCompletedSuccessfully);
        }
        internal void Copy(ClipboardContent content)
        {
            if(native)WindowsClipboard.Write(foreignOwner.Handle,content);else {Cell.Content=content;Cell.Owner=new object();Cell.Sequence++;}
            Controller.ClipboardChanged();
        }
        internal ClipboardContent Current()
        {
            if(!native)return Cell.Content;var raw=WindowsClipboard.Read(View.Handle);return new(raw?.Text,raw?.Image is {} image?ClipboardImageCodec.FromCapture(image):null);
        }
        internal void MousePaste(bool remote)
        {
            var router=new MouseShortcutRouter {RouteLocalPaste=true,BatchPastePending=Controller.StateForTest.UseScreenshots};
            foreach(var key in new[]{new ShortcutKey(162,0,false,true,true),new(86,0,false,true,true),new(86,0,false,false,true),new(162,0,false,false,true)}) {
                var decision=router.Key(key,remote,Environment.TickCount64);if(decision.Action is {} action)Controller.ShortcutForTest(action,remote);
            }
        }
        public void Dispose() {CaptureGate.Set();Controller.Dispose();View.Dispose();foreignOwner.Dispose();CaptureGate.Dispose();}
    }
    private static ClipboardPicture Picture(int value)=>ClipboardImageCodec.FromPixels((3,2,Enumerable.Range(0,6).SelectMany(_=>new byte[]{(byte)value,20,30,255}).ToArray()));
    private static Func<string>? debug;
    private static void PumpUntil(Func<bool> condition,int milliseconds=12000)
    {
        var until=Environment.TickCount64+milliseconds;
        while(!condition()) {if(Environment.TickCount64>until)throw new TimeoutException("Controlled pipeline condition timed out: "+debug?.Invoke());Application.DoEvents();Thread.Sleep(2);}
        Application.DoEvents();
    }
    private static T Pump<T>(Task<T> task) {PumpUntil(()=>task.IsCompleted);return task.GetAwaiter().GetResult();}
    internal static int Run(string output,bool native)
    {
        int passed=0,failed=0;List<object> results=[];string station="";
        void Check(bool value) {if(!value)throw new Exception("Clipboard pipeline assertion failed");}
        void Test(string name,Action body) {Console.WriteLine("PIPELINE "+name);try {body();passed++;results.Add(new{Name=name,Passed=true});}catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString()});Console.WriteLine("FAIL "+name+": "+e.Message);}}
        try {
            if(native)station=EnterPrivateStation();
            ApplicationConfiguration.Initialize();
            string root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"pipeline-fixture-"+Guid.NewGuid().ToString("N"));
            using var host=new Node("Host",Path.Combine(root,"host"),native,backgroundClipboard:true);using var client=new Node("Client",Path.Combine(root,"client"),false);debug=()=>host.Controller.HostForTest.DebugState;
            using var rsa=RSA.Create(2048);using var generated=new CertificateRequest("CN=DeskBridge isolated integration",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));using var cert=PeerConnection.LoadCertificate(generated.Export(X509ContentType.Pfx));
            string code=Pairing.Create(PeerConnection.Fingerprint(cert));
            async Task<(PeerConnection,PeerConnection)> Pair() {
                using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();using var deadline=new CancellationTokenSource(8000);
                var server=Task.Run(async()=>await PeerConnection.Authenticate(await listener.AcceptTcpClientAsync(deadline.Token),true,code,cert,deadline.Token));
                var socket=new TcpClient();await socket.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,deadline.Token);var c=await PeerConnection.Authenticate(socket,false,code,null,deadline.Token);return(await server,c);
            }
            var pair=Pump(Pair());using var hp=pair.Item1;using var cp=pair.Item2;using var cancel=new CancellationTokenSource();
            host.Controller.AttachTestPeer(hp);client.Controller.AttachTestPeer(cp);
            var hostSeen=new System.Collections.Concurrent.ConcurrentDictionary<string,bool>();
            var hr=hp.Run(async packet=> {await host.Controller.ReceiveForTest(packet);hostSeen[packet.Kind+packet.Id]=true;},cancel.Token);var cr=cp.Run(client.Controller.ReceiveForTest,cancel.Token);
            void Remote(bool value) {host.Controller.ControlForTest(value);Application.DoEvents();Thread.Sleep(20);Application.DoEvents();}
            Test("REPRO: stale clipboard payload after screenshot selection cannot abort after first Paste",()=> {
                Remote(false);string stale=Guid.NewGuid().ToString();cp.Send(new(){Kind="clip-intent",Id=stale,Revision=0});PumpUntil(()=>hostSeen.ContainsKey("clip-intent"+stale));
                for(int i=0;i<3;i++)host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);
                PumpUntil(()=>host.Controller.CollectionCount==3);int before=host.Pastes.Count;host.MousePaste(false);PumpUntil(()=>host.Pastes.Count>before);
                cp.Send(new(){Kind="clip",Id=stale,Revision=1,Text="obsolete synthetic payload"});PumpUntil(()=>hostSeen.ContainsKey("clip"+stale));
                PumpUntil(()=>host.Controller.CollectionCount==0||host.Controller.StateForTest.Batch?.State is "Failed" or "Uncertain" or "Cancelled");
                bool ok=host.Controller.CollectionCount==0&&host.Pastes.Count==before+3;
                if(!ok) {host.Controller.CancelBatch();PumpUntil(()=>!host.Controller.CollectionBusy);host.Controller.ClearCollection();}
                Check(ok);
            });
            host.Pastes.Clear();client.Pastes.Clear();
            Test("Actual Controllers and TLS: Host text reaches Client before mouse Paste",()=> {Remote(true);host.Copy(new(Text:"synthetic Host text 日本語"));host.MousePaste(true);PumpUntil(()=>client.Pastes.Count==1);Check(client.Pastes[^1].Text=="synthetic Host text 日本語");});
            Test("A stale batch lease cannot disable ordinary clipboard transport",()=> {var lease=Guid.NewGuid().ToString();hp.Send(new(){Kind="batch-lease",Id=lease});host.Copy(new(Text:"during stale lease"));int before=client.Pastes.Count;host.MousePaste(true);PumpUntil(()=>client.Pastes.Count>before);Check(client.Pastes[^1].Text=="during stale lease");hp.Send(new(){Kind="batch-release",Id=lease});});
            Test("Actual Controllers and TLS: Client text reaches Host before local mouse Paste",()=> {Remote(false);client.Copy(new(Text:"synthetic Client text 😀"));host.MousePaste(false);PumpUntil(()=>host.Pastes.Count==1);Check(host.Pastes[^1].Text=="synthetic Client text 😀");});
            Test("Host image payload is applied before prioritized Paste action",()=> {Remote(true);int before=client.Pastes.Count;host.Copy(new(Image:Picture(40)));host.MousePaste(true);PumpUntil(()=>client.Pastes.Count>before);Check(client.Pastes[^1].Image?.Fingerprint==Picture(40).Fingerprint);});
            Test("Client image payload reaches Host without clipboard feedback",()=> {Remote(false);client.Copy(new(Image:Picture(50)));PumpUntil(()=>host.Cell.Content.Image?.Fingerprint==Picture(50).Fingerprint||native);host.MousePaste(false);PumpUntil(()=>host.Pastes.Count==2);Check(host.Pastes[^1].Image?.Fingerprint==Picture(50).Fingerprint);});
            Test("Capture restores source and peer image clipboard behavior before Paste",()=> {Remote(false);host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.StateForTest.Entries.Count==1&&host.Controller.StateForTest.Entries[0].State=="Captured"&&client.Current().Image?.Fingerprint==Picture(host.Scene).Fingerprint);Check(host.Current().Image?.Fingerprint==Picture(host.Scene).Fingerprint);});
            Test("Real Controller screenshot followed by one mouse Paste clears collection",()=> {int before=host.Pastes.Count;host.MousePaste(false);PumpUntil(()=>host.Controller.CollectionCount==0&&host.Pastes.Count==before+1);Check(host.Pastes[^1].Image?.Fingerprint==Picture(host.Scene).Fingerprint);});
            Test("New ordinary copy overrides queued screenshots without losing collection",()=> {host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==1&&host.Controller.StateForTest.Entries[0].State=="Captured");Remote(true);host.Copy(new(Text:"new ordinary content"));host.MousePaste(true);int before=client.Pastes.Count;PumpUntil(()=>client.Pastes.Count>before);Check(client.Pastes[^1].Text=="new ordinary content"&&host.Controller.CollectionCount==1&&!host.Controller.StateForTest.UseScreenshots);});
            Test("Unrelated image also wins mouse Paste while screenshots remain queued",()=> {host.Copy(new(Image:Picture(77)));int before=client.Pastes.Count;host.MousePaste(true);PumpUntil(()=>client.Pastes.Count>before);Check(client.Pastes[^1].Image?.Fingerprint==Picture(77).Fingerprint&&host.Controller.CollectionCount==1);});
            Test("Peer copy wins over screenshots even before its notification reaches Host",()=> {host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,true);PumpUntil(()=>host.Controller.CollectionCount==2&&host.Controller.StateForTest.Entries.All(e=>e.State=="Captured"));client.Copy(new(Text:"peer copy overrides screenshots"));int before=client.Pastes.Count;host.MousePaste(true);PumpUntil(()=>client.Pastes.Count>before);Check(client.Pastes[^1].Text=="peer copy overrides screenshots"&&host.Controller.CollectionCount==2);host.Controller.ClearCollection();PumpUntil(()=>host.Controller.CollectionCount==0);Remote(false);host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==1&&host.Controller.StateForTest.Entries.All(e=>e.State=="Captured"));Remote(true);});
            Test("Next screenshot reselects FIFO collection; mixed-device batch reaches Surface",()=> {int start=client.Scene;host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,true);PumpUntil(()=>host.Controller.CollectionCount==2&&host.Controller.StateForTest.Entries.All(e=>e.State=="Captured"));host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,true);PumpUntil(()=>host.Controller.CollectionCount==3&&host.Controller.StateForTest.Entries.All(e=>e.State=="Captured"));int before=client.Pastes.Count;host.MousePaste(true);PumpUntil(()=>host.Controller.CollectionCount==0&&client.Pastes.Count==before+3);Check(client.Pastes.Skip(before).Select(c=>c.Image!.Pixels[0]).SequenceEqual(new byte[]{(byte)host.Scene,(byte)(start+1),(byte)(start+2)}));});
            Test("Final batch image is cleared on target and capture mirror after grace",()=> {PumpUntil(()=>client.Current().Image is null&&host.Current().Image is null);});
            Test("Second mouse Paste cannot repeat cleared final screenshot",()=> {int before=client.Pastes.Count;host.MousePaste(true);PumpUntil(()=>client.Pastes.Count>before);Check(client.Pastes[^1].Image is null&&host.Controller.CollectionCount==0);});
            Test("Text still synchronizes after remote batch release",()=> {Remote(false);client.Copy(new(Text:"after batch"));int before=host.Pastes.Count;host.MousePaste(false);PumpUntil(()=>host.Pastes.Count>before);Check(host.Pastes[^1].Text=="after batch");});
            Test("Copying identical text again after a screenshot is not suppressed or hijacked",()=> {Remote(true);host.Copy(new(Text:"repeat synthetic value"));int before=client.Pastes.Count;host.MousePaste(true);PumpUntil(()=>client.Pastes.Count>before);Remote(false);host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==1&&host.Controller.StateForTest.Entries[0].State=="Captured");Remote(true);int writes=client.WriteAttempts;before=client.Pastes.Count;host.Copy(new(Text:"repeat synthetic value"));host.MousePaste(true);PumpUntil(()=>client.Pastes.Count>before);Check(client.Pastes[^1].Text=="repeat synthetic value"&&client.WriteAttempts>writes&&host.Controller.CollectionCount==1);host.Controller.ClearCollection();});
            Test("Clipboard write conflict delays remote Paste until successful retry and acknowledgment",()=> {Remote(true);client.LockWrites=true;int writes=client.WriteAttempts,pastes=client.Pastes.Count;host.Copy(new(Text:"controlled lock"));host.MousePaste(true);PumpUntil(()=>client.WriteAttempts>writes);Check(client.Pastes.Count==pastes);client.LockWrites=false;PumpUntil(()=>client.Pastes.Count>pastes);Check(client.Pastes[^1].Text=="controlled lock");});
            Test("Known paste failure preserves screenshots and permits same-button retry",()=> {Remote(false);host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==1&&host.Controller.StateForTest.Entries[0].State=="Captured");host.FailNextPaste=true;host.MousePaste(false);PumpUntil(()=>host.Controller.StateForTest.Batch?.State is "Failed" or "Uncertain");var id=host.Controller.StateForTest.Entries[0].Id;host.Controller.ArmCollectionRetry(id);host.MousePaste(false);PumpUntil(()=>host.Controller.CollectionCount==0);});
            Test("Fifteen collected images traverse full Controller pipeline in order",()=> {Remote(false);int scene=host.Scene,before=host.Pastes.Count;for(int i=0;i<15;i++)host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==15&&host.Controller.StateForTest.Entries.All(e=>e.State=="Captured"));host.MousePaste(false);PumpUntil(()=>host.Controller.CollectionCount==0&&host.Pastes.Count==before+15,20000);Check(host.Pastes.Skip(before).Select(p=>p.Image!.Pixels[0]).SequenceEqual(Enumerable.Range(scene+1,15).Select(i=>(byte)i)));});
            Test("Own publication and synchronized writes do not produce update loops",()=> {int writes=host.WriteAttempts+client.WriteAttempts;var until=Environment.TickCount64+300;while(Environment.TickCount64<until){Application.DoEvents();Thread.Sleep(2);}Check(host.WriteAttempts+client.WriteAttempts==writes);});
            if(!native)Test("Windows-style format materialization on owned data is not a new user copy",()=> {int writes=host.WriteAttempts+client.WriteAttempts;host.Cell.Sequence++;host.Controller.ClipboardChanged();var until=Environment.TickCount64+100;while(Environment.TickCount64<until){Application.DoEvents();Thread.Sleep(2);}Check(host.WriteAttempts+client.WriteAttempts==writes);});
            Test("Pending captures do not inflate icon or Settings count; mixed completions increment once",()=> {
                Remote(false);host.CaptureGate.Reset();
                try {host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);Check(host.Controller.CollectionCount==0&&host.Controller.StateForTest.PendingCount==2&&host.View.CounterForTest.Captured==0);}
                finally {host.CaptureGate.Set();}
                PumpUntil(()=>host.Controller.CollectionCount==2&&client.View.CounterForTest.Captured==2);Check(host.View.CounterForTest.Captured==2&&host.Controller.StateForTest.Entries.Select(e=>e.Id).Distinct().Count()==2);
                host.Controller.ClearCollection();PumpUntil(()=>client.View.CounterForTest.Captured==0);
            });
            Test("Duplicate Surface capture requests and image retries never reserve extra screenshots",()=> {
                Remote(true);host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,true);PumpUntil(()=>host.Controller.CollectionCount==1&&client.Controller.CollectionCount==1);var state=host.Controller.StateForTest;var entry=state.Entries.Single();int scenes=client.Scene;
                hp.Send(new(){Kind="collection-capture",Id=entry.Id,Revision=entry.Sequence,Text=state.CollectionId});hp.Send(new(){Kind="collection-capture",Id=entry.Id,Revision=entry.Sequence,Text=state.CollectionId});
                var until=Environment.TickCount64+350;while(Environment.TickCount64<until){Application.DoEvents();Thread.Sleep(2);}Check(host.Controller.CollectionCount==1&&client.Controller.CollectionCount==1&&client.Scene==scenes);host.Controller.ClearCollection();PumpUntil(()=>client.Controller.CollectionCount==0);
                hp.Send(CollectionWire.State(state));var wait=Environment.TickCount64+100;while(Environment.TickCount64<wait){Application.DoEvents();Thread.Sleep(2);}Check(client.Controller.CollectionCount==0&&client.View.CounterForTest.Captured==0);
            });
            Test("New ordinary text during final grace survives cleanup on both endpoints",()=> {
                Remote(false);host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==1);int before=host.Pastes.Count;host.MousePaste(false);PumpUntil(()=>host.Pastes.Count==before+1);host.Copy(new(Text:"newer during final grace"));PumpUntil(()=>host.Controller.CollectionCount==0);PumpUntil(()=>client.Current().Text=="newer during final grace");Check(host.Current().Text=="newer during final grace");
            });
            Test("Five-image Surface batch counts once each clears both clipboards then starts at one",()=> {
                Remote(true);int scene=client.Scene,before=client.Pastes.Count;
                for(int i=0;i<5;i++)host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,true);
                PumpUntil(()=>host.Controller.CollectionCount==5&&client.Controller.CollectionCount==5);Check(host.View.CounterForTest.Captured==5&&client.View.CounterForTest.Captured==5);
                host.MousePaste(true);PumpUntil(()=>host.Controller.CollectionCount==0&&client.Controller.CollectionCount==0&&client.Pastes.Count==before+5,20000);PumpUntil(()=>host.Current().Image is null&&client.Current().Image is null);
                Check(client.Pastes.Skip(before).Select(p=>p.Image!.Pixels[0]).SequenceEqual(Enumerable.Range(scene+1,5).Select(i=>(byte)i))&&host.View.CounterForTest.Captured==0&&client.View.CounterForTest.Captured==0);
                host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,true);PumpUntil(()=>host.Controller.CollectionCount==1&&client.Controller.CollectionCount==1);host.Controller.ClearCollection();PumpUntil(()=>client.Controller.CollectionCount==0);
            });
            Test("Fresh collection does not count completed recovery and restart clearly labels valid active images",()=> {
                Remote(false);host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==1);host.Controller.ClearCollection();Check(host.Controller.CollectionCount==0&&host.Controller.StateForTest.Recovery is not null);Pump(host.Controller.FlushCollection().ContinueWith(_=>true));
                // The unrelated restart pair has its own STA. Keep both
                // original peers alive and require an unbroken connection.
                var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var worker=new Thread(()=>{
                    try{
                        void RunRestart(){
                string folder=Path.Combine(root,"restart");
                using(var first=new Node("Host",folder,false)) {first.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>first.Controller.CollectionCount==1);Pump(first.Controller.FlushCollection().ContinueWith(_=>true));}
                using var reopened=new Node("Host",folder,false);Check(reopened.Controller.CollectionCount==1&&reopened.Controller.StateForTest.Origin=="Restart"&&reopened.View.CounterForTest.Label.Contains("restored collection"));reopened.Copy(new(Text:"clipboard independent"));reopened.Controller.ClearCollection();Check(reopened.Controller.CollectionCount==0&&reopened.Current().Text=="clipboard independent");
                        }
                        RunRestart();done.SetResult(true);
                    }catch(Exception e){done.SetException(e);}
                }){IsBackground=true};
                worker.SetApartmentState(ApartmentState.STA);
                long began=Environment.TickCount64;worker.Start();
                Pump(done.Task);
                Console.WriteLine("Restart workload ms "+(Environment.TickCount64-began));
                Check(worker.Join(1500)&&hp.Connected&&cp.Connected&&!hr.IsCompleted&&!cr.IsCompleted);
            });
            Test("Delayed publication, repeated mouse clicks and orphan PNG chunks cannot restart or corrupt FIFO",()=> {
                Remote(false);string stale=Guid.NewGuid().ToString();cp.Send(new(){Kind="clip-intent",Id=stale,Revision=host.Controller.StateForTest.LastCaptureSequence});PumpUntil(()=>hostSeen.ContainsKey("clip-intent"+stale));
                int scene=host.Scene,before=host.Pastes.Count;for(int i=0;i<2;i++)host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==2);
                host.PublicationLocks=3;host.ReadinessLocks=2;host.MousePaste(false);host.MousePaste(false);host.MousePaste(false);PumpUntil(()=>host.Pastes.Count==before+1);host.MousePaste(false);
                var picture=Picture(99);var send=Task.Run(async()=>{foreach(var packet in ClipboardImages.Packets(picture.Png,picture.Width,picture.Height,42))if(!await cp.SendBulkAsync(packet with {Id=stale},default))throw new IOException("Test packet rejected");return true;});Pump(send);PumpUntil(()=>hostSeen.ContainsKey("image-end"+stale));
                PumpUntil(()=>host.Controller.CollectionCount==0,15000);Check(host.Pastes.Skip(before).Select(p=>p.Image!.Pixels[0]).SequenceEqual(new[]{(byte)(scene+1),(byte)(scene+2)}));
            });
            Test("Old cleanup packet during a later Surface batch cannot erase its prepared images",()=> {
                Remote(true);var old=host.Controller.StateForTest.Recovery!;int scene=client.Scene,before=client.Pastes.Count;
                for(int i=0;i<2;i++)host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,true);PumpUntil(()=>host.Controller.CollectionCount==2);host.MousePaste(true);PumpUntil(()=>client.Pastes.Count==before+1);
                hp.Send(new(){Kind="collection-cleanup",Id=old.BatchId,Text=JsonSerializer.Serialize(old.Entries.Select(e=>e.Id).ToList())});
                PumpUntil(()=>host.Controller.CollectionCount==0,15000);Check(client.Pastes.Skip(before).Select(p=>p.Image!.Pixels[0]).SequenceEqual(new[]{(byte)(scene+1),(byte)(scene+2)}));
            });
            Test("A duplicate committed clipboard intent cannot cancel a selected retry or replay image one",()=> {
                Remote(false);for(int i=0;i<2;i++)host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==2);
                var prior=hostSeen.Keys.ToHashSet();client.Copy(new(Text:"controlled committed copy"));PumpUntil(()=>host.Current().Text=="controlled committed copy");var key=hostSeen.Keys.Single(k=>k.StartsWith("clip-intent",StringComparison.Ordinal)&&!prior.Contains(k));string id=key["clip-intent".Length..];
                var state=host.Controller.StateForTest;host.Controller.ArmCollectionRetry(state.Entries[0].Id);int before=host.Pastes.Count;host.MousePaste(false);PumpUntil(()=>host.Pastes.Count==before+1);
                cp.Send(new(){Kind="clip-intent",Id=id,Revision=state.LastCaptureSequence});PumpUntil(()=>host.Controller.CollectionCount==0,15000);Check(host.Pastes.Count==before+2&&host.Pastes.Skip(before).Select(p=>p.Image!.Pixels[0]).Distinct().Count()==2);
            });
            Test("Pending capture clipboard retries are fenced before batch and cannot republish after cleanup",()=> {
                Remote(false);host.LockWrites=true;
                try {for(int i=0;i<2;i++)host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);PumpUntil(()=>host.Controller.CollectionCount==2);int before=host.Pastes.Count;host.MousePaste(false);PumpUntil(()=>host.Pastes.Count==before+1);host.LockWrites=false;PumpUntil(()=>host.Controller.CollectionCount==0,15000);Check(host.Pastes.Count==before+2);PumpUntil(()=>host.Current().Image is null);}
                finally {host.LockWrites=false;}
            });
            Test("Diagnostic files contain only the permitted metadata schema",()=> {var paths=new[]{Path.Combine(root,"host","diagnostics.jsonl"),Path.Combine(root,"client","diagnostics.jsonl")};PumpUntil(()=>paths.All(File.Exists));var allowed=new HashSet<string>{"Utc","Ordinal","Event","Kind","Id","State","Count","Sequence","PreviousCount","ImageId","ClipboardSequence","ErrorType","ErrorCode"};foreach(var path in paths)foreach(string line in File.ReadAllLines(path)) {using var doc=JsonDocument.Parse(line);Check(doc.RootElement.EnumerateObject().All(p=>allowed.Contains(p.Name)));Check(!line.Contains("synthetic value")&&!line.Contains("日本語")&&!line.Contains(code));}});
            Test("Reconnection followed by mixed capture and repeated Paste dispatches each image once",()=> {
                hp.Dispose();cp.Dispose();host.Controller.Disconnect();client.Controller.Disconnect();var next=Pump(Pair());using var h2=next.Item1;using var c2=next.Item2;
                host.Controller.AttachTestPeer(h2);client.Controller.AttachTestPeer(c2);var hRun=h2.Run(host.Controller.ReceiveForTest,cancel.Token);var cRun=c2.Run(client.Controller.ReceiveForTest,cancel.Token);
                Remote(false);int hScene=host.Scene,cScene=client.Scene,before=client.Pastes.Count;host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,false);Remote(true);host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,true);PumpUntil(()=>host.Controller.CollectionCount==2);host.MousePaste(true);host.MousePaste(true);
                PumpUntil(()=>host.Controller.CollectionCount==0&&client.Pastes.Count==before+2,15000);Check(client.Pastes.Skip(before).Select(p=>p.Image!.Pixels[0]).SequenceEqual(new[]{(byte)(hScene+1),(byte)(cScene+1)}));
                Remote(false);h2.Dispose();c2.Dispose();PumpUntil(()=>hRun.IsCompleted&&cRun.IsCompleted);_=hRun.Exception;_=cRun.Exception;
            });
            Test("Local ordinary copy and mouse Paste work with the peer disconnected",()=> {hp.Dispose();cp.Dispose();host.Copy(new(Text:"local offline"));int before=host.Pastes.Count;host.MousePaste(false);PumpUntil(()=>host.Pastes.Count>before);Check(host.Pastes[^1].Text=="local offline");});
            cancel.Cancel();hp.Dispose();cp.Dispose();PumpUntil(()=>hr.IsCompleted&&cr.IsCompleted);_=hr.Exception;_=cr.Exception;
        } catch(Exception e) {failed++;results.Add(new{Name=native?"Private native clipboard isolation prerequisite":"Pipeline setup",Passed=false,Error=e.ToString()});}
        File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=passed,Failed=failed,NativeClipboard=native,Station=station,Scope=native?"One endpoint uses real Win32 clipboard in private invisible station, peer uses private memory; actual Controllers/TLS/controlled paste receivers. No real SendInput, foreground apps, browser or two-machine acceptance.":"Actual Controllers, TLS, PNG codecs, shortcut policy, batch engine and controlled paste receivers with separate in-memory OS clipboard cells. No real clipboard or input.",Tests=results},new JsonSerializerOptions{WriteIndented=true}));return failed==0?0:1;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern nint CreateWindowStation(string name,uint flags,uint access,nint security);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern nint CreateDesktop(string name,nint device,nint mode,uint flags,uint access,nint security);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool GetUserObjectInformation(nint handle,int index,nint buffer,uint bytes,out uint needed);
    private static string EnterPrivateStation()
    {
        nint station=CreateWindowStation("DeskBridgePipeline-"+Guid.NewGuid().ToString("N"),1,0x37f,0);if(station==0)throw new System.ComponentModel.Win32Exception();
        nint buffer=Marshal.AllocHGlobal(1024);string name;
        try {if(!GetUserObjectInformation(station,2,buffer,1024,out _))throw new System.ComponentModel.Win32Exception();name=Marshal.PtrToStringUni(buffer)!;if(name.Equals("WinSta0",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Interactive station refused");if(!GetUserObjectInformation(station,1,buffer,1024,out _)||(Marshal.ReadInt32(buffer,8)&1)!=0)throw new InvalidOperationException("Visible station refused");}finally{Marshal.FreeHGlobal(buffer);}
        if(!SetProcessWindowStation(station))throw new System.ComponentModel.Win32Exception();nint desktop=CreateDesktop("Pipeline",0,0,0,0x1ff,0);if(desktop==0||!SetThreadDesktop(desktop))throw new System.ComponentModel.Win32Exception();return name;
    }
}


