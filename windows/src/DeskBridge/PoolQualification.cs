using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Runtime.InteropServices;
namespace DeskBridge;

internal static class PoolQualification
{
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool CreateHardLinkW(string link,string file,nint reserved);
    internal static int InterruptedOwner(string dir){
        if(Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")!="1"||Directory.Exists(dir))return 64;
        Directory.CreateDirectory(dir);using var store=new PoolStore(Path.Combine(dir,"pool"));
        var peer=Guid.NewGuid();
        store.Execute(peer,new("mkdir",Name:"completed"),null,true,default);
        var r=store.Execute(peer,new("begin",Size:10,Name:"partial"),null,true,default);
        store.Execute(peer,new("write",Id:r.Reply.Id),[1,2],true,default);
        File.WriteAllText(Path.Combine(dir,"ready"),"1");Thread.Sleep(20000);return 1;
    }
    internal static async Task<int> Run(string root){
        if(Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")!="1"||Directory.Exists(root))return 64;
        Directory.CreateDirectory(root);var tests=new List<string>();var pending=new List<string>();object? metrics=null;string? failed=null;
        void Check(string name,bool ok){if(!ok)throw new Exception(name);tests.Add(name);}
        async Task<bool> Denied(Func<Task> trial){try{await trial();return false;}catch(Exception e) when(e is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException or TimeoutException or System.Net.Sockets.SocketException){return true;}}
        string storage=Path.Combine(root,"private");var id=Guid.NewGuid();
        try{
            var deadline=new PoolUploadDeadline();
            const long origin=1000;
            const long timeout=PoolUploadDeadline.TimeoutMilliseconds;
            deadline.Accepted("begin",origin);
            deadline.Accepted("status",origin+timeout-1);
            Check("An idle upload expires despite status traffic",!deadline.Current(origin+timeout));
            deadline.Accepted("begin",origin);
            deadline.Accepted("write",origin+10);
            Check("An accepted write renews the upload deadline",deadline.Current(origin+timeout)&&!deadline.Current(origin+10+timeout));
            deadline.Accepted("commit",origin+11);
            Check("A completed upload releases its deadline",deadline.Current(origin+2*timeout));
            deadline.Accepted("begin",origin);
            deadline.Accepted("abort",origin+1);
            Check("An aborted upload releases its deadline",deadline.Current(origin+2*timeout));
            PoolBoundaryQualification.Run(Check);
            var localEndpoint=IPAddress.Parse("192.168.31.7");
            var otherEndpoint=IPAddress.Parse("192.168.31.8");
            var route=new PoolBoundary(localEndpoint,otherEndpoint,"adapter-A");
            var binding=new PoolBoundary.Binding(localEndpoint,"adapter-A");
            Check("Control admission matches the selected address, peer and adapter",
                PoolBoundary.EligiblePeer(binding,localEndpoint,otherEndpoint,route));
            Check("Control admission refuses a different interface or endpoint",
                !PoolBoundary.EligiblePeer(binding with {Adapter="adapter-B"},localEndpoint,otherEndpoint,route) &&
                !PoolBoundary.EligiblePeer(binding,otherEndpoint,localEndpoint,route) &&
                !PoolBoundary.EligiblePeer(binding,localEndpoint,otherEndpoint,route with {Remote=localEndpoint}));
            long observed = 2000;
            int retired = 0, lookups = 0;
            bool eligible = true;
            using (var freshness = new LanMonitor(() => { lookups++; return eligible; }, () => retired++, false, () => observed)) {
                for (int op=0; op<1000; op++) if (!freshness.Current) throw new IOException("Early expiration");
                Check("Per-operation freshness does not enumerate OS policy", lookups == 1);
                observed += LanMonitor.RefreshMs;
                freshness.Refresh();
                Check("Periodic verification renews a live authority", freshness.Current && lookups == 2);
                observed += LanMonitor.MaximumAgeMs;
                Check("A missed policy refresh expires authority at the maximum age", !freshness.Current && retired == 1);
                freshness.Refresh();
                Check("Expired authority cannot be renewed", !freshness.Current && retired == 1 && lookups == 2);
            }
            using (var change = new LanMonitor(() => eligible, () => retired++, false, () => observed)) {
                change.NetworkChanged();
                Check("Observed address change permanently retires the file authority", !change.Current && retired == 2);
            }
            using (var change = new LanMonitor(() => eligible, () => retired++, false, () => observed)) {
                eligible = false;
                change.Refresh();
                eligible = true;
                Check("A negative refresh irreversibly retires the file authority", !change.Current && retired == 3);
            }
            using (var started = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim()) {
                int n=0;
                using var stalled=new LanMonitor(() => {
                    if(Interlocked.Increment(ref n)>1){started.Set();return release.Wait(TimeSpan.FromSeconds(3));}
                    return true;
                },()=>Interlocked.Increment(ref retired),false,()=>Interlocked.Read(ref observed));
                var refresh=Task.Run(stalled.Refresh);
                try{
                    Check("Slow policy verification began independently",started.Wait(TimeSpan.FromSeconds(2)));
                    Interlocked.Add(ref observed,LanMonitor.MaximumAgeMs);
                    Check("Slow provider cannot hold file authority open",!stalled.Current);
                }finally{release.Set();await refresh;}
                Check("Late affirmative result cannot revive an expired grant",!stalled.Current && retired==4);
            }
            using (var observedAgain = new ManualResetEventSlim()) {
                int n=0;
                using var control = new LanMonitor(() => {
                    if(Interlocked.Increment(ref n)>1)observedAgain.Set();
                    return true;
                },()=>Interlocked.Increment(ref retired),false,()=>observed,retireOnNotice:false);
                control.NetworkChanged();
                Check("Unrelated address notification revalidates eligible control bindings",observedAgain.Wait(TimeSpan.FromSeconds(2)) && control.Current);
            }
            Check("Unknown interface profile is denied",!PoolBoundary.PrivateProfiles([]));
            Check("Mixed public and private profiles deny access in either order",
                !PoolBoundary.PrivateProfiles([1,0])&&!PoolBoundary.PrivateProfiles([0,1]));
            Check("Every active interface profile must be private",
                PoolBoundary.PrivateProfiles([1,1])&&!PoolBoundary.PrivateProfiles([1,2]));
            using var rsa=RSA.Create(2048);
            using var cert=new CertificateRequest("CN=DeskBridge isolated test",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2),DateTimeOffset.UtcNow.AddHours(1));
            string key=Convert.ToBase64String(cert.Export(X509ContentType.Pfx));bool allow=true;
            using(var store=new PoolStore(storage)){
                PoolCall local=(q,b,ct)=>Task.FromResult(store.Execute(id,q,b,true,ct));
                int admissionReads=0;
                bool approved=true;
                using(var connectionGrant=PoolGrant.Fixture(key,store,()=>true,()=>{Interlocked.Increment(ref admissionReads);return Volatile.Read(ref approved);})){
                    using(var testPeer=await PoolRemote.Open(IPAddress.Loopback,connectionGrant.Port,connectionGrant.Code,default,default)){
                        for(int op=0;op<16;op++)await testPeer.Call(new("status"),null,default);
                        Check("Authenticated requests reuse only a fresh observed LAN state",Volatile.Read(ref admissionReads)==2);
                    }
                    Volatile.Write(ref approved,false);
                    Check("Reconnection obtains a new external decision",await Denied(async()=>{
                        using var denied=await PoolRemote.Open(IPAddress.Loopback,connectionGrant.Port,connectionGrant.Code,default,default);
                    }));
                    await connectionGrant.Completion.WaitAsync(TimeSpan.FromSeconds(4));
                    Check("Rejected reconnect retires the listener",Volatile.Read(ref admissionReads)>=3);
                }
                using var g=PoolGrant.Fixture(key,store,()=>Volatile.Read(ref allow));
                using var g2=PoolGrant.Fixture(key,store,()=>true);
                Check("Data endpoint rejects wrong pairing",await Denied(async()=>{using var r=await PoolRemote.Open(IPAddress.Loopback,g.Port,g2.Code,default,default);}));
                using var a=await PoolRemote.Open(IPAddress.Loopback,g.Port,g.Code,default,default);
                using var b=await PoolRemote.Open(IPAddress.Loopback,g2.Port,g2.Code,default,default);
                Check("Default 10 GB",(await a.Call(new("status"),null,default)).Reply.Limit==PoolStore.DefaultLimit);
                await local(new("quota",Size:4_000_000),null,default);
                var both=await Task.WhenAll(new[]{a,b}.Select(async r=>!await Denied(()=>r.Call(new("begin",Name:r==a?"one":"two",Size:3_000_000),null,default))));
                Check("Simultaneous clients cannot overreserve",both.Count(v=>v)==1);
                Check("Partial data invisible",(await a.Call(new("list"),null,default)).Reply.Items!.Length==0);
                await (both[0]?a:b).Call(new("abort"),null,default);
                Check("Cancellation reconciles reserved quota",(await b.Call(new("status"),null,default)).Reply.Reserved==0);
                Check("Remote capacity change denied",await Denied(()=>a.Call(new("quota",Size:300),null,default)));
                foreach(string name in new[]{"..","bad/segment","C:bad","CON","x.","bad\\item","COM¹"})
                    Check("Invalid component "+tests.Count,await Denied(()=>a.Call(new("mkdir",Name:name),null,default)));
                var one=await a.Call(new("mkdir",Name:"Café"),null,default);
                Check("Case and normalization duplicate denied",await Denied(()=>b.Call(new("mkdir",Name:"CAFE\u0301"),null,default)));
                await local(new("quota",Size:300_000_000),null,default);
                var grouped=new byte[PoolStore.MaxWrite];new Random(230).NextBytes(grouped);
                var opened=(await a.Call(new("begin",Name:"grouped.bin",Size:grouped.Length),null,default)).Reply;
                Check("Bounded multi-row writes are advertised",opened.MaxWrite==grouped.Length);
                // Exercise durable rollback using a disposable trigger on the second row.
                using(var fixtureDb=new PoolDatabase(Path.Combine(storage,"pool.db"))){
                    fixtureDb.Query("PRAGMA journal_mode=PERSIST",r=>{if(r.Text(0)!="persist")throw new IOException("Fixture journal mode.");});
                    fixtureDb.Exec("CREATE TRIGGER deny_second BEFORE INSERT ON part WHEN NEW.pos=49152 BEGIN SELECT RAISE(ABORT,'fixture write interruption'); END");
                    Check("Interrupted grouped write rejected before acknowledgement",
                        await Denied(()=>a.Call(new("write",Id:opened.Id),grouped,default)));
                    Check("All rows of interrupted group rolled back",fixtureDb.Scalar("SELECT count(*) FROM part WHERE node=?",opened.Id)==0);
                    fixtureDb.Exec("DROP TRIGGER deny_second");
                }
                Check("Another granted session cannot write a different client's upload",
                    await Denied(()=>b.Call(new("write",Id:opened.Id),new byte[16],default)));
                var ack=await a.Call(new("write",Id:opened.Id),grouped,default);
                Check("Retry acknowledges exactly the durable grouped bytes",ack.Reply.Id==grouped.Length);
                await a.Call(new("commit",Id:opened.Id,Hash:Convert.ToHexString(SHA256.HashData(grouped))),null,default);
                for(int off=0;off<grouped.Length;off+=PoolStore.Chunk){
                    var data=(await b.Call(new("read",Id:opened.Id,Offset:off),null,default)).Data;
                    if(data==null||!data.AsSpan().SequenceEqual(grouped.AsSpan(off,PoolStore.Chunk)))throw new IOException("Legacy read block mismatch.");
                }
                Check("Legacy readers can retrieve every block of a grouped upload",true);
                await b.Call(new("remove",Id:opened.Id),null,default);
                var cancel=new CancellationToken(true);
                Check("Cancelled upload never begins",await Denied(()=>PoolCopies.Upload(Path.Combine(root,"cancel"),1,a.Call,_=>{},cancel)));
                string ordinary=Path.Combine(root,"single.txt");File.WriteAllText(ordinary,"private fixture");
                string alias=Path.Combine(root,"linked.txt");
                if(!CreateHardLinkW(alias,ordinary,0))throw new IOException("Fixture requires NTFS hard links");
                Check("Hard-linked source rejected before begin",await Denied(()=>PoolCopies.Upload(alias,1,a.Call,_=>{},default)));
                string junction=root+".junction";
                if(Directory.Exists(junction)&&File.GetAttributes(junction).HasFlag(FileAttributes.ReparsePoint)){
                    Check("NTFS junction upload refused",await Denied(()=>PoolCopies.Upload(junction,1,a.Call,_=>{},default)));
                    Check("NTFS junction pool root refused",await Denied(()=>Task.Run(()=>{using var unsafeStore=new PoolStore(junction);})));
                }else pending.Add("Dedicated junction fixture unavailable");
                var linked=Path.Combine(root,"linked-folder");
                try{
                    Directory.CreateSymbolicLink(linked,Path.Combine(root,"private"));
                    Check("Directory link rejected before traversal",await Denied(()=>PoolCopies.Upload(linked,1,a.Call,_=>{},default)));
                }catch(UnauthorizedAccessException){pending.Add("Native symbolic-link creation unavailable to fixture identity");}
                catch(IOException ex) when((ex.HResult&65535)==1314){pending.Add("Native symbolic-link creation unavailable to fixture identity");}
                long bad=(await a.Call(new("begin",Name:"bad",Size:2),null,default)).Reply.Id;
                Check("Incorrect chunk offset denied",await Denied(()=>a.Call(new("write",Id:bad,Offset:1),[1,2],default)));
                await a.Call(new("write",Id:bad),[1,2],default);
                Check("Invalid final hash denied",await Denied(()=>a.Call(new("commit",Id:bad,Hash:new string('0',64)),null,default)));
                await a.Call(new("abort"),null,default);
                string source=Directory.CreateDirectory(Path.Combine(root,"tree")).FullName;
                Directory.CreateDirectory(Path.Combine(source,"empty"));
                string nested=Directory.CreateDirectory(Path.Combine(source,"project")).FullName;
                for(int i=0;i<65;i++)await File.WriteAllTextAsync(Path.Combine(nested,$"test{i}.txt"),$"fixture {i}");
                string large=Path.Combine(source,"large.bin");var block=RandomNumberGenerator.GetBytes(1024*1024);
                using(var f=File.Create(large)){for(int i=0;i<128;i++)await f.WriteAsync(block);}
                var proc=Process.GetCurrentProcess();var cpu=proc.TotalProcessorTime;var before=proc.PrivateMemorySize64;
                var watch=Stopwatch.StartNew();long sent=0,received=0;
                await PoolCopies.Upload(source,1,a.Call,n=>sent+=n,default);double up=watch.Elapsed.TotalSeconds;
                var item=(await b.Call(new("list"),null,default)).Reply.Items!.Single(i=>i.Name=="tree");
                string dest=Directory.CreateDirectory(Path.Combine(root,"downloads")).FullName;watch.Restart();
                await PoolCopies.Download(item,dest,b.Call,n=>received+=n,default);double down=watch.Elapsed.TotalSeconds;
                using var src=File.OpenRead(large);using var copy=File.OpenRead(Path.Combine(dest,"tree","large.bin"));
                Check("128 MiB hash, nested tree, paginated children and empty folder",sent==received&&SHA256.HashData(src).SequenceEqual(SHA256.HashData(copy))&&Directory.GetFiles(Path.Combine(dest,"tree","project")).Length==65&&Directory.Exists(Path.Combine(dest,"tree","empty")));
                proc.Refresh();metrics=new{Bytes=sent,UploadSeconds=up,DownloadSeconds=down,ProcessCpuMs=(proc.TotalProcessorTime-cpu).TotalMilliseconds,PrivateBytesBefore=before,PrivateBytesAfter=proc.PrivateMemorySize64,proc.PeakWorkingSet64};
                Check("Download refuses existing item",await Denied(()=>PoolCopies.Download(item,dest,b.Call,_=>{},default)));
                var fileItem=(await b.Call(new("list",Parent:item.Id),null,default)).Reply.Items!.Single(x=>x.Name=="large.bin");
                string cancelled=Directory.CreateDirectory(Path.Combine(root,"cancelled-download")).FullName;
                using(var interruptedDownload=new CancellationTokenSource()){
                    int chunks=0;
                    bool stopped=await Denied(()=>PoolCopies.Download(fileItem,cancelled,b.Call,
                        _=>{if(++chunks==2)interruptedDownload.Cancel();},interruptedDownload.Token));
                    Check("Mid-download cancellation removes the private partial without publication",
                        stopped&&chunks==2&&!Directory.EnumerateFileSystemEntries(cancelled).Any());
                }
                using(var interruptedUpload=new CancellationTokenSource()){
                    int chunks=0;
                    bool stopped=await Denied(()=>PoolCopies.Upload(large,1,a.Call,
                        _=>{if(++chunks==2)interruptedUpload.Cancel();},interruptedUpload.Token));
                    var state=await a.Call(new("status"),null,default);
                    var listing=await a.Call(new("list"),null,default);
                    Check("Mid-upload cancellation releases quota and keeps source intact",
                        stopped&&chunks==2&&state.Reply.Reserved==0&&listing.Reply.Items!.All(x=>x.Name!="large.bin")&&File.Exists(large));
                }
                Check("Cancelled download leaves existing files intact",await Denied(()=>PoolCopies.Download(item,dest,b.Call,_=>{},new CancellationToken(true))));
                await b.Call(new("remove",Id:one.Reply.Id),null,default);
                Check("Selected directory deletion",(await b.Call(new("list"),null,default)).Reply.Items!.All(x=>x.Id!=one.Reply.Id));
                await a.Call(new("begin",Name:"retire",Size:2),null,default);
                Volatile.Write(ref allow,false);
                Check("Revocation fences new request",await Denied(()=>a.Call(new("list"),null,default)));
                for(int i=0;i<100&&(await b.Call(new("status"),null,default)).Reply.Reserved!=0;i++)await Task.Delay(10);
                Check("Revocation cleans abandoned partial",(await b.Call(new("status"),null,default)).Reply.Reserved==0);
                Check("Production boundary rejects loopback",await Denied(()=>Task.Run(()=>PoolBoundary.Inspect(IPAddress.Loopback,IPAddress.Loopback))));
                Check("Production boundary rejects non-LAN peer",await Denied(()=>Task.Run(()=>PoolBoundary.Inspect(IPAddress.Parse("192.168.1.2"),IPAddress.Parse("198.51.100.2")))));
                store.OrderlyExit();store.Execute(id,new("begin",Name:"abandoned",Size:8),null,true,default);
            }
            using(var store=new PoolStore(storage)){
                var s=store.Execute(id,new("status"),null,true,default).Reply;
                Check("Completed files persist, partial reclaimed after reopen",s.Used>=128L*1024*1024&&s.Reserved==0&&s.Limit==300_000_000);
                store.Execute(id,new("exitPolicy",Size:1),null,true,default);store.OrderlyExit();
                Check("Explicit clear-on-exit",store.Execute(id,new("status"),null,true,default).Reply.Used==0);
            }
            string interrupted=Path.Combine(root,"terminated");
            var psi=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
            psi.ArgumentList.Add("--pool-interrupted-owner");psi.ArgumentList.Add(interrupted);
            using(var child=Process.Start(psi)??throw new IOException("Fixture spawn failed")){
                using var max=new CancellationTokenSource(10000);
                while(!File.Exists(Path.Combine(interrupted,"ready"))&&!child.HasExited)await Task.Delay(25,max.Token);
                if(child.HasExited)throw new IOException("Fixture exited prematurely.");
                var identity=child.SafeHandle;
                child.Kill();
                uint nativeWait=GenerationLedger.Wait(identity,10000);
                if(nativeWait!=0)throw new IOException($"Child process exit unconfirmed (native wait {nativeWait}).");
            }
            using(var reopened=new PoolStore(Path.Combine(interrupted,"pool"))){
                var stat=reopened.Execute(id,new("status"),null,true,default).Reply;
                var items=reopened.Execute(id,new("list"),null,true,default).Reply.Items!;
                Check("Verified process termination with partial upload preserves completed objects",stat.Reserved==0&&items.Length==1&&items[0].Name=="completed");
                reopened.Execute(id,new("clear"),null,true,default);
                Check("Explicit Clear All empties pool",reopened.Execute(id,new("list"),null,true,default).Reply.Items!.Length==0);
            }
            string detached=Path.Combine(root,"detached-upload");
            long detachedId;
            using(var store=new PoolStore(detached)){
                store.Execute(id,new("mkdir",Name:"retained"),null,true,default);
                detachedId=store.Execute(id,new("begin",Name:"cancelled",Size:16),null,true,default).Reply.Id;
                store.Execute(id,new("write",Id:detachedId),[1,2,3],true,default);
            }
            // Model exit just after the durable cancel marker and before the
            // first asynchronous reclamation transaction has run.
            using(var catalog=new PoolDatabase(Path.Combine(detached,"pool.db")))
                catalog.Exec("UPDATE node SET done=-2,parent=NULL WHERE id=? AND done=0",detachedId);
            using(var reopened=new PoolStore(detached)){
                var status=reopened.Execute(id,new("status"),null,true,default).Reply;
                var items=reopened.Execute(id,new("list"),null,true,default).Reply.Items!;
                Check("Startup reclaims a detached cancel and retains completed entries",
                    status.Reserved==0&&items.Length==1&&items[0].Name=="retained");
            }
            using(var catalog=new PoolDatabase(Path.Combine(detached,"pool.db")))
                Check("Interrupted cancellation leaves no detached row or chunk after restart",
                    catalog.Scalar("SELECT count(*) FROM node WHERE id=?",detachedId)==0&&
                    catalog.Scalar("SELECT count(*) FROM part WHERE node=?",detachedId)==0);
        }catch(Exception e){failed=e.ToString();}
        File.WriteAllText(Path.Combine(root,"receipt.json"),JsonSerializer.Serialize(new{Passed=tests.Count,Failed=failed==null?0:1,Tests=tests,Pending=pending,Failure=failed,Metrics=metrics},new JsonSerializerOptions{WriteIndented=true}));
        return failed==null?0:1;
    }
}
