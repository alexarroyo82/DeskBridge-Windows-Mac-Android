using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed record ClipboardPicture(int Width,int Height,byte[] Pixels,byte[] Png,string Fingerprint);
internal enum ClipboardImageFormat { Png,Dib,Bitmap }
internal sealed record CapturedImage(ClipboardImageFormat Format,byte[] Bytes,int Width=0,int Height=0);
internal sealed record ClipboardContent(string? Text=null,ClipboardPicture? Image=null,string? ScreenshotId=null);
internal sealed record ClipboardSnapshot(string? Text=null,CapturedImage? Image=null);

internal static class ClipboardImageCodec
{
    internal static ClipboardPicture FromCapture(CapturedImage raw)=>raw.Format switch {
        ClipboardImageFormat.Png=>DecodePng(raw.Bytes),
        ClipboardImageFormat.Dib=>FromPixels(DibCodec.Decode(raw.Bytes)),
        _=>FromPixels((raw.Width,raw.Height,raw.Bytes))
    };
    internal static ClipboardPicture FromPixels((int Width,int Height,byte[] Pixels) image)
    {
        ClipboardImages.CheckDimensions(image.Width,image.Height);
        if(image.Pixels.Length!=checked(image.Width*image.Height*4))throw new InvalidDataException("Invalid bitmap size.");
        using var bitmap=new Bitmap(image.Width,image.Height,PixelFormat.Format32bppArgb);
        var bits=bitmap.LockBits(new Rectangle(0,0,image.Width,image.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
        try {for(int y=0;y<image.Height;y++)Marshal.Copy(image.Pixels,y*image.Width*4,bits.Scan0+y*bits.Stride,image.Width*4);}
        finally {bitmap.UnlockBits(bits);}
        using var encoded=new LimitedPngStream();bitmap.Save(encoded,ImageFormat.Png);
        return new(image.Width,image.Height,image.Pixels,encoded.ToArray(),Fingerprint(image.Width,image.Height,image.Pixels));
    }
    internal static ClipboardPicture DecodePng(byte[] png)
    {
        var (w,h)=ClipboardImages.PngDimensions(png);
        using var stream=new MemoryStream(png,false);
        using var image=Image.FromStream(stream,false,true);
        if(image.RawFormat.Guid!=ImageFormat.Png.Guid || image.Width!=w || image.Height!=h)throw new InvalidDataException("Invalid PNG clipboard image.");
        var bitmap=(Bitmap)image;
        var pixels=new byte[checked(w*h*4)];
        var bits=bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try {for(int y=0;y<h;y++)Marshal.Copy(bits.Scan0+y*bits.Stride,pixels,y*w*4,w*4);}
        finally {bitmap.UnlockBits(bits);}
        return new(w,h,pixels,png,Fingerprint(w,h,pixels));
    }
    private static string Fingerprint(int width,int height,byte[] pixels)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> dimensions=stackalloc byte[8];BinaryPrimitives.WriteInt32LittleEndian(dimensions,width);BinaryPrimitives.WriteInt32LittleEndian(dimensions[4..],height);
        hash.AppendData(dimensions);hash.AppendData(pixels);return Convert.ToHexString(hash.GetHashAndReset());
    }
    private sealed class LimitedPngStream : MemoryStream
    {
        public override void Write(byte[] buffer,int offset,int count) {Check(count);base.Write(buffer,offset,count);}
        public override void Write(ReadOnlySpan<byte> buffer) {Check(buffer.Length);base.Write(buffer);}
        public override void WriteByte(byte value) {Check(1);base.WriteByte(value);}
        private void Check(int count) {if(Position+count>ClipboardImages.MaxEncodedBytes)throw new InvalidDataException("Clipboard PNG exceeds 32 MiB.");}
    }
}

// Packed Windows DIBs have no BMP file header. Decode their rows/masks directly;
// BMP/GDI+ conversions otherwise discard the alpha mask of many Snipping Tool DIBV5s.
internal static class DibCodec
{
    internal const int MaxBytes=ClipboardImages.MaxPixels*4+65536;
    internal static (int Width,int Height,byte[] Pixels) Decode(byte[] bytes)
    {
        if(bytes.Length<40 || bytes.Length>MaxBytes)throw new InvalidDataException("Invalid DIB size.");
        var b=bytes.AsSpan();int header=I(b,0),w=I(b,4),signedH=I(b,8);
        if(header is not (40 or 52 or 56 or 108 or 124) || header>b.Length || signedH==int.MinValue || U16(b,12)!=1)throw new InvalidDataException("Unsupported DIB header.");
        int h=Math.Abs(signedH);ClipboardImages.CheckDimensions(w,h);
        int depth=U16(b,14),compression=I(b,16),colors=I(b,32);
        if(depth is not (1 or 4 or 8 or 16 or 24 or 32) || compression is not (0 or 3 or 6) || compression!=0 && depth is not (16 or 32))throw new InvalidDataException("Unsupported DIB compression or depth.");
        uint red=0,green=0,blue=0,alpha=0;int offset=header;
        if(depth is 16 or 32) {
            if(compression is 3 or 6) {
                if(header==40) {int n=compression==6?16:12;if(offset+n>b.Length)throw new InvalidDataException("Truncated DIB masks.");red=U(b,offset);green=U(b,offset+4);blue=U(b,offset+8);if(n==16)alpha=U(b,offset+12);offset+=n;}
                else {red=U(b,40);green=U(b,44);blue=U(b,48);if(header>=56)alpha=U(b,52);}
            } else if(depth==16) {red=0x7c00;green=0x3e0;blue=0x1f;}
            else {red=0xff0000;green=0xff00;blue=0xff;}
            uint validBits=depth==32?uint.MaxValue:0xffff;
            if(red==0 || green==0 || blue==0 || ((red|green|blue|alpha)&~validBits)!=0 || (red&green)!=0 || (red&blue)!=0 || (red&alpha)!=0 || (green&blue)!=0 || (green&alpha)!=0 || (blue&alpha)!=0)throw new InvalidDataException("Invalid DIB channel masks.");
        }
        int paletteCount=depth<=8?(colors==0?1<<depth:colors):Math.Max(0,colors);
        if(paletteCount<0 || paletteCount>256 || depth<=8 && paletteCount>(1<<depth))throw new InvalidDataException("Invalid DIB palette.");
        int paletteOffset=offset;offset=checked(offset+paletteCount*4);
        int stride=checked((int)(((long)w*depth+31)/32*4));long needed=(long)stride*h;
        if(header==124) {
            int profile=I(b,112),length=I(b,116);
            if(profile!=0 || length!=0) {
                if(profile<offset || length<0 || (long)profile+length>b.Length)throw new InvalidDataException("Invalid DIB color profile.");
                if(profile==offset)offset=checked(profile+length);
            }
        }
        if((long)offset+needed>b.Length)throw new InvalidDataException("Truncated DIB pixels.");
        var pixels=new byte[checked(w*h*4)];
        for(int y=0;y<h;y++) {
            int row=offset+(signedH<0?y:h-1-y)*stride;
            for(int x=0;x<w;x++) {
                int target=(y*w+x)*4;
                if(depth<=8) {
                    int bit=x*depth,index=(b[row+(bit>>3)]>>(8-depth-(bit&7)))&((1<<depth)-1);
                    if(index>=paletteCount)throw new InvalidDataException("DIB palette index out of range.");
                    int p=paletteOffset+index*4;pixels[target]=b[p];pixels[target+1]=b[p+1];pixels[target+2]=b[p+2];pixels[target+3]=255;
                } else if(depth==24) {int p=row+x*3;pixels[target]=b[p];pixels[target+1]=b[p+1];pixels[target+2]=b[p+2];pixels[target+3]=255;}
                else {
                    uint value=depth==16?U16(b,row+x*2):U(b,row+x*4);
                    pixels[target]=Channel(value,blue);pixels[target+1]=Channel(value,green);pixels[target+2]=Channel(value,red);pixels[target+3]=alpha==0?(byte)255:Channel(value,alpha);
                }
            }
        }
        return(w,h,pixels);
    }
    private static byte Channel(uint pixel,uint mask)
    {
        int shift=System.Numerics.BitOperations.TrailingZeroCount(mask);uint value=mask>>shift;
        if((value&(value+1))!=0)throw new InvalidDataException("Non-contiguous DIB mask.");
        return(byte)((((ulong)(pixel&mask)>>shift)*255+value/2)/value);
    }
    internal static byte[] Header(int width,int height,bool v5)
    {
        ClipboardImages.CheckDimensions(width,height);byte[] b=new byte[v5?124:40];var s=b.AsSpan();
        W(s,0,b.Length);W(s,4,width);W(s,8,-height);BinaryPrimitives.WriteUInt16LittleEndian(s[12..],1);BinaryPrimitives.WriteUInt16LittleEndian(s[14..],(ushort)(v5?32:24));
        int stride=v5?width*4:(width*3+3)&~3;W(s,20,checked(stride*height));
        if(v5) {W(s,16,3);W(s,40,0xff0000);W(s,44,0xff00);W(s,48,0xff);W(s,52,unchecked((int)0xff000000));W(s,56,0x73524742);W(s,108,4);}
        return b;
    }
    internal static byte[] LegacyRow(ReadOnlySpan<byte> bgra,int width)
    {
        var row=new byte[(width*3+3)&~3];
        FillLegacyRow(bgra,width,row);
        return row;
    }
    internal static void FillLegacyRow(ReadOnlySpan<byte> bgra,int width,Span<byte> row)
    {
        for(int x=0;x<width;x++) {int a=bgra[x*4+3];for(int c=0;c<3;c++)row[x*3+c]=(byte)((bgra[x*4+c]*a+255*(255-a)+127)/255);}
    }
    private static int I(ReadOnlySpan<byte> b,int n)=>BinaryPrimitives.ReadInt32LittleEndian(b[n..]);
    private static uint U(ReadOnlySpan<byte> b,int n)=>BinaryPrimitives.ReadUInt32LittleEndian(b[n..]);
    private static ushort U16(ReadOnlySpan<byte> b,int n)=>BinaryPrimitives.ReadUInt16LittleEndian(b[n..]);
    private static void W(Span<byte> b,int n,int value)=>BinaryPrimitives.WriteInt32LittleEndian(b[n..],value);
}
