using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskBridge.Core;
using Microsoft.Win32.SafeHandles;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunApplicationExitTests(string report,string dotnet,string archivedSurface)
    {
        ApplicationConfiguration.Initialize();
        const string expected="6384FDE2C29DE90E1A9C80B679D4F51C36388F28A6DF1BFD5575181842FE0783";
        if(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archivedSurface)))!=expected)return 64;
        string root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!,"full-tree-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var results=new List<object>();int failed=0;
        void Test(string name,Func<object> action)
        {
            try{results.Add(new{Name=name,Passed=true,Observation=action()});Console.WriteLine("PASS "+name);}
            catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString()});Console.WriteLine("FAIL "+name+" "+e.Message);}
        }
        (string,Settings) Seed(string name)
        {
            string store=Path.Combine(root,name);Directory.CreateDirectory(store);
            using var rsa=RSA.Create(2048);
            var request=new CertificateRequest("CN=DeskBridge test exit generation",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1),DateTimeOffset.UtcNow.AddHours(1));
            string pin=PeerConnection.Fingerprint(cert);
            int[] ports=new int[3];
            for(int i=0;i<ports.Length;i++){int p;do{p=FreePort();}while(ports.Contains(p));ports[i]=p;}
            var settings=new Settings {AutoConnect=true,MobileEnabled=true,Certificate=Convert.ToBase64String(cert.Export(X509ContentType.Pfx)),
                PairingCode=Pairing.Create(pin),MacPairingCode=Pairing.Create(pin),MobilePairingCode=Pairing.Create(pin),
                Port=ports[0],MacPort=ports[1],MobilePort=ports[2]};
            File.WriteAllBytes(Path.Combine(store,"settings.dpapi"),Protection.Protect(JsonSerializer.SerializeToUtf8Bytes(settings)));
            return (store,settings);
        }

        void RunExit(ExitFixture fixture,string role,bool closeMessage)
        {
            if(closeMessage){
                var window=new nint(fixture.Wire[role=="supervisor"?RecoveryField.AppWindow:RecoveryField.AppHostWindow]);
                _=GetWindowThreadProcessId(window,out uint pid);
                Expect(pid==fixture.Identities.Single(i=>i.Role==role).Pid&&PostMessage(window,0x10,0,0),"Could not close the verified hidden fixture window");
            }else if(role=="supervisor")Expect(RecoveryChannel.TerminateOwnedHost(fixture.Parent),"Force termination request failed against exact supervisor");
            else Expect(TerminateProcess(fixture.Handles[role],1),"Force termination request failed against exact fixture worker");
        }

        foreach(var (name,role,closeMessage,fault) in new[]{("supervisor force","supervisor",false,0),
            ("supervisor force while Host frozen","supervisor",false,(int)LabHostFault.Ui),("worker force","host",false,0),
            ("supervisor force while Host has pending native I/O","supervisor",false,(int)LabHostFault.PendingIo),
            ("supervisor force while Host has a pending TLS write","supervisor",false,(int)LabHostFault.PendingTlsWrite),
            ("supervisor WM_CLOSE","supervisor",true,0),("worker WM_CLOSE","host",true,0),
            ("worker WM_CLOSE with pending native I/O","host",true,(int)LabHostFault.PendingIo),
            ("worker WM_CLOSE with a pending TLS write","host",true,(int)LabHostFault.PendingTlsWrite)})Test(name,()=>{
            var (store,settings)=Seed(name.Replace(' ','-'));
            using var first=new ExitFixture(store);
            using var surface=new SurfaceProcess(dotnet,archivedSurface,Path.Combine(store,"receiver"),settings);
            PumpUntil(()=>first.Wire[RecoveryField.LifeClient]==1);
            first.Wire[RecoveryField.LifeHold]=1;
            PumpUntil(()=>surface.Ask("state").GetProperty("Held").GetBoolean());
            if(fault!=0){
                first.Wire[RecoveryField.LifeFault]=fault;
                PumpUntil(()=>first.Wire[RecoveryField.LifeFaultEntered]!=0);
                if(fault==(int)LabHostFault.PendingIo)PumpUntil(()=>first.Wire[RecoveryField.LifeIo]==3);
                if(fault==(int)LabHostFault.PendingTlsWrite)PumpUntil(()=>first.Wire[RecoveryField.LifeIo]==4);
            }
            var clock=Stopwatch.StartNew();
            RunExit(first,role,closeMessage);
            first.WaitGone();double exitMs=clock.Elapsed.TotalMilliseconds;
            PumpUntil(()=>!surface.Ask("state").GetProperty("Held").GetBoolean());
            var old=first.Identities;
            PumpFor(350);
            Expect(first.Job.Active()==0,"Unexpected respawn in the old process tree");
            bool staleLedger=File.Exists(Path.Combine(store,"host-generation.open"));
            var waits=first.Handles.ToDictionary(kv=>kv.Key,kv=>GenerationLedger.Wait(kv.Value));
            bool releaseObservation=name=="supervisor force";
            if(releaseObservation)first.ReleaseProcessHandles();
            CheckPorts(settings);
            using var next=new ExitFixture(store);
            PumpUntil(()=>next.Wire[RecoveryField.LifeClient]==1);
            Expect(!surface.Ask("state").GetProperty("Held").GetBoolean(),"Replacement replayed old holds");
            Expect(next.Identities.All(item=>!old.Contains(item)),"Manual restart reused an old process identity");
            var restored=Settings.LoadFrom(store);
            Expect(restored.MobilePairingCode==settings.MobilePairingCode&&restored.PairingCode==settings.PairingCode,"Pairing settings changed");
            RunExit(next,"supervisor",true);next.WaitGone();CheckPorts(settings);
            return new {SignalAndEmptyJobMs=exitMs,ExactProcessWaits=waits,ReleasedOldObservationHandlesBeforeRelaunch=releaseObservation,
                PortCount=3,Ports=new[]{settings.Port,settings.MacPort,settings.MobilePort},NoRespawn=true,ManualRelaunch=true,
                ActiveReceiverReauthenticated=true,StaleLedgerReverified=staleLedger,ExactInnerJobMembership=true,Roles=old.Select(i=>i.Role).ToArray()};
        });

        Test("Full job exit during an authenticated file upload",()=>{
            var (store,settings)=Seed("active-file-upload");
            using var first=new ExitFixture(store);
            using var surface=new Node("Client",Path.Combine(store,"updated-receiver"),false);
            surface.Config.Host="127.0.0.1";surface.Config.Port=settings.Port;surface.Config.PairingCode=settings.PairingCode;
            surface.Controller.Connect();PumpUntil(()=>first.Wire[RecoveryField.LifeClient]==1);
            first.Wire[RecoveryField.LifeHold]=3;PumpUntil(()=>surface.Controller.HasFileOffer);
            using var remote=Pump(surface.Controller.FixtureFileClient());
            Pump(remote.Call(new("mkdir",Name:"retained"),null,default));
            long file=Pump(remote.Call(new("begin",Name:"interrupted",Size:1024*1024),null,default)).Reply.Id;
            Pump(remote.Call(new("write",Id:file),new byte[PoolStore.Chunk],default));
            int port=remote.RemotePort;RunExit(first,"supervisor",false);first.WaitGone();CheckPorts(settings);
            using(var probe=new TcpListener(IPAddress.Loopback,port){ExclusiveAddressUse=true}){probe.Start();probe.Stop();}
            surface.Controller.Disconnect();using var vault=new PoolStore(Path.Combine(store,"shared-files-v1"));
            var key=Guid.NewGuid();var info=vault.Execute(key,new("status"),null,true,default).Reply;
            var items=vault.Execute(key,new("list"),null,true,default).Reply.Items!;
            Expect(info.Reserved==0&&items.Length==1&&items[0].Name=="retained","Incorrect recovery of partial upload.");
            return new{AllRoleHandlesSignaled=true,DataPortReleased=true,PartialReclaimed=true,CompletedPreserved=true};
        });
        Test("Verified Host force during a cross-process USER send",()=>{
            var (store,settings)=Seed("private-USER-send");
            using var first=new ExitFixture(store);
            using var surface=new SurfaceProcess(dotnet,archivedSurface,Path.Combine(store,"receiver"),settings);
            PumpUntil(()=>first.Wire[RecoveryField.LifeClient]==1);
            first.Wire[RecoveryField.LifeHold]=1;
            PumpUntil(()=>surface.Ask("state").GetProperty("Held").GetBoolean());
            using var entered=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            var ready=new TaskCompletionSource<nint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread=new Thread(()=>new ReviewWindow(entered,release).Run(ready)){IsBackground=true};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();
            nint window=ready.Task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            try {
                File.WriteAllLines(Path.Combine(store,"fixture-window.txt"),[window.ToInt64().ToString(),Environment.ProcessId.ToString()]);
                first.Wire[RecoveryField.LifeFault]=(long)LabHostFault.PrivateUserSend;
                PumpUntil(()=>entered.IsSet);
                var handle=first.Handles["host"];
                var before=GenerationLedger.Wait(handle);
                var watch=Stopwatch.StartNew();
                bool accepted=TerminateProcess(handle,1);
                int error=Marshal.GetLastWin32Error();
                uint immediate=GenerationLedger.Wait(handle);
                bool queried=GetExitCodeProcess(handle,out uint code);
                uint secondWait=GenerationLedger.Wait(handle);
                Expect(before==258&&accepted,"Native force request failed or worker had already exited: "+error);
                first.WaitGone();
                var elapsed=watch.Elapsed.TotalMilliseconds;
                var waits=first.Handles.ToDictionary(p=>p.Key,p=>GenerationLedger.Wait(p.Value));
                PumpUntil(()=>!surface.Ask("state").GetProperty("Held").GetBoolean());
                CheckPorts(settings);
                using var next=new ExitFixture(store);
                PumpUntil(()=>next.Wire[RecoveryField.LifeClient]==1);
                RunExit(next,"supervisor",true);next.WaitGone();
                return new{Before=before,Accepted=accepted,Immediate=immediate,ExitCodeQuerySucceeded=queried,
                    ExitCodeAtQuery=code,SecondWait=secondWait,Waits=waits,TreeExitMs=elapsed,
                    EmptyJob=first.Job.Active()==0,PortRebind=true,ManualReauthentication=true,ReleasedModifier=true};
            }finally{release.Set();PostMessage(window,ReviewMessage+1,0,0);thread.Join(3000);}
        });
        Test("Matched remote pointer and wheel traffic with recorder disabled and enabled",()=>{
            var measurements=new List<object>();
            int? firstCount=null;
            foreach(bool enabled in new[]{false,true}){
                var (store,settings)=Seed(enabled?"traffic-on":"traffic-off");
                File.WriteAllText(Path.Combine(store,"flight-options.json"),JsonSerializer.Serialize(new FlightOptions(enabled)));
                using var fixture=new ExitFixture(store);
                using var surface=new SurfaceProcess(dotnet,archivedSurface,Path.Combine(store,"receiver"),settings);
                PumpUntil(()=>fixture.Wire[RecoveryField.LifeClient]==1);PumpFor(650);
                using var proc=Process.GetProcessById(fixture.Identities.Single(i=>i.Role=="host").Pid);
                int startCount=surface.Ask("state").GetProperty("Received").GetInt32();
                var cpu=proc.TotalProcessorTime;var clock=Stopwatch.StartNew();
                fixture.Wire[RecoveryField.TestTraffic]=1;
                PumpUntil(()=>fixture.Wire[RecoveryField.TestTrafficDone]==1,22000);PumpFor(200);
                int received=surface.Ask("state").GetProperty("Received").GetInt32()-startCount;
                double cpuMs=(proc.TotalProcessorTime-cpu).TotalMilliseconds;
                Expect(received>=155&&(!firstCount.HasValue||Math.Abs(received-firstCount.Value)<=2),"Remote input delivery differs or missing: "+received);
                firstCount??=received;
                string dir=Path.Combine(store,"flight-v1");long bytes=Directory.Exists(dir)?Directory.GetFiles(dir,"*.jsonl").Sum(f=>new FileInfo(f).Length):0;
                int peakProbeMs=0;
                if(enabled){
                    string ReadShared(string name){
                        using var read=new StreamReader(new FileStream(Path.Combine(dir,name),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete));
                        return read.ReadToEnd();
                    }
                    var samples=ReadShared("supervisor.jsonl").Split('\n').Where(l=>l.EndsWith('}')).Select(l=>JsonSerializer.Deserialize<JsonElement>(l)).Where(e=>e.GetProperty("Name").GetString()=="Probe").ToArray();
                    peakProbeMs=samples.Max(e=>e.GetProperty("C").GetInt32());
                    var hostLog=ReadShared("host.jsonl");
                    Expect(hostLog.Contains("\"Name\":\"Input\"")&&hostLog.Contains("\"Name\":\"QueueAge\"")&&bytes<160000,"Production timer missing or logging excessive");
                }else Expect(bytes==0,"Disabled recorder produced output");
                measurements.Add(new{Enabled=enabled,Generated=160,Received=received,WallMs=clock.ElapsedMilliseconds,HostCpuMs=cpuMs,LogBytes=bytes,MaxProbeMs=peakProbeMs});
                RunExit(fixture,"supervisor",true);fixture.WaitGone();
            }
            return measurements;
        });
        Test("Actual supervisor observes stalled Host pump and collects metadata before stop",()=>{
            var (store,settings)=Seed("flight-stall");
            File.WriteAllText(Path.Combine(store,"flight-options.json"),"{\"HangSeconds\":5}");
            using var fixture=new ExitFixture(store);
            string log=Path.Combine(store,"flight-v1","supervisor.jsonl");
            JsonElement[] Records(){
                if(!File.Exists(log))return [];
                using var input=new StreamReader(new FileStream(log,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete));
                var rows=new List<JsonElement>();
                while(input.ReadLine() is {} line){try{rows.Add(JsonSerializer.Deserialize<JsonElement>(line));}catch(JsonException){}}
                return rows.ToArray();
            }
            bool Has(string name,int? b=null)=>Records().Any(e=>e.GetProperty("Name").GetString()==name&&(b==null||e.GetProperty("B").GetInt32()==b));
            PumpUntil(()=>Has("Probe"),6000);
            fixture.Wire[RecoveryField.LifeFault]=(int)LabHostFault.Ui;
            PumpUntil(()=>fixture.Wire[RecoveryField.LifeFaultEntered]!=0);
            PumpUntil(()=>Has("Capture",2),19000);
            var rows=Records();
            Expect(Has("Health",3)&&Has("WaitState")&&Has("WaitChain"),"Missing sustained stall or thread metadata");
            var completed=rows.Single(e=>e.GetProperty("Name").GetString()=="Capture"&&e.GetProperty("B").GetInt32()==2);
            Expect(completed.GetProperty("C").GetInt32()==0&&GenerationLedger.Wait(fixture.Handles["host"])==258,"Metadata failed or Host exited automatically");
            Expect(!Directory.Exists(Path.Combine(store,"flight-v1","sensitive")),"Sensitive file created");
            var kept=Path.Combine(store,"flight-v1","last-incident");Expect(File.Exists(Path.Combine(kept,"threads.json"))&&File.Exists(Path.Combine(kept,"host.jsonl"))&&File.Exists(Path.Combine(kept,"supervisor.jsonl")),"Incident history missing");
            RunExit(fixture,"supervisor",true);fixture.WaitGone();CheckPorts(settings);
            rows=Records();Expect(Has("ForceRequest")&&Has("ForceResult",1)&&Has("HandleWait",0)&&Has("Job",0),"Missing distinct shutdown evidence");
            return new{DetectionMs=rows.First(e=>e.GetProperty("Name").GetString()=="Health"&&e.GetProperty("B").GetInt32()==3).GetProperty("C").GetInt64(),
                WaitStates=rows.Count(e=>e.GetProperty("Name").GetString()=="WaitState"),WaitChain=rows.First(e=>e.GetProperty("Name").GetString()=="WaitChain"),
                RoutineOnly=true,HostAliveAfterCapture=true,ExitVerified=true};
        });
        Test("Manual Retry waits for the genuine owner then starts one fresh Host",()=>{
            var (store,settings)=Seed("retry-after-fence");
            using var first=new ExitFixture(store);
            using var next=new HostLifecycle(store,true,true);
            next.Start();
            PumpUntil(()=>{next.Tick();return next.Phase==HostPhase.Blocked;});
            Expect(next.Pid==0&&next.LaunchCount==0&&first.Job.Active()==4,"Retry ignored a surviving owner");
            RunExit(first,"supervisor",true);first.WaitGone();
            next.Stop(true);
            PumpUntil(()=>{next.Tick();return next.Phase==HostPhase.Ready;});
            Expect(next.LaunchCount==1,"Retry did not start exactly one generation");
            next.RequestApplicationExit();
            PumpUntil(()=>{next.Tick();return next.CloseRequested;});
            Expect(next.LastExit is {NativeWait:0}&&!File.Exists(Path.Combine(store,"host-generation.open")),"Retry exit incomplete");
            CheckPorts(settings);
            return new{BlockedWhileLive=true,ManualRetryReady=true,VerifiedExit=true};
        });
        Test("Exit during admission cancels or retires a racing launch",()=>{
            var (store,settings)=Seed("cancel-launch");
            using var manager=new HostLifecycle(store,true,true);
            manager.Start();manager.RequestApplicationExit();
            PumpUntil(()=>{manager.Tick();return manager.CloseRequested;});
            Expect(manager.Pid==0&&!File.Exists(Path.Combine(store,"host-generation.open")),"Cancelled launch left a generation");
            CheckPorts(settings);
            return new{manager.LaunchCount,manager.CloseRequested};
        });
        Test("Blocked supervisor exits independently and preserves the fence",()=>{
            var (store,_)=Seed("blocked-supervisor");
            string fence=Path.Combine(store,"host-generation.open");
            GenerationLedger.Claim(fence); // this observer is a real, still-live recorded owner
            byte[] before=File.ReadAllBytes(fence);
            using var wire=new RecoveryChannel();
            using var job=new HostJob();
            using var supervisor=wire.Launch("--exit-test-supervisor",true,job.Assign,store);
            PumpUntil(()=>(HostPhase)wire[RecoveryField.AppPhase]==HostPhase.Blocked);
            Expect(job.Active()==1&&wire[RecoveryField.LifeReady]==0,"Blocked supervisor launched a child");
            var window=new nint(wire[RecoveryField.AppWindow]);
            _=GetWindowThreadProcessId(window,out uint pid);
            Expect(pid==supervisor.Id&&PostMessage(window,0x10,0,0),"Blocked supervisor close request failed");
            PumpUntil(()=>RecoveryChannel.Exited(supervisor)&&job.Active()==0);
            Expect(before.SequenceEqual(File.ReadAllBytes(fence)),"Exiting Recovery changed the previous owner's fence");
            return new{Blocked=true,NoChild=true,SupervisorExitVerified=true,PriorFenceUnchanged=true};
        });
        Test("Live owner and retained generation cannot be overwritten",()=>{
            var (store,settings)=Seed("active-fence");using var first=new ExitFixture(store);
            bool refused=false;
            try{GenerationLedger.Claim(Path.Combine(store,"host-generation.open"));}
            catch(IOException e){refused=e.Message.Contains("not signaled");}
            Expect(refused&&first.Job.Active()==4,"Fence accepted a live generation");
            RunExit(first,"supervisor",true);first.WaitGone();CheckPorts(settings);
            return new{LiveGenerationBlocked=true,OldJobEmpty=true};
        });

        File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=results.Count-failed,Failed=failed,
            TaskManagerUi=false,NativeHooks=false,NativeProcesses=true,ActualWindows20Receiver=true,Results=results},
            new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }

    private sealed class ExitFixture:IDisposable
    {
        internal readonly HostJob Job=new();
        internal readonly RecoveryChannel Wire=new();
        internal readonly Process Parent;
        internal readonly OwnedProcess[] Identities;
        internal readonly Dictionary<string,SafeProcessHandle> Handles=[];
        internal ExitFixture(string store)
        {
            try{
                Parent=Wire.Launch("--exit-test-supervisor",true,Job.Assign,store);
                PumpUntil(()=>Wire[RecoveryField.LifeReady]!=0&&Wire[RecoveryField.AppInnerMembership]!=0||RecoveryChannel.Exited(Parent),12000);
                Expect(!RecoveryChannel.Exited(Parent),"Supervisor exited before startup, phase "+(HostPhase)Wire[RecoveryField.AppPhase]);
                Expect(Wire[RecoveryField.AppInnerMembership]==1,"Supervisor did not verify its exact three-member inner job");
                Identities=GenerationLedger.Read(Path.Combine(store,"host-generation.open"));
                Expect(Identities.Select(i=>i.Role).SequenceEqual(new[]{"supervisor","host","coordinator","broker"}),"Unexpected process hierarchy in the test generation");
                foreach(var id in Identities){
                    var handle=GenerationLedger.OpenExact(id)??throw new InvalidOperationException("Process identity disappeared before snapshot");
                    Handles.Add(id.Role,handle);
                    Expect(Job.Contains(handle),"Process escaped the outer observer job");
                }
                // Only the disposable worker needs terminate access in this
                // harness. Pin and verify the exact identity before any exit.
                var host=Identities.Single(i=>i.Role=="host");
                var termination=OpenProcess(0x00101001,false,host.Pid);
                if(termination.IsInvalid)throw new System.ComponentModel.Win32Exception();
                if(!GetProcessTimes(termination,out long created,out _,out _,out _)||created!=host.Created||!Job.Contains(termination)){
                    termination.Dispose();throw new IOException("Could not verify the lab worker's termination handle");
                }
                Handles["host"].Dispose();Handles["host"]=termination;
            }catch{Dispose();throw;}
        }
        internal void WaitGone()=>PumpUntil(()=>RecoveryChannel.Exited(Parent)&&Job.Active()==0&&Handles.Values.All(h=>GenerationLedger.Wait(h)==0),9000);
        internal void ReleaseProcessHandles()
        {
            foreach(var h in Handles.Values)h.Dispose();
            Handles.Clear();Parent?.Dispose();
        }
        public void Dispose()
        {
            Job.Dispose();
            ReleaseProcessHandles();Wire.Dispose();
        }
    }

    private static void CheckPorts(Settings settings)
    {
        foreach(int port in new[]{settings.Port,settings.MacPort,settings.MobilePort})
        {
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){ExclusiveAddressUse=true};
            socket.Bind(new IPEndPoint(IPAddress.Loopback,port));socket.Listen(1);
        }
    }

    [DllImport("kernel32.dll",SetLastError=true)] private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetProcessTimes(SafeProcessHandle handle,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool TerminateProcess(SafeProcessHandle process,uint exitCode);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint exitCode);
    [DllImport("user32.dll",EntryPoint="PostMessageW",SetLastError=true)] private static extern bool PostMessage(nint window,uint message,nint w,nint l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint processId);
}
