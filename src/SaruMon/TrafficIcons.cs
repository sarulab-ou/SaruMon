using System.Drawing.Drawing2D;

namespace SaruMon;

internal enum TrafficState { Idle, Receiving, Sending, Both, Offline }

internal sealed class TrafficIcons : IDisposable
{
    public static readonly Color ReceiveColor = Color.FromArgb(0, 140, 62);
    public static readonly Color SendColor = Color.FromArgb(210, 24, 35);
    internal const int MaximumCachedIcons = TrayIconCache<(int Receive, int Send, bool Offline)>.Capacity;
    private const double MinimumRate = 1024;
    private const double FullScaleRate = 16 * 1024 * 1024;
    private readonly int size;
    private readonly int borderWidth;
    private readonly int interiorSize;
    private readonly TrayIconCache<(int Receive, int Send, bool Offline)> icons;

    public TrafficIcons(int size = 32)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 5);
        this.size = size;
        borderWidth = TrayIconImage.FrameWidth(size);
        interiorSize = size - 2 * borderWidth;
        icons = new(Create);
    }

    public Icon Idle => GetIcon(true, 0, 0);
    internal int CachedIconCount => icons.Count;

    public Icon GetIcon(bool isAvailable, double downloadBytesPerSecond, double uploadBytesPerSecond)
    {
        var receive = isAvailable ? BarHeight(downloadBytesPerSecond) : 0;
        var send = isAvailable ? BarHeight(uploadBytesPerSecond) : 0;
        return icons.Get((receive, send, !isAvailable));
    }

    private int BarHeight(double rate)
    {
        if (!double.IsFinite(rate) || rate <= 0) return 0;
        if (rate <= MinimumRate) return 1;
        if (rate >= FullScaleRate) return interiorSize;
        var fraction = Math.Log2(rate / MinimumRate) / Math.Log2(FullScaleRate / MinimumRate);
        return 1 + (int)(fraction * (interiorSize - 1));
    }

    private Icon Create((int Receive, int Send, bool Offline) key)
    {
        var (receive, send, offline) = key;
        using var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        TrayIconImage.DrawFrame(g, size, borderWidth);
        if (offline)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(size / 16f, size / 16f);
            using var pen = CreateStroke(Color.FromArgb(204, 112, 0));
            g.DrawLine(pen, 4, 4, 12, 12);
            g.DrawLine(pen, 12, 4, 4, 12);
        }
        else
        {
            var laneWidth = TrayIconImage.LaneSize(interiorSize);
            if (receive > 0)
            {
                using var green = new SolidBrush(ReceiveColor);
                g.FillRectangle(green, borderWidth, borderWidth, laneWidth, receive);
            }
            if (send > 0)
            {
                using var red = new SolidBrush(SendColor);
                g.FillRectangle(red, size - borderWidth - laneWidth, size - borderWidth - send, laneWidth, send);
            }
        }
        return TrayIconImage.FromBitmap(bitmap);
    }

    private static Pen CreateStroke(Color color) => new(color, 2f)
    {
        StartCap = LineCap.Round,
        EndCap = LineCap.Round,
        LineJoin = LineJoin.Round
    };

    public void Dispose() => icons.Dispose();
}
