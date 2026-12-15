using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int OwnerBoundaryReview(string report)
    {
        ApplicationConfiguration.Initialize();
        var results=new List<object>();
        int failed=0;
        void CheckCase(string name,Func<object> run)
        {
            try { results.Add(new {name,pass=true,detail=run()}); }
            catch(Exception error){ failed++; results.Add(new {name,pass=false,detail=error.Message}); }
        }
        string MakeRoot()=>Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!,Guid.NewGuid().ToString("N"));
        foreach(string scenario in new[]{"stable","pause","pause-resume","disable-resume","peer-pause-resume"})
            CheckCase(scenario,()=>{
                string root=MakeRoot();
                using var host=new Node("Host",root+"/host",false);
                using var peer=new Node("Client",root+"/peer",false);
                SetUpHost(host);
                peer.Config.Host="127.0.0.1";peer.Config.Port=host.Config.Port;peer.Config.PairingCode=host.Config.PairingCode;
                host.Controller.Connect();peer.Controller.Connect();
                var hub=host.Controller.HostForTest;
                PumpUntil(()=>hub.Surface.Available);
                host.LockWrites=true;
                peer.Copy(new(Text:"first fixture value"));
                PumpUntil(()=>host.WriteAttempts>0);
                if(scenario.StartsWith("pause")){
                    hub.SetPaused(true);
                    if(scenario=="pause-resume")hub.SetPaused(false);
                }
                if(scenario=="disable-resume"){
                    host.Config.Clipboard=false;hub.Preferences();
                    host.Config.Clipboard=true;hub.Preferences();
                }
                if(scenario=="peer-pause-resume"){
                    peer.Controller.SetPaused(true);PumpUntil(()=>hub.Surface.Suspended);
                    peer.Controller.SetPaused(false);PumpUntil(()=>!hub.Surface.Suspended);
                }
                host.LockWrites=false;
                PumpFor(450);
                bool oldApplied=host.Current().Text=="first fixture value";
                if(scenario=="pause"){
                    var flag=typeof(Controller).GetField("peerSuspended",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                    Expect((bool)flag.GetValue(peer.Controller)!,"Receiver missed pause before fresh-copy control");
                    hub.SetPaused(false);
                    PumpUntil(()=>!(bool)flag.GetValue(peer.Controller)!);
                }
                peer.Copy(new(Text:"fresh fixture value"));
                PumpUntil(()=>host.Current().Text=="fresh fixture value");
                Expect(oldApplied==(scenario=="stable"),"A prior clipboard write crossed the "+scenario+" boundary; fresh copy succeeded");
                return new{oldApplied,freshCopy=true};
            });
        CheckCase("copy request queued immediately before Host disposal",()=>{
            using var node=new Node("Host",MakeRoot(),false);
            var hub=node.Controller.HostForTest;
            var pending=hub.CopySelected(Guid.NewGuid().ToString());
            hub.Dispose();
            PumpFor(300);
            Expect(pending.IsCompleted,"Caller still waiting after Host disposal and draining its view");
            return new{state=pending.Status.ToString()};
        });
        File.WriteAllText(report, JsonSerializer.Serialize(new{failed,results},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }

    // Native USER synchronous-send fixture. Only the test controller owns this
    // message-only HWND. The application never reads or sets the real clipboard.
    private const int ReviewMessage=0x8000+312;
    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    private static extern nint ReviewSend(nint hwnd,int message,nint w,nint l);
    private sealed class ReviewWindow(ManualResetEventSlim entered,ManualResetEventSlim release):NativeWindow
    {
        internal void Run(TaskCompletionSource<nint> ready){
            try {
                CreateHandle(new CreateParams{Caption="DeskBridge private USER wait",Parent=new nint(-3)});
                ready.SetResult(Handle);
                Application.Run();
            }catch(Exception e){ready.TrySetException(e);}
            finally{DestroyHandle();}
        }
        protected override void WndProc(ref Message m){
            if(m.Msg==ReviewMessage){entered.Set();release.Wait(TimeSpan.FromSeconds(12));m.Result=1;return;}
            if(m.Msg==ReviewMessage+1){Application.ExitThread();return;}
            base.WndProc(ref m);
        }
    }
    private static void CallReviewWindow(string root){
        var identity=File.ReadAllLines(Path.Combine(root,"fixture-window.txt"));
        var h=new nint(long.Parse(identity[0]));
        GetWindowThreadProcessId(h,out var owner);
        if(owner!=uint.Parse(identity[1]))throw new InvalidOperationException("Fixture window changed");
        ReviewSend(h,ReviewMessage,0,0);
    }
}
