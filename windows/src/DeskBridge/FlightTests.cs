using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static class FlightTests
{
    internal const int CompleteWheelAfterLease=2;

    internal static int Run(string report)
    {
        string root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!,"recorder-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var rows=new List<object>();int failed=0;
        void Check(string name,Func<object> act){
            try{rows.Add(new{Name=name,Passed=true,Observation=act()});}
            catch(Exception e){++failed;rows.Add(new{Name=name,Passed=false,Reason=e.GetType().Name,Error=e.HResult,Detail=e.Message});}
        }
        static void Require(bool value,string reason){if(!value)throw new InvalidDataException(reason);}
        static void Finish(FlightRecorder log){log.Dispose();log.Completion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();}
        string Store(string id)=>Directory.CreateDirectory(Path.Combine(root,id)).FullName;
        Check("Bounded production queue and loss reporting",()=>{
            using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
            var log=new FlightRecorder(Store("bounded"),FlightRole.Host,new(),testGate:()=>{entered.Set();release.Wait(4000);});
            if(!entered.Wait(2500)){Finish(log);throw new IOException("Writer failed to open private store");}
            var clock=Stopwatch.StartNew();for(int i=0;i<10000;i++)log.Emit(FlightId.Route,i);
            double ms=clock.Elapsed.TotalMilliseconds;release.Set();Finish(log);
            Require(log.Lost>=9744&&ms<1000,"Producer blocked or losses missing");
            Require(File.ReadLines(Path.Combine(log.Folder,"host.jsonl")).Any(l=>l.Contains("\"Name\":\"Loss\"")),"Loss record absent");
            return new{Events=10000,EnqueueMs=ms,log.Lost};
        });
        Check("Privacy schema, incomplete clipboard and transport spans, correlated completion",()=>{
            var log=FlightRecorder.Start(Store("spans"),FlightRole.Host)!;
            using var release=new ManualResetEventSlim();using var entered=new ManualResetEventSlim();
            var worker=new ClipboardSnapshotReader(_=>{entered.Set();release.Wait(6000);return null;});
            var read=worker.TryRead(1)??throw new IOException("Worker did not start");
            Require(entered.Wait(2000)&&worker.TryRead(2)==null,"Second clipboard reader entered");
            using(var transport=log.Begin(Op.TransportClose)){Thread.Sleep(3400);}
            release.Set();read.GetAwaiter().GetResult();
            Thread.Sleep(3200);Finish(log);
            var events=File.ReadLines(Path.Combine(log.Folder,"host.jsonl")).Select(l=>JsonSerializer.Deserialize<JsonElement>(l)).ToArray();
            foreach(var e in events)Require(e.EnumerateObject().All(p=>new[]{"Utc","Tick","Build","Run","Group","Pid","Created","Role","Event","Name","A","B","C","D"}.Contains(p.Name)),"Unexpected field");
            foreach(Op op in new[]{Op.ClipboardRead,Op.TransportClose}){
                long token=events.Single(e=>e.GetProperty("Name").GetString()=="OpBegin"&&e.GetProperty("A").GetInt32()==(int)op).GetProperty("B").GetInt64();
                Require(events.Any(e=>e.GetProperty("Name").GetString()=="OpEnd"&&e.GetProperty("B").GetInt64()==token&&e.GetProperty("D").GetInt64()>=3000000),"Correlated operation completion missing");
                Require(events.Any(e=>e.GetProperty("Name").GetString()=="Pending"&&e.GetProperty("A").GetInt32()==(int)op&&e.GetProperty("C").GetInt32()>0),"Pending native thread missing");
                Require(events.Any(e=>e.GetProperty("Name").GetString()=="Operation"&&e.GetProperty("A").GetInt32()==(int)op&&e.GetProperty("D").GetInt64()>=3_000_000),"Completed duration missing");
            }
            return new{Records=events.Length,PayloadFields=0};
        });
        Check("Private rolling storage with bounded file count",()=>{
            var log=new FlightRecorder(Store("rolling"),FlightRole.Supervisor,new(),4096);
            for(int i=0;i<170;i++)log.Emit(FlightId.Dispatch,i);Finish(log);
            var files=new DirectoryInfo(log.Folder).GetFiles();Require(files.Length==2&&files.All(f=>f.Length<=4096),"Rotation limit");
            FlightRecorder.EnsurePrivate(log.Folder);return new{Files=files.Length,Bytes=files.Sum(f=>f.Length)};
        });
        Check("Storage unavailable leaves caller responsive",()=>{
            string file=Path.Combine(Store("failed-store"),"not-a-directory");File.WriteAllText(file,"fixture");
            var log=new FlightRecorder(file,FlightRole.Host,new());var watch=Stopwatch.StartNew();
            for(int i=0;i<10000;i++)log.Emit(FlightId.Session);var ms=watch.Elapsed.TotalMilliseconds;
            Finish(log);Require(log.Lost>0&&ms<1000,"Storage failure blocked");
            return new{Calls=10000,EnqueueMs=ms,log.Lost};
        });
        Check("Disabled recording and bounds for sensitive alternate I/O",()=>{
            string dir=Store("off");File.WriteAllText(Path.Combine(dir,"flight-options.json"),"{\"Enabled\":false}");
            Require(FlightRecorder.Start(dir,FlightRole.Host)==null&&!Directory.Exists(Path.Combine(dir,"flight-v1")),"Disabled recorder started");
            Require(HangSnapshot.Fits(HangSnapshot.Limit-1,1)&&!HangSnapshot.Fits(HangSnapshot.Limit,1)&&!HangSnapshot.Fits(-1,1)&&!HangSnapshot.Fits(long.MaxValue,2),"Dump bound failed");
            return new{SensitiveCaptureExecuted=false};
        });
        Check("Matched enabled and disabled hot-path measurement",()=>{
            var log=new FlightRecorder(Store("bench"),FlightRole.Host,new());
            double Run(bool enabled){FlightRecorder.Current=enabled?log:null;long start=Stopwatch.GetTimestamp();
                for(int i=0;i<100000;i++){using var measure=FlightRecorder.Measure(Op.InputPump);}
                return Stopwatch.GetElapsedTime(start).TotalMilliseconds;}
            Run(false);Run(true);var on=new List<double>();var off=new List<double>();
            for(int r=0;r<9;r++){if(r%2==0){off.Add(Run(false));on.Add(Run(true));}else{on.Add(Run(true));off.Add(Run(false));}}
            FlightRecorder.Current=null;Finish(log);
            double enabled=on.Order().ElementAt(4),disabled=off.Order().ElementAt(4);
            return new{Calls=100000,MedianOnMs=enabled,MedianOffMs=disabled,IncrementalNanosecondsPerSpan=(enabled-disabled)*10};
        });
        Check("Recurring capture, independent incident retention and export whitelist",()=>{
            var dir=Store("automatic");var log=new FlightRecorder(dir,FlightRole.Host,new(),8192);
            FlightRecorder.Current=log;
            using var c=new RecoveryChannel();c[RecoveryField.BrokerPid]=101;c[RecoveryField.BrokerCreated]=102;
            var reader=new NativeTrialReader();
            for(int i=1;i<=2;i++){
                var sample=new OutputIntervals{Start=i*10000000,End=i*10000000+1500000,Ordinal=i,Sends=1,Category=LocalCategory.VerticalWheel};
                var turn=new LocalTurn{Entry=1,Started=100,Route=2};
                Require(c.TryPublishSlow(sample,turn,1),"Slot was not released");
                Require(!c.TryPublishSlow(sample,turn,1),"Unread sample overwritten");
                reader.Flush(c);c.CompleteTrialTurn(2000000);reader.Flush(c);reader.Flush(c);
            }
            log.Emit(FlightId.BrokerDecision,101,102,(long)RecoveryStop.InputExpired,1);
            Thread.Sleep(500);
            for(int i=0;i<180;i++)log.Emit(FlightId.Dispatch,i);Finish(log);
            var archive=Directory.GetFiles(log.Folder,"*.incidents*.jsonl");
            Require(archive.Length is 1 or 2&&archive.All(f=>new FileInfo(f).Length<=8192),"Incident rotation failed");
            Require(archive.SelectMany(File.ReadLines).Any(l=>l.Contains("BrokerDecision")),"Incident lost after routine rotation");
            File.WriteAllText(Path.Combine(log.Folder,"secret.txt"),"FORBIDDEN_FIXTURE");
            var fake=JsonSerializer.Serialize(new{Utc=DateTime.UtcNow,Tick=1,Run=log.RunId,Build=FlightRecorder.Build,Pid=1,Created=1,Role="Host",Event=(int)FlightId.Resource,Name="Resource",A=1,B=2,C=3,D=4,Group=0,Unknown="FORBIDDEN_FIXTURE"});
            File.AppendAllText(Path.Combine(log.Folder,"host.jsonl"),fake+"\n{broken\n");
            var bundle=DiagnosticBundle.Export(dir);
            using var z=System.IO.Compression.ZipFile.OpenRead(bundle);
            foreach(var entry in z.Entries){
                Require(entry.Name!="secret.txt","Sensitive file included");
                using var text=new StreamReader(entry.Open());Require(!text.ReadToEnd().Contains("FORBIDDEN_FIXTURE"),"Unknown field exported");
            }
            Require(DiagnosticBundle.Status(dir).Contains("InputExpired"),"Restarted diagnostics cannot find incident");
            return new{ArchiveFiles=archive.Length,ExportFiles=z.Entries.Count};
        });
        Check("Reconnecting brokers record completed and interrupted wheel turns distinctly",()=>{
            var dir=Store("reconnect");var log=FlightRecorder.Start(dir,FlightRole.Host)!;
            var identities=new List<(long Pid,long Created)>();
            try{
                foreach(bool returns in new[]{true,true,false}){
                    var run=new RecoverySession(true);
                    var c=run.Channel;
                    void Wait(Func<bool> condition,string failure){
                        long limit=Environment.TickCount64+5000;
                        while(!condition() && Environment.TickCount64<limit){run.Pulse();Thread.Sleep(2);}
                        Require(condition(),failure);
                    }
                    try{
                        Wait(()=>run.Operational,"Broker initialization failed");
                        c[RecoveryField.Route]=2;c[RecoveryField.Features]=PhysicalInputOwner.Enabled;
                        c[RecoveryField.TestTraffic]=returns?CompleteWheelAfterLease:0;
                        c[RecoveryField.TestBrokerMode]=WheelRetirementTests.PendingMode;
                        Require(c.Write(new(BrokerEvent.Wheel,0,120,0,0,2,Environment.TickCount64),true),"Submission failed");
                        Wait(()=>c[RecoveryField.TestTrafficDone]==1,"Wheel did not enter its controlled wait");
                        Wait(()=>c.Stop!=RecoveryStop.None,"Controlled wheel wait did not expire the broker lease");
                        Require(c.Stop==RecoveryStop.BrokerExpired,"Wrong broker retirement cause");
                        Wait(()=>run.Shutdown.IsCompleted,"Exact broker did not retire");
                        Require(c[RecoveryField.SignaledAt]>0 && c[RecoveryField.BrokerExited]==1,"Exact broker exit not verified");
                        Require(c[RecoveryField.BrokerExitCode]==(returns?0:PhysicalInputOwner.WheelRetirementExit),"Wrong broker exit for wheel outcome");
                        var identity=(c[RecoveryField.BrokerPid],c[RecoveryField.BrokerCreated]);
                        Require(identity.Item1>0 && identity.Item2>0 && !identities.Contains(identity),"Broker identity not distinct");
                        identities.Add(identity);
                    }finally{run.Revoke(RecoveryStop.Manual);run.Shutdown.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();run.ScheduleDispose();}
                }
            }finally{Finish(log);}
            var journal=File.ReadLines(Path.Combine(log.Folder,"host.jsonl")).Select(l=>JsonSerializer.Deserialize<JsonElement>(l)).ToArray();
            string? Name(JsonElement row)=>row.GetProperty("Name").GetString();
            long Value(JsonElement row,string key)=>row.GetProperty(key).GetInt64();
            bool Matches(JsonElement row,(long Pid,long Created) identity)=>row.GetProperty("Run").GetGuid()==log.RunId &&
                Value(row,"A")==identity.Pid && Value(row,"B")==identity.Created;
            var samples=journal.Where(j=>Name(j)=="NativeWrapper").ToArray();
            var endings=journal.Where(j=>Name(j)=="TrialServiceEnd").ToArray();
            var incomplete=journal.Where(j=>Name(j)=="TurnIncomplete").ToArray();
            Require(samples.Length==2 && endings.Length==2,"Two complete native samples and service endings required");
            for(int i=0;i<samples.Length;i++){
                var sample=samples[i];var ending=endings[i];
                Require(Matches(sample,identities[i]) && Value(sample,"C")>=RecoveryChannel.LeaseMs*1000 &&
                    Matches(ending,identities[i]) && Value(sample,"Group")==Value(ending,"Group"),"Recurring exact-broker evidence missing");
            }
            Require(incomplete.Length==1 && Matches(incomplete[0],identities[2]) && Value(incomplete[0],"C")>0,
                "Interrupted wheel must record its open turn, not a completed sample");
            return new{CompletedGenerations=samples.Length,InterruptedGenerations=incomplete.Length,
                DurationsUs=samples.Select(j=>Value(j,"C")).ToArray()};
        });
        Check("Buffered Client still rejects an authenticated peer whose heartbeat goes silent",
            ()=>ClientTransportBoundary(false).GetAwaiter().GetResult());
        Check("Stalled Client receiver retires a full queue and cancels its outstanding UI wait",
            ()=>ClientTransportBoundary(true).GetAwaiter().GetResult());
        Check("Stalled Client also enforces the independent small-packet limit",
            ()=>ClientTransportBoundary(true,true).GetAwaiter().GetResult());
        File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=rows.Count-failed,Failed=failed,Results=rows},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }

    private static async Task<object> ClientTransportBoundary(bool flood,bool small=false)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener=new TcpListener(IPAddress.Loopback,0);
        using var rsa=RSA.Create(2048);
        var request=new CertificateRequest("CN=DeskBridge transport fixture",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var generated=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
        using var cert=PeerConnection.LoadCertificate(generated.Export(X509ContentType.Pfx));
        string code=Pairing.Create(PeerConnection.Fingerprint(cert));
        listener.Start();
        async Task<PeerConnection> Accept()=>await PeerConnection.Authenticate(await listener.AcceptTcpClientAsync(stop.Token),true,code,cert,stop.Token);
        var serverTask=Accept();
        using var tcp=new TcpClient(AddressFamily.InterNetwork);
        await tcp.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,stop.Token);
        using var client=await PeerConnection.Authenticate(tcp,false,code,null,stop.Token);
        using var server=await serverTask;
        var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int callbacks=0;
        var run=client.RunClient((_,_,_)=>{Interlocked.Increment(ref callbacks);return held.Task;},stop.Token);
        Task? writing=null;
        if(flood){
            writing=server.Run(_=>Task.CompletedTask,stop.Token);
            if(small){
                for(int i=0;i<2100;i++){
                    if(!server.Send(new(){Kind="wheel",Data=120}))break;
                    if(i%100==99)await Task.Delay(5,stop.Token);
                }
            }else for(int i=0;i<80;i++)server.Send(new(){Kind="clip",Id=Guid.NewGuid().ToString(),Text=new string('x',ClipboardGate.MaxChars)});
        }
        try {
            await run.WaitAsync(TimeSpan.FromSeconds(7));
            throw new InvalidDataException("The Client accepted an unsafe transport state.");
        } catch(PeerHeartbeatTimeoutException) when(!flood&&callbacks==0&&!client.Connected&&client.ReceiveAgeMs>=1500) {
            return new{HeartbeatExpired=true,client.ReceiveAgeMs,ApplicationCallbacks=callbacks};
        } catch(IOException error) when(flood&&error.Message=="Client receive queue exceeded its safety limit"&&
            callbacks==1&&!client.Connected&&!held.Task.IsCompleted) {
            return new{QueueLimitEnforced=true,Limit=small?"packets":"bytes",ApplicationCallbacks=callbacks,DispatchWaitCancelled=true};
        } finally {
            held.TrySetResult();
            await stop.CancelAsync();
            if(writing is not null)try{await writing;}catch(IOException){}catch(OperationCanceledException){}
        }
    }
}
