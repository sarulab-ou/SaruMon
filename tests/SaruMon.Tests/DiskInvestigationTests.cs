using System.ComponentModel;
using System.Text.Json;
using SaruMon.Monitoring;

namespace SaruMon.Tests;

internal static class DiskInvestigationTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

    internal static int Run()
    {
        FiltersAndResetsDiskActivity();
        TracksProcessGenerationsAndBounds();
        ValidatesAndAssemblesDiskBatches();
        ExportsTheSameTaskRows();
        HandlesCancelledElevationAsync().GetAwaiter().GetResult();
        return 5;
    }

    private static void FiltersAndResetsDiskActivity()
    {
        var capture = new DiskInvestigationCapture(3, resolve: (_, _) => (Start.UtcTicks, @"C:\fixture\reader.exe"), start: 10);
        capture.Record(2, 10, false, 9999, Start, 11);
        capture.Record(3, 10, false, 40, Start.AddSeconds(2), 12);
        capture.Record(3, 10, true, 30, Start.AddSeconds(1), 11);
        capture.Record(3, 10, true, 0, Start.AddSeconds(3), 13);
        var rows = capture.TakeUpdates(out var totals, out var omitted);
        Assert(rows is [{ ReadBytes: 40, WrittenBytes: 30 }] && rows[0].FirstSeen == Start.AddSeconds(1)
            && rows[0].LastSeen == Start.AddSeconds(2) && totals is { ReadBytes: 40, WrittenBytes: 30 } && omitted == 0,
            "Disk number, read/write and out-of-order timestamps must be evaluated independently.");
        Assert(capture.TakeUpdates(out _, out _).Length == 0, "An idle frame must not resend unchanged rows.");
        capture.Reset(20);
        capture.Record(3, 10, false, 999, Start.AddSeconds(2), 19);
        capture.Record(3, 10, true, 25, Start.AddSeconds(4), 20);
        rows = capture.TakeUpdates(out totals, out omitted);
        Assert(rows is [{ ReadBytes: 0, WrittenBytes: 25 }] && rows[0].FirstSeen == Start.AddSeconds(4)
            && totals is { ReadBytes: 0, WrittenBytes: 25 } && omitted == 0, "Reset must exclude old ETW events but continue the active task.");
    }

    private static void TracksProcessGenerationsAndBounds()
    {
        var generation = Start.UtcTicks;
        var capture = new DiskInvestigationCapture(0, capacity: 3, resolve: (pid, _) =>
            pid == 10 ? (generation, @"C:\fixture.exe") : pid == 20 ? (Start.UtcTicks, @"C:\different.exe") : default, start: 10);
        capture.Record(0, 10, true, 10, Start, 10);
        capture.ProcessChanged(10, 12, Start.AddSeconds(1), false);
        generation = Start.AddSeconds(2).UtcTicks;
        capture.ProcessChanged(10, 20, Start.AddSeconds(2), true);
        capture.Record(0, 10, false, 20, Start.AddSeconds(2), 20);
        capture.Record(0, 10, false, 5, Start.AddSeconds(1), 19);
        capture.Record(0, -1, true, 4, Start.AddSeconds(3), 21);
        capture.Record(0, 20, true, 40, Start.AddSeconds(3), 21);
        var rows = capture.TakeUpdates(out var totals, out var omitted);
        Assert(rows.Length == 3 && rows.Where(row => row.Process.Pid == 10).Select(row => row.Process.StartedUtcTicks).Distinct().Count() == 2,
            "Reused PIDs must use distinct process generations within the cap.");
        Assert(rows.Single(row => row.Process.Pid == 0) is { ReadBytes: 5, WrittenBytes: 4, Path: null }
            && omitted == 1 && totals is { ReadBytes: 25, WrittenBytes: 54 }, "Unknown attribution and capped rows must preserve disk-level totals.");
    }

    private static void ValidatesAndAssemblesDiskBatches()
    {
        var rows = Enumerable.Range(1, TrafficWireProtocol.InvestigationChunkSize + 1).Select(pid => Row(pid)).ToArray();
        var batches = new CumulativeBatches<ProcessIdentity, DiskTaskRow>(row => row.Process);
        var message = new TrafficMessage("snapshot", Revision: 1, Mode: MonitoringMode.Disk, DiskRows: rows[..^1],
            DiskTotals: new DiskTotals(1000, 2000, 1), SampledAt: Start, More: true);
        var first = RoundTrip(message);
        Assert(batches.Add(first, first.DiskRows!) is null, "A partial disk snapshot must not be visible.");
        var last = RoundTrip(message with { Chunk = 1, DiskRows = [rows[^1]], More = false });
        Assert(batches.Add(last, last.DiskRows!)?.Count == rows.Length, "The final disk chunk must publish all rows.");
        var reset = RoundTrip(message with { Revision = 2, More = false, DiskRows = [rows[0]] });
        Assert(batches.Add(reset, reset.DiskRows!)?.Count == 1, "A new disk revision must discard the previous rows.");
        Reject(message with { Mode = MonitoringMode.Investigation }, MonitoringMode.Investigation);
        Reject(message with { DiskNumber = 0 }, MonitoringMode.Disk);
        Reject(message with { DiskRows = [Row(0) with { Process = new(0, Start.UtcTicks) }], More = false }, MonitoringMode.Disk);

        static TrafficMessage RoundTrip(TrafficMessage value)
        {
            var decoded = TrafficWireProtocol.Deserialize(JsonSerializer.Serialize(value, TrafficWireProtocol.JsonOptions));
            TrafficWireProtocol.ValidateSnapshot(decoded, MonitoringMode.Disk);
            return decoded;
        }

        static void Reject(TrafficMessage invalid, MonitoringMode mode)
        {
            try { TrafficWireProtocol.ValidateSnapshot(invalid, mode); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Unexpected acceptance of an invalid disk message.");
        }
    }

    private static void ExportsTheSameTaskRows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"SaruMon-disk-test-{Guid.NewGuid():N}.csv");
        try
        {
            DiskInvestigationView.SaveCsv(path, new DiskDevice("3 F:"), new DiskInvestigationSnapshot([Row(10)], new DiskTotals(20, 30, 1), 5, true));
            var lines = File.ReadAllLines(path);
            Assert(lines.Length == 2 && lines[1].Contains("\"ディスク 3 (F:)\",\"部分記録\",\"5\"", StringComparison.Ordinal)
                && lines[1].Contains("\"20\",\"30\"", StringComparison.Ordinal) && lines[1].Contains(@"C:\fixture.exe", StringComparison.Ordinal),
                "The CSV must contain the recorded disk, exact bytes, process path and partial status.");
        }
        finally { File.Delete(path); }
    }

    private static async Task HandlesCancelledElevationAsync()
    {
        await using var monitor = new TrafficMonitorClient(MonitoringMode.Disk, _ => throw new Win32Exception(1223));
        try { await monitor.StartDiskAsync(0, CancellationToken.None); }
        catch (InvalidOperationException)
        {
            Assert(!monitor.IsRunning && monitor.DiskSnapshot is null && monitor.Error?.Contains("キャンセル", StringComparison.Ordinal) == true,
                "Cancelling administration must leave disk capture stopped and report cancellation.");
            return;
        }
        throw new InvalidOperationException("Expected cancelled elevation to stop disk setup.");
    }

    private static DiskTaskRow Row(int pid) => new(new ProcessIdentity(pid, Start.UtcTicks), @"C:\fixture.exe", 20, 30, Start, Start);

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
