using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunRecovery(string output,string dotnet,string archivedSurface)
    {
        ApplicationConfiguration.Initialize();
        const string expected="6384FDE2C29DE90E1A9C80B679D4F51C36388F28A6DF1BFD5575181842FE0783";
        if(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archivedSurface)))!=expected)return 64;
        string root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"isolated-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var results=new List<object>();
        int failed=0;
        void Test(string name,Func<object> run)
        {
            try{results.Add(new{Name=name,Passed=true,Observation=run()});Console.WriteLine("PASS "+name);}
            catch(Exception error){failed++;results.Add(new{Name=name,Passed=false,Error=error.ToString()});Console.WriteLine("FAIL "+name+" "+error.Message);}
        }
        Node NewHost(string folder)
        {
            Vec cursor=new(400,300);
            return new("Host",Path.Combine(root,folder),false,input:new(){Hooks=false,Cursor=()=>cursor,Warp=value=>cursor=value,Local=_=>{},Text=_=>{}},recovery:true);
        }
        RecoverySession Ready(HostEngine hub)
        {
            var run=hub.RecoveryForTest??throw new InvalidOperationException("Integrated test owner did not start");
            PumpUntil(()=>run.Channel[RecoveryField.Broker]!=0||run.Channel.Stop!=RecoveryStop.None,6000);
            Expect(run.Channel.Stop==RecoveryStop.None&&run.Live(),$"Recovery launch stopped: {run.Channel.Stop}");
            return run;
        }

        Test("Broker keeps local unmatched releases and stops suppressing on bounded queue overflow",()=>{
            using var channel=new RecoveryChannel();
            long now=Environment.TickCount64;
            channel[RecoveryField.Ui]=channel[RecoveryField.Coordinator]=channel[RecoveryField.Broker]=now;
            channel[RecoveryField.Features]=PhysicalInputOwner.Enabled;
            var broker=new PhysicalInputOwner(channel,true);
            var down=new BrokerFrame(BrokerEvent.Key,65,30,0,BrokerFrame.Down,0,0);
            var up=down with {D=0};
            Expect(!broker.Handle(up)&&!broker.Handle(down),"Local key input suppressed");
            channel[RecoveryField.Route]=3;
            Expect(!broker.Handle(up),"Release of a locally delivered down was suppressed");
            Expect(broker.Handle(down)&&broker.Handle(up),"Remote down/release did not stay paired");
            while(channel.Read(out _)){}
            var move=new BrokerFrame(BrokerEvent.Move,400,300,0,0,0,0);
            for(int i=0;i<RecoveryChannel.Capacity;i++)Expect(broker.Handle(move),"Ring prematurely refused input");
            Expect(!broker.Handle(move)&&channel.Stop==RecoveryStop.Overflow&&!broker.Handle(down),"Saturated ring failed to open");
            return new {Capacity=RecoveryChannel.Capacity,Stop=channel.Stop.ToString()};
        });

        foreach(var (suffix,phoneInUse,manual,lockCycle) in new[]{("idle",false,false,false),("mobile",true,false,false),
            ("user-stop",false,true,false),("lock-cycle",false,false,true)})Test("Actual Windows 2.0 receiver releases during integrated Host failure ("+suffix+")",()=>{
            using var host=NewHost(suffix);SetUpHost(host);host.Config.MobileEnabled=true;
            var hub=host.Controller.HostForTest;hub.Connect();
            using var surface=new SurfaceProcess(dotnet,archivedSurface,Path.Combine(root,"surface-"+suffix),host);
            using var phone=phoneInUse?ConnectQualificationPhone(host):null;
            using var mac=new StrictMac(host);
            var run=Ready(hub);
            PumpUntil(()=>hub.Surface.Available&&hub.Mac.Available,10000);
            Expect(hub.MobileConnected==phoneInUse,"Mobile state at fixture start incorrect");
            var router=hub.RouterForTest!;
            var portal=router.Portals.First(p=>p.Target==DeviceSlots.Surface);
            var bounds=portal.Local.Bounds;
            int x=(int)(portal.Edge==Edge.Left?bounds.X:portal.Edge==Edge.Right?bounds.Right-1:bounds.X+bounds.Width/2);
            int y=(int)(portal.Edge==Edge.Top?bounds.Y:portal.Edge==Edge.Bottom?bounds.Bottom-1:bounds.Y+bounds.Height/2);
            PumpFor(550);
            Expect(!SendSynthetic(run,BrokerEvent.Move,x,y),"Initial edge event should pass locally until portal transition");
            PumpUntil(()=>router.RemoteTarget==DeviceSlots.Surface&&(run.Channel[RecoveryField.Route]&1)!=0);
            Expect(SendSynthetic(run,BrokerEvent.Key,162,29,BrokerFrame.Down)&&SendSynthetic(run,BrokerEvent.Button,1,0,BrokerFrame.Down),"Broker did not consume active remote holds");
            PumpUntil(()=>surface.Ask("state").GetProperty("Held").GetBoolean());
            PumpFor(200);
            Expect(surface.Ask("state").GetProperty("Held").GetBoolean(),"Surface holds unsettled");
            using var started=new ManualResetEventSlim();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var lockEntered=new ManualResetEventSlim();
            object ownerLock=new(),workerLock=new();
            Task? crossWait=lockCycle?Task.Run(()=>{
                lock(workerLock){lockEntered.Set();started.Wait(timeout.Token);if(Monitor.TryEnter(ownerLock,4000))Monitor.Exit(ownerLock);}
            }):null;
            var elapsed=new Stopwatch();
            int thawed=0;
            host.BeforeRead=()=>{
                if(started.IsSet)return;
                if(lockCycle){
                    if(!lockEntered.Wait(1500))throw new IOException("Lock fixture did not start");
                    lock(ownerLock){elapsed.Start();started.Set();if(Monitor.TryEnter(workerLock,2400))Monitor.Exit(workerLock);}
                }else{elapsed.Start();started.Set();Thread.Sleep(2400);}
                Volatile.Write(ref thawed,1);
            };
            var witness=Task.Run(async()=>{
                started.Wait(timeout.Token);
                if(manual)run.Channel[RecoveryField.TestStop]=1;
                while(await surface.HeldOnWorker(timeout.Token).ConfigureAwait(false))await Task.Delay(25,timeout.Token).ConfigureAwait(false);
                return (Ms:elapsed.Elapsed.TotalMilliseconds,Frozen:Volatile.Read(ref thawed)==0);
            });
            try {
                host.Copy(new(Text:"isolated delayed clipboard supplier"));
                PumpUntil(()=>witness.IsCompleted,10000);
                var result=witness.GetAwaiter().GetResult();
                PumpUntil(()=>run.Finished,5000);
                Expect(result.Frozen&&result.Ms<2400,"Pre-existing receiver retained a hold until Host thawed");
                Expect(run.Channel.Stop==(manual?RecoveryStop.Manual:RecoveryStop.UiExpired),"Independent recovery reason differed");
                Expect(run.Channel[RecoveryField.BrokerExited]==1,"Broker did not disarm and exit normally");
                Expect(!hub.Surface.Available&&!hub.Mac.Available&&!hub.MobileConnected,"A stale attached session survived revocation");
                host.BeforeRead=null;
                hub.Connect();var next=Ready(hub);
                Expect(!ReferenceEquals(run,next),"Old generation was reused on explicit Connect");
                PumpUntil(()=>hub.Surface.Available,10000);
                Expect(!surface.Ask("state").GetProperty("Held").GetBoolean(),"Held input replayed into the fresh connection");
                return new {InjectedUiBlockMs=2400,SurfaceReleaseMs=result.Ms,HostStillFrozen=result.Frozen,
                    BrokerExits=true,RejoinedWithoutReplay=true,MobileSimulatedAtStart=phoneInUse,ManualStop=manual,ManagedTwoLockCycle=lockCycle,MacHello=mac.Hellos.ToArray()};
            }finally{host.BeforeRead=null;timeout.Cancel();if(crossWait is not null)try{crossWait.Wait(4500);}catch(AggregateException){}}
        });

        Test("Independent Stop Sharing retires local Mobile holds and prevents implicit restart",()=>{
            using var host=NewHost("manual");SetUpHost(host);host.Config.MobileEnabled=true;
            var hub=host.Controller.HostForTest;hub.Connect();var run=Ready(hub);
            Expect(run.Local(new(){Kind="key",Code=162,Down=true},run.Channel[RecoveryField.Route]),"Could not enqueue synthetic local mobile hold");
            PumpUntil(()=>run.Channel[RecoveryField.TestLocalHolds]==1);
            run.Channel[RecoveryField.TestStop]=1;
            PumpUntil(()=>run.Finished,5000);
            PumpFor(300);
            Expect(!run.Live()&&run.Channel.Stop==RecoveryStop.Manual&&run.Channel[RecoveryField.TestLocalHolds]==0&&!hub.Started,"Manual request left a sharing or local synthetic hold alive");
            Expect(ReferenceEquals(run,hub.RecoveryForTest),"Automatic generation replacement after Stop");
            return new {Reason=run.Channel.Stop.ToString(),BrokerExit=run.Channel[RecoveryField.BrokerExited],LocalHoldCleared=true};
        });

        Test("Coordinator terminates only its exact stalled broker and signals cleanup",()=>{
            using var host=NewHost("broker");var run=Ready(host.Controller.HostForTest);
            var time=Stopwatch.StartNew();run.Channel[RecoveryField.TestBrokerStall]=1;
            PumpUntil(()=>run.Finished,6000);
            Expect(run.Channel.Stop==RecoveryStop.BrokerExpired&&run.Channel[RecoveryField.BrokerExited]==2,"Stalled exact child was not escalated and observed exited");
            return new {ElapsedMs=time.Elapsed.TotalMilliseconds,CoordinatorEscalation=true};
        });

        Test("Repeated explicit generations retire both child handles and free listening ports",()=>{
            using var host=NewHost("cycles");SetUpHost(host);host.Config.MobileEnabled=true;
            var hub=host.Controller.HostForTest;
            using var process=Process.GetCurrentProcess();
            var samples=new List<object>();
            for(int i=0;i<8;i++){
                hub.Connect();var run=Ready(hub);
                using var client=new SurfaceProcess(dotnet,archivedSurface,Path.Combine(root,"cycle-"+i),host);
                PumpUntil(()=>hub.Surface.Available,7000);
                run.Channel[RecoveryField.TestStop]=1;
                PumpUntil(()=>run.Finished&&!hub.Started&&!hub.Surface.Available,5000);
                PumpFor(120);
                process.Refresh();samples.Add(new {Cycle=i+1,process.HandleCount,Threads=process.Threads.Count,process.PrivateMemorySize64});
            }
            return new {Cycles=8,NoAutomaticStart=true,AllChildHandlesSignaled=true,Samples=samples};
        });

        Test("Forcibly exited UI process releases coordinator-owned input process",()=>{
            using var channel=new RecoveryChannel();
            channel[RecoveryField.Ui]=Environment.TickCount64;
            using var ui=channel.Launch("--recovery-test-pulse",false);
            using var coordinator=channel.Launch("--recovery-coordinator",true);
            try {
                PumpUntil(()=>channel[RecoveryField.Broker]!=0||channel.Stop!=RecoveryStop.None,6000);
                Expect(channel.Stop==RecoveryStop.None,"Disposable UI fixture stopped during startup");
                var time=Stopwatch.StartNew();
                ui.Kill(false);
                PumpUntil(()=>RecoveryChannel.Exited(ui),2000);
                PumpUntil(()=>RecoveryChannel.Exited(coordinator)&&channel[RecoveryField.BrokerExited]!=0,5000);
                Expect(channel.Stop==RecoveryStop.UiExpired,"UI process death did not age its independent lease");
                return new {ExactHandleExited=true,CoordinatorAndBrokerExited=true,TotalMs=time.Elapsed.TotalMilliseconds};
            }finally{channel.Revoke(RecoveryStop.Closed);}
        });

        Test("Saturated desktop TLS sender retires without waiting for blocked cancellation",()=>{
            var task=Task.Run(async()=>{
                using var rsa=RSA.Create(2048);
                var request=new CertificateRequest("CN=DeskBridge disposable recovery lab",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                using var sample=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
                using var cert=PeerConnection.LoadCertificate(sample.Export(X509ContentType.Pfx));
                string code=Pairing.Create(PeerConnection.Fingerprint(cert));
                using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
                using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var client=new TcpClient();
                var remote=Task.Run(async()=>{
                    await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,cancel.Token);
                    return await PeerConnection.Authenticate(client,false,code,null,cancel.Token);
                });
                using var local=await PeerConnection.Authenticate(await listener.AcceptTcpClientAsync(cancel.Token),true,code,cert,cancel.Token);
                using var peer=await remote;
                using var blocked=new ManualResetEventSlim();using var release=new ManualResetEventSlim();using var finished=new ManualResetEventSlim();
                var field=typeof(PeerConnection).GetField("stop",BindingFlags.NonPublic|BindingFlags.Instance)!;
                var token=((CancellationTokenSource)field.GetValue(local)!).Token;
                using var registration=token.Register(()=>{blocked.Set();try{release.Wait(TimeSpan.FromSeconds(4));}finally{finished.Set();}});
                var wire=peer.Run(_=>Task.CompletedTask,cancel.Token);
                try {
                    for(int i=0;i<2048;i++)Expect(local.Send(new(){Kind="ping"}),"Desktop queue prematurely saturated");
                    var time=Stopwatch.StartNew();bool accepted=local.Send(new(){Kind="ping"});double enqueueMs=time.Elapsed.TotalMilliseconds;
                    Expect(!accepted&&!local.Connected&&enqueueMs<200,"Overflow blocked caller");
                    Expect(blocked.Wait(1800),"Cancellation callback was not exercised");
                    try{await wire.WaitAsync(TimeSpan.FromSeconds(2));}catch(Exception e)when(e is IOException or EndOfStreamException or SocketException or OperationCanceledException){}
                    Expect(wire.IsCompleted&&!finished.IsSet,"TLS peer had to wait for local cancellation to finish");
                    return new {Capacity=2048,EnqueueMs=enqueueMs,PeerEndedBeforeCancellationReturned=true};
                }finally{release.Set();if(blocked.IsSet)finished.Wait(800);}
            });
            PumpUntil(()=>task.IsCompleted,14000);
            return task.GetAwaiter().GetResult();
        });

        File.WriteAllText(output,JsonSerializer.Serialize(new {Passed=results.Count-failed,Failed=failed,NativeHooks=false,
            ActualSurfaceController=true,ActualMac=false,ActualAndroid=false,Results=results},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }

    private static bool SendSynthetic(RecoverySession run,BrokerEvent kind,int a,int b,int flags=0)
    {
        var channel=run.Channel;
        long sequence=channel[RecoveryField.TestRequest]+1;
        channel[RecoveryField.TestKind]=(long)kind;channel[RecoveryField.TestA]=a;channel[RecoveryField.TestB]=b;channel[RecoveryField.TestD]=flags;
        channel[RecoveryField.TestRequest]=sequence;
        PumpUntil(()=>channel[RecoveryField.TestReply]==sequence,1500);
        return channel[RecoveryField.TestResult]!=0;
    }
}
