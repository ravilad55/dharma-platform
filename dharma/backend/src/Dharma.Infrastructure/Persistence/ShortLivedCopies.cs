namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// Values that are read again after a short time. Requests that arrive together share one read. A failed read is not kept. Values that are over their time
/// and then the oldest are dropped when the total size is above the limit.
/// </summary>
internal sealed class ShortLivedCopies<TKey, TValue>(TimeProvider clock, TimeSpan lifetime, long capacity, Func<TValue, long> sizeOf) where TKey : notnull
{
    private readonly object gate = new();
    private readonly Dictionary<TKey, Entry> entries = [];

    /// <param name="key">Which value.</param>
    /// <param name="load">Not cancelled with the request that began it, because others may wait for it too.</param>
    /// <param name="cancellationToken">Ends only the waiting of this caller.</param>
    public Task<TValue> GetAsync(TKey key, Func<Task<TValue>> load, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (!entries.TryGetValue(key, out var entry) || IsOver(entry, now))
            {
                // The age counts from the beginning of the read, so that no value is older than the lifetime.
                entry = new Entry(now);
                entries[key] = entry;
                var created = entry;
                created.Value = Task.Run(() => LoadAsync(key, created, load), CancellationToken.None);
            }
            return entry.Value!.WaitAsync(cancellationToken);
        }
    }

    internal int Count
    {
        get { lock (gate) return entries.Count; }
    }

    private async Task<TValue> LoadAsync(TKey key, Entry entry, Func<Task<TValue>> load)
    {
        try
        {
            var value = await load();
            var size = sizeOf(value);
            lock (gate)
            {
                entry.Size = size;
                Trim();
            }
            return value;
        }
        catch
        {
            lock (gate)
                if (entries.TryGetValue(key, out var current) && ReferenceEquals(current, entry)) entries.Remove(key);
            throw;
        }
    }

    private void Trim()
    {
        var now = clock.GetUtcNow();
        foreach (var over in entries.Where(pair => pair.Value.Size is not null && IsOver(pair.Value, now)).Select(pair => pair.Key).ToArray()) entries.Remove(over);
        var total = entries.Values.Sum(entry => entry.Size ?? 0);
        foreach (var (key, entry) in entries.Where(pair => pair.Value.Size is not null).OrderBy(pair => pair.Value.StartedAt).ToArray())
        {
            if (total <= capacity) return;
            entries.Remove(key);
            total -= entry.Size!.Value;
        }
    }

    // A clock that was set back must not keep a value for longer.
    private bool IsOver(Entry entry, DateTimeOffset now) => now - entry.StartedAt >= lifetime || now < entry.StartedAt;

    private sealed class Entry(DateTimeOffset startedAt)
    {
        public DateTimeOffset StartedAt { get; } = startedAt;
        public Task<TValue>? Value { get; set; }
        /// <summary>Null until it is read.</summary>
        public long? Size { get; set; }
    }
}
