using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Diagnostics;

namespace DeskBridge.Core;

public static class ClipboardImages
{
    public const int ProtocolVersion=2;
    public const int MaxEncodedBytes=32*1024*1024;
    public const int MaxPixels=20_000_000;
    public const int MaxDimension=16384;
    public const int ChunkBytes=32*1024;
    public static void CheckDimensions(int width,int height)
    {
        if(width<1 || height<1 || width>MaxDimension || height>MaxDimension || (long)width*height>MaxPixels)
            throw new InvalidDataException("Clipboard image exceeds 20 megapixels or 16,384 pixels per side.");
    }
    public static (int Width,int Height) PngDimensions(ReadOnlySpan<byte> png)
    {
        ReadOnlySpan<byte> signature=[137,80,78,71,13,10,26,10];
        if(png.Length<33 || png.Length>MaxEncodedBytes || !png[..8].SequenceEqual(signature) || BinaryPrimitives.ReadInt32BigEndian(png[8..])!=13 || !png.Slice(12,4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Invalid PNG clipboard image.");
        int w=BinaryPrimitives.ReadInt32BigEndian(png[16..]),h=BinaryPrimitives.ReadInt32BigEndian(png[20..]);
        CheckDimensions(w,h);return(w,h);
    }
    public static IEnumerable<Packet> Packets(byte[] png,int width,int height,long revision)
    {
        var size=PngDimensions(png);
        if(size!=(width,height) || revision<=0)throw new InvalidDataException("Invalid clipboard image metadata.");
        string id=Guid.NewGuid().ToString();
        yield return new() {Kind="image-start",Id=id,Revision=revision,Width=width,Height=height,TotalBytes=png.Length,Hash=Convert.ToHexString(SHA256.HashData(png))};
        for(int offset=0;offset<png.Length;offset+=ChunkBytes) {
            int n=Math.Min(ChunkBytes,png.Length-offset);
            yield return new() {Kind="image-chunk",Id=id,Revision=revision,Code=offset,Payload=png.AsSpan(offset,n).ToArray()};
        }
        yield return new() {Kind="image-end",Id=id,Revision=revision};
    }
}

// One bounded image per peer. Text/newer images cancel older partial images. Nothing
// reaches the clipboard until the complete size, digest and PNG dimensions agree.
public sealed class ClipboardImageReceiver
{
    private Packet? start;
    private byte[]? buffer;
    private int offset;
    private long revision;
    private long lastChunk;
    public bool Active=>start is not null;
    public long Revision=>revision;
    public bool NoteText(long next)
    {
        if(next>0 && next<=revision)return false;
        revision=Math.Max(revision,next);Cancel();return true;
    }
    public byte[]? Receive(Packet p)
    {
        Framing.Validate(p);
        if(p.Kind=="image-start") {
            if(p.Revision<=revision)return null;
            revision=p.Revision;Cancel();start=p;buffer=new byte[p.TotalBytes];lastChunk=Stopwatch.GetTimestamp();return null;
        }
        if(start is null || p.Id!=start.Id || p.Revision!=start.Revision)return null;
        if(p.Kind=="image-chunk") {
            if(p.Code!=offset || p.Payload!.Length>buffer!.Length-offset) {Cancel();throw new InvalidDataException("Invalid image chunk ordering.");}
            p.Payload.CopyTo(buffer,offset);offset+=p.Payload.Length;lastChunk=Stopwatch.GetTimestamp();return null;
        }
        if(p.Kind!="image-end")return null;
        var image=buffer!;var metadata=start;int received=offset;Cancel();
        if(received!=image.Length || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(image),Convert.FromHexString(metadata.Hash!)))
            throw new InvalidDataException("Incomplete or corrupted clipboard image.");
        var size=ClipboardImages.PngDimensions(image);
        if(size!=(metadata.Width,metadata.Height))throw new InvalidDataException("Image dimensions do not match.");
        return image;
    }
    public void Cancel() {start=null;buffer=null;offset=0;}
    public bool Expire(TimeSpan idle)
    {
        if(!Active || Stopwatch.GetElapsedTime(lastChunk)<idle)return false;
        Cancel();return true;
    }
    public void Reset() {Cancel();revision=0;}
}
