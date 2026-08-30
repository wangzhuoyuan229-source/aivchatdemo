using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

/// <summary>
/// Opt-in live memory pipeline test. It reads API settings from the configured
/// database but writes roles, messages, memories and vectors only to a temporary database.
/// </summary>
public sealed class LiveMemoryApiTests
{
    [Fact]
    public async Task ConfiguredProvidersSummarizeRecallAndApplyMemoryBeforeReply()
    {
        if (Environment.GetEnvironmentVariable("CHATAPP_RUN_LIVE_MEMORY_TEST") != "1") return;
        var settings = await LoadLiveSettingsAsync();
        Assert.False(string.IsNullOrWhiteSpace(settings.ResolveEmbeddingApiKey()), "本机设置未配置 Embedding API Key。");
        Assert.False(string.IsNullOrWhiteSpace(settings.EmbeddingModel), "本机设置未配置 Embedding 模型。");
        settings.EnableLongTermMemory = true;
        settings.EnableKnowledgeBase = false;
        settings.EnableContextSummarization = false;
        settings.MemoryBatchSize = 3;
        settings.MemoryTopK = 8;
        settings.ContextWindowSize = 2;
        settings.ChatTemperature = 0.2;

        var tempRoot = Path.Combine(Path.GetTempPath(), $"chatapp-live-memory-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(tempRoot, "memory.db");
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
            var embedding = new OpenAIEmbeddingService(
                configuration,
                NullLogger<OpenAIEmbeddingService>.Instance);
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var memory = new MemoryService(
                factory,
                embedding,
                vectors,
                history,
                configuration,
                NullLogger<MemoryService>.Instance);
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance, vectors);
            var knowledge = new KnowledgeService(
                factory,
                embedding,
                vectors,
                NullLogger<KnowledgeService>.Instance);
            var role = await roles.CreateAsync(new Role
            {
                Name = "凯尔希",
                UserPersona = "博士",
                Description = "负责医疗与行动安排",
                SpeakingStyle = "准确、简洁，直接回答已确认事项",
                PromptTemplateVersion = Role.CurrentPromptTemplateVersion
            });
            var conversation = await history.CreateConversationAsync(role.Id, "隔离记忆测试");
            var runtime = new StoryRuntimeService(factory);
            var scriptedTurns = new[]
            {
                (User: "我在医疗部把代号为蓝钟的异常报告交给你。", Assistant: "我确认蓝钟报告缺少校验页。"),
                (User: "我答应午饭前联系技术部补齐校验页。", Assistant: "蓝钟报告的待办已经确认。"),
                (User: "下午会议决定把巡逻路线改到东侧甲板。", Assistant: "今晚开始执行东侧甲板巡逻。")
            };
            foreach (var scripted in scriptedTurns)
            {
                var turn = await runtime.StartTurnAsync(conversation.Id);
                var user = await history.AddMessageAsync(new Message
                {
                    ConversationId = conversation.Id,
                    RoleId = role.Id,
                    Author = MessageAuthor.User,
                    Content = scripted.User,
                    DialogueTurnId = turn.Id
                });
                await runtime.AttachUserMessageAsync(turn.Id, user.Id);
                var snapshot = await runtime.ApplyTimeCueAsync(turn.Id, scripted.User);
                await history.AddMessageAsync(new Message
                {
                    ConversationId = conversation.Id,
                    RoleId = role.Id,
                    Author = MessageAuthor.Assistant,
                    Content = scripted.Assistant,
                    DialogueTurnId = turn.Id,
                    SpeakerNameSnapshot = role.Name,
                    NarrativeDayIndex = snapshot.DayIndex,
                    NarrativePeriod = snapshot.Period,
                    NarrativeMinuteOfDay = snapshot.MinuteOfDay,
                    SceneNameSnapshot = "私聊"
                });
                await runtime.CompleteTurnAsync(turn.Id);
            }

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
            const string question = "回顾我们已经确认的报告待办和巡逻安排，它们分别是什么？";

            var reply = await chat.SendAsync(conversation.Id, question);

            var entry = Assert.Single(await memory.ListAllAsync());
            Assert.InRange(entry.Content.Length, 1, 50);
            Assert.Contains("Day0", entry.Content);
            Assert.Contains("私聊", entry.Content);
            Assert.Contains("凯尔希", entry.Content);
            Assert.Equal(0, entry.StartTurnIndex);
            Assert.Equal(2, entry.EndTurnIndex);
            Assert.Equal(MemoryIndexStatus.Indexed, entry.IndexStatus);
            Assert.Contains("蓝钟", entry.Content);
            Assert.Contains("东侧甲板", entry.Content);
            Assert.Contains("蓝钟", reply.Content);
            Assert.Contains("东侧甲板", reply.Content);

            var prepared = await memory.PrepareForReplyAsync(conversation.Id, role.Id, question);
            Assert.NotEmpty(prepared.LongTermMemories);
            Assert.Contains(question, prepared.UnsummarizedContext);
            Assert.Contains(reply.Content, prepared.UnsummarizedContext);
            await using var verify = await factory.CreateDbContextAsync();
            Assert.Equal(4, await verify.DialogueTurns.CountAsync());
            Assert.Equal(4, (await verify.StorySessions.SingleAsync()).NextTurnIndex);
        }
        finally
        {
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
            var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Mode=ReadOnly");
            return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        }

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
