using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private static void QualifyPeerSettings(string root,string dotnet,string client20,Action<string,Func<object>> test)
    {
        int attempts=0,successes=0,sharingViolations=0;
        string folder=Path.Combine(root,"settings");
        using var host=new Node("Host",Path.Combine(root,"host"),false,persistPeerLayout:settings=>{
            attempts++;
            try {settings.SaveTo(folder);successes++;}
            catch(IOException e) when((e.HResult&0xffff) is 32 or 33) {sharingViolations++;throw;}
        });
        SetUpHost(host);
        host.Controller.Connect();
        var hub=host.Controller.HostForTest;
        using var surface=new SurfaceProcess(dotnet,client20,Path.Combine(root,"surface"),host);
        PumpUntil(()=>hub.Surface.Available&&successes==1);
        var initialDisplay=Settings.LoadFrom(folder).LastRemote;
        Expect(initialDisplay is not null,"Learned topology was not persisted");
        void Disconnect() {surface.Ask("disconnect");PumpUntil(()=>!hub.Surface.Available);}
        var file=Path.Combine(folder,"settings.dpapi.tmp");
        test("Windows sharing violation during an unchanged authenticated reconnect",()=>{
            Disconnect();
            using(var held=new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) {
                surface.Ask("connect");
                PumpUntil(()=>hub.Surface.Available);
                var connected=hub.Surface.Connection;
                PumpFor(1900);
                Expect(ReferenceEquals(connected,hub.Surface.Connection)&&attempts==1&&sharingViolations==0,"An unchanged HELLO rewrote settings or dropped the session");
                var copy=surface.Copy();
                PumpUntil(()=>host.Cell.Content.Text==copy);
                return new {Attempts=attempts,Successes=successes,SharingViolations=sharingViolations,SessionAvailable=hub.Surface.Available};
            }
        });
        test("Changed topology works during a real file conflict and retries after release",()=>{
            Disconnect();
            host.Config.LastRemote=initialDisplay! with {DpiX=initialDisplay.DpiX+24};
            using(var held=new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) {
                surface.Ask("connect");
                PumpUntil(()=>hub.Surface.Available&&sharingViolations==1);
                var connected=hub.Surface.Connection;
                PumpFor(1900);
                Expect(ReferenceEquals(connected,hub.Surface.Connection)&&host.Config.LastRemote==initialDisplay,"The file conflict interrupted negotiation or prevented live geometry");
            }
            Disconnect();surface.Ask("connect");
            PumpUntil(()=>hub.Surface.Available&&successes==2);
            var reloaded=Settings.LoadFrom(folder);
            Expect(reloaded.LastRemote==initialDisplay&&reloaded.PairingCode==host.Config.PairingCode,"Retry did not safely preserve topology and pairing");
            return new {Attempts=attempts,Successes=successes,SharingViolations=sharingViolations,RecoveredPersistence=true,SessionAvailable=hub.Surface.Available};
        });
    }
}
