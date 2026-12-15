using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunWindowContinuity(string output)
    {
        // Visible test windows are allowed only on the task-owned, inactive desktop.
        var desktop=new StringBuilder(128);
        if(!GetUserObjectInformation(GetThreadDesktop((uint)FlightRecorder.GetCurrentThreadId()),2,desktop,desktop.Capacity*2,out _)||
            !desktop.ToString().StartsWith("DeskBridgeFixture-",StringComparison.Ordinal))return 64;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        var uiErrors=new List<string>();
        Application.ThreadException+=(_,e)=>uiErrors.Add(e.Exception.ToString());
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(output);
        using var application=new ApplicationContext();
        using var dispatcher=new Control();_=dispatcher.Handle;
        int exit=1;
        dispatcher.BeginInvoke(()=>{
            try{exit=RunWindowContinuity(output,uiErrors);}
            catch(Exception e){File.WriteAllText(Path.Combine(output,"setup-error.txt"),e.ToString());}
            finally{application.ExitThread();}
        });
        Application.Run(application);
        return exit;
    }

    private static int RunWindowContinuity(string output,List<string> uiErrors)
    {
        using var host=new Node("Host",Path.Combine(output,"host"),false,recovery:true,fixtureDisplays:
            [new("lab","Synthetic desktop",new(0,0,960,900),96,96,true),
             new("lab-portrait","Synthetic portrait",new(960,0,640,900),96,96,false)]);
        using var surface=new Node("Client",Path.Combine(output,"surface"),false,fixtureDisplays:
            [new("lab-surface","Synthetic Surface",new(0,0,1280,800),96,96,true)]);
        SetUpHost(host);
        surface.Config.Host="127.0.0.1";surface.Config.Port=host.Config.Port;surface.Config.PairingCode=host.Config.PairingCode;
        host.View.Show();surface.View.Show();
        host.Controller.Connect();surface.Controller.Connect();
        var hub=host.Controller.HostForTest;
        PumpUntil(()=>hub.Surface.Available&&surface.Controller.Connected&&hub.RecoveryForTest?.Operational==true);
        var original=hub.Surface.Connection;
        var broker=hub.RecoveryForTest!;
        var results=new List<object>();int failed=0,sequence=0;
        using var mac=Pump(OpenIdentifyPeer(host.Config.MacPort,host.Config.MacPairingCode));
        using var macStop=new CancellationTokenSource();
        var macPackets=new ConcurrentQueue<Packet>();
        var macHello=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string macProfile=Guid.NewGuid().ToString("D");
        var macLoop=mac.Run(p=>{
            if(p.Kind=="hello"&&p.Code==10&&p.Text=="DB2:Mac"&&Guid.TryParse(p.Session,out _)){
                mac.TryQueue(new(){Kind="hello",Session=p.Session,Code=10,FilesVersion=1,Text="DB2:Mac",Id=macProfile,
                    Displays=[new("lab-mac","Synthetic Mac",new(0,0,800,600),96,96,true)]});
                macHello.TrySetResult(p.Session!);
            } else if(p.Kind=="identify")macPackets.Enqueue(p);
            return Task.CompletedTask;
        },macStop.Token);
        var macLease=Pump(macHello.Task);
        PumpUntil(()=>hub.Mac.Available);

        void Require(bool condition,string label){if(!condition)throw new InvalidOperationException(label);}
        void Test(string name,Action test)
        {
            try{test();results.Add(new{Name=name,Passed=true});Console.WriteLine("PASS "+name);}
            catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString()});Console.WriteLine("FAIL "+name+": "+e.Message);}
        }
        void VerifyTraffic()
        {
            Require(ReferenceEquals(hub.Surface.Connection,original)&&surface.Controller.Connected&&broker.Operational,
                $"Session unavailable before input. TLS={original?.Connected}, receiver={surface.Controller.Connected}, broker={broker.Operational}, UI errors={uiErrors.Count}.");
            string value="isolated-window-clipboard-"+(++sequence);
            host.Copy(new(Text:value));
            PumpUntil(()=>surface.Current().Text==value);
            hub.SelectForTest(DeviceSlots.Surface);
            int before=surface.InputEvents.Count;
            Require(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65,Down=true})&&
                hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65}),"Input could not be sent.");
            PumpUntil(()=>surface.InputEvents.Skip(before).Count(p=>p.Kind=="key"&&p.Code==65)==2);
            Require(ReferenceEquals(hub.Surface.Connection,original)&&surface.Controller.Connected&&broker.Operational,
                "Desktop generation or independent broker changed during a window transition.");
            Require(!surface.InputLedger.PendingRelease,"Fixture key remained down.");
            Require(uiErrors.Count==0,"Unexpected UI callback: "+uiErrors.FirstOrDefault());
        }
        void SetWindow(Form form,FormWindowState state)
        {
            nint handle=form.Handle;
            int command=state switch{FormWindowState.Minimized=>0xf020,FormWindowState.Maximized=>0xf030,_=>0xf120};
            _=SendFixtureMessage(handle,0x0112,command,0);
            PumpUntil(()=>form.WindowState==state);
            Require(handle==form.Handle&&!form.IsDisposed,"Window state unexpectedly replaced or disposed its HWND.");
        }
        void Cycle(Form form,FormWindowState state)
        { SetWindow(form,state);VerifyTraffic();SetWindow(form,FormWindowState.Normal);VerifyTraffic(); }
        PoolView OpenPool()
        {
            var opening=surface.Controller.OpenFiles();
            PumpUntil(()=>opening.IsCompleted,15000);
            opening.GetAwaiter().GetResult();
            return surface.View.OwnedForms.OfType<PoolView>().Single();
        }
        void StartUpload(PoolView pool,string name)
        {
            var sourcePath=Path.Combine(output,name);
            using(var file=File.Create(sourcePath))file.SetLength(32*1024*1024);
            typeof(PoolView).GetMethod("Upload",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
                .Invoke(pool,[new[]{sourcePath}]);
            Require(!pool.Tools.Enabled,"Fixture upload did not start.");
        }
        void CheckIdentification(Action request,bool capture=false)
        {
            var foreground=GetFixtureForegroundWindow();
            int expected=macPackets.Count+1;
            request();
            PumpUntil(()=>host.View.IdentificationOverlays.Count==2&&
                surface.View.IdentificationOverlays.Count==1&&macPackets.Count==expected);
            var hostOverlays=host.View.IdentificationOverlays;
            var receiver=surface.View.IdentificationOverlays.Single();
            Require(hostOverlays.Select(o=>o.Badge).SequenceEqual(["1","2"])&&
                hostOverlays.Select(o=>o.DisplayId).SequenceEqual(["lab","lab-portrait"]),"Host identification labels were not authoritative.");
            Require(receiver.Badge=="S"&&receiver.DisplayId=="lab-surface"&&receiver.Bounds==new Rectangle(480,330,320,140),
                "Surface label or physical bounds were derived from the wrong display.");
            foreach(var overlay in hostOverlays.Append(receiver)){
                const long required=0x08000000|0x00080000|0x20;
                Require(overlay.Visible&&!overlay.ShowInTaskbar&&(GetFixtureWindowStyle(overlay.Handle,-20).ToInt64()&required)==required,
                    "Overlay must be visible, nonactivating and mouse-transparent.");
                if(capture){
                    using var image=new Bitmap(overlay.Width,overlay.Height);
                    overlay.DrawToBitmap(image,overlay.ClientRectangle);
                    image.Save(Path.Combine(output,"identify-"+overlay.Badge+".png"));
                }
            }
            Require(GetFixtureForegroundWindow()==foreground,"Identification changed the foreground window.");
            var delivered=macPackets.Last();
            Require(delivered.Code==0&&delivered.LayoutDisplays is null&&delivered.Session==macLease,
                "Retained Mac client would not receive the original leased Identify command.");
            VerifyTraffic();
            PumpUntil(()=>hostOverlays.Count==0&&surface.View.IdentificationOverlays.Count==0,5000);
        }
        Test("Host minimize and restore",()=>Cycle(host.View,FormWindowState.Minimized));
        Test("Client minimize and restore",()=>Cycle(surface.View,FormWindowState.Minimized));
        Test("Host maximize and restore",()=>Cycle(host.View,FormWindowState.Maximized));
        Test("Client maximize and restore",()=>Cycle(surface.View,FormWindowState.Maximized));
        Test("Another window above DeskBridge",()=>{
            using var cover=new Form{Text="Disposable foreground window",TopMost=true};cover.Show();cover.BringToFront();
            VerifyTraffic();
        });
        Test("Shared Files minimize maximize restore close and reopen",()=>{
            Pump(hub.FixtureGrantSurface().ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));
            PumpUntil(()=>surface.Controller.HasFileOffer);
            Console.WriteLine("Opening the first Shared Files window");
            var pool=OpenPool();
            Cycle(pool,FormWindowState.Minimized);Cycle(pool,FormWindowState.Maximized);
            Require(ReferenceEquals(OpenPool(),pool),"Opening Shared Files created a duplicate window.");
            StartUpload(pool,"window-fixture.bin");
            SetWindow(pool,FormWindowState.Minimized);SetWindow(pool,FormWindowState.Normal);
            PumpUntil(()=>pool.Tools.Enabled);
            pool.Close();PumpUntil(()=>pool.IsDisposed);
            VerifyTraffic();
            Console.WriteLine("Reopening Shared Files after closing the transfer window");
            var reopened=OpenPool();
            var layout=(TableLayoutPanel)reopened.Controls[0];
            var list=layout.Controls.Cast<Control>().OfType<Panel>().SelectMany(p=>p.Controls.OfType<ListView>()).Single();
            PumpUntil(()=>list.Items.Cast<ListViewItem>().Any(i=>i.Text=="window-fixture.bin"));
            reopened.Close();VerifyTraffic();
        });
        Test("Closing Shared Files during an active upload keeps desktop sharing connected",()=>{
            var pool=OpenPool();
            StartUpload(pool,"window-cancel-fixture.bin");pool.Close();
            PumpUntil(()=>pool.IsDisposed);VerifyTraffic();
            var reopened=OpenPool();reopened.Close();VerifyTraffic();
        });
        Test("Repeated Client and Shared Files transitions while screenshot states arrive",()=>{
            var pool=OpenPool();
            var initial=surface.View.Bounds;
            var sample=new List<object>();
            for(int index=0;index<4;index++){
                int expected=index+1;
                host.Controller.ShortcutForTest(ShortcutAction.CaptureScreen,index%2!=0);
                SetWindow(index%2==0?surface.View:pool,FormWindowState.Minimized);
                VerifyTraffic();
                SetWindow(surface.View,FormWindowState.Maximized);
                SetWindow(pool,FormWindowState.Maximized);
                VerifyTraffic();
                SetWindow(surface.View,FormWindowState.Normal);
                SetWindow(pool,FormWindowState.Normal);
                surface.View.Bounds=new Rectangle(initial.Location,new Size(initial.Width-60-index*40,initial.Height-25));
                pool.SendToBack();surface.View.BringToFront();
                PumpUntil(()=>surface.View.CounterForTest.Captured==expected);
                VerifyTraffic();
                sample.Add(new{Transition=expected,TlsRetained=ReferenceEquals(hub.Surface.Connection,original),
                    ReceiveAgeMs=original!.ReceiveAgeMs,OriginalBroker=broker.Operational,Captures=expected,UiErrors=uiErrors.Count});
            }
            File.WriteAllText(Path.Combine(output,"transition-samples.json"),JsonSerializer.Serialize(sample,new JsonSerializerOptions{WriteIndented=true}));
            surface.View.Bounds=initial;
            pool.Close();VerifyTraffic();
        });
        Test("Windows lock notification suspends input without replacing the authenticated connection",()=>{
            hub.SelectForTest(DeviceSlots.Surface);
            Require(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=162,Down=true}),"The input hold did not queue.");
            PumpUntil(()=>surface.InputLedger.PendingRelease);
            surface.Controller.SessionChanged(7);
            PumpUntil(()=>hub.Surface.Suspended&&!surface.InputLedger.PendingRelease);
            Require(ReferenceEquals(hub.Surface.Connection,original)&&!surface.Controller.HasFileOffer&&
                !hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65,Down=true}),
                "Protected session did not revoke file access and suspend remote input.");
            surface.Controller.SessionChanged(8);
            PumpUntil(()=>hub.Surface.Available);
            VerifyTraffic();
        });
        Test("Host identifies authoritative Windows displays and sends the retained leased Mac command",()=>
            CheckIdentification(host.Controller.Identify,capture:true));
        Test("Surface requests the same Host-authoritative overlays",()=>CheckIdentification(surface.Controller.Identify));
        Test("Mac identifies connected displays by requesting the Host on its active lease",()=>
            CheckIdentification(()=>Require(mac.TryQueue(new(){Kind="identify",Session=macLease}),"Mac request did not queue.")));
        Test("Stale Mac lease and suspended Surface cannot request identification",()=>{
            int previous=macPackets.Count;
            var oldLease=Guid.NewGuid().ToString("D");
            Require(mac.TryQueue(new(){Kind="identify",Session=oldLease}),"Stale-lease fixture could not send.");
            surface.Controller.SetPaused(true);
            PumpUntil(()=>hub.Surface.Suspended);
            surface.Controller.Identify();
            PumpFor(350);
            Require(host.View.IdentificationOverlays.Count==0&&surface.View.IdentificationOverlays.Count==0&&
                macPackets.Count==previous,"An ineligible peer produced identification overlays.");
            surface.Controller.SetPaused(false);
            PumpUntil(()=>hub.Surface.Available);
        });
        Test("Explicit disconnect releases input and retires the original connection",()=>{
            surface.Controller.Disconnect();PumpUntil(()=>!hub.Surface.Available&&!surface.Controller.Connected);
            Require(!surface.InputLedger.PendingRelease,"Disconnected client retained input.");
        });
        Test("Legacy Windows peer receives the original Identify packet without a new capability",()=>{
            using var legacy=Pump(OpenIdentifyPeer(host.Config.Port,host.Config.PairingCode));
            using var stop=new CancellationTokenSource();
            var packet=new TaskCompletionSource<Packet>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reading=legacy.Run(p=>{
                if(p.Kind=="hello")legacy.TryQueue(new(){Kind="hello",Code=8,
                    Displays=[new("legacy","Synthetic legacy display",new(0,0,800,600),96,96,true)]});
                if(p.Kind=="identify")packet.TrySetResult(p);
                return Task.CompletedTask;
            },stop.Token);
            try {
                PumpUntil(()=>hub.Surface.Available);
                host.Controller.Identify();
                var frame=Pump(packet.Task);
                Require(frame.Code==0&&frame.LayoutDisplays is null,"Legacy Windows peer did not receive the original Identify command.");
            } finally {stop.Cancel();PumpUntil(()=>reading.IsCompleted);}
        });
        Test("Main Close still invokes the lifecycle owner when attached",()=>{
            int exits=0;surface.View.OwnerExit=()=>exits++;
            surface.View.Close();Require(exits==1&&!surface.View.IsDisposed,"Explicit Close did not go through the owner.");
        });
        macStop.Cancel();PumpUntil(()=>macLoop.IsCompleted);
        hub.Disconnect();
        // Layout/bitmap capture can monopolize this fixture's shared UI thread.
        // Run that matrix after the independent transport and broker checks.
        Test("Screenshot projection keeps the selected item and unrelated WinForms controls stable",()=>
            VerifyCollectionPresentation(output));
        File.WriteAllText(Path.Combine(output,"window-continuity.json"),JsonSerializer.Serialize(new{
            Passed=results.Count-failed,Failed=failed,UiErrors=uiErrors,Results=results
        },new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }

    private static async Task<PeerConnection> OpenIdentifyPeer(int port,string code)
    {
        var tcp=new TcpClient(AddressFamily.InterNetwork);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try{
            await tcp.ConnectAsync(IPAddress.Loopback,port,deadline.Token);
            return await PeerConnection.Authenticate(tcp,false,code,null,deadline.Token);
        }catch{tcp.Dispose();throw;}
    }

    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="GetUserObjectInformationW")]
    private static extern bool GetUserObjectInformation(nint handle,int index,StringBuilder name,int length,out int needed);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern nint SendFixtureMessage(nint handle,int message,nint command,nint parameter);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] private static extern nint GetFixtureWindowStyle(nint handle,int index);
    [DllImport("user32.dll",EntryPoint="GetForegroundWindow")] private static extern nint GetFixtureForegroundWindow();
}
