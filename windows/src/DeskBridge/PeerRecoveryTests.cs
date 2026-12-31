using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private static void ExerciseRestart(string root,string mode,Node host,Node client,RecoveryChannel? supervisor)
    {
        var hub=host.Controller.HostForTest;
        var first=hub.RecoveryForTest!;
        var wire=hub.Surface.Connection!;
        var endpoint=(client.Config.Host,client.Config.Port,client.Config.PairingCode);
        var listener=(host.Config.Port,host.Config.PairingCode);
        bool checkProfile=mode is "recover-missing" or "recover-released";
        if(checkProfile){
            client.Config.TestFolder=Path.Combine(root,"endpoint");
            host.Config.TestFolder=Path.Combine(root,"listener");
            client.Config.Save();host.Config.Save();
        }
        var channel=first.Channel;
        var pid=channel[RecoveryField.BrokerPid];
        if(mode is "recover-ui" or "recover-wire" or "recover-released")Pump(hub.RouteFixtureGrant(hub.Surface));
        long epoch=hub.Surface.FilesEpoch;
        var oldFile=hub.Surface.FileGrant;
        Expect(client.InputLedger.Active&&pid>0,"Initial route not active");
        long started=Environment.TickCount64;
        void Report(string outcome){
            if(checkProfile){
                var saved=Settings.LoadFrom(client.Config.TestFolder!);
                var local=Settings.LoadFrom(host.Config.TestFolder!);
                Expect((saved.Host,saved.Port,saved.PairingCode)==endpoint&&
                    (client.Config.Host,client.Config.Port,client.Config.PairingCode)==endpoint&&
                    (host.Config.Port,host.Config.PairingCode)==listener&&(local.Port,local.PairingCode)==listener,
                    "Connection changed across recovery");
            }

            File.WriteAllText(Path.Combine(root,"recovery.json"),JsonSerializer.Serialize(new{
                mode,outcome,priorPid=pid,priorWire=wire.DiagnosticId,priorStopped=first.Shutdown.IsCompletedSuccessfully,
                nextWire=hub.Surface.Connection?.DiagnosticId,refreshed=hub.Surface.FilesEpoch>epoch,
                grantEnded=oldFile?.Completion.IsCompletedSuccessfully,grantLost=hub.Surface.FileGrant==null,
                newBroker=hub.RecoveryForTest!=first,oldConnected=wire.Connected,
                input=client.InputLedger.Active,held=client.InputLedger.PendingRelease,elapsed=Environment.TickCount64-started}));
        }
        if(mode is "recover-projection" or "recover-projection-order"){
            ProjectionRelease(root,host,client,mode=="recover-projection-order");
            Report("original route reentered");return;
        }
        if(mode=="recover-proof"){
            CheckReceipts(root,host,wire);
            Report("proof checks");return;
        }
        if(mode is "recover-released" or "recover-crossed" or "recover-afterlock" or "recover-newhold" or
            "recover-missing" or "recover-legacy" or "recover-rapid"){
            Expect(hub.Surface.ReceiptCapable,"Missing Surface negotiation");
            if(mode=="recover-legacy")hub.Surface.ReceiptCapable=false;
            void Frame(BrokerEvent kind,int code,bool down)=>Expect(channel.Write(new(kind,code,0,0,
                BrokerFrame.Forwarded|(down?BrokerFrame.Down:0),channel[RecoveryField.Route],Environment.TickCount64)),"Queue refused transition");
            Frame(BrokerEvent.Button,1,true);Frame(BrokerEvent.Button,1,false);
            Frame(BrokerEvent.Key,162,true);Frame(BrokerEvent.Key,65,true);Frame(BrokerEvent.Key,65,false);Frame(BrokerEvent.Key,162,false);
            PumpUntil(()=>client.InputEvents.Count(e=>e.Kind=="key")==4&&!client.InputLedger.PendingRelease);
            PumpFor(350);
            Expect(client.InputEvents.Where(e=>e.Kind=="mouse").Select(e=>e.Flags).SequenceEqual(new[]{2,4})&&
                client.InputEvents.Where(e=>e.Kind=="key").Select(e=>(e.Code,e.Down)).SequenceEqual(new[]{(162,true),(65,true),(65,false),(162,false)})&&
                hub.RouterForTest!.NeutralForRestart&&wire.Connected&&!client.InputLedger.PendingRelease,"Click or chord failed");
            Console.WriteLine("Click and modifier chord processed and released, Host and receiver neutral");
            Expect(hub.RemoteReleaseVerified==(mode!="recover-legacy"),"Missing release proof or legacy auto-approval");
            if(mode=="recover-crossed"){
                hub.RouterForTest!.ReturnLocal();
                PumpUntil(()=>!client.InputLedger.Active);
                Expect(!hub.RouterForTest.Remote&&hub.RemoteReleaseVerified,"Verified release lost on return");
            }
            if(mode is "recover-newhold" or "recover-missing"){
                Frame(BrokerEvent.Button,1,true);
                PumpUntil(()=>client.InputLedger.PendingRelease);
                Expect(!hub.RemoteReleaseVerified,"Old proof survived a new press");
                if(mode=="recover-missing"){
                    // The real receiver still processes the up. Lose only the
                    // proof by invalidating its ordered receipt context first.
                    var receiver=typeof(Controller).GetField("receiver",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(client.Controller)!;
                    lock(receiver)((ReceiverReceipts)typeof(Controller).GetField("receipts",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(client.Controller)!).EndRoute();
                    Frame(BrokerEvent.Button,1,false);
                    PumpUntil(()=>!client.InputLedger.PendingRelease&&hub.RouterForTest!.NeutralForRestart);
                    PumpFor(350);
                    Expect(!hub.RemoteReleaseVerified&&wire.Connected,"Unacknowledged release trusted");
                }
            }
            if(mode=="recover-rapid"){
                int begin=client.InputEvents.Count;
                for(int i=0;i<36;i++){
                    Frame(BrokerEvent.Button,1,true);Frame(BrokerEvent.Button,1,false);
                    Frame(BrokerEvent.Key,65,true);Frame(BrokerEvent.Key,65,false);
                    PumpFor(35);
                }
                PumpUntil(()=>hub.RemoteReleaseVerified&&client.InputEvents.Count==begin+144);
                var events=client.InputEvents.Skip(begin).ToArray();
                Expect(Enumerable.Range(0,36).All(i=>events[4*i].Flags==2&&events[4*i+1].Flags==4&&
                    events[4*i+2] is {Kind:"key",Down:true}&&events[4*i+3] is {Kind:"key",Down:false})&&
                    !client.InputLedger.PendingRelease&&hub.Surface.Connection==wire,"Rapid transitions lost or reordered");
            }
        }
        if(mode=="recover-limit"){
            for(int attempt=0;attempt<=6;attempt++){
                var stale=hub.Surface.Connection!;
                stale.Retire();
                if(attempt<6)PumpUntil(()=>hub.Surface.Available&&hub.Surface.Connection!=stale);
                else PumpUntil(()=>!client.Controller.Started);
            }
            PumpFor(700);
            Expect(!hub.Surface.Available&&!client.InputLedger.Active&&hub.RecoveryForTest==first&&first.Operational,"Unbounded reconnect");
            Report("client limit");return;
        }
        if(mode is "recover-wire" or "recover-clientlock" or "recover-auth"){
            Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1,Down=true}),"Button admission");
            PumpUntil(()=>client.InputLedger.PendingRelease);
            if(mode=="recover-clientlock")client.TestDesktop=()=>false;
            if(mode=="recover-auth")host.Config.PairingCode=host.Config.MacPairingCode;
            if(mode=="recover-auth"){
                // Re-open the disposable listener with a different credential.
                hub.Connect();
            }else wire.Retire();
            PumpUntil(()=>!client.InputLedger.PendingRelease&&!wire.Connected);
            if(mode!="recover-wire"){
                PumpUntil(()=>!client.Controller.Started);
                PumpFor(800);
                Expect(!hub.Surface.Available&&!client.InputLedger.Active,"Unexpected client rearm");
                Report("client stopped");return;
            }
        }else{
            if(mode=="recover-pending"){
                // Simulate a button transition still queued when UI progress stops.
                Expect(channel.Write(new(BrokerEvent.Button,1,0,0,BrokerFrame.Down|BrokerFrame.Forwarded,
                    channel[RecoveryField.Route],Environment.TickCount64)),"Queue full");
            }
            void Expire(RecoveryChannel ch){
                Expect(SpinWait.SpinUntil(()=>ch.Stop!=RecoveryStop.None,2200)&&ch.Stop==RecoveryStop.UiExpired,"UI lease did not expire");
            }
            if(mode=="recover-manual")first.Revoke(RecoveryStop.Manual);
            else Expire(channel);
            if(mode is "recover-lock" or "recover-afterlock")host.TestDesktop=()=>false;
            if(supervisor!=null){
                PumpUntil(()=>hub.Paused);
                supervisor[RecoveryField.LifeStopSharing]++;
            }
            if(mode=="recover-stop"){
                PumpUntil(()=>hub.Paused);
                hub.Disconnect();
            }
            if(mode is "recover-stop" or "recover-manual" or "recover-lock" or "recover-pending" or "recover-supervisor"
                or "recover-afterlock" or "recover-newhold" or "recover-missing" or "recover-legacy"){
                PumpUntil(()=>first.Shutdown.IsCompleted&&!wire.Connected&&!client.InputLedger.Active);
                PumpFor(1600);
                Expect(!hub.Started&&hub.RecoveryForTest==first&&!hub.Surface.Available&&!client.InputLedger.PendingRelease,"Restart failed closed test");
                if(mode=="recover-newhold")Expect(client.InputEvents.Count(e=>e.Kind=="mouse"&&e.Flags==4)==2,"Missing button cleanup");
                Report("host stopped");return;
            }
        }
        if(mode=="recover-released"){
            PumpUntil(()=>first.Shutdown.IsCompleted);
            PumpFor(1800);
            if(hub.RecoveryForTest==first&&!hub.Started){
                Report("manual Connect required");
                throw new InvalidOperationException("Neutral click and chord still prevent automatic recovery");
            }
        }
        PumpUntil(()=>hub.Surface.Available&&hub.Surface.Connection!=wire&&hub.RecoveryForTest?.Operational==true);
        var next=hub.RecoveryForTest!;
        Expect(hub.Surface.FilesEpoch>epoch&&!wire.Connected&&!client.InputLedger.Active&&!client.InputLedger.PendingRelease&&
            (oldFile==null||oldFile.Completion.IsCompletedSuccessfully)&&hub.Surface.FileGrant==null&&!hub.RouterForTest!.Remote,"Old peer, grant or route survived");
        if(mode=="recover-wire")Expect(first==next,"Wire loss restarted broker");
        else Expect(first!=next&&first.Shutdown.IsCompletedSuccessfully,"Replacement preceded shutdown");
        var nextChannel=next.Channel;
        PumpFor(360);
        void Move(int x,int y){
            long route=nextChannel[RecoveryField.Route];
            Expect(nextChannel.Write(new(BrokerEvent.Move,x,y,0,0,route,Environment.TickCount64)),"Fresh queue refused movement");
        }
        Move(2,500);Move(0,500);PumpUntil(()=>client.InputLedger.Active);
        Expect(hub.RouterForTest!.Remote&&hub.Surface.Available,"Fresh route failed");
        if(mode is "recover-released" or "recover-crossed" or "recover-rapid"){
            int start=client.InputEvents.Count;
            Expect(client.InputEvents.Count(e=>e.Kind=="key")== (mode=="recover-rapid"?76:4)&&
                client.InputEvents.Count(e=>e.Kind=="mouse")== (mode=="recover-rapid"?74:2),"Old transitions replayed");
            Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=66,Down=true}),"Fresh press");
            PumpUntil(()=>client.InputLedger.PendingRelease);
            Expect(!hub.RemoteReleaseVerified,"Fresh connection inherited proof");
            Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=66,Down=false}),"Fresh up");
            PumpUntil(()=>hub.RemoteReleaseVerified&&!client.InputLedger.PendingRelease);
            Expect(client.InputEvents.Skip(start).Where(p=>p.Kind=="key").Select(p=>p.Down).SequenceEqual(new[]{true,false}),"Fresh key ordering");
        }
        if(mode=="recover-budget"){
            PumpFor(300);
            Expect(SpinWait.SpinUntil(()=>nextChannel.Stop!=RecoveryStop.None,2200)&&nextChannel.Stop==RecoveryStop.UiExpired,"Second lease");
            PumpUntil(()=>next.Shutdown.IsCompleted&&!client.InputLedger.Active);
            PumpFor(1500);
            Expect(!hub.Started&&hub.RecoveryForTest==next,"Repeated automatic restart");
            Report("one recovery only");return;
        }
        Report("fresh route");
    }
}
