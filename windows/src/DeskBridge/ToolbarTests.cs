using DeskBridge.Core;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint h,int msg,nint w,nint l);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint h,int msg,nint w,nint l);
    [DllImport("user32.dll")] private static extern nint GetActiveWindow();

    [DllImport("user32.dll")] private static extern nint SetActiveWindow(nint h);

    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint h,int index);
    internal static int RunToolbar(string output)
    {
        ApplicationConfiguration.Initialize();
        var checks=new List<string>();
        void Check(bool ok,string label){if(!ok)throw new Exception(label);checks.Add(label);}
        var directory=Path.GetDirectoryName(output)!;
        try{
            var prefs=Path.Combine(directory,"prefs");
            Check(!new Settings().ShowCaptureBar,"off by default");
            new Settings{ShowCaptureBar=true,CaptureBarPosition=new(-440,102)}.SaveTo(prefs);
            var restored=Settings.LoadFrom(prefs);
            Check(restored.ShowCaptureBar&&restored.CaptureBarPosition==new Point(-440,102),"position and opt-in survive reload");
            Check(CaptureBar.Fit(new(-5000,2000),new(201,40),new(0,0,800,600))==new Point(0,560),"missing display recovery");
            var first=new DisplayInfo("one","main",new(0,0,1920,1080),96,96,true);
            var second=new DisplayInfo("two","portrait",new(-1080,-300,1080,1920),144,144,false);
            var tablet=new DisplayInfo("test","Synthetic display",new(0,0,800,600),96,96,true);
            List<DisplayInfo> monitors=[first,second];
            var one=new BarDisplay(first,new(0,0,1920,1040),"first");
            var two=new BarDisplay(second,new(-1080,-300,1080,1880),"second");
            using var host=new Node("Host",Path.Combine(directory,"host"),false,fixtureDisplays:monitors,configured:new Settings{Mode="Host",ShowCaptureBar=true,CollectionLimit=20,BatchPasteDelayMs=500});
            using var remote=new UiTestPeer(directory,DeviceSlots.Surface,true);
            var client=remote.Device;client.Config.ShowCaptureBar=true;SetUpHost(host);
            var hub=host.Controller.HostForTest;
            var controller=host.Controller;
            debug=()=>hub.DebugState;
            Check(controller.BeginToolbar(ShortcutAction.Paste)==null,"disconnected refusal");
            client.Config.Host="127.0.0.1";client.Config.Port=host.Config.Port;client.Config.PairingCode=host.Config.PairingCode;
            controller.Connect();PeerAction(client,()=>client.Controller.Connect());
            PumpUntil(()=>hub.Surface.Available);
            var original=hub.Surface.Connection;
            using var editor=new Form{Text="Fixture editor"};
            var edit=new TextBox();editor.Controls.Add(edit);editor.Show();Application.DoEvents();SetActiveWindow(editor.Handle);edit.Focus();Application.DoEvents();
            var before=GetActiveWindow();
            bool hidden=false;
            using var bar=new CaptureBar(()=>controller,host.View.Palette,()=>hidden=true,_=>{});
            bar.Assigned=one;host.FocusDisplay=first.Id;
            bar.ShowAt(null);Application.DoEvents();
            using var secondBar=new CaptureBar(()=>controller,host.View.Palette,()=>{},_=>{}){Assigned=two};
            secondBar.ShowAt(null);Application.DoEvents();
            var capture=bar.Controls[0];var paste=bar.Controls[1];
            File.WriteAllText(Path.Combine(directory,"window.txt"),$"Style={GetWindowLongPtrW(bar.Handle,-20):X} Task={bar.ShowInTaskbar} Visible={bar.Visible} Editor={before==editor.Handle} Focus={edit.Focused} ActiveSame={GetActiveWindow()==before} BarActive={GetActiveWindow()==bar.Handle}");
            Check((GetWindowLongPtrW(bar.Handle,-20)&0x08000088)==0x08000088&&!bar.ShowInTaskbar&&bar.Visible&&before==editor.Handle&&GetActiveWindow()==before,"topmost strip shows without activating");
            Check(SendMessageW(bar.Handle,0x21,0,0)==3&&SendMessageW(paste.Handle,0x21,0,0)==3,"no mouse activation on bar and button");
            Check(bar.ClientRectangle.Contains(paste.Bounds)&&bar.ClientRectangle.Contains(bar.Controls[2].Bounds),"buttons fit");
            void Click(Control button,Action? between=null)
            {
                if(!PostMessageW(button.Handle,0x201,1,0x00080008))throw new Exception("down failed");
                Application.DoEvents();between?.Invoke();
                if(!PostMessageW(button.Handle,0x202,0,0x00080008))throw new Exception("up failed");
                Application.DoEvents();
            }
            Check(BatchEnvironment.FitsDisplay(new(-1070,-260,980,1500),second)&&
                !BatchEnvironment.FitsDisplay(new(-100,40,500,350),second)&&
                !BatchEnvironment.FitsDisplay(new(-100,40,500,350),first),"negative display accepted, spanning focus rejected");
            Click(secondBar.Controls[1]);Click(secondBar.Controls[2]);
            Check(host.Pages.Count==0&&!hub.Busy&&host.Pastes.Count==0,"wrong display refuses Paste and Page");
            Click(bar.Controls[2]);Click(bar.Controls[3]);Click(bar.Controls[2],()=>host.FocusDisplay=second.Id);
            Click(secondBar.Controls[3]);
            Check(host.Pages.SequenceEqual(new[]{33,34,34})&&edit.Focused,"single page taps on both monitors, changed focus refused");
            var stale=controller.BeginToolbar(null,second,33)!;
            monitors.Remove(second);
            Check(!controller.FinishToolbar(stale)&&host.Pages.Count==3,"removed monitor cannot receive a pending key");
            monitors.Add(second);host.FocusDisplay=first.Id;
            foreach(int code in new[]{33,34}){
                Native.INPUT[] pair=[];
                Native.SubmitPage(code,_=>false,p=>{pair=p;return 2;},_=>throw new Exception());
                Check(pair.Length==2&&pair.All(k=>k.Type==1&&k.U.Key.Vk==code&&k.U.Key.Extra==Native.Marker)&&
                    pair[0].U.Key.Flags==1&&pair[1].U.Key.Flags==3,"tagged extended key pair "+code);
                int releases=0,submissions=0;
                foreach(int block in new[]{17,code,0})try{
                    Native.SubmitPage(code,k=>block==k,_=>{submissions++;return 1;},k=>{if(k==code)releases++;});
                    throw new Exception("unsafe key submission");
                }catch(InvalidOperationException){}
                Check(releases==1&&submissions==1,"held keys rejected and partial pair released once "+code);
            }
            Click(capture);PumpUntil(()=>hub.Count==1);
            for(int i=2;i<=20;i++){
                Click(i%2==0?secondBar.Controls[0]:capture);
                PumpUntil(()=>hub.Count==i);
            }
            Check(host.CapturedBounds.SequenceEqual(Enumerable.Range(1,20).Select(i=>i%2==0?second.Bounds:first.Bounds)),"alternating display captures use one ordered collection");
            Click(capture);Application.DoEvents();
            Check(hub.Count==20&&hub.Slots==20,"20-image ceiling, no extra capture");
            Check(GetActiveWindow()==before&&edit.Focused,"consecutive captures without activating or stealing editor focus");
            using(var picture=new Bitmap(bar.Width,bar.Height)){
                bar.DrawToBitmap(picture,bar.ClientRectangle);
                picture.Save(Path.Combine(directory,"toolbar.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            var intended=host.FixtureFocus;
            Click(paste,()=>host.FixtureFocus=new(11,22,3));
            Check(!hub.Busy&&host.Pastes.Count==0&&hub.Count==20&&paste.Text=="Refused","changed focus during click refused");
            host.FixtureFocus=new(11,0,3);
            Check(controller.BeginToolbar(ShortcutAction.Paste)==null,"missing focused control refused");
            host.FixtureFocus=new(11,22,(uint)Environment.ProcessId);
            Check(controller.BeginToolbar(ShortcutAction.Paste)==null,"DeskBridge destination refused");
            host.FixtureFocus=intended;
            Click(paste);PumpUntil(()=>host.Pastes.Count==20&&!hub.Busy,35000);
            Check(host.Pastes.Select(p=>p.Image?.Pixels[0]).SequenceEqual(Enumerable.Range(1,20).Select(i=>(byte?)i)),"20 images arrived in reserved order");
            Check(hub.Count==0&&GetActiveWindow()==before,"Host batch issued once and cleaned without activation");
            Click(bar);
            Check(GetActiveWindow()==before&&edit.Focused,"grip preserves focus");
            Click(bar.Controls[4]);Check(hidden&&hub.Surface.Connection==original,"dismissal independent of session");
            bar.Hide();
            var pending=controller.BeginToolbar(ShortcutAction.Paste)!;
            Check(controller.FinishToolbar(pending),"keyboard-equivalent ordinary Paste requested");
            host.FixtureFocus=new(201,202,2);
            Application.DoEvents();
            PumpUntil(()=>!hub.Busy);
            Check(host.Pastes.Count==20,"posted Paste refused after destination changed");
            host.FixtureFocus=intended;
            host.FocusDisplay=second.Id;
            host.Copy(new(Text:"monitor two"));
            PumpUntil(()=>PeerRead(client,()=>client.Current().Text=="monitor two"));
            Click(secondBar.Controls[1]);
            PumpUntil(()=>host.Pastes.Count==21&&!hub.Busy);
            Check(host.Pastes.Last().Text=="monitor two","ordinary Paste bound to second display");
            host.FocusDisplay=first.Id;
            var old=controller.BeginToolbar(ShortcutAction.Paste)!;
            bool ToSurface(Packet p)=>hub.SendInput(DeviceSlots.Surface,p);
            Check(ToSurface(new(){Kind="enter",X=.5,Y=.5}),"authenticated route entry");
            PumpUntil(()=>PeerRead(client,()=>client.Controller.BeginToolbar(ShortcutAction.CaptureScreen)!=null));
            Check(controller.BeginToolbar(ShortcutAction.Paste)==null&&!controller.FinishToolbar(old),"wrong desktop refused");
            PeerAction(client,()=>client.FocusDisplay=tablet.Id);
            bool SurfaceClick(ShortcutAction? action,Action? change=null,int page=0)
            {
                if(!ToSurface(new(){Kind="button",Code=1,Down=true}))throw new Exception("down");
                PumpUntil(()=>client.Controller.FixtureHoldsInput);
                var press=PeerRead(client,()=>client.Controller.BeginToolbar(action,tablet,page))??throw new Exception("No gesture "+action+" "+page);
                if(!ToSurface(new(){Kind="button",Code=1,Down=false}))throw new Exception("up");
                PumpUntil(()=>!client.Controller.FixtureHoldsInput);
                return PeerRead(client,()=>{
                    var ok=client.Controller.FinishToolbar(press);
                    if(client.Controller.FinishToolbar(press))throw new Exception("release reused");
                    change?.Invoke();return ok;
                });
            }
            host.Config.ShowCaptureBar=false;
            Check(!SurfaceClick(ShortcutAction.CaptureScreen)&&hub.Slots==0,"disabled Host does not authorize Client toolbar clicks");
            Check(!SurfaceClick(null,page:34),"disabled Host refuses Surface Page");
            host.Config.ShowCaptureBar=true;
            Check(SurfaceClick(null,page:33)&&SurfaceClick(null,page:34)&&PeerRead(client,()=>client.Pages.SequenceEqual(new[]{33,34})),"Surface pages consume one routed release each");
            Check(SurfaceClick(ShortcutAction.CaptureScreen),"Surface click routed once");
            PumpUntil(()=>hub.Count==1);
            Check(client.CapturedBounds.Single()==tablet.Bounds,"Surface capture uses the clicked display");
            Check(SurfaceClick(ShortcutAction.Paste,()=>client.FixtureFocus=new(401,402,4)),"Surface request before target switch");
            PumpUntil(()=>hub.Snapshot.Batch is {State:"Cancelled"}&&!hub.Busy);
            Check(PeerPastes(client).Count==0&&hub.Count==1,"late receiver focus change refused and batch retained");
            hub.Clear();PumpUntil(()=>hub.Slots==0);
            Check(SurfaceClick(ShortcutAction.CaptureScreen),"second Surface capture");PumpUntil(()=>hub.Count==1);
            Check(SurfaceClick(ShortcutAction.Paste),"Surface paste bound to current release");
            PumpUntil(()=>PeerPastes(client).Count==1&&!hub.Busy);
            Check(hub.Count==0&&hub.Surface.Connection==original&&hub.Surface.Available,"Surface delivery and cleanup on original session");
            host.Copy(new(Text:"toolbar ordinary clipboard"));
            PumpUntil(()=>PeerRead(client,()=>client.Current().Text=="toolbar ordinary clipboard"));
            Check(SurfaceClick(ShortcutAction.Paste),"Surface ordinary Paste requested");
            PumpUntil(()=>PeerPastes(client).Count==2);
            Check(PeerPastes(client)[1].Text=="toolbar ordinary clipboard","ordinary shortcut path preserved");
            Check(ToSurface(new(){Kind="release"}),"route release");
            PumpUntil(()=>PeerRead(client,()=>client.Controller.BeginToolbar(ShortcutAction.CaptureScreen)==null));
            Check(!controller.FinishToolbar(old),"old gesture cannot cross generations");
            Check(GetWindowDisplayAffinity(bar.Handle,out var affinity)&&affinity==0,"toolbar stays available to screen capture after commands");
            File.WriteAllText(output,JsonSerializer.Serialize(new{checks,affinity}));return 0;
        }catch(Exception e){
            File.WriteAllText(output,JsonSerializer.Serialize(new{checks,error=e.ToString()}));return 1;
        }
    }
}
