using DeskBridge.Core;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
namespace DeskBridge;

internal sealed partial class HostEngine
{
    internal async Task FixtureGrantSurface(){
        if(os.NativeInput||!os.SyntheticRecovery||Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")!="1"||
            !Surface.Available||!Surface.FilesCapable||!IPAddress.IsLoopback(Surface.Connection!.RemoteAddress))
            throw new InvalidOperationException("Private desktop fixture required.");
        var s=Surface;var peer=s.Connection;var store=await Files();
        long epoch=Interlocked.Increment(ref s.FilesEpoch);
        var g=PoolGrant.Fixture(settings.Certificate,store,()=>epoch==Interlocked.Read(ref s.FilesEpoch)&&peer!.Connected&&SharingLease());
        s.FileGrant=g;s.Send(new(){Kind="pool-offer",Code=g.Port,Text=g.Code});
    }
}
internal sealed partial class Controller
{
    internal bool HasFileOffer=>fileOffer.HasValue;
    internal Task<PoolRemote> FixtureFileClient(){
        if(services.NativeInput||Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")!="1"||fileOffer is not {} f||!IPAddress.IsLoopback(f.Address))
            throw new InvalidOperationException();
        return PoolRemote.Open(f.Address,f.Port,f.Code,f.Life.Token,default);
    }
}
internal static partial class ClipboardPipelineTests
{
    internal static int PoolTraffic(string dir){
        if(Directory.Exists(dir)||Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")!="1")return 64;
        Directory.CreateDirectory(dir);var samples=new List<object>();string? error=null;
        try{
            ApplicationConfiguration.Initialize();Vec cursor=new(400,300);
            using var host=new Node("Host",dir+"/host",false,input:new(){Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=_=>{},Text=_=>{}},recovery:true);
            using var surface=new Node("Client",dir+"/surface",false);SetUpHost(host);
            var hub=host.Controller.HostForTest;surface.Config.Host="127.0.0.1";surface.Config.Port=host.Config.Port;surface.Config.PairingCode=host.Config.PairingCode;
            var timer=(System.Windows.Forms.Timer)typeof(HostEngine).GetField("timer",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(hub)!;
            timer.Start();host.Controller.Connect();surface.Controller.Connect();
            PumpUntil(()=>hub.Surface.Available&&hub.RecoveryForTest?.Operational==true);
            if(surface.Controller.HasFileOffer)throw new Exception("Unexpected implicit grant.");
            var grant=hub.FixtureGrantSurface();PumpUntil(()=>grant.IsCompleted);grant.GetAwaiter().GetResult();
            PumpUntil(()=>surface.Controller.HasFileOffer);using var data=Pump(surface.Controller.FixtureFileClient());
            var run=hub.RecoveryForTest!;var router=hub.RouterForTest!;router.RelativeMove(-900,0);
            // The router changes first. Its next input tick publishes the
            // route to the independent broker that consumes fixture events.
            PumpUntil(()=>router.RemoteTarget==DeviceSlots.Surface&&(run.Channel[RecoveryField.Route]&1)!=0);
            foreach(bool loaded in new[]{false,true,true,false}){
                using var stop=new CancellationTokenSource();long sent=0;
                var traffic=!loaded?Task.CompletedTask:Task.Run(async()=>{
                    const long max=2L*1024*1024*1024;byte[] bytes=new byte[PoolStore.MaxWrite];
                    long file=(await data.Call(new("begin",Name:"traffic.bin",Size:max),null,default)).Reply.Id;
                    try{while(!stop.IsCancellationRequested&&sent+bytes.Length<=max){
                        await data.Call(new("write",Id:file,Offset:sent),bytes,default);Interlocked.Add(ref sent,bytes.Length);
                    }}finally{await data.Call(new("abort"),null,default);}
                });
                if(loaded)PumpUntil(()=>Interlocked.Read(ref sent)>0||traffic.IsCompleted);
                var ms=new List<double>();var keys=new List<double>();var motion=new List<double>();var dispatch=new List<double>();
                long maxAge=0,lastBytes=0;int count=0;
                while(count++<180){
                    var posted=Stopwatch.StartNew();
                    host.View.BeginInvoke(()=>dispatch.Add(posted.Elapsed.TotalMilliseconds));
                    int start=surface.InputEvents.Count(p=>p.Kind=="mouse"&&(p.Flags&0x800)!=0);var watch=Stopwatch.StartNew();
                    if(!SendSynthetic(run,BrokerEvent.Wheel,0,count%2==0?120:-120))
                        throw new IOException($"Broker did not accept the remote wheel in the {(loaded?"loaded":"unloaded")} block at frame {count}; stop={run.Channel.Stop}.");
                    PumpUntil(()=>surface.InputEvents.Count(p=>p.Kind=="mouse"&&(p.Flags&0x800)!=0)==start+1);
                    ms.Add(watch.Elapsed.TotalMilliseconds);
                    if(count%6==0){
                        int key=count%12==0?33:34;
                        foreach(bool down in new[]{true,false}){
                            int previous=surface.InputEvents.Count(p=>p.Kind=="key");
                            watch.Restart();
                            SendSynthetic(run,BrokerEvent.Key,key,key==33?73:81,BrokerFrame.Extended|(down?BrokerFrame.Down:0));
                            PumpUntil(()=>surface.InputEvents.Count(p=>p.Kind=="key")==previous+1);
                            var observed=surface.InputEvents.Last(p=>p.Kind=="key");
                            if(observed.Code!=key||observed.Down!=down)throw new Exception("Page transition order mismatch.");
                            keys.Add(watch.Elapsed.TotalMilliseconds);
                        }
                        int moves=surface.InputEvents.Count(p=>p.Kind=="move");
                        watch.Restart();router.RelativeMove(0,count%12==0?1:-1);
                        PumpUntil(()=>surface.InputEvents.Count(p=>p.Kind=="move")==moves+1);
                        motion.Add(watch.Elapsed.TotalMilliseconds);
                    }
                    if(loaded&&count%45==0){
                        long current=Interlocked.Read(ref sent);
                        if(current<=lastBytes||traffic.IsCompleted)throw new Exception("Upload must progress in every measured quarter.");
                        lastBytes=current;
                    }
                    maxAge=Math.Max(maxAge,Environment.TickCount64-run.Channel[RecoveryField.Broker]);
                    var until=Stopwatch.StartNew();while(until.ElapsedMilliseconds<12){Application.DoEvents();Thread.Sleep(1);}
                }
                stop.Cancel();PumpUntil(()=>traffic.IsCompleted);traffic.GetAwaiter().GetResult();
                if(run.Channel.Stop!=RecoveryStop.None||!hub.Surface.Available)throw new Exception("Input path retired.");
                static object Distribution(List<double> values){
                    values.Sort();return new{Count=values.Count,P50=values[(values.Count-1)/2],P95=values[(values.Count-1)*95/100],Max=values[^1]};
                }
                if(dispatch.Count!=180||keys.Count!=60||motion.Count!=30)throw new Exception("Incomplete traffic fixture.");
                ms.Sort();samples.Add(new{Loaded=loaded,Frames=ms.Count,MedianMs=ms[90],P95Ms=ms[170],MaxMs=ms[^1],MaxBrokerAgeMs=maxAge,FileBytes=sent,
                    PageTransitions=Distribution(keys),RouterMoves=Distribution(motion),UiPost=Distribution(dispatch)});
            }
            var begin=Pump(data.Call(new("begin",Name:"disconnect.bin",Size:1000),null,default));
            var retired=hub.Surface.FileGrant!.Completion;host.Controller.Disconnect();
            PumpUntil(()=>!surface.Controller.HasFileOffer);
            var rejected=data.Call(new("write",Id:begin.Reply.Id),[1],default);
            PumpUntil(()=>rejected.IsCompleted);if(rejected.IsCompletedSuccessfully)throw new Exception("Old grant survived desktop disconnect.");
            PumpUntil(()=>retired.IsCompleted);retired.GetAwaiter().GetResult();
        }catch(Exception ex){error=ex.ToString();}
        File.WriteAllText(Path.Combine(dir,"receipt.json"),JsonSerializer.Serialize(new{Passed=error==null,Error=error,Samples=samples},new JsonSerializerOptions{WriteIndented=true}));
        return error==null?0:1;
    }
}
