using DeskBridge.Core;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace DeskBridge;

internal static class PersonalTransferQualification
{
    static void Check(bool value,string detail){if(!value)throw new IOException(detail);}
    static readonly JsonSerializerOptions Formatting=new(){WriteIndented=true};
    static async Task<string> Source(string file,long length){
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var random=new Random(230);var buffer=new byte[1024*1024];
        using var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        while(length>0){
            random.NextBytes(buffer);int size=(int)Math.Min(buffer.Length,length);
            await f.WriteAsync(buffer.AsMemory(0,size));hash.AppendData(buffer,0,size);length-=size;
        }
        f.Flush(true);return Convert.ToHexString(hash.GetHashAndReset());
    }
    static long Footprint(string root)=>Directory.EnumerateFiles(root).Sum(p=>new FileInfo(p).Length);
    internal static async Task<int> Run(string root,string strategy,int mib){
        if(Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")!="1" || Directory.Exists(root) ||
           mib is <1 or >2304 || new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace < (mib*5L+12288)*1024*1024)return 64;
        if(strategy is not ("mixed" or "sequential"))return 64;
        int policyReads=0;
        bool VerifyPolicy(){Interlocked.Increment(ref policyReads);Thread.Sleep(29);return true;}
        Directory.CreateDirectory(root);string storage=Path.Combine(root,"store");
        long bytes=mib*1024L*1024;
        var rows=new List<object>();var clock=new Stopwatch();using var proc=Process.GetCurrentProcess();
        var source=Path.Combine(root,"archive.bin");string? error=null;string? expected=null;var verified=new List<string>();
        long baseCpu=0,baseAlloc=0;
        void Start(){clock.Restart();baseCpu=proc.TotalProcessorTime.Ticks;baseAlloc=GC.GetTotalAllocatedBytes(true);}
        void Mark(string step,long payload){
            clock.Stop();proc.Refresh();
            rows.Add(new{step,seconds=clock.Elapsed.TotalSeconds,payload,MiBs=payload/1048576d/clock.Elapsed.TotalSeconds,
                cpuMs=(proc.TotalProcessorTime.Ticks-baseCpu)/10000d,allocated=GC.GetTotalAllocatedBytes(true)-baseAlloc,
                proc.PrivateMemorySize64,proc.PeakWorkingSet64,storage=Footprint(storage),policyReads=Volatile.Read(ref policyReads),gcPauseMs=GC.GetTotalPauseDuration().TotalMilliseconds});
        }
        try{
            expected=await Source(source,bytes);
            {
                using var rsa=RSA.Create(2048);
                using var cert=new CertificateRequest("CN=DeskBridge disposable benchmark",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1)
                    .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(2));
                string key=Convert.ToBase64String(cert.Export(X509ContentType.Pfx));
                using var store=new PoolStore(storage);
                using var g=PoolGrant.Fixture(key,store,()=>true,VerifyPolicy);using var g2=PoolGrant.Fixture(key,store,()=>true,VerifyPolicy);
                using var a=await PoolRemote.Open(IPAddress.Loopback,g.Port,g.Code,default,default);
                using var b=await PoolRemote.Open(IPAddress.Loopback,g2.Port,g2.Code,default,default);
                Start();await PoolCopies.Upload(source,1,a.Call,_=>{},default);Mark("upload",bytes);
                var item=(await b.Call(new("list"),null,default)).Reply.Items!.Single();
                Check(item.Hash==expected&&item.Size==bytes,"stored hash or length");
                for(int pass=0;pass<2;pass++){
                    string output=Directory.CreateDirectory(Path.Combine(root,"dest"+pass)).FullName;
                    Start();await PoolCopies.Download(item,output,b.Call,_=>{},default);Mark("download-"+pass,bytes);
                    string downloaded=Path.Combine(output,item.Name);
                    using(var f=File.OpenRead(downloaded)){string actual=Convert.ToHexString(SHA256.HashData(f));verified.Add(actual);Check(actual==expected,"independent download hash");}
                    File.Delete(downloaded);
                }
                if(strategy=="mixed"){
                    var top=Directory.CreateDirectory(Path.Combine(root,"project")).FullName;
                    string deep=top;
                    for(int i=0;i<12;i++)deep=Directory.CreateDirectory(Path.Combine(deep,"level"+i)).FullName;
                    Directory.CreateDirectory(Path.Combine(deep,"empty"));
                    byte[] contents=new byte[4096];new Random(44).NextBytes(contents);
                    for(int i=0;i<256;i++)await File.WriteAllBytesAsync(Path.Combine(deep,i+".bin"),contents);
                    var dst=Directory.CreateDirectory(Path.Combine(root,"concurrent")).FullName;
                    Start();await Task.WhenAll(PoolCopies.Upload(top,1,a.Call,_=>{},default),PoolCopies.Download(item,dst,b.Call,_=>{},default));Mark("concurrent-tree-upload-and-archive-download",bytes+1048576);
                    var tree=(await a.Call(new("list"),null,default)).Reply.Items!.Single(i=>i.Directory);
                    Start();await PoolCopies.Download(tree,dst,b.Call,_=>{},default);Mark("tree-download",1048576);
                    var results=Directory.GetFiles(Path.Combine(dst,"project"),"*.bin",SearchOption.AllDirectories);
                    Check(results.Length==256&&results.All(p=>File.ReadAllBytes(p).SequenceEqual(contents))&&
                        Directory.Exists(Path.Combine(dst,Path.GetRelativePath(root,deep),"empty")),"tree validation");
                    using(var f=File.OpenRead(Path.Combine(dst,item.Name)))Check(Convert.ToHexString(SHA256.HashData(f))==expected,"concurrent digest");
                    File.Delete(Path.Combine(dst,item.Name));
                }
                a.Dispose();b.Dispose();g.Dispose();g2.Dispose();await Task.WhenAll(g.Completion,g2.Completion);
            }
        }catch(Exception ex){error=ex.ToString();}
        File.WriteAllText(Path.Combine(root,"receipt.json"),JsonSerializer.Serialize(new{strategy,mib,expected,verified,success=error==null,error,rows},Formatting));
        // Unique fixture root, generated ordinary flat files only; leave evidence and any failure intact.
        if(error==null){File.Delete(source);foreach(string p in Directory.EnumerateFiles(storage))File.Delete(p);}
        return error==null?0:1;
    }
}
