namespace DeskBridge;

// The worker can request one turn on the owner thread. It has no lease or channel.
internal sealed class BrokerWake : IDisposable
{
    private readonly Control dispatch = new();
    private readonly Action service;
    private readonly System.Threading.Timer timer;
    private long completed = Environment.TickCount64;
    private int posted, disposed;
    internal long Checks, Requests, Services;
    private readonly bool count;
    private readonly int overdue;

    internal BrokerWake(Action service,bool count,int interval=50,int overdue=80)
    {
        this.service = service;
        this.count = count;
        this.overdue = overdue;
        _ = dispatch.Handle;
        timer = new System.Threading.Timer(Request, null, interval, interval);
    }

    internal void Completed() => Volatile.Write(ref completed, Environment.TickCount64);

    private void Request(object? state)
    {
        if(count)Interlocked.Increment(ref Checks);
        if (Volatile.Read(ref disposed) != 0 || Environment.TickCount64 - Volatile.Read(ref completed) < overdue ||
            Interlocked.CompareExchange(ref posted, 1, 0) != 0) return;
        try { dispatch.BeginInvoke((Action)OnOwner); if(count)Interlocked.Increment(ref Requests); }
        catch (InvalidOperationException) { Volatile.Write(ref posted, 0); }
    }

    private void OnOwner()
    {
        try
        {
            if (Volatile.Read(ref disposed) == 0 && Environment.TickCount64 - Volatile.Read(ref completed) >= overdue)
            {
                if(count)Interlocked.Increment(ref Services);
                service();
            }
        }
        finally { Volatile.Write(ref posted, 0); }
    }

    public void Dispose()
    {
        Volatile.Write(ref disposed, 1);
        timer.Dispose();
        dispatch.Dispose();
    }
}
