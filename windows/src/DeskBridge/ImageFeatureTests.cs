using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge;

internal static class ImageFeatureTests
{
    internal static void Run(Action<string,Action> test)
    {
        static void Check(bool ok,string message="Image assertion failed") {if(!ok)throw new Exception(message);}
        static void Reject(Action action) {bool rejected=false;try {action();}catch(Exception e) when(e is InvalidDataException or ArgumentException or ExternalException) {rejected=true;}Check(rejected,"Invalid image was accepted");}
        static byte[] Pixels(int w,int h) {
            var pixels=new byte[w*h*4];for(int y=0;y<h;y++)for(int x=0;x<w;x++) {int i=(y*w+x)*4;pixels[i]=(byte)(x*17);pixels[i+1]=(byte)(y*23);pixels[i+2]=(byte)(x+y);pixels[i+3]=(byte)(((x+y)%4) switch {0=>0,1=>1,2=>127,_=>255});}return pixels;
        }
        static byte[] Dib(ClipboardPicture p,bool v5) {
            var header=DibCodec.Header(p.Width,p.Height,v5);using var s=new MemoryStream();s.Write(header);
            if(v5)s.Write(p.Pixels);else for(int y=0;y<p.Height;y++)s.Write(DibCodec.LegacyRow(p.Pixels.AsSpan(y*p.Width*4,p.Width*4),p.Width));return s.ToArray();
        }
        test("PNG preserves exact RGBA pixels, transparency and native dimensions",()=> {
            byte[] original=Pixels(17,11);var encoded=ClipboardImageCodec.FromPixels((17,11,original));var decoded=ClipboardImageCodec.DecodePng(encoded.Png);
            Check(decoded.Width==17&&decoded.Height==11);Check(decoded.Pixels.SequenceEqual(original));Check(encoded.Fingerprint==decoded.Fingerprint);
        });
        test("DIBV5 preserves alpha masks and top-down image rows",()=> {
            var p=ClipboardImageCodec.FromPixels((17,11,Pixels(17,11)));var d=DibCodec.Decode(Dib(p,true));Check(d.Pixels.SequenceEqual(p.Pixels));
            var roundtrip=ClipboardImageCodec.FromCapture(new(ClipboardImageFormat.Dib,Dib(p,true)));Check(roundtrip.Fingerprint==p.Fingerprint);
        });
        test("Legacy DIB preserves colors with transparent pixels composited on white",()=> {
            var p=ClipboardImageCodec.FromPixels((17,11,Pixels(17,11)));var d=DibCodec.Decode(Dib(p,false));
            for(int i=0;i<d.Pixels.Length;i+=4) {Check(d.Pixels[i+3]==255);for(int c=0;c<3;c++)Check(d.Pixels[i+c]==(p.Pixels[i+c]*p.Pixels[i+3]+255*(255-p.Pixels[i+3])+127)/255);}
        });
        test("DIB supports bottom-up 24-bit rows and DWORD padding",()=> {
            var p=ClipboardImageCodec.FromPixels((3,2,new byte[] {0,0,255,255,0,255,0,255,255,0,0,255,10,20,30,255,40,50,60,255,70,80,90,255}));
            var dib=Dib(p,false);BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8),2);var temp=dib.AsSpan(40,12).ToArray();dib.AsSpan(52,12).CopyTo(dib.AsSpan(40));temp.CopyTo(dib,52);
            Check(DibCodec.Decode(dib).Pixels.SequenceEqual(p.Pixels));
        });
        test("32-bit BI_RGB reserved zero alpha is treated as opaque",()=> {
            var b=new byte[44];DibCodec.Header(1,1,false).CopyTo(b,0);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(14),32);b[40]=10;b[41]=20;b[42]=30;
            Check(DibCodec.Decode(b).Pixels.SequenceEqual(new byte[] {10,20,30,255}));
        });
        test("16-bit RGB565 bitfields decode without quality-reducing resize",()=> {
            var b=new byte[56];DibCodec.Header(1,1,false).CopyTo(b,0);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(14),16);BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16),3);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(40),0xf800);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(44),0x7e0);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(48),0x1f);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(52),0x7e0);
            Check(DibCodec.Decode(b).Pixels.SequenceEqual(new byte[] {0,255,0,255}));
        });
        test("8-bit palette DIB decodes indexed screenshot colors",()=> {
            var b=new byte[52];DibCodec.Header(2,1,false).CopyTo(b,0);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(14),8);BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(32),2);b[42]=255;b[45]=255;b[48]=0;b[49]=1;
            Check(DibCodec.Decode(b).Pixels.SequenceEqual(new byte[] {0,0,255,255,0,255,0,255}));
        });
        test("PNG format wins over synthesized DIB and text",()=> {
            var p=ClipboardImageCodec.FromPixels((17,11,Pixels(17,11)));
            var s=WindowsClipboard.SelectImageOrText((name,_)=>name switch {"PNG"=>p.Png,"DIB"=>Dib(p,false),"UnicodeText"=>System.Text.Encoding.Unicode.GetBytes("caption\0"),_=>null},()=>throw new Exception("Bitmap should not be read"));
            Check(s?.Image?.Format==ClipboardImageFormat.Png&&s.Text is null);
        });
        foreach(string format in new[] {"PNG","image/png","image/x-png","DIBV5","DIB"})test("Reads compatible Windows image representation "+format,()=> {
            var p=ClipboardImageCodec.FromPixels((17,11,Pixels(17,11)));var s=WindowsClipboard.SelectImageOrText((name,_)=>name==format?(format.Contains("DIB")?Dib(p,format=="DIBV5"):p.Png):null,()=>null);
            Check(s?.Image is not null);var image=ClipboardImageCodec.FromCapture(s!.Image!);Check(image.Width==17&&image.Height==11);
        });
        test("CF_BITMAP capture fallback is normalized losslessly",()=> {
            byte[] pixels=[1,2,3,255,4,5,6,255];var s=WindowsClipboard.SelectImageOrText((_,_)=>null,()=>new(ClipboardImageFormat.Bitmap,pixels,2,1));Check(ClipboardImageCodec.FromCapture(s!.Image!).Pixels.SequenceEqual(pixels));
        });
        test("Unicode multiline text still survives image selection fallback",()=> {
            const string text="日本語\r\n😀 Surface → Desktop";var s=WindowsClipboard.SelectImageOrText((name,_)=>name=="UnicodeText"?System.Text.Encoding.Unicode.GetBytes(text+"\0"):null,()=>null);Check(s?.Text==text&&s.Image is null);
        });
        test("Copied files are excluded even when they also offer image or text formats",()=> {
            Check(WindowsClipboard.SelectImageOrText((_,_)=>throw new Exception("File data must not be read"),()=>throw new Exception("File image must not be read"),true) is null);
        });
        test("Invalid registered PNG header falls back to compatible DIB",()=> {
            var p=ClipboardImageCodec.FromPixels((17,11,Pixels(17,11)));var s=WindowsClipboard.SelectImageOrText((name,_)=>name switch {"PNG"=>new byte[40],"DIB"=>Dib(p,false),_=>null},()=>null);Check(s?.Image?.Format==ClipboardImageFormat.Dib);
        });
        test("Rejects invalid PNG, oversized dimensions and truncated DIB pixels",()=> {
            Reject(()=>ClipboardImageCodec.DecodePng(new byte[60]));var p=ClipboardImageCodec.FromPixels((17,11,Pixels(17,11)));byte[] corrupt=(byte[])p.Png.Clone();BinaryPrimitives.WriteInt32BigEndian(corrupt.AsSpan(16),100_000);Reject(()=>ClipboardImageCodec.DecodePng(corrupt));Reject(()=>DibCodec.Decode(Dib(p,true)[..130]));
        });
        test("Rejects corrupt PNG payload even when header dimensions are plausible",()=> {
            var b=new byte[50];new byte[] {137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82}.CopyTo(b,0);BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16),1);BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20),1);Reject(()=>ClipboardImageCodec.DecodePng(b));
        });
        test("Surface native 2880x1920 screenshot keeps dimensions through PNG and chunks",()=> {
            const int w=2880,h=1920;var pixels=new byte[w*h*4];for(int y=0;y<h;y++)for(int x=0;x<w;x++) {int n=(y*w+x)*4;pixels[n]=(byte)x;pixels[n+1]=(byte)y;pixels[n+2]=70;pixels[n+3]=255;}
            var original=ClipboardImageCodec.FromPixels((w,h,pixels));var receiver=new ClipboardImageReceiver();byte[]? png=null;
            foreach(var packet in ClipboardImages.Packets(original.Png,w,h,1))png=receiver.Receive(packet)??png;
            Check(png is not null);var decoded=ClipboardImageCodec.DecodePng(png!);Check(decoded.Width==w&&decoded.Height==h&&decoded.Fingerprint==original.Fingerprint);
        });
        test("Image fingerprints prevent echo even after PNG to DIBV5 reconstruction",()=> {
            var p=ClipboardImageCodec.FromPixels((17,11,Pixels(17,11)));var gate=new ClipboardGate();Check(gate.RemoteImage(Guid.NewGuid().ToString(),p.Fingerprint));var fromDib=ClipboardImageCodec.FromCapture(new(ClipboardImageFormat.Dib,Dib(p,true)));Check(!gate.LocalImage(fromDib.Fingerprint));Check(gate.Local("text after image"));Check(gate.LocalImage(fromDib.Fingerprint));
        });
    }
}
