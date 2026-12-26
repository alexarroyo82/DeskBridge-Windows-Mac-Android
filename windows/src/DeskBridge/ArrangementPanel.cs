using System.Drawing.Drawing2D;
using DeskBridge.Core;
using MapLayout = DeskBridge.Core.Layout;

namespace DeskBridge;

internal sealed partial class ArrangementPanel : Panel
{
    internal WindowPalette? Palette;
    internal List<Placement> Placements {get;private set;}=[];
    internal Box RemoteBox {get;private set;}=new(1920,0,1280,853);
    private List<DisplayInfo> displays=[];
    private DisplayInfo? remote;
    private bool defaultLeft;
    internal Box? MacBox {get;private set;}
    private List<DisplayInfo> macDisplays=[];
    private Box macBounds=new(0,0,1280,720);
    internal IEnumerable<RemoteRegion> Regions { get {
        if(remote is not null)yield return new(DeviceSlots.Surface,remote,RemoteBox);
        if(MacBox is {} m)foreach(var d in macDisplays)yield return new(DeviceSlots.Mac,d,new(m.X+(d.Bounds.X-macBounds.X)*m.Width/macBounds.Width,m.Y+(d.Bounds.Y-macBounds.Y)*m.Height/macBounds.Height,d.Bounds.Width*m.Width/macBounds.Width,d.Bounds.Height*m.Height/macBounds.Height));
    }}
    internal void SetMacDisplays(List<DisplayInfo> list,Settings settings)
    {
        macDisplays=list;var first=displays.FirstOrDefault(d=>d.Primary)??displays.FirstOrDefault();
        if(list.Count>0){double x=list.Min(d=>d.Bounds.X),y=list.Min(d=>d.Bounds.Y);macBounds=new(x,y,list.Max(d=>d.Bounds.Right)-x,list.Max(d=>d.Bounds.Bottom)-y);}
        double scale=(first?.DpiX??96)/(list.FirstOrDefault()?.DpiX??96);
        var b=first?.Bounds??new Box(0,0,1280,720);double w=macBounds.Width*scale,h=macBounds.Height*scale;
        if(list.Count>0)SizeFor(-3,w,h,settings,ref w,ref h);
        MacBox=settings.MacMap is {} saved?saved with {Width=w,Height=h}:new(b.X+(b.Width-w)/2,Placements.Select(p=>p.Map.Y).DefaultIfEmpty(b.Y).Min()-h,w,h);Invalidate();
    }
    private double zoom=.15,originX,originY;
    private int selected=-2;
    private Point mouseStart;
    private Box? dragStart;
    private readonly ToolTip details=new();
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Editable {get;set;}=true;
    internal ArrangementPanel()
    {
        DoubleBuffered=true;BackColor=Color.FromArgb(245,247,250);BorderStyle=BorderStyle.FixedSingle;
        Resize+=(_,_)=>Invalidate();
    }
    internal void SetDisplays(List<DisplayInfo> local,DisplayInfo? remoteDisplay,Settings settings,bool preferLeft=false)
    {
        dragStart=null;editingVersion++;sizes.Clear();displays=local;remote=remoteDisplay;defaultLeft=preferLeft;
        bool same=settings.TopologySignature==Controller.Signature(local);
        Placements=local.Select((d,i)=>{
            double width=d.Bounds.Width,height=d.Bounds.Height;
            SizeFor(i,width,height,settings,ref width,ref height);
            var position=same?settings.Placements.FirstOrDefault(p=>p.Id==d.Id)?.Map??d.Bounds:d.Bounds;
            return new Placement(d.Id,position with {Width=width,Height=height});
        }).ToList();
        var primary=local.FirstOrDefault(d=>d.Primary)??local.FirstOrDefault();
        double scale=remote is null?1:(primary?.DpiX??96)/remote.DpiX;
        double w=remote?.Bounds.Width*scale??1280,h=remote?.Bounds.Height*scale??853;
        if(remote is not null)SizeFor(-1,w,h,settings,ref w,ref h);
        var first=primary?.Bounds??new Box(0,0,1920,1080);
        RemoteBox=settings.RemoteMap is {} saved && same?saved with {Width=w,Height=h}:new(preferLeft?Placements.Select(p=>p.Map.X).DefaultIfEmpty(first.X).Min()-w:first.Right,first.Y,w,h);
        if(!same||settings.RemoteMap is null||settings.DisplaySizes.Count==0)RemoteBox=MapLayout.Snap(RemoteBox,Placements.Select(p=>p.Map));Invalidate();
    }
    internal void ResetLayout()
    {
        if(sizes.TryGetValue(-1,out var surface))RemoteBox=RemoteBox with {Width=surface.Width,Height=surface.Height};
        if(sizes.TryGetValue(-3,out var mac)&&MacBox is {} box)MacBox=box with {Width=mac.Width,Height=mac.Height};
        editingVersion++;Placements=displays.Select(d=>new Placement(d.Id,d.Bounds)).ToList();
        var b=(displays.FirstOrDefault(d=>d.Primary)??displays.First()).Bounds;
        RemoteBox=MapLayout.Snap(RemoteBox with {X=defaultLeft?Placements.Min(p=>p.Map.X)-RemoteBox.Width:b.Right,Y=b.Y},Placements.Select(p=>p.Map));if(MacBox is {} m)MacBox=m with {X=b.X+(b.Width-m.Width)/2,Y=Placements.Min(p=>p.Map.Y)-m.Height};Invalidate();
    }
    internal string? ValidateLayout()
    {
        if(Regions.Any(r=>!r.Map.Valid))return "A remote display would be outside the virtual size range.";
        if(Placements.Any(p=>!p.Map.Valid)||!RemoteBox.Valid)return "Layout dimensions are invalid.";
        for(int i=0;i<Placements.Count;i++)for(int j=i+1;j<Placements.Count;j++)if(Placements[i].Map.Overlaps(Placements[j].Map))return "Desktop rectangles must not overlap.";
        if(Placements.Any(p=>p.Map.Overlaps(RemoteBox)))return "Surface must touch an edge without overlapping a desktop rectangle.";
        if(MacBox is {} mac) {
            var boxes=Placements.Select(p=>p.Map).Append(RemoteBox).Append(mac).ToList();
            if(!mac.Valid||boxes.Take(boxes.Count-1).Any(mac.Overlaps))return "Mac rectangle must not overlap other displays.";
            var regions=Regions.Where(r=>r.Device==DeviceSlots.Mac).ToList();
            regions.Add(new(DeviceSlots.Surface,remote??new("S","Surface",RemoteBox,96,96,true),RemoteBox));
            if(macDisplays.Count==0)regions.Add(new(DeviceSlots.Mac,new("M","Mac",mac,96,96,true),mac));
            return DeviceEdges.Reachable(Placements.Select(p=>p.Map).ToList(),regions,HasEntry)?null:"Each client needs an exposed physical edge or a connection via another reachable client.";
        }
        var portals=MapLayout.Portals(displays,Placements,RemoteBox);
        if(portals.Count==0)return "Move Surface beside a desktop rectangle so at least 32 map pixels share an edge.";
        return portals.Any(Exposed)?null:"This edge leads to another physical desktop monitor. Use an exposed outside edge.";
    }
    private bool HasEntry(Box remoteMap)=>MapLayout.Portals(displays,Placements,remoteMap).Any(Exposed);

    private bool Exposed(Portal p)
    {
        // The first usable physical pixel is either the portal start or just
        // past a neighbouring monitor. Test both, including partial coverage.
        var b=p.Local.Bounds;
        double origin=p.Vertical?b.Y:b.X;
        double offset=p.Vertical?p.LocalMap.Y:p.LocalMap.X;
        double ratio=p.Vertical?b.Height/p.LocalMap.Height:b.Width/p.LocalMap.Width;
        double start=Math.Ceiling(origin+(p.Start-offset)*ratio);
        double end=origin+(p.End-offset)*ratio;
        foreach(double along in displays.Select(d=>p.Vertical?d.Bounds.Bottom:d.Bounds.Right).Prepend(start)) {
            if(along<start||along>=end)continue;
            var outside=p.Edge switch {Edge.Left=>new Vec(b.X-1,along),Edge.Right=>new Vec(b.Right,along),
                Edge.Top=>new Vec(along,b.Y-1),_=>new Vec(along,b.Bottom)};
            if(!displays.Any(d=>d.Id!=p.Local.Id&&d.Bounds.Contains(outside)))return true;
        }
        return false;
    }
    private RectangleF ScreenBox(Box b)=>new((float)(originX+b.X*zoom),(float)(originY+b.Y*zoom),(float)(b.Width*zoom),(float)(b.Height*zoom));
    private LayoutDisplay[]? hostLayout;
    private bool connectedForLayout;
    private bool surfaceAvailable, macAvailable;

    internal void PresentHostLayout(LayoutDisplay[]? layout,bool connected)
    {
        hostLayout=layout;
        connectedForLayout=connected;
        Invalidate();
    }

    internal IReadOnlyList<LayoutDisplay>? ReceivedLayout()=>hostLayout;

    internal void SetAvailability(bool surface,bool mac)
    {
        surfaceAvailable=surface;
        macAvailable=mac;
        Invalidate();
    }

    internal LayoutDisplay[] DescribeLayout()=>
        [..Placements.Select((placement,index)=>new LayoutDisplay(DeviceSlots.Desktop,displays[index],placement.Map,true)),
         ..Regions.Select(region=>new LayoutDisplay(region.Device,region.Display,region.Map,
             region.Device==DeviceSlots.Surface?surfaceAvailable:macAvailable))];

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float scale=DeviceDpi/96f;
        float margin=14*scale;
        if(ClientSize.Width<=margin*2||ClientSize.Height<=margin*3+Font.Height)return;
        using var titleBrush=new SolidBrush(Palette?.Muted ?? Color.FromArgb(80,87,97));
        string caption=Editable?"Drag to move · right-click to resize or align · Apply layout to save":
            hostLayout is not null?"Layout is configured on the Host":
            connectedForLayout?"The Host has not shared an arrangement for this session.":"Connect to view the Host arrangement.";
        e.Graphics.DrawString(caption,Font,titleBrush,new RectangleF(margin,8*scale,
            ClientSize.Width-2*margin,Font.Height*2));

        LayoutDisplay[] items=Editable?DescribeLayout():hostLayout??[];
        if(items.Length==0)return;
        bool placeholderSurface=Editable&&remote is null;
        bool placeholderMac=Editable&&macDisplays.Count==0&&MacBox is not null;
        var all=items.Select(item=>item.Map).ToList();
        if(placeholderSurface)all.Add(RemoteBox);
        if(placeholderMac)all.Add(MacBox!);
        double minX=all.Min(b=>b.X),minY=all.Min(b=>b.Y),maxX=all.Max(b=>b.Right),maxY=all.Max(b=>b.Bottom);
        // Freeze the camera during dragging so pointer motion remains one-to-one.
        if(dragStart is null) {
            float captionSpace=Font.Height+margin;
            zoom=Math.Min((ClientSize.Width-2*margin)/Math.Max(1,maxX-minX),
                (ClientSize.Height-captionSpace-2*margin)/Math.Max(1,maxY-minY));
            zoom=Math.Min(zoom,.6*scale);
            originX=(ClientSize.Width-(maxX-minX)*zoom)/2-minX*zoom;
            originY=captionSpace+(ClientSize.Height-captionSpace-(maxY-minY)*zoom)/2-minY*zoom;
        }
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        int desktop=0,mac=0;
        foreach(var item in items)
        {
            (string number,int marker)=item.Device switch {
                DeviceSlots.Surface=>(LayoutView.Badge(item.Device,1),-1),
                DeviceSlots.Mac=>(LayoutView.Badge(item.Device,++mac),-3),
                _=>(LayoutView.Badge(item.Device,++desktop),desktop-1)
            };
            Draw(e.Graphics,item.Map,number,item.Display,item.Device!=DeviceSlots.Desktop,
                Editable&&selected==marker,item.Available);
        }
        if(placeholderSurface)Draw(e.Graphics,RemoteBox,"S",null,true,selected==-1);
        if(placeholderMac)Draw(e.Graphics,MacBox!,"M",new("pending","Mac · pair to detect",MacBox!,96,96,true),true,selected==-3);
    }

    private void Draw(Graphics g,Box b,string number,DisplayInfo? info,bool surface,bool selectedItem,bool available=true)
    {
        var rect=ScreenBox(b);
        using var fill=new SolidBrush(surface&&available?(Palette?.Accent ?? Color.FromArgb(0,103,192)):(Palette?.Surface ?? Color.FromArgb(222,231,241)));
        using var border=new Pen(selectedItem?(Palette?.Accent ?? Color.FromArgb(0,65,135)):(Palette?.Border ?? Color.FromArgb(110,135,160)),selectedItem?3:1);
        g.FillRectangle(fill,rect);g.DrawRectangle(border,rect.X,rect.Y,rect.Width,rect.Height);
        Color color=surface&&available?(Palette?.OnAccent ?? Color.White):(Palette?.Text ?? Color.FromArgb(30,45,63));
        float scale=DeviceDpi/96f;
        var content=Rectangle.Inflate(Rectangle.Truncate(rect),-(int)(4*scale),-(int)(4*scale));
        if(content.Width<18*scale||content.Height<15*scale)return;
        using var badge=new Font("Segoe UI",Math.Clamp(rect.Height/5,13*scale,25*scale),FontStyle.Bold,GraphicsUnit.Pixel);
        using var detail=new Font("Segoe UI",11*scale,FontStyle.Regular,GraphicsUnit.Pixel);
        const TextFormatFlags format=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|
            TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.PreserveGraphicsClipping|TextFormatFlags.NoPadding;
        if(content.Height<badge.Height+detail.Height*2||content.Width<100*scale){
            TextRenderer.DrawText(g,number,badge,content,color,format);return;
        }
        int total=badge.Height+detail.Height*2;
        var row=new Rectangle(content.X,content.Y+(content.Height-total)/2,content.Width,badge.Height);
        TextRenderer.DrawText(g,number,badge,row,color,format);
        row.Y+=row.Height;row.Height=detail.Height;
        TextRenderer.DrawText(g,info?.Name??"Surface",detail,row,color,format);
        row.Y+=row.Height;
        TextRenderer.DrawText(g,available?Dimensions(info):"Unavailable",detail,row,color,format);
    }
    private static string Dimensions(DisplayInfo? info)=>info is null?"Pair to detect":
        $"{info.Bounds.Width:0} × {info.Bounds.Height:0} · {info.DpiX/96:P0}";

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);if(!Editable || e.Button is not (MouseButtons.Left or MouseButtons.Right))return;
        selected=MacBox is {} mb&&ScreenBox(mb).Contains(e.Location)?-3:ScreenBox(RemoteBox).Contains(e.Location)?-1:Placements.FindLastIndex(p=>ScreenBox(p.Map).Contains(e.Location));
        if(selected!=-3&&selected<0 && !ScreenBox(RemoteBox).Contains(e.Location)) {selected=-2;return;}
        if(e.Button==MouseButtons.Right){EditDisplay(selected);return;}
        dragStart=selected==-3?MacBox:selected==-1?RemoteBox:Placements[selected].Map;mouseStart=e.Location;if(FindForm()?.Visible==true)Capture=true;Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(dragStart is null){
            var item=(Editable?DescribeLayout():hostLayout??[]).LastOrDefault(x=>ScreenBox(x.Map).Contains(e.Location));
            string label=item is null?"":$"{item.Display.Name}\n{Dimensions(item.Display)}"+(item.Available?"":" · Unavailable");
            if(details.GetToolTip(this)!=label)details.SetToolTip(this,label);
            return;
        }
        var b=dragStart with {X=dragStart.X+(e.X-mouseStart.X)/zoom,Y=dragStart.Y+(e.Y-mouseStart.Y)/zoom};
        if(selected==-3)MacBox=b;else if(selected==-1)RemoteBox=b;else Placements[selected]=Placements[selected] with {Map=b};Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);if(dragStart is null)return;
        if(selected==-3&&MacBox is {} mac)MacBox=MapLayout.Snap(mac,Placements.Select(p=>p.Map).Append(RemoteBox));
        else if(selected==-1)RemoteBox=MapLayout.Snap(RemoteBox,Placements.Select(p=>p.Map).Concat(MacBox is {} m?new[]{m}:Array.Empty<Box>()));
        else {var b=Placements[selected].Map;Placements[selected]=Placements[selected] with {Map=b with {X=Math.Round(b.X),Y=Math.Round(b.Y)}};RemoteBox=MapLayout.Snap(RemoteBox,Placements.Select(p=>p.Map));}
        dragStart=null;if(Capture)Capture=false;Invalidate();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)details.Dispose();
        base.Dispose(disposing);
    }
}
