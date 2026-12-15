using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeskBridge;

internal static class CaptureOperationTests
{
    [DllImport("gdi32.dll",SetLastError=true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll",SetLastError=true)] private static extern nint CreateDIBSection(nint dc,byte[] info,uint usage,out nint bits,nint section,uint offset);
    [DllImport("gdi32.dll",SetLastError=true)] private static extern nint SelectObject(nint dc,nint bitmap);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint bitmap);
    internal static void Run(Action<string,Action> test)
    {
        test("Actual capture BitBlt accepts SRCCOPY|CAPTUREBLT and preserves known pixels",()=>WithMemorySurface((dc,pixels,w,h)=> {
            var captured=ShortcutActions.CaptureDeviceContext(dc,0,0,w,h);
            if(captured.Width!=w||captured.Height!=h)throw new Exception("Captured dimensions changed.");
            CheckPixels(captured.Pixels,pixels,w,0,0,w,h);
            var decoded=ClipboardImageCodec.DecodePng(captured.Png);
            if(!decoded.Pixels.SequenceEqual(captured.Pixels))throw new Exception("PNG differs from actual native raster copy.");
        }));
        test("Actual capture BitBlt applies source rectangle offsets without a desktop DC",()=>WithMemorySurface((dc,pixels,w,_)=> {
            var cropped=ShortcutActions.CaptureDeviceContext(dc,2,1,3,2);CheckPixels(cropped.Pixels,pixels,w,2,1,3,2);
        }));
        test("Failed native capture throws instead of publishing a blank screenshot",()=> {
            bool rejected=false;
            try {ShortcutActions.CaptureDeviceContext(new nint(-123),0,0,2,2);}catch(Win32Exception) {rejected=true;}
            if(!rejected)throw new Exception("Invalid HDC was accepted.");
        });
    }
    private static void CheckPixels(byte[] actual,byte[] expected,int sourceWidth,int x,int y,int width,int height)
    {
        if(actual.Length!=width*height*4)throw new Exception("Wrong capture length.");
        for(int row=0;row<height;row++)for(int col=0;col<width;col++) {
            int a=(row*width+col)*4,b=((row+y)*sourceWidth+col+x)*4;
            for(int channel=0;channel<3;channel++)if(actual[a+channel]!=expected[b+channel])throw new Exception($"Raster pixel mismatch at {col},{row}, channel {channel}.");
            if(actual[a+3]!=255)throw new Exception("Screenshot alpha is not opaque.");
        }
    }
    private static void WithMemorySurface(Action<nint,byte[],int,int> test)
    {
        // Only memory DCs/DIBs: no window, GetDC(0), CopyFromScreen, screen read,
        // clipboard, hooks or injected input. The production BitBlt is real.
        const int width=8,height=6;
        nint dc=CreateCompatibleDC(0);if(dc==0)throw new Win32Exception(Marshal.GetLastWin32Error());
        nint bitmap=0,previous=0;
        try {
            byte[] header=new byte[40];BinaryPrimitives.WriteInt32LittleEndian(header,40);BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4),width);BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8),-height);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12),1);BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14),32);
            bitmap=CreateDIBSection(dc,header,0,out nint bits,0,0);
            if(bitmap==0||bits==0)throw new Win32Exception(Marshal.GetLastWin32Error());
            previous=SelectObject(dc,bitmap);if(previous==0||previous==new nint(-1))throw new Win32Exception(Marshal.GetLastWin32Error());
            byte[] pixels=new byte[width*height*4];
            for(int y=0;y<height;y++)for(int x=0;x<width;x++) {int n=(y*width+x)*4;pixels[n]=(byte)(17+x*19);pixels[n+1]=(byte)(23+y*29);pixels[n+2]=(byte)(41+x+y*7);pixels[n+3]=0;}
            Marshal.Copy(pixels,0,bits,pixels.Length);test(dc,pixels,width,height);
        } finally {if(previous!=0&&previous!=new nint(-1))SelectObject(dc,previous);if(bitmap!=0)DeleteObject(bitmap);DeleteDC(dc);}
    }
}
