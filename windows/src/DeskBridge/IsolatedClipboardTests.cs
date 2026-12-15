using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DeskBridge;

// A separate process enters its own NONINTERACTIVE station before WinForms is
// initialized. Windows supplies a separate clipboard per station. No station or
// desktop is ever made visible, and SendInput/hooks are never used by this mode.
internal static class IsolatedClipboardTests
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern nint CreateWindowStation(string? name,uint flags,uint access,nint security);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern nint CreateDesktop(string name,nint device,nint mode,uint flags,uint access,nint security);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool GetUserObjectInformation(nint handle,int index,nint buffer,uint bytes,out uint needed);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
    private sealed class OwnerWindow : NativeWindow,IDisposable
    {
        internal BatchClipboard? Publisher;
        internal OwnerWindow() {CreateHandle(new CreateParams {Caption="DeskBridge isolated clipboard test",Style=0});}
        protected override void WndProc(ref Message m) {if(Publisher?.RenderMessage(m.Msg,m.WParam)==true)return;base.WndProc(ref m);}
        public void Dispose()=>DestroyHandle();
    }
    internal static int Run(string output)
    {
        var results=new List<object>();int passed=0,failed=0;bool isolated=false;string stationName="",stage="CreateWindowStation";
        void Check(bool ok) {if(!ok)throw new Exception("Native clipboard assertion failed");}
        void Test(string name,Action action) {try {action();passed++;results.Add(new{Name=name,Passed=true});}catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString()});}}
        try {
            // A custom name requires elevation. CREATE_ONLY prevents reuse of
            // any existing station when Windows supplies the logon-based name.
            nint station=CreateWindowStation(null,1,0x2f,0);if(station==0)throw new Win32Exception();
            stage="Verify window station";
            nint buffer=Marshal.AllocHGlobal(1024);
            try {
                if(!GetUserObjectInformation(station,2,buffer,1024,out _))throw new Win32Exception();stationName=Marshal.PtrToStringUni(buffer)??"";
                if(stationName.Length==0||stationName.Equals("WinSta0",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Refusing interactive window station.");
                if(!GetUserObjectInformation(station,1,buffer,1024,out _))throw new Win32Exception();if((Marshal.ReadInt32(buffer,8)&1)!=0)throw new InvalidOperationException("Refusing visible station.");
            }finally {Marshal.FreeHGlobal(buffer);}
            stage="SetProcessWindowStation";if(!SetProcessWindowStation(station))throw new Win32Exception();
            stage="CreateDesktop";nint desktop=CreateDesktop("DeskBridgeClipboardTests",0,0,0,0x1ff,0);if(desktop==0)throw new Win32Exception();
            stage="SetThreadDesktop";if(!SetThreadDesktop(desktop))throw new Win32Exception();
            isolated=true;stage="Run private native clipboard cases";
            ApplicationConfiguration.Initialize();
            using var owner=new OwnerWindow();using var consumer=new OwnerWindow();
            byte[] Read(uint format,bool nullOwner=false) {
                if(!OpenClipboard(nullOwner?0:consumer.Handle))throw new Win32Exception();
                try {nint h=GetClipboardData(format);Check(h!=0);int n=checked((int)GlobalSize(h));nint p=GlobalLock(h);Check(p!=0);try{var b=new byte[n];Marshal.Copy(p,b,0,n);return b;}finally{GlobalUnlock(h);}}
                finally{CloseClipboard();}
            }
            const string original="Unrelated ordinary clipboard\r\n日本語 😀";
            byte[] pixels=Enumerable.Range(0,11*7*4).Select(i=>(byte)i).ToArray();var picture=ClipboardImageCodec.FromPixels((11,7,pixels));
            Test("Private station real Unicode clipboard write and read",()=> {WindowsClipboard.Write(owner.Handle,new(Text:original));Check(WindowsClipboard.Read(consumer.Handle)?.Text==original);});
            Test("Real atomic marked cleanup removes exact image but preserves newer same-owner data",()=> {
                string id=Guid.NewGuid().ToString();WindowsClipboard.Write(owner.Handle,new(Image:picture,ScreenshotId:id));uint seq=Native.GetClipboardSequenceNumber();Check(WindowsClipboard.ClearScreenshot(owner.Handle,id,seq));Check(WindowsClipboard.Read(consumer.Handle) is null);
                WindowsClipboard.Write(owner.Handle,new(Image:picture,ScreenshotId:id));seq=Native.GetClipboardSequenceNumber();WindowsClipboard.Write(owner.Handle,new(Text:original));Check(!WindowsClipboard.ClearScreenshot(owner.Handle,id,seq)&&WindowsClipboard.Read(consumer.Handle)?.Text==original);
            });
            Test("Real publication readback rejects same-owner replacement before Paste and cleanup",()=> {
                using var clip=new BatchClipboard(owner.Handle);clip.SaveOriginal();clip.Publish(picture,(uint)Environment.ProcessId);clip.PasteWillBeIssued();
                WindowsClipboard.Write(owner.Handle,new(Text:original));bool rejected=false;try {clip.PasteWillBeIssued();}catch(InvalidOperationException){rejected=true;}
                Check(rejected&&!clip.ClearFinal()&&WindowsClipboard.Read(consumer.Handle)?.Text==original);
            });
            Test("Eager PNG paste data works with OpenClipboard(NULL) and preserves pixels",()=> {
                using var clip=new BatchClipboard(owner.Handle);owner.Publisher=clip;clip.SaveOriginal();clip.Publish(picture,(uint)Environment.ProcessId);clip.PasteWillBeIssued();
                Check(IsClipboardFormatAvailable(8)&&IsClipboardFormatAvailable(17));var decoded=ClipboardImageCodec.DecodePng(Read(RegisterClipboardFormat("PNG"),true));Check(decoded.Pixels.SequenceEqual(pixels)&&!clip.TargetRead);
                Check(clip.Restore());owner.Publisher=null;Check(ClipboardImageCodec.FromCapture(WindowsClipboard.Read(consumer.Handle)!.Image!).Pixels.SequenceEqual(pixels));
            });
            Test("Eager DIBV5 preserves alpha and native dimensions",()=> {
                using var clip=new BatchClipboard(owner.Handle);owner.Publisher=clip;clip.SaveOriginal();clip.Publish(picture,(uint)Environment.ProcessId);clip.PasteWillBeIssued();
                var decoded=DibCodec.Decode(Read(17,true));Check(decoded.Width==11&&decoded.Height==7&&decoded.Pixels.SequenceEqual(pixels));clip.Restore();owner.Publisher=null;
            });
            Test("Two actual native clipboard image publications stay independent and ordered",()=> {
                using var clip=new BatchClipboard(owner.Handle);owner.Publisher=clip;clip.SaveOriginal();
                foreach(byte value in new byte[]{25,200}) {var p=ClipboardImageCodec.FromPixels((1,1,new byte[]{value,5,9,255}));clip.Publish(p,(uint)Environment.ProcessId);clip.PasteWillBeIssued();Check(ClipboardImageCodec.DecodePng(Read(RegisterClipboardFormat("PNG"),true)).Pixels[0]==value);}
                clip.Restore();owner.Publisher=null;Check(ClipboardImageCodec.FromCapture(WindowsClipboard.Read(consumer.Handle)!.Image!).Pixels[0]==200);
            });
            Test("External native copy during batch survives restoration and cancellation",()=> {
                using var clip=new BatchClipboard(owner.Handle);owner.Publisher=clip;clip.SaveOriginal();clip.Publish(picture,(uint)Environment.ProcessId);WindowsClipboard.Write(consumer.Handle,new(Text:"new foreign copy"));Check(!clip.Owns&&clip.Restore());owner.Publisher=null;Check(WindowsClipboard.Read(owner.Handle)?.Text=="new foreign copy");
            });
            Test("Real ordinary image clipboard write remains PNG DIB and bitmap compatible",()=> {WindowsClipboard.Write(owner.Handle,new(Image:picture));Check(IsClipboardFormatAvailable(2)&&IsClipboardFormatAvailable(8)&&IsClipboardFormatAvailable(17));var raw=WindowsClipboard.Read(consumer.Handle)!.Image!;Check(ClipboardImageCodec.FromCapture(raw).Pixels.SequenceEqual(pixels));});
        } catch(Exception e) {failed++;results.Add(new{Name=stage,Passed=false,Win32Error=(e as Win32Exception)?.NativeErrorCode,Error=e.ToString()});}
        File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=passed,Failed=failed,Isolated=isolated,Station=stationName,Scope="Actual native clipboard in separate noninteractive station. No interactive clipboard, hooks, input injection, desktop capture, browser, or destination acceptance tested.",Tests=results},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }
}

