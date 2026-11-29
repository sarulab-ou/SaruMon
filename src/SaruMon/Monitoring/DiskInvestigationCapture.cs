using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;

namespace SaruMon.Monitoring;

internal sealed record DiskTaskRow(ProcessIdentity Process, string? Path, long ReadBytes, long WrittenBytes,
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen)
{
    internal string Name => Path is not null ? System.IO.Path.GetFileName(Path) : Process.Pid switch
    {
        0 => "発生元未確認", 4 => "System", _ => $"PID {Process.Pid}"
    };
}

internal sealed record DiskTotals(long ReadBytes, long WrittenBytes, long ElapsedTicks);
internal sealed record DiskInvestigationSnapshot(IReadOnlyList<DiskTaskRow> Rows, DiskTotals Totals, long DroppedEvents, bool Incomplete);

internal sealed class DiskInvestigationCapture(int diskNumber, int capacity = TrafficWireProtocol.MaxEntries,
    Func<int, DateTimeOffset, (long Started, string? Path)>? resolve = null, long? start = null)
{
    private readonly object gate = new();
    private readonly ObservedProcesses processes = new(resolve);
    private readonly Dictionary<ProcessIdentity, Entry> rows = new();
    private readonly HashSet<Entry> dirty = new();
    private long cutoff = start ?? Stopwatch.GetTimestamp();
    private long readBytes, writtenBytes, dropped;

    internal void Attach(ETWTraceEventSource source)
    {
        // TraceEvent resolves the issuing thread to its process using the kernel thread events.
        source.Kernel.ProcessStart += data => ProcessChanged(data.ProcessID, TrafficMonitorHelper.CaptureTimestamp(data), data.TimeStamp, true);
        source.Kernel.ProcessStop += data => ProcessChanged(data.ProcessID, TrafficMonitorHelper.CaptureTimestamp(data), data.TimeStamp, false);
        source.Kernel.DiskIORead += data => OnDiskIo(data, write: false);
        source.Kernel.DiskIOWrite += data => OnDiskIo(data, write: true);

        void OnDiskIo(DiskIOTraceData data, bool write)
        {
            if (data.DiskNumber == diskNumber)
                Record(data.DiskNumber, data.ProcessID, write, data.TransferSize, data.TimeStamp, TrafficMonitorHelper.CaptureTimestamp(data));
        }
    }

    internal void ProcessChanged(int pid, long timestamp, DateTimeOffset time, bool started)
    {
        lock (gate) processes.Changed(pid, timestamp, time, started);
    }

    internal void Record(int disk, int pid, bool write, int bytes, DateTimeOffset observed, long timestamp)
    {
        if (disk != diskNumber || bytes <= 0) return;
        lock (gate)
        {
            if (timestamp < cutoff) return;
            if (write) writtenBytes = InvestigationCapture.Add(writtenBytes, bytes);
            else readBytes = InvestigationCapture.Add(readBytes, bytes);
            var process = processes.Get(pid, timestamp, observed);
            var key = process.Started > 0 ? new ProcessIdentity(pid, process.Started) : default;
            if (!rows.TryGetValue(key, out var entry))
            {
                if (key.Pid != 0 && rows.Count - (rows.ContainsKey(default) ? 1 : 0) >= capacity - 1)
                {
                    dropped = InvestigationCapture.Add(dropped, 1);
                    return;
                }
                // Reserve one row for I/O whose process generation cannot be verified.
                rows.Add(key, entry = new Entry(key, process.Path, observed));
            }
            if (write) entry.Written = InvestigationCapture.Add(entry.Written, bytes);
            else entry.Read = InvestigationCapture.Add(entry.Read, bytes);
            if (observed < entry.First) entry.First = observed;
            if (observed > entry.Last) entry.Last = observed;
            dirty.Add(entry);
        }
    }

    internal void ForgetProcessIdentities() { lock (gate) processes.Clear(); }

    internal void Reset(long timestamp)
    {
        lock (gate)
        {
            cutoff = timestamp;
            rows.Clear();
            dirty.Clear();
            readBytes = writtenBytes = dropped = 0;
        }
    }

    internal DiskTaskRow[] TakeUpdates(out DiskTotals totals, out long omitted)
    {
        lock (gate)
        {
            var updates = dirty.Select(e => new DiskTaskRow(e.Process, e.Path, e.Read, e.Written, e.First, e.Last)).ToArray();
            dirty.Clear();
            totals = new(readBytes, writtenBytes, Math.Max(0, Stopwatch.GetElapsedTime(cutoff).Ticks));
            omitted = dropped;
            return updates;
        }
    }

    private sealed class Entry(ProcessIdentity process, string? path, DateTimeOffset time)
    {
        internal ProcessIdentity Process { get; } = process;
        internal string? Path { get; } = path;
        internal DateTimeOffset First = time;
        internal DateTimeOffset Last = time;
        internal long Read, Written;
    }
}
