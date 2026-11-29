using System.Runtime.InteropServices;

namespace SaruMon;

internal static class TrayIconImage
{
    internal static readonly Color FrameColor = Color.FromArgb(181, 181, 186);

    internal static int FrameWidth(int size) => Math.Max(1, (size + 8) / 16);
    internal static int LaneSize(int interior) => (interior - 1) / 2;

    internal static int RateHeight(double rate, double minimumRate, double fullScaleRate, int height)
    {
        if (!double.IsFinite(rate) || rate <= 0) return 0;
        if (rate <= minimumRate) return 1;
        if (rate >= fullScaleRate) return height;
        var fraction = Math.Log2(rate / minimumRate) / Math.Log2(fullScaleRate / minimumRate);
        return 1 + (int)(fraction * (height - 1));
    }

    internal static void DrawFrame(Graphics graphics, int size, int borderWidth)
    {
        var interior = size - 2 * borderWidth;
        graphics.Clear(FrameColor);
        graphics.FillRectangle(Brushes.White, borderWidth, borderWidth, interior, interior);
    }

    internal static Icon FromBitmap(Bitmap bitmap)
    {
        var handle = bitmap.GetHicon();
        try { using var borrowed = Icon.FromHandle(handle); return (Icon)borrowed.Clone(); }
        finally { DestroyIcon(handle); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
}
