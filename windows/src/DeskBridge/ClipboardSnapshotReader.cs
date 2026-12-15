namespace DeskBridge;

internal readonly record struct ClipboardReadResult(uint Sequence, ClipboardSnapshot? Snapshot);

// Called by the Host UI. A timeout abandons delivery only. Keep the slot
// occupied until Windows actually returns so a stalled provider cannot
// accumulate additional native calls or workers.
internal sealed class ClipboardSnapshotReader(Func<uint, ClipboardReadResult?> read)
{
    private int reading;

    internal Task<ClipboardReadResult?>? TryRead(uint sequence)
    {
        if (Interlocked.CompareExchange(ref reading, 1, 0) != 0) return null;
        var task = Task.Run(() => {
            using var operation=FlightRecorder.Measure(Op.ClipboardRead);
            try { return read(sequence); }
            finally { Volatile.Write(ref reading, 0); }
        });
        // A caller that timed out may no longer be awaiting this task.
        _ = task.ContinueWith(static failed => { _ = failed.Exception; },
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return task;
    }
}
