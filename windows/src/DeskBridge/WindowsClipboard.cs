using System.Runtime.InteropServices;
using System.Text;
using DeskBridge.Core;

namespace DeskBridge;

internal static class WindowsClipboard
{
    private const uint BitmapFormat=2,Dib=8,UnicodeText=13,FileDrop=15,DibV5=17;
    private static readonly string[] pngNames=["PNG","image/png","image/x-png"];
    private const string ScreenshotMarker="DeskBridge.ScreenshotOwner.v1";
    [DllImport("user32.dll",SetLastError=true)] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    internal static bool OwnedBy(nint owner)=>GetClipboardOwner()==owner;
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll",SetLastError=true)] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll",SetLastError=true)] private static extern nint SetClipboardData(uint format,nint memory);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern nint GlobalAlloc(uint flags,nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
    [DllImport("gdi32.dll",EntryPoint="GetObjectW")] private static extern int GetObject(nint bitmap,int bytes,out BITMAP info);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint dc,nint bitmap,uint start,uint lines,byte[] pixels,byte[] info,uint usage);
    [StructLayout(LayoutKind.Sequential)] private struct BITMAP {public int Type,Width,Height,WidthBytes;public ushort Planes,BitsPixel;public nint Bits;}
    private static ExternalException Busy()=>new("Windows clipboard is busy. Please try copying again.",Marshal.GetLastWin32Error());
    internal static ClipboardSnapshot? Read(nint owner)
    {
        using var operation=FlightRecorder.Measure(Op.ClipboardOpen);
        if(!OpenClipboard(owner))throw Busy();
        try {return ReadOpenClipboard();} finally {CloseClipboard();}
    }
    internal static ClipboardReadResult? ReadVersion(uint sequence)
    {
        using var operation=FlightRecorder.Measure(Op.ClipboardOpen);
        if(!OpenClipboard(0))throw Busy();
        try {
            if(Native.GetClipboardSequenceNumber()!=sequence)return null;
            var snapshot=ReadOpenClipboard();
            // Delayed rendering can advance the sequence during GetClipboardData.
            // Sample it while the clipboard is still open to exclude another copy.
            return new(Native.GetClipboardSequenceNumber(),snapshot);
        } finally {CloseClipboard();}
    }
    private static ClipboardSnapshot? ReadOpenClipboard() =>
        SelectImageOrText((name,limit)=>ReadBytes(Format(name),limit),ReadBitmap,IsClipboardFormatAvailable(FileDrop));
    // Also used by safe tests with in-memory formats; it never opens the real clipboard.
    internal static ClipboardSnapshot? SelectImageOrText(Func<string,int,byte[]?> read,Func<CapturedImage?> bitmap,bool containsFiles=false)
    {
        if(containsFiles)return null; // A copied image file is never clipboard-image transfer.
        foreach(string name in pngNames) {
            var png=read(name,ClipboardImages.MaxEncodedBytes);
            if(png is null)continue;
            try {ClipboardImages.PngDimensions(png);return new(Image:new(ClipboardImageFormat.Png,png));}catch(InvalidDataException) { }
        }
        foreach(string name in new[] {"DIBV5","DIB"}) {
            var dib=read(name,DibCodec.MaxBytes);if(dib is {Length:>=40})return new(Image:new(ClipboardImageFormat.Dib,dib));
        }
        var image=bitmap();if(image is not null)return new(Image:image);
        var text=read("UnicodeText",ClipboardGate.MaxChars*2+2);
        if(text is null || text.Length%2!=0)return null;
        string value=Encoding.Unicode.GetString(text);int end=value.IndexOf('\0');if(end>=0)value=value[..end];
        return value.Length<=ClipboardGate.MaxChars?new(Text:value):null;
    }
    private static uint Format(string name)=>name switch {"DIBV5"=>DibV5,"DIB"=>Dib,"UnicodeText"=>UnicodeText,_=>RegisterClipboardFormat(name)};
    private static byte[]? ReadBytes(uint format,int limit)
    {
        if(format==0 || !IsClipboardFormatAvailable(format))return null;
        nint memory=GetClipboardData(format);if(memory==0)throw Busy();
        nuint length=GlobalSize(memory);if(length==0 || length>(nuint)limit)return null;
        nint data=GlobalLock(memory);if(data==0)throw Busy();
        try {var bytes=new byte[(int)length];Marshal.Copy(data,bytes,0,bytes.Length);return bytes;}finally {GlobalUnlock(memory);}
    }
    private static CapturedImage? ReadBitmap()
    {
        if(!IsClipboardFormatAvailable(BitmapFormat))return null;
        nint handle=GetClipboardData(BitmapFormat);if(handle==0)throw Busy();
        if(GetObject(handle,Marshal.SizeOf<BITMAP>(),out var bitmap)==0)throw new InvalidDataException("Invalid clipboard bitmap.");
        ClipboardImages.CheckDimensions(bitmap.Width,bitmap.Height);
        var pixels=new byte[checked(bitmap.Width*bitmap.Height*4)];
        var header=DibCodec.Header(bitmap.Width,bitmap.Height,true);Array.Resize(ref header,40);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header,40);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16),0);
        nint dc=CreateCompatibleDC(0);if(dc==0)throw new InvalidDataException("Unable to read clipboard bitmap.");
        try {if(GetDIBits(dc,handle,0,(uint)bitmap.Height,pixels,header,0)!=bitmap.Height)throw new InvalidDataException("Incomplete clipboard bitmap.");}
        finally {DeleteDC(dc);}
        // CF_BITMAP has no standardized alpha channel; use PNG/DIBV5 first for transparency.
        for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
        return new(ClipboardImageFormat.Bitmap,pixels,bitmap.Width,bitmap.Height);
    }
    internal static void Write(nint owner,ClipboardContent content)
        =>WriteGuarded(owner,content,null);
    internal static void WriteGuarded(nint owner,ClipboardContent content,Func<bool>? permitted)
    {
        using var operation=FlightRecorder.Measure(Op.ClipboardWrite);
        if(!OpenClipboard(owner))throw Busy();
        List<(uint Format,nint Memory)> prepared=[];
        try {
            if(permitted is not null&&!permitted())throw new InvalidOperationException("Clipboard changed outside screenshot delivery; new content preserved.");
            if(content.Image is {} image) {
                prepared.Add((RegisterClipboardFormat("PNG"),Allocate(image.Png)));
                prepared.Add((DibV5,AllocateDib(image,true)));
                prepared.Add((Dib,AllocateDib(image,false)));
            } else prepared.Add((UnicodeText,Allocate(Encoding.Unicode.GetBytes((content.Text??"")+"\0"))));
            if(content.ScreenshotId is {} id) {
                if(!Guid.TryParse(id,out _))throw new ArgumentException("Invalid screenshot clipboard token");
                prepared.Add((RegisterClipboardFormat(ScreenshotMarker),Allocate(Encoding.ASCII.GetBytes(id))));
            }
            // Prepare all representations before replacing existing clipboard data.
            if(!EmptyClipboard())throw Busy();
            for(int i=0;i<prepared.Count;i++) {
                var item=prepared[i];if(item.Format==0 || SetClipboardData(item.Format,item.Memory)==0)throw Busy();
                prepared[i]=(item.Format,0); // Windows now owns this movable allocation.
            }
            // Windows synthesizes CF_BITMAP from the supplied CF_DIB for legacy consumers.
        } finally {foreach(var item in prepared)if(item.Memory!=0)GlobalFree(item.Memory);CloseClipboard();}
    }
    // All checks and EmptyClipboard occur under the same Windows clipboard lock.
    // A copied marker alone is insufficient: HWND ownership and exact sequence
    // must still match the publication we recorded, or nothing is changed.
    internal static bool ClearScreenshot(nint owner,string id,uint sequence)
    {
        using var operation=FlightRecorder.Measure(Op.ClipboardClear);
        if(!OpenClipboard(owner))throw Busy();
        try {
            if(GetClipboardOwner()!=owner||Native.GetClipboardSequenceNumber()!=sequence)return false;
            var marker=ReadBytes(RegisterClipboardFormat(ScreenshotMarker),64);
            if(marker is null||Encoding.ASCII.GetString(marker).TrimEnd('\0')!=id)return false;
            if(!EmptyClipboard())throw Busy();return true;
        } finally {CloseClipboard();}
    }
    internal static bool VerifyScreenshot(nint owner,string publication,byte[] expectedHash,int expectedLength,out uint confirmedSequence)
    {
        confirmedSequence=0;
        if(!OpenClipboard(owner))throw Busy();
        try {
            if(GetClipboardOwner()!=owner)return false;
            var marker=ReadBytes(RegisterClipboardFormat(ScreenshotMarker),64);
            if(marker is null||Encoding.ASCII.GetString(marker).TrimEnd('\0')!=publication)return false;
            var png=ReadBytes(RegisterClipboardFormat("PNG"),ClipboardImages.MaxEncodedBytes);
            if(png is null||expectedLength<=0||png.Length<expectedLength||!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Security.Cryptography.SHA256.HashData(png.AsSpan(0,expectedLength)),expectedHash))return false;
            // Windows may materialize another representation without changing
            // our unique token or eagerly published PNG. Record the new sequence
            // only after exact content verification under the clipboard lock.
            confirmedSequence=Native.GetClipboardSequenceNumber();return true;
        } finally {CloseClipboard();}
    }
    internal static nint Allocate(byte[] bytes)=>Allocate(bytes.Length,p=>Marshal.Copy(bytes,0,p,bytes.Length));
    internal static nint AllocateDib(ClipboardPicture image,bool v5)
    {
        byte[] header=DibCodec.Header(image.Width,image.Height,v5);int stride=v5?image.Width*4:(image.Width*3+3)&~3;
        return Allocate(checked(header.Length+stride*image.Height),p=> {
            Marshal.Copy(header,0,p,header.Length);p+=header.Length;
            if(v5)Marshal.Copy(image.Pixels,0,p,image.Pixels.Length);
            else {
                var row=new byte[stride];
                for(int y=0;y<image.Height;y++) {DibCodec.FillLegacyRow(image.Pixels.AsSpan(y*image.Width*4,image.Width*4),image.Width,row);Marshal.Copy(row,0,p+y*stride,stride);}
            }
        });
    }
    private static nint Allocate(int bytes,Action<nint> fill)
    {
        nint memory=GlobalAlloc(0x42,(nuint)bytes);if(memory==0)throw new OutOfMemoryException("Unable to prepare clipboard image.");
        nint p=GlobalLock(memory);if(p==0) {GlobalFree(memory);throw Busy();}
        try {fill(p);return memory;}catch {GlobalFreeAfterUnlock(memory);memory=0;throw;}finally {if(memory!=0)GlobalUnlock(memory);}
    }
    private static void GlobalFreeAfterUnlock(nint memory) {GlobalUnlock(memory);GlobalFree(memory);}
}
