using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.ComponentModel;
using DeskBridge.Core;

namespace DeskBridge;

internal static class ShortcutActions
{
    // Only invoked during an explicit user shortcut in the normal running app.
    // Tests exercise CaptureDeviceContext with a private memory DC, not GetDC(0).
    internal static ClipboardPicture Capture(Box screen)
    {
        int width=checked((int)screen.Width),height=checked((int)screen.Height);
        ClipboardImages.CheckDimensions(width,height);
        if(!Native.InteractiveDesktop())throw new InvalidOperationException("Screen capture is unavailable on a locked or secure desktop.");
        nint source=GetDC(0);
        if(source==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Unable to obtain the screen device context.");
        ClipboardPicture picture;
        try {picture=CaptureDeviceContext(source,(int)screen.X,(int)screen.Y,width,height);}
        finally {ReleaseDC(0,source);}
        if(!Native.InteractiveDesktop())throw new InvalidOperationException("Screen capture canceled because the session changed.");
        return picture;
    }
    // CAPTUREBLT is a Win32 raster-operation modifier, not a valid combined
    // System.Drawing.CopyPixelOperation enum value. Keep it at the native boundary.
    internal const uint CaptureRasterOperation=0x00CC0020u|0x40000000u;
    [DllImport("user32.dll",SetLastError=true)] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window,nint dc);
    [DllImport("gdi32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint destination,int x,int y,int width,int height,nint source,int sourceX,int sourceY,uint operation);
    internal static ClipboardPicture CaptureDeviceContext(nint source,int sourceX,int sourceY,int width,int height)
    {
        ClipboardImages.CheckDimensions(width,height);
        if(source==0)throw new ArgumentException("A source device context is required.",nameof(source));
        using var image=new Bitmap(width,height,PixelFormat.Format32bppArgb);
        using(var graphics=Graphics.FromImage(image)) {
            nint destination=graphics.GetHdc();
            try {
                if(!BitBlt(destination,0,0,width,height,source,sourceX,sourceY,CaptureRasterOperation))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Screen raster copy failed.");
            } finally {graphics.ReleaseHdc(destination);}
        }
        byte[] pixels=new byte[checked(width*height*4)];
        var bits=image.LockBits(new Rectangle(0,0,width,height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try {for(int y=0;y<height;y++)Marshal.Copy(bits.Scan0+y*bits.Stride,pixels,y*width*4,width*4);}finally {image.UnlockBits(bits);}
        // Desktop BitBlt alpha is undefined; screenshots are opaque.
        for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
        return ClipboardImageCodec.FromPixels((width,height,pixels));
    }
    internal static void Execute(ShortcutAction action,Box screen,Func<Box,ClipboardPicture> capture,Action<ClipboardPicture> clipboard,Action<ShortcutAction> keys)
    {
        if(action==ShortcutAction.CaptureScreen)clipboard(capture(screen));else keys(action);
    }
}
