using System.Diagnostics;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private static void QualifyClipboardRead(Node host,string root,string dotnet,string client20,bool background,Action<string,Func<object>> test)
    {
        using var surface=new SurfaceProcess(dotnet,client20,root+"/surface",host);
        var hub=host.Controller.HostForTest;
        PumpUntil(()=>hub.Surface.Available);
        var router=hub.RouterForTest!;
        var portal=router.Portals.First(p=>p.Target==DeviceSlots.Surface);
        var b=portal.Local.Bounds;
        var (position,delta)=portal.Edge switch {
            Edge.Left=>(new Vec(b.X,b.Y+b.Height/2),new Vec(-2,0)),
            Edge.Right=>(new Vec(b.Right-1,b.Y+b.Height/2),new Vec(2,0)),
            Edge.Top=>(new Vec(b.X+b.Width/2,b.Y),new Vec(0,-2)),
            _=>(new Vec(b.X+b.Width/2,b.Bottom-1),new Vec(0,2))
        };
        PumpFor(550);
        Expect(router.PointerMove(position,delta)&&router.RemoteTarget==DeviceSlots.Surface,"Physical routing did not enter Surface");
        test("Same delayed provider with physical routing and Surface 2.0",()=>{
            using var probe=new UiProbe(host.View);
            long inputDelay=0,readFinished=0;
            var before=surface.Ask("state").GetProperty("Received").GetInt32();
            var previous=hub.Surface.Connection;
            var watch=Stopwatch.StartNew();
            host.BeforeRead=()=>{
                host.View.BeginInvoke(()=>{
                    inputDelay=Math.Max(1,watch.ElapsedMilliseconds);
                    router.Route(InputSource.Physical,new(){Kind="key",Code=162,Down=true});
                });
                Thread.Sleep(2350);
                Interlocked.Exchange(ref readFinished,watch.ElapsedMilliseconds);
            };
            try {
                host.Copy(new(Text:"A delayed clipboard fixture"));
                PumpUntil(()=>inputDelay>0);
                PumpUntil(()=>Interlocked.Read(ref readFinished)>0);
                PumpFor(200);
                bool sameSurface=ReferenceEquals(previous,hub.Surface.Connection);
                if(background) {
                    PumpUntil(()=>surface.Ask("state").GetProperty("Text").GetString()=="A delayed clipboard fixture");
                    var state=surface.Ask("state");
                    Expect(state.GetProperty("Received").GetInt32()>before&&state.GetProperty("Held").GetBoolean(),"Surface did not receive the routed physical key");
                    Expect(inputDelay<1000&&probe.MaxGapMs<1000&&sameSurface,"Delayed provider blocked the Host or dropped Surface");
                } else {
                    Expect(inputDelay>=2000&&probe.MaxGapMs>=1800,"Inline control did not produce the expected UI stall");
                }
                router.Route(InputSource.Physical,new(){Kind="key",Code=162,Down=false});
                return new {BackgroundRead=background,InputDispatchMs=inputDelay,ProviderReturnedMs=readFinished,probe.MaxGapMs,SameSurface=sameSurface};
            } finally {host.BeforeRead=null;}
        });
        if(!background)return;
        test("A timed-out read keeps one worker, blocks stale remote Paste and recovers on a new copy",()=>{
            // Reset the isolated cursor in case a failed preceding assertion
            // interrupted the scenario while Control was down.
            router.ReturnLocal();
            PumpFor(550);
            Expect(router.PointerMove(position,delta)&&router.RemoteTarget==DeviceSlots.Surface,"Could not enter Surface for timeout test");
            using var probe=new UiProbe(host.View);
            using var entered=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            int reads=0;
            var previous=hub.Surface.Connection;
            host.BeforeRead=()=>{
                Interlocked.Increment(ref reads);
                entered.Set();
                if(!release.Wait(10000))throw new TimeoutException("Controlled provider was never released");
            };
            try {
                var before=surface.Ask("state").GetProperty("PastedPixels").GetArrayLength();
                host.Copy(new(Text:"Never send this late snapshot"));
                PumpUntil(()=>entered.IsSet);
                for(int i=0;i<12;i++) {host.Copy(new(Text:"Superseded fixture "+i));PumpFor(10);}
                hub.Shortcut(ShortcutAction.Paste);
                PumpUntil(()=>!hub.Busy&&hub.DebugState.Contains("Copy again",StringComparison.Ordinal),6500);
                var state=surface.Ask("state");
                Expect(Volatile.Read(ref reads)==1,"More than one read reached the blocked provider");
                Expect(state.GetProperty("PastedPixels").GetArrayLength()==before,"Remote Paste was issued with stale clipboard");
                Expect(state.GetProperty("Text").GetString()=="A delayed clipboard fixture","A stale or incomplete clipboard update reached Surface");
                host.Config.Clipboard=false;
                hub.Shortcut(ShortcutAction.Paste);
                PumpUntil(()=>surface.Ask("state").GetProperty("PastedPixels").GetArrayLength()==before+1);
                host.Config.Clipboard=true;
                release.Set();
                PumpFor(200);
                Expect(surface.Ask("state").GetProperty("Text").GetString()=="A delayed clipboard fixture","Timed-out response was published late");
                host.BeforeRead=null;
                host.Copy(new(Text:"Recovered clipboard fixture"));
                PumpUntil(()=>surface.Ask("state").GetProperty("Text").GetString()=="Recovered clipboard fixture");
                Expect(probe.MaxGapMs<1000&&ReferenceEquals(previous,hub.Surface.Connection),"Timed-out provider affected UI or replaced Surface");
                return new {ProviderCallsWhileBlocked=reads,SupersededCopies=12,PasteWithSyncDisabled=true,probe.MaxGapMs,SameSurface=true};
            } finally {host.Config.Clipboard=true;release.Set();host.BeforeRead=null;}
        });
    }
}
