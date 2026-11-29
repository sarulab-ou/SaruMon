using System.Runtime.InteropServices;

namespace SaruMon;

internal static class TrayIconImage
{
    internal static readonly Color FrameColor = Color.FromArgb(181, 181, 186);

    internal static int FrameWidth(int size) => Math.Max(1, (size + 8) / 16);
    internal static int LaneSize(int interior) => (interior - 1) / 2;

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
