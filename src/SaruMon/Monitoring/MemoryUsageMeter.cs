using System.Runtime.InteropServices;

namespace SaruMon.Monitoring;

internal static class MemoryUsageMeter
{
    private static readonly uint StatusSize = (uint)Marshal.SizeOf<MemoryStatus>();

    internal static int? ReadPercentage()
    {
        var status = new MemoryStatus { Length = StatusSize };
        return GlobalMemoryStatusEx(ref status) && status.Load <= 100 ? (int)status.Load : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);
}
