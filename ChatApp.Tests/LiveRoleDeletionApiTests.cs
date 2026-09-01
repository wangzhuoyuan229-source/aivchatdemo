using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

/// <summary>
/// Opt-in real-API acceptance test for the role-deletion scene-lock bug.
/// Run with CHATAPP_RUN_LIVE_ROLE_DELETE_TEST=1 and
/// CHATAPP_LIVE_SETTINGS_DB pointing at an existing local settings database.
/// The test reads settings from that database but writes only to a temporary database.
/// </summary>
public sealed class LiveRoleDeletionApiTests
{
    [LiveFact("CHATAPP_RUN_LIVE_ROLE_DELETE_TEST")]
    public async Task DeletingRoleWithLiveActiveSceneThenRecreatingSameNameCanChat()
    {
        var settings = await LoadLiveSettingsAsync();
        settings.EnableKnowledgeBase = false;
        settings.EnableLongTermMemory = false;
        settings.ContextWindowSize = 20;

        var tempRoot = Path.Combine(Path.GetTempPath(), $"chatapp-live-role-delete-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(tempRoot, "role-delete.db");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var factory = new WritableFactory(databasePath);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.EnsureCreatedAsync();

            var configuration = new FixedConfigurationService(settings);
            var vectors = new SqliteVectorStore(
                NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={databasePath};Pooling=False");
            var embedding = new ZeroEmbeddingService();
            var history = new ChatHistoryService(
                factory,
                NullLogger<ChatHistoryService>.Instance,
                vectors);
            var runtime = new StoryRuntimeService(factory);
            var lifecycle = new SceneLifecycleService(factory, vectors, NullLogger<SceneLifecycleService>.Instance);
            var roles = new RoleService(
                factory,
                NullLogger<RoleService>.Instance,
                vectors,
                sceneLifecycle: lifecycle,
                storyRuntime: runtime);
            var memory = new MemoryService(
                factory,
                embedding,
                vectors,
                history,
                configuration,
                NullLogger<MemoryService>.Instance);
            var knowledge = new KnowledgeService(
                factory,
                embedding,
                vectors,
                NullLogger<KnowledgeService>.Instance);

            // Reproduce the reported failure shape: the old role owns an active auto scene.
            var oldRole = await roles.CreateAsync(new Role
            {
                Name = "凯尔希",
                UserPersona = "博士",
                Description = "罗德岛医疗项目负责人",
                SpeakingStyle = "准确、简洁、克制",
                PromptTemplateVersion = Role.CurrentPromptTemplateVersion
            });
            var oldParent = await history.CreateConversationAsync(oldRole.Id, "旧凯尔希私聊");
            var oldScene = await lifecycle.OpenAsync(new SceneOpenRequest(
                oldParent.Id,
                oldRole.Id,
                Array.Empty<(int RoleId, SceneParticipantSource Source)>(),
                0,
                "办公室",
                SceneName: "办公室会谈"));

            await using (var beforeDelete = await factory.CreateDbContextAsync())
            {
                var story = await beforeDelete.StorySessions.SingleAsync();
                Assert.Equal(oldScene.Id, story.ActiveSceneConversationId);
            }

            await roles.DeleteAsync(oldRole.Id);

            await using (var afterDelete = await factory.CreateDbContextAsync())
            {
                var story = await afterDelete.StorySessions.SingleAsync();
                Assert.Null(story.ActiveSceneConversationId);
                Assert.Null(story.ActiveSceneSessionId);
                var session = await afterDelete.SceneSessions.SingleAsync();
                Assert.Equal(SceneSessionStatus.Closed, session.Status);
                Assert.Empty(await afterDelete.Conversations.ToListAsync());
            }

            // Recreate the same character name and exercise the real chat pipeline.
            var recreated = await roles.CreateAsync(new Role
            {
                Name = "凯尔希",
                UserPersona = "博士",
                Description = "罗德岛医疗项目负责人",
                SpeakingStyle = "准确、简洁、克制",
                PromptTemplateVersion = Role.CurrentPromptTemplateVersion
            });
            var conversation = await history.CreateConversationAsync(recreated.Id, "新凯尔希私聊");
            using var services = new ServiceCollection()
                .AddSingleton<IStoryRuntimeService>(runtime)
                .BuildServiceProvider();
            var chat = new ChatOrchestrator(
                configuration,
                history,
                roles,
                memory,
                knowledge,
                services,
                NullLogger<ChatOrchestrator>.Instance);

            var greeting = await chat.GreetAsync(conversation.Id);
            Assert.False(string.IsNullOrWhiteSpace(greeting.Content), "真实 API 未返回问候语。");
            Assert.Equal(MessageAuthor.Assistant, greeting.Author);

            var snapshot = await runtime.GetForConversationAsync(conversation.Id);
            Assert.Equal("Day 0 · AM", snapshot.DisplayTime);

            var reply = await chat.SendAsync(
                conversation.Id,
                "你好，凯尔希。请用一句话确认你已经可以正常对话。");
            Assert.Equal(MessageAuthor.Assistant, reply.Author);
            Assert.False(string.IsNullOrWhiteSpace(reply.Content), "真实 API 未返回回复。");
            Assert.True(reply.Content.Length >= 5, "真实 API 回复过短。");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static async Task<AiSettings> LoadLiveSettingsAsync()
    {
        var settingsPath = Environment.GetEnvironmentVariable("CHATAPP_LIVE_SETTINGS_DB");
        Assert.True(!string.IsNullOrWhiteSpace(settingsPath) && File.Exists(settingsPath), "未提供只读设置库路径。");
        var configuration = new ConfigurationService(new ReadOnlyFactory(settingsPath));
        var settings = await configuration.LoadAsync();
        Assert.False(string.IsNullOrWhiteSpace(settings.ApiKey), "本机设置未配置聊天 API Key。");
        Assert.False(string.IsNullOrWhiteSpace(settings.ChatModel), "本机设置未配置聊天模型。");
        return settings;
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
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
            var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
            return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        }

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class ZeroEmbeddingService : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new[] { 0.5f, 0.5f });

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.5f, 0.5f }).ToArray());
    }
}
