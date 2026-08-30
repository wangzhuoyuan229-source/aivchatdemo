using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace ChatApp.Tests;

public class FaceRegionCacheIntegrationTests
{
    [Fact]
    public async Task LocatePrimaryFaceUsesCacheOnSecondCall()
    {
        var root = Path.Combine(Path.GetTempPath(), $"face-integration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var imagePath = Path.Combine(root, "avatar.png");
        var cachePath = Path.Combine(root, "face-cache.json");
        using (var bitmap = new SKBitmap(32, 32))
        using (var image = SKImage.FromBitmap(bitmap))
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
        using (var stream = File.Create(imagePath))
            data.SaveTo(stream);

        try
        {
            var client = new CountingMultimodalClient();
            var service = new ImageDescriptionService(
                new FixedConfigurationService(new AiSettings
                {
                    UseUnifiedApi = true,
                    ApiBaseUrl = "https://api.siliconflow.cn/v1",
                    ApiKey = "vision-key",
                    VisionModel = "Qwen/Qwen3-VL-32B-Instruct"
                }),
                client,
                NullLogger<ImageDescriptionService>.Instance,
                new JsonFaceRegionCache(cachePath));

            var first = await service.LocatePrimaryFaceAsync(imagePath, "凯尔希 精一");
            var second = await service.LocatePrimaryFaceAsync(imagePath, "凯尔希 精一");

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(first.Left, second.Left, precision: 4);
            Assert.Equal(1, client.FaceCallCount);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task NoFaceResultIsNotCached()
    {
        var root = Path.Combine(Path.GetTempPath(), $"face-integration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var imagePath = Path.Combine(root, "avatar.png");
        var cachePath = Path.Combine(root, "face-cache.json");
        CreatePng(imagePath);

        try
        {
            var client = new QueuedMultimodalClient(
                "{\"found\":false,\"box\":[]}",
                "{\"found\":true,\"box\":[120,100,520,540]}");
            var service = new ImageDescriptionService(
                new FixedConfigurationService(new AiSettings
                {
                    UseUnifiedApi = true,
                    ApiBaseUrl = "https://api.siliconflow.cn/v1",
                    ApiKey = "vision-key",
                    VisionModel = "Qwen/Qwen3-VL-32B-Instruct"
                }),
                client,
                NullLogger<ImageDescriptionService>.Instance,
                new JsonFaceRegionCache(cachePath));

            var first = await service.LocatePrimaryFaceAsync(imagePath, "凯尔希 精一");
            var second = await service.LocatePrimaryFaceAsync(imagePath, "凯尔希 精一");

            Assert.Null(first);
            Assert.NotNull(second);
            Assert.Equal(2, client.FaceCallCount);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void CreatePng(string path)
    {
        using var bitmap = new SKBitmap(32, 32);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    private sealed class QueuedMultimodalClient(params string[] responses) : IMultimodalClient
    {
        private int _index;

        public int FaceCallCount => _index;

        public Task<string> CompleteImageAsync(
            AiSettings settings,
            MultimodalImageRequest request,
            CancellationToken ct = default)
        {
            var response = responses[Math.Min(_index, responses.Length - 1)];
            Interlocked.Increment(ref _index);
            return Task.FromResult(response);
        }
    }

    private sealed class CountingMultimodalClient : IMultimodalClient
    {
        private int _faceCallCount;

        public int FaceCallCount => _faceCallCount;

        public Task<string> CompleteImageAsync(
            AiSettings settings,
            MultimodalImageRequest request,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _faceCallCount);
            return Task.FromResult("{\"found\":true,\"box\":[100,100,500,500]}");
        }
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }
}
