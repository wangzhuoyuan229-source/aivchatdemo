using System.Text.Json;
using ChatApp.Core.Models;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure;
using ChatApp.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace ChatApp.Tests;

public class ModelProfileMigrationTests
{
    [Theory]
    [InlineData(1, AiSettings.LegacySiliconFlowEmbeddingModel)]
    [InlineData(2, AiSettings.PreviousDefaultEmbeddingModel)]
    public async Task LegacySiliconFlowRecommendationIsMigratedAndStaleVectorsAreInvalidated(
        int profileVersion, string embeddingModel)
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            await using (var db = new AppDbContext(options))
            {
                await db.Database.EnsureCreatedAsync();
                await db.Database.ExecuteSqlRawAsync(
                    """
                    CREATE TABLE IF NOT EXISTS "Vectors" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_Vectors" PRIMARY KEY,
                        "Scope" TEXT NOT NULL,
                        "Content" TEXT NOT NULL,
                        "Embedding" BLOB NOT NULL,
                        "Metadata" TEXT NOT NULL DEFAULT ''
                    );
                    INSERT INTO "Vectors" ("Id", "Scope", "Content", "Embedding", "Metadata")
                    VALUES ('doc1_chunk0', 'knowledge', '旧知识', zeroblob(8), '');
                    INSERT INTO "Vectors" ("Id", "Scope", "Content", "Embedding", "Metadata")
                    VALUES ('mem:1', 'memory:shared', '旧记忆', zeroblob(8), '');
                    """);
                db.MemoryEntries.Add(new MemoryEntry
                {
                    Id = 1,
                    RoleId = 1,
                    Content = "旧记忆",
                    ExternalId = "mem:1",
                    IndexStatus = MemoryIndexStatus.Indexed
                });
                var legacy = new AiSettings
                {
                    ModelProfileVersion = profileVersion,
                    UseUnifiedApi = true,
                    ApiBaseUrl = "https://api.siliconflow.cn/v1",
                    ApiKey = "test-key",
                    ChatModel = AiSettings.DefaultChatModel,
                    EmbeddingModel = embeddingModel,
                    VisionProviderPreset = VisionProviderPreset.SiliconFlow,
                    VisionProtocol = MultimodalApiProtocol.ChatCompletions,
                    VisionApiBaseUrl = "https://api.siliconflow.cn/v1",
                    VisionModel = profileVersion < 2
                        ? AiSettings.LegacySiliconFlowVisionModel
                        : AiSettings.DefaultVisionModel
                };
                var json = JsonSerializer.Serialize(legacy, JsonOpts);
                db.Settings.Add(new Setting { Key = "ai", Value = json });
                await db.SaveChangesAsync();
            }

            await using (var db = new AppDbContext(options))
            {
                await InfrastructureModule.MigrateRecommendedModelProfileAsync(db, CancellationToken.None);
            }

            await using (var db = new AppDbContext(options))
            {
                var savedRow = await db.Settings.FirstAsync(item => item.Key == "ai");
                var saved = JsonSerializer.Deserialize<AiSettings>(savedRow.Value, JsonOpts)!;

                Assert.Equal(AiSettings.CurrentModelProfileVersion, saved.ModelProfileVersion);
                Assert.Equal(AiSettings.DefaultEmbeddingModel, saved.EmbeddingModel);
                Assert.Equal(AiSettings.DefaultVisionModel, saved.VisionModel);
                Assert.Equal(VisionProviderPreset.SiliconFlow, saved.VisionProviderPreset);

                var vectors = await db.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*) FROM Vectors")
                    .ToListAsync();
                Assert.Equal(0, Assert.Single(vectors));

                var memory = await db.MemoryEntries.SingleAsync();
                Assert.Equal(MemoryIndexStatus.Pending, memory.IndexStatus);

                var stateRow = await db.Settings.SingleAsync(
                    item => item.Key == EmbeddingProfile.ReindexStateKey);
                var state = JsonSerializer.Deserialize<EmbeddingReindexState>(
                    stateRow.Value, JsonOpts)!;
                Assert.Equal(EmbeddingProfile.CreateFingerprint(saved), state.Profile);
                Assert.False(state.Completed);
                Assert.False(state.KnowledgeCompleted);
                Assert.False(state.MemoryCompleted);
            }

            // Version stamp makes the migration idempotent: a later startup must not
            // delete vectors produced by the new profile.
            await using (var db = new AppDbContext(options))
            {
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO "Vectors" ("Id", "Scope", "Content", "Embedding", "Metadata")
                    VALUES ('new-profile-chunk', 'knowledge', '新向量', zeroblob(8), '');
                    """);
                await InfrastructureModule.MigrateRecommendedModelProfileAsync(
                    db, CancellationToken.None);
            }
            await using (var db = new AppDbContext(options))
            {
                Assert.Equal(1, Assert.Single(await db.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*) FROM Vectors")
                    .ToListAsync()));
            }
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task CustomUnifiedModelsArePreservedWithoutVectorInvalidation()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            await using (var db = new AppDbContext(options))
            {
                await db.Database.EnsureCreatedAsync();
                await db.Database.ExecuteSqlRawAsync(
                    """
                    CREATE TABLE IF NOT EXISTS "Vectors" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_Vectors" PRIMARY KEY,
                        "Scope" TEXT NOT NULL,
                        "Content" TEXT NOT NULL,
                        "Embedding" BLOB NOT NULL,
                        "Metadata" TEXT NOT NULL DEFAULT ''
                    );
                    INSERT INTO "Vectors" ("Id", "Scope", "Content", "Embedding", "Metadata")
                    VALUES ('custom-chunk', 'knowledge', '自定义知识', zeroblob(8), '');
                    """);
                db.MemoryEntries.Add(new MemoryEntry
                {
                    Id = 1,
                    RoleId = 1,
                    Content = "自定义记忆",
                    ExternalId = "mem:custom",
                    IndexStatus = MemoryIndexStatus.Indexed
                });
                var custom = new AiSettings
                {
                    ModelProfileVersion = 2,
                    UseUnifiedApi = true,
                    ApiBaseUrl = "https://api.siliconflow.cn/v1",
                    ApiKey = "test-key",
                    ChatModel = AiSettings.DefaultChatModel,
                    EmbeddingModel = "custom-embedding",
                    VisionModel = "custom-vision"
                };
                var json = JsonSerializer.Serialize(custom, JsonOpts);
                db.Settings.Add(new Setting { Key = "ai", Value = json });
                await db.SaveChangesAsync();
            }

            await using (var db = new AppDbContext(options))
            {
                await InfrastructureModule.MigrateRecommendedModelProfileAsync(db, CancellationToken.None);
            }

            await using (var db = new AppDbContext(options))
            {
                var savedRow = await db.Settings.FirstAsync(item => item.Key == "ai");
                var saved = JsonSerializer.Deserialize<AiSettings>(savedRow.Value, JsonOpts)!;

                Assert.Equal(AiSettings.CurrentModelProfileVersion, saved.ModelProfileVersion);
                Assert.Equal("custom-embedding", saved.EmbeddingModel);
                Assert.Equal("custom-vision", saved.VisionModel);

                var vectors = await db.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*) FROM Vectors")
                    .ToListAsync();
                Assert.Equal(1, Assert.Single(vectors));

                var memory = await db.MemoryEntries.SingleAsync();
                Assert.Equal(MemoryIndexStatus.Indexed, memory.IndexStatus);
                Assert.False(await db.Settings.AnyAsync(
                    item => item.Key == EmbeddingProfile.ReindexStateKey));
            }
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Theory]
    [InlineData(1, AiSettings.LegacySiliconFlowEmbeddingModel)]
    [InlineData(2, AiSettings.PreviousDefaultEmbeddingModel)]
    public async Task FullInitializeMigratesLegacyLibraryWithoutLosingBindings(
        int profileVersion, string embeddingModel)
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            await using (var db = new AppDbContext(options))
            {
                await db.Database.EnsureCreatedAsync();
                await db.Database.ExecuteSqlRawAsync(
                    """
                    CREATE TABLE IF NOT EXISTS "Vectors" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_Vectors" PRIMARY KEY,
                        "Scope" TEXT NOT NULL,
                        "Content" TEXT NOT NULL,
                        "Embedding" BLOB NOT NULL,
                        "Metadata" TEXT NOT NULL DEFAULT ''
                    );
                    INSERT INTO "Vectors" ("Id", "Scope", "Content", "Embedding", "Metadata")
                    VALUES ('doc1_chunk0', 'knowledge', '旧知识', zeroblob(8), '');
                    """);
                var role = new Role
                {
                    Id = 1,
                    Name = "旧角色",
                    PromptTemplateVersion = 0
                };
                var group = new KnowledgeGroup { Id = 1, Name = "旧分组" };
                db.Roles.Add(role);
                db.KnowledgeGroups.Add(group);
                db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 1 });
                db.Conversations.Add(new Conversation
                {
                    Id = 1,
                    Type = ConversationType.Private,
                    RoleId = 1,
                    Title = "旧私聊"
                });
                db.Messages.Add(new Message
                {
                    Id = 1,
                    ConversationId = 1,
                    RoleId = 1,
                    Author = MessageAuthor.User,
                    Content = "旧消息"
                });
                db.MemoryEntries.Add(new MemoryEntry
                {
                    Id = 1,
                    RoleId = 1,
                    Content = "旧记忆",
                    ExternalId = "mem:1",
                    IndexStatus = MemoryIndexStatus.Indexed
                });
                var legacy = new AiSettings
                {
                    ModelProfileVersion = profileVersion,
                    UseUnifiedApi = true,
                    ApiBaseUrl = "https://api.siliconflow.cn/v1",
                    ApiKey = "test-key",
                    ChatModel = AiSettings.DefaultChatModel,
                    EmbeddingModel = embeddingModel,
                    VisionProviderPreset = VisionProviderPreset.SiliconFlow,
                    VisionProtocol = MultimodalApiProtocol.ChatCompletions,
                    VisionApiBaseUrl = "https://api.siliconflow.cn/v1",
                    VisionModel = profileVersion < 2
                        ? AiSettings.LegacySiliconFlowVisionModel
                        : AiSettings.DefaultVisionModel
                };
                var json = JsonSerializer.Serialize(legacy, JsonOpts);
                db.Settings.Add(new Setting { Key = "ai", Value = json });
                await db.SaveChangesAsync();
            }

            var services = new ServiceCollection()
                .AddDbContextFactory<AppDbContext>(builder => builder.UseSqlite($"Data Source={path};Pooling=False"))
                .BuildServiceProvider();
            await InfrastructureModule.InitializeAsync(services);

            await using (var db = new AppDbContext(options))
            {
                var savedRow = await db.Settings.FirstAsync(item => item.Key == "ai");
                var saved = JsonSerializer.Deserialize<AiSettings>(savedRow.Value, JsonOpts)!;
                Assert.Equal(AiSettings.DefaultEmbeddingModel, saved.EmbeddingModel);
                Assert.Equal(0, Assert.Single(await db.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*) FROM Vectors")
                    .ToListAsync()));

                var stateRow = await db.Settings.SingleAsync(
                    item => item.Key == EmbeddingProfile.ReindexStateKey);
                var state = JsonSerializer.Deserialize<EmbeddingReindexState>(
                    stateRow.Value, JsonOpts)!;
                Assert.False(state.Completed);
                Assert.Equal(EmbeddingProfile.CreateFingerprint(saved), state.Profile);

                var memory = await db.MemoryEntries.SingleAsync();
                Assert.Equal(MemoryIndexStatus.Pending, memory.IndexStatus);
                Assert.True(await db.RoleKnowledgeGroups.AnyAsync(
                    item => item.RoleId == 1 && item.KnowledgeGroupId == 1));
                Assert.Equal("旧私聊", (await db.Conversations.SingleAsync()).Title);
                Assert.Equal("旧消息", (await db.Messages.SingleAsync()).Content);
            }
        }
        finally
        {
            DeleteDatabase(path);
        }
    }


    [Fact]
    public async Task MissingOrCurrentProfileRowsAreNoOps()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            await using (var db = new AppDbContext(options))
            {
                await db.Database.EnsureCreatedAsync();
                await db.Database.ExecuteSqlRawAsync(
                    """
                    CREATE TABLE IF NOT EXISTS "Vectors" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_Vectors" PRIMARY KEY,
                        "Scope" TEXT NOT NULL,
                        "Content" TEXT NOT NULL,
                        "Embedding" BLOB NOT NULL,
                        "Metadata" TEXT NOT NULL DEFAULT ''
                    );
                    INSERT INTO "Vectors" ("Id", "Scope", "Content", "Embedding", "Metadata")
                    VALUES ('existing-chunk', 'knowledge', '现有知识', zeroblob(8), '');
                    """);
                var current = new AiSettings
                {
                    UseUnifiedApi = true,
                    ApiBaseUrl = "https://api.siliconflow.cn/v1",
                    ApiKey = "test-key",
                    ChatModel = AiSettings.DefaultChatModel,
                    EmbeddingModel = AiSettings.DefaultEmbeddingModel,
                    VisionModel = AiSettings.DefaultVisionModel
                };
                db.Settings.Add(new Setting
                {
                    Key = "ai",
                    Value = JsonSerializer.Serialize(current, JsonOpts)
                });
                await db.SaveChangesAsync();
            }

            // No AI row must not throw; current-version row must not invalidate vectors.
            await using (var empty = new AppDbContext(CreateOptions(path)))
            {
                await InfrastructureModule.MigrateRecommendedModelProfileAsync(
                    empty, CancellationToken.None);
            }
            await using (var db = new AppDbContext(options))
            {
                await InfrastructureModule.MigrateRecommendedModelProfileAsync(
                    db, CancellationToken.None);
                Assert.Equal(1, Assert.Single(await db.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*) FROM Vectors")
                    .ToListAsync()));
                Assert.False(await db.Settings.AnyAsync(
                    item => item.Key == EmbeddingProfile.ReindexStateKey));
            }
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static DbContextOptions<AppDbContext> CreateOptions(string path) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False")
            .Options;

    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"chatapp-profile-migration-{Guid.NewGuid():N}.db");

    private static void DeleteDatabase(string path)
    {
        foreach (var candidate in new[] { path, $"{path}-wal", $"{path}-shm" })
            if (File.Exists(candidate)) File.Delete(candidate);
    }
}
