using System.Runtime.CompilerServices;
using System.Text.Json;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

public sealed class GroupParticipantTimeSnapshotTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task MembershipSnapshotsUseTheIndependentlyConfirmedTime(bool acceptTime, bool acceptScene)
    {
        var root = Path.Combine(Path.GetTempPath(), "chatapp-member-time-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "test.db");
            var factory = new DbFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Id = 1, Name = "凯尔希" },
                    new Role { Id = 2, Name = "阿米娅" }, new Role { Id = 3, Name = "华法琳" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var lifecycle = new SceneLifecycleService(factory);
            var runtime = new StoryRuntimeService(factory);
            var parent = await history.CreateConversationAsync(1);
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(parent.Id, 1,
                [(2, SceneParticipantSource.UserIntroduced)], 0, "会议室", SceneName: "预算会议"));
            var initialTurn = await runtime.StartTurnAsync(scene.Id);
            await runtime.ApplyTimeCueAsync(initialTurn.Id, "现在上午10:00。");
            await runtime.CompleteTurnAsync(initialTurn.Id);

            var config = new FixedConfig();
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={path};Pooling=False");
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var knowledge = new KnowledgeService(factory,
                new OpenAIEmbeddingService(config, NullLogger<OpenAIEmbeddingService>.Instance),
                vectors, NullLogger<KnowledgeService>.Instance);
            var chat = new ScriptedChat();
            var group = new GroupChatOrchestrator(config, history, roles, new NoMemory(), knowledge,
                new MembershipDirector(), lifecycle, NullLogger<GroupChatOrchestrator>.Instance,
                _ => (new Kernel(), chat), runtime);
            var timeConfirmations = 0;
            var sceneConfirmations = 0;

            var result = await group.SendAsync(scene.Id,
                "现在下午14:30，华法琳走进来，阿米娅离开，剩下的人到休息室继续。",
                confirmSceneOpenAsync: (_, _) =>
                {
                    sceneConfirmations++;
                    return Task.FromResult(acceptScene);
                },
                confirmTimeAdvanceAsync: (_, _) =>
                {
                    timeConfirmations++;
                    return Task.FromResult(acceptTime);
                });

            var expectedMinute = acceptTime ? 870 : 600;
            var expectedSceneName = acceptScene ? "交接讨论" : "预算会议";
            Assert.Equal(1, timeConfirmations);
            Assert.Equal(1, sceneConfirmations);
            Assert.Equal(2, result.Messages.Count);
            Assert.All(result.Messages, message =>
            {
                Assert.Equal(expectedMinute, message.NarrativeMinuteOfDay);
                Assert.Equal(expectedSceneName, message.SceneNameSnapshot);
            });
            Assert.All(chat.FinalInstructions, text =>
            {
                Assert.Contains(acceptTime ? "14:30" : "10:00", text);
                Assert.Contains(acceptScene ? "地点：休息室" : "地点：会议室", text);
                if (!acceptTime) Assert.Contains("时间变化已取消", text);
                if (!acceptScene) Assert.Contains("场景变化已取消", text);
            });

            await using var verify = await factory.CreateDbContextAsync();
            var participants = await verify.SceneSessionParticipants
                .Where(item => item.SceneSessionId == scene.SceneSessionId).ToListAsync();
            var leaving = participants.Single(item => item.RoleId == 2);
            if (acceptScene)
            {
                var entering = participants.Single(item => item.RoleId == 3);
                Assert.Equal(expectedMinute, entering.JoinedMinuteOfDay);
                Assert.Equal(acceptTime ? NarrativePeriod.PM : NarrativePeriod.AM, entering.JoinedPeriod);
                Assert.NotNull(leaving.LeftAt);
                Assert.Equal(expectedMinute, leaving.LeftMinuteOfDay);
                Assert.Equal(acceptTime ? NarrativePeriod.PM : NarrativePeriod.AM, leaving.LeftPeriod);
            }
            else
            {
                Assert.DoesNotContain(participants, item => item.RoleId == 3);
                Assert.Null(leaving.LeftAt);
                Assert.Null(leaving.LeftMinuteOfDay);
            }
            var user = await verify.Messages.SingleAsync(item => item.Author == MessageAuthor.User);
            var turn = await verify.DialogueTurns.SingleAsync(item => item.Id == user.DialogueTurnId);
            Assert.Equal(expectedMinute, user.NarrativeMinuteOfDay);
            Assert.Equal(expectedSceneName, user.SceneNameSnapshot);
            Assert.Equal(expectedSceneName, turn.SceneNameSnapshot);
            Assert.Equal(acceptScene ? "休息室" : "会议室", turn.LocationSnapshot);
            Assert.Equal(DialogueTurnStatus.Completed, turn.Status);
            Assert.Equal(acceptTime ? 2 : 1, await verify.NarrativeTimelineEvents.CountAsync());
            Assert.Equal(expectedMinute, (await runtime.GetForConversationAsync(scene.Id)).MinuteOfDay);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class MembershipDirector : ISceneDirectorService
    {
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation conversation, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(new SceneTurnPlan(SceneRoutingAction.ContinueAutoScene,
                SceneBoundaryKind.ContinuousChange, "休息室", "交接讨论",
                [new GroundedSceneRole(3, "华法琳", RoleReferenceEvidence.ExistingRole, [], false)],
                [2], [], [], "成员实际交接", "test"));
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class ScriptedChat : IChatCompletionService
    {
        public List<string> FinalInstructions { get; } = [];
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null, CancellationToken cancellationToken = default)
        {
            if (h[0].Content?.StartsWith("你是行为规则核验器", StringComparison.Ordinal) == true)
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant,
                    BehaviorVerdictFixture.Accept(h))]);
            if (h[0].Content?.StartsWith("你是封闭证据蕴含核验器", StringComparison.Ordinal) == true ||
                h[0].Content?.StartsWith("你是单项事实覆盖核验器", StringComparison.Ordinal) == true ||
                h[0].Content?.StartsWith("你是候选全文覆盖核验器", StringComparison.Ordinal) == true)
            {
                using var payload = JsonDocument.Parse(h.Last().Content!);
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant,
                    JsonSerializer.Serialize(new
                    {
                        items = payload.RootElement.GetProperty("items").EnumerateArray().Select(item => BehaviorVerdictFixture.ForItem(item, true, "测试候选符合审核要求。")).ToArray()
                    }))]);
            }
            if (h.Any(message => message.Content?.StartsWith("[事实蕴含复核]", StringComparison.Ordinal) == true))
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                    [new ChatMessageContent(AuthorRole.Assistant, SegmentLedgerFixture.NonFacts(h))]);
            if (h.Any(message => message.Role == AuthorRole.System &&
                message.Content?.Contains("[回复质量审查]", StringComparison.Ordinal) == true))
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                    [new ChatMessageContent(AuthorRole.Assistant, "{\"valid\":true,\"violations\":[],\"facts\":[]}")]);
            throw new InvalidOperationException("This scenario must not make any other utility model request.");
        }
        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Assert.Equal(AuthorRole.User, h.Last().Role);
            var instructions = Assert.Single(h, message => message.Role == AuthorRole.System);
            Assert.Same(h[0], instructions);
            FinalInstructions.Add(instructions.Content ?? "");
            await Task.Yield();
            // A later speaker must not produce a second time dialog even if its
            // scripted response repeats the time the user declined.
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, "（现在下午14:30。她继续核对手边的文件。）");
        }
    }

    private sealed class DbFactory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class FixedConfig : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AiSettings
        {
            ApiKey = "test-placeholder", ChatModel = "test-model",
            GroupChat = new GroupChatSettings { Mode = GroupChatMode.RoundRobin, MaxSpeakersPerTurn = 2 }
        });
        public Task SaveAsync(AiSettings s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class NoMemory : IMemoryService
    {
        public Task<MemoryReplyContext> PrepareForReplyAsync(int c, int r, string q, CancellationToken ct = default) =>
            Task.FromResult(new MemoryReplyContext([], ""));
        public Task RememberAsync(int r, int? c, string v, CancellationToken ct = default) => Task.CompletedTask;
        public Task ProcessConversationAsync(int c, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string q, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchHit>>([]);
        public Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MemoryEntry>>([]);
        public Task UpdateAsync(int i, string v, CancellationToken ct = default) => Task.CompletedTask;
        public Task ForgetAsync(int i, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
