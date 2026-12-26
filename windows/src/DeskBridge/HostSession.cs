using DeskBridge.Core;

namespace DeskBridge;

// Exactly two instances. All mutable fields are owned by the Host UI thread.
internal sealed class HostSession(string slot)
{
    internal string Slot {get;}=slot;
    internal PeerConnection? Connection;
    internal string Lease="",Profile="";
    internal readonly SessionGate Gate=new();
    internal bool Suspended,Hello,LayoutCapable,IdentifyCapable;
    internal bool ReceiptCapable;
    internal List<DisplayInfo> Displays=[];
    internal PoolGrant? FileGrant; internal long FilesEpoch; internal bool FilesCapable;
    internal int CollectionCapacity=15;
    internal bool Available=>Connection?.Connected==true&&Hello&&!Suspended;
    internal bool Send(Packet p)=>Connection?.Send(p)==true;
    internal readonly ClipboardImageReceiver ClipboardImage=new();
    internal readonly Dictionary<string,ClipboardImageReceiver> Captures=[];
    internal readonly HashSet<string> CaptureReservations=[];
    internal readonly Dictionary<string,TaskCompletionSource<bool>> ImageAcks=[];
    internal readonly Dictionary<string,TaskCompletionSource<bool>> Ready=[];
    internal readonly Dictionary<string,TaskCompletionSource<bool>> Probes=[];
    internal readonly Dictionary<string,TaskCompletionSource<BatchProgress?>> Receipts=[];
    internal TaskCompletionSource<BatchProgress>? BatchDone;
    internal long LastProgress,OutRevision;
    internal string? IncomingId,OutgoingId;
    internal TaskCompletionSource<bool>? Applied;
    internal readonly SemaphoreSlim Upload=new(1);
    internal void Reset()
    {
        Connection=null;Lease="";Profile="";Gate.Reset();Hello=false;Suspended=false;LayoutCapable=false;IdentifyCapable=false;ReceiptCapable=false;ClipboardImage.Reset();Captures.Clear();
        foreach(var a in ImageAcks.Values)a.TrySetResult(false);ImageAcks.Clear();
        foreach(var a in Ready.Values)a.TrySetResult(false);Ready.Clear();
        foreach(var a in Probes.Values)a.TrySetResult(false);Probes.Clear();
        foreach(var a in Receipts.Values)a.TrySetResult(null);Receipts.Clear();
        Applied?.TrySetResult(false);Applied=null;IncomingId=null;OutgoingId=null;OutRevision=0;
        BatchDone?.TrySetException(new IOException("Destination disconnected; no automatic replay."));BatchDone=null;
    }
}
