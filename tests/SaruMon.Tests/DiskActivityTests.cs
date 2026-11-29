using System.Drawing;
using System.Text.Json;
using SaruMon.Monitoring;

namespace SaruMon.Tests;

internal static class DiskActivityTests
{
    internal static int Run()
    {
        RendersReadAndWriteBars();
        LimitsQuantizedIcons();
        SelectsAnIndividualPhysicalDisk();
        RestoresDiskSettings();
        return 4;
    }

    private static void RendersReadAndWriteBars()
    {
        foreach (var size in new[] { 16, 20, 24, 32 })
        {
            using var disk = new DiskActivityIcons(size);
            using var traffic = new TrafficIcons(size);
            using var reference = traffic.Idle.ToBitmap();
            using var idle = disk.GetIcon(0, 0).ToBitmap();
            using var both = disk.GetIcon(16_000_000, 16_000_000).ToBitmap();
            using var limits = disk.GetIcon(64_000, 4_000_000_000).ToBitmap();
            using var partial = disk.GetIcon(null, 4_000_000_000).ToBitmap();
            using var missingWrite = disk.GetIcon(0, null).ToBitmap();
            var border = TrayIconImage.FrameWidth(size);
            var height = 1 + (size - 2 * border - 1) / 2;
            var read = Color.FromArgb(0x7A, 0x3F, 0xB5).ToArgb();
            var write = Color.FromArgb(0xC7, 0x68, 0x00).ToArgb();
            var unavailable = DiskActivityIcons.UnavailableColor.ToArgb();
            var white = Color.White.ToArgb();
            var left = size / 4;
            var right = size * 3 / 4;
            Assert(idle.Size == new Size(size, size), "The tray icon must be square at each requested size.");
            for (var y = 0; y < size; y++)
            {
                Assert(idle.GetPixel(0, y) == reference.GetPixel(0, y)
                    && both.GetPixel(size - 1, y) == reference.GetPixel(size - 1, y), "The disk and network frames must match.");
                if (y < border || y >= size - border) continue;
                Assert(idle.GetPixel(left, y).ToArgb() == white && idle.GetPixel(right, y).ToArgb() == white,
                    "Known zero rates must leave both lanes blank.");
                Assert(both.GetPixel(left, y).ToArgb() == (y < border + height ? read : white)
                    && both.GetPixel(right, y).ToArgb() == (y >= size - border - height ? write : white),
                    "Purple reads grow down and orange writes grow up independently.");
                Assert(limits.GetPixel(left, y).ToArgb() == (y == border ? read : white)
                    && limits.GetPixel(right, y).ToArgb() == write, "The minimum and full-scale rates must fill one row and the whole lane.");
                Assert(partial.GetPixel(left, y).ToArgb() != read && partial.GetPixel(right, y).ToArgb() == write
                    && missingWrite.GetPixel(left, y).ToArgb() == white, "Unknown and known directions must render independently.");
            }
            var markerY = (size - border) / 2;
            Assert(partial.GetPixel(left, markerY).ToArgb() == unavailable
                && missingWrite.GetPixel(right, markerY).ToArgb() == unavailable, "Unknown directions must show a short gray mark.");
        }
    }

    private static void LimitsQuantizedIcons()
    {
        using var disk = new DiskActivityIcons(16);
        Assert(ReferenceEquals(disk.GetIcon(1, 2), disk.GetIcon(63_999, 64_000)), "Positive rates below the threshold share a one-pixel icon.");
        Assert(ReferenceEquals(disk.GetIcon(4_000_000_000, null), disk.GetIcon(1e10, double.NaN)), "Rates saturate; invalid rates use the no-data lane.");
        for (var read = 0; read < 15; read++)
            for (var write = 0; write < 15; write++)
                disk.GetIcon(64_000 * Math.Pow(62_500, read / 14d), 64_000 * Math.Pow(62_500, write / 14d));
        Assert(disk.CachedIconCount == 32, "Cached graphics must have a fixed upper bound.");
    }

    private static void SelectsAnIndividualPhysicalDisk()
    {
        DiskDevice[] disks = [new("0 D:"), new("1 C: E:"), new("2")];
        Assert(DiskDevice.Select(disks, null, "c:")?.Instance == "1 C: E:", "Auto must find the exact Windows drive token, including on a multi-volume disk.");
        Assert(DiskDevice.Select(disks, "2", "C:")?.Label == "ディスク 2", "A disk with no drive letters must be selectable.");
        Assert(DiskDevice.Select(disks, "9 F:", "C:") is null, "A missing selection must not switch to a different disk.");
        Assert(DiskDevice.Select([.. disks, new("3 C:")], null, "C:") is null, "An ambiguous Windows disk must require selection.");
    }

    private static void RestoresDiskSettings()
    {
        var legacy = JsonSerializer.Deserialize<AppSettings>("""{"InterfaceId":"wifi"}""")!;
        Assert(legacy is { ShowDiskActivity: true, DiskActivityInstance: null }, "Existing settings must enable the automatic disk by default.");
        legacy.ShowDiskActivity = false;
        legacy.DiskActivityInstance = "1 E:";
        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(legacy))!;
        Assert(restored is { ShowDiskActivity: false, DiskActivityInstance: "1 E:", InterfaceId: "wifi" }, "Explicit selection and visibility must round-trip.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
