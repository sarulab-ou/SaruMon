namespace SaruMon;

internal sealed class DiskActivityIcons : IDisposable
{
    internal static readonly Color ReadColor = Color.FromArgb(0x7A, 0x3F, 0xB5);
    internal static readonly Color WriteColor = Color.FromArgb(0xC7, 0x68, 0x00);
    internal static readonly Color UnavailableColor = Color.FromArgb(104, 116, 134);
    private readonly int size;
    private readonly int border;
    private readonly int interior;
    private readonly TrayIconCache<(int Read, int Write)> icons;

    internal DiskActivityIcons(int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 5);
        this.size = size;
        border = TrayIconImage.FrameWidth(size);
        interior = size - 2 * border;
        icons = new(Draw);
    }

    internal int CachedIconCount => icons.Count;
    internal Icon GetIcon(double? read, double? write) => icons.Get((Height(read), Height(write)));

    private int Height(double? rate) => rate is double value && double.IsFinite(value) && value >= 0
        ? TrayIconImage.RateHeight(value, 64_000, 4_000_000_000, interior) : -1;

    private Icon Draw((int Read, int Write) heights)
    {
        using var bitmap = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(bitmap);
        TrayIconImage.DrawFrame(graphics, size, border);
        var laneWidth = TrayIconImage.LaneSize(interior);
        DrawLane(heights.Read, border, border, ReadColor);
        DrawLane(heights.Write, size - border - laneWidth, size - border - heights.Write, WriteColor);
        return TrayIconImage.FromBitmap(bitmap);

        void DrawLane(int height, int x, int y, Color color)
        {
            if (height == 0) return;
            using var brush = new SolidBrush(height > 0 ? color : UnavailableColor);
            if (height > 0) graphics.FillRectangle(brush, x, y, laneWidth, height);
            else
            {
                var markerWidth = Math.Max(1, laneWidth / 2);
                graphics.FillRectangle(brush, x + (laneWidth - markerWidth) / 2, (size - border) / 2, markerWidth, border);
            }
        }
    }

    public void Dispose() => icons.Dispose();
}
