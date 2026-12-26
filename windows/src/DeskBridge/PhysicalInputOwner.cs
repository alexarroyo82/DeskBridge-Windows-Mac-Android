using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed class PhysicalInputOwner(RecoveryChannel channel, bool synthetic)
{
    internal const int Enabled=1, ShortcutsEnabled=2, SoftwareShortcuts=4, MiddlePaste=8, BatchPaste=16;
    private readonly MouseShortcutRouter shortcuts=new(){RouteLocalPaste=true};
    private readonly Queue<(ShortcutKey Key,long Route,long Enqueued)> replay=new(256);
    private readonly bool[] keys=new bool[256],buttons=new bool[6],localKeys=new bool[256],localButtons=new bool[6];
    private readonly bool[] consumedKeys=new bool[256],consumedButtons=new bool[6];
    private readonly BrokerFrame[] mobileKeys=new BrokerFrame[256],mobileButtons=new BrokerFrame[6];
    private readonly BrokerFrame[] replayKeys=new BrokerFrame[256];
    private long route,features,desktopChecked,replayRoute;
    private bool desktop=true;
    private bool hooksReady;
    private bool shortcutSeedNeeded;
    private int physicalHeld;
    private bool uncertainRelease;
    private bool measure;
    private int hookDepth;
    private LocalTurn turn;
    private bool observingTurn;
    private bool capturedThisTurn;
    private long nextDetail,nextSummary,periodCalls,periodMax;
    private long lastExpiryReport,lastDelayReport,skippedTurns;
    private static long Stamp()=>System.Diagnostics.Stopwatch.GetTimestamp();
    private static readonly long SliceTicks=System.Diagnostics.Stopwatch.Frequency*16/1000;
    private enum WheelStatus { Skipped, Expired, Applied }
    private readonly record struct WheelResult(WheelStatus Status,long Clock,long Begin,long End,OutputIntervals Native);

    private WheelResult SubmitWheel(BrokerFrame frame,long ordinal)
    {
#if WHEEL_LAB
        WheelLab.BeforeSubmit();
        if(!WheelLab.DesktopAllowed)return default;
#endif
        bool Allowed()=>Live() && (synthetic||frame.WheelEpoch>0) && frame.WheelEpoch==channel[RecoveryField.WheelEpoch] &&
                        (frame.Route&1)==0 && channel[RecoveryField.Route]==frame.Route &&
                        (channel[RecoveryField.Features]&Enabled)!=0;
        if(!Allowed()||(!synthetic&&!Native.InteractiveDesktop()))return default;
        long clock=Environment.TickCount64;
        if(!RecoveryChannel.Fresh(frame.Time,clock,RecoveryChannel.EventMs))
            return new(WheelStatus.Expired,clock,0,0,default);
        if(!Allowed())return default;
        NativeInputTiming? timing=measure?(NativeInputTiming.Current??=new NativeInputTiming()):null;
        timing?.BeginOutput(LocalTurn.Kind(frame),ordinal);
        long begin=Stamp();
        if(synthetic){
#if WHEEL_LAB
            WheelLab.AtOutput(frame);
#endif
            if(channel[RecoveryField.TestBrokerMode]==2)BrokerQualification.NativeWait();
            if(channel[RecoveryField.TestBrokerMode]==WheelRetirementTests.PendingMode)
                WheelRetirementTests.WaitInPrivateSubmission(channel);
            if(channel[RecoveryField.TestBrokerMode]==4&&frame.B!=channel[RecoveryField.TestApplied]+1)channel[RecoveryField.TestOrderFaults]++;
            channel[RecoveryField.TestApplied]++;
        }else EmitNative(frame);
        long end=Stamp();
        var sample=timing?.FinishOutput()??default;
        sample.SenderTid=FlightRecorder.GetCurrentThreadId();
        return new(WheelStatus.Applied,Environment.TickCount64,begin,end,sample);
    }
    private void FinishObservation()
    {
        if(!observingTurn)return;
        observingTurn=false;
        long stamp=Stamp(),end=Environment.TickCount64;
        if(turn.Injections>0){
            periodCalls+=turn.Injections;periodMax=Math.Max(periodMax,turn.MaxInjectionTicks);
        }
        if(end>=nextSummary && periodCalls>0){
            long sequence=channel[RecoveryField.LatencySeq];
            channel[RecoveryField.LatencySeq]=sequence+1;
            channel[RecoveryField.LatencyCalls]=periodCalls;
            channel[RecoveryField.LatencyPeak]=(long)(periodMax*(1000000.0/System.Diagnostics.Stopwatch.Frequency));
            channel[RecoveryField.LatencySeq]=sequence+2;
            periodCalls=periodMax=0;nextSummary=end+2000;
        }
        turn.End=end;turn.ServiceTicks=stamp-turn.Started;
        turn.AfterReturnTicks=turn.LastReturn==0?0:stamp-turn.LastReturn;
        turn.StopWord=channel[RecoveryField.Stop];
        if(capturedThisTurn){
            capturedThisTurn=false;
            channel.CompleteTrialTurn(turn.ServiceTicks);
        }
        bool expiry=turn.Category!=LocalCategory.None;
        if(expiry || turn.StopWord!=0 || end-turn.Entry>=100 || turn.EntryWait>=100 ||
           (turn.PriorPulse>0 && turn.Entry-turn.PriorPulse>=100)){
            ref long last=ref (expiry?ref lastExpiryReport:ref lastDelayReport);
            if(last==0||end-last>=1000||turn.StopWord!=0){
                if(!expiry)channel.LocalQueueState(end,out turn.Depth,out turn.OldestAge);
                turn.SkippedTurns=skippedTurns;skippedTurns=0;last=end;
                channel.PublishTurn(turn);
            }else skippedTurns++;
        }
        channel[RecoveryField.OpenTurnEntry]=0;

    }

    private long Enter(BrokerPhase phase)
    {
        if(!measure)return 0;
        long prior=channel[RecoveryField.NativePhase];
        channel[RecoveryField.NativePhase]=(Environment.TickCount64<<8)|(byte)phase;
        return prior;
    }
    private void Leave(BrokerPhase phase,long prior)
    {
        if(!measure)return;
        channel[RecoveryField.LastNative]=(Environment.TickCount64<<8)|(byte)phase;
        channel[RecoveryField.NativePhase]=prior;
    }
    private Native.HookProc GuardHook(Native.HookProc call,BrokerPhase phase)=>(code,message,data)=>{
        hookDepth++;
        var timing=NativeInputTiming.Current;
        if(timing?.HookWindow!=true)timing=null;
        timing?.EnterHook(phase==BrokerPhase.MouseHook);
        long prior=Enter(phase);
        try{return call(code,message,data);}
        finally{
            if(measure)channel[RecoveryField.LastHook]=Environment.TickCount64;
            Leave(phase,prior);
            timing?.LeaveHook();hookDepth--;
        }
    };

    private bool Live()
    {
        if(channel.Stop!=RecoveryStop.None)return false;
        long now=Environment.TickCount64;
        if(!RecoveryChannel.Fresh(channel[RecoveryField.Ui],now))channel.Revoke(RecoveryStop.UiExpired);
        else if(!RecoveryChannel.Fresh(channel[RecoveryField.Coordinator],now))channel.Revoke(RecoveryStop.CoordinatorExpired);
        else {
            long pulse=channel[RecoveryField.Broker];
            if(!RecoveryChannel.Fresh(pulse,now))channel.Revoke(RecoveryStop.BrokerExpired,StopObserver.BrokerPulseExpired,pulse);
        }
        return channel.Stop==RecoveryStop.None;
    }

    private bool SettingsForEvent()
    {
        if(!Live())return false;
        long nextRoute=channel[RecoveryField.Route];
        if((route&1)!=0&&(nextRoute&1)==0)shortcuts.ReturnLocal();
        route=nextRoute;
        features=channel[RecoveryField.Features];
        shortcuts.Enabled=(features&ShortcutsEnabled)!=0;
        shortcuts.SoftwareShortcuts=(features&SoftwareShortcuts)!=0;
        shortcuts.MiddlePaste=(features&MiddlePaste)!=0;
        shortcuts.BatchPastePending=(features&BatchPaste)!=0;
        shortcuts.CaptureKey=(int)(features>>16)&255;
        shortcuts.PasteKey=(int)(features>>24)&255;
        bool enabled=desktop&&(features&Enabled)!=0;
        if(enabled&&shortcutSeedNeeded){
            shortcuts.NewSession(Enumerable.Range(8,248).Where(i=>keys[i]));
            shortcutSeedNeeded=false;
        }
        if(!enabled)shortcutSeedNeeded=true;
        return enabled;
    }

    internal bool Handle(BrokerFrame frame)
    {
        if(channel[RecoveryField.FlightEnabled]!=0){if(frame.Kind==BrokerEvent.Move)channel[RecoveryField.MotionCount]++;else if(frame.Kind==BrokerEvent.Wheel)channel[RecoveryField.WheelCount]++;}
        bool enabled=SettingsForEvent();
        if(channel.Stop!=RecoveryStop.None){
            // Until unhook, physical events pass to Windows. Remember an actual
            // down so retirement cannot release that overlapping physical hold.
            bool downNow=(frame.D&BrokerFrame.Down)!=0;
            if((frame.D&BrokerFrame.Injected)==0){
                if(frame.Kind==BrokerEvent.Button&&frame.A>0&&frame.A<localButtons.Length)localButtons[frame.A]=downNow;
                if(frame.Kind==BrokerEvent.Key&&frame.A>0&&frame.A<localKeys.Length)localKeys[frame.A]=downNow;
            }
            return false;
        }
        bool remote=(route&1)!=0;
        long now=Environment.TickCount64;
        bool down=(frame.D&BrokerFrame.Down)!=0,injected=(frame.D&BrokerFrame.Injected)!=0;
        ShortcutDecision? decision=null;
        if(frame.Kind==BrokerEvent.Key){
            if(frame.A is <=0 or >255)return false;
            if(!injected){
                Track(keys,frame.A,down);
                if(!enabled){localKeys[frame.A]=down;consumedKeys[frame.A]=false;return false;}
                int emergency=(int)(features>>8)&255;
                if(down&&(frame.A==emergency||frame.A==46)&&(keys[17]||keys[162]||keys[163])&&(keys[18]||keys[164]||keys[165])){
                    channel.Revoke(RecoveryStop.Emergency);return false;
                }
            }
            if(!enabled)return false;
            decision=shortcuts.Key(new(frame.A,frame.B,(frame.D&BrokerFrame.Extended)!=0,down,injected),remote,now);
        }else if(frame.Kind==BrokerEvent.Button){
            if(frame.A is <1 or >5)return false;
            if(!injected){Track(buttons,frame.A,down);if(!enabled){localButtons[frame.A]=down;consumedButtons[frame.A]=false;return false;}}
            if(!enabled)return false;
            decision=shortcuts.MouseButton(frame.A,down,remote,now);
        }
        if(!enabled)return false;
        if(decision?.Action is {} action&&!channel.Write(new(BrokerEvent.Shortcut,(int)action,0,0,0,route,now)))return false;
        if(decision?.ReplayLocal is {} pending){
            if(pending.Count+replay.Count>256){channel.Revoke(RecoveryStop.Overflow);return false;}
            foreach(var key in pending)replay.Enqueue((key,route,now));
        }
        if(decision?.Suppress==true)return Live();
        if(frame.Kind==BrokerEvent.Key&&injected){
            // A modifier replay is deferred out of the hook. Preserve order if
            // Logitech emits the rest of the chord before the replay is drained.
            if(replay.Count==0&&replayKeys[frame.A].Kind==0)return false;
            if(replay.Count==256){channel.Revoke(RecoveryStop.Overflow);return false;}
            replay.Enqueue((new(frame.A,frame.B,(frame.D&BrokerFrame.Extended)!=0,down,true),route,now));
            return Live();
        }
        if(frame.Kind==BrokerEvent.Wheel&&!remote)return false;
        if(frame.Kind==BrokerEvent.Wheel&&!shortcuts.Wheel(frame.B,frame.A==1,injected,now))return Live();

        bool swallow=remote;
        if(frame.Kind is BrokerEvent.Key or BrokerEvent.Button){
            bool key=frame.Kind==BrokerEvent.Key;
            var consumed=key?consumedKeys:consumedButtons;
            var local=key?localKeys:localButtons;
            var mobile=key?mobileKeys:mobileButtons;
            int code=frame.A;
            if(down){swallow=remote&&!local[code];if(swallow)consumed[code]=true;else local[code]=true;}
            else {
                swallow=consumed[code]||(!remote&&local[code]&&mobile[code].Kind!=0);
                consumed[code]=false;local[code]=false;
            }
        }
        int flags=frame.D|(swallow?BrokerFrame.Forwarded:0);
        var outgoing=frame with {Route=route,Time=now,D=flags,C=frame.Kind==BrokerEvent.Move&&physicalHeld>0?1:frame.C};
        return channel.Write(outgoing)&&swallow&&Live();
    }

    private void Track(bool[] state,int code,bool down)
    {
        if(state[code]==down)return;
        state[code]=down;
        physicalHeld+=down?1:-1;
        channel[RecoveryField.PhysicalHeld]=physicalHeld;
    }

    private void EmitLocal(BrokerFrame frame)
    {
        long prior=Enter(BrokerPhase.Injection);
        var timing=observingTurn?NativeInputTiming.Current:null;
        timing?.BeginOutput(LocalTurn.Kind(frame),turn.Injections+1);
        try{
            long began=observingTurn?Stamp():0;
            if(synthetic){
#if WHEEL_LAB
                WheelLab.AtOutput(frame);
#endif
                if(channel[RecoveryField.TestBrokerMode]==WheelRetirementTests.PendingMode &&
                   channel[RecoveryField.TestTraffic]<0 && channel.Stop!=RecoveryStop.None)
                    Thread.Sleep(Timeout.Infinite); // private child, independently retired by its coordinator
                if(channel[RecoveryField.TestBrokerMode]==2)BrokerQualification.NativeWait();
                if(channel[RecoveryField.TestBrokerMode]==4 && frame.B!=channel[RecoveryField.TestApplied]+1)channel[RecoveryField.TestOrderFaults]++;
                channel[RecoveryField.TestApplied]++;
            }else EmitNative(frame);
            if(observingTurn)turn.Returned(frame,began,Stamp());
            if(measure)channel[RecoveryField.LastInjection]=Environment.TickCount64;
        }finally{
            if(timing!=null){
                var sample=timing.FinishOutput();
                if(sample.End-sample.Start>=System.Diagnostics.Stopwatch.Frequency/10){
                    if(sample.End>=nextDetail && channel.TryPublishSlow(sample,turn,frame.Time)){
                        capturedThisTurn=true;
                        nextDetail=sample.End+3*System.Diagnostics.Stopwatch.Frequency;
                    }else channel[RecoveryField.TrialSuppressed]++;
                }
            }
            Leave(BrokerPhase.Injection,prior);
        }
    }
    private static void EmitNative(BrokerFrame frame)
    {
        if(frame.Kind==BrokerEvent.Key)Native.InjectKey(frame.A,frame.B,(frame.D&BrokerFrame.Extended)!=0,(frame.D&BrokerFrame.Down)!=0);
        else if(frame.Kind==BrokerEvent.Wheel)Native.InjectMouse(frame.A==0?0x800u:0x1000u,frame.B);
        else if(frame.Kind==BrokerEvent.Button){
            bool down=(frame.D&BrokerFrame.Down)!=0;
            Native.InjectMouse(frame.A switch{1=>down?2u:4u,2=>down?8u:16u,3=>down?32u:64u,_=>down?128u:256u},frame.A>=4?frame.A-3:0);
        }
    }

    private void LocalCommand(BrokerFrame frame)
    {
        if(frame.Kind==BrokerEvent.Wheel){EmitLocal(frame);return;}
        if(frame.Kind is not (BrokerEvent.Key or BrokerEvent.Button))return;
        var held=frame.Kind==BrokerEvent.Key?mobileKeys:mobileButtons;
        var local=frame.Kind==BrokerEvent.Key?localKeys:localButtons;
        if(frame.A<=0||frame.A>=held.Length)return;
        bool down=(frame.D&BrokerFrame.Down)!=0;
        if(!down&&held[frame.A].Kind==0)return;
        // Remember down before calling Windows. On a rejected or interrupted
        // injection the subsequent release is harmless unless physical owns it.
        if(down)held[frame.A]=frame;
        if(!local[frame.A])EmitLocal(frame);
        if(!down)held[frame.A]=default;
    }

    private bool ReleaseLocalHolds()
    {
        bool clean=Release(mobileKeys,localKeys);
        clean &= Release(mobileButtons,localButtons);
        if(synthetic)channel[RecoveryField.TestLocalHolds]=0;
        return clean;
    }

    private bool Release(BrokerFrame[] held,bool[] native)
    {
        bool clean=true;
        for(int i=1;i<held.Length;i++)if(held[i].Kind!=0){
            if(!native[i]){
                if(!desktop)clean=false;
                else try{EmitLocal(held[i] with {D=held[i].D&~BrokerFrame.Down});}catch(InvalidOperationException){clean=false;}
            }
            held[i]=default;
        }
        if(!clean)uncertainRelease=true;
        return clean;
    }

    private void DrainReplay(long deadline,ref int remaining)
    {
        while(true){
            bool enabled=SettingsForEvent();
            // Once revoked, the shutdown path unhooks and rechecks the input
            // desktop before attempting any owned release.
            if(channel.Stop!=RecoveryStop.None)return;
            if(!enabled||replayRoute!=route){Release(replayKeys,localKeys);replayRoute=route;}
            if(remaining==0 || Stamp()>=deadline || !replay.TryDequeue(out var buffered))return;
            remaining--;
            if(!enabled||buffered.Route!=route)continue;
            if(!RecoveryChannel.Fresh(buffered.Enqueued,Environment.TickCount64,RecoveryChannel.EventMs)){
                channel.Revoke(RecoveryStop.InputExpired);
                break;
            }
            var key=buffered.Key;
            int flags=(key.Down?BrokerFrame.Down:0)|(key.Extended?BrokerFrame.Extended:0);
            var frame=new BrokerFrame(BrokerEvent.Key,key.Code,key.Scan,0,flags,route,0);
            if(key.Down)replayKeys[key.Code]=frame;
            if(!localKeys[key.Code])EmitLocal(frame);
            if(!key.Down)replayKeys[key.Code]=default;
        }
    }

    private nint Keyboard(int code,nint message,nint data)
    {
        if(code!=0||!hooksReady)return Native.ForwardBrokerHook(code,message,data);
        var key=Marshal.PtrToStructure<Native.KeyHook>(data);
        NativeInputTiming.Current?.Classify(ShortcutInputPolicy.OwnKey(key.Extra),(key.Flags&0x10)!=0);
        if(!ShortcutInputPolicy.OwnKey(key.Extra))try{
            int flags=((key.Flags&0x80)==0?BrokerFrame.Down:0)|((key.Flags&1)!=0?BrokerFrame.Extended:0)|((key.Flags&0x10)!=0?BrokerFrame.Injected:0);
            if(Handle(new(BrokerEvent.Key,(int)key.Vk,(int)key.Scan,0,flags,0,0)))return 1;
        }catch(Exception){channel.Revoke(RecoveryStop.InputFault);}
        return Native.ForwardBrokerHook(code,message,data);
    }

    private nint Mouse(int code,nint message,nint data)
    {
        if(code!=0||!hooksReady)return Native.ForwardBrokerHook(code,message,data);
        var mouse=Marshal.PtrToStructure<Native.MouseHook>(data);
        NativeInputTiming.Current?.Classify(mouse.Extra==Native.Marker,(mouse.Flags&1)!=0);
        int kind=(int)message, injection=(mouse.Flags&1)!=0?BrokerFrame.Injected:0;
        bool move=kind==0x200;
        if(!ShortcutInputPolicy.IgnoreMouse(mouse.Extra,injection!=0,(channel[RecoveryField.Route]&1)!=0,move,(channel[RecoveryField.Features]&ShortcutsEnabled)!=0))try{
            if(move&&Handle(new(BrokerEvent.Move,mouse.Point.X,mouse.Point.Y,0,0,0,0)))return 1;
            if(kind is 0x20A or 0x20E&&Handle(new(BrokerEvent.Wheel,kind==0x20A?0:1,unchecked((short)(mouse.Data>>16)),0,injection,0,0)))return 1;
            int button=kind switch{0x201 or 0x202=>1,0x204 or 0x205=>2,0x207 or 0x208=>3,0x20B or 0x20C=>(int)(mouse.Data>>16)+3,_=>0};
            int flags=injection|(kind is 0x201 or 0x204 or 0x207 or 0x20B?BrokerFrame.Down:0);
            if(button>0&&Handle(new(BrokerEvent.Button,button,0,0,flags,0,0)))return 1;
        }catch(Exception){channel.Revoke(RecoveryStop.InputFault);}
        return Native.ForwardBrokerHook(code,message,data);
    }

    internal int Run()
    {
        using var self=System.Diagnostics.Process.GetCurrentProcess();
        channel.Observer=StopObserver.Broker;
        measure=channel[RecoveryField.FlightEnabled]!=0;
        NativeInputTiming.Current=measure?new NativeInputTiming():null;
        channel[RecoveryField.BrokerPid]=self.Id;channel[RecoveryField.BrokerCreated]=self.StartTime.ToUniversalTime().ToFileTimeUtc();
        channel[RecoveryField.HookTid]=FlightRecorder.GetCurrentThreadId();
        Native.HookProc keyboard=Keyboard, mouse=Mouse;
        if(channel[RecoveryField.FlightEnabled]!=0){
            mouse=(code,message,data)=>{
                long began=System.Diagnostics.Stopwatch.GetTimestamp();channel[RecoveryField.HookStarted]=began;
                try{return Mouse(code,message,data);}
                finally{
                    long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-began;
                    if(elapsed>channel[RecoveryField.HookMaxTicks])channel[RecoveryField.HookMaxTicks]=elapsed;
                    channel[RecoveryField.HookStarted]=0;
                }
            };
        }
        keyboard=GuardHook(keyboard,BrokerPhase.KeyHook);
        mouse=GuardHook(mouse,BrokerPhase.MouseHook);
        nint keyHook=0,mouseHook=0;
        var wheelSender=new WheelSender();
        bool shuttingDown=false;
        try {
            if(!synthetic){
                for(int i=8;i<256;i++)if(i is not (16 or 17 or 18)&&(Native.GetAsyncKeyState(i)&0x8000)!=0){Track(keys,i,true);localKeys[i]=true;}
                int[] mouseVks=[0,1,2,4,5,6];
                for(int i=1;i<mouseVks.Length;i++)if((Native.GetAsyncKeyState(mouseVks[i])&0x8000)!=0){Track(buttons,i,true);localButtons[i]=true;}
                shortcuts.SeedPhysical(Enumerable.Range(8,248).Where(i=>keys[i]));
                keyHook=Native.SetWindowsHookEx(13,keyboard,Native.GetModuleHandle(null),0);
                mouseHook=Native.SetWindowsHookEx(14,mouse,Native.GetModuleHandle(null),0);
                if(keyHook==0||mouseHook==0){channel.Revoke(RecoveryStop.InputFault);return 1;}
            }
            channel[RecoveryField.Broker]=Environment.TickCount64;
            hooksReady=true;
            using var pump=new ApplicationContext();
            using var timer=new System.Windows.Forms.Timer{Interval=10};
            using var exercise=synthetic&&channel[RecoveryField.TestBrokerLoadMs]>0?new BrokerQualification.LoadWindow(channel):null;
            BrokerWake? wake=null;
            BrokerContinuation? continuation=null;
            long localLimit=-1;
            int replayRemaining=-1;
            bool servicing=false, awaitingWheel=false;
            long retiringAt=0;
            async void Service(){
                if(hookDepth!=0||shuttingDown)return;
                if(servicing){
                    // A pending wheel cannot publish progress. Retirement still runs
                    // on the independently pumping owner even if Windows never returns.
                    if(awaitingWheel&&!Live()){
                        long at=Environment.TickCount64;
                        if(retiringAt==0){
                            retiringAt=at;
                            wheelSender.RequestStop();
                        }
                        // Sharing is already fenced. Keep pumping briefly so a
                        // returning native call can publish its original timing.
                        if(at-retiringAt>=220)pump.ExitThread();
                    }
                    return;
                }
                servicing=true;
                try {
#if WHEEL_LAB
                    WheelLab.OwnerReady(this);
#endif
                    if(synthetic&&channel[RecoveryField.TestBrokerStall]!=0)Thread.Sleep(Timeout.Infinite);
                    // In the fixture only, acknowledge a final probe after
                    // revocation so the test measures the pass decision itself.
                    if(synthetic)SampleSynthetic();
                    if(measure && channel.Stop==RecoveryStop.None){
                        turn.Begin(channel,Environment.TickCount64,Stamp());observingTurn=true;
                    }
                    if(!Live()){pump.ExitThread();return;}
                    long now=Environment.TickCount64;
                    if(synthetic){
                        var mode=channel[RecoveryField.TestBrokerMode];
                        if(mode==3)Environment.Exit(37);
                        if(mode==4)exercise?.Begin();
                        if(mode==5)exercise?.BeginHook(GuardHook);
                    }
                    if((!synthetic||channel[RecoveryField.TestBrokerMode]==1)&&now-desktopChecked>=80){
                        desktopChecked=now;
                        long prior=Enter(BrokerPhase.DesktopCheck);
                        long began=observingTurn?Stamp():0;
                        try{if(synthetic)BrokerQualification.NativeWait();else desktop=Native.InteractiveDesktop();}
                        finally{if(observingTurn)turn.DesktopTicks+=Stamp()-began;Leave(BrokerPhase.DesktopCheck,prior);}
                    }
                    bool enabled=SettingsForEvent();
                    long deadline=Stamp()+SliceTicks;
                    if(!enabled||(route&1)!=0)ReleaseLocalHolds();
                    // Finish one bounded FIFO prefix, then service the pending
                    // shortcut replay prefix. Later arrivals belong to a new round.
                    if(localLimit<0)
                        localLimit=Math.Min(channel[RecoveryField.LocalHead],channel[RecoveryField.LocalTail]+64);
                    while(channel[RecoveryField.LocalTail]<localLimit && Stamp()<deadline && channel.Read(out var frame,true)){
                        if(observingTurn)turn.Dequeue(frame,Stamp());
                        if(!SettingsForEvent()||frame.Route!=route||(route&1)!=0)continue;
                        long checkedAt=Environment.TickCount64;
                        if(!RecoveryChannel.Fresh(frame.Time,checkedAt,RecoveryChannel.EventMs)){
                            if(observingTurn)turn.Rejected(channel,frame,checkedAt,Stamp());
                            // A wheel frame has no paired release or ownership entry.
                            // Consume it in FIFO order without issuing a late navigation.
                            if(frame.Kind==BrokerEvent.Wheel && frame.Time>0){
                                if(measure){
                                    long age=checkedAt-frame.Time;
                                    if(age>channel[RecoveryField.MaxExpiredWheelAge])channel[RecoveryField.MaxExpiredWheelAge]=age;
                                    channel[RecoveryField.ExpiredLocalWheels]++;
                                }
                                continue;
                            }
                            channel.Revoke(RecoveryStop.InputExpired);break;
                        }
                        if(frame.Kind!=BrokerEvent.Wheel){LocalCommand(frame);continue;}
                        long ordinal=turn.Injections+1;
                        long phase=Enter(BrokerPhase.Injection);
                        WheelResult result;
                        channel[RecoveryField.WheelCleanupPending]=1;
                        awaitingWheel=true;
                        try {result=await wheelSender.Submit(()=>SubmitWheel(frame,ordinal));}
                        finally {awaitingWheel=false;if(!shuttingDown)Leave(BrokerPhase.Injection,phase);}
                        if(shuttingDown)return;
                        if(result.Status==WheelStatus.Expired && measure){
                            turn.Rejected(channel,frame,result.Clock,Stamp());
                            channel[RecoveryField.ExpiredLocalWheels]++;
                            channel[RecoveryField.MaxExpiredWheelAge]=Math.Max(channel[RecoveryField.MaxExpiredWheelAge],result.Clock-frame.Time);
                        }
                        if(result.Status==WheelStatus.Applied && measure){
                            turn.Returned(frame,result.Begin,result.End);
                            channel[RecoveryField.LastInjection]=result.Clock;
                            var sample=result.Native;
                            if(sample.End-sample.Start>=System.Diagnostics.Stopwatch.Frequency/10){
                                if(sample.End>=nextDetail && channel.TryPublishSlow(sample,turn,frame.Time)){
                                    capturedThisTurn=true;nextDetail=sample.End+3*System.Diagnostics.Stopwatch.Frequency;
                                }else channel[RecoveryField.TrialSuppressed]++;
                            }
                        }
                        if(channel.Stop!=RecoveryStop.None)break;
                        channel[RecoveryField.WheelCleanupPending]=0;
                    }
                    if(synthetic)channel[RecoveryField.TestLocalHolds]=mobileKeys.Count(f=>f.Kind!=0)+mobileButtons.Count(f=>f.Kind!=0);
                    if(channel[RecoveryField.LocalTail]>=localLimit){
                        if(replayRemaining<0)replayRemaining=replay.Count;
                        DrainReplay(deadline,ref replayRemaining);
                        if(replayRemaining==0){localLimit=-1;replayRemaining=-1;}
                    }
                    long completed=Environment.TickCount64;
                    if(!Live()){pump.ExitThread();return;}
                    if(measure)channel[RecoveryField.LastService]=completed;
                    channel[RecoveryField.Broker]=completed;
                    if(observingTurn){turn.Published=completed;turn.PublishObserved=Environment.TickCount64;}
                    wake?.Completed();
                    if(channel[RecoveryField.LocalTail]!=channel[RecoveryField.LocalHead] || replay.Count!=0)
                        continuation?.Request();
                    if(synthetic&&wake!=null){
                        channel[RecoveryField.TestWakePolls]=Interlocked.Read(ref wake.Checks);
                        channel[RecoveryField.TestWakePosts]=Interlocked.Read(ref wake.Requests);
                        channel[RecoveryField.TestWakeRuns]=Interlocked.Read(ref wake.Services);
                    }
                }catch(Exception){if(!shuttingDown){channel.Revoke(RecoveryStop.InputFault);pump.ExitThread();}}
                finally{if(!shuttingDown)FinishObservation();servicing=false;}
            }
            using var continuationLifetime=continuation=new BrokerContinuation(Service);
            using var wakeLifetime=wake=synthetic&&channel[RecoveryField.TestWakeDisabled]!=0?null:new BrokerWake(Service,synthetic);
            timer.Tick+=(_,_)=>Service();
            timer.Start();Application.Run(pump);return 0;
        }finally{
            // Revoke before unhook or cleanup. An OS call in cleanup cannot
            // re-enable suppression, and the coordinator bounds our lifetime.
            shuttingDown=true;
            channel.Revoke(RecoveryStop.Closed);
            wheelSender.RequestStop();
            if(mouseHook!=0)Native.UnhookWindowsHookEx(mouseHook);
            if(keyHook!=0)Native.UnhookWindowsHookEx(keyHook);
            GC.KeepAlive(mouse);GC.KeepAlive(keyboard);
            if(!synthetic)desktop=Native.InteractiveDesktop();
            // Evidence for automatic recovery is stricter than the manual
            // restart policy. Never infer an empty ledger from a forced exit.
            bool neutral=channel.Stop==RecoveryStop.UiExpired&&hooksReady&&desktop&&physicalHeld==0&&
                !uncertainRelease&&!shortcuts.PendingKeys&&replay.Count==0&&
                !consumedKeys.Contains(true)&&!consumedButtons.Contains(true)&&
                !localKeys.Contains(true)&&!localButtons.Contains(true)&&
                !mobileKeys.Any(f=>f.Kind!=0)&&!mobileButtons.Any(f=>f.Kind!=0)&&
                !replayKeys.Any(f=>f.Kind!=0)&&channel[RecoveryField.WheelCleanupPending]==0;
            bool cleaned=ReleaseLocalHolds();
            cleaned &= Release(replayKeys,localKeys);
            replay.Clear();
            if(cleaned)channel[RecoveryField.WheelCleanupPending]=0;
            // An entered OS call is irrevocable. Never detach it or unwind its
            // mapping into a continuing process. The coordinator verifies the
            // retained process handle and independently escalates if exit stalls.
            if(!wheelSender.JoinedWithin(50))Environment.Exit(WheelRetirementExit);
            if(neutral&&cleaned)channel[RecoveryField.NeutralExit]=1;
            channel[RecoveryField.BrokerExited]=1;
            NativeInputTiming.Current=null;
        }
    }
    internal const int WheelRetirementExit=74;
    internal const int WindowTrafficMode=6;
    private long nextFixtureWheel;
    private long nextFixtureMove;
    private int fixtureMove;

    private void SampleSynthetic()
    {
        if(channel[RecoveryField.TestBrokerMode]==WindowTrafficMode){
            long now=Environment.TickCount64;
            long traffic=channel[RecoveryField.TestTraffic];
            if(traffic==1&&now>=nextFixtureWheel){
                nextFixtureWheel=now+22;
                Handle(new(BrokerEvent.Wheel,0,120,0,0,0,0));
            }
            if(traffic is 125 or 500&&(channel[RecoveryField.Route]&1)==0){
                int interval=1000/(int)traffic;
                // A broker turn can sample several reports at high mouse rates.
                // Limit catch-up so fixture scheduling delays cannot invent traffic.
                nextFixtureMove=Math.Max(nextFixtureMove,now-31*interval);
                for(;nextFixtureMove<=now;nextFixtureMove+=interval)
                    Handle(new(BrokerEvent.Move,380+fixtureMove++%40,300,0,0,0,0));
            }else nextFixtureMove=now+1;
        }
        long request=channel[RecoveryField.TestRequest];
        if(request==channel[RecoveryField.TestReply])return;
        bool suppress=Handle(new((BrokerEvent)channel[RecoveryField.TestKind],(int)channel[RecoveryField.TestA],
            (int)channel[RecoveryField.TestB],(int)channel[RecoveryField.TestC],(int)channel[RecoveryField.TestD],0,0));
        channel[RecoveryField.TestResult]=suppress?1:0;
        if(!suppress)channel[RecoveryField.TestPasses]++;
        channel[RecoveryField.TestReply]=request;
    }
}
