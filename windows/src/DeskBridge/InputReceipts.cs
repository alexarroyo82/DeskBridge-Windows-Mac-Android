using DeskBridge.Core;

namespace DeskBridge;

// The Host UI owns route changes and all submissions. Only the authenticated
// receive loop may clear a matching pending up. It never waits for a UI post.
internal sealed class InputReceipts
{
    internal const int Version=1;
    private sealed record Pending(PeerConnection? Wire,long Route,long Revision,string? Id);
    private static readonly Pending Unknown=new(null,0,0,null);
    private Pending? pending;
    private long revision;
    internal bool Neutral=>Volatile.Read(ref pending)==null;
    internal void ResetForConnect(){
        revision=0;
        Volatile.Write(ref pending,null);
    }
    internal void EndRoute(){
        revision=0;
        // No later route or reconnect can certify missing work from this one.
        var old=Volatile.Read(ref pending);
        if(old!=null)Interlocked.CompareExchange(ref pending,Unknown,old);
    }
    internal void Unverified()=>Volatile.Write(ref pending,Unknown);
    internal Packet Prepare(PeerConnection wire,long route,Packet packet){
        var old=Volatile.Read(ref pending);
        if(route<=0||revision==long.MaxValue||old!=null&&(old.Wire!=wire||old.Route!=route)){
            Unverified();
            return packet;
        }
        string? id=packet.Down?null:Guid.NewGuid().ToString("N");
        var next=new Pending(wire,route,++revision,id);
        // Publish before offering the packet to the writer. A late receipt
        // for a previous transition cannot win a race with the new one.
        Volatile.Write(ref pending,next);
        return packet with {Route=route,Revision=revision,Id=id};
    }
    internal bool Accept(PeerConnection wire,Packet receipt){
        var expected=Volatile.Read(ref pending);
        return expected?.Id!=null&&expected.Wire==wire&&wire.Connected&&
            receipt.Kind=="input-released"&&receipt.Route==expected.Route&&
            receipt.Revision==expected.Revision&&receipt.Id==expected.Id&&
            ReferenceEquals(Interlocked.CompareExchange(ref pending,null,expected),expected);
    }
}

// All operations run inside the existing receiver lock, in transport order.
// Receipt failure affects recovery eligibility only. Never retry input.
internal sealed class ReceiverReceipts
{
    private long route,revision;
    internal long Route=>route;
    internal void EndRoute(){route=revision=0;}
    internal void Enter(long generation){route=generation;revision=0;}
    internal void Before(Packet p,bool owned,bool overlap){
        if(route<=0||p.Route!=route||revision==long.MaxValue||p.Revision!=revision+1||
            overlap||(!p.Down&&(!owned||!Guid.TryParseExact(p.Id,"N",out _)))){
            EndRoute();return;
        }
        revision=p.Revision;
    }
    internal Packet? AfterRelease(Packet p,InputInjector ledger){
        if(route<=0||p.Down||p.Route!=route||p.Revision!=revision||
            !ledger.Active||ledger.PendingRelease)return null;
        return new(){Kind="input-released",Route=route,Revision=revision,Id=p.Id};
    }
}
