using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    [DllImport("kernel32.dll",EntryPoint="GetCurrentThread")]
    private static extern nint FixtureThread();
    [DllImport("kernel32.dll",EntryPoint="SetThreadAffinityMask")]
    private static extern nuint FixtureAffinity(nint thread,nuint mask);

    // Compete with the fixture UI on only one logical CPU. No system setting or
    // other process is changed. The synthetic producer runs independently.
    private static void ExerciseHostDisplay(string root,string mode,Node host,Node client,Vec anchor,StrictMac? mac=null)
    {
        bool local=mode.StartsWith("local-",StringComparison.Ordinal);
        int load=int.Parse(mode.Split('-')[1]);
        bool saturated=mode.Contains("-cpu",StringComparison.Ordinal);
        bool burst=mode.Contains("-burst",StringComparison.Ordinal);
        int limit=mode=="twenty-6"?20:15;
        bool full=mode.StartsWith("fifteen-",StringComparison.Ordinal)||mode=="twenty-6";
        bool paste=full||mode.StartsWith("paste-",StringComparison.Ordinal);
        int target=paste||mode.EndsWith("-control",StringComparison.Ordinal)?0:15;
        int samples=limit==20?3052:full?2400:560;
        long pasteAt=0,pasteDue=full?long.MaxValue:450;
        var hub=host.Controller.HostForTest;
        var session=hub.RecoveryForTest!;
        var ring=session.Channel;
        var peer=hub.Surface.Connection!;
        var router=hub.RouterForTest!;
        long route=ring[RecoveryField.Route];
        Expect(router.Remote!=local&&peer.Connected,"Wrong initial route");
        var content=host.View.Controls[0].Controls[0];
        int paints=0;
        content.Paint+=(_,_)=>paints++;
        var pump=typeof(HostEngine).GetField("pumpingPhysical",BindingFlags.Instance|BindingFlags.NonPublic)!;
        int layouts=0,inPump=0,updates=0,inUpdates=0;
        content.Layout+=(_,_)=>{layouts++;if((bool)pump.GetValue(hub)!)inPump++;};
        host.View.TrayUpdated+=_=>{updates++;if((bool)pump.GetValue(hub)!)inUpdates++;};
        var stages=new List<string>();
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(full?35:12));
        var token=cancel.Token;
        var before=client.InputEvents.Count;
        using var me=Process.GetCurrentProcess();
        var bit=(nuint)me.ProcessorAffinity;
        while((bit&(bit-1))!=0)bit&=bit-1;
        var owner=FixtureThread();
        nuint previous=FixtureAffinity(owner,bit);
        Expect(previous!=0,"Test UI affinity unavailable");
        var clock=new Stopwatch();
        var uiThread=me.Threads.Cast<ProcessThread>().Single(thread=>thread.Id==FlightRecorder.GetCurrentThreadId());
        var initialCpu=uiThread.TotalProcessorTime;
        long lossAt=0,retiredAt=0;
        int statusChanges=0;
        var status=(Label)typeof(SettingsForm).GetField("status",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(host.View)!;
        status.TextChanged+=(_,_)=>statusChanges++;
        var detail=(Label)typeof(SettingsForm).GetField("batchDetail",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(host.View)!;
        if(paste)detail.TextChanged+=(_,_)=>stages.Add($"{clock.ElapsedMilliseconds}/{hub.Snapshot.Batch?.State}/{layouts}");
        using var start=new ManualResetEventSlim();
        using var ready=new CountdownEvent(load+1);
        int moves=0,wheels=0,shots=0,errors=0;
        long maxDepth=0,maxGap=0,maxAge=0,peakAt=0;
        var issued=new List<long>();
        var observed=new List<long>();
        void Produce(){
            ready.Signal();
            start.Wait();
            void Enqueue(BrokerEvent kind,int a,int b){
                if(!ring.Write(new(kind,a,b,0,local?0:BrokerFrame.Forwarded,route,Environment.TickCount64)))
                    Interlocked.Increment(ref errors);
            }
            long next=150;
            while(!token.IsCancellationRequested&&ring.Stop==RecoveryStop.None){
                long t=clock.ElapsedMilliseconds;
                if(mac!=null&&t>=580&&lossAt==0){lossAt=t;mac.Dispose();}
                // Sleep(1) may resume on a ~16 ms Windows tick. Emit the
                // due positions in order without losing one sample per tick.
                while(t>=next&&moves<samples){
                    int step=moves%2==0?2:-2;
                    Enqueue(BrokerEvent.Move,(int)anchor.X+step,(int)anchor.Y+step);moves++;
                    if(moves%4==1){Enqueue(BrokerEvent.Wheel,0,wheels%2==0?120:-120);wheels++;}
                    next+=10;
                }
                if(shots<(full?limit:target)&&t>=450+shots*350){
                    Enqueue(BrokerEvent.Shortcut,(int)ShortcutAction.CaptureScreen,0);
                    issued.Add(t);shots++;
                }
                if(paste&&pasteAt==0&&t>=Volatile.Read(ref pasteDue)){
                    Enqueue(BrokerEvent.Shortcut,(int)ShortcutAction.Paste,0);
                    Volatile.Write(ref pasteAt,t);
                }
                maxDepth=Math.Max(maxDepth,ring[RecoveryField.PhysicalHead]-ring[RecoveryField.PhysicalTail]);
                long gap=Environment.TickCount64-ring[RecoveryField.Ui];
                if(gap>maxGap){maxGap=gap;peakAt=t;}
                maxAge=Math.Max(maxAge,ring[RecoveryField.FrameAge]);
                Thread.Sleep(1);
            }
        }
        var producer=new Thread(Produce){IsBackground=true};
        var contenders=Enumerable.Range(0,load).Select(_=>new Thread(()=>{
            if(FixtureAffinity(FixtureThread(),bit)==0)Interlocked.Increment(ref errors);
            ready.Signal();
            start.Wait();
            Thread.Sleep(burst?550:saturated?520:390);
            while(!token.IsCancellationRequested&&clock.ElapsedMilliseconds<(burst?2550:samples*10+300)){
                if(saturated){
                    // A runnable CPU-bound job consumes ordinary scheduler
                    // quanta instead of explicitly yielding every 2 ms.
                    Thread.SpinWait(1000);
                    continue;
                }
                long slice=Stopwatch.GetTimestamp();
                while(Stopwatch.GetElapsedTime(slice).TotalMilliseconds<(burst?10:2))Thread.SpinWait(100);
                Thread.Sleep(0);
            }
        }){IsBackground=true}).ToArray();
        try{
            foreach(var thread in contenders)thread.Start();
            producer.Start();
            PumpUntil(()=>ready.IsSet);
            clock.Start();
            start.Set();
            while(!token.IsCancellationRequested&&hub.RecoveryForTest==session&&ring.Stop==RecoveryStop.None&&peer.Connected){
                Application.DoEvents();
                if(mac!=null&&retiredAt==0&&hub.Mac.Connection==null)retiredAt=clock.ElapsedMilliseconds;
                while(observed.Count<hub.Count)observed.Add(clock.ElapsedMilliseconds);
                if(full&&observed.Count==limit&&Volatile.Read(ref pasteDue)==long.MaxValue)
                    Volatile.Write(ref pasteDue,clock.ElapsedMilliseconds+600);
                if(clock.ElapsedMilliseconds>=samples*10+500&&hub.Count==target&&host.View.CounterForTest.Captured==target&&
                    (!paste||Volatile.Read(ref pasteAt)>0&&!hub.Busy))break;
                Thread.Sleep(1);
            }
        }finally{
            cancel.Cancel();
            start.Set();
            producer.Join();
            foreach(var thread in contenders)thread.Join();
            FixtureAffinity(owner,previous);
        }
        // A recovery must not make an interrupted pressure case pass or let
        // this fixture dereference the retired owner's unmapped section.
        if(hub.RecoveryForTest!=session)throw new InvalidOperationException("Replaced original owner during input");
        if(ring.Stop==RecoveryStop.None)PumpFor(400);
        if(hub.RecoveryForTest!=session)throw new InvalidOperationException("Replaced original owner during drain");
        var badge=(Label)typeof(SettingsForm).GetField("collectionCount",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(host.View)!;
        var picker=(ComboBox)typeof(SettingsForm).GetField("selectedCapture",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(host.View)!;
        bool rendered=badge.Text==$"Screenshots: {target}/{limit}"&&picker.Items.Count==target&&
            picker.Items.Cast<object>().All(item=>item.ToString()!.EndsWith(" · Captured",StringComparison.Ordinal));
        var events=client.InputEvents.Skip(before).ToArray();
        int received=events.Count(p=>p.Kind=="move");
        var wheelData=events.Where(p=>p.Kind=="mouse"&&p.Flags==0x800).Select(p=>p.Data).ToArray();
        bool same=peer.Connected&&hub.Surface.Connection==peer&&hub.RecoveryForTest==session;
        bool correct=router.Remote!=local&&ring[RecoveryField.Route]==route;
        var complete=issued.Zip(observed,(sent,seen)=>seen-sent).ToArray();
        var images=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.View.BeginInvoke(()=>images.SetResult(client.Pastes.Select(p=>p.Image?.Pixels[0]??(byte)0).ToArray()));
        var pasted=Pump(images.Task);
        File.WriteAllText(Path.Combine(root,"pressure.json"),JsonSerializer.Serialize(new {
            lossAt,retiredAt,statusChanges,
            pasteAt,pasted=pasted.Length,stages,active=client.InputLedger.Active,
            mode,load,local,moves,received,wheels,delivered=wheelData.Length,shots,captured=hub.Count,
            paints,uiMs=(uiThread.TotalProcessorTime-initialCpu).TotalMilliseconds,
            imageBytes=host.FixtureCapture?.Png.Length,
            shown=host.View.CounterForTest.Captured,rendered,layouts,inPump,updates,inUpdates,errors,maxDepth,maxGap,maxAge,
            stale=ring[RecoveryField.StaleFrames],same,correct,peakAt,issued,complete,stop=ring.Stop.ToString()}));
        Expect(errors==0&&ring.Stop==RecoveryStop.None&&same&&correct,"Lease, peer, or route failed");
        if(paste)Expect(pasteAt>0&&client.InputLedger.Active&&!hub.Busy&&hub.Snapshot.Recovery!=null&&
            pasted.SequenceEqual(Enumerable.Range(1,full?limit:2).Select(i=>(byte)i)),"Ordered paste, recovery copy or route failed");
        Expect(shots==(full?limit:target)&&hub.Count==target&&host.View.CounterForTest.Captured==target&&rendered&&hub.Snapshot.Entries.All(e=>e.State=="Captured"),"Collection failed");
        Expect(moves==samples&&wheels==samples/4&&received==(local?0:moves)&&wheelData.SequenceEqual(
            Enumerable.Range(0,local?0:wheels).Select(i=>i%2==0?120:-120))&&ring[RecoveryField.StaleFrames]==0,"Motion/scroll loss, wrong target or stale input");
        Expect(!client.InputLedger.PendingRelease,"Unexpected held input");
        Expect(inPump==0&&inUpdates==0,"Capture presentation reentered the physical-input pump");
    }
}
