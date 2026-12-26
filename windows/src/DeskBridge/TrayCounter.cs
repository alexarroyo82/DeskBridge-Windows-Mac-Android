using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge;

// The same immutable projection feeds Settings, menu, tooltip and numeric icon.
// Pending/failed slots retain their recovery identity but are never screenshots.
internal readonly record struct CollectionCounter(int Captured,int Pending,int Failed,string Origin,int Limit=15)
{
    internal static CollectionCounter From(CollectionState state)=>new(state.CapturedCount,state.PendingCount,state.FailedCount,state.Origin,state.Limit);
    internal string Label=>$"Screenshots: {Captured}/{Limit}"+(Pending>0?$" · {Pending} pending":"")+(Failed>0?$" · {Failed} failed":"")+(Origin=="Fresh"?"":Origin=="Recovery"?" · restored recovery":" · restored collection");
    internal string Tooltip(string connection)=>$"DeskBridge — {connection} — {Captured}/{Limit} screenshots"+(Origin=="Fresh"?"":" (restored)");
}

internal sealed class TrayCounter : IDisposable
{
    private Icon? icon;
    private int count=-1,size;
    private bool disposed;
    internal int RenderCount {get;private set;}
    internal static Bitmap Render(int count,int size)
    {
        if(count is <0 or >ScreenshotCollection.MaxCount||size is <16 or >128)throw new ArgumentOutOfRangeException();
        var bitmap=new Bitmap(size,size,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g=Graphics.FromImage(bitmap);g.SmoothingMode=SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var background=new SolidBrush(Color.FromArgb(0,68,120));
        using var outline=new Pen(Color.White,Math.Max(1,size/24f));
        g.FillRectangle(background,0,0,size,size);g.DrawRectangle(outline,.5f,.5f,size-1,size-1);
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        using var font=new Font("Segoe UI",size*(count<10?.86f:.67f),FontStyle.Bold,GraphicsUnit.Pixel);
        using var format=new StringFormat(StringFormat.GenericTypographic) {Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap};
        g.DrawString(count.ToString(System.Globalization.CultureInfo.InvariantCulture),font,Brushes.White,new RectangleF(0,-size*.035f,size,size),format);
        return bitmap;
    }
    // Clone the HICON before destroying GetHicon's caller-owned native handle.
    private static Icon Create(int count,int size)
    {
        using var bitmap=Render(count,size);nint handle=bitmap.GetHicon();
        try {using var wrapper=Icon.FromHandle(handle);return (Icon)wrapper.Clone();}
        finally {DestroyIcon(handle);}
    }
    internal bool Update(int value,int dpi,Action<Icon> setIcon)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        int pixels=Math.Clamp((int)Math.Round(16*dpi/96.0),16,64);
        if(count==value&&size==pixels)return false;
        var next=Create(value,pixels);
        try {setIcon(next);}catch {next.Dispose();throw;}
        var old=icon;icon=next;count=value;size=pixels;RenderCount++;old?.Dispose();return true;
    }
    public void Dispose() {if(disposed)return;disposed=true;icon?.Dispose();icon=null;}
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
