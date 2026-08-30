using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public class MemoryContextDedupTests
{
    [Fact]
    public async Task PrepareForReplyExcludesMessagesAlreadyInRecentWindow()
    {
        var path = Path.Combine(Path.GetTempPath(), $"chatapp-memory-dedup-{Guid.NewGuid():N}.db");
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.EnsureCreatedAsync();

            var settings = new AiSettings
            {
                EnableLongTermMemory = false,
                EnableKnowledgeBase = false,
                MemoryTopK = 5
            };
            var config = new FixedConfigurationService(settings);
            var vectors = new SqliteVectorStore(
                NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={path};Pooling=False");
            var embedding = new ZeroEmbeddingService();
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance, vectors);
            var runtime = new StoryRuntimeService(factory);
            var memory = new MemoryService(
                factory,
                embedding,
                vectors,
                history,
                config,
                NullLogger<MemoryService>.Instance);

            var role = await roles.CreateAsync(new Role { Name = "凯尔希" });
            var conversation = await history.CreateConversationAsync(role.Id, "去重测试");

            var firstTurn = await runtime.StartTurnAsync(conversation.Id);
            var firstUser = await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = role.Id,
                Author = MessageAuthor.User,
                Content = "第一条需要保留的旧上下文",
                DialogueTurnId = firstTurn.Id
            });
            var firstAssistant = await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = role.Id,
                Author = MessageAuthor.Assistant,
                Content = "旧回复也需要保留",
                DialogueTurnId = firstTurn.Id
            });
            await runtime.CompleteTurnAsync(firstTurn.Id);

            var secondTurn = await runtime.StartTurnAsync(conversation.Id);
            var secondUser = await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = role.Id,
                Author = MessageAuthor.User,
                Content = "最近窗口已经包含这条消息",
                DialogueTurnId = secondTurn.Id
            });
            var secondAssistant = await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = role.Id,
                Author = MessageAuthor.Assistant,
                Content = "最近窗口也已经包含这条回复",
                DialogueTurnId = secondTurn.Id
            });
            await runtime.CompleteTurnAsync(secondTurn.Id);

            var recentIds = new HashSet<int>
            {
                secondUser.Id,
                secondAssistant.Id
            };
            var prepared = await memory.PrepareForReplyAsync(
                conversation.Id, role.Id, "继续", recentIds);

            Assert.Contains("第一条需要保留的旧上下文", prepared.UnsummarizedContext);
            Assert.Contains("旧回复也需要保留", prepared.UnsummarizedContext);
            Assert.DoesNotContain("最近窗口已经包含这条消息", prepared.UnsummarizedContext);
            Assert.DoesNotContain("最近窗口也已经包含这条回复", prepared.UnsummarizedContext);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class ZeroEmbeddingService : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new[] { 0.5f, 0.5f });

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.5f, 0.5f }).ToArray());
    }

    private sealed class TestDbContextFactory(string path) : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options =
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False")
                .Options;

        public AppDbContext CreateDbContext() => new(_options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
