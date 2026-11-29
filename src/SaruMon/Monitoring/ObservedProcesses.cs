namespace SaruMon.Monitoring;

// Callers hold their capture lock when reading or updating process generations.
internal sealed class ObservedProcesses(Func<int, DateTimeOffset, (long Started, string? Path)>? resolve = null)
{
    internal const int MaxPathLength = 1024;
    private const int Capacity = TrafficWireProtocol.MaxEntries * 2;
    private readonly Dictionary<int, Entry> entries = new();

    internal void Changed(int pid, long timestamp, DateTimeOffset time, bool started)
    {
        if (pid <= 0) return;
        if (entries.TryGetValue(pid, out var previous) && timestamp < previous.Boundary) return;
        if (previous is not null || entries.Count < Capacity)
            entries[pid] = new Entry(timestamp, started ? time.UtcTicks : 0, !started);
    }

    internal (long Started, string? Path) Get(int pid, long timestamp, DateTimeOffset time)
    {
        if (pid <= 0) return default;
        if (!entries.TryGetValue(pid, out var entry))
        {
            if (entries.Count >= Capacity) return default;
            entries[pid] = entry = new Entry(0, 0, false);
        }
        if (entry.Ended || timestamp < entry.Boundary) return default;
        if (!entry.Resolved)
        {
            var (started, path) = resolve is null ? WindowsProcesses.ReadImage(pid, time.UtcTicks, MaxPathLength) : resolve(pid, time);
            // A reused live PID cannot supply metadata for an earlier event.
            if (started > 0 && started <= time.UtcTicks && (entry.Started == 0 || started <= entry.Started))
            {
                entry.Started = started;
                entry.Path = path is { Length: <= MaxPathLength } ? path : null;
            }
            entry.Resolved = true;
        }
        return entry.Started <= time.UtcTicks ? (entry.Started, entry.Path) : default;
    }

    internal void Clear() => entries.Clear();

    private sealed class Entry(long boundary, long started, bool ended)
    {
        internal long Boundary { get; } = boundary;
        internal bool Ended { get; } = ended;
        internal long Started = started;
        internal bool Resolved;
        internal string? Path;
    }
}
