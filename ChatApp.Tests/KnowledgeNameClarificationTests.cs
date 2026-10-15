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
public sealed class KnowledgeNameClarificationTests
{
    private const string Clarification = "\"你说的「罗格斯」是指「洛格斯」还是「逻各斯」？\"";

    [Fact]
    public async Task PrivateAmbiguityStreamsAndPersistsClarificationWithoutCallingAnyReplyOrSummaryModel()
    {
        await using var fixture = await Fixture.CreateAsync();
        for (var index = 0; index < 5; index++)
            await fixture.History.AddMessageAsync(new Message
            {
                ConversationId = fixture.Parent.Id, RoleId = fixture.Main.Id,
                Author = index % 2 == 0 ? MessageAuthor.User : MessageAuthor.Assistant,
                Content = "先看手边的资料。"
            });
        using var services = new ServiceCollection().BuildServiceProvider();
        var model = new RejectingModel();
        using var runtime = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        var chat = new ChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, services, NullLogger<ChatOrchestrator>.Instance);
        var progress = new CapturedProgress<string>();

        var reply = await chat.SendAsync(fixture.Parent.Id, "罗格斯负责什么？", progress);

        Assert.Equal(0, model.StreamCalls);
        Assert.Equal(0, model.UtilityCalls);
        Assert.Equal(Clarification, reply.Content);
        Assert.Equal(reply.Content, string.Concat(progress.Values));
        Assert.Equal(reply.Content, (await fixture.History.GetMessagesAsync(fixture.Parent.Id)).Last().Content);
        Assert.Equal(fixture.Main.Name, reply.SpeakerNameSnapshot);
        Assert.Empty(reply.Attachments);
        Assert.True(string.IsNullOrEmpty(reply.CitedDocumentIds));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GroupAmbiguityFinishesOneClarificationWithoutGeneratingOtherSpeakers(
        bool automaticScene, bool explicitlyAddressed)
    {
        await using var fixture = await Fixture.CreateAsync();
        var conversation = automaticScene
            ? await fixture.Lifecycle.OpenAsync(new SceneOpenRequest(fixture.Parent.Id, fixture.Main.Id,
                [(fixture.Guest.Id, SceneParticipantSource.UserIntroduced)], 0, "办公室"))
            : await fixture.History.CreateGroupConversationAsync("测试群聊", [fixture.Main.Id, fixture.Guest.Id]);
        var model = new RejectingModel();
        using var runtime = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        var group = new GroupChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, new NoDirector(), fixture.Lifecycle, NullLogger<GroupChatOrchestrator>.Instance,
            _ => (new Kernel(), model));
        var progress = new CapturedProgress<GroupChatEvent>();

        var turn = await group.SendAsync(conversation.Id, "罗格斯负责什么？", progress,
            mentionedRoleIds: explicitlyAddressed ? [fixture.Main.Id, fixture.Guest.Id] : null);

        Assert.Equal(0, model.StreamCalls);
        // Explicit UI addressees skip selection; only untargeted auto scenes need it.
        Assert.Equal(automaticScene && !explicitlyAddressed ? 1 : 0, model.UtilityCalls);
        var reply = Assert.Single(turn.Messages);
        Assert.Equal(Clarification, reply.Content);
        Assert.Equal(reply.RoleId, Assert.Single(progress.Values.OfType<SpeakerStarted>()).RoleId);
        Assert.Equal(reply.Content, Assert.Single(progress.Values.OfType<SpeakerDelta>()).Delta);
        Assert.Equal(reply.Id, Assert.Single(progress.Values.OfType<SpeakerFinished>()).FinalMessage.Id);
        var saved = Assert.Single(await fixture.History.GetMessagesAsync(conversation.Id),
            message => message.Author == MessageAuthor.Assistant);
        Assert.Equal(reply.Content, saved.Content);
        Assert.Empty(reply.Attachments);
        Assert.True(string.IsNullOrEmpty(reply.CitedDocumentIds));
    }

    [Fact]
    public void ClarificationUsesOnlyProvidedNamesAndDoesNotAffectUnambiguousReplies()
    {
        Assert.Null(KnowledgeNameClarification.Create(KnowledgeRetrievalResult.NoRelevantMatch()));
        var result = new KnowledgeRetrievalResult
        {
            NameResolution = new KnowledgeNameResolution
            {
                Ambiguities = [new KnowledgeNameAmbiguity("称呼", ["甲", "乙", "丙"])]
            }
        };

        Assert.Equal("\"你说的「称呼」是指「甲」、「乙」还是「丙」？\"", KnowledgeNameClarification.Create(result));
    }

    private sealed class CapturedProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = [];
        public void Report(T value) => Values.Add(value);
    }

    private sealed class RejectingModel : IChatCompletionService
    {
        public int StreamCalls { get; private set; }
        public int UtilityCalls { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory history,
            PromptExecutionSettings? settings = null, Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            UtilityCalls++;
            if (history.LastOrDefault()?.Content?.Contains("请选出最适合回复的", StringComparison.Ordinal) == true)
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                    [new ChatMessageContent(AuthorRole.Assistant, "凯尔希,阿米娅")]);
            throw new InvalidOperationException("A deterministic clarification must not call a utility model.");
        }
        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory history,
            PromptExecutionSettings? settings = null, Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            StreamCalls++;
            throw new InvalidOperationException("A deterministic clarification must not call the reply model.");
        }
    }

    private sealed class RuntimeOverride : IDisposable
    {
        private readonly FieldInfo[] fields = new[] { "_signature", "_kernel", "_chatService" }
            .Select(name => typeof(ChatKernelProvider).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!).ToArray();
        private readonly object?[] previous;
        public RuntimeOverride(AiSettings settings, IChatCompletionService model)
        {
            previous = fields.Select(field => field.GetValue(ChatKernelProvider.Shared)).ToArray();
            fields[0].SetValue(ChatKernelProvider.Shared, ChatKernelProvider.BuildSignature(settings));
            fields[1].SetValue(ChatKernelProvider.Shared, new Kernel());
            fields[2].SetValue(ChatKernelProvider.Shared, model);
        }
        public void Dispose()
        {
            for (var index = 0; index < fields.Length; index++)
                fields[index].SetValue(ChatKernelProvider.Shared, previous[index]);
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required string Root { get; init; }
        public required RoleService Roles { get; init; }
        public required ChatHistoryService History { get; init; }
        public required KnowledgeService Knowledge { get; init; }
        public required SceneLifecycleService Lifecycle { get; init; }
        public required Role Main { get; init; }
        public required Role Guest { get; init; }
        public required Conversation Parent { get; init; }
        public FixedConfig Config { get; } = new();

        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "chatapp-name-clarification-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var path = Path.Combine(root, "test.db");
                var factory = new DbFactory(path);
                await using (var db = factory.CreateDbContext())
                {
                    await db.Database.EnsureCreatedAsync();
                    db.Roles.AddRange(new Role { Id = 1, Name = "凯尔希" }, new Role { Id = 2, Name = "阿米娅" });
                    db.KnowledgeGroups.Add(new KnowledgeGroup { Id = 1, Name = "测试资料" });
                    db.RoleKnowledgeGroups.AddRange(new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 1 },
                        new RoleKnowledgeGroup { RoleId = 2, KnowledgeGroupId = 1 });
                    db.KnowledgeDocuments.AddRange(
                        new KnowledgeDocument { Id = 1, GroupId = 1, Title = "逻各斯", FileName = "逻各斯.md" },
                        new KnowledgeDocument { Id = 2, GroupId = 1, Title = "洛格斯", FileName = "洛格斯.md" });
                    db.KnowledgeChunks.AddRange(
                        new KnowledgeChunk { DocumentId = 1, ExternalId = "knowledge:1:0", Content = "逻各斯是资料中的一个人物。" },
                        new KnowledgeChunk { DocumentId = 2, ExternalId = "knowledge:2:0", Content = "洛格斯是另一位独立人物。" });
                    await db.SaveChangesAsync();
                }
                var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
                var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
                var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
                return new Fixture
                {
                    Root = root, Roles = roles, History = history,
                    Knowledge = new KnowledgeService(factory, new RejectingEmbedding(), vectors, NullLogger<KnowledgeService>.Instance),
                    Lifecycle = new SceneLifecycleService(factory), Main = (await roles.GetAsync(1))!, Guest = (await roles.GetAsync(2))!,
                    Parent = await history.CreateConversationAsync(1)
                };
            }
            catch { Directory.Delete(root, true); throw; }
        }
        public ValueTask DisposeAsync() { Directory.Delete(Root, true); return ValueTask.CompletedTask; }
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
            ApiKey = "test-placeholder", ChatModel = "test-model", EnableKnowledgeBase = true,
            EnableContextSummarization = true, ContextWindowSize = 4, ContextSummaryKeepRecent = 2,
            GroupChat = new GroupChatSettings { Mode = GroupChatMode.RoundRobin, MaxSpeakersPerTurn = 2 }
        });
        public Task SaveAsync(AiSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class RejectingEmbedding : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            throw new InvalidOperationException("An ambiguous name must be clarified before embedding.");
        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            throw new InvalidOperationException("An ambiguous name must be clarified before embedding.");
    }

    private sealed class NoDirector : ISceneDirectorService
    {
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t, SceneDecisionAuthor a = SceneDecisionAuthor.User, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation c, string t, SceneDecisionAuthor a = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(new SceneTurnPlan(SceneRoutingAction.ContinueAutoScene, SceneBoundaryKind.None,
                c.SceneLocation, c.SceneName, [], [], [], [], "继续", "deterministic"));
    }

    private sealed class NoMemory : IMemoryService
    {
        public Task<MemoryReplyContext> PrepareForReplyAsync(int c, int r, string q, CancellationToken ct = default) => Task.FromResult(new MemoryReplyContext([], ""));
        public Task RememberAsync(int r, int? c, string v, CancellationToken ct = default) => Task.CompletedTask;
        public Task ProcessConversationAsync(int c, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VectorSearchHit>>([]);
        public Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryEntry>>([]);
        public Task UpdateAsync(int i, string v, CancellationToken ct = default) => Task.CompletedTask;
        public Task ForgetAsync(int i, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
