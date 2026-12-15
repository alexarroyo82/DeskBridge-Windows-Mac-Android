using System.Runtime.InteropServices;

namespace DeskBridge;

// Owner-operated VM fixture. It publishes only a fixed marker and intentionally
// replaces clipboard contents in that disposable desktop when explicitly armed.
internal sealed class RecoveryClipboardExercise : Form
{
    private const uint UnicodeText=13;
    private const string Marker="DeskBridge recovery lab marker\0";
    private readonly Label status=new(){Dock=DockStyle.Fill,Text="Ready. Use only in a disposable Windows guest with clipboard sharing disabled at the VM boundary.",Padding=new(10)};
    private readonly Button publish=new(){Dock=DockStyle.Top,Height=44,Text="Publish delayed test text in 5 seconds"};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=5000};
    private bool delayed;

    internal RecoveryClipboardExercise()
    {
        Text="DeskBridge native recovery lab · disposable VM only";
        ClientSize=new(570,135);
        Controls.Add(status);Controls.Add(publish);
        publish.Click+=(_,_)=>{publish.Enabled=false;status.Text="Armed. Move into the test receiver and hold a key or button.";timer.Start();};
        timer.Tick+=(_,_)=>{
            timer.Stop();
            if(!OpenClipboard(Handle)){status.Text="Clipboard unavailable. Retry in the VM.";publish.Enabled=true;return;}
            try{
                delayed=EmptyClipboard();
                if(delayed)_=SetClipboardData(UnicodeText,0);
            }finally{CloseClipboard();}
            status.Text=delayed?"Waiting for a renderer request from DeskBridge.":"The VM clipboard could not be prepared.";
            publish.Enabled=true;
        };
    }

    protected override void WndProc(ref Message message)
    {
        if(delayed&&message.Msg==0x0305&&message.WParam==(nint)UnicodeText){
            // Windows has opened the clipboard on the requesting thread.
            // Calling OpenClipboard here would interfere with that read.
            var started=DateTime.Now;
            Thread.Sleep(6000);
            bool rendered=RenderMarker();delayed=!rendered;
            status.Text=rendered?$"Rendered after six seconds. Request began {started:HH:mm:ss.fff}.":"The VM rejected the test marker.";
            message.Result=0;return;
        }
        if(delayed&&message.Msg==0x0306&&OpenClipboard(Handle)){
            try{if(GetClipboardOwner()==Handle)RenderMarker();}finally{CloseClipboard();}
        }
        if(message.Msg==0x0307)delayed=false;
        base.WndProc(ref message);
    }

    private static bool RenderMarker()
    {
        var chars=Marker.ToCharArray();
        nint memory=GlobalAlloc(2,(nuint)(chars.Length*sizeof(char)));
        if(memory==0)return false;
        nint data=GlobalLock(memory);
        if(data==0){GlobalFree(memory);return false;}
        Marshal.Copy(chars,0,data,chars.Length);GlobalUnlock(memory);
        if(SetClipboardData(UnicodeText,memory)!=0)return true;
        GlobalFree(memory);return false;
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing)timer.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format,nint data);
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags,nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
