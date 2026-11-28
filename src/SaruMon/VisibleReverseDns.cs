using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SaruMon;

/// <summary>Looks up visible destinations in batches on behalf of a dashboard view.</summary>
internal sealed class VisibleReverseDns(
    Func<bool> canResolve, Func<IEnumerable<IPAddress>> visibleAddresses, Action redraw, ReverseDnsResolver? resolver = null)
{
    private readonly ReverseDnsResolver cache = resolver ?? new ReverseDnsResolver();
    private CancellationTokenSource? active;

    internal string? CachedName(IPAddress ip) => cache.TryGetCached(ip, out var name) ? name : null;

    internal void Start()
    {
        if (active is not null || !canResolve()) return;
        var addresses = PendingAddresses();
        if (addresses.Length == 0) return;

        active = new CancellationTokenSource();
        _ = ResolveAsync(addresses, active);
    }

    internal void Cancel()
    {
        active?.Cancel();
        active = null;
    }

    private IPAddress[] PendingAddresses() =>
        visibleAddresses().Distinct().Where(ip => !cache.TryGetCached(ip, out _)).Take(4).ToArray();

    private async Task ResolveAsync(IPAddress[] pending, CancellationTokenSource cancellation)
    {
        try
        {
            while (pending.Length > 0)
            {
                var names = await Task.WhenAll(pending.Select(ip => cache.ResolveAsync(ip, cancellation.Token)));
                if (cancellation.IsCancellationRequested || !canResolve()) return;
                if (names.Any(name => name is not null)) redraw();
                if (!canResolve() || cancellation.IsCancellationRequested) return;
                pending = PendingAddresses();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is SocketException or ArgumentException or InvalidOperationException)
        {
            Debug.WriteLine("SaruMon reverse DNS: " + ex);
        }
        finally
        {
            if (ReferenceEquals(active, cancellation)) active = null;
            cancellation.Dispose();
        }
    }
}
