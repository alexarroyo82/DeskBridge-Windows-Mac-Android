using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DeskBridge;

internal sealed partial class SettingsForm
{
    internal CaptureBar[] BarsForTest()=>bars.Values.ToArray();
    internal void TestDisplays(ContextMenuStrip menu,string path,Func<List<BarDisplay>> displays)=>AddCaptureBar(menu,()=>settings.SaveTo(path),displays);
    internal CaptureBar? BarForTest=>bars.Values.FirstOrDefault(b=>b.Assigned!.Display.Primary)??bars.Values.FirstOrDefault();
    internal void BarMenuForTest(ContextMenuStrip menu,string path)=>AddCaptureBar(menu,()=>settings.SaveTo(path));
}

internal static partial class ClipboardPipelineTests
{
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent,nint child);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint window,out uint affinity);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);

    internal static int RunBarVisibility(string output)
    {
        var desktop=new StringBuilder(128);
        if(!GetUserObjectInformation(GetThreadDesktop((uint)FlightRecorder.GetCurrentThreadId()),2,desktop,desktop.Capacity*2,out _)||
           !desktop.ToString().StartsWith("DeskBridgeFixture-",StringComparison.Ordinal))return 64;
        ApplicationConfiguration.Initialize();
        using var context=new ApplicationContext();
        using var dispatcher=new Control();_=dispatcher.Handle;
        var steps=new List<object>();int errors=0;
        dispatcher.BeginInvoke(async ()=>{
            try{
                foreach(int dpi in new[]{96,120,144,192}){
                    var area=new Rectangle(-1080,-520,1080,1880);
                    var size=new Size(388*dpi/96,48*dpi/96);
                    var pinned=new Point(-990,-430);
                    bool same=CaptureBar.Placement(pinned,size,area)==pinned;
                    bool fits=area.Contains(new Rectangle(CaptureBar.Placement(new Point(-5,1350),size,area),size));
                    bool recovered=CaptureBar.Placement(new Point(4500,-2000),size,area)==CaptureBar.Placement(null,size,area);
                    if(!same||!fits||!recovered)errors++;
                    steps.Add(new{mode="geometry",dpi,same,fits,recovered});
                }
                // Exercise the real tray path with a changing set of local displays.
                var primary=new BarDisplay(new("A","first",new(0,0,900,800),96,96,true),new(0,0,900,760),"monitorA");
                var secondary=new BarDisplay(new("B","second",new(900,0,900,800),120,120,false),new(900,0,900,760),"monitorB");
                var pathTwo=Path.Combine(Path.GetDirectoryName(output)!,"multi");
                List<BarDisplay> local=[primary,secondary];
                void Verify(bool ok,string test){
                    steps.Add(new{mode="multiple",test,ok});if(!ok)errors++;
                }
                for(int repeat=0;repeat<2;repeat++){
                    var config=repeat==0?new Settings{ShowCaptureBar=true}:Settings.LoadFrom(pathTwo);
                    using var view=new SettingsForm(config,true);_=view.Handle;
                    using var menu=new ContextMenuStrip();
                    view.TestDisplays(menu,pathTwo,()=>local);
                    await Task.Delay(100);
                    var strips=view.BarsForTest();
                    bool InBounds(CaptureBar b)=>b.Visible&&b.Assigned!.Area.Contains(b.Bounds)&&
                        GetWindowDisplayAffinity(b.Handle,out uint policy)&&policy==0;
                    Verify(strips.Length==2&&strips.All(InBounds),"two local Host bars");
                    Point[] points=[new(72,110),new(1110,155)];
                    if(repeat==0){
                        for(int i=0;i<2;i++){
                            strips[i].Location=points[i];
                            SendMessageW(strips[i].Handle,0x201,1,0x00050005);
                            SendMessageW(strips[i].Handle,0x202,0,0x00050005);
                        }
                        Verify(config.BarOffsets.Count==2,"both grips save");
                    }
                    Verify(strips.Select(b=>b.Location).SequenceEqual(points),"independent placement and reload");
                    var toggle=(ToolStripMenuItem)menu.Items[0];
                    toggle.PerformClick();Verify(strips.All(b=>!b.Visible),"global hide");
                    toggle.PerformClick();Verify(strips.All(InBounds),"global restore");
                    local.RemoveAt(1);SendMessageW(view.Handle,0x7e,0,0);await Task.Delay(100);
                    Verify(view.BarsForTest().Length==1&&strips[1].IsDisposed&&strips[0].Location==points[0],"disconnect leaves primary alone");
                    local.Add(secondary with{Area=new(900,0,330,700)});
                    SendMessageW(view.Handle,0x7e,0,0);await Task.Delay(100);
                    var compact=view.BarsForTest().Last();
                    Verify(view.BarsForTest().Length==2&&view.BarsForTest().All(InBounds)&&compact.Controls.Cast<Control>().All(c=>compact.ClientRectangle.Contains(c.Bounds)),"smaller work area clamps");
                    local[1]=secondary;
                    SendMessageW(view.Handle,0x7e,0,0);await Task.Delay(100);
                    Verify(view.BarsForTest().Last().Location==points[1],"restored area restores preference");
                    int paints=0;foreach(var b in view.BarsForTest())b.Paint+=(_,_)=>paints++;
                    for(int n=0;n<30;n++)SendMessageW(view.Handle,0x7e,0,0);
                    await Task.Delay(400);
                    Verify(paints==0,"unchanged display notifications cause no extra strip paints");
                }
                using(var single=new SettingsForm(new Settings{Mode="Client",ShowCaptureBar=true},true)){
                    _=single.Handle;using var menu=new ContextMenuStrip();
                    single.TestDisplays(menu,pathTwo,()=>[primary]);
                    Verify(single.BarsForTest().Length==1&&single.BarForTest!.Visible,"single local Surface bar");
                }
                foreach(string mode in new[]{"Host","Client"}){
                    string path=Path.Combine(Path.GetDirectoryName(output)!,mode);
                    var s=new Settings{Mode=mode};
                    for(int pass=0;pass<2;pass++){
                        if(pass>0)s=Settings.LoadFrom(path);
                        using var view=new SettingsForm(s,true);_=view.Handle;
                        using var menu=new ContextMenuStrip();
                        view.BarMenuForTest(menu,path);
                        var toggle=(ToolStripMenuItem)menu.Items[0];
                        view.Show();view.WindowState=FormWindowState.Minimized;
                        using var other=new Form{Text="Private desktop editor",WindowState=FormWindowState.Maximized};
                        var editor=new TextBox();other.Controls.Add(editor);other.Show();
                        SetActiveWindow(other.Handle);editor.Focus();
                        await Task.Delay(150);
                        async Task Toggle(){
                            menu.Show(other,new Point(40,100));await Task.Delay(75);
                            toggle.PerformClick();menu.Close();await Task.Delay(200);
                        }
                        void Check(string phase,bool want){
                            var b=view.BarForTest!;
                            var h=b.Handle;
                            var bounds=b.Bounds;
                            bool fits=Screen.AllScreens.Any(sc=>sc.WorkingArea.Contains(bounds));
                            bool seen=IsWindowVisible(h)&&!IsIconic(h);
                            bool onTop=(GetWindowLongPtrW(h,-20)&8)!=0;
                            bool hits=b.Controls.Cast<Control>().All(c=>{
                                var p=c.PointToScreen(new(c.Width/2,c.Height/2));
                                var found=WindowFromPoint(p);return found==c.Handle||IsChild(c.Handle,found);
                            });
                            bool focus=editor.Focused&&GetActiveWindow()==other.Handle;
                            bool queried=GetWindowDisplayAffinity(h,out uint affinity);
                            bool passCheck=queried&&affinity==0&&toggle.Checked==want&&seen==want&&hits==want&&focus&&(!want||fits&&onTop);
                            if(!passCheck)errors++;
                            steps.Add(new{mode,pass,phase,want,seen,onTop,hits,focus,fits,queried,affinity,bounds=bounds.ToString(),passCheck});
                        }
                        if(pass==0)await Toggle();
                        var all=view.BarsForTest();
                        var localCount=Native.Displays().Count;
                        Verify(all.Length==localCount&&all.All(b=>b.Assigned!.Area.Contains(b.Bounds)&&b.Visible&&GetWindowDisplayAffinity(b.Handle,out uint value)&&value==0),mode+" native local count "+localCount);
                        Check(pass==0?"tray enable":"saved restart",true);
                        if(pass==1&&view.BarForTest!.Location!=s.CaptureBarPosition)errors++;
                        var observed=view.BarForTest!;
                        var painted=new HashSet<Control>();
                        foreach(Control c in observed.Controls)c.Paint+=(sender,_)=>painted.Add((Control)sender!);
                        await Toggle();Check("tray hide",false);
                        await Toggle();Check("tray restore",true);
                        if(painted.Count!=5)errors++;
                        steps.Add(new{mode,pass,phase="button paint after re-show",paintCount=painted.Count});
                        var bar=view.BarForTest!;
                        view.WindowState=FormWindowState.Normal;view.WindowState=FormWindowState.Minimized;
                        SetActiveWindow(other.Handle);editor.Focus();await Task.Delay(150);
                        Check("settings restore and minimize",true);
                        // A saved off-screen location and a monitor-geometry notification.
                        bar.Location=new(-20000,-20000);SendMessageW(bar.Handle,0x7e,0,0);await Task.Delay(100);
                        Check("removed monitor",true);
                        if(pass==0){
                            bar.Hide();bar.ShowAt(new Point(-20000,-20000));await Task.Delay(120);
                            Check("invalid persisted point",true);
                            s.CaptureBarPosition=new Point(Screen.PrimaryScreen!.WorkingArea.Left+120,Screen.PrimaryScreen.WorkingArea.Top+180);s.SaveTo(path);
                        }
                        // Establish that existing hit checks detect a real occluding window.
                        other.TopMost=true;other.BringToFront();await Task.Delay(100);
                        var point=bar.Controls[0].PointToScreen(new(8,8));
                        bool covers=WindowFromPoint(point)!=bar.Controls[0].Handle;
                        steps.Add(new{mode,pass,phase="competing topmost cover",covers});
                        if(!covers)errors++;
                        await Toggle();await Toggle();Check("re-show over topmost",true);
                        other.TopMost=false;
                        // Capture exclusion would also hide the toolbar from remote viewers.
                        bar.Invalidate(true);await Task.Delay(100);
                        Check("normal capture policy after repaint",true);
                    }
                }
            }catch(Exception ex){errors++;steps.Add(new{failure=ex.ToString()});}
            finally{File.WriteAllText(output,JsonSerializer.Serialize(new{errors,steps}));context.ExitThread();}
        });
        Application.Run(context);return errors==0?0:1;
    }
}
