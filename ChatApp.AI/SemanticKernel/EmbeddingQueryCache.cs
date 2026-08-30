using System.Collections.Concurrent;

namespace ChatApp.AI.SemanticKernel;

/// <summary>
/// TTL + capacity bounded, single-flight cache for single-text embedding queries.
/// Concurrent callers with the same key share one factory invocation, so memory
/// recall and knowledge retrieval no longer issue duplicate remote requests for the
/// same query text.
/// </summary>
internal sealed class EmbeddingQueryCache
{
    private readonly TimeSpan _ttl;
    private readonly int _capacity;
    private readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<float[]>>> _inflight =
        new(StringComparer.Ordinal);

    public EmbeddingQueryCache(TimeSpan? ttl = null, int capacity = 256)
    {
        _ttl = ttl ?? TimeSpan.FromSeconds(60);
        _capacity = Math.Max(1, capacity);
    }

    public int Count => _cache.Count;

    public async Task<float[]> GetOrAddAsync(
        string key,
        Func<CancellationToken, Task<float[]>> factory,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);

        if (_cache.TryGetValue(key, out var cached))
        {
            if (DateTime.UtcNow - cached.At <= _ttl)
                return cached.Vector;

            _cache.TryRemove(key, out _);
        }

        var lazy = _inflight.GetOrAdd(
            key,
            static (key, state) => new Lazy<Task<float[]>>(
                () => state.factory(state.ct),
                LazyThreadSafetyMode.ExecutionAndPublication),
            (factory, ct));

        try
        {
            var vector = await lazy.Value.WaitAsync(ct);
            _cache[key] = new Entry(vector);
            PruneExpired();
            return vector;
        }
        catch
        {
            if (lazy.IsValueCreated && lazy.Value.IsCompleted)
                _inflight.TryRemove(new KeyValuePair<string, Lazy<Task<float[]>>>(key, lazy));
            throw;
        }
        finally
        {
            if (lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully)
                _inflight.TryRemove(new KeyValuePair<string, Lazy<Task<float[]>>>(key, lazy));
        }
    }

    public void Clear()
    {
        _cache.Clear();
    }

    private void PruneExpired()
    {
        if (_cache.Count <= _capacity) return;
        foreach (var pair in _cache
                     .Where(pair => DateTime.UtcNow - pair.Value.At > _ttl)
                     .Take(Math.Max(0, _cache.Count - _capacity)))
            _cache.TryRemove(pair.Key, out _);

        while (_cache.Count > _capacity)
        {
            var oldest = _cache.MinBy(pair => pair.Value.At);
            if (oldest.Key is null) break;
            _cache.TryRemove(oldest.Key, out _);
        }
    }

    private sealed record Entry(float[] Vector, DateTime At = default)
    {
        public DateTime At { get; } = At == default ? DateTime.UtcNow : At;
    }
}
