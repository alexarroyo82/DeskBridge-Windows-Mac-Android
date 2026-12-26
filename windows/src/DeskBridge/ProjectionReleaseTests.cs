using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    // Use an authenticated Windows peer and its real ordered receive queue.
    // Block only the fixture's presentation callback after installing a capture.
    private static void ProjectionRelease(string root,Node host,Node client,bool checkOrder)
    {
        var hub=host.Controller.HostForTest;
        var run=hub.RecoveryForTest!;
        var channel=run.Channel;
        var wire=hub.Surface.Connection!;
        var router=hub.RouterForTest!;
        router.ReturnLocal();
        PumpUntil(()=>!client.InputLedger.Active);
        PumpFor(600); // Allow the existing 500 ms return fence to expire.
        var field=typeof(Controller).GetField("batchLease",BindingFlags.Instance|BindingFlags.NonPublic)!;
        string? Lease()=>(string?)field.GetValue(client.Controller);
        string id=Guid.NewGuid().ToString();
        Expect(hub.Surface.Send(new(){Kind="batch-lease",Id=id}),"Lease refused");
        PumpUntil(()=>Lease()==id);
        using var rendering=new ManualResetEventSlim();
        using var resume=new ManualResetEventSlim();
        int first=0;
        void Gate(int count){
            if(count!=1||Interlocked.Exchange(ref first,1)!=0)return;
            rendering.Set();
            if(!resume.Wait(4000))throw new TimeoutException("Fixture presentation not released");
        }
        var armed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.View.BeginInvoke(()=>{client.View.TrayUpdated+=Gate;armed.SetResult(true);});
        Pump(armed.Task);
        bool during=false,held=false,leaseBefore=false;
        int seen=client.InputEvents.Count;
        long sent=0,firstMotion=-1;
        void Move(int x)=>Expect(channel.Write(new(BrokerEvent.Move,x,500,0,0,channel[RecoveryField.Route],Environment.TickCount64)),"Movement refused");
        try{
            hub.Shortcut(ShortcutAction.CaptureScreen);
            PumpUntil(()=>rendering.IsSet&&hub.Count==1,3000);
            Expect(hub.Surface.Send(new(){Kind="batch-release",Id=id}),"Release refused");
            sent=Stopwatch.GetTimestamp();
            Move(2);Move(0);
            PumpUntil(()=>router.Remote,1000);
            if(checkOrder){
                Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65,Down=true}),"Key refused");
            }
            while(Stopwatch.GetElapsedTime(sent).TotalMilliseconds<(checkOrder?65:380)){
                Application.DoEvents();
                if(firstMotion<0&&client.InputLedger.Active&&client.InputEvents.Count>seen)
                    firstMotion=(long)Stopwatch.GetElapsedTime(sent).TotalMilliseconds;
                Thread.Sleep(1);
            }
            during=firstMotion>=0;
            leaseBefore=Lease()==id;
            held=client.InputLedger.PendingRelease;
        }finally{resume.Set();}
        PumpUntil(()=>Lease()==null||!wire.Connected,3000);
        PumpFor(250);
        var same=wire.Connected&&hub.Surface.Connection==wire&&client.Controller.Connected;
        var active=client.InputLedger.Active;
        File.WriteAllText(Path.Combine(root,"projection.json"),JsonSerializer.Serialize(new{
            checkOrder,during,held,leaseBefore,firstMotion,same,active,cleared=Lease()==null,
            count=hub.Count,stop=channel.Stop.ToString()}));
        Expect(during&&same&&active&&leaseBefore&&!held&&Lease()==null&&hub.Count==1&&
            hub.RecoveryForTest==run&&channel.Stop==RecoveryStop.None,"Route expired or cleanup order changed");
        if(!checkOrder)Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65,Down=true}),"Key refused");
        PumpUntil(()=>client.InputLedger.PendingRelease);
        Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=65,Down=false}),"Up refused");
        PumpUntil(()=>!client.InputLedger.PendingRelease&&hub.RemoteReleaseVerified);
        Expect(client.InputEvents.Skip(seen).Where(e=>e.Kind=="key").Select(e=>e.Down).SequenceEqual(new[]{true,false}),"Key order");
    }
}
