using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure.Repositories;

namespace ChatApp.Tests;

public class FaceRegionCacheTests
{
    [Fact]
    public async Task FoundAndNotFoundResultsRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"face-cache-{Guid.NewGuid():N}.json");
        var imagePath = Path.Combine(Path.GetTempPath(), $"face-image-{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(imagePath, new byte[10]);
            var cache = new JsonFaceRegionCache(path);
            var key = Key(imagePath);

            Assert.False((await cache.TryGetAsync(key)).IsHit);

            var region = new ImageFaceRegion
            {
                Left = 0.1,
                Top = 0.2,
                Right = 0.6,
                Bottom = 0.7
            };
            await cache.SetAsync(key, region);

            var hit = await cache.TryGetAsync(key);
            Assert.True(hit.IsHit);
            Assert.NotNull(hit.Region);
            Assert.Equal(0.1, hit.Region!.Left, precision: 4);
            Assert.Equal(0.7, hit.Region.Bottom, precision: 4);

            await cache.SetAsync(key, null);
            var notFound = await cache.TryGetAsync(key);
            Assert.True(notFound.IsHit);
            Assert.Null(notFound.Region);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(imagePath)) File.Delete(imagePath);
        }
    }

    [Fact]
    public async Task FileSizeOrModifiedTimeChangeInvalidatesCache()
    {
        var cachePath = Path.Combine(Path.GetTempPath(), $"face-cache-{Guid.NewGuid():N}.json");
        var imagePath = Path.Combine(Path.GetTempPath(), $"face-image-{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(imagePath, new byte[10]);
            var cache = new JsonFaceRegionCache(cachePath);
            await cache.SetAsync(Key(imagePath), new ImageFaceRegion
            {
                Left = 0.1,
                Top = 0.1,
                Right = 0.5,
                Bottom = 0.5
            });
            Assert.True((await cache.TryGetAsync(Key(imagePath))).IsHit);

            await File.WriteAllBytesAsync(imagePath, new byte[20]);
            Assert.False((await cache.TryGetAsync(Key(imagePath))).IsHit);
        }
        finally
        {
            if (File.Exists(cachePath)) File.Delete(cachePath);
            if (File.Exists(imagePath)) File.Delete(imagePath);
        }
    }

    [Fact]
    public async Task DifferentSubjectHintOrVisionModelDoesNotShareCache()
    {
        var path = Path.Combine(Path.GetTempPath(), $"face-cache-{Guid.NewGuid():N}.json");
        var imagePath = Path.Combine(Path.GetTempPath(), $"face-image-{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(imagePath, new byte[10]);
            var cache = new JsonFaceRegionCache(path);
            var baseKey = Key(imagePath);
            await cache.SetAsync(baseKey, new ImageFaceRegion
            {
                Left = 0.1,
                Top = 0.1,
                Right = 0.5,
                Bottom = 0.5
            });

            var otherSubject = baseKey with { SubjectHint = "另一个角色" };
            var otherModel = baseKey with { VisionModel = "another-vlm" };
            Assert.False((await cache.TryGetAsync(otherSubject)).IsHit);
            Assert.False((await cache.TryGetAsync(otherModel)).IsHit);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(imagePath)) File.Delete(imagePath);
        }
    }

    [Fact]
    public async Task CorruptCacheFileFallsBackToMiss()
    {
        var path = Path.Combine(Path.GetTempPath(), $"face-cache-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, "{not-json");
            var cache = new JsonFaceRegionCache(path);

            Assert.False((await cache.TryGetAsync(Key(path))).IsHit);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static FaceRegionCacheKey Key(string sourcePath)
    {
        var info = new FileInfo(sourcePath);
        return new FaceRegionCacheKey(
            sourcePath,
            info.Length,
            info.LastWriteTimeUtc,
            "https://api.siliconflow.cn/v1",
            "Qwen/Qwen3-VL-32B-Instruct",
            "凯尔希 精一");
    }
}
