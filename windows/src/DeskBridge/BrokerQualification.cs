using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

// Reachable only through explicit fixture mode and the synthetic private channel.
internal static class BrokerQualification
{
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle,uint ms);
    [DllImport("user32.dll",EntryPoint="PostMessageW")] private static extern bool PostMessage(nint w,int m,nint a,nint b);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern nint SendMessage(nint w,int m,nint a,nint b);
    internal static void NativeWait()
    {
        using var gate=new EventWaitHandle(false,EventResetMode.ManualReset);
        if(WaitForSingleObject(gate.SafeWaitHandle.DangerousGetHandle(),815)!=258)throw new InvalidOperationException("Private wait failed");
        GC.KeepAlive(gate);
    }
    internal sealed class LoadWindow : NativeWindow, IDisposable
    {
        private readonly RecoveryChannel ch;
        private const int Traffic=0x8067, Hook=0x8068;
        private long end;
        private Native.HookProc? guarded;
        internal LoadWindow(RecoveryChannel ch){this.ch=ch;CreateHandle(new CreateParams{Parent=new nint(-3)});}
        internal void Begin(){
            if(end!=0)return;
            end=Environment.TickCount64+ch[RecoveryField.TestBrokerLoadMs];PostMessage(Handle,Traffic,0,0);
        }
        internal void BeginHook(Func<Native.HookProc,BrokerPhase,Native.HookProc> wrap){
            if(guarded!=null)return;
            guarded=wrap((code,w,l)=>{
                ch[RecoveryField.TestTrafficDone]++;
                NativeWait();
                return Native.CallNextHookEx(0,code,w,l);
            },BrokerPhase.MouseHook);
            PostMessage(Handle,Hook,0,0);
        }
        protected override void WndProc(ref Message m){
            if(m.Msg==Traffic){
                ch[RecoveryField.TestTrafficDone]++;
                Thread.Sleep(1);
                if(Environment.TickCount64<end)PostMessage(Handle,Traffic,0,0);
            }else if(m.Msg==Hook){
                // WH_CALLWNDPROC limited to this disposable synthetic broker's own thread.
                nint hook=Native.SetWindowsHookEx(4,guarded!,0,unchecked((uint)FlightRecorder.GetCurrentThreadId()));
                if(hook==0){ch.Revoke(RecoveryStop.InputFault);return;}
                try{SendMessage(Handle,0,0,0);}finally{Native.UnhookWindowsHookEx(hook);}
            }else base.WndProc(ref m);
        }
        public void Dispose()=>DestroyHandle();
    }

    internal static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        using var flight=FlightRecorder.Start(folder,FlightRole.Host)??throw new InvalidOperationException();
        List<object> results=[];
        int failed=0;
        void Trial(int mode,int duration,bool wake,bool diagnostic,bool traffic,bool benchmark=false){
            var run=new RecoverySession(true,fixtureSetup:c=>{
                c[RecoveryField.TestBrokerLoadMs]=duration;
                c[RecoveryField.TestWakeDisabled]=wake?0:1;
                c[RecoveryField.FlightEnabled]=diagnostic?1:0;
            });
            var ch=run.Channel;
            int sent=0;
            try{
                long boot=Environment.TickCount64;
                while(ch[RecoveryField.Broker]==0 && Environment.TickCount64-boot<4500){run.Pulse();Thread.Sleep(5);}
                ch[RecoveryField.Features]=PhysicalInputOwner.Enabled;
                using var broker=Process.GetProcessById(checked((int)ch[RecoveryField.BrokerPid]));
                _=broker.SafeHandle;
                if(broker.StartTime.ToUniversalTime().ToFileTimeUtc()!=ch[RecoveryField.BrokerCreated])throw new InvalidOperationException("Identity mismatch");
                // Warm the STA, timer and runtime before the measurement.
                for(int i=0;i<30;i++){run.Pulse();Thread.Sleep(10);}
                broker.Refresh();
                double cpu=broker.TotalProcessorTime.TotalMilliseconds;
                long startBytes=broker.PrivateMemorySize64;
                int startThreads=broker.Threads.Count;
                long initialChecks=ch[RecoveryField.TestWakePolls],initialPosts=ch[RecoveryField.TestWakePosts];
                long began=Environment.TickCount64,peak=0,depth=0;
                ch[RecoveryField.TestBrokerMode]=mode;
                int period=benchmark?duration:mode==4?duration+350:2000;
                while(ch.Stop==RecoveryStop.None && Environment.TickCount64-began<period){
                    run.Pulse();
                    peak=Math.Max(peak,Environment.TickCount64-ch[RecoveryField.Broker]);
                    if(traffic && (mode!=2||sent==0) && run.Local(new(){Kind="wheel",Data=mode==4?sent+1:120},0))sent++;
                    depth=Math.Max(depth,ch[RecoveryField.LocalHead]-ch[RecoveryField.LocalTail]);
                    Thread.Sleep(10);
                }
                for(int i=0;i<40 && ch.Stop==RecoveryStop.None && ch[RecoveryField.TestApplied]<sent;i++){run.Pulse();Thread.Sleep(5);}
                long elapsed=Environment.TickCount64-began,checks=ch[RecoveryField.TestWakePolls]-initialChecks,posts=ch[RecoveryField.TestWakePosts]-initialPosts;
                long delivered=ch[RecoveryField.TestApplied];
                bool expired=mode is 1 or 2 or 3 or 5 || mode==4&&!wake&&duration>650;
                double? cpuMs=null;long? bytes=null;int? threads=null;
                if(ch.Stop==RecoveryStop.None){broker.Refresh();cpuMs=broker.TotalProcessorTime.TotalMilliseconds-cpu;bytes=broker.PrivateMemorySize64;threads=broker.Threads.Count;}
                if(ch.Stop==RecoveryStop.None)run.Revoke(RecoveryStop.Manual);
                if(!run.Shutdown.Wait(5500)||!run.Finished)throw new InvalidOperationException("Fixture did not retire");
                long word=ch[RecoveryField.Stop],observer=(word>>8)&255,phase=ch[RecoveryField.DecisionPhase]&255;
                bool signaled=RecoveryChannel.Wait(broker)==0;
                bool pass=signaled && (expired ? ch.Stop==RecoveryStop.BrokerExpired : ch.Stop==RecoveryStop.Manual && delivered==sent);
                pass &= ch[RecoveryField.TestOrderFaults]==0;
                if(expired&&diagnostic){
                    pass &= ch[RecoveryField.DecisionReady]==1 && ch[RecoveryField.SignaledAt]>0;
                    if(mode==3)pass &= observer==(long)StopObserver.CoordinatorSawExit && ch[RecoveryField.BrokerExitCode]==37;
                    else pass &= (ch[RecoveryField.FirstHandle]&255)==2 && observer!=(long)StopObserver.CoordinatorSawExit;
                    if(mode is 1 or 2 or 5)pass &= phase==(long)(mode==1?BrokerPhase.DesktopCheck:mode==2?BrokerPhase.Injection:BrokerPhase.MouseHook);
                }
                if(mode==4||mode==5)pass &= ch[RecoveryField.TestTrafficDone]>0;
                if(!pass)failed++;
                results.Add(new{pass,mode,duration,wake,diagnostic,traffic,benchmark,sent,delivered,elapsed,peak,depth,checks,posts,cpuMs,startBytes,bytes,startThreads,threads,signaled,
                    reason=ch.Stop.ToString(),observer,phase,handle=ch[RecoveryField.FirstHandle],exit=ch[RecoveryField.BrokerExitCode],callbacks=ch[RecoveryField.TestTrafficDone]});
            }catch(Exception ex){failed++;results.Add(new{pass=false,mode,duration,wake,diagnostic,traffic,error=ex.GetType().Name});}
            finally{run.Revoke(RecoveryStop.Manual);run.ScheduleDispose();}
            File.WriteAllText(Path.Combine(folder,"trials.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
        }
        foreach(int duration in new[]{140,430,815,1200})foreach(bool traffic in new[]{false,true}){
            // A local command can independently expire at 250 ms in a starved, uncorrected ring.
            if(!traffic||duration<200)Trial(4,duration,false,true,traffic);
            Trial(4,duration,true,true,traffic);
        }
        foreach(int fault in new[]{1,2,3,5})Trial(fault,815,true,true,fault==2);
        for(int round=0;round<2;round++)foreach(bool traffic in new[]{false,true})
            foreach(bool diagnostic in new[]{false,true})foreach(bool first in new[]{false,true})
                Trial(0,5000,round==0?first:!first,diagnostic,traffic,true);
        flight.Dispose();flight.Completion.Wait(5000);
        Console.WriteLine($"Broker qualification: {results.Count-failed} passed, {failed} failed");
        return failed==0?0:1;
    }
}
