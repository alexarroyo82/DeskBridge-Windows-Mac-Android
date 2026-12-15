using DeskBridge.Core;

namespace DeskBridge;

internal sealed class IdentifyOverlay : Form
{
    internal const int DurationMs=2500;
    private const int Transparent=0x20,ToolWindow=0x80,NoActivate=0x08000000;
    private readonly Font captionFont=new("Segoe UI",22);
    internal string DisplayId {get;}
    internal string Badge {get;}

    internal IdentifyOverlay(DisplayInfo display,string badge,string device,WindowPalette palette)
    {
        DisplayId=display.Id;Badge=badge;
        FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;
        ShowInTaskbar=false;TopMost=true;Opacity=.96;
        BackColor=palette.Accent;ForeColor=palette.OnAccent;
        var screen=display.Bounds;
        int width=(int)Math.Min(320,screen.Width),height=(int)Math.Min(140,screen.Height);
        Bounds=new((int)(screen.X+(screen.Width-width)/2),(int)(screen.Y+(screen.Height-height)/2),width,height);
        Controls.Add(new Label{Dock=DockStyle.Fill,Text=badge+"\n"+device,Font=captionFont,TextAlign=ContentAlignment.MiddleCenter});
    }
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams
    {
        get {
            var parameters=base.CreateParams;
            // Opacity supplies the layered-window style. Transparent lets
            // input pass to the underlying window without activating us.
            parameters.ExStyle|=Transparent|ToolWindow|NoActivate;
            return parameters;
        }
    }
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if(disposing)captionFont.Dispose();
    }
}
