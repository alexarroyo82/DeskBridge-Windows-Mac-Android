using System.Net.NetworkInformation;

namespace DeskBridge;

// Started off the UI thread. A slow or failed refresh cannot renew an old observation.
internal sealed class LanMonitor : IDisposable
{
    internal const int RefreshMs = 15_000, MaximumAgeMs = 30_000;
    readonly Func<bool> verify;
    readonly Action<GrantReason> revoke;
    readonly Func<long> now;
    readonly bool subscribe, retireOnNotice;
    int noticePending;
    readonly System.Threading.Timer timer;
    long verifiedAt;
    int ended, checking;

    internal LanMonitor(Func<bool> verify, Action revoke, bool subscribe, Func<long>? clock = null, bool retireOnNotice = true)
        : this(verify,_=>revoke(),subscribe,clock,retireOnNotice) { }

    internal LanMonitor(Func<bool> verify, Action<GrantReason> revoke, bool subscribe, Func<long>? clock = null, bool retireOnNotice = true)
    {
        this.verify = verify;
        this.revoke = revoke;
        this.subscribe = subscribe;
        this.retireOnNotice = retireOnNotice;
        now = clock ?? (() => Environment.TickCount64);
        timer = new(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
        try {
            if (subscribe) {
                NetworkChange.NetworkAddressChanged += AddressChanged;
                NetworkChange.NetworkAvailabilityChanged += AvailabilityChanged;
            }
            long started = now();
            if (!verify() || now() - started >= MaximumAgeMs || Volatile.Read(ref ended) != 0)
                throw new IOException("Private LAN eligibility could not be confirmed.");
            Interlocked.Exchange(ref verifiedAt, started);
            timer.Change(RefreshMs, RefreshMs);
        } catch { Dispose(); throw; }
    }

    internal bool Current {
        get {
            if (Volatile.Read(ref ended) != 0) return false;
            if (now() - Interlocked.Read(ref verifiedAt) >= MaximumAgeMs) Invalidate(GrantReason.ObservationExpired);
            return Volatile.Read(ref ended) == 0;
        }
    }

    internal void Refresh()
    {
        if (!Current || Interlocked.Exchange(ref checking, 1) != 0) return;
        try {
            long started = now();
            if (verify() && Current) Interlocked.Exchange(ref verifiedAt, started);
            else Invalidate(GrantReason.PolicyRejected);
        } catch (Exception e) when (e is not OutOfMemoryException) { Invalidate(GrantReason.PolicyRejected); }
        finally { Volatile.Write(ref checking, 0); }
    }

    void AddressChanged(object? sender, EventArgs e) => NetworkChanged();
    void AvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => NetworkChanged();
    internal void NetworkChanged()
    {
        if (retireOnNotice) { Invalidate(GrantReason.NetworkNotice); return; }
        if (Volatile.Read(ref ended) != 0 || Interlocked.Exchange(ref noticePending, 1) != 0) return;
        _ = Task.Run(() => {
            try { Refresh(); }
            finally { Volatile.Write(ref noticePending, 0); }
        });
    }
    internal void Invalidate(GrantReason reason)
    {
        if (Interlocked.Exchange(ref ended, 1) == 0) revoke(reason);
    }
    public void Dispose()
    {
        Interlocked.Exchange(ref ended, 1);
        timer.Dispose();
        if (subscribe) {
            NetworkChange.NetworkAddressChanged -= AddressChanged;
            NetworkChange.NetworkAvailabilityChanged -= AvailabilityChanged;
        }
    }
}
