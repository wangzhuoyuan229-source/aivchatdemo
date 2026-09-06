using System.Runtime.CompilerServices;
using System.Reflection;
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
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

[Collection("Suggested reply model runtime")]
public sealed class GroupSceneEventIntegrationTests
{
    [Fact]
    public async Task AGuestWhoAlreadyLeftDoesNotSpeakAgainDuringSceneClosure()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("她收好文件，和博士继续核对。 ");
        var group = fixture.CreateGroup(new ScriptedDirector(leavingRoleId: fixture.Guest.Id,
            closingLocation: "办公室"), chat);

        var result = await group.SendAsync(fixture.Scene.Id,
            "会议正式结束，阿米娅离开，博士与凯尔希回到办公室。",
            mentionedRoleIds: [fixture.Main.Id, fixture.Guest.Id]);

        Assert.True(result.SceneClosed);
        Assert.Single(chat.SystemPrompts);
        Assert.DoesNotContain("当前在场角色：阿米娅", chat.SystemPrompts[0]);
        Assert.Contains("地点：办公室", chat.SystemPrompts[0]);
        Assert.DoesNotContain("地点：会议室", chat.SystemPrompts[0]);
        Assert.Equal("办公室", (await fixture.History.GetConversationAsync(fixture.Parent.Id))!.SceneLocation);
        var replies = (await fixture.History.GetMessagesAsync(fixture.Parent.Id))
            .Where(message => message.Author == MessageAuthor.Assistant).ToList();
        Assert.Single(replies);
        Assert.Equal(fixture.Main.Id, replies[0].RoleId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task AssistantSceneClosureRequiresConfirmationAndClosesTheRealScene(bool? accept)
    {
        await using var fixture = await Fixture.CreateAsync();
        var confirmations = 0;
        var group = fixture.CreateGroup(new ScriptedDirector(closingLocation: "办公室"),
            new ScriptedChat("会议正式结束，阿米娅收好文件离开了。凯尔希与博士回到办公室。[[scene-change]]"));

        var result = await group.SendAsync(fixture.Scene.Id, "继续完成眼前的事务。",
            confirmSceneOpenAsync: accept.HasValue ? (proposal, _) =>
            {
                confirmations++;
                Assert.Contains("结束", proposal.Title);
                Assert.Equal("办公室", proposal.Location);
                return Task.FromResult(accept.Value);
            } : null);

        Assert.Equal(accept.HasValue ? 1 : 0, confirmations);
        Assert.Equal(accept == true, result.SceneClosed);
        Assert.Equal(accept == true ? fixture.Parent.Id : null, result.NavigateToConversationId);
        Assert.Equal(accept != true, await fixture.History.GetConversationAsync(fixture.Scene.Id) is not null);
        if (accept == true)
            Assert.Equal("办公室", (await fixture.History.GetConversationAsync(fixture.Parent.Id))!.SceneLocation);
        else
            Assert.Equal("会议室", (await fixture.History.GetConversationAsync(fixture.Scene.Id))!.SceneLocation);
        var clock = await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id);
        Assert.Equal(accept == true ? null : fixture.Scene.Id, clock.ActiveSceneConversationId);
        Assert.NotNull(await fixture.Roles.GetAsync(fixture.Main.Id));
        Assert.NotNull(await fixture.Roles.GetAsync(fixture.Guest.Id));
        var messages = await fixture.History.GetMessagesAsync(accept == true ? fixture.Parent.Id : fixture.Scene.Id);
        Assert.Contains(messages, message => message.Content.Contains("会议正式结束"));
        Assert.DoesNotContain(messages, message => message.Content.Contains("[[scene-change"));
    }

    [Fact]
    public async Task RejectingUserTransitionDoesNotReproposeItFromAssistantTextInTheSameTurn()
    {
        await using var fixture = await Fixture.CreateAsync();
        var confirmations = 0;
        var director = new ScriptedDirector(proposeLocation: true);
        var chat = new ScriptedChat("两人走进休息室，在桌边坐下。[[scene-change]]");
        var group = fixture.CreateGroup(director, chat);

        await group.SendAsync(fixture.Scene.Id, "去休息室继续。",
            confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(false);
            });

        Assert.Equal(1, confirmations);
        Assert.Equal(0, director.AssistantCalls);
        Assert.Equal("会议室", (await fixture.History.GetConversationAsync(fixture.Scene.Id))!.SceneLocation);
        Assert.All(chat.FinalInstructions, message =>
        {
            Assert.Equal(AuthorRole.System, message.Role);
            Assert.Contains("场景变化已取消", message.Content);
            Assert.Contains("地点：会议室", message.Content);
        });
        Assert.All(chat.LastUserInputs, content => Assert.Contains("我取消", content));
    }

    [Fact]
    public async Task SceneNameOnlyUpdateDoesNotAskToCreateOrReplaceTheGroup()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("阿米娅回答道：资料已经备齐。");
        var group = fixture.CreateGroup(new ScriptedDirector(renameOnly: true), chat);
        var confirmations = 0;
        var result = await group.SendAsync(fixture.Scene.Id, "继续当前会议。",
            confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(true);
            });

        Assert.Equal(0, confirmations);
        var conversation = (await fixture.History.GetConversationAsync(fixture.Scene.Id))!;
        Assert.Equal("行动会议", conversation.SceneName);
        Assert.Equal("会议室", conversation.SceneLocation);
        Assert.Equal(2, (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Count);
        Assert.Contains("行动会议", Assert.IsType<ConversationPresentationSnapshot>(result.Presentation).Title);
    }

    [Fact]
    public async Task ConfirmedLocationAndTimeReachEverySpeakerInTheSameTurn()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("她核对眼前的文件，继续记录。 ");
        var group = fixture.CreateGroup(new ScriptedDirector(proposeLocation: true), chat);
        var timeConfirmations = 0;

        var result = await group.SendAsync(fixture.Scene.Id, "现在上午10:00，去休息室继续核对。",
            confirmSceneOpenAsync: (_, _) => Task.FromResult(true),
            confirmTimeAdvanceAsync: (_, _) =>
            {
                timeConfirmations++;
                return Task.FromResult(true);
            });

        Assert.Equal(1, timeConfirmations);
        Assert.Equal(2, chat.SystemPrompts.Count);
        Assert.All(chat.SystemPrompts, prompt =>
        {
            Assert.Contains("地点：休息室", prompt);
            Assert.Contains("10:00", prompt);
            Assert.Contains("本轮已确认时间推进", prompt);
            Assert.DoesNotContain("地点：会议室", prompt);
        });
        Assert.Equal(600, (await fixture.Runtime.GetForConversationAsync(fixture.Scene.Id)).MinuteOfDay);
        Assert.Contains("10:00", Assert.IsType<ConversationPresentationSnapshot>(result.Presentation).Title);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectedTimeIsNotProposedAgainByLaterSpeakers(bool userRequestsTime)
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("现在下午14:30。她继续整理手边文件。");
        var group = fixture.CreateGroup(new ScriptedDirector(), chat);
        var confirmations = 0;

        var result = await group.SendAsync(fixture.Scene.Id,
            userRequestsTime ? "现在下午14:30，继续整理。" : "继续整理手边文件。",
            confirmTimeAdvanceAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(false);
            });

        Assert.Equal(1, confirmations);
        Assert.Equal(2, chat.SystemPrompts.Count);
        Assert.Contains("本轮时间推进未确认", chat.SystemPrompts[1]);
        if (userRequestsTime) Assert.Contains("本轮时间推进未确认", chat.SystemPrompts[0]);
        Assert.All(result.Messages, message => Assert.Null(message.NarrativeMinuteOfDay));
        Assert.Null((await fixture.Runtime.GetForConversationAsync(fixture.Scene.Id)).MinuteOfDay);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Empty(await db.NarrativeTimelineEvents.ToListAsync());
    }

    [Fact]
    public async Task AssistantTimeCommitUpdatesReturnedMessagesAndTheNextSpeakerPrompt()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("现在下午14:30。她继续整理手边文件。");
        var group = fixture.CreateGroup(new ScriptedDirector(), chat);
        var confirmations = 0;
        var result = await group.SendAsync(fixture.Scene.Id, "继续整理手边文件。",
            confirmTimeAdvanceAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(true);
            });

        Assert.Equal(1, confirmations);
        Assert.Equal(2, result.Messages.Count);
        Assert.All(result.Messages, message => Assert.Equal(870, message.NarrativeMinuteOfDay));
        Assert.Contains("本轮已确认时间推进", chat.SystemPrompts[1]);
        Assert.Contains("14:30", chat.SystemPrompts[1]);
        Assert.Contains("14:30", Assert.IsType<ConversationPresentationSnapshot>(result.Presentation).Title);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Single(await db.NarrativeTimelineEvents.ToListAsync());
        foreach (var message in result.Messages)
            Assert.Equal(message.NarrativeMinuteOfDay,
                (await db.Messages.SingleAsync(item => item.Id == message.Id)).NarrativeMinuteOfDay);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public async Task PrivateTimeConfirmationIsConsumedOnceAndReturnedSnapshotMatchesPersistence(
        bool userRequestsTime, bool accept, bool rejectScene)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "准备私聊测试", "测试初始化");
        var chat = new ScriptedChat("现在下午14:30。她继续整理手边文件。");
        var registrations = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime);
        if (rejectScene)
        {
            var director = new ScriptedDirector(enteringRoleId: fixture.Guest.Id);
            registrations.AddSingleton<ISceneDirectorService>(director)
                .AddSingleton<ISceneLifecycleService>(fixture.Lifecycle)
                .AddSingleton<IGroupChatService>(fixture.CreateGroup(director, chat));
        }
        using var services = registrations.BuildServiceProvider();
        var orchestrator = new ChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, services, NullLogger<ChatOrchestrator>.Instance);
        var settings = await fixture.Config.LoadAsync();
        var provider = ChatKernelProvider.Shared;
        var fields = new[] { "_signature", "_kernel", "_chatService" }
            .Select(name => typeof(ChatKernelProvider).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!).ToArray();
        var saved = fields.Select(field => field.GetValue(provider)).ToArray();
        try
        {
            fields[0].SetValue(provider, ChatKernelProvider.BuildSignature(settings));
            fields[1].SetValue(provider, new Kernel());
            fields[2].SetValue(provider, chat);
            var confirmations = 0;
            var sceneConfirmations = 0;
            var result = await orchestrator.SendAsync(fixture.Parent.Id,
                (userRequestsTime ? "现在下午14:30，继续整理。" : "继续整理手边文件。") +
                    (rejectScene ? "阿米娅抱着文件推门而入。" : ""),
                confirmSceneOpenAsync: (_, _) =>
                {
                    sceneConfirmations++;
                    return Task.FromResult(false);
                },
                confirmTimeAdvanceAsync: (_, _) =>
                {
                    confirmations++;
                    return Task.FromResult(accept);
                });

            Assert.Equal(1, confirmations);
            if (userRequestsTime)
                Assert.Contains(accept ? "本轮已确认时间推进" : "本轮时间推进未确认", Assert.Single(chat.SystemPrompts));
            if (userRequestsTime && !accept)
            {
                var instruction = Assert.Single(chat.FinalInstructions);
                Assert.Equal(AuthorRole.System, instruction.Role);
                Assert.Contains("时间变化已取消", instruction.Content);
                Assert.Contains("当前在场角色：凯尔希", instruction.Content);
                Assert.Contains("我取消", Assert.Single(chat.LastUserInputs));
            }
            if (rejectScene)
            {
                Assert.Equal(1, sceneConfirmations);
                Assert.Contains("场景变化已取消", Assert.Single(chat.FinalInstructions).Content);
                Assert.Null((await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id)).ActiveSceneConversationId);
            }
            Assert.Equal(accept ? 870 : null, result.NarrativeMinuteOfDay);
            await using var db = fixture.Factory.CreateDbContext();
            Assert.DoesNotContain(await db.Messages.ToListAsync(), item =>
                item.Content.Contains("【确认操作】", StringComparison.Ordinal));
            Assert.Equal(result.NarrativeMinuteOfDay,
                (await db.Messages.SingleAsync(item => item.Id == result.Id)).NarrativeMinuteOfDay);
            Assert.Equal(accept ? 1 : 0, await db.NarrativeTimelineEvents.CountAsync());
        }
        finally
        {
            for (var index = 0; index < fields.Length; index++) fields[index].SetValue(provider, saved[index]);
        }
    }

    private sealed class ScriptedDirector(bool proposeLocation = false, int? leavingRoleId = null,
        int? enteringRoleId = null, bool renameOnly = false, string? closingLocation = null) : ISceneDirectorService
    {
        public int AssistantCalls { get; private set; }
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation conversation, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default)
        {
            if (author == SceneDecisionAuthor.Assistant) AssistantCalls++;
            return Task.FromResult(new SceneTurnPlan(
                leavingRoleId is null && (proposeLocation || renameOnly || author == SceneDecisionAuthor.User)
                    ? SceneRoutingAction.ContinueAutoScene : SceneRoutingAction.CloseAutoScene,
                proposeLocation || renameOnly ? SceneBoundaryKind.ContinuousChange
                    : author == SceneDecisionAuthor.User ? SceneBoundaryKind.None : SceneBoundaryKind.HardCut,
                proposeLocation ? "休息室" : closingLocation ?? conversation.SceneLocation,
                proposeLocation ? "休息" : renameOnly ? "行动会议" : conversation.SceneName,
                [], leavingRoleId.HasValue ? [leavingRoleId.Value] : [], [], [], "会议实际结束", "test"));
        }
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(new SceneTurnPlan(SceneRoutingAction.OpenAutoScene, SceneBoundaryKind.HardCut,
                c.SceneLocation, c.SceneName,
                [new GroundedSceneRole(enteringRoleId, "阿米娅", RoleReferenceEvidence.ExistingRole, [], false)],
                [], [], [], "实际入场", "test"));
    }

    private sealed class ScriptedChat(string reply) : IChatCompletionService
    {
        public List<string> SystemPrompts { get; } = [];
        public List<ChatMessageContent> FinalInstructions { get; } = [];
        public List<string> LastUserInputs { get; } = [];
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This scenario must not make a utility model request.");
        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            FinalInstructions.Add(h.Last());
            LastUserInputs.Add(h.Last(message => message.Role == AuthorRole.User).Content ?? "");
            SystemPrompts.Add(string.Join("\n", h.Where(message => message.Role == AuthorRole.System)
                .Select(message => message.Content)));
            await Task.Yield();
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, reply);
        }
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
                new OpenAIEmbeddingService(config, NullLogger<OpenAIEmbeddingService>.Instance),
                vectors, NullLogger<KnowledgeService>.Instance);
            return new Fixture { Root = root, Factory = factory, Roles = roles, Main = main, Guest = guest,
                History = history, Parent = parent, Scene = scene, Lifecycle = lifecycle, Knowledge = knowledge,
                Runtime = new StoryRuntimeService(factory), Config = config };
        }

        public GroupChatOrchestrator CreateGroup(ISceneDirectorService director, IChatCompletionService chat) =>
            new(Config, History, Roles, new NoMemory(), Knowledge, director, Lifecycle,
                NullLogger<GroupChatOrchestrator>.Instance, _ => (new Kernel(), chat), Runtime);

        public ValueTask DisposeAsync()
        {
            Directory.Delete(Root, true);
            return ValueTask.CompletedTask;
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
        public Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VectorSearchHit>>([]);
        public Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryEntry>>([]);
        public Task UpdateAsync(int i, string v, CancellationToken ct = default) => Task.CompletedTask;
        public Task ForgetAsync(int i, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
