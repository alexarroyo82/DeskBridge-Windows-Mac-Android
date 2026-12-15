using DeskBridge.Core;

namespace DeskBridge;

// Deliberately not a HostSession: no geometry, clipboard, image or batch grants.
internal sealed class MobileControllerSession(PeerConnection connection,WheelLease? wheels=null)
{
    internal PeerConnection Connection {get;}=connection;
    internal string Lease {get;}=Guid.NewGuid().ToString();
    internal readonly MobileAdmission Admission=new();
    internal bool Ready;
    private int retired,closing;
    internal bool Retired=>Volatile.Read(ref retired)!=0;
    internal bool BindWheels(){
        if(Retired||wheels?.Bind(this)==false)return false;
        if(!Retired)return true;
        wheels?.End(this);return false;
    }
    internal void RotateWheels()=>wheels?.Rotate(this);
    internal bool FilesCapable,PickerSupported,PickerOnce;
    internal long ParkedUntil;
    internal bool Parked=>Interlocked.Read(ref ParkedUntil)!=0;
    internal long FilesEpoch;
    internal PoolGrant? FileGrant;
    internal void RevokeGrant(GrantReason reason){
        Interlocked.Increment(ref FilesEpoch);
        Interlocked.Exchange(ref FileGrant,null)?.Dispose(reason);
    }
    internal void Retire(){if(Interlocked.Exchange(ref retired,1)==0)RevokeGrant(GrantReason.Disconnect);wheels?.End(this);}
    internal bool Send(Packet packet){if(!Retired&&Connection.TryQueue(packet))return true;Close();return false;}
    internal void Close(){Retire();if(Interlocked.Exchange(ref closing,1)==0)_=Task.Run(()=>{try{Connection.Dispose();}catch(Exception){}});}
    internal long Opened=Environment.TickCount64;
    internal long CommandRoute=-1,PreviousRoute=-1;
    internal readonly Dictionary<int,int> Keys=[];
    internal bool Check(Packet p)
    {
        if(Retired)throw new IOException("Retired mobile session");
        if(p.Session!=Lease)throw new InvalidDataException("Retired mobile lease");
        if(!Admission.Fresh(p.Revision))throw new IOException("Mobile input expired; stale events discarded");
        return Admission.Accept(p);
    }
}
