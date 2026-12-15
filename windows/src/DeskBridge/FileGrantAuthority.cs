namespace DeskBridge;

// One instance per owner approval. The live predicate reads the desktop epoch,
// peer state and sharing lease. Only the file service calls the external provider.
internal enum GrantReason
{
    Created=0, Owner, DesktopEnded, PeerSuspend, Replaced, HostPause, HostSuspend,
    Disconnect, Reconnect, SharingStopped, NetworkEligibility, DesktopListener, HostExit,
    CapabilityWithdrawn, OfferFailed, AdmissionChanged, ListenerEnded, AuthorityLost,
    NetworkNotice, ObservationExpired, PolicyRejected
}

internal readonly record struct GrantIdentity(int Slot,long Connection,long Epoch)
{
    internal void Note(GrantReason reason)
    {
        if(Slot!=0) FlightRecorder.Note(FlightId.FileGrant,Slot,Connection,Epoch,(long)reason);
    }
}

internal sealed class FileGrantAuthority(Func<bool> live, Func<bool> policy, GrantIdentity identity=default)
{
    int retired;

    internal void Retire(GrantReason reason)
    {
        if(Interlocked.CompareExchange(ref retired,(int)reason,0)==0) identity.Note(reason);
    }

    internal bool Current
    {
        get
        {
            if (Volatile.Read(ref retired) != 0) return false;
            if (live()) return Volatile.Read(ref retired) == 0;
            Retire(GrantReason.AuthorityLost);
            return false;
        }
    }

    internal bool Validate()
    {
        if (!Current) return false;
        try
        {
            if (policy()) return Current;
            Retire(GrantReason.PolicyRejected);
            return false;
        }
        catch
        {
            Retire(GrantReason.PolicyRejected);
            throw;
        }
    }
}
