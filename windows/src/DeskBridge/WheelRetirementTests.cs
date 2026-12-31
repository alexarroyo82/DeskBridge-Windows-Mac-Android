using System.Diagnostics;
using System.Text.Json;

namespace DeskBridge;

// Accessible only from explicit fixture entry with a private synthetic child.
internal static class WheelRetirementTests
{
    internal const int PendingMode=17;
    internal static void WaitInPrivateSubmission(RecoveryChannel c)
    {
        long started=Stopwatch.GetTimestamp();
        c[RecoveryField.TestTrafficDone]++;
        if(c[RecoveryField.TestTraffic]==FlightTests.CompleteWheelAfterLease){
            // Only the Flight Recorder fixture selects this mode. Exercise the real lease,
            // then allow this exact private wheel call to return without a host round trip.
            while(true){
                var stop=c.Stop;
                if(stop==RecoveryStop.BrokerExpired && Stopwatch.GetElapsedTime(started).TotalMilliseconds>=RecoveryChannel.LeaseMs)return;
                if(stop!=RecoveryStop.None && stop!=RecoveryStop.BrokerExpired)
                    throw new InvalidOperationException("Controlled wheel wait was interrupted before lease expiry");
                Thread.Sleep(2);
            }
        }
        while(c[RecoveryField.TestTraffic]<=0)Thread.Sleep(2);
    }

    internal static int Run(string report)
    {
        var cases=new List<object>();
        try{
            foreach(string scenario in new[]{"normal","return-after-retirement","never-return-manual","never-return-lease","blocked-owned-cleanup"}){
                var session=new RecoverySession(true);
                var c=session.Channel;
                void Wait(Func<bool> condition){
                    long begin=Environment.TickCount64;
                    while(!condition()){
                        if(Environment.TickCount64-begin>6500)throw new TimeoutException(scenario);
                        session.Pulse();Thread.Sleep(2);
                    }
                }
                void Require(bool result,string check){if(!result)throw new InvalidOperationException(scenario+" "+check);}
                try {
                    Wait(()=>c[RecoveryField.Broker]>0);
                    using var broker=Process.GetProcessById(checked((int)c[RecoveryField.BrokerPid]));
                    _=broker.SafeHandle;
                    Require(RecoveryChannel.CreationTime(broker)==c[RecoveryField.BrokerCreated],"process identity");
                    c[RecoveryField.Features]=PhysicalInputOwner.Enabled;
                    c[RecoveryField.Route]=2;
                    void Put(BrokerEvent kind,int code,int delta=0){
                        Require(c.Write(new(kind,code,delta,0,kind==BrokerEvent.Wheel?0:BrokerFrame.Down,2,Environment.TickCount64),true),"private enqueue");
                    }
                    Put(BrokerEvent.Button,1);Put(BrokerEvent.Key,17);
                    Wait(()=>c[RecoveryField.TestLocalHolds]==2);
                    if(scenario!="normal")c[RecoveryField.TestBrokerMode]=PendingMode;
                    Put(BrokerEvent.Wheel,0,48);
                    Wait(()=>scenario=="normal"?c[RecoveryField.TestApplied]==3:c[RecoveryField.TestTrafficDone]==1);
                    if(scenario!="normal")Put(BrokerEvent.Wheel,0,-48);
                    bool blockedCleanup=scenario=="blocked-owned-cleanup";
                    if(blockedCleanup)c[RecoveryField.TestTraffic]=-1;
                    long start=Environment.TickCount64;
                    Require(RecoveryChannel.Wait(broker)!=0&&!session.Finished,"old generation still outstanding");
                    if(scenario=="never-return-lease")Wait(()=>c.Stop!=RecoveryStop.None);
                    else session.Revoke(RecoveryStop.Manual);
                    if(scenario=="return-after-retirement")c[RecoveryField.TestTraffic]=1;
                    Wait(()=>session.Shutdown.IsCompleted);
                    bool signaled=RecoveryChannel.Wait(broker)==0;
                    long elapsed=Environment.TickCount64-start,applied=c[RecoveryField.TestApplied];
                    int code=broker.ExitCode;
                    bool stuck=blockedCleanup||scenario.StartsWith("never-return",StringComparison.Ordinal);
                    Require(signaled&&session.Finished&&c[RecoveryField.SignaledAt]>0&&elapsed<3500,"verified bounded exit");
                    if(blockedCleanup)Require(c[RecoveryField.BrokerExited]==2 && !session.CanReplace && code!=0,"independent force and refusal to rearm");
                    else Require(code==(stuck?PhysicalInputOwner.WheelRetirementExit:0)&&session.CanReplace,"bounded broker exit code "+code);
                    Require(c.Stop==(scenario=="never-return-lease"?RecoveryStop.BrokerExpired:RecoveryStop.Manual),"first cause");
                    if(blockedCleanup)Require(applied==2&&c[RecoveryField.WheelCleanupPending]!=0,"no invented release");
                    else Require(c[RecoveryField.TestLocalHolds]==0 && applied==(stuck?4:5),"owned releases and no late submit");
                    Require(c[RecoveryField.TestTrafficDone]==(scenario=="normal"?0:1),"single wheel admitted");
                    cases.Add(new{scenario,elapsed,code,signaled,applied,reason=c.Stop.ToString(),heldAfter=c[RecoveryField.TestLocalHolds],canReplace=session.CanReplace});
                }finally{session.Revoke(RecoveryStop.Manual);session.ScheduleDispose();}
            }
            File.WriteAllText(report,JsonSerializer.Serialize(new{cases}));return 0;
        }catch(Exception e){File.WriteAllText(report,JsonSerializer.Serialize(new{cases,error=e.ToString()}));return 1;}
    }
}
