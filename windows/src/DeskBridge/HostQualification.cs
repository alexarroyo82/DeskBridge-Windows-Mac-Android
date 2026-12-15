using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process,uint flags);
    private static readonly DisplayInfo[] LabDisplays=[new("test","Lab display",new(0,0,800,600),96,96,true)];
    private static int FreePort()
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
    private static void Expect(bool value,string error)
    {
        if(!value)throw new InvalidOperationException(error);
    }
    private static void PumpFor(int milliseconds)
    {
        var watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<milliseconds){Application.DoEvents();Thread.Sleep(4);}
    }
    private static void SetUpHost(Node host)=>SetUpHost(host.Config);
    private static void SetUpHost(Settings config)
    {
        using var rsa=RSA.Create(2048);
        using var cert=new CertificateRequest("CN=DeskBridge disposable lab",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(2));
        var pfx=cert.Export(X509ContentType.Pfx);
        var fingerprint=PeerConnection.Fingerprint(cert);
        config.Certificate=Convert.ToBase64String(pfx);
        config.PairingCode=Pairing.Create(fingerprint);
        config.MacPairingCode=Pairing.Create(fingerprint);
        config.Port=FreePort();
        do {config.MacPort=FreePort();} while(config.MacPort==config.Port);
        config.MobilePairingCode=Pairing.Create(fingerprint);
        do {config.MobilePort=FreePort();} while(config.MobilePort==config.Port||config.MobilePort==config.MacPort);
    }
    private static void TickHost(HostEngine hub) =>
        typeof(HostEngine).GetMethod("Tick",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(hub,null);
    private static int Reserved(HostEngine hub) =>
        ((Dictionary<string,int>)typeof(HostEngine).GetField("reservedImages",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(hub)!).Values.Sum();

    private sealed class StrictMac : IDisposable
    {
        private readonly CancellationTokenSource stop=new();
        internal readonly ConcurrentQueue<int> Hellos=new();
        internal int Rejected;
        internal readonly Task End;
        internal StrictMac(Node host,Action<Packet>? onPacket=null)
        {
            End=Task.Run(async()=>{
                try {
                    using var tcp=new TcpClient();
                    await tcp.ConnectAsync(IPAddress.Loopback,host.Config.MacPort,stop.Token);
                    using var peer=await PeerConnection.Authenticate(tcp,false,host.Config.MacPairingCode,null,stop.Token);
                    var profile=Guid.NewGuid().ToString();
                    await peer.Run(p=>{
                        if(p.Kind=="hello"){
                            Hellos.Enqueue(p.Code);
                            // Mirrors Client.swift's hello guard after Wire.swift has accepted a lease.
                            if(p.Code!=10||p.Text!="DB2:Mac"||!Guid.TryParse(p.Session,out _)){
                                Interlocked.Increment(ref Rejected);return Task.CompletedTask;
                            }
                            peer.SessionToken=p.Session;
                            peer.Send(new(){Kind="hello",Code=10,Text="DB2:Mac",Id=profile,Displays=[..LabDisplays]});
                        }
                        onPacket?.Invoke(p);
                        return Task.CompletedTask;
                    },stop.Token);
                }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                catch(IOException)when(stop.IsCancellationRequested){}
            });
        }
        public void Dispose()=>stop.Cancel();
    }

    private sealed class SurfaceProcess : IDisposable
    {
        private readonly Process child;
        private readonly StreamWriter input;
        private int serial;
        internal SurfaceProcess(string dotnet,string assembly,string root,Node host):this(dotnet,assembly,root,host.Config){}
        internal SurfaceProcess(string dotnet,string assembly,string root,Settings configuration)
        {
            var launch=new ProcessStartInfo(dotnet){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
            foreach(var arg in new[]{assembly,"surface-peer",root})launch.ArgumentList.Add(arg);
            child=Process.Start(launch)??throw new InvalidOperationException("Surface helper start failed");
            input=child.StandardInput;input.AutoFlush=true;
            input.WriteLine(JsonSerializer.Serialize(new {configuration.Port,Code=configuration.PairingCode}));
        }
        internal JsonElement Ask(string command)
        {
            input.WriteLine(command);
            var response=child.StandardOutput.ReadLineAsync();
            PumpUntil(()=>response.IsCompleted,4000);
            var line=response.GetAwaiter().GetResult();
            using var doc=JsonDocument.Parse(line??throw new IOException("Surface helper closed"));
            return doc.RootElement.Clone();
        }
        internal async Task<bool> HeldOnWorker(CancellationToken token)
        {
            await input.WriteLineAsync("state".AsMemory(),token).ConfigureAwait(false);
            var line=await child.StandardOutput.ReadLineAsync(token).ConfigureAwait(false);
            using var doc=JsonDocument.Parse(line??throw new IOException("Surface helper closed"));
            return doc.RootElement.GetProperty("Held").GetBoolean();
        }
        internal string Copy()
        {
            var text="surface-synthetic-"+(++serial);
            Ask("copy "+text);
            return text;
        }
        public void Dispose()
        {
            try {input.WriteLine("quit");input.Dispose();if(!child.WaitForExit(5000))child.Kill();}
            catch(InvalidOperationException){}catch(IOException){}
            finally{child.Dispose();}
        }
    }

    private sealed class UiProbe : IDisposable
    {
        private long posted,completed,maxGap;
        private readonly System.Threading.Timer timer;
        internal long Completed=>Interlocked.Read(ref completed);
        internal double MaxGapMs=>Interlocked.Read(ref maxGap)*1000.0/Stopwatch.Frequency;
        internal UiProbe(Control view)
        {
            timer=new(_=>{
                if(Interlocked.CompareExchange(ref posted,1,0)!=0)return;
                var start=Stopwatch.GetTimestamp();
                try{view.BeginInvoke(()=>{
                    long elapsed=Stopwatch.GetTimestamp()-start;
                    if(elapsed>Interlocked.Read(ref maxGap))Interlocked.Exchange(ref maxGap,elapsed);
                    Interlocked.Increment(ref completed);Interlocked.Exchange(ref posted,0);
                });}catch(InvalidOperationException){Interlocked.Exchange(ref posted,0);}
            },null,TimeSpan.Zero,TimeSpan.FromMilliseconds(50));
        }
        public void Dispose()=>timer.Dispose();
    }

    private static Phone ConnectQualificationPhone(Node host)
    {
        string identity=Guid.NewGuid().ToString();
        for(int attempt=0;attempt<3;attempt++){
            var phone=new Phone(identity);
            var worker=phone.Run(host.Config.MobilePort,host.Config.MobilePairingCode);
            try {
                PumpUntil(()=>worker.IsCompleted||host.Controller.HostForTest.MobileConnected,6500);
                if(host.Controller.HostForTest.MobileConnected)return phone;
            }catch(TimeoutException){}
            phone.Dispose();
            Console.WriteLine("Mobile surrogate startup did not complete; retrying disposable session.");
            PumpFor(350);
        }
        throw new IOException("Could not start the disposable Mobile surrogate.");
    }
    internal static int QualifyHost(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string mode=args[1], output=Path.GetFullPath(args[2]), dotnet=args[4], client20=args[5];
        int seconds=int.Parse(args[3]);
        if(seconds<0||seconds>36*3600||!new[]{"host","surface","mac","both","mobile","all","faults","vault","mixed-batch","clipboard-read","clipboard-control","clipboard-soak","clipboard-host","peer-settings","transport-write"}.Contains(mode))return 64;
        string root=Path.Combine(Path.GetDirectoryName(output)!,"fixture-"+Guid.NewGuid().ToString("N"));
        var results=new List<object>();
        int failed=0;
        void Test(string name,Func<object> test)
        {
            var watch=Stopwatch.StartNew();
            try {var observation=test();results.Add(new{Name=name,Passed=true,Milliseconds=watch.ElapsedMilliseconds,Observation=observation});Console.WriteLine("PASS "+name);}
            catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Milliseconds=watch.ElapsedMilliseconds,Error=e.ToString()});Console.WriteLine("FAIL "+name+" "+e.Message);}
        }
        try {
            if(mode=="peer-settings") {
                QualifyPeerSettings(root,dotnet,client20,Test);
            } else if(mode=="transport-write"){
                Test("Lease retirement drains a backpressured authenticated transport",()=>{
                    var fixture=Task.Run(QualifyTransportWrite);
                    PumpUntil(()=>fixture.IsCompleted);
                    return fixture.GetAwaiter().GetResult();
                });
            } else {
            Vec cursor=new(400,300);
            bool backgroundClipboard=mode is "clipboard-read" or "clipboard-soak" or "clipboard-host";
            using var host=new Node("Host",root+"/host",false,input:new(){Hooks=false,Cursor=()=>cursor,Warp=value=>cursor=value,Local=_=>{},Text=_=>{}},backgroundClipboard:backgroundClipboard);
            SetUpHost(host);
            host.Config.Diagnostics=false;
            var hub=host.Controller.HostForTest;
            bool hasSurface=mode is "surface" or "both" or "all" or "clipboard-soak";
            bool hasMac=mode is "mac" or "both" or "all" or "clipboard-soak";
            bool hasMobile=mode is "mobile" or "all" or "clipboard-soak";
            host.Config.MobileEnabled=hasMobile;
            host.Controller.Connect();
            PumpFor(250);
            if(mode is "clipboard-read" or "clipboard-control") {
                QualifyClipboardRead(host,root,dotnet,client20,backgroundClipboard,Test);
            } else if(mode=="mixed-batch") {
                Test("Mixed Host/Surface 2.0 sends capture and paste acknowledgments in order",()=>{
                    using var surface=new SurfaceProcess(dotnet,client20,root+"/surface",host);
                    using var mac=new Node("Client",root+"/mac",false,DeviceSlots.Mac);
                    mac.Config.Host="127.0.0.1";mac.Config.Port=host.Config.MacPort;mac.Config.PairingCode=host.Config.MacPairingCode;
                    mac.Controller.Connect();host.Scene=100;mac.Scene=150;
                    PumpUntil(()=>hub.Surface.Available&&hub.Mac.Available);
                    using var probe=new UiProbe(host.View);
                    surface.Ask("scene");
                    foreach(var target in new[]{DeviceSlots.Surface,DeviceSlots.Desktop,DeviceSlots.Mac}){
                        hub.SelectForTest(target);hub.Shortcut(ShortcutAction.CaptureScreen);
                    }
                    PumpUntil(()=>hub.Count==3&&hub.Snapshot.Entries.All(e=>e.State=="Captured"),15000);
                    var order=hub.Snapshot.Entries.Select(e=>e.Device).ToArray();
                    Expect(order.SequenceEqual(["Surface","Host","Mac"]),"Unexpected capture request ordering");
                    hub.SelectForTest(DeviceSlots.Surface);hub.Shortcut(ShortcutAction.Paste);hub.Shortcut(ShortcutAction.Paste);
                    PumpUntil(()=>hub.Count==0&&!hub.Busy,20000);
                    var results=surface.Ask("state").GetProperty("PastedPixels").EnumerateArray().Select(p=>p.GetInt32()).ToArray();
                    Expect(results.SequenceEqual([51,101,151])&&hub.Snapshot.Recovery?.Entries.Count==3,"FIFO order, duplicate prevention or recovery mismatch");
                    return new {CaptureOrder=order,PastedPixels=results,RetainedRecovery=hub.Snapshot.Recovery!.Entries.Count,probe.MaxGapMs};
                });
            } else if(mode=="vault") {
                Test("Vault contention does not block Copy Selected or Surface heartbeats",()=>{
                    using var surface=new SurfaceProcess(dotnet,client20,root+"/surface",host);
                    PumpUntil(()=>hub.Surface.Available);
                    hub.Shortcut(ShortcutAction.CaptureScreen);
                    PumpUntil(()=>hub.Count==1);
                    var fenced=hub.Flush();PumpUntil(()=>fenced.IsCompletedSuccessfully);
                    string capture=hub.Snapshot.Entries.Single().Id;
                    var vault=typeof(HostEngine).GetField("vault",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(hub)!;
                    var gate=vault.GetType().GetField("sync",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(vault)!;
                    var previous=hub.Surface.Connection;
                    (double MaxDelay,bool SameSurface) Observe(bool copy) {
                        using var probe=new UiProbe(host.View);
                        using var entered=new ManualResetEventSlim();
                        var worker=new Thread(()=>{lock(gate){entered.Set();Thread.Sleep(2400);}}) {IsBackground=true};
                        worker.Start();
                        PumpUntil(()=>entered.IsSet);
                        if(copy){
                            var selected=hub.CopySelected(capture,DeviceSlots.Desktop);
                            PumpFor(400);
                            Expect(!selected.IsCompleted,"Read bypassed the held vault lock");
                            PumpUntil(()=>selected.IsCompletedSuccessfully);
                            Expect(host.Cell.Content.Image?.Fingerprint==Picture(host.Scene).Fingerprint,"Copy did not publish stored image");
                        }
                        PumpFor(copy?950:2550);
                        PumpUntil(()=>hub.Surface.Available,10000);
                        Expect(worker.Join(1000),"Fixture vault worker did not exit");
                        return (probe.MaxGapMs,ReferenceEquals(previous,hub.Surface.Connection));
                    }
                    var control=Observe(false);
                    var contended=Observe(true);
                    Expect(control.MaxDelay<1000&&control.SameSurface,"Unexpected stall during lock hold with no UI vault access");
                    Expect(contended.MaxDelay<900&&contended.SameSurface,"Vault contention blocked the UI or retired Surface");
                    return new {InjectedVaultHoldMs=2400,ControlGapMs=control.MaxDelay,ControlSessionUnchanged=control.SameSurface,ContendedGapMs=contended.MaxDelay,NewSurfaceConnection=!contended.SameSurface};
                });
                Test("Contended receipt keeps input live and cancellation prevents paste",()=>{
                    using var surface=new SurfaceProcess(dotnet,client20,root+"/receipt-surface",host);
                    PumpUntil(()=>hub.Surface.Available);
                    var previous=hub.Surface.Connection;
                    var vault=typeof(HostEngine).GetField("vault",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(hub)!;
                    var gate=vault.GetType().GetField("sync",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(vault)!;
                    using var entered=new ManualResetEventSlim();
                    using var release=new ManualResetEventSlim();
                    var worker=new Thread(()=>{lock(gate){entered.Set();release.Wait(8000);}}){IsBackground=true};
                    using var probe=new UiProbe(host.View);
                    int before=host.Pastes.Count;
                    host.BeforeBatchPublication=()=>{
                        worker.Start();
                        Expect(entered.Wait(1000),"Could not acquire the synthetic receipt gate");
                    };
                    try {
                        hub.Shortcut(ShortcutAction.Paste);
                        PumpUntil(()=>entered.IsSet);
                        PumpFor(2400);
                        Expect(hub.Busy&&host.Pastes.Count==before&&ReferenceEquals(previous,hub.Surface.Connection),
                            "Undurable receipt allowed a paste or lost Surface");
                        hub.CancelBatch();
                    }finally{
                        host.BeforeBatchPublication=null;release.Set();
                        if(worker.IsAlive)worker.Join(1000);
                    }
                    PumpUntil(()=>!hub.Busy);
                    Expect(hub.Count==1&&host.Pastes.Count==before&&probe.MaxGapMs<900,"Cancellation or UI progress failed");
                    return new {HeldAtLeastMs=2400,probe.MaxGapMs,Issued=host.Pastes.Count-before,Retained=hub.Count,SameSurface=ReferenceEquals(previous,hub.Surface.Connection)};
                });
            } else if(mode=="faults") {
                Test("Real TLS topology refresh preserves the Swift 2.0 lease and hello guard",()=>{
                    using var mac=new StrictMac(host);
                    PumpUntil(()=>hub.Mac.Available||mac.End.IsCompleted);
                    Expect(hub.Mac.Available,"Initial Mac 10 lease not negotiated");
                    using var probe=new UiProbe(host.View);
                    host.DisplayWidth=820;
                    for(int i=0;i<20;i++)TickHost(hub);
                    PumpUntil(()=>mac.Hellos.Count==2);
                    Expect(mac.Hellos.SequenceEqual([10,10])&&Volatile.Read(ref mac.Rejected)==0&&hub.Mac.Available,"Unexpected topology codes");
                    PumpFor(250);
                    return new {Codes=mac.Hellos.ToArray(),SwiftGuardRejections=mac.Rejected,HostMacAvailable=hub.Mac.Available,probe.Completed,probe.MaxGapMs};
                });
                Test("Interrupted capture expiry releases receiver and budget debit",()=>{
                    using var surface=new SurfaceProcess(dotnet,client20,root+"/surface",host);
                    PumpUntil(()=>hub.Surface.Available);
                    // Reserve on Host and dispatch a normal transfer start. A no-reply
                    // synthetic request goes directly through the real capture handler.
                    var collection=(ScreenshotCollection)typeof(HostEngine).GetField("collection",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(hub)!;
                    var entry=collection.Reserve(DeviceSlots.Surface);
                    var image=Picture(11);
                    var start=CollectionWire.Image(image.Png,entry with {Width=image.Width,Height=image.Height},collection.State.CollectionId).First();
                    hub.Receive(hub.Surface,start with {Sequence=1_000_000});
                    Expect(hub.Surface.Captures.ContainsKey(entry.Id),"Receiver did not start");
                    int before=Reserved(hub);
                    using var probe=new UiProbe(host.View);
                    PumpFor(30500);TickHost(hub);PumpFor(100);
                    Expect(!hub.Surface.Captures.ContainsKey(entry.Id)&&collection.Find(entry.Id)?.State=="Failed","Transfer did not expire");
                    int after=Reserved(hub);
                    Expect(before>0&&after==0,"Expired transfer kept a reservation");
                    surface.Ask("disconnect");PumpUntil(()=>!hub.Surface.Available);
                    Expect(Reserved(hub)==0,"Disconnect restored an expired debit");
                    return new {BeforeBytes=before,AfterExpiryBytes=after,AfterDisconnectBytes=Reserved(hub),probe.Completed,probe.MaxGapMs};
                });
                Test("Every capture terminal path releases its own reservation",()=>{
                    hub.Clear();
                    using var surface=new SurfaceProcess(dotnet,client20,root+"/capture-terminal-surface",host);
                    PumpUntil(()=>hub.Surface.Available);
                    var collection=(ScreenshotCollection)typeof(HostEngine).GetField("collection",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(hub)!;
                    long sequence=1_000_000;
                    (ScreenshotEntry Entry,Packet[] Packets) Begin(){
                        var entry=collection.Reserve(DeviceSlots.Surface);
                        var image=Picture(12);
                        var packets=CollectionWire.Image(image.Png,entry with{Width=image.Width,Height=image.Height},collection.State.CollectionId).ToArray();
                        hub.Receive(hub.Surface,packets[0] with{Sequence=++sequence});
                        Expect(hub.Surface.CaptureReservations.Contains(entry.Id)&&Reserved(hub)>0,"Capture did not reserve bytes");
                        return (entry,packets);
                    }
                    void Released(string id)=>Expect(Reserved(hub)==0&&!hub.Surface.Captures.ContainsKey(id)&&!hub.Surface.CaptureReservations.Contains(id),"Terminal path leaked capture state");
                    var failed=Begin();
                    hub.Receive(hub.Surface,new(){Kind="collection-fail",Id=failed.Entry.Id,Sequence=++sequence,Text="controlled client failure"});
                    Released(failed.Entry.Id);
                    var invalid=Begin();
                    hub.Receive(hub.Surface,invalid.Packets[^1] with{Sequence=++sequence});
                    Released(invalid.Entry.Id);
                    var cleared=Begin();hub.Clear();Released(cleared.Entry.Id);
                    var disconnected=Begin();hub.Disconnect();Released(disconnected.Entry.Id);
                    Expect(disconnected.Entry.State=="Failed","Disconnect left the capture pending");
                    return new {Paths=new[]{"client failure","invalid transfer","clear","Host disconnect"},Bytes=Reserved(hub)};
                });
                Test("Clipboard callback blocks message pump and independent Surface heartbeat",()=>{
                    if(!hub.Started){host.Controller.Connect();PumpFor(250);}
                    using var surface=new SurfaceProcess(dotnet,client20,root+"/stall-surface",host);
                    PumpUntil(()=>hub.Surface.Available);
                    var previous=hub.Surface.Connection;
                    using var probe=new UiProbe(host.View);
                    int reads=0;
                    host.BeforeRead=()=>{if(++reads==1)Thread.Sleep(2400);};
                    host.Copy(new(Text:"delayed clipboard owner surrogate"));
                    PumpFor(3600);host.BeforeRead=null;
                    PumpUntil(()=>hub.Surface.Available,10000);
                    bool replaced=!ReferenceEquals(previous,hub.Surface.Connection);
                    Expect(reads>0&&probe.MaxGapMs>=2000,$"Injected read did not reach the UI: reads={reads}, dispatch={probe.MaxGapMs:F1} ms");
                    surface.Copy();PumpFor(300);
                    return new {InjectedReadMs=2400,probe.MaxGapMs,NewSurfaceConnection=replaced,Recovered=hub.Surface.Available};
                });
            } else {
                using var surface=hasSurface?new SurfaceProcess(dotnet,client20,root+"/surface",host):null;
                using var mac=hasMac?new Node("Client",root+"/mac",false,DeviceSlots.Mac):null;
                if(mac!=null){mac.Config.Host="127.0.0.1";mac.Config.Port=host.Config.MacPort;mac.Config.PairingCode=host.Config.MacPairingCode;mac.Controller.Connect();}
                using var phone=hasMobile?ConnectQualificationPhone(host):null;
                PumpUntil(()=>(!hasSurface||hub.Surface.Available)&&(!hasMac||hub.Mac.Available)
                    &&(!hasMobile||hub.MobileConnected)
                );
                Test("Live loopback workload and resource samples",()=>{
                    using var process=Process.GetCurrentProcess();
                    using var probe=new UiProbe(host.View);
                    using var periodic=new System.Windows.Forms.Timer{Interval=100};
                    periodic.Tick+=(_,_)=>TickHost(hub);
                    periodic.Start();
                    var watch=Stopwatch.StartNew();
                    var samples=new List<object>();
                    int rounds=0,inputEvents=0,clipboardRounds=0,batches=0,reconnects=0;
                    long nextProgress=60000;
                    void Sample(){
                        process.Refresh();
                        samples.Add(new{Milliseconds=watch.ElapsedMilliseconds,process.HandleCount,Threads=process.Threads.Count,process.PrivateMemorySize64,process.WorkingSet64,CpuMs=process.TotalProcessorTime.TotalMilliseconds,
                            Gdi=GetGuiResources(process.Handle,0),User=GetGuiResources(process.Handle,1),JournalPending=!hub.Flush().IsCompleted,
                            probe.Completed,probe.MaxGapMs,Surface=hub.Surface.Available,Mac=hub.Mac.Available,Mobile=hub.MobileConnected,ReservedBytes=Reserved(hub)});
                        if(watch.ElapsedMilliseconds>=nextProgress){
                            Console.WriteLine($"Fixture elapsed {watch.Elapsed.TotalMinutes:F1} min, rounds {rounds}, UI max {probe.MaxGapMs:F1} ms, handles {process.HandleCount}");
                            nextProgress+=60000;
                        }
                    }
                    Sample();
                    while(watch.Elapsed.TotalSeconds<seconds) {
                        rounds++;
                        foreach(var slot in new[]{DeviceSlots.Surface,DeviceSlots.Mac}.Where(s=>s==DeviceSlots.Surface?hasSurface:hasMac)){
                            var router=hub.RouterForTest!;
                            router.ReturnLocal();
                            var portal=router.Portals.First(p=>p.Target==slot);
                            var b=portal.Local.Bounds;
                            var edge=portal.Edge;
                            var delta=edge switch {Edge.Left=>new Vec(-2,0),Edge.Right=>new Vec(2,0),Edge.Top=>new Vec(0,-2),_=>new Vec(0,2)};
                            var pos=edge switch {Edge.Left=>new Vec(b.X,b.Y+b.Height/2),Edge.Right=>new Vec(b.Right-1,b.Y+b.Height/2),Edge.Top=>new Vec(b.X+b.Width/2,b.Y),_=>new Vec(b.X+b.Width/2,b.Bottom-1)};
                            PumpFor(530);
                            Expect(router.PointerMove(pos,delta)&&router.RemoteTarget==slot,"Synthetic physical portal failed "+slot);
                            router.Route(InputSource.Physical,new(){Kind="key",Code=65,Down=true});
                            router.Route(InputSource.Physical,new(){Kind="key",Code=65,Down=false});
                            for(int i=0;i<24;i++){hub.SendInput(slot,new(){Kind="move",X=.5+i/1000.0,Y=.5,Text="test"});inputEvents++;PumpFor(6);}
                            router.ReturnLocal();
                        }
                        if(phone!=null){phone.Send(new(){Kind="mobile-move",X=2,Y=-2});phone.Send(new(){Kind="mobile-wheel",Code=0,Data=120});inputEvents+=2;}
                        if(!hasSurface&&!hasMac){hub.RouterForTest!.PointerMove(new(410,300),new(10,0));inputEvents++;}
                        if(rounds%3==1){
                            string text="fixture-"+rounds;
                            host.Copy(new(Text:text));
                            PumpFor(150);
                            if(surface!=null){
                                PumpUntil(()=>surface.Ask("state").GetProperty("Text").GetString()==text);
                                var reverse=surface.Copy();PumpUntil(()=>host.Cell.Content.Text==reverse);
                            }
                            if(mac!=null){string reverse="mac-fixture-"+rounds;mac.Copy(new(Text:reverse));PumpUntil(()=>host.Cell.Content.Text==reverse);}
                            var picture=Picture(rounds%255);
                            host.Copy(new(Image:picture));
                            if(mac!=null)PumpUntil(()=>mac.Cell.Content.Image?.Fingerprint==picture.Fingerprint);
                            if(surface!=null)PumpUntil(()=>surface.Ask("state").GetProperty("Image").GetString()==picture.Fingerprint);
                            clipboardRounds++;
                        }
                        if(rounds%12==2){
                            hub.SelectForTest(DeviceSlots.Desktop);
                            hub.Shortcut(ShortcutAction.CaptureScreen);
                            PumpUntil(()=>hub.Count==1);
                            var before=host.Pastes.Count;
                            hub.Shortcut(ShortcutAction.Paste);
                            PumpUntil(()=>hub.Count==0&&!hub.Busy,10000);
                            Expect(host.Pastes.Count==before+1,"Expected one local batch paste");
                            host.Pastes.Clear();
                            batches++;
                        }
                        if(rounds%20==8){
                            if(surface!=null){surface.Ask("disconnect");PumpUntil(()=>!hub.Surface.Available);surface.Ask("connect");PumpUntil(()=>hub.Surface.Available);reconnects++;}
                            if(mac!=null){mac.Controller.Disconnect();PumpUntil(()=>!hub.Mac.Available);mac.Controller.Connect();PumpUntil(()=>hub.Mac.Available);reconnects++;}
                            hub.SessionChanged(7);PumpFor(75);hub.SessionChanged(8);PumpFor(75);
                        }
                        if(phone!=null)while(phone.Messages.TryDequeue(out _)){}
                        if(mac!=null&&mac.InputEvents.Count>2048)mac.InputEvents.Clear();
                        if(rounds%12==0)Sample();
                        PumpFor(400);
                    }
                    PumpFor(600);Sample();
                    periodic.Stop();
                    var clientState=surface?.Ask("state");
                    Expect(!hasSurface||hub.Surface.Available,"Surface unavailable after workload");
                    Expect(!hasMac||hub.Mac.Available,"Mac surrogate unavailable after workload");
                    Expect(!hasMobile||hub.MobileConnected,"Mobile surrogate unavailable after workload");
                    Expect(probe.MaxGapMs<1500,"Uninjected UI gap exceeded desktop heartbeat");
                    return new{ElapsedSeconds=watch.Elapsed.TotalSeconds,Rounds=rounds,InputStimuli=inputEvents,ClipboardRounds=clipboardRounds,Batches=batches,Reconnects=reconnects,probe.Completed,probe.MaxGapMs,SurfaceEnd=clientState,Samples=samples};
                });
            }
            }
        } catch(Exception e){failed++;results.Add(new{Name="Fixture",Passed=false,Error=e.ToString()});}
        File.WriteAllText(output,JsonSerializer.Serialize(new {Mode=mode,Runtime=RuntimeInformation.FrameworkDescription,Failed=failed,Results=results},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }
}
