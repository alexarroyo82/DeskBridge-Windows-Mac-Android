using System.Reflection;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int BrokerMatrix(string root)
    {
        string dir=Path.Combine(Path.GetFullPath(root),"runs",Guid.NewGuid().ToString("N"));
        Vec cursor=new(400,300);
        using var host=new Node("Host",dir+"/host",false,input:new(){
            Hooks=false,Cursor=()=>cursor,Warp=p=>cursor=p,Local=_=>{},Text=_=>{}},recovery:true);
        using var surface=new Node("Client",dir+"/surface",false);
        SetUpHost(host);
        host.Config.MobileEnabled=true;
        surface.Config.Host="127.0.0.1";surface.Config.Port=host.Config.Port;surface.Config.PairingCode=host.Config.PairingCode;
        var hub=host.Controller.HostForTest;
        var maintenance=(System.Windows.Forms.Timer)typeof(HostEngine).GetField("timer",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(hub)!;
        maintenance.Start();
        host.Controller.Connect();surface.Controller.Connect();
        PumpUntil(()=>hub.Surface.Available && hub.RecoveryForTest?.Operational==true);
        var recovery=hub.RecoveryForTest!;
        var ch=recovery.Channel;
        var router=hub.RouterForTest!;
        string identity=Guid.NewGuid().ToString();
        long generation=0,maxAge=0,maxDepth=0;
        void Sample(){
            if(!hub.Started||!hub.Surface.Available||!ReferenceEquals(recovery,hub.RecoveryForTest)||ch.Stop!=RecoveryStop.None)
                throw new Exception("Sharing retired: "+ch.Stop);
            maxAge=Math.Max(maxAge,Environment.TickCount64-ch[RecoveryField.Broker]);
            maxDepth=Math.Max(maxDepth,ch[RecoveryField.LocalHead]-ch[RecoveryField.LocalTail]);
        }
        void WaitMs(int ms){
            long until=Environment.TickCount64+ms;
            do{Application.DoEvents();Sample();Thread.Sleep(3);}while(Environment.TickCount64<until);
        }
        for(int round=0;round<2;round++){
            foreach(bool remote in new[]{false,true}){
                if(remote && !router.Remote)router.RelativeMove(-900,0);
                if(!remote && router.Remote)router.ReturnLocal();
                PumpUntil(()=>router.Remote==remote && (ch[RecoveryField.Route]&1)==(remote?1:0));
                if(remote && router.RemoteTarget!=DeviceSlots.Surface)throw new Exception("Wrong destination");
                generation=ch[RecoveryField.Route];WaitMs(100);
                foreach(string mode in new[]{"physical","admission","idle","strip","fraction","native"}){
                    maxAge=maxDepth=0;
                    int start=surface.InputEvents.Count;
                    long local=ch[RecoveryField.TestApplied];
                    int expected=0;
                    using var phone=mode=="physical"?null:new Phone(identity);
                    if(phone is not null){
                        _=phone.Run(host.Config.MobilePort,host.Config.MobilePairingCode);
                        PumpUntil(()=>hub.MobileConnected && phone.Messages.Any(m=>m.Kind=="mobile-status" && m.Text==(remote?DeviceSlots.Surface:DeviceSlots.Desktop)));
                    }
                    if(mode=="admission")WaitMs(600);
                    else if(mode=="idle")WaitMs(6400);
                    else for(int i=0;i<80;i++){
                        if(mode=="physical"){
                            SendSynthetic(recovery,BrokerEvent.Wheel,0,120);
                            if(remote)expected++;
                        }
                        else if(mode=="native"){
                            int key=i%2==0?33:34;
                            for(int j=0;j<3;j++){
                                phone!.Send(new(){Kind="mobile-key",Code=key,Down=true});
                                phone.Send(new(){Kind="mobile-key",Code=key,Down=false});
                            }
                            expected+=6;
                        }
                        else{phone!.Send(new(){Kind="mobile-wheel",Data=(i%2==0?1:-1)*(mode=="strip"?120:480)});expected++;}
                        WaitMs(mode=="native"?42:18);
                    }
                    int Received()=>remote?surface.InputEvents.Skip(start).Count(p=>p.Kind=="key"||p.Kind=="mouse"&&(p.Flags&0x800)!=0):
                        checked((int)(ch[RecoveryField.TestApplied]-local));
                    if(expected>0)PumpUntil(()=>Received()>=expected,2200);
                    Sample();
                    if(remote && mode=="native"){
                        int index=0;
                        foreach(var k in surface.InputEvents.Skip(start).Where(p=>p.Kind=="key")){
                            if(k.Code!=(index/6%2==0?33:34)||k.Down!=(index%2==0))throw new InvalidOperationException("Navigation order changed");
                            index++;
                        }
                    }
                    if(Received()!=expected || ch[RecoveryField.TestLocalHolds]!=0 || router.MobileHeld ||
                       surface.InputLedger.PendingRelease || generation!=ch[RecoveryField.Route])throw new Exception("Count, generation or ownership mismatch");
                    Console.WriteLine($"round={round+1} target={(remote?"Surface":"local")} mode={mode} delivered={Received()} sampledBrokerAgeMaxMs={maxAge} sampledLocalDepthMax={maxDepth} generation={generation} reason={ch.Stop}");
                    if(phone is not null){phone.Dispose();PumpUntil(()=>!hub.MobileConnected);Sample();}
                }
            }
        }
        using(var phone=new Phone(identity)){
            _=phone.Run(host.Config.MobilePort,host.Config.MobilePairingCode);
            PumpUntil(()=>hub.MobileConnected);
            for(int i=0;i<40;i++){
                bool remote=!router.Remote;
                long until=Environment.TickCount64+3000;
                do{
                    phone.Send(new(){Kind="mobile-move",X=remote?-900:900});
                    WaitMs(35);
                }while(router.Remote!=remote && Environment.TickCount64<until);
                if(router.Remote!=remote)throw new InvalidOperationException("Portal did not switch under continued movement");
                PumpUntil(()=>(ch[RecoveryField.Route]&1)==(remote?1:0) && ch[RecoveryField.Route]>generation);
                generation=ch[RecoveryField.Route];
                Sample();
            }
            Console.WriteLine($"rapid-transitions=40 activePhone={hub.MobileConnected} held={router.MobileHeld} reason={ch.Stop}");
            if(router.MobileHeld||ch.Stop!=RecoveryStop.None)throw new InvalidOperationException("Route transition failure");
        }
        host.Controller.Disconnect();surface.Controller.Disconnect();
        recovery.Revoke(RecoveryStop.Manual);
        PumpUntil(()=>recovery.Finished);
        return 0;
    }
}

