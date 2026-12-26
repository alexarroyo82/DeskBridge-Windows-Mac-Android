using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    // Inactive-desktop fixture only. Record CPU of this process and its STA
    // separately. Neither interval includes the broker or any other process.
    private sealed class TurnMeter(Node host)
    {
        private readonly List<object> entries=[];
        private readonly Process process=Process.GetCurrentProcess();
        private readonly int tid=(int)FlightRecorder.GetCurrentThreadId();
        private long start;
        private double total,ui;
        private long locks;
        private TimeSpan gc;
        private Dictionary<int,double> previous=[];
        private int peakUiGap;
        private long last;
        private readonly System.Windows.Forms.Timer sample=new(){Interval=25};
        private Dictionary<int,double> CpuTimes(){
            Dictionary<int,double> values=[];
            foreach(ProcessThread t in process.Threads){
                try{values[t.Id]=t.TotalProcessorTime.TotalMilliseconds;}
                catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
            }
            return values;
        }
        private int layouts,tray,inPump;
        private readonly FieldInfo physical=typeof(HostEngine).GetField("pumpingPhysical",BindingFlags.NonPublic|BindingFlags.Instance)!;
        internal void Attach(){
            sample.Tick+=(_,_)=>{
                long now=Environment.TickCount64;
                peakUiGap=Math.Max(peakUiGap,(int)(now-last));last=now;
            };
            sample.Start();
            host.View.Controls[0].Controls[0].Layout+=(_,_)=>layouts++;
            host.View.TrayUpdated+=_=>{
                tray++;
                if((bool)physical.GetValue(host.Controller.HostForTest)!)inPump++;
            };
        }
        private double Cpu()=>process.Threads.Cast<ProcessThread>().Single(t=>t.Id==tid).TotalProcessorTime.TotalMilliseconds;
        internal void Begin(){
            process.Refresh();total=process.TotalProcessorTime.TotalMilliseconds;ui=Cpu();
            previous=CpuTimes();gc=GC.GetTotalPauseDuration();locks=Monitor.LockContentionCount;
            last=Environment.TickCount64;peakUiGap=0;
            start=Stopwatch.GetTimestamp();layouts=tray=inPump=0;
        }
        internal int End(string label){
            double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            peakUiGap=Math.Max(peakUiGap,(int)(Environment.TickCount64-last));
            long waits=Monitor.LockContentionCount-locks;
            double gcMs=(GC.GetTotalPauseDuration()-gc).TotalMilliseconds;
            process.Refresh();
            double cpu=process.TotalProcessorTime.TotalMilliseconds-total,sta=Cpu()-ui;
            double otherMax=CpuTimes().Where(t=>t.Key!=tid&&previous.ContainsKey(t.Key))
                .Select(t=>t.Value-previous[t.Key]).DefaultIfEmpty().Max();
            entries.Add(new{label,ms,cpu,sta,otherMax,waits,gcMs,peakUiGap,layouts,tray,inPump});
            return inPump;
        }
        internal void Report(string root,string reason){
            File.WriteAllText(Path.Combine(root,"turns.json"),JsonSerializer.Serialize(new{reason,entries}));
            sample.Dispose();process.Dispose();
        }
    }

    private static void RunTurnProbe(string root,Node host,Node client,string mode,RecoveryChannel? supervisor)
    {
        var hub=host.Controller.HostForTest;
        var m=new TurnMeter(host);m.Attach();
        m.Begin();
        host.View.Show();
        host.Controller.Connect();
        if(mode is "turn-cancel" or "turn-ticket"){
            for(int i=0;i<5;i++)host.Controller.Connect();
            Expect(hub.Started&&hub.RecoveryForTest==null,"Premature arm");
            if(supervisor!=null)supervisor[RecoveryField.LifeStopSharing]++;
            else hub.Disconnect();
            PumpFor(750);
            m.End("pending connect cancelled");m.Report(root,"cancelled");
            Expect(!hub.Started&&hub.RecoveryForTest==null&&!hub.Surface.Available&&!hub.Mac.Available,
                "A cancelled request started or recaptured permission");
            return;
        }
        if(mode=="turn-start"){
            // Startup is still on the owner stack. An active lease at this
            // point can die before the first ordinary pump opportunity.
            var watch=Stopwatch.StartNew();
            do {
                host.View.Width=host.View.Width==1024?1060:1024;
                host.View.PerformLayout();
            }while(watch.ElapsedMilliseconds<850);
            var early=hub.RecoveryForTest;
            m.End("startup layout");
            if(early!=null){
                m.Report(root,early.Channel.Stop.ToString());
                Expect(false,"Input owner already armed during startup layout");
            }
        }
        client.View.BeginInvoke(()=>client.Controller.Connect());
        PumpUntil(()=>hub.Surface.Available&&hub.RecoveryForTest?.Operational==true,12000);
        using var mac=new StrictMac(host);
        PumpUntil(()=>hub.Mac.Available||mac.End.IsCompleted);
        Expect(hub.Mac.Available&&mac.Rejected==0,"No authenticated Mac");
        var peer=hub.Surface.Connection!;
        var run=hub.RecoveryForTest!;
        m.End("attach");
        m.Begin();PumpFor(2200);m.End("two idle peers");
        var ring=run.Channel;
        if(mode=="turn-stop"){
            long now=Environment.TickCount64,route=ring[RecoveryField.Route];
            Expect(ring.Write(new(BrokerEvent.Button,1,0,0,0,route,now-375)),"Queue");
            for(int i=0;i<14;i++)Expect(ring.Write(new(BrokerEvent.Move,800,500,0,0,route,now)),"Backlog");
            m.Begin();PumpUntil(()=>!hub.Started&&!peer.Connected&&!hub.Mac.Available);
            PumpFor(500);
            int paints=m.End("button expiry and retirement");
            m.Begin();PumpUntil(()=>run.Shutdown.IsCompleted);PumpFor(3000);m.End("retired");
            m.Report(root,ring.Stop.ToString());
            Expect(ring.Stop==RecoveryStop.InputExpired&&!client.InputLedger.PendingRelease&&
                !hub.Surface.Available&&!hub.Mac.Available&&!hub.Started,"Unsafe stop");
            Expect(paints==0,"Presentation executed inside physical pump");
            return;
        }
        if(mode=="turn-cpu"){
            m.Begin();PumpFor(4600);m.End("settled idle");
            // Burst of repeated status and normal traffic from the same UI
            // paths as connect, return and retirement. No foreground hooks.
            var status=typeof(HostEngine).GetMethod("Status",BindingFlags.Instance|BindingFlags.NonPublic)!;
            m.Begin();
            for(int i=0;i<24;i++){
                status.Invoke(hub,["Waiting for Surface and Mac on private LAN"]);
                status.Invoke(hub,[null]);
                PumpFor(55);
                if(!peer.Connected)break;
            }
            PumpFor(250);m.End("status burst");
        }
        m.Begin();
        long r=ring[RecoveryField.Route];
        Expect(ring.Write(new(BrokerEvent.Move,2,500,0,0,r,Environment.TickCount64))&&
            ring.Write(new(BrokerEvent.Move,0,500,0,0,r,Environment.TickCount64)),"Motion");
        PumpUntil(()=>client.InputLedger.Active||!peer.Connected);
        Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1,Down=true}),"Button");
        PumpUntil(()=>client.InputLedger.PendingRelease);
        Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1,Down=false}),"Release");
        PumpUntil(()=>hub.RemoteReleaseVerified&&!client.InputLedger.PendingRelease);
        m.End("entry and release proof");
        m.Report(root,ring.Stop.ToString());
        Expect(run==hub.RecoveryForTest&&peer.Connected&&hub.Surface.Connection==peer&&
            hub.Mac.Available&&ring.Stop==RecoveryStop.None,"Peer replaced");
    }
}
