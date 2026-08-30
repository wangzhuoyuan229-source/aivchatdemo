using ChatApp.AI.SemanticKernel;

namespace ChatApp.Tests;

public class EmbeddingQueryCacheTests
{
    [Fact]
    public async Task ConcurrentCallersShareOneFactoryInvocation()
    {
        var cache = new EmbeddingQueryCache();
        var calls = 0;

        async Task<float[]> Factory(CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(50, ct);
            return [1f, 2f];
        }

        var first = cache.GetOrAddAsync("same", Factory);
        var second = cache.GetOrAddAsync("same", Factory);
        var third = cache.GetOrAddAsync("same", Factory);

        var results = await Task.WhenAll(first, second, third);

        Assert.Equal(1, calls);
        Assert.All(results, vector => Assert.Equal([1f, 2f], vector));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public async Task DifferentKeysInvokeFactoryIndependently()
    {
        var cache = new EmbeddingQueryCache();
        var calls = 0;

        Task<float[]> Factory(CancellationToken ct) => Task.FromResult(new[] { (float)Interlocked.Increment(ref calls) });

        var first = await cache.GetOrAddAsync("a", Factory);
        var second = await cache.GetOrAddAsync("b", Factory);

        Assert.Equal([1f], first);
        Assert.Equal([2f], second);
    }

    [Fact]
    public async Task EntryExpiresAfterTtl()
    {
        var cache = new EmbeddingQueryCache(ttl: TimeSpan.FromMilliseconds(30));
        var calls = 0;

        Task<float[]> Factory(CancellationToken ct) => Task.FromResult(new[] { (float)Interlocked.Increment(ref calls) });

        var first = await cache.GetOrAddAsync("same", Factory);
        await Task.Delay(60);
        var second = await cache.GetOrAddAsync("same", Factory);

        Assert.Equal([1f], first);
        Assert.Equal([2f], second);
    }

    [Fact]
    public async Task ClearRemovesCachedEntries()
    {
        var cache = new EmbeddingQueryCache();
        await cache.GetOrAddAsync("same", static _ => Task.FromResult(new[] { 1f }));

        cache.Clear();

        Assert.Equal(0, cache.Count);
    }
}
