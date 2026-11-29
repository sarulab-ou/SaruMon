using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SaruMon;

/// <summary>Looks up visible destinations in batches on behalf of a dashboard view.</summary>
internal sealed class VisibleReverseDns(
    Func<bool> canResolve, Func<IEnumerable<IPAddress>> visibleAddresses, Action redraw, ReverseDnsResolver? resolver = null)
{
    private const int BatchSize = 4;
    private readonly ReverseDnsResolver cache = resolver ?? new ReverseDnsResolver();
    private CancellationTokenSource? active;
    private int exportsInProgress;

    internal string? CachedName(IPAddress ip) => cache.TryGetCached(ip, out var name) ? name : null;

    internal void Start()
    {
        if (exportsInProgress > 0 || active is not null || !canResolve()) return;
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

    internal async Task<IReadOnlyDictionary<string, string>> ResolveForExportAsync(
        IEnumerable<string> addresses, CancellationToken cancellationToken)
    {
        exportsInProgress++;
        Cancel();
        try
        {
            // Keep results for the whole export even if the on-screen cache evicts them.
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            var missing = new List<(string Address, IPAddress Ip)>();
            foreach (var address in addresses.Distinct(StringComparer.Ordinal))
            {
                if (!IPAddress.TryParse(address, out var ip)) continue;
                if (!cache.TryGetCached(ip, out var name)) missing.Add((address, ip));
                else if (name is not null) names.Add(address, name);
            }

            foreach (var batch in missing.Chunk(BatchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resolved = await Task.WhenAll(batch.Select(async item => (item.Address,
                    Name: await cache.ResolveAsync(item.Ip, cancellationToken))));
                foreach (var item in resolved)
                    if (item.Name is { } name) names.Add(item.Address, name);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return names;
        }
        finally
        {
            exportsInProgress--;
            Start();
        }
    }

    private IPAddress[] PendingAddresses() =>
        visibleAddresses().Distinct().Where(ip => !cache.TryGetCached(ip, out _)).Take(BatchSize).ToArray();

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
