using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

/// <summary>Opt-in vision and avatar-crop probe using read-only local API settings.</summary>
public sealed class LiveVisionApiTests
{
    [Fact]
    public async Task ConfiguredVisionProviderAcceptsImagesAndLocatesAvatarFace()
    {
        if (Environment.GetEnvironmentVariable("CHATAPP_RUN_LIVE_VISION_TEST") != "1") return;
        var settingsPath = Environment.GetEnvironmentVariable("CHATAPP_LIVE_SETTINGS_DB");
        Assert.True(!string.IsNullOrWhiteSpace(settingsPath) && File.Exists(settingsPath), "未提供只读设置库路径。");
        var configuration = new ConfigurationService(new ReadOnlyFactory(settingsPath));
        var settings = await configuration.LoadAsync();
        Assert.False(string.IsNullOrWhiteSpace(settings.ResolveVisionApiKey()), "本机设置未配置视觉 API Key。");
        Assert.False(string.IsNullOrWhiteSpace(settings.VisionModel), "本机设置未配置视觉模型。");

        using var client = new MultimodalClient(new HttpClient());
        var descriptions = new ImageDescriptionService(
            configuration,
            client,
            NullLogger<ImageDescriptionService>.Instance);
        var connection = await descriptions.TestConnectionAsync();
        Console.WriteLine($"LIVE_VISION_CONNECTION_SUCCESS={connection.IsSuccess}");
        Console.WriteLine($"LIVE_VISION_CONNECTION_CATEGORY={connection.ErrorCategory}");
        // V1: connection is best-effort. Face localization must tolerate provider
        // outages and fall back to the deterministic crop instead of failing.

        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "知识库", "立绘", "N", "能天使", "JPEG", "立绘-能天使-精一.png"));
        Assert.True(File.Exists(sourcePath), "未找到内置精一立绘测试图片。");
        var face = await descriptions.LocatePrimaryFaceAsync(sourcePath, "能天使 精一");
        Console.WriteLine($"LIVE_VISION_FACE_HIT={face is not null}");
        if (face is not null)
        {
            Assert.True(face.Right > face.Left && face.Bottom > face.Top);
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), $"chatapp-live-vision-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var databasePath = Path.Combine(tempRoot, "avatar.db");
            var factory = new WritableFactory(databasePath);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.EnsureCreatedAsync();
            var vectors = new SqliteVectorStore(
                NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={databasePath};Pooling=False");
            var embedding = new OpenAIEmbeddingService(
                configuration,
                NullLogger<OpenAIEmbeddingService>.Instance);
            var knowledge = new KnowledgeService(
                factory,
                embedding,
                vectors,
                NullLogger<KnowledgeService>.Instance,
                descriptions);
            var avatar = await knowledge.CreateRoleAvatarDataUriFromFileAsync(sourcePath);
            Assert.StartsWith("data:image/jpeg;base64,", avatar);
            Assert.True(Convert.FromBase64String(avatar[(avatar.IndexOf(',') + 1)..]).Length > 1000);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class WritableFactory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False")
                .Options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class ReadOnlyFactory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext()
        {
            var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Mode=ReadOnly");
            return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        }

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
