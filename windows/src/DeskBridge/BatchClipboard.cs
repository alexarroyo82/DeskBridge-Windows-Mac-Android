using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskBridge;

internal interface IBatchClipboard : IDisposable
{
    bool Owns {get;}
    uint Sequence=>0;
    bool TargetRead {get;}
    bool OtherRead {get;}
    void SaveOriginal();
    void Publish(ClipboardPicture picture,uint process,string? screenshotId=null);
    bool ClearFinal();
    void PasteWillBeIssued();
    bool Restore();
    bool RenderMessage(int message,nint parameter);
}
internal sealed class BatchClipboard(nint owner) : IBatchClipboard
{
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    private bool published;
    private uint initialSequence;
    private uint publishedSequence;
    private string? publicationToken;
    private byte[]? expectedHash;
    private int expectedLength;
    public uint Sequence=>publishedSequence;
    public bool Owns=>published&&GetClipboardOwner()==owner;
    public bool TargetRead=>false;
    public bool OtherRead=>false;
    // Screenshot Paste is an explicit clipboard replacement, as in 1.2.1.
    // Do not enumerate private formats or restore old content over delayed readers.
    public void SaveOriginal()=>initialSequence=Native.GetClipboardSequenceNumber();
    public void Publish(ClipboardPicture picture,uint process,string? screenshotId=null)
    {
        publicationToken=Guid.NewGuid().ToString();expectedHash=System.Security.Cryptography.SHA256.HashData(picture.Png);expectedLength=picture.Png.Length;
        WindowsClipboard.WriteGuarded(owner,new(Image:picture,ScreenshotId:publicationToken),()=>published?Owns:Native.GetClipboardSequenceNumber()==initialSequence);
        published=true;publishedSequence=Native.GetClipboardSequenceNumber();
    }
    public bool ClearFinal()=>publicationToken is {} id&&WindowsClipboard.ClearScreenshot(owner,id,publishedSequence);
    public void PasteWillBeIssued()
    {
        if(!published||publicationToken is null||expectedHash is null||!WindowsClipboard.VerifyScreenshot(owner,publicationToken,expectedHash,expectedLength,out var readySequence))throw new InvalidOperationException("Expected screenshot publication is not ready; no Paste issued.");
        publishedSequence=readySequence;
    }
    public bool RenderMessage(int message,nint parameter)=>false;
    public bool Restore()=>true; // Last image remains available to slow consumers.
    public void Dispose() { }
}
internal readonly record struct BatchFocus(nint Window,nint Focus,uint Process);
internal static class BatchEnvironment
{
    [StructLayout(LayoutKind.Sequential)] private struct RECT {public int L,T,R,B;}
    [StructLayout(LayoutKind.Sequential)] private struct GUIINFO {public int Size;public uint Flags;public nint Active,Focus,Capture,MenuOwner,MoveSize,Caret;public RECT CaretRect;}
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread,ref GUIINFO info);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent,nint child);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out RECT bounds);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    internal static bool OnDisplay(BatchFocus target,DeskBridge.Core.DisplayInfo d)
    {
        // Allow invisible resize borders of maximized windows, reject spanning destinations.
        bool Fits(nint hwnd){
            if(!IsWindowVisible(hwnd)||IsIconic(hwnd)||!GetWindowRect(hwnd,out var r))return false;
            return FitsDisplay(Rectangle.FromLTRB(r.L,r.T,r.R,r.B),d);
        }
        return Fits(target.Window)&&(target.Focus==target.Window||Fits(target.Focus));
    }
    internal static bool FitsDisplay(Rectangle r,DeskBridge.Core.DisplayInfo d)
    {
        var b=d.Bounds;int border=(int)Math.Ceiling(12*d.DpiX/96);
        return r.Width>0&&r.Height>0&&b.Contains(new(r.Left+r.Width/2,r.Top+r.Height/2))&&
            r.Left>=b.X-border&&r.Top>=b.Y-border&&r.Right<=b.Right+border&&r.Bottom<=b.Bottom+border;
    }
    internal static BatchFocus ToolbarFocus()
    {
        var target=Focus();
        var thread=GetWindowThreadProcessId(target.Window,out uint pid);
        var state=new GUIINFO {Size=Marshal.SizeOf<GUIINFO>()};
        // Reject menus, system move/resize loops, shell desktop and ambiguous focus.
        if(thread==0||pid!=target.Process||target.Window==GetShellWindow()||
           !GetGUIThreadInfo(thread,ref state)||state.Active!=target.Window||state.Focus!=target.Focus||
           state.MenuOwner!=0||state.MoveSize!=0||(state.Flags&0x1e)!=0||
           (state.Focus!=target.Window&&!IsChild(target.Window,state.Focus))||GetForegroundWindow()!=target.Window)
            throw new InvalidOperationException("Focus the destination before using Paste.");
        return target;
    }
    internal static BatchFocus Focus()
    {
        nint window=GetForegroundWindow();uint thread=GetWindowThreadProcessId(window,out uint pid);var info=new GUIINFO {Size=Marshal.SizeOf<GUIINFO>()};
        if(window==0||pid==0||!GetGUIThreadInfo(thread,ref info))throw new InvalidOperationException("Cannot identify the paste destination window.");return new(window,info.Focus,pid);
    }
}

