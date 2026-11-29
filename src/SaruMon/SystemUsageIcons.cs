namespace SaruMon;

internal sealed class SystemUsageIcons : IDisposable
{
    internal static readonly Color CpuColor = Color.FromArgb(0, 105, 200);
    internal static readonly Color MemoryColor = Color.FromArgb(197, 88, 0);
    private static readonly Color UnavailableColor = Color.FromArgb(76, 94, 113);

    private readonly int size;
    private readonly int borderWidth;
    private readonly int interiorSize;
    private readonly TrayIconCache<(int Cpu, int Memory)> icons;

    public SystemUsageIcons(int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 5);
        this.size = size;
        borderWidth = TrayIconImage.FrameWidth(size);
        interiorSize = size - 2 * borderWidth;
        icons = new(Draw);
    }

    public Icon GetIcon(int? cpu, int? memory) => icons.Get((BarWidth(cpu), BarWidth(memory)));
    internal int CachedIconCount => icons.Count;

    private int BarWidth(int? percentage) => percentage switch
    {
        null => -1,
        <= 0 => 0,
        _ => Math.Max(1, Math.Min(percentage.Value, 100) * interiorSize / 100)
    };

    private Icon Draw((int Cpu, int Memory) widths)
    {
        using var bitmap = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(bitmap);
        TrayIconImage.DrawFrame(graphics, size, borderWidth);
        var lane = TrayIconImage.LaneSize(interiorSize);
        DrawLane(widths.Cpu, borderWidth, CpuColor);
        DrawLane(widths.Memory, size - borderWidth - lane, MemoryColor);
        return TrayIconImage.FromBitmap(bitmap);

        void DrawLane(int width, int top, Color color)
        {
            if (width > 0)
            {
                using var brush = new SolidBrush(color);
                graphics.FillRectangle(brush, borderWidth, top, width, lane);
            }
            else if (width < 0)
            {
                using var marker = new SolidBrush(UnavailableColor);
                var markerWidth = Math.Max(1, interiorSize / 4);
                var markerHeight = Math.Min(lane, borderWidth);
                graphics.FillRectangle(marker, (size - markerWidth) / 2, top + (lane - markerHeight) / 2, markerWidth, markerHeight);
            }
        }
    }

    public void Dispose() => icons.Dispose();
}
