using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SaruMon.Monitoring;

namespace SaruMon.Tests;

internal static class TrafficIconsTests
{
    public static int Run()
    {
        BarsGrowFromOppositeEdges();
        RatesUseIntegerPixelHeights();
        CacheRemainsBounded();
        DisposedCacheCannotReturnReleasedIcons();
        SystemBarsFillByPercentage();
        CpuUsageUsesTheLastFourSeconds();
        FrequencyUsesTheFirmwareMaximum();
        Assert(MemoryUsageMeter.ReadPercentage() is >= 0 and <= 100, "Windows must report physical memory use as a percentage.");
        return 8;
    }

    private static void BarsGrowFromOppositeEdges()
    {
        foreach (var (size, border) in new[] { (16, 1), (20, 1), (24, 2), (32, 2) })
        {
            using var icons = new TrafficIcons(size);
            using var systemIcons = new SystemUsageIcons(size);
            using var system = systemIcons.GetIcon(50, 25, 75).ToBitmap();
            using var idle = icons.Idle.ToBitmap();
            using var receive = icons.GetIcon(true, 128 * 1024, 0).ToBitmap();
            using var send = icons.GetIcon(true, 0, 128 * 1024).ToBitmap();
            using var full = icons.GetIcon(true, 16 * 1024 * 1024, 16 * 1024 * 1024).ToBitmap();
            using var offline = icons.GetIcon(false, 0, 0).ToBitmap();
            var left = size / 4;
            var right = size * 3 / 4;
            var height = 1 + (size - 2 * border - 1) / 2;
            var green = TrafficIcons.ReceiveColor.ToArgb();
            var red = TrafficIcons.SendColor.ToArgb();
            var white = Color.White.ToArgb();
            for (var row = border; row < size - border; row++)
            {
                Assert(receive.GetPixel(left, row).ToArgb() == (row < border + height ? green : white), "Receive must grow from the top, one complete row at a time.");
                Assert(send.GetPixel(right, row).ToArgb() == (row >= size - border - height ? red : white), "Send must grow from the bottom, one complete row at a time.");
                Assert(receive.GetPixel(right, row).ToArgb() == white && send.GetPixel(left, row).ToArgb() == white,
                    "A direction must leave the other half blank.");
                Assert(idle.GetPixel(left, row).ToArgb() == white && idle.GetPixel(right, row).ToArgb() == white,
                    "Both halves must be blank while idle.");
            }
            foreach (var bitmap in new[] { idle, receive, send, full, offline })
            {
                Assert(bitmap.Size == new Size(size, size), "An icon must be rendered at the requested size.");
                Assert(bitmap.GetPixel(size / 2, border).ToArgb() == Color.White.ToArgb(), "Background must remain white across traffic states.");
                for (var x = 0; x < size; x++)
                {
                    for (var y = 0; y < size; y++)
                    {
                        if (x < border || x >= size - border || y < border || y >= size - border)
                            Assert(bitmap.GetPixel(x, y) == system.GetPixel(x, y), "Traffic and system usage must have identical frames.");
                    }
                }
            }
            var orange = offline.GetPixel(size / 2, size / 2);
            Assert(orange.R > orange.G && orange.G > orange.B, "Offline cross must remain orange.");
        }
    }

    private static void RatesUseIntegerPixelHeights()
    {
        const int size = 16;
        using var icons = new TrafficIcons(size);
        var previous = 0;
        for (var height = 1; height <= size - 2; height++)
        {
            var rate = height == 1 ? double.Epsilon : 1024 * Math.Pow(2, 14 * (height - 0.5) / (size - 3));
            var reverseHeight = size - 1 - height;
            var upload = 1024 * Math.Pow(2, 14 * (reverseHeight - 0.5) / (size - 3));
            using var bitmap = icons.GetIcon(true, rate, upload).ToBitmap();
            var greenRows = Enumerable.Range(1, size - 2).Count(y => bitmap.GetPixel(4, y).ToArgb() == TrafficIcons.ReceiveColor.ToArgb());
            var redRows = Enumerable.Range(1, size - 2).Count(y => bitmap.GetPixel(12, y).ToArgb() == TrafficIcons.SendColor.ToArgb());
            Assert(greenRows == height && greenRows == previous + 1 && redRows == reverseHeight,
                "Changing byte rates must update each bar independently in single-pixel steps.");
            previous = greenRows;
        }
        Assert(ReferenceEquals(icons.GetIcon(true, 16 * 1024 * 1024, 0), icons.GetIcon(true, double.MaxValue, 0)),
            "Rates above full scale must saturate at the top of the lane.");
    }

    private static void CacheRemainsBounded()
    {
        using var icons = new TrafficIcons();
        Assert(ReferenceEquals(icons.GetIcon(true, 1, 2), icons.GetIcon(true, 4, 8)),
            "Rates that produce the same pixel heights must reuse the same icon.");
        Assert(ReferenceEquals(icons.Idle, icons.GetIcon(true, double.NaN, -1)), "Invalid rates must reuse the cached idle icon.");
        Assert(ReferenceEquals(icons.Idle, icons.GetIcon(true, double.PositiveInfinity, double.NegativeInfinity)), "Non-finite rates must not create activity.");
        Assert(ReferenceEquals(icons.GetIcon(false, 0, 0), icons.GetIcon(false, double.MaxValue, double.MaxValue)), "Offline must reuse one cached icon.");
        for (var i = 0; i <= 14; i++)
            for (var j = 0; j <= 14; j++)
                icons.GetIcon(true, 1024 * Math.Pow(2, i), 1024 * Math.Pow(2, j));
        Assert(icons.CachedIconCount == TrafficIcons.MaximumCachedIcons, "Many combinations must reuse bounded cache storage.");
    }

    private static void DisposedCacheCannotReturnReleasedIcons()
    {
        var icons = new TrafficIcons();
        icons.Dispose();
        icons.Dispose();
        try { _ = icons.GetIcon(true, 1, 1); }
        catch (ObjectDisposedException) { return; }
        throw new InvalidOperationException("A disposed cache returned an invalid native icon.");
    }

    private static void SystemBarsFillByPercentage()
    {
        foreach (var (size, border) in new[] { (16, 1), (20, 1), (24, 2), (32, 2) })
        {
            using var icons = new SystemUsageIcons(size);
            var interior = size - 2 * border;
            var lane = (interior - 2) / 3;
            var middle = border + lane + 1;
            var bottom = size - border - lane;
            var blue = Color.FromArgb(0, 105, 200).ToArgb();
            var cyan = Color.FromArgb(0, 166, 196).ToArgb();
            var black = Color.Black.ToArgb();
            var white = Color.White.ToArgb();
            var frame = Color.FromArgb(181, 181, 186).ToArgb();
            foreach (var (cpu, frequency, memory, cpuWidth, frequencyWidth, memoryWidth) in new[]
            {
                (0, 0, 0, 0, 0, 0),
                (50, 25, 75, interior / 2, interior / 4, 75 * interior / 100),
                (100, 100, 100, interior, interior, interior),
                (1, 99, 99, 1, interior - 1, interior - 1),
                (110, 120, -5, interior, interior, 0)
            })
            {
                using var bitmap = icons.GetIcon(cpu, frequency, memory).ToBitmap();
                for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var outside = x < border || x >= size - border || y < border || y >= size - border;
                    var expected = outside ? frame : y < border + lane && x < border + cpuWidth ? blue
                        : y >= middle && y < bottom - 1 && x < border + frequencyWidth ? cyan
                        : y >= bottom && x < border + memoryWidth ? black : white;
                    Assert(bitmap.GetPixel(x, y).ToArgb() == expected,
                        "All three lanes must independently fill from the left and preserve the white separation and gray frame.");
                }
            }
            using var missingCpu = icons.GetIcon(null, 100, 100).ToBitmap();
            using var missingFrequency = icons.GetIcon(100, null, 100).ToBitmap();
            using var missingMemory = icons.GetIcon(100, 100, null).ToBitmap();
            var center = size / 2;
            var markerOffset = (lane - Math.Min(lane, border)) / 2;
            var middleHeight = bottom - 1 - middle;
            Assert(missingCpu.GetPixel(center, border + markerOffset).ToArgb() != white
                && missingCpu.GetPixel(center, size - border - 1).ToArgb() == black
                && missingFrequency.GetPixel(center, middle + (middleHeight - Math.Min(middleHeight, border)) / 2).ToArgb() != white
                && missingFrequency.GetPixel(center, border).ToArgb() == blue
                && missingFrequency.GetPixel(center, size - border - 1).ToArgb() == black
                && missingMemory.GetPixel(center, border).ToArgb() == blue
                && missingMemory.GetPixel(center, size - border - lane + markerOffset).ToArgb() != white,
                "Each unavailable lane must remain distinguishable from zero without masking the other reading.");
            Assert(ReferenceEquals(icons.GetIcon(50, 50, 50), icons.GetIcon(51, 51, 51)), "Equal pixel widths must reuse the cached icon.");
            for (var cpu = 0; cpu <= 100; cpu += 5)
                for (var memory = 0; memory <= 100; memory += 5)
                    icons.GetIcon(cpu, 100 - cpu, memory);
            Assert(icons.CachedIconCount == TrafficIcons.MaximumCachedIcons, "Combined usage readings must keep a bounded cache.");
        }
    }

    private static void CpuUsageUsesTheLastFourSeconds()
    {
        const long second = TimeSpan.TicksPerSecond;
        var window = new CpuUsageWindow();
        Assert(window.Add(20, second) == 20 && window.Add(100, 3 * second) == 80,
            "Usage must weight each sample by its measurement duration.");
        Assert(window.Add(30, 2 * second) == 65 && window.Add(10, 4 * second) == 10,
            "Samples and partial samples outside four seconds must expire.");
        Assert(window.Add(null, second) is null && window.Add(90, second) == 90,
            "After an unavailable sample, usage must start a fresh window.");
    }

    private static void FrequencyUsesTheFirmwareMaximum()
    {
        const int header = 8;
        const int record = 27;
        var firmware = new byte[header + 3 * record];
        BinaryPrimitives.WriteUInt32LittleEndian(firmware.AsSpan(4), 3 * record);
        WriteProcessor(firmware.AsSpan(header), 4200, true);
        WriteProcessor(firmware.AsSpan(header + record), 5100, true);
        WriteProcessor(firmware.AsSpan(header + 2 * record), 6000, false);
        Assert(CpuMaximumFrequency.ParseMHz(firmware) == 5100 && CpuMaximumFrequency.ParseMHz(firmware.AsSpan(0, 30)) is null,
            "Use the greatest populated processor maximum and reject a truncated table.");
        Assert(new CpuTrayReading(41, 2550, 5100).FrequencyPercentage == 50
            && new CpuTrayReading(41, 5300, 5100).FrequencyPercentage == 100
            && new CpuTrayReading(41, 2550, null).FrequencyPercentage is null,
            "Clock speed must use a known hardware maximum and saturate at 100 percent.");

        static void WriteProcessor(Span<byte> data, ushort max, bool populated)
        {
            data[0] = 4;
            data[1] = 25;
            data[5] = 3;
            data[24] = populated ? (byte)0x41 : (byte)0;
            BinaryPrimitives.WriteUInt16LittleEndian(data[20..], max);
        }
    }

    internal static void WritePreview(string outputPath)
    {
        using var bitmap = new Bitmap(730, 440);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.FromArgb(245, 247, 250));
        using var font = new Font("Segoe UI", 9);
        using var titleFont = new Font("Segoe UI", 12, FontStyle.Bold);
        using var ink = new SolidBrush(Color.FromArgb(35, 45, 60));
        using var dark = new SolidBrush(Color.FromArgb(32, 34, 39));
        graphics.DrawString("SaruMon · Receive ↓ / Send ↑", titleFont, ink, 20, 14);
        (string Label, bool Available, double Receive, double Send)[] samples =
        [
            ("Idle", true, 0, 0),
            ("Receive · 1 pixel", true, 1024, 0),
            ($"Send · {MainForm.FormatBitRate(128 * 1024)}", true, 0, 128 * 1024),
            ("Receive + send", true, 2 * 1024 * 1024, 64 * 1024),
            ("Offline", false, 0, 0)
        ];
        for (var index = 0; index < samples.Length; index++)
            graphics.DrawString(samples[index].Label, font, ink, 116 + index * 120, 50);

        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        var y = 80;
        foreach (var size in new[] { 16, 20, 24, 32 })
        {
            graphics.DrawString($"{size} px / 2×", font, ink, 20, y + 16);
            using var icons = new TrafficIcons(size);
            for (var index = 0; index < samples.Length; index++)
            {
                var sample = samples[index];
                var x = 108 + index * 120;
                using var source = icons.GetIcon(sample.Available, sample.Receive, sample.Send).ToBitmap();
                graphics.DrawImageUnscaled(source, x, y + 4);
                graphics.FillRectangle(dark, x + 35, y, size * 2 + 8, size * 2 + 8);
                graphics.DrawImage(source, new Rectangle(x + 39, y + 4, size * 2, size * 2));
            }
            y += 85;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        bitmap.Save(outputPath, ImageFormat.Png);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
