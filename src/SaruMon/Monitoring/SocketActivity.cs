using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SaruMon.Monitoring;

internal readonly record struct SocketActivityKey(IPAddress LocalAddress, int LocalPort,
    IPAddress? RemoteAddress, int RemotePort, int Pid)
{
    internal static IPAddress Normalize(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
        // The network events do not include an IPv6 zone ID.
        return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0
            ? new IPAddress(address.GetAddressBytes()) : address;
    }
}

internal sealed record SocketActivity(string LocalAddress, int LocalPort, string? RemoteAddress,
    int RemotePort, int Pid, long Timestamp)
{
    internal SocketActivityKey ParseKey() => new(SocketActivityKey.Normalize(TrafficWireProtocol.ParseAddress(LocalAddress)),
        LocalPort, RemoteAddress is null ? null : SocketActivityKey.Normalize(TrafficWireProtocol.ParseAddress(RemoteAddress)), RemotePort, Pid);
}

internal sealed record SocketActivitySnapshot(HashSet<SocketActivityKey> Keys, bool Incomplete);

// Accessed under the client's snapshot lock. Retains recent activity across table refreshes.
internal sealed class SocketActivityIndex(int capacity = TrafficWireProtocol.MaxEntries)
{
    private readonly Dictionary<SocketActivityKey, long> latest = new();
    private long lastOmission;

    internal void Add(SocketActivity[] activities, bool incomplete)
    {
        if (incomplete) lastOmission = Stopwatch.GetTimestamp();
        foreach (var activity in activities)
        {
            var key = activity.ParseKey();
            latest[key] = Math.Max(latest.GetValueOrDefault(key), activity.Timestamp);
        }
        if (latest.Count <= capacity) return;
        foreach (var entry in latest.OrderBy(row => row.Value).Take(latest.Count - capacity).ToArray())
        {
            lastOmission = Math.Max(lastOmission, entry.Value);
            latest.Remove(entry.Key);
        }
    }

    internal SocketActivitySnapshot Since(long cutoff) => new(
        latest.Where(row => row.Value >= cutoff).Select(row => row.Key).ToHashSet(), lastOmission >= cutoff);

    internal void Clear()
    {
        latest.Clear();
        lastOmission = 0;
    }
}
