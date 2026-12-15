using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DeskBridge.Core;
namespace DeskBridge;
internal static partial class ClipboardPipelineTests{
    internal static int ConsentFixture(string mode,string dir){
        Directory.CreateDirectory(dir);var checks=new List<string>();string? error=null;
        void Check(bool ok,string name){if(!ok)throw new IOException(name);checks.Add(name);}
        var profile=Path.Combine(dir,"profile");
        try{
            int Port(){using var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();return ((IPEndPoint)socket.LocalEndpoint).Port;}
            var cfg=mode=="reload"?Settings.LoadFrom(profile):new Settings();
            using var host=new Node("Host",Path.Combine(dir,mode+"-host"),false,configured:cfg,persistPeerLayout:x=>x.SaveTo(profile));
            if(mode=="seed")SetUpHost(host);
            var ports=new HashSet<int>();while(ports.Count<3)ports.Add(Port());
            var values=ports.ToArray();cfg.Port=values[0];cfg.MacPort=values[1];cfg.MobilePort=values[2];cfg.SaveTo(profile);
            using var surface=new Node("Client",Path.Combine(dir,mode+"-surface"),false);
            surface.Config.Host="127.0.0.1";surface.Config.Port=cfg.Port;surface.Config.PairingCode=cfg.PairingCode;
            var hub=host.Controller.HostForTest;
            hub.FileFixture=(store,live,identity)=>PoolGrant.Fixture(cfg.Certificate,store,live,identity:identity);
            host.Controller.Connect();surface.Controller.Connect();
            using var mac=new MacRoutePeer(cfg);
            PumpUntil(()=>hub.Surface.Available&&hub.Mac.Available);
            if(mode=="seed"){
                Check(hub.Surface.FileGrant==null&&hub.Mac.FileGrant==null,"Existing authenticated desktop pairings start without file access");
                hub.Choose(FileDevice.Surface,false);PumpUntil(()=>hub.Surface.FileGrant!=null);
                Check(Settings.LoadFrom(profile).RememberedFiles.Surface=="","Allow Once is session-only");
                surface.Controller.Disconnect();PumpUntil(()=>hub.Surface.Connection==null);
                surface.Controller.Connect();PumpUntil(()=>hub.Surface.Available);
                Check(hub.Surface.FileGrant==null,"Fresh Surface connection did not inherit Allow Once");
                Console.WriteLine(hub.ConsentState(FileDevice.Surface)+" "+hub.ConsentState(FileDevice.Mac));
                hub.Choose(FileDevice.Surface,true);hub.Choose(FileDevice.Mac,true);
                try{PumpUntil(()=>hub.Surface.FileGrant!=null&&hub.Mac.FileGrant!=null);}finally{Console.WriteLine(hub.ConsentState(FileDevice.Surface)+" "+hub.ConsentState(FileDevice.Mac));}
                Check(cfg.RememberedFiles.Surface.Length==64&&cfg.RememberedFiles.Mac.Length==64&&Settings.LoadFrom(profile).RememberedFiles==cfg.RememberedFiles,"Protected settings persisted both explicit approvals");
                File.WriteAllText(Path.Combine(dir,"old-grant-hashes"),string.Join("\n",Pairing.CredentialId(hub.Surface.FileGrant!.Code),Pairing.CredentialId(hub.Mac.FileGrant!.Code)));
                hub.SetPaused(true);Check(hub.Mac.FileGrant==null&&hub.Surface.FileGrant==null,"Host pause fences both active grants");
            }else{
                try{PumpUntil(()=>hub.Surface.FileGrant!=null&&hub.Mac.FileGrant!=null);}finally{Console.WriteLine(hub.ConsentState(FileDevice.Surface)+" "+hub.ConsentState(FileDevice.Mac));}
                var hashes=File.ReadAllLines(Path.Combine(dir,"old-grant-hashes"));
                Check(hashes[0]!=Pairing.CredentialId(hub.Surface.FileGrant!.Code)&&hashes[1]!=Pairing.CredentialId(hub.Mac.FileGrant!.Code),"New Host and clients, new ports and fresh grants using preserved pairings");
                var macGrant=hub.Mac.FileGrant!;
                var priorSurface=hub.Surface.FileGrant!;
                using var macChannel=Pump(PoolRemote.Open(IPAddress.Loopback,macGrant.Port,macGrant.Code,default,default));
                hub.Forget(FileDevice.Surface);
                Check(hub.Surface.FileGrant==null&&hub.Mac.FileGrant==macGrant,"Revoke affects only the selected pairing");
                bool refused=false;
                try{using var stale=Pump(PoolRemote.Open(IPAddress.Loopback,priorSurface.Port,priorSurface.Code,default,default));}
                catch(Exception ex) when(ex is IOException or SocketException or OperationCanceledException){refused=true;}
                Check(refused,"Retired Surface file credential cannot establish another data channel");
                Check(Pump(macChannel.Call(new("status"),null,default)).Reply.Limit==PoolStore.DefaultLimit,"Mac data channel remains usable during Surface revocation");
                surface.Controller.Disconnect();PumpUntil(()=>hub.Surface.Connection==null);
                surface.Controller.Connect();PumpUntil(()=>hub.Surface.Available);
                Check(hub.Surface.FileGrant==null&&Settings.LoadFrom(profile).RememberedFiles.Surface=="","Explicit revoke survives reconnect and reload");
                var old=cfg.MacPairingCode;
                cfg.MacPairingCode=Pairing.Create(Pairing.Parse(old).Fingerprint);cfg.SaveTo(profile);
                Check(Settings.LoadFrom(profile).RememberedFiles.Mac=="","Pairing rotation erases remembered approval");
                cfg.MacPairingCode=old;cfg.SaveTo(profile);
                bool expired=false;
                try{_=Pump(macChannel.Call(new("status"),null,default));}catch(Exception e) when(e is IOException or SocketException or OperationCanceledException){expired=true;}
                Check(expired,"Old open Mac data channel remains fenced after credential replacement and restoration");
                Check(Settings.LoadFrom(profile).RememberedFiles.Mac=="","Reinstating an old credential does not resurrect consent");
            }
        }catch(Exception e){error=e.ToString();}
        File.WriteAllText(Path.Combine(dir,mode+".json"),JsonSerializer.Serialize(new{checks,error}));
        return error==null?0:1;
    }
}
