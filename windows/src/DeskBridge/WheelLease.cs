namespace DeskBridge;

internal enum WheelAdmission { Admitted, Retired, Unavailable }

// Host-side serialisation of mobile binding, retirement, and the last mapped write.
// A delayed retire for an old controller must not invalidate its replacement.
internal sealed class WheelLease(RecoveryChannel section)
{
    private readonly object gate=new();
    private RecoveryChannel? channel=section;
    private object? owner;
    private long sequence;

    internal bool Bind(object token){
        lock(gate){
            if(channel is null||owner is not null)return false;
            owner=token;channel[RecoveryField.WheelEpoch]=checked(++sequence);return true;
        }
    }
    internal void Rotate(object token){
        lock(gate){if(channel!=null&&ReferenceEquals(owner,token))channel[RecoveryField.WheelEpoch]=checked(++sequence);}
    }
    internal void End(object token){
        lock(gate){if(channel!=null&&ReferenceEquals(owner,token)){channel[RecoveryField.WheelEpoch]=-1;owner=null;}}
    }
    internal WheelAdmission Write(object token,BrokerFrame frame){
        lock(gate){
            if(channel==null||!ReferenceEquals(owner,token))return WheelAdmission.Retired;
            return channel.Write(frame with{WheelEpoch=sequence},true)?WheelAdmission.Admitted:WheelAdmission.Unavailable;
        }
    }
    internal void Close(){lock(gate){if(channel!=null)channel[RecoveryField.WheelEpoch]=-1;channel=null;owner=null;}}
}
