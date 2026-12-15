using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunPhysicalExpiry(string output)
    {
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(output);
        var results=new List<object>();
        int failed=0;
        foreach(var (name,kind,local,retired,statefulNext,validTime,keepSharing) in new[]{
            ("Expired local move cannot enter a remote portal",BrokerEvent.Move,true,false,false,true,true),
            ("Expired remote move leaves drag and peer intact",BrokerEvent.Move,false,false,false,true,true),
            ("Expired remote wheel leaves drag and peer intact",BrokerEvent.Wheel,false,false,false,true,true),
            ("Expired retired move cannot reach the active peer",BrokerEvent.Move,false,true,false,true,true),
            ("Expired retired wheel cannot reach the active peer",BrokerEvent.Wheel,false,true,false,true,true),
            ("Expired remote key release stops and cleans up",BrokerEvent.Key,false,false,false,true,false),
            ("Expired remote button release stops and cleans up",BrokerEvent.Button,false,false,false,true,false),
            ("Expired local key release still fails closed",BrokerEvent.Key,true,false,false,true,false),
            ("Expired retired key release still fails closed",BrokerEvent.Key,false,true,false,true,false),
            ("Expired retired button release still fails closed",BrokerEvent.Button,false,true,false,true,false),
            ("Expired shortcut still fails closed",BrokerEvent.Shortcut,false,true,false,true,false),
            ("An expired wheel cannot hide the next expired release",BrokerEvent.Wheel,false,false,true,true,false),
            ("Invalid timestamp on a move still fails closed",BrokerEvent.Move,false,false,false,false,false)
        }){
            try{
                string root=Path.Combine(output,"expiry-"+results.Count);
                Vec cursor=new(400,300);
                int warps=0;
                using var host=new Node("Host",Path.Combine(root,"host"),false,recovery:true,
                    input:new(){Hooks=false,Cursor=()=>cursor,Warp=point=>{cursor=point;warps++;},Local=_=>{}});
                using var client=new Node("Client",Path.Combine(root,"client"),false);
                SetUpHost(host);
                bool checkAllPeers=keepSharing&&kind==BrokerEvent.Wheel&&!local&&!retired;
                host.Config.MobileEnabled=checkAllPeers;
                client.Config.Host="127.0.0.1";
                client.Config.Port=host.Config.Port;
                client.Config.PairingCode=host.Config.PairingCode;
                host.Controller.Connect();client.Controller.Connect();
                var hub=host.Controller.HostForTest;
                PumpUntil(()=>hub.Surface.Available&&hub.RecoveryForTest?.Operational==true);
                var original=hub.Surface.Connection;
                var broker=hub.RecoveryForTest!;
                var channel=broker.Channel;
                using var mac=checkAllPeers?new StrictMac(host):null;
                using var phone=checkAllPeers?ConnectQualificationPhone(host):null;
                if(checkAllPeers){
                    PumpUntil(()=>hub.Mac.Available);
                    Pump(hub.FixtureGrantSurface().ContinueWith(t=>{t.GetAwaiter().GetResult();return true;},TaskScheduler.Default));
                    PumpUntil(()=>client.Controller.HasFileOffer);
                }
                var macPeer=hub.Mac.Connection;
                var grant=hub.Surface.FileGrant;
                var mobileField=typeof(HostEngine).GetField("mobile",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                var mobilePeer=checkAllPeers?mobileField.GetValue(hub):null;
                using var fileChannel=checkAllPeers?Pump(client.Controller.FixtureFileClient()):null;
                long priorRoute=channel[RecoveryField.Route];
                if(!local){
                    hub.RouterForTest!.RelativeMove(-900,0);
                    PumpUntil(()=>(channel[RecoveryField.Route]&1)!=0&&client.InputLedger.Active);
                    Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=162,Down=true})&&
                           hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1,Down=true}),"Receiver holds did not queue.");
                    PumpUntil(()=>client.InputEvents.Any(e=>e.Kind=="key"&&e.Code==162&&e.Down)&&
                                  client.InputEvents.Any(e=>e.Kind=="mouse"&&e.Flags==2));
                }
                long current=channel[RecoveryField.Route];
                Expect(((current&1)==0)==local&&(!retired||priorRoute!=current),"The test did not establish the expected route.");
                int initial=client.InputEvents.Count;
                int initialWarps=warps;
                long timestamp=validTime?Environment.TickCount64-RecoveryChannel.EventMs-30:0;
                var portal=hub.RouterForTest!.Portals.First(p=>p.Target==DeviceSlots.Surface);
                int x=kind switch{BrokerEvent.Move=>0,BrokerEvent.Key=>162,BrokerEvent.Wheel=>0,_=>1};
                int y=kind==BrokerEvent.Move?(int)(portal.Local.Bounds.Y+(portal.Start+portal.End)/2-portal.LocalMap.Y):120;
                int flags=local?0:BrokerFrame.Forwarded;
                // The synthetic broker is idle. Place one controlled event at
                // the real ring ingress, without competing with a writer.
                Expect(channel.Write(new(kind,x,y,0,flags,retired?priorRoute:current,timestamp)),
                    "The expired frame could not be queued.");
                if(statefulNext)Expect(channel.Write(new(BrokerEvent.Key,162,0,0,flags,current,timestamp)),
                    "The expired successor could not be queued.");
                PumpUntil(()=>channel[RecoveryField.PhysicalHead]==channel[RecoveryField.PhysicalTail]||channel.Stop!=RecoveryStop.None);
                PumpFor(120);
                bool same=ReferenceEquals(hub.Surface.Connection,original)&&broker.Operational&&client.Controller.Connected;
                bool heldAtDecision=client.InputLedger.PendingRelease;
                var reason=channel.Stop;
                if(keepSharing){
                    Expect(same&&heldAtDecision==!local&&client.InputEvents.Count==initial&&warps==initialWarps&&
                        channel[RecoveryField.Route]==current,"Expired movement or wheel changed the session, route or input. Reason "+reason);
                    if(kind==BrokerEvent.Move&&!retired){
                        Expect(channel.Write(new(BrokerEvent.Move,x,y,0,flags,current,Environment.TickCount64)),
                            "Couldn't queue the fresh position after the discarded sample.");
                        PumpUntil(()=>channel[RecoveryField.PhysicalHead]==channel[RecoveryField.PhysicalTail]);
                        PumpFor(50);
                        Expect(channel[RecoveryField.Route]==current&&client.InputEvents.Count==initial,
                            "The first fresh position replayed a stale delta or activated a portal.");
                    }
                    if(!local){
                        Expect(channel.Write(new(BrokerEvent.Wheel,0,120,0,flags,current,Environment.TickCount64)),
                            "Couldn't queue a fresh wheel after discarding an expired sample.");
                        PumpUntil(()=>client.InputEvents.Count>initial);
                        Expect(client.InputEvents.Last() is {Kind:"mouse",Flags:0x800,Data:120},"Fresh wheel did not reach the original peer.");
                        Expect(hub.SendInput(DeviceSlots.Surface,new(){Kind="key",Code=162})&&
                               hub.SendInput(DeviceSlots.Surface,new(){Kind="button",Code=1}),"Valid releases did not queue.");
                        PumpUntil(()=>!client.InputLedger.PendingRelease);
                    }
                    if(checkAllPeers){
                        Expect(hub.Mac.Available&&ReferenceEquals(hub.Mac.Connection,macPeer)&&hub.MobileConnected&&
                            ReferenceEquals(mobileField.GetValue(hub),mobilePeer)&&ReferenceEquals(hub.Surface.FileGrant,grant)&&
                            client.Controller.HasFileOffer,"Benign expiry replaced or retired a Mac, Mobile, or file authorization session.");
                        _=Pump(fileChannel!.Call(new("status"),null,default));
                    }
                }else{
                    Expect(reason==RecoveryStop.InputExpired&&!same&&!heldAtDecision,
                        "State-sensitive expiry or an invalid timestamp failed to retire and release.");
                    if(!local)Expect(client.InputEvents.Skip(initial).Any(e=>e.Kind=="key"&&e.Code==162&&!e.Down)&&
                        client.InputEvents.Skip(initial).Any(e=>e.Kind=="mouse"&&e.Flags==4),"Receiver cleanup omitted a held key or button.");
                    if(statefulNext)Expect(channel[RecoveryField.PhysicalHead]==channel[RecoveryField.PhysicalTail],
                        "The wheel stopped the run before the following expired release was read.");
                }
                results.Add(new{Name=name,Passed=true,Reason=reason.ToString(),SameGeneration=same,
                    HeldAtDecision=heldAtDecision,MacMobileAndFileSessionsExercised=checkAllPeers});
                Console.WriteLine("PASS "+name);
            }catch(Exception e){
                failed++;
                results.Add(new{Name=name,Passed=false,Error=e.Message});
                Console.WriteLine("FAIL "+name+" "+e.Message);
            }
        }
        File.WriteAllText(Path.Combine(output,"physical-expiry.json"),JsonSerializer.Serialize(new{
            Passed=results.Count-failed,Failed=failed,Results=results},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }
}
