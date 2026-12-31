using System.ComponentModel;

using System.Collections.Concurrent;

using System.Diagnostics;

using DeskBridge.Core;



namespace DeskBridge;



// Host-side lifetime. The transport reads only managed lease fields, so a

// retired peer cannot race unmapping by calling a retained lease delegate.

internal sealed class RecoverySession

{

    internal readonly RecoveryChannel Channel=new();
    internal readonly WheelLease Wheels;

    private readonly long started=Environment.TickCount64;
    private readonly int ownerTid=FlightRecorder.GetCurrentThreadId();

    private long ui,coordinator,broker;

    private int stopped;

    private int released;

    private long lastSampledExpiredWheels;

    internal void ReportExpiredWheels(bool final)

    {

        long count=Channel[RecoveryField.ExpiredLocalWheels];

        if(count==0 || (!final && Interlocked.Exchange(ref lastSampledExpiredWheels,count)==count))return;

        FlightRecorder.Note(FlightId.LocalWheelExpiry,Channel[RecoveryField.BrokerPid],count,Channel[RecoveryField.MaxExpiredWheelAge],final?1:0);

    }

    private readonly ConcurrentDictionary<PeerConnection,byte> peers=new();

    private readonly CancellationTokenSource ended=new();

    internal CancellationToken Token=>ended.Token;

    internal readonly Task Shutdown;

    private readonly Func<bool>? permit;

    internal RecoverySession(bool synthetic,Func<bool>? permit=null,string? ledger=null,Action<RecoveryChannel>? fixtureSetup=null)

    {

        Wheels=new(Channel);
        this.permit=permit;Channel[RecoveryField.FlightEnabled]=FlightRecorder.Current is null?0:1;

        if(fixtureSetup!=null){

            if(!synthetic)throw new ArgumentException("Synthetic recovery required");

            fixtureSetup(Channel);

        }

        Pulse();

        Shutdown=Task.Run(()=>Watch(synthetic,ledger));

    }



    private RecoveryStop LeaseFailure(out long sampledBroker)

    {

        long now=Environment.TickCount64;

        sampledBroker=0;

        if(Volatile.Read(ref stopped)!=0)return RecoveryStop.Closed;

        if(permit?.Invoke()==false)return RecoveryStop.Manual;

        if(!RecoveryChannel.Fresh(Volatile.Read(ref ui),now))return RecoveryStop.UiExpired;

        if(now-started<RecoveryChannel.BootstrapMs)return RecoveryStop.None;

        if(!RecoveryChannel.Fresh(Volatile.Read(ref coordinator),now))return RecoveryStop.CoordinatorExpired;

        sampledBroker=Volatile.Read(ref broker);

        return RecoveryChannel.Fresh(sampledBroker,now)?RecoveryStop.None:RecoveryStop.BrokerExpired;

    }

    internal bool Live()=>LeaseFailure(out _)==RecoveryStop.None;



    internal void FinishInputPump()

    {

        RecoveryStop reason=LeaseFailure(out long sampledBroker);

        if(reason==RecoveryStop.None)Pulse();

        else if(reason==RecoveryStop.BrokerExpired)Revoke(reason,StopObserver.HostPulseExpired,sampledBroker);

        else if(reason!=RecoveryStop.Closed)Revoke(reason); // A stop already in progress owns its first-writer record.

    }

    internal void Pulse()

    {

        long now=Environment.TickCount64;

        Channel[RecoveryField.Ui]=now;

        Volatile.Write(ref ui,now);

    }

    internal void Revoke(RecoveryStop reason,StopObserver? witness=null,long? observedPulse=null)

    {

        Volatile.Write(ref stopped,1);

        Channel.Revoke(reason,witness,observedPulse);

    }

    internal bool Finished=>Shutdown.IsCompleted&&Volatile.Read(ref released)!=0;
    internal bool CanReplace=>Finished && Channel[RecoveryField.WheelCleanupPending]==0;
    internal Func<bool>? OriginalPermit=>permit;
    internal bool CleanUiExit=>CanReplace&&Shutdown.IsCompletedSuccessfully&&Channel.Stop==RecoveryStop.UiExpired&&
        Channel[RecoveryField.BrokerExited]==1&&Channel[RecoveryField.BrokerExitCode]==0&&
        Channel[RecoveryField.NeutralExit]==1&&Channel[RecoveryField.PhysicalHeld]==0&&
        Channel.NeutralRings()&&peers.IsEmpty&&permit?.Invoke()!=false;

    internal bool Operational=>Volatile.Read(ref broker)!=0&&Live();



    private async Task Watch(bool synthetic,string? ledger)

    {

        long turnCursor=0,nextHealth=0,lastLatency=0;

        bool record=Channel[RecoveryField.FlightEnabled]!=0;

        var trialReader=new NativeTrialReader();

        void FlushTurn(){

            if(record){
                trialReader.Flush(Channel);
                long seq=Channel[RecoveryField.LatencySeq];
                if(seq!=lastLatency && (seq&1)==0){
                    long count=Channel[RecoveryField.LatencyCalls],peak=Channel[RecoveryField.LatencyPeak];
                    Thread.MemoryBarrier();
                    if(seq==Channel[RecoveryField.LatencySeq]){
                        FlightRecorder.Note(FlightId.LocalLatency,Channel[RecoveryField.BrokerPid],Channel[RecoveryField.BrokerCreated],count,peak);
                        lastLatency=seq;
                    }
                }
            }

            if(record&&Channel.ReadTurn(ref turnCursor,out var completed))

                completed.Record(Channel[RecoveryField.BrokerPid],Channel[RecoveryField.BrokerCreated],turnCursor/2);

        }

        Process? child=null;

        try {

            child=Channel.Launch("--recovery-coordinator",synthetic,

                ledger is null?null:process=>GenerationLedger.Add(ledger,process,"coordinator"),ledger,quiet:permit is not null&&!synthetic);

            while(Channel.Stop==RecoveryStop.None){

                long now=Environment.TickCount64;

                long counter=Channel[RecoveryField.Coordinator],input=Channel[RecoveryField.Broker];

                Volatile.Write(ref coordinator,counter);Volatile.Write(ref broker,input);

                if(permit?.Invoke()==false)Revoke(RecoveryStop.Manual);

                else if(RecoveryChannel.Exited(child)||((counter!=0||now-started>=RecoveryChannel.BootstrapMs)&&!RecoveryChannel.Fresh(counter,now)))Revoke(RecoveryStop.CoordinatorExpired);

                else if(!RecoveryChannel.Fresh(Volatile.Read(ref ui),now))Revoke(RecoveryStop.UiExpired);

                else if((input!=0||now-started>=RecoveryChannel.BootstrapMs)&&!RecoveryChannel.Fresh(input,now))Revoke(RecoveryStop.BrokerExpired,StopObserver.HostPulseExpired,input);

                FlushTurn();

                if(record && now>=nextHealth && Channel[RecoveryField.BrokerPid]>0){

                    nextHealth=now+2000;

                    FlightRecorder.Note(FlightId.BrokerHealth,Channel[RecoveryField.BrokerPid],Channel[RecoveryField.BrokerCreated],

                        input==0?-1:now-input,Channel[RecoveryField.TrialSuppressed]);

                }

                if(Channel.Stop==RecoveryStop.None)await Task.Delay(20).ConfigureAwait(false);

            }

        }catch(Exception e) when(e is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException) {

            Revoke(RecoveryStop.InputFault);

        }finally{

            Volatile.Write(ref stopped,1);

            FlightRecorder.Note(FlightId.Broker,(long)Channel.Stop,Channel[RecoveryField.PhysicalHead]-Channel[RecoveryField.PhysicalTail],Channel[RecoveryField.HookStarted],Channel[RecoveryField.FrameAge]);

            if(Channel.Stop==RecoveryStop.UiExpired)FlightRecorder.Current?.UiExpiry(ownerTid,Channel[RecoveryField.Stop],Channel[RecoveryField.Ui]);
            // Retirement only marks the run and queues socket disposal. It

            // never waits for an IO or UI callback.

            foreach(var peer in peers.Keys)peer.Retire();

            _=ended.CancelAsync();

            if(child is null)Volatile.Write(ref released,1);

            else {

                long deadline=Environment.TickCount64+3000;

                while(!RecoveryChannel.Exited(child)&&Environment.TickCount64<deadline)

                    await Task.Delay(25).ConfigureAwait(false);

                // The coordinator writes SignaledAt only after a zero-time wait
                // on its retained broker handle succeeds. A broker's own cleanup
                // flag alone cannot authorize a replacement generation.
                if(RecoveryChannel.Exited(child)&&Channel[RecoveryField.SignaledAt]>0)Volatile.Write(ref released,1);

                child.Dispose();

            }

            if(Channel[RecoveryField.FlightEnabled]!=0){

                FlushTurn();

                long open=Channel[RecoveryField.OpenTurnEntry];

                if(open!=0)FlightRecorder.Note(FlightId.TurnIncomplete,Channel[RecoveryField.BrokerPid],Channel[RecoveryField.BrokerCreated],open,Channel[RecoveryField.OpenTurnPriorPulse]);

                ReportExpiredWheels(true);

                long pid=Channel[RecoveryField.BrokerPid],decision=Channel[RecoveryField.Stop];

                FlightRecorder.Note(FlightId.BrokerDecision,pid,Channel[RecoveryField.BrokerCreated],decision,Channel[RecoveryField.DecisionReady]);

                if(Channel[RecoveryField.DecisionReady]!=0){

                    FlightRecorder.Note(FlightId.BrokerProgress,pid,Channel[RecoveryField.DecisionPulse],Channel[RecoveryField.DecisionService],Channel[RecoveryField.DecisionPhase]);

                    FlightRecorder.Note(FlightId.BrokerNative,pid,Channel[RecoveryField.DecisionNative],Channel[RecoveryField.DecisionInjection],Channel[RecoveryField.DecisionHook]);

                    FlightRecorder.Note(FlightId.BrokerLocalQueue,pid,Channel[RecoveryField.DecisionDepth],Channel[RecoveryField.DecisionOldest],decision>>16);

                }

                FlightRecorder.Note(FlightId.BrokerHandle,pid,Channel[RecoveryField.FirstHandle],Channel[RecoveryField.SignaledAt],Channel[RecoveryField.BrokerExitCode]);

            }

        }

    }

    internal void ScheduleDispose()=>_=Shutdown.ContinueWith(_=>{Wheels.Close();Channel.Dispose();},TaskScheduler.Default);

    internal bool Track(PeerConnection peer)

    {

        peers.TryAdd(peer,0);

        if(Live())return true;

        Untrack(peer);peer.Retire();return false;

    }

    internal void Untrack(PeerConnection peer)=>peers.TryRemove(peer,out _);

    internal bool Local(Packet packet,long route, MobileControllerSession? controller=null)

    {

        if(!Live()||Channel.Stop!=RecoveryStop.None)return false;

        BrokerEvent kind=packet.Kind switch {"key"=>BrokerEvent.Key,"button"=>BrokerEvent.Button,"wheel"=>BrokerEvent.Wheel,_=>0};

        int flags=(packet.Down?BrokerFrame.Down:0)|(packet.Flags==1?BrokerFrame.Extended:0);

        var frame=new BrokerFrame(kind,packet.Code,kind==BrokerEvent.Wheel?packet.Data:packet.Scan,0,flags,route,Environment.TickCount64);
        // The lease can retire between session admission and wheel enqueue. A
        // fenced wheel has no held state; only a real ring failure faults sharing.
        if(kind==BrokerEvent.Wheel&&controller!=null)return controller.Retired||Wheels.Write(controller,frame)!=WheelAdmission.Unavailable;
        return kind!=0&&Channel.Write(frame,true);

    }

}



internal static class RecoveryCoordinator

{

    internal static int Run(RecoveryChannel channel,bool synthetic,bool quiet=false,string? ledger=null)

    {

        using var app=new ApplicationContext();

        channel.Observer=StopObserver.Coordinator;

        using var self=Process.GetCurrentProcess();channel[RecoveryField.CoordPid]=self.Id;channel[RecoveryField.CoordCreated]=self.StartTime.ToUniversalTime().ToFileTimeUtc();

        using var menu=synthetic||quiet?null:new ContextMenuStrip();

        using var tray=synthetic||quiet?null:new NotifyIcon{Text="DeskBridge · Stop Sharing",Icon=SystemIcons.Warning,ContextMenuStrip=menu};

        void StopSharing()=>channel.Revoke(RecoveryStop.Manual);

        menu?.Items.Add("Stop Sharing",null,(_,_)=>StopSharing());

        if(tray is not null)tray.Visible=true;



        channel[RecoveryField.Coordinator]=Environment.TickCount64;

        using var broker=channel.Launch("--recovery-broker",synthetic,ledger is null?null:process=>GenerationLedger.Add(ledger,process,"broker"));

        channel[RecoveryField.BrokerPid]=broker.Id;

        long created=RecoveryChannel.CreationTime(broker);

        if(created!=0)channel[RecoveryField.BrokerCreated]=created;

        using var pulse=new System.Windows.Forms.Timer{Interval=25};

        long began=Environment.TickCount64, revocation=0;

        Task<bool>? terminating=null;

        pulse.Tick+=(_,_)=>{

            long now=Environment.TickCount64;

            channel[RecoveryField.Coordinator]=now;

            if(synthetic&&channel[RecoveryField.TestStop]!=0)StopSharing();

            var wait=RecoveryChannel.Wait(broker);

            if(wait==0){

                channel.Revoke(RecoveryStop.BrokerExpired,StopObserver.CoordinatorSawExit);

                if(channel[RecoveryField.FirstHandle]==0)channel[RecoveryField.FirstHandle]=(now<<8)|1;

                channel[RecoveryField.SignaledAt]=now;

                channel[RecoveryField.BrokerExitCode]=RecoveryChannel.ObservedExitCode(broker);

                channel[RecoveryField.BrokerExited]=terminating is null?1:2;

                app.ExitThread();return;

            }

            if(!RecoveryChannel.Fresh(channel[RecoveryField.Ui],now))channel.Revoke(RecoveryStop.UiExpired);

            long last=channel[RecoveryField.Broker];

            if((last!=0||now-began>=RecoveryChannel.BootstrapMs)&&!RecoveryChannel.Fresh(last,now))channel.Revoke(RecoveryStop.BrokerExpired,StopObserver.CoordinatorPulseExpired,last);

            if(channel.Stop==RecoveryStop.None)return;

            if(channel[RecoveryField.FirstHandle]==0)channel[RecoveryField.FirstHandle]=(now<<8)|(wait==258?2L:3L);

            if(revocation==0)revocation=now;

            if(now-revocation>=350&&terminating is null)

                terminating=Task.Run(()=>RecoveryChannel.TerminateOwnedBroker(broker));

            if(now-revocation>=1800){

                if(tray is not null)tray.Text="DeskBridge stopped · Windows is retiring the input owner";

                else if(synthetic)app.ExitThread();

            }

        };

        pulse.Start();Application.Run(app);return 0;

    }

}

