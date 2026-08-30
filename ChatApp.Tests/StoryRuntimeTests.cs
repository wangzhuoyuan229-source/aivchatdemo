using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public sealed class StoryRuntimeTests
{
    [Fact]
    public async Task FirstStoryStartsAtDayZeroAmAndExplicitTimeOnlyMovesForward()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Id = 1, Name = "凯尔希" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateConversationAsync(1, "凯尔希私聊");
            var runtime = new StoryRuntimeService(factory);

            var initial = await runtime.GetForConversationAsync(conversation.Id);
            Assert.Equal(0, initial.DayIndex);
            Assert.Equal(NarrativePeriod.AM, initial.Period);
            Assert.Equal("Day 0 · AM", initial.DisplayTime);

            var turn = await runtime.StartTurnAsync(conversation.Id);
            var user = await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "第二天下午14:30继续会诊",
                DialogueTurnId = turn.Id
            });
            await runtime.AttachUserMessageAsync(turn.Id, user.Id);
            var advanced = await runtime.ApplyTimeCueAsync(turn.Id, user.Content);

            Assert.Equal(1, advanced.DayIndex);
            Assert.Equal(NarrativePeriod.PM, advanced.Period);
            Assert.Equal(14 * 60 + 30, advanced.MinuteOfDay);
            var unchanged = StoryRuntimeService.InferTime("回忆上午发生的事情", 1, NarrativePeriod.PM, 14 * 60 + 30);
            Assert.Null(unchanged);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task SceneTitleTracksNarrativeTimeAndPresentParticipants()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(
                    new Role { Id = 1, Name = "凯尔希" },
                    new Role { Id = 2, Name = "阿米娅" },
                    new Role { Id = 3, Name = "华法琳" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var lifecycle = new SceneLifecycleService(factory);
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                1,
                [(2, SceneParticipantSource.UserIntroduced)],
                0,
                "医疗部",
                SceneName: "医疗部会诊"));

            Assert.Equal("医疗部会诊｜Day 0 · AM｜凯尔希、阿米娅", scene.Title);
            await lifecycle.AddParticipantAsync(scene.Id, 3, SceneParticipantSource.AiIntroduced);
            var withGuest = await history.GetConversationAsync(scene.Id);
            Assert.Contains("凯尔希、阿米娅、华法琳", withGuest!.Title);

            var runtime = new StoryRuntimeService(factory);
            var turn = await runtime.StartTurnAsync(scene.Id);
            var user = await history.AddMessageAsync(new Message
            {
                ConversationId = scene.Id,
                RoleId = 0,
                Author = MessageAuthor.User,
                Content = "到了下午，继续检查",
                DialogueTurnId = turn.Id
            });
            await runtime.AttachUserMessageAsync(turn.Id, user.Id);
            await runtime.ApplyTimeCueAsync(turn.Id, user.Content);
            Assert.Contains("Day 0 · PM", (await history.GetConversationAsync(scene.Id))!.Title);

            await lifecycle.RemoveParticipantAsync(scene.Id, 3);
            var afterExit = await history.GetConversationAsync(scene.Id);
            Assert.DoesNotContain("华法琳", afterExit!.Title);
            await runtime.CompleteTurnAsync(turn.Id);
            await lifecycle.CloseAsync(scene.Id, "检查完成", "会诊结束");
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task ThreeCompleteTurnsCreateExactlyOneStructuredVisibleMemory()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Id = 1, Name = "凯尔希" }, new Role { Id = 2, Name = "陈" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateConversationAsync(1, "凯尔希私聊");
            var runtime = new StoryRuntimeService(factory);
            var memory = CreateMemory(factory, history, path);

            for (var index = 0; index < 3; index++)
            {
                var turn = await runtime.StartTurnAsync(conversation.Id);
                var user = await history.AddMessageAsync(new Message
                {
                    ConversationId = conversation.Id,
                    RoleId = 1,
                    Author = MessageAuthor.User,
                    Content = $"第{index + 1}轮继续会诊",
                    DialogueTurnId = turn.Id,
                    NarrativeDayIndex = 0,
                    NarrativePeriod = NarrativePeriod.AM,
                    SceneNameSnapshot = "私聊"
                });
                await runtime.AttachUserMessageAsync(turn.Id, user.Id);
                await history.AddMessageAsync(new Message
                {
                    ConversationId = conversation.Id,
                    RoleId = 1,
                    Author = MessageAuthor.Assistant,
                    Content = $"完成第{index + 1}项检查",
                    DialogueTurnId = turn.Id,
                    SpeakerNameSnapshot = "凯尔希",
                    NarrativeDayIndex = 0,
                    NarrativePeriod = NarrativePeriod.AM,
                    SceneNameSnapshot = "私聊"
                });
                await runtime.CompleteTurnAsync(turn.Id);
                if (index == 1)
                {
                    await memory.ProcessConversationAsync(conversation.Id);
                    Assert.Empty(await memory.ListAllAsync());
                }
            }

            await memory.ProcessConversationAsync(conversation.Id);
            var entry = Assert.Single(await memory.ListAllAsync());
            Assert.InRange(entry.Content.Length, 1, 50);
            Assert.Contains("Day0 AM", entry.Content);
            Assert.Contains("私聊", entry.Content);
            Assert.Contains("凯尔希", entry.Content);
            Assert.Equal(0, entry.StartTurnIndex);
            Assert.Equal(2, entry.EndTurnIndex);

            var visible = await memory.PrepareForReplyAsync(conversation.Id, 1, "检查结果");
            Assert.Single(visible.LongTermMemories);
            var hidden = await memory.PrepareForReplyAsync(conversation.Id, 2, "检查结果");
            Assert.Empty(hidden.LongTermMemories);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task GroupRepliesFromMultipleRolesStillCountAsOneDialogueTurn()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Id = 1, Name = "凯尔希" }, new Role { Id = 2, Name = "阿米娅" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateGroupConversationAsync("医疗群", [1, 2]);
            var runtime = new StoryRuntimeService(factory);
            var memory = CreateMemory(factory, history, path);

            for (var index = 0; index < 3; index++)
            {
                var turn = await runtime.StartTurnAsync(conversation.Id);
                var user = await history.AddMessageAsync(new Message
                {
                    ConversationId = conversation.Id,
                    Author = MessageAuthor.User,
                    Content = $"群聊问题 {index + 1}",
                    DialogueTurnId = turn.Id
                });
                await runtime.AttachUserMessageAsync(turn.Id, user.Id);
                foreach (var (roleId, roleName) in new[] { (1, "凯尔希"), (2, "阿米娅") })
                {
                    await history.AddMessageAsync(new Message
                    {
                        ConversationId = conversation.Id,
                        RoleId = roleId,
                        Author = MessageAuthor.Assistant,
                        Content = $"{roleName}回答第{index + 1}轮",
                        DialogueTurnId = turn.Id,
                        SpeakerNameSnapshot = roleName
                    });
                }
                await runtime.CompleteTurnAsync(turn.Id);
            }

            await memory.ProcessConversationAsync(conversation.Id);
            var entry = Assert.Single(await memory.ListAllAsync());
            Assert.Equal(0, entry.StartTurnIndex);
            Assert.Equal(2, entry.EndTurnIndex);
            Assert.Single((await memory.PrepareForReplyAsync(conversation.Id, 1, "群聊问题")).LongTermMemories);
            Assert.Single((await memory.PrepareForReplyAsync(conversation.Id, 2, "群聊问题")).LongTermMemories);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task RegeneratedTurnInvalidatesAndRebuildsItsThreeTurnMemory()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Id = 1, Name = "凯尔希" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateConversationAsync(1, "凯尔希私聊");
            var runtime = new StoryRuntimeService(factory);
            var memory = CreateMemory(factory, history, path);
            var turns = new List<DialogueTurn>();

            for (var index = 0; index < 3; index++)
            {
                var turn = await runtime.StartTurnAsync(conversation.Id);
                turns.Add(turn);
                await history.AddMessageAsync(new Message
                {
                    ConversationId = conversation.Id,
                    RoleId = 1,
                    Author = MessageAuthor.Assistant,
                    Content = $"原回答 {index + 1}",
                    DialogueTurnId = turn.Id,
                    SpeakerNameSnapshot = "凯尔希"
                });
                await runtime.CompleteTurnAsync(turn.Id);
            }
            await memory.ProcessConversationAsync(conversation.Id);
            Assert.Single(await memory.ListAllAsync());

            await memory.InvalidateFromTurnAsync(turns[^1].Id);
            Assert.Empty(await memory.ListAllAsync());
            await runtime.ReopenTurnAsync(turns[^1].Id);
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Author = MessageAuthor.Assistant,
                Content = "重生成后的回答",
                DialogueTurnId = turns[^1].Id,
                SpeakerNameSnapshot = "凯尔希"
            });
            await runtime.CompleteTurnAsync(turns[^1].Id);
            await memory.ProcessConversationAsync(conversation.Id);

            var rebuilt = Assert.Single(await memory.ListAllAsync());
            Assert.Equal(2, rebuilt.EndTurnIndex);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task StoryMigrationIsIdempotentAndLinksLegacyConversation()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Conversations.Add(new Conversation { RoleId = 1, Title = "旧会话" });
                await db.SaveChangesAsync();
                await InfrastructureModule.MigrateStoryRuntimeAsync(db, CancellationToken.None);
                await InfrastructureModule.MigrateStoryRuntimeAsync(db, CancellationToken.None);
            }
            await using var verify = await factory.CreateDbContextAsync();
            Assert.Single(await verify.StorySessions.ToListAsync());
            Assert.NotNull((await verify.Conversations.SingleAsync()).StorySessionId);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task StartupMigrationAbandonsInterruptedOpenTurn()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Id = 1, Name = "凯尔希" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateConversationAsync(1, "中断测试");
            var runtime = new StoryRuntimeService(factory);
            var interrupted = await runtime.StartTurnAsync(conversation.Id);

            await using (var startupDb = await factory.CreateDbContextAsync())
                await InfrastructureModule.MigrateStoryRuntimeAsync(startupDb, CancellationToken.None);

            await using var verify = await factory.CreateDbContextAsync();
            var recovered = await verify.DialogueTurns.SingleAsync(turn => turn.Id == interrupted.Id);
            Assert.Equal(DialogueTurnStatus.Abandoned, recovered.Status);
            Assert.NotNull(recovered.CompletedAt);

            var next = await runtime.StartTurnAsync(conversation.Id);
            Assert.Equal(interrupted.TurnIndex + 1, next.TurnIndex);
        }
        finally { Delete(path); }
    }

    private static MemoryService CreateMemory(Factory factory, IChatHistoryService history, string path) => new(
        factory,
        new FixedEmbedding(),
        new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False"),
        history,
        new FixedConfiguration(),
        NullLogger<MemoryService>.Instance);

    private static string NewPath() => Path.Combine(Path.GetTempPath(), $"chatapp-story-{Guid.NewGuid():N}.db");

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + "-shm")) File.Delete(path + "-shm");
        if (File.Exists(path + "-wal")) File.Delete(path + "-wal");
    }

    private sealed class Factory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FixedConfiguration : IConfigurationService
    {
        private readonly AiSettings _settings = new()
        {
            EnableLongTermMemory = true,
            MemoryTopK = 5,
            MemoryBatchSize = 3
        };

        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_settings);
        public Task SaveAsync(AiSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class FixedEmbedding : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new[] { 1f, 0f, 0f });

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> texts,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 1f, 0f, 0f }).ToList());
    }
}
