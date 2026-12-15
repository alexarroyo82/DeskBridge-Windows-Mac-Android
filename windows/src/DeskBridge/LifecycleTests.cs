using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal enum LabHostFault { Ui=1, Locks, PendingIo, UnexpectedExit, SlowWorker, PendingTlsWrite, PrivateUserSend }

internal static partial class ClipboardPipelineTests
{
    internal static int RunLifecycleWorker(RecoveryChannel wire,LifecycleWorker lifecycle,string root)
    {
        var settings=Settings.LoadFrom(root);
        Vec cursor=new(400,300);
        using var host=new Node("Host",root,false,
            input:new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=_=>{},Text=_=>{}},
            recovery:true,configured:settings,lifecycle:lifecycle);
        var engine=host.Controller.HostForTest;
        wire[RecoveryField.AppHostWindow]=host.View.Handle.ToInt64();
        int generated=0;
        lifecycle.Attach(host.View,settings,()=>{
            if(wire[RecoveryField.TestTraffic]!=0&&engine.Surface.Available&&engine.RecoveryForTest is {} run&&engine.RouterForTest is {} router){
                var ch=run.Channel;var portal=router.Portals.FirstOrDefault(p=>p.Target==DeviceSlots.Surface);
                if(portal!=null&&ch[RecoveryField.TestReply]==ch[RecoveryField.TestRequest]&&generated<160){
                    var bounds=portal.Local.Bounds;
                    int x=(int)(bounds.X+bounds.Width/2),y=(int)(bounds.Y+bounds.Height/2);
                    var (dx,dy)=portal.Edge switch{Edge.Left=>(-1,0),Edge.Right=>(1,0),Edge.Top=>(0,-1),_=>(0,1)};
                    double along=(portal.Start+portal.End)/2;
                    if(generated==1||!router.Remote&&generated>2){
                        x=dx==0?(int)(along-portal.LocalMap.X+bounds.X):(int)(dx<0?bounds.X:bounds.Right-1);
                        y=dy==0?(int)(along-portal.LocalMap.Y+bounds.Y):(int)(dy<0?bounds.Y:bounds.Bottom-1);
                    }else if(generated==2){x+=dx*30;y+=dy*30;}
                    else {int sign=generated%2==0?1:-1;x+=dy*sign;y+=dx*sign;}
                    bool wheel=router.Remote&&generated%3==0;
                    ch[RecoveryField.TestKind]=(long)(wheel?BrokerEvent.Wheel:BrokerEvent.Move);
                    ch[RecoveryField.TestA]=wheel?0:x;ch[RecoveryField.TestB]=wheel?120:y;
                    ch[RecoveryField.TestRequest]++;generated++;
                }else if(generated==160&&ch[RecoveryField.TestReply]==ch[RecoveryField.TestRequest])wire[RecoveryField.TestTrafficDone]=1;
            }
            wire[RecoveryField.LifeClient]=engine.Surface.Available?1:0;
            if(wire[RecoveryField.LifeHold]==3&&engine.Surface.Available){
                wire[RecoveryField.LifeHold]=4;
                _=engine.FixtureGrantSurface();
            }
            if(wire[RecoveryField.LifeHold]==1&&engine.Surface.Available){
                engine.SelectForTest(DeviceSlots.Surface);
                engine.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=162,Down=true});
                engine.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1,Down=true});
                wire[RecoveryField.LifeHold]=2;
            }
            if(wire[RecoveryField.LifeCapture]==1){engine.Shortcut(ShortcutAction.CaptureScreen,DeviceSlots.Desktop);wire[RecoveryField.LifeCapture]=2;}
            if(wire[RecoveryField.LifeCapture]==2&&engine.Count>0)wire[RecoveryField.LifeCapture]=3;
            long command=wire[RecoveryField.LifeFault];
            if(command==0||wire[RecoveryField.LifeFaultEntered]!=0)return;
            switch((LabHostFault)command){
                case LabHostFault.PrivateUserSend:
                    wire[RecoveryField.LifeFaultEntered]=Environment.TickCount64;
                    CallReviewWindow(root);
                    break;
                case LabHostFault.Ui:
                    host.BeforeRead=()=>{wire[RecoveryField.LifeFaultEntered]=Environment.TickCount64;Thread.Sleep(Timeout.Infinite);};
                    host.Copy(new(Text:"lifecycle test clipboard supplier"));
                    break;
                case LabHostFault.Locks:
                    var left=new object();var right=new object();var barrier=new Barrier(2,_=>wire[RecoveryField.LifeFaultEntered]=Environment.TickCount64);
                    new Thread(()=>{lock(left){barrier.SignalAndWait();lock(right){}}}).Start();
                    new Thread(()=>{lock(right){barrier.SignalAndWait();lock(left){}}}).Start();
                    break;
                case LabHostFault.PendingIo:
                case LabHostFault.PendingTlsWrite:
                    StartPendingWindowsIo(wire,command==(long)LabHostFault.PendingTlsWrite);
                    wire[RecoveryField.LifeFaultEntered]=Environment.TickCount64;
                    break;
                case LabHostFault.UnexpectedExit:
                    Environment.Exit(29);
                    break;
                case LabHostFault.SlowWorker:
                    wire[RecoveryField.LifeFaultEntered]=Environment.TickCount64;
                    _=Task.Run(()=>Thread.Sleep(2500));
                    break;
            }
        });
        if(settings.AutoConnect||lifecycle.RestoreSharing)engine.Connect();
        Application.Run();return 0;
    }

    private static void StartPendingWindowsIo(RecoveryChannel wire,bool write)
    {
        // Both ends are owned by this disposable Host. Nothing connects to an
        // installed application. These operations remain pending until exit.
        string name="DeskBridge-host-lifecycle-lab-"+Guid.NewGuid().ToString("N");
        var synchronous=new Thread(()=>{
            using var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly);
            using var peer=new NamedPipeClientStream(".",name,PipeDirection.InOut);
            peer.Connect(2000);server.WaitForConnection();
            wire.SetBits(RecoveryField.LifeIo,1);
            server.ReadByte();
        });
        if(!write)synchronous.Start();
        _=Task.Run(async()=>{
            using var rsa=RSA.Create(2048);
            var request=new CertificateRequest("CN=DeskBridge lifecycle IO lab",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var made=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1),DateTimeOffset.UtcNow.AddHours(1));
            using var cert=PeerConnection.LoadCertificate(made.Export(X509ContentType.Pfx));
            string pin=PeerConnection.Fingerprint(cert);
            using var listener=new TcpListener(IPAddress.Loopback,0);
            if(write)listener.Server.ReceiveBufferSize=4096;
            listener.Start();
            using var client=new TcpClient();
            if(write)client.SendBufferSize=4096;
            await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port);
            using var accepted=await listener.AcceptTcpClientAsync();
            using var sender=new SslStream(client.GetStream(),false,(_,certificate,_,_)=>certificate is not null&&PeerConnection.Fingerprint(certificate)==pin);
            using var receiver=new SslStream(accepted.GetStream());
            await Task.WhenAll(receiver.AuthenticateAsServerAsync(cert),sender.AuthenticateAsClientAsync("DeskBridge lifecycle IO lab"));
            if(write) {
                var pending=sender.WriteAsync(new byte[1024*1024].AsMemory()).AsTask();
                await Task.Delay(250);
                if(!pending.IsCompleted)wire.SetBits(RecoveryField.LifeIo,4);
                await pending;
                return;
            }
            var read=receiver.ReadAsync(new byte[4].AsMemory()).AsTask();
            if(!read.IsCompleted)wire.SetBits(RecoveryField.LifeIo,2);
            await read;
        });
    }

    internal static int RunLifecycleTests(string report,string dotnet,string archivedSurface)
    {
        ApplicationConfiguration.Initialize();
        const string expected="6384FDE2C29DE90E1A9C80B679D4F51C36388F28A6DF1BFD5575181842FE0783";
        if(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archivedSurface)))!=expected)return 64;
        string root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!,"job-lab-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var results=new List<object>();int failed=0;
        void Test(string name,Func<object> run)
        {
            try{results.Add(new{Name=name,Passed=true,Observation=run()});Console.WriteLine("PASS "+name);}
            catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString()});Console.WriteLine("FAIL "+name+" "+e.Message);}
        }
        (string,Settings) Seed(string name)
        {
            var folder=Path.Combine(root,name);Directory.CreateDirectory(folder);
            using var rsa=RSA.Create(2048);
            var request=new CertificateRequest("CN=DeskBridge disposable lifecycle test",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1),DateTimeOffset.UtcNow.AddHours(1));
            string pin=PeerConnection.Fingerprint(cert);
            var s=new Settings {AutoConnect=true,Certificate=Convert.ToBase64String(cert.Export(X509ContentType.Pfx)),
                PairingCode=Pairing.Create(pin),MacPairingCode=Pairing.Create(pin),MobilePairingCode=Pairing.Create(pin),
                Port=FreePort(),MacPort=FreePort(),MobilePort=FreePort()};
            while(s.MacPort==s.Port)s.MacPort=FreePort();
            while(s.MobilePort==s.Port||s.MobilePort==s.MacPort)s.MobilePort=FreePort();
            File.WriteAllBytes(Path.Combine(folder,"settings.dpapi"),Protection.Protect(JsonSerializer.SerializeToUtf8Bytes(s)));
            return (folder,s);
        }
        void Wait(HostLifecycle manager,Func<bool> condition,int ms=12000)
        {
            try{PumpUntil(()=>{manager.Tick();return condition();},ms);}catch(TimeoutException e){throw new TimeoutException(manager.Phase+" · "+manager.Detail,e);}
        }
        void Ready(HostLifecycle manager,int count=1)=>Wait(manager,()=>manager.Phase==HostPhase.Ready&&manager.LaunchCount==count);
        void Stop(HostLifecycle manager){manager.Stop(false);Wait(manager,()=>manager.Phase==HostPhase.Stopped);}

        Test("Same executable Host stops cleanly and relaunches without reboot",()=>{
            var (folder,settings)=Seed("normal");
            using var manager=new HostLifecycle(folder,true,true);manager.Start();Ready(manager);
            var exits=new List<object>();
            for(int i=0;i<3;i++){
                using var surface=new SurfaceProcess(dotnet,archivedSurface,Path.Combine(folder,"surface-"+i),settings);
                Wait(manager,()=>manager.TestWire?[RecoveryField.LifeClient]==1);
                if(i==0){manager.TestWire![RecoveryField.LifeCapture]=1;Wait(manager,()=>manager.TestWire?[RecoveryField.LifeCapture]==3);}
                manager.Stop(true);Ready(manager,i+2);
                var old=manager.LastExit!;
                Expect(old.Orderly&&old.NativeWait==0&&old.ForceRequested==0&&old.Pid!=manager.Pid,"Orderly relaunch evidence did not match Host teardown");
                exits.Add(new{Old=old,StopThroughReadyMs=Environment.TickCount64-old.StopRequested});
            }
            Stop(manager);
            var restored=new ScreenshotVault(Path.Combine(folder,"collection-host")).Load();
            Expect(restored.CapturedCount==1,"Capture journal did not survive Host relaunches");
            Expect(Settings.LoadFrom(folder).PairingCode==settings.PairingCode,"Pairing changed across restart");
            return new {Restarts=3,Exits=exits,CollectionRecovered=1,PairingUnchanged=true};
        });

        Test("Freeze: independent Stop Sharing clears a held Surface before exact Host termination and reconnect",()=>{
            var (folder,settings)=Seed("freeze");
            using var manager=new HostLifecycle(folder,true,true);manager.Start();Ready(manager);
            using var surface=new SurfaceProcess(dotnet,archivedSurface,Path.Combine(folder,"surface"),settings);
            Wait(manager,()=>manager.TestWire?[RecoveryField.LifeClient]==1);
            manager.TestWire![RecoveryField.LifeHold]=1;
            Wait(manager,()=>surface.Ask("state").GetProperty("Held").GetBoolean());
            manager.TestWire![RecoveryField.LifeFault]=(long)LabHostFault.Ui;
            Wait(manager,()=>manager.TestWire?[RecoveryField.LifeFaultEntered]>0);
            long fault=manager.TestWire![RecoveryField.LifeFaultEntered];manager.StopSharing();
            Wait(manager,()=>!surface.Ask("state").GetProperty("Held").GetBoolean());
            long released=Environment.TickCount64-fault;
            Expect(manager.TestWait==258,"The Host exited before independent input release was observed");
            Wait(manager,()=>manager.Phase==HostPhase.Unresponsive);
            int pid=manager.Pid;manager.Stop(true);Ready(manager,2);
            var receipt=manager.LastExit!;
            Expect(receipt.Pid==pid&&receipt.ForceAccepted==true&&receipt.NativeWait==0,"Actual frozen Host exit not verified");
            Wait(manager,()=>manager.TestWire?[RecoveryField.LifeClient]==1);
            Expect(!surface.Ask("state").GetProperty("Held").GetBoolean(),"Stale holds reached replacement");
            long rejoined=Environment.TickCount64-receipt.StopRequested;
            Stop(manager);
            return new {ReceiverReleasedMs=released,Old=receipt,StopThroughAuthenticatedReplacementMs=rejoined,ReplacementAuthenticated=true,OldHoldReplay=false};
        });

        foreach(var fault in new[]{LabHostFault.Locks,LabHostFault.PendingIo})Test("Actual Host termination during "+fault,()=>{
            var (folder,_)=Seed(fault.ToString());
            using var manager=new HostLifecycle(folder,true,true);manager.Start();Ready(manager);
            manager.TestWire![RecoveryField.LifeFault]=(long)fault;
            Wait(manager,()=>manager.TestWire?[RecoveryField.LifeFaultEntered]>0);
            if(fault==LabHostFault.PendingIo)Wait(manager,()=>manager.TestWire?[RecoveryField.LifeIo]==3);
            Expect(manager.TestWait==258,"Fault exited before Stop");
            manager.Stop(true);Ready(manager,2);
            var receipt=manager.LastExit!;
            Expect(receipt.ForceAccepted==true&&receipt.NativeWait==0,"Process with pending work did not reach signaled termination");
            Stop(manager);
            return new {Old=receipt,RealSyncPipeAndAsyncTls=fault==LabHostFault.PendingIo,ReplacementReady=true};
        });

        Test("Unsignaled exact Host blocks every replacement until independently resolved",()=>{
            var (folder,_)=Seed("unsignaled");Process? retained=null;int count=0;
            using var manager=new HostLifecycle(folder,true,true,process=>{retained=process;count++;return true;});
            manager.Start();Ready(manager);
            manager.TestWire![RecoveryField.LifeFault]=(long)LabHostFault.Ui;
            Wait(manager,()=>manager.TestWire?[RecoveryField.LifeFaultEntered]>0);
            manager.Stop(true);Wait(manager,()=>manager.Phase==HostPhase.OsPending);
            manager.Stop(true);manager.Start();
            Expect(manager.TestWait==258&&manager.LaunchCount==1&&count==1,"Pending exact Host allowed a replacement or repeated kill");
            using(var other=new HostLifecycle(folder,true,true)){
                other.Start();Wait(other,()=>other.Phase==HostPhase.Blocked);
                Expect(other.LaunchCount==0,"Another coordinator crossed the existing generation fence");
            }
            Expect(retained is not null&&RecoveryChannel.TerminateOwnedHost(retained),"Disposable fixture cleanup failed");
            Wait(manager,()=>manager.Phase==HostPhase.Stopped);
            Expect(manager.LaunchCount==1,"Late exit automatically triggered a replacement after timeout");
            manager.Stop(true);Ready(manager,2);Stop(manager);
            return new {WaitObserved=258,TerminationRequestSimulated=true,KernelBlocked=false,NoDuplicate=true,ExplicitRetry=true};
        });

        Test("Occupied endpoint and file are checked after old exit, then explicit restart succeeds",()=>{
            var (folder,settings)=Seed("conflict");
            using var manager=new HostLifecycle(folder,true,true);manager.Start();Ready(manager);Stop(manager);
            using(var listener=new TcpListener(IPAddress.Loopback,settings.Port)){
                listener.ExclusiveAddressUse=true;listener.Start();manager.Stop(true);
                Wait(manager,()=>manager.Phase==HostPhase.Blocked);
                Expect(manager.Pid==0&&manager.LaunchCount==1&&manager.Detail.Contains("TCP"),"Port conflict launched a competing Host");
            }
            using(var settingsLock=new FileStream(Path.Combine(folder,"settings.dpapi"),FileMode.Open,FileAccess.Read,FileShare.None)){
                manager.Stop(true);Wait(manager,()=>manager.Phase==HostPhase.Blocked);
                Expect(manager.Pid==0&&manager.LaunchCount==1,"File conflict launched a competing Host");
            }
            manager.Stop(true);Ready(manager,2);Stop(manager);
            return new {PortConflictBlocked=true,FileConflictBlocked=true,RestoredAfterConflictsReleased=true};
        });

        Test("Background work leaves UI healthy and an unexpected exit allows manual restart",()=>{
            var (folder,_)=Seed("unexpected");using var manager=new HostLifecycle(folder,true,true);manager.Start();Ready(manager);
            manager.TestWire![RecoveryField.LifeFault]=(long)LabHostFault.SlowWorker;
            Wait(manager,()=>manager.TestWire?[RecoveryField.LifeFaultEntered]>0);
            long until=Environment.TickCount64+1600;
            Wait(manager,()=>{Expect(manager.Phase==HostPhase.Ready,"Normal background work was classified as unresponsive");return Environment.TickCount64>=until;});
            manager.TestWire![RecoveryField.LifeFault]=0;manager.TestWire![RecoveryField.LifeFaultEntered]=0;
            manager.TestWire![RecoveryField.LifeFault]=(long)LabHostFault.UnexpectedExit;
            Wait(manager,()=>manager.Phase==HostPhase.ExitedUnexpectedly);
            Expect(manager.LastExit?.ExitCode==29&&manager.LaunchCount==1,"Unexpected exit automatically relaunched");
            manager.Stop(true);Ready(manager,2);Stop(manager);
            return new {BackgroundWorkStayedHealthy=true,UnexpectedExitCode=29,ManualRestartSucceeded=true};
        });

        File.WriteAllText(report,JsonSerializer.Serialize(new {Passed=results.Count-failed,Failed=failed,NativeHooks=false,
            ActualHostExecutable=true,ActualArchivedSurfaceController=true,Results=results},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }
}
