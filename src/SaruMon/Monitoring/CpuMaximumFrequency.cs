using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace SaruMon.Monitoring;

internal static class CpuMaximumFrequency
{
    private const uint RawSmbios = 0x52534D42; // RSMB
    private const int HeaderSize = 8;

    internal static int? ReadMHz()
    {
        var length = GetSystemFirmwareTable(RawSmbios, 0, null, 0);
        if (length is < HeaderSize or > 1024 * 1024) return null;
        var buffer = new byte[length];
        return GetSystemFirmwareTable(RawSmbios, 0, buffer, length) == length ? ParseMHz(buffer) : null;
    }

    internal static int? ParseMHz(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < HeaderSize) return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
        if (length > buffer.Length - HeaderSize) return null;
        var table = buffer.Slice(HeaderSize, (int)length);
        var maximum = 0;
        while (table.Length >= 4 && table[0] != 127)
        {
            var size = table[1];
            if (size < 4 || size > table.Length) return null;
            // SMBIOS Type 4, central processor, populated socket.
            if (table[0] == 4 && size >= 25 && table[5] == 3 && (table[24] & 0x40) != 0)
                maximum = Math.Max(maximum, BinaryPrimitives.ReadUInt16LittleEndian(table[20..]));

            var end = table[size..].IndexOf("\0\0"u8);
            if (end < 0) return null;
            table = table[(size + end + 2)..];
        }
        return maximum > 0 ? maximum : null;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint table, [Out] byte[]? buffer, uint size);
}
