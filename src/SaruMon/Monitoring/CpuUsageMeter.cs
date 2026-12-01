using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SaruMon.Monitoring;

internal sealed class CpuUsageMeter : IDisposable
{
    private const string ProcessorTime = @"\Processor Information(_Total)\% Processor Time";
    private const string ActualFrequency = @"\Processor Information(_Total)\Actual Frequency";
    private const string ProcessorFrequency = @"\Processor Information(_Total)\Processor Frequency";
    private const uint FormatDoubleUncapped = 0x00008200;
    private nint query;
    private readonly nint usageCounter, frequencyCounter, fallbackFrequencyCounter;
    private readonly int? maximumMHz = CpuMaximumFrequency.ReadMHz();
    private readonly CpuUsageWindow usage = new();
    private long? lastCollection;

    public CpuUsageMeter()
    {
        if (PdhOpenQueryW(0, 0, out var openedQuery) != 0) return;
        usageCounter = AddCounter(openedQuery, ProcessorTime);
        frequencyCounter = AddCounter(openedQuery, ActualFrequency);
        fallbackFrequencyCounter = AddCounter(openedQuery, ProcessorFrequency);
        if (usageCounter == 0 && frequencyCounter == 0 && fallbackFrequencyCounter == 0)
        {
            PdhCloseQuery(openedQuery);
            return;
        }

        query = openedQuery;
        // The rate counters need a baseline before the first timer tick.
        if (PdhCollectQueryData(query) == 0) lastCollection = Stopwatch.GetTimestamp();
    }

    internal CpuTrayReading Read()
    {
        if (query == 0 || PdhCollectQueryData(query) != 0)
        {
            lastCollection = null;
            usage.Add(null, 0);
            return new(null, null, maximumMHz);
        }

        var now = Stopwatch.GetTimestamp();
        var elapsed = lastCollection is long before ? Stopwatch.GetElapsedTime(before, now).Ticks : 0;
        lastCollection = now;
        var percentage = usage.Add(ReadCounter(usageCounter), elapsed);
        var actual = ReadCounter(frequencyCounter);
        var frequency = actual is > 0 ? actual : ReadCounter(fallbackFrequencyCounter);
        return new(percentage, frequency is > 0 ? frequency : null, maximumMHz);
    }

    private static nint AddCounter(nint query, string path) =>
        PdhAddEnglishCounterW(query, path, 0, out var counter) == 0 ? counter : 0;

    private static double? ReadCounter(nint counter)
    {
        if (counter == 0 || PdhGetFormattedCounterValue(counter, FormatDoubleUncapped, 0, out var reading) != 0
            || reading.Status is not (0 or 1) || !double.IsFinite(reading.Value))
            return null;
        return reading.Value;
    }

    public void Dispose()
    {
        if (query == 0) return;
        PdhCloseQuery(query);
        query = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(nint dataSource, nint userData, out nint query);

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(nint query, string path, nint userData, out nint counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(nint query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint counterType, out CounterValue value);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(nint query);
}

internal readonly record struct CpuTrayReading(int? UsagePercentage, double? FrequencyMHz, int? MaximumMHz)
{
    internal int? FrequencyPercentage => FrequencyMHz is > 0 && MaximumMHz is > 0
        ? (int)Math.Round(Math.Clamp(FrequencyMHz.Value * 100 / MaximumMHz.Value, 0, 100)) : null;
}

internal sealed class CpuUsageWindow
{
    private const long WindowTicks = 4 * TimeSpan.TicksPerSecond;
    private readonly Queue<(double Percentage, long Ticks)> samples = new(5);
    private long ticks;

    internal int? Add(double? percentage, long elapsedTicks)
    {
        if (percentage is not double value || !double.IsFinite(value) || elapsedTicks <= 0)
        {
            samples.Clear();
            ticks = 0;
            return null;
        }

        elapsedTicks = Math.Min(elapsedTicks, WindowTicks);
        samples.Enqueue((Math.Clamp(value, 0, 100), elapsedTicks));
        ticks += elapsedTicks;
        while (ticks - samples.Peek().Ticks >= WindowTicks) ticks -= samples.Dequeue().Ticks;

        // Count only the part of the oldest interval that still falls in the window.
        var excess = Math.Max(0, ticks - WindowTicks);
        var weighted = -excess * samples.Peek().Percentage;
        foreach (var sample in samples) weighted += sample.Percentage * sample.Ticks;
        return (int)Math.Round(weighted / (ticks - excess));
    }
}
