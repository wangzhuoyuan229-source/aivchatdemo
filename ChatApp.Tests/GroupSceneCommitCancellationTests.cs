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

public sealed class GroupSceneCommitCancellationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UserConfirmedClosureCommitsWithoutCallingTheClosingReplyModel(bool cancelAfterDecision)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var cts = new CancellationTokenSource();
        var director = new DepartureDirector(fixture.Guest, true, userClosure: true,
            afterUserDecision: cancelAfterDecision ? cts.Cancel : null);
        var chat = new ReplyModel("这段收尾不应生成。", () => throw new HttpRequestException("synthetic generation failure"));
        var events = new List<GroupChatEvent>();

        var result = await fixture.CreateGroup(director, chat).SendAsync(fixture.Scene.Id,
            "会议已经结束，阿米娅离开，博士与凯尔希回到办公室。",
            new InlineProgress<GroupChatEvent>(events.Add), cts.Token);

        Assert.Equal(cancelAfterDecision, cts.IsCancellationRequested);
        Assert.True(result.SceneClosed);
        Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
        Assert.Empty(result.Messages);
        Assert.Equal(0, chat.Generations);
        Assert.Equal(0, director.AssistantCalls);
        Assert.Empty(events.OfType<SpeakerStarted>());
        Assert.Single(events.OfType<TurnFinished>());
        Assert.Null(await fixture.History.GetConversationAsync(fixture.Scene.Id));
        Assert.Equal("办公室", (await fixture.History.GetConversationAsync(fixture.Parent.Id))!.SceneLocation);
        Assert.Null((await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id)).ActiveSceneConversationId);
        var messages = await fixture.History.GetMessagesAsync(fixture.Parent.Id);
        Assert.Single(messages, message => message.Author == MessageAuthor.User);
        Assert.DoesNotContain(messages, message => message.Author == MessageAuthor.Assistant);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Equal(DialogueTurnStatus.Completed, (await db.DialogueTurns.SingleAsync()).Status);
        Assert.Equal(SceneSessionStatus.Closed, (await db.SceneSessions.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelAfterSavedDepartureCommitsMembershipAndReusesTheReviewedPlan(bool lastGuest)
    {
        await using var fixture = await Fixture.CreateAsync();
        Role? third = null;
        if (!lastGuest)
        {
            third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
            await fixture.Lifecycle.AddParticipantAsync(fixture.Scene.Id, third.Id, SceneParticipantSource.UserIntroduced);
        }
        using var cts = new CancellationTokenSource();
        var director = new DepartureDirector(fixture.Guest, lastGuest);
        var chat = new ReplyModel("（她收好文件，转身走出了房间。）");
        var group = fixture.CreateGroup(director, chat);
        var progress = new InlineProgress<GroupChatEvent>(value =>
        {
            if (value is SpeakerFinished) cts.Cancel();
        });
        GroupChatTurnResult? result = null;
        if (lastGuest)
            result = await group.SendAsync(fixture.Scene.Id, "请说说接下来的安排。", progress, cts.Token);
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                group.SendAsync(fixture.Scene.Id, "请说说接下来的安排。", progress, cts.Token));

        Assert.True(cts.IsCancellationRequested);
        Assert.Equal(1, director.AssistantCalls);
        Assert.Equal(1, chat.Generations);
        if (lastGuest)
        {
            Assert.True(result!.SceneClosed);
            Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
            Assert.Null(await fixture.History.GetConversationAsync(fixture.Scene.Id));
            Assert.Null((await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id)).ActiveSceneConversationId);
            Assert.Contains(await fixture.History.GetMessagesAsync(fixture.Parent.Id), m =>
                m.Author == MessageAuthor.Assistant && m.RoleId == fixture.Guest.Id);
            await using var db = fixture.Factory.CreateDbContext();
            Assert.Equal(DialogueTurnStatus.Completed, (await db.DialogueTurns.SingleAsync()).Status);
        }
        else
        {
            Assert.Equal(new[] { fixture.Main.Id, third!.Id },
                (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Select(m => m.RoleId).Order());
            Assert.Contains(await fixture.History.GetMessagesAsync(fixture.Scene.Id), m =>
                m.Author == MessageAuthor.Assistant && m.RoleId == fixture.Guest.Id);
        }
    }

    [Fact]
    public async Task ConfirmedTimeAndLastDepartureSurviveStopAtSpeakerFinished()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var cts = new CancellationTokenSource();
        var director = new DepartureDirector(fixture.Guest, true);
        var group = fixture.CreateGroup(director,
            new ReplyModel("（时间来到下午，她收好文件，转身走出了房间。）"));
        var result = await group.SendAsync(fixture.Scene.Id, "请说说接下来的安排。",
            new InlineProgress<GroupChatEvent>(value =>
            {
                if (value is SpeakerFinished) cts.Cancel();
            }), cts.Token, confirmTimeAdvanceAsync: (_, _) => Task.FromResult(true));

        Assert.True(result.SceneClosed);
        Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
        Assert.Equal(1, director.AssistantCalls);
        var clock = await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id);
        Assert.Equal(NarrativePeriod.PM, clock.Period);
        Assert.Null(clock.ActiveSceneConversationId);
        Assert.Equal(NarrativePeriod.PM, Assert.Single(result.Messages).NarrativePeriod);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Equal(NarrativePeriod.PM, (await db.SceneSessions.SingleAsync()).EndPeriod);
        Assert.Equal(DialogueTurnStatus.Completed, (await db.DialogueTurns.SingleAsync()).Status);
    }

    [Fact]
    public async Task CancelDuringGenerationDoesNotSaveReplyOrCommitDeparture()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var cts = new CancellationTokenSource();
        var director = new DepartureDirector(fixture.Guest, true);
        var group = fixture.CreateGroup(director, new ReplyModel("（她走出了房间。）", cts.Cancel));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            group.SendAsync(fixture.Scene.Id, "请说说接下来的安排。", ct: cts.Token));
        Assert.Equal(0, director.AssistantCalls);
        Assert.Equal(2, (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Count);
        Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Scene.Id), m => m.Author == MessageAuthor.Assistant);
    }

    [Fact]
    public async Task CancelDuringTimeConfirmationHappensBeforeSavingReplyOrDeparture()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var cts = new CancellationTokenSource();
        var group = fixture.CreateGroup(new DepartureDirector(fixture.Guest, true),
            new ReplyModel("（时间来到下午，她收好文件，转身走出了房间。）"));
        var confirmations = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => group.SendAsync(fixture.Scene.Id,
            "请说说接下来的安排。", ct: cts.Token, confirmTimeAdvanceAsync: async (_, _) =>
            {
                confirmations++;
                Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Scene.Id), m => m.Author == MessageAuthor.Assistant);
                cts.Cancel();
                return true;
            }));
        Assert.Equal(1, confirmations);
        Assert.Equal(2, (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Count);
        Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Scene.Id), m => m.Author == MessageAuthor.Assistant);
    }

    private sealed class DepartureDirector(Role guest, bool lastGuest, bool userClosure = false,
        Action? afterUserDecision = null) : ISceneDirectorService
    {
        public int AssistantCalls { get; private set; }
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation conversation, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default)
        {
            if (author == SceneDecisionAuthor.Assistant) AssistantCalls++;
            ct.ThrowIfCancellationRequested();
            var assistant = author == SceneDecisionAuthor.Assistant;
            if (!assistant && userClosure)
            {
                afterUserDecision?.Invoke();
                return Task.FromResult(new SceneTurnPlan(SceneRoutingAction.CloseAutoScene,
                    SceneBoundaryKind.HardCut, "办公室", "办公室交谈", [], [guest.Id], [], [], "用户明确完成离场", "test"));
            }
            return Task.FromResult(new SceneTurnPlan(
                assistant && lastGuest ? SceneRoutingAction.CloseAutoScene : SceneRoutingAction.ContinueAutoScene,
                SceneBoundaryKind.None, conversation.SceneLocation, conversation.SceneName, [],
                assistant ? [guest.Id] : [],
                [new GroundedSceneRole(guest.Id, guest.Name, RoleReferenceEvidence.ExistingRole, [], false)], [], "离场测试", "test"));
        }
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t, SceneDecisionAuthor a = SceneDecisionAuthor.User, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ReplyModel(string reply, Action? duringGeneration = null) : IChatCompletionService
    {
        public int Generations { get; private set; }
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
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant,
                h.Any(m => m.Content?.StartsWith("[事实蕴含复核]", StringComparison.Ordinal) == true)
                    ? SegmentLedgerFixture.NonFacts(h)
                    : "{\"facts\":[],\"violations\":[],\"valid\":true}")]);
        }
        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Generations++;
            await Task.Yield();
            duringGeneration?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, reply);
        }
    }
    private sealed class ZeroEmbedding : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) => Task.FromResult(new[] { 0f, 0f });
        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0f, 0f }).ToArray());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required string Root { get; init; }
        public required DbFactory Factory { get; init; }
        public required RoleService Roles { get; init; }
        public required ChatHistoryService History { get; init; }
        public required KnowledgeService Knowledge { get; init; }
        public required SceneLifecycleService Lifecycle { get; init; }
        public required StoryRuntimeService Runtime { get; init; }
        public required FixedConfig Config { get; init; }
        public required Role Main { get; init; }
        public required Role Guest { get; init; }
        public required Conversation Parent { get; init; }
        public required Conversation Scene { get; init; }

        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "chatapp-group-events-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var path = Path.Combine(root, "test.db");
            var factory = new DbFactory(path);
            await using (var db = await factory.CreateDbContextAsync()) await db.Database.EnsureCreatedAsync();
            var config = new FixedConfig();
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance, vectors);
            var guest = await roles.CreateAsync(new Role { Name = "阿米娅" });
            var main = await roles.CreateAsync(new Role { Name = "凯尔希" });
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(main.Id);
            var lifecycle = new SceneLifecycleService(factory, vectors);
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(parent.Id, main.Id,
                [(guest.Id, SceneParticipantSource.UserIntroduced)], 0, "会议室", SceneName: "预算会议"));
            var knowledge = new KnowledgeService(factory,
                new ZeroEmbedding(),
                vectors, NullLogger<KnowledgeService>.Instance);
            return new Fixture { Root = root, Factory = factory, Roles = roles, Main = main, Guest = guest,
                History = history, Parent = parent, Scene = scene, Lifecycle = lifecycle, Knowledge = knowledge,
                Runtime = new StoryRuntimeService(factory), Config = config };
        }

        public GroupChatOrchestrator CreateGroup(ISceneDirectorService director, IChatCompletionService chat,
            IMemoryService? memory = null) =>
            new(Config, History, Roles, memory ?? new NoMemory(), Knowledge, director, Lifecycle,
                NullLogger<GroupChatOrchestrator>.Instance, _ => (new Kernel(), chat), Runtime);



        public ValueTask DisposeAsync()
        {
            Directory.Delete(Root, true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class DbFactory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(CreateDbContext());
    }
    private sealed class FixedConfig : IConfigurationService
    {
        public bool EnableKnowledge { get; set; }
        public bool EnableMemory { get; set; }
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AiSettings
        {
            ApiKey = "test-placeholder", ChatModel = "test-model", EnableKnowledgeBase = EnableKnowledge,
            EnableLongTermMemory = EnableMemory,
            GroupChat = new GroupChatSettings { Mode = GroupChatMode.RoundRobin, MaxSpeakersPerTurn = 2 }
        });
        public Task SaveAsync(AiSettings s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }
    private sealed class NoMemory(Action? onRemember = null) : IMemoryService
    {
        public Task<MemoryReplyContext> PrepareForReplyAsync(int c, int r, string q, CancellationToken ct = default) =>
            Task.FromResult(new MemoryReplyContext([], ""));
        public Task RememberAsync(int r, int? c, string v, CancellationToken ct = default)
        {
            onRemember?.Invoke();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        public Task ProcessConversationAsync(int c, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VectorSearchHit>>([]);
        public Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryEntry>>([]);
        public Task UpdateAsync(int i, string v, CancellationToken ct = default) => Task.CompletedTask;
        public Task ForgetAsync(int i, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
