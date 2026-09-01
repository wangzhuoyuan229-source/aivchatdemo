using System.Text.Json;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public class EmbeddingIndexMaintenanceServiceTests
{
    [Fact]
    public async Task RebuildPendingAsyncRebuildsKnowledgeAndMemoryAndCompletesState()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            var settings = ConfiguredSettings();
            var profile = EmbeddingProfile.CreateFingerprint(settings);
            await SeedAsync(options, profile);

            var factory = new TestDbContextFactory(options);
            var embeddings = new CountingEmbeddingService();
            var vectors = new RecordingVectorStore();
            var service = new EmbeddingIndexMaintenanceService(
                factory,
                new FixedConfigurationService(settings),
                embeddings,
                vectors,
                NullLogger<EmbeddingIndexMaintenanceService>.Instance);

            await service.RebuildPendingAsync();
            await service.RebuildPendingAsync();

            Assert.Equal(2, embeddings.BatchCalls);
            Assert.Equal(2, vectors.Batches.Count);

            var knowledgeBatch = vectors.Batches[0];
            Assert.Equal(3, knowledgeBatch.Count);
            Assert.Contains(knowledgeBatch, item => item.Scope == "knowledge" && item.Id == "doc1_chunk0");
            Assert.Contains(knowledgeBatch, item => item.Scope == "knowledge" && item.Id == "doc1_chunk1");
            Assert.Contains(knowledgeBatch, item => item.Scope == "knowledge-image" && item.Id == "image_doc2");

            var memoryBatch = vectors.Batches[1];
            Assert.Single(memoryBatch);
            Assert.Equal("memory:shared", memoryBatch[0].Scope);
            Assert.Equal("mem:1", memoryBatch[0].Id);
            Assert.Equal("7", memoryBatch[0].Metadata["sourceRoleId"]);

            await using (var db = new AppDbContext(options))
            {
                Assert.Equal(MemoryIndexStatus.Indexed,
                    (await db.MemoryEntries.SingleAsync(item => item.Id == 1)).IndexStatus);

                var state = await ReadStateAsync(db);
                Assert.True(state.Completed);
                Assert.True(state.KnowledgeCompleted);
                Assert.True(state.MemoryCompleted);
                Assert.Equal(profile, state.Profile);
            }
        }
        finally
        {
            DeleteDatabase(path);
        }
    }


    [Fact]
    public async Task ProgressChangedPublishesKnowledgeAndMemoryTotals()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            var settings = ConfiguredSettings();
            await SeedAsync(options, EmbeddingProfile.CreateFingerprint(settings));

            var service = new EmbeddingIndexMaintenanceService(
                new TestDbContextFactory(options),
                new FixedConfigurationService(settings),
                new CountingEmbeddingService(),
                new RecordingVectorStore(),
                NullLogger<EmbeddingIndexMaintenanceService>.Instance);
            var snapshots = new List<EmbeddingIndexProgress>();
            service.ProgressChanged += (_, snapshot) => snapshots.Add(snapshot);

            await service.RebuildPendingAsync();

            Assert.NotEmpty(snapshots);
            Assert.Contains(snapshots, item => item.KnowledgeTotal == 3 && item.KnowledgeCompleted);
            Assert.Contains(snapshots, item => item.MemoryTotal == 1 && item.MemoryCompleted);
            Assert.True(snapshots[^1].Completed);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task RebuildPendingAsyncWaitsUntilEmbeddingProviderIsConfigured()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            var settings = ConfiguredSettings();
            settings.EmbeddingModel = string.Empty;
            await SeedAsync(options, EmbeddingProfile.CreateFingerprint(settings));

            var embeddings = new CountingEmbeddingService();
            var vectors = new RecordingVectorStore();
            var service = new EmbeddingIndexMaintenanceService(
                new TestDbContextFactory(options),
                new FixedConfigurationService(settings),
                embeddings,
                vectors,
                NullLogger<EmbeddingIndexMaintenanceService>.Instance);

            await service.RebuildPendingAsync();

            Assert.Equal(0, embeddings.BatchCalls);
            Assert.Empty(vectors.Batches);
            await using var db = new AppDbContext(options);
            var state = await ReadStateAsync(db);
            Assert.False(state.Completed);
            Assert.False(state.KnowledgeCompleted);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task RebuildPendingAsyncIsResumableAfterEmbeddingFailure()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            var settings = ConfiguredSettings();
            await SeedAsync(options, EmbeddingProfile.CreateFingerprint(settings));

            var failing = new FailingThenFixedEmbeddingService();
            var vectors = new RecordingVectorStore();
            var service = new EmbeddingIndexMaintenanceService(
                new TestDbContextFactory(options),
                new FixedConfigurationService(settings),
                failing,
                vectors,
                NullLogger<EmbeddingIndexMaintenanceService>.Instance);

            await service.RebuildPendingAsync();
            Assert.Equal(1, failing.CallsBeforeFix);
            Assert.Empty(vectors.Batches);

            await service.RebuildPendingAsync();
            Assert.Equal(3, failing.CallsBeforeFix);
            Assert.Equal(2, vectors.Batches.Count);

            await using var db = new AppDbContext(options);
            Assert.True((await ReadStateAsync(db)).Completed);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task MarkPendingAsyncCannotBeOverwrittenByAnOlderRunningRebuild()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            var original = ConfiguredSettings();
            await SeedAsync(options, EmbeddingProfile.CreateFingerprint(original));

            var configuration = new MutableConfigurationService(original);
            var embedding = new BlockingEmbeddingService();
            var service = new EmbeddingIndexMaintenanceService(
                new TestDbContextFactory(options),
                configuration,
                embedding,
                new RecordingVectorStore(),
                NullLogger<EmbeddingIndexMaintenanceService>.Instance);

            var rebuild = service.RebuildPendingAsync();
            await embedding.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var replacement = ConfiguredSettings();
            replacement.EmbeddingModel = "replacement-embedding-model";
            configuration.Settings = replacement;
            var replacementProfile = EmbeddingProfile.CreateFingerprint(replacement);
            var markPending = service.MarkPendingAsync(replacementProfile);

            embedding.Release.TrySetResult();
            await Task.WhenAll(rebuild, markPending);

            var state = await service.GetStateAsync();
            Assert.NotNull(state);
            Assert.Equal(replacementProfile, state.Profile);
            Assert.False(state.Completed);
            Assert.Equal(0, state.KnowledgeCursor);
            Assert.Equal(0, state.MemoryCursor);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task ProgressCountsRowsAtOrBeforeCursorInsteadOfTreatingPrimaryKeyAsCount()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            var settings = ConfiguredSettings();
            await using (var db = new AppDbContext(options))
            {
                await db.Database.EnsureCreatedAsync();
                db.KnowledgeDocuments.Add(new KnowledgeDocument { Id = 1, Title = "稀疏知识", ChunkCount = 3 });
                db.KnowledgeChunks.AddRange(
                    new KnowledgeChunk { Id = 10, DocumentId = 1, Content = "一", ExternalId = "sparse-10" },
                    new KnowledgeChunk { Id = 20, DocumentId = 1, Content = "二", ExternalId = "sparse-20" },
                    new KnowledgeChunk { Id = 30, DocumentId = 1, Content = "三", ExternalId = "sparse-30" });
                db.MemoryEntries.AddRange(
                    new MemoryEntry { Id = 10, RoleId = 1, Content = "甲", ExternalId = "memory-10" },
                    new MemoryEntry { Id = 30, RoleId = 1, Content = "乙", ExternalId = "memory-30" });
                db.Settings.Add(new Setting
                {
                    Key = EmbeddingProfile.ReindexStateKey,
                    Value = JsonSerializer.Serialize(new EmbeddingReindexState
                    {
                        Profile = EmbeddingProfile.CreateFingerprint(settings),
                        KnowledgeCursor = 20,
                        MemoryCursor = 10
                    }, JsonOpts)
                });
                await db.SaveChangesAsync();
            }

            var service = new EmbeddingIndexMaintenanceService(
                new TestDbContextFactory(options),
                new FixedConfigurationService(settings),
                new CountingEmbeddingService(),
                new RecordingVectorStore(),
                NullLogger<EmbeddingIndexMaintenanceService>.Instance);

            var progress = await service.GetProgressAsync();

            Assert.NotNull(progress);
            Assert.Equal(2, progress.KnowledgeDone);
            Assert.Equal(3, progress.KnowledgeTotal);
            Assert.Equal(1, progress.MemoryDone);
            Assert.Equal(2, progress.MemoryTotal);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    private static AiSettings ConfiguredSettings() => new()
    {
        UseUnifiedApi = true,
        ApiBaseUrl = "https://api.siliconflow.cn/v1",
        ApiKey = "test-key",
        ChatModel = AiSettings.DefaultChatModel,
        EmbeddingModel = AiSettings.DefaultEmbeddingModel,
        VisionModel = AiSettings.DefaultVisionModel
    };

    private static async Task SeedAsync(DbContextOptions<AppDbContext> options, string profile)
    {
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var textDocument = new KnowledgeDocument { Id = 1, Title = "文本", ChunkCount = 2 };
        var imageDocument = new KnowledgeDocument
        {
            Id = 2,
            Title = "图片",
            ChunkCount = 1,
            Kind = KnowledgeItemKind.Image
        };
        db.KnowledgeDocuments.AddRange(textDocument, imageDocument);
        db.KnowledgeChunks.AddRange(
            new KnowledgeChunk { Id = 1, DocumentId = 1, ChunkIndex = 0, Content = "知识一", ExternalId = "doc1_chunk0" },
            new KnowledgeChunk { Id = 2, DocumentId = 1, ChunkIndex = 1, Content = "知识二", ExternalId = "doc1_chunk1" },
            new KnowledgeChunk { Id = 3, DocumentId = 2, ChunkIndex = 0, Content = "图片描述", ExternalId = "image_doc2" });
        db.MemoryEntries.Add(new MemoryEntry
        {
            Id = 1,
            RoleId = 7,
            Content = "记忆内容",
            ExternalId = "mem:1",
            IndexStatus = MemoryIndexStatus.Pending
        });
        db.Settings.Add(new Setting
        {
            Key = EmbeddingProfile.ReindexStateKey,
            Value = JsonSerializer.Serialize(new EmbeddingReindexState
            {
                Profile = profile,
                KnowledgeCompleted = false,
                MemoryCompleted = false
            }, JsonOpts)
        });
        await db.SaveChangesAsync();
    }

    private static async Task<EmbeddingReindexState> ReadStateAsync(AppDbContext db)
    {
        var row = await db.Settings.SingleAsync(
            item => item.Key == EmbeddingProfile.ReindexStateKey);
        return JsonSerializer.Deserialize<EmbeddingReindexState>(row.Value, JsonOpts)!;
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static DbContextOptions<AppDbContext> CreateOptions(string path) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False")
            .Options;

    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"chatapp-reindex-{Guid.NewGuid():N}.db");

    private static void DeleteDatabase(string path)
    {
        foreach (var candidate in new[] { path, $"{path}-wal", $"{path}-shm" })
            if (File.Exists(candidate)) File.Delete(candidate);
    }

    private sealed class TestDbContextFactory(DbContextOptions<AppDbContext> options)
        : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class MutableConfigurationService(AiSettings settings) : IConfigurationService
    {
        public AiSettings Settings { get; set; } = settings;
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Settings);
        public Task SaveAsync(AiSettings value, CancellationToken ct = default)
        {
            Settings = value;
            return Task.CompletedTask;
        }
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class CountingEmbeddingService : IEmbeddingService
    {
        public int BatchCalls { get; private set; }

        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(Vector());

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> texts,
            CancellationToken ct = default)
        {
            BatchCalls++;
            return Task.FromResult<IReadOnlyList<float[]>>(
                texts.Select(_ => Vector()).ToList());
        }

        private static float[] Vector() => new[] { 1f, 0f };
    }

    private sealed class FailingThenFixedEmbeddingService : IEmbeddingService
    {
        public int CallsBeforeFix { get; private set; }

        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new[] { 1f, 0f });

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> texts,
            CancellationToken ct = default)
        {
            CallsBeforeFix++;
            if (CallsBeforeFix == 1)
                throw new InvalidOperationException("simulated provider failure");
            return Task.FromResult<IReadOnlyList<float[]>>(
                texts.Select(_ => new[] { 1f, 0f }).ToList());
        }
    }

    private sealed class BlockingEmbeddingService : IEmbeddingService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new[] { 1f, 0f });

        public async Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> texts,
            CancellationToken ct = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return texts.Select(_ => new[] { 1f, 0f }).ToList();
        }
    }

    private sealed class RecordingVectorStore : IVectorStore
    {
        public List<List<VectorRecord>> Batches { get; } = new();

        public Task UpsertAsync(VectorRecord record, CancellationToken ct = default)
        {
            Batches.Add(new List<VectorRecord> { record });
            return Task.CompletedTask;
        }

        public Task UpsertBatchAsync(IEnumerable<VectorRecord> records, CancellationToken ct = default)
        {
            Batches.Add(records.ToList());
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
            float[] queryVector,
            string scope,
            int topK,
            double minScore = 0,
            IReadOnlySet<string>? allowedIds = null,
            string? requiredProfile = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchHit>>(Array.Empty<VectorSearchHit>());

        public Task DeleteAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteByScopeAsync(string scope, CancellationToken ct = default) => Task.CompletedTask;
    }
}
