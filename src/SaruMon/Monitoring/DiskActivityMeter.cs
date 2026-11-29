using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SaruMon.Monitoring;

internal sealed record DiskDevice(string Instance)
{
    private int DriveListStart => Instance.IndexOf(' ');
    internal int Number => int.TryParse(DriveListStart < 0 ? Instance : Instance[..DriveListStart],
        NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : int.MaxValue;

    internal string Label => DriveListStart < 0 || Number == int.MaxValue
        ? $"ディスク {Instance}"
        : $"ディスク {Instance[..DriveListStart]} ({Instance[(DriveListStart + 1)..]})";

    internal static DiskDevice? Select(DiskDevice[] disks, string? savedInstance, string? systemDrive)
    {
        if (savedInstance is not null)
            return disks.FirstOrDefault(disk => string.Equals(disk.Instance, savedInstance, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(systemDrive)) return null;
        var matching = disks.Where(disk => disk.Instance.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1).Contains(systemDrive, StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
        return matching.Length == 1 ? matching[0] : null;
    }
}

internal readonly record struct DiskActivitySample(double? Read, double? Write, bool Initializing = false);

internal interface IDiskActivityMeter : IDisposable
{
    DiskDevice[] Enumerate();
    DiskActivitySample Read(string instance);
    void Reset();
}

// Used by one worker at a time. The query retains the previous raw sample for both directions.
internal sealed class DiskActivityMeter : IDiskActivityMeter
{
    private const string ReadCounter = "Disk Read Bytes/sec";
    private const string WriteCounter = "Disk Write Bytes/sec";
    private const uint MoreData = 0x800007D2;
    private const uint RefreshCounters = 0x4;
    private const uint FormatBytesPerSecond = 0x200 | 0x1000 | 0x8000; // DOUBLE | NOSCALE | NOCAP100
    private PdhQueryHandle? query;
    private nint readCounter;
    private nint writeCounter;
    private string? selected;
    private long retryAt;
    private bool hasBaseline;

    public DiskDevice[] Enumerate()
    {
        using var catalog = OpenQuery();
        if (catalog is null || PdhAddEnglishCounter(catalog, CounterPath("*", ReadCounter), 0, out var wildcard) != 0)
            return [];
        var localized = LocalizedPath(wildcard);
        if (localized is null) return [];
        uint chars = 0;
        if (PdhExpandWildCardPath(null, localized, 0, ref chars, RefreshCounters) != MoreData || chars is < 2 or > 131_072)
            return [];
        var buffer = Marshal.AllocHGlobal(checked((int)chars * sizeof(char)));
        try
        {
            if (PdhExpandWildCardPath(null, localized, buffer, ref chars, 0) != 0) return [];
            return Marshal.PtrToStringUni(buffer, checked((int)chars)).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(InstanceFromPath).OfType<string>().Where(instance => !instance.Equals("_Total", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(instance => new DiskDevice(instance))
                .OrderBy(disk => disk.Number).ThenBy(disk => disk.Instance, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public DiskActivitySample Read(string instance)
    {
        if (!string.Equals(instance, selected, StringComparison.OrdinalIgnoreCase))
        {
            Reset();
            selected = instance;
        }
        if (query is null)
        {
            var now = Stopwatch.GetTimestamp();
            if (now < retryAt) return default;
            var opened = OpenQuery();
            if (opened is not null)
            {
                readCounter = AddCounter(opened, instance, ReadCounter);
                writeCounter = AddCounter(opened, instance, WriteCounter);
                if (readCounter != 0 || writeCounter != 0) query = opened;
                else opened.Dispose();
            }
            if (query is null)
            {
                retryAt = now + Stopwatch.Frequency * 10;
                return default;
            }
        }
        if (PdhCollectQueryData(query) != 0)
        {
            hasBaseline = false;
            return default;
        }
        if (!hasBaseline)
        {
            hasBaseline = true;
            return new(null, null, Initializing: true);
        }
        return new(ReadRate(readCounter), ReadRate(writeCounter));
    }

    public void Reset()
    {
        query?.Dispose();
        query = null;
        selected = null;
        retryAt = 0;
        hasBaseline = false;
    }

    public void Dispose() => Reset();

    private static PdhQueryHandle? OpenQuery()
    {
        if (PdhOpenQuery(null, 0, out var handle) == 0) return handle;
        handle?.Dispose();
        return null;
    }

    private static string CounterPath(string instance, string counter) => $@"\PhysicalDisk({instance})\{counter}";

    private static nint AddCounter(PdhQueryHandle handle, string instance, string counter) =>
        PdhAddEnglishCounter(handle, CounterPath(instance, counter), 0, out var result) == 0 ? result : 0;

    private static double? ReadRate(nint counter)
    {
        if (counter == 0 || PdhGetFormattedCounterValue(counter, FormatBytesPerSecond, 0, out var value) != 0
            || value.Status > 1 || !double.IsFinite(value.Value) || value.Value < 0) return null;
        return value.Value;
    }

    private static string? InstanceFromPath(string path)
    {
        var end = path.LastIndexOf(@")\", StringComparison.Ordinal);
        if (end < 1) return null;
        var start = path.LastIndexOf('(', end - 1);
        return start >= 0 && start + 1 < end ? path[(start + 1)..end] : null;
    }

    private static string? LocalizedPath(nint counter)
    {
        uint size = 0;
        if (PdhGetCounterInfo(counter, false, ref size, 0) != MoreData
            || size < Marshal.SizeOf<CounterInfoHeader>() || size > 65_536) return null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            return PdhGetCounterInfo(counter, false, ref size, buffer) == 0
                ? Marshal.PtrToStringUni(Marshal.PtrToStructure<CounterInfoHeader>(buffer).FullPath) : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterInfoHeader
    {
        internal uint Length, Type, Version, Status;
        internal int Scale, DefaultScale;
        internal nuint UserData, QueryUserData;
        internal nint FullPath;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct FormattedCounterValue
    {
        [FieldOffset(0)] internal uint Status;
        [FieldOffset(8)] internal double Value;
    }

    private sealed class PdhQueryHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQuery(string? source, nuint userData, out PdhQueryHandle query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(nint query);

    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounter(PdhQueryHandle query, string path, nuint userData, out nint counter);

    [DllImport("pdh.dll", EntryPoint = "PdhGetCounterInfoW", ExactSpelling = true)]
    private static extern uint PdhGetCounterInfo(nint counter, [MarshalAs(UnmanagedType.U1)] bool explain, ref uint size, nint buffer);

    [DllImport("pdh.dll", EntryPoint = "PdhExpandWildCardPathW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhExpandWildCardPath(string? source, string path, nint buffer, ref uint chars, uint flags);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(PdhQueryHandle query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out FormattedCounterValue value);
}
