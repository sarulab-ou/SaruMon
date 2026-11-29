namespace SaruMon;

internal sealed class TrayIconCache<TKey>(Func<TKey, Icon> create) : IDisposable where TKey : IEquatable<TKey>
{
    internal const int Capacity = 32;
    private readonly LinkedList<(TKey Key, Icon Icon)> icons = new();
    private bool disposed;

    internal int Count => icons.Count;

    internal Icon Get(TKey key)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        for (var node = icons.First; node is not null; node = node.Next)
        {
            if (!key.Equals(node.Value.Key)) continue;
            icons.Remove(node);
            icons.AddFirst(node);
            return node.Value.Icon;
        }

        var icon = create(key);
        icons.AddFirst((key, icon));
        // The latest icon and the one still assigned during assignment are both retained.
        if (icons.Count > Capacity)
        {
            icons.Last!.Value.Icon.Dispose();
            icons.RemoveLast();
        }
        return icon;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var entry in icons) entry.Icon.Dispose();
        icons.Clear();
    }
}
