using DeskBridge.Core;
using System.Runtime.InteropServices;

namespace DeskBridge;

internal sealed record BarDisplay(DisplayInfo Display,Rectangle Area,string Key)
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct MonitorDevice {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Description;
        public uint State;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Interface;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Registry;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string display,uint index,ref MonitorDevice device,uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point,uint flags);

    internal static bool Current(DisplayInfo d,out Rectangle area)
    {
        area=default;
        var r=d.Bounds;
        var handle=MonitorFromPoint(new((int)(r.X+r.Width/2),(int)(r.Y+r.Height/2)),0);
        var m=new Native.MONITORINFOEX{Size=Marshal.SizeOf<Native.MONITORINFOEX>(),Device=""};
        if(handle==0||!Native.GetMonitorInfo(handle,ref m)||m.Device!=d.Id||
           m.Monitor.Left!=r.X||m.Monitor.Top!=r.Y||m.Monitor.Right!=r.Right||m.Monitor.Bottom!=r.Bottom)return false;
        area=Rectangle.FromLTRB(m.Work.Left,m.Work.Top,m.Work.Right,m.Work.Bottom);
        return true;
    }
    internal static List<BarDisplay> Local()
    {
        List<BarDisplay> result=[];
        foreach(var d in Native.Displays()){
            if(!Current(d,out var area)||area.Width<=0||area.Height<=0)continue;
            // Only for saved placement. The active display ID and bounds control routing.
            var device=new MonitorDevice{Size=Marshal.SizeOf<MonitorDevice>()};
            string key=EnumDisplayDevices(d.Id,0,ref device,1)&&!string.IsNullOrWhiteSpace(device.Interface)
                ?device.Interface:d.Id;
            result.Add(new(d,area,key));
        }
        return result;
    }
    internal Point? Position(Settings s)
    {
        if(s.BarOffsets.TryGetValue(Key,out var offset))
            return new Point(Area.Left+offset.X,Area.Top+offset.Y);
        return s.CaptureBarPosition is {} old&&Area.Contains(old)?old:null;
    }
    internal void Save(Settings s,Point p)=>s.BarOffsets[Key]=new Point(p.X-Area.Left,p.Y-Area.Top);
}

internal sealed partial class SettingsForm
{
    private readonly Dictionary<string,CaptureBar> bars=[];
    private Action? refreshBars;
    private bool barRefreshPending;
    private void ScheduleBars()
    {
        if(barRefreshPending||refreshBars==null||!settings.ShowCaptureBar||!IsHandleCreated||Disposing||IsDisposed)return;
        barRefreshPending=true;
        BeginInvoke(()=>{
            barRefreshPending=false;
            if(!IsDisposed&&!Disposing&&settings.ShowCaptureBar)refreshBars?.Invoke();
        });
    }
    private void DisposeBars(){
        foreach(var b in bars.Values)b.Dispose();
        bars.Clear();
    }
    private void AddCaptureBar(ContextMenuStrip menu,Action? saveFixture=null,Func<List<BarDisplay>>? displays=null)
    {
        var toggle=new ToolStripMenuItem("Floating Capture && Paste");
        menu.Items.Add(toggle);
        void Persist()
        {
            try {if(saveFixture==null)settings.Save();else saveFixture();}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {CollectionNotification("Toolbar preference could not be saved.");}
        }
        void RefreshLocal(bool raise)
        {
            var local=displays?.Invoke()??BarDisplay.Local();
            foreach(var id in bars.Keys.Where(id=>local.All(d=>d.Display.Id!=id)).ToArray()){
                bars[id].Dispose();bars.Remove(id);
            }
            foreach(var d in local){
                var id=d.Display.Id;
                if(!bars.TryGetValue(id,out var b)){
                    b=new CaptureBar(()=>Engine,Palette,()=>ShowBar(false),p=>{
                        bars[id].Assigned!.Save(settings,p);Persist();
                    },ScheduleBars);
                    bars.Add(id,b);
                }
                if(!raise&&b.Visible&&b.Assigned==d&&d.Area.Contains(b.Bounds))continue;
                b.Assigned=d;
                if(!b.ShowAt(d.Position(settings)))CollectionNotification("Windows could not show a toolbar. Check the current desktop.");
            }
        }
        refreshBars=()=>RefreshLocal(false);
        void ShowBar(bool show,bool save=true)
        {
            toggle.Checked=settings.ShowCaptureBar=show;
            if(show)RefreshLocal(true);
            else foreach(var b in bars.Values)b.Hide();
            if(save)Persist();
        }
        toggle.Click+=(_,_)=>ShowBar(!toggle.Checked);
        if(settings.ShowCaptureBar)ShowBar(true,false);
    }
}

// Independent of the settings window so minimizing settings leaves the strip available.
internal sealed class CaptureBar : Form
{
    [DllImport("user32.dll")] private static extern int GetMessageTime();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window,int command);
    private sealed class ToolButton : Button
    {
        internal ToolButton(string label,string name,int x,int width)
        {
            Text=label;AccessibleName=name;TabStop=false;FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;UseVisualStyleBackColor=false;
            SetStyle(ControlStyles.Selectable,false);
            SetBounds(x,4,width,40);
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x21){m.Result=3;return;} // WM_MOUSEACTIVATE / MA_NOACTIVATE
            base.WndProc(ref m);
        }
    }
    private readonly ToolButton capture=new("Capture","Capture screenshot",22,78);
    private readonly ToolButton paste=new("Paste","Paste at current focus",103,64);
    private readonly ToolButton up=new("Page Up","Page Up",170,80);
    private readonly ToolButton down=new("Page Down","Page Down",253,96);
    private readonly ToolButton dismiss=new("×","Hide toolbars",352,32);
    internal BarDisplay? Assigned;
    private readonly Action? refresh;
    private readonly System.Windows.Forms.Timer feedback=new(){Interval=2000};
    private readonly Action<Point> moved;
    private readonly Action hide;
    private Point? drag;
    private ToolbarGesture? press;
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams {
        get {var cp=base.CreateParams;cp.ExStyle|=0x08000000|0x80|0x8;return cp;} // NOACTIVATE, TOOLWINDOW, TOPMOST
    }
    internal CaptureBar(Func<Controller?> engine,WindowPalette palette,Action hide,Action<Point> moved,Action? refresh=null)
    {
        this.refresh=refresh;this.moved=moved;this.hide=hide;
        Text="DeskBridge Capture and Paste";StartPosition=FormStartPosition.Manual;
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(388,48);DoubleBuffered=true;SetStyle(ControlStyles.Selectable,false);
        Controls.AddRange([capture,paste,up,down,dismiss]);SetPalette(palette);
        dismiss.Click+=(_,_)=>hide();
        Bind(capture,ShortcutAction.CaptureScreen);
        Bind(paste,ShortcutAction.Paste);
        Bind(up,null,33);Bind(down,null,34);
        feedback.Tick+=(_,_)=>{feedback.Stop();paste.Text="Paste";capture.Text="Capture";up.Text="Page Up";down.Text="Page Down";};
        void Bind(Button button,ShortcutAction? action,int page=0)
        {
            string label=button.Text;
            void Refuse(){button.Text=action==ShortcutAction.Paste?"Refused":"Blocked";feedback.Stop();feedback.Start();}
            button.MouseDown+=(_,e)=>{
                press=null;
                if(e.Button!=MouseButtons.Left||!Fresh())return;
                try{press=engine()?.BeginToolbar(action,Assigned?.Display,page);}catch(InvalidOperationException){}
            };
            button.MouseUp+=(_,e)=>{
                var gesture=press;press=null;
                if(e.Button!=MouseButtons.Left||!button.ClientRectangle.Contains(e.Location))return;
                try{
                    if(gesture!=null&&gesture.Action==action&&gesture.Page==page&&gesture.Display==Assigned?.Display&&Fresh()&&engine()?.FinishToolbar(gesture)==true){
                        button.Text=label;return;
                    }
                }catch(InvalidOperationException){}
                Refuse();
            };
            button.MouseCaptureChanged+=(_,_)=>{if(!button.Capture)press=null;};
        }
    }
    private static bool Fresh()=>unchecked((uint)(Environment.TickCount-GetMessageTime()))<=RecoveryChannel.EventMs;
    internal void SetPalette(WindowPalette palette)
    {
        BackColor=palette.Field;ForeColor=palette.Muted;
        capture.BackColor=palette.Accent;capture.ForeColor=palette.OnAccent;
        paste.BackColor=palette.Surface;paste.ForeColor=palette.Text;
        up.BackColor=down.BackColor=palette.Surface;up.ForeColor=down.ForeColor=palette.Text;
        dismiss.BackColor=palette.Field;dismiss.ForeColor=palette.Text;
    }
    internal static Point Fit(Point pt,Size size,Rectangle area)=>new(
        Math.Clamp(pt.X,area.Left,Math.Max(area.Left,area.Right-size.Width)),
        Math.Clamp(pt.Y,area.Top,Math.Max(area.Top,area.Bottom-size.Height)));
    internal static Point Placement(Point? saved,Size size,Rectangle area)
    {
        // A missing monitor should not leave a tiny strip in a far corner.
        var point=saved is {} p&&area.Contains(p)?p:
            new Point(area.Left+(area.Width-size.Width)/2,area.Top+(area.Height-size.Height)/3);
        return Fit(point,size,area);
    }
    internal bool ShowAt(Point? saved)
    {
        press=null;drag=null;
        var area=Assigned?.Area??Screen.FromPoint(Cursor.Position).WorkingArea;
        Location=Placement(saved,Size,area);
        Show();
        FitButtons(area.Width);
        if(IsIconic(Handle))ShowWindow(Handle,4); // SW_SHOWNOACTIVATE
        // Show() can preserve an old place behind another topmost window.
        // Raise once per show, without taking keyboard focus or moving the owner.
        const uint flags=0x0001|0x0010|0x0040|0x0200; // NOSIZE, NOACTIVATE, SHOWWINDOW, NOOWNERZORDER
        var pos=Placement(saved,Size,area); // final per-monitor DPI size
        if(!SetWindowPos(Handle,-1,pos.X,pos.Y,0,0,flags)||!IsWindowVisible(Handle)||IsIconic(Handle)){
            Hide();
            return false;
        }
        Invalidate(true);
        return true;
    }
    // A narrow portrait work area can be smaller than one full row at high DPI.
    private void FitButtons(int available)
    {
        int Px(int value)=>LogicalToDeviceUnits(value);
        bool compact=available<Px(388);
        SuspendLayout();
        try{
            ClientSize=new(Px(compact?238:388),Px(compact?92:48));
            void Place(Button b,int x,int y,int width)=>b.SetBounds(Px(x),Px(y),Px(width),Px(40));
            Place(capture,22,4,compact?80:78);
            Place(paste,compact?105:103,4,compact?96:64);
            Place(up,compact?22:170,compact?48:4,80);
            Place(down,compact?105:253,compact?48:4,96);
            Place(dismiss,compact?202:352,4,32);
        }finally{ResumeLayout();}
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var dots=new SolidBrush(ForeColor);
        int d=Math.Max(2,LogicalToDeviceUnits(2));
        for(int x=-1;x<=1;x+=2)
            for(int y=-1;y<=1;y++)
                e.Graphics.FillEllipse(dots,capture.Left/2+x*d-d/2,Height/2+y*2*d-d/2,d,d);
    }
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x21){m.Result=3;return;}
        base.WndProc(ref m);
        if(m.Msg is 0x7e or 0x2e0 && Visible && drag==null) // WM_DISPLAYCHANGE / WM_DPICHANGED
        {
            press=null;refresh?.Invoke();
        }
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if(e.Button==MouseButtons.Left){drag=e.Location;Capture=true;}
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(drag is {} offset&&Capture)Location=Fit(Cursor.Position-new Size(offset),Size,Assigned?.Area??Screen.FromControl(this).WorkingArea);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if(drag==null)return;
        drag=null;Capture=false;
        Location=Fit(Location,Size,Assigned?.Area??Screen.FromControl(this).WorkingArea);moved(Location);
    }
    protected override void OnMouseCaptureChanged(EventArgs e){if(!Capture)drag=null;base.OnMouseCaptureChanged(e);}
    protected override void OnVisibleChanged(EventArgs e){press=null;base.OnVisibleChanged(e);}
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;hide();}
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing){if(disposing)feedback.Dispose();base.Dispose(disposing);}
}
