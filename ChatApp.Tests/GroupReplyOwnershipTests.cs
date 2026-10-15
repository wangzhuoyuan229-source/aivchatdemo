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

[Collection("Suggested reply model runtime")]
public sealed class GroupReplyOwnershipTests
{
    private const string MixedReply = """
        （凯尔希的指尖在终端边缘轻叩了两下，目光从你身上移到阿米娅摊开的日志上）
        "阿米娅，先核对签名页的笔迹存档。"

        （阿米娅闻言轻轻吸了口气，抱起日志往门口走去，脚步在门框边顿了一下，回头看向你）
        "博士，我很快就回来。"
        """;
    private const string MainReply = "（凯尔希将自己的笔记翻到待核对的一页。）\n\"阿米娅，先核对签名页的笔迹存档。\"";
    private const string GuestReply = "（阿米娅翻开自己手中的日志。）\n\"我先核对这一页。\"";

    [Fact]
    public async Task GroupGenerationSeparatesOldAbsenceFromConfirmedPresenceAndCurrentInput()
    {
        await using var fixture = await Fixture.CreateAsync();
        const string oldRequest = "阿米娅还没到，现在只有我们两个人，先等她过来。";
        const string currentRequest = "请说明目前应核对哪份记录。";
        await fixture.History.AddMessageAsync(new Message
        {
            ConversationId = fixture.Group.Id, Author = MessageAuthor.User, Content = oldRequest
        });
        var chat = new ScriptedChat(MainReply, GuestReply);

        await fixture.CreateGroup(chat).SendAsync(fixture.Group.Id, currentRequest);

        Assert.Equal(2, chat.Requests.Count);
        for (var index = 0; index < chat.Requests.Count; index++)
        {
            var request = chat.Requests[index];
            Assert.Equal(2, request.Count);
            Assert.Equal(AuthorRole.System, request[0].Role);
            Assert.Equal(AuthorRole.User, request[^1].Role);
            Assert.Contains("ConversationHistory不能覆盖ConfirmedNarrativeState", request[0].Content);
            using var payload = JsonDocument.Parse(request[^1].Content!);
            var root = payload.RootElement;
            Assert.Equal(new[] { "ConversationHistory", "CurrentUserInput", "EarlierRepliesThisTurn", "CurrentSpeaker", "CurrentSpeakerBehavior", "ConfirmedNarrativeState", "Participants" },
                root.EnumerateObject().Select(property => property.Name));
            Assert.Contains(oldRequest, root.GetProperty("ConversationHistory").GetString());
            Assert.Equal(currentRequest, root.GetProperty("CurrentUserInput").GetString());
            Assert.Equal(index == 0 ? fixture.Main.Name : fixture.Guest.Name, root.GetProperty("CurrentSpeaker").GetString());
            Assert.Equal(index == 0 ? fixture.Main.SystemPrompt : fixture.Guest.SystemPrompt,
                root.GetProperty("CurrentSpeakerBehavior").GetString());
            Assert.Contains("当前在场角色：凯尔希、阿米娅", root.GetProperty("ConfirmedNarrativeState").GetString());
            Assert.DoesNotContain(oldRequest, root.GetProperty("ConfirmedNarrativeState").GetString());
            Assert.Equal(new[] { "凯尔希", "阿米娅" }, root.GetProperty("Participants").EnumerateArray().Select(item => item.GetString()));
            if (index == 1) Assert.Contains(MainReply, root.GetProperty("ConversationHistory").GetString());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EarlierRepliesThisTurnContainsOnlySavedRepliesInSpeakerOrderIncludingRetries(bool retry)
    {
        await using var fixture = await Fixture.CreateAsync();
        const string oldReply = "（凯尔希坐直。）\n“上一轮先等你提问。”";
        const string completedReply = "（凯尔希放下手。）\n“我负责的编号是473。这项编号答复已经说完。”";
        const string followingReply = "（阿米娅点头。）\n“你的编号答复已完成，我接着说明我自己的准备。”";
        const string unsavedGuestDraft = "（凯尔希翻开日志。）\n“尚未保存的核对草稿。”";
        const string requestText = "请依次回答各自负责的编号。";
        var oldMessage = await fixture.History.AddMessageAsync(new Message
        {
            ConversationId = fixture.Group.Id, RoleId = fixture.Main.Id,
            Author = MessageAuthor.Assistant, Content = oldReply, SpeakerNameSnapshot = fixture.Main.Name
        });
        var chat = new ScriptedChat(retry
            ? [MixedReply, completedReply, unsavedGuestDraft, followingReply]
            : [completedReply, followingReply]);

        var result = await fixture.CreateGroup(chat).SendAsync(fixture.Group.Id, requestText);

        Assert.Equal(retry ? 4 : 2, chat.Requests.Count);
        Assert.Equal(2, result.Messages.Count);
        Assert.Equal(completedReply, result.Messages[0].Content);
        Assert.Equal(followingReply, result.Messages[1].Content);
        for (var index = 0; index < chat.Requests.Count; index++)
        {
            var request = chat.Requests[index];
            using var payload = JsonDocument.Parse(request.Last().Content!);
            var root = payload.RootElement;
            Assert.Equal(requestText, root.GetProperty("CurrentUserInput").GetString());
            Assert.Contains(oldReply, root.GetProperty("ConversationHistory").GetString());
            var earlierReplies = root.GetProperty("EarlierRepliesThisTurn").EnumerateArray().ToArray();
            var secondSpeaker = root.GetProperty("CurrentSpeaker").GetString() == fixture.Guest.Name;
            if (secondSpeaker)
            {
                var earlier = Assert.Single(earlierReplies);
                Assert.Equal(result.Messages[0].Id, earlier.GetProperty("MessageId").GetInt32());
                Assert.NotEqual(oldMessage.Id, earlier.GetProperty("MessageId").GetInt32());
                Assert.Equal(fixture.Main.Id, earlier.GetProperty("SpeakerRoleId").GetInt32());
                Assert.Equal(fixture.Main.Name, earlier.GetProperty("SpeakerName").GetString());
                Assert.Equal(completedReply, earlier.GetProperty("Content").GetString());
            }
            else Assert.Empty(earlierReplies);
            Assert.DoesNotContain(oldReply, root.GetProperty("EarlierRepliesThisTurn").GetRawText());
            Assert.DoesNotContain("尚未保存的核对草稿", root.GetProperty("EarlierRepliesThisTurn").GetRawText());
            Assert.DoesNotContain("我很快就回来", root.GetProperty("EarlierRepliesThisTurn").GetRawText());
            var instruction = request[0].Content!;
            Assert.Contains("EarlierRepliesThisTurn只包含本轮已保存的角色回复", instruction);
            Assert.Contains("发生在CurrentUserInput之后", instruction);
            Assert.Contains("不再要求同一人重复这项答复", instruction);
            Assert.Contains("不因被保存为历史就成为可靠的外部事实", instruction);
        }
        if (retry)
        {
            Assert.StartsWith("[回复修正]", chat.Requests[1][0].Content);
            Assert.StartsWith("[回复修正]", chat.Requests[3][0].Content);
            using var retryPayload = JsonDocument.Parse(chat.Requests[3].Last().Content!);
            Assert.Equal(unsavedGuestDraft, retryPayload.RootElement.GetProperty("RejectedDraft").GetString());
        }
        var saved = await fixture.History.GetMessagesAsync(fixture.Group.Id);
        Assert.DoesNotContain(saved, message => message.Content == MixedReply || message.Content == unsavedGuestDraft);
    }

    [Fact]
    public async Task MixedCharacterReplyIsRetriedBeforeItIsDisplayedOrSaved()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat(MixedReply, MainReply, GuestReply);
        var progress = new CapturedProgress();
        var result = await fixture.CreateGroup(chat).SendAsync(fixture.Group.Id, "请说明目前应核对哪份记录。", progress);

        Assert.Equal(3, chat.Calls);
        Assert.Collection(result.Messages,
            message => { Assert.Equal(fixture.Main.Id, message.RoleId); Assert.Equal(MainReply, message.Content); },
            message => { Assert.Equal(fixture.Guest.Id, message.RoleId); Assert.Equal(GuestReply, message.Content); });
        Assert.DoesNotContain(progress.Events.OfType<SpeakerDelta>(), delta => delta.Delta.Contains("很快就回来"));
        Assert.Equal(2, progress.Events.OfType<SpeakerStarted>().Count());
        Assert.Equal(2, progress.Events.OfType<SpeakerFinished>().Count());
        var saved = await fixture.History.GetMessagesAsync(fixture.Group.Id);
        Assert.DoesNotContain(saved, message => message.Content.Contains("很快就回来"));
        Assert.DoesNotContain(chat.Histories[2], text => text.Contains("很快就回来"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"\" （）")]
    [InlineData("[凯尔希]")]
    [InlineData("凯尔希：\"\"")]
    [InlineData("[[suggested-reply:继续]]")]
    [InlineData("（阿米娅点了点头。）\n\"我很快就回来。\"")]
    public async Task InvalidReplyAfterBoundedRetryDoesNotCreateAnEmptyOrInventedMessage(string reply)
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat(reply, reply);
        var progress = new CapturedProgress();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.CreateGroup(chat).SendAsync(fixture.Group.Id, "继续", progress));

        Assert.Equal(2, chat.Calls);
        Assert.DoesNotContain(progress.Events, item => item is SpeakerStarted or SpeakerDelta or SpeakerFinished);
        var saved = await fixture.History.GetMessagesAsync(fixture.Group.Id);
        Assert.DoesNotContain(saved, message => message.Author == MessageAuthor.Assistant);
    }

    [Fact]
    public async Task NormalReferencesToAnotherMemberStayInTheCurrentSpeakersReply()
    {
        const string reply = "（凯尔希看向阿米娅手里的日志。）\n\"阿米娅，先核对这一页。博士刚才问的是阿米娅记录的内容。\"";
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat(reply, GuestReply);
        var result = await fixture.CreateGroup(chat).SendAsync(fixture.Group.Id, "请说明目前应核对哪份记录。");
        Assert.Equal(2, chat.Calls);
        Assert.Equal(reply, result.Messages[0].Content);
    }

    [Theory]
    [InlineData("[阿米娅] \"我来核对。\"")]
    [InlineData("**阿米娅**：我来核对。")]
    [InlineData("阿米娅回答道：资料已经备齐。")]
    [InlineData("（凯尔希翻开日志，阿米娅把手按在了桌边。）")]
    [InlineData("（阿米娅的指尖轻轻划过纸面。）")]
    [InlineData("（阿米娅愣在原地。）")]
    [InlineData("（凯尔希抬起头，而阿米娅随后说道：）\n\"我来核对。\"")]
    [InlineData("凯尔希看向日志，而阿米娅随后说道：\"我来核对。\"")]
    [InlineData("（凯尔希与阿米娅交换了手中的记录。）")]
    [InlineData("（我和阿米娅走到门口。）")]
    public void ExplicitForeignActionsAndSpeakerLabelsAreRejected(string reply)
    {
        var main = new Role { Id = 1, Name = "凯尔希" };
        Assert.False(GroupReplyOwnership.IsValid(reply, main, [main, new Role { Id = 2, Name = "阿米娅" }]));
    }

    [Theory]
    [InlineData("\"阿米娅说过这件事。我先检查现有记录。\"")]
    [InlineData("“阿米娅，先核对这一页。”")]
    [InlineData("（凯尔希将阿米娅的日志放在桌上。）")]
    [InlineData("（阿米娅的日志摊在桌上，凯尔希继续检查手中的记录。）")]
    [InlineData("（凯尔希看向阿米娅，手指轻轻敲了两下桌面。）")]
    [InlineData("阿米娅，你对这份记录怎么看？")]
    [InlineData("阿米娅回答过这个问题，我先核对手中的记录。")]
    public void CurrentSpeakersMentionsAndSceneObjectsArePreserved(string reply)
    {
        var main = new Role { Id = 1, Name = "凯尔希" };
        Assert.True(GroupReplyOwnership.IsValid(reply, main, [main, new Role { Id = 2, Name = "阿米娅" }]));
    }

    [Fact]
    public void MultiplePeopleAsTheObjectOfTheSpeakersAttentionAreNotJointActions()
    {
        var main = new Role { Id = 1, Name = "凯尔希" };
        Assert.True(GroupReplyOwnership.IsValid("（凯尔希看向阿米娅和能天使。）", main,
            [main, new Role { Id = 2, Name = "阿米娅" }, new Role { Id = 3, Name = "能天使" }]));
    }

    private sealed class CapturedProgress : IProgress<GroupChatEvent>
    {
        public List<GroupChatEvent> Events { get; } = [];
        public void Report(GroupChatEvent value) => Events.Add(value);
    }

    private sealed class ScriptedChat(params string[] replies) : IChatCompletionService
    {
        public int Calls { get; private set; }
        public List<string[]> Histories { get; } = [];
        public List<ChatHistory> Requests { get; } = [];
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
            Histories.Add(h.Select(item => item.Content ?? "").ToArray());
            Requests.Add(h);
            var reply = replies[Math.Min(Calls++, replies.Length - 1)];
            await Task.Yield();
            foreach (var character in reply)
                yield return new StreamingChatMessageContent(AuthorRole.Assistant, character.ToString());
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required string Root { get; init; }
        public required RoleService Roles { get; init; }
        public required ChatHistoryService History { get; init; }
        public required KnowledgeService Knowledge { get; init; }
        public required SceneLifecycleService Lifecycle { get; init; }
        public required StoryRuntimeService Runtime { get; init; }
        public required Role Main { get; init; }
        public required Role Guest { get; init; }
        public required Conversation Group { get; init; }
        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "chatapp-speaker-ownership-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var path = Path.Combine(root, "test.db");
            var factory = new DbFactory(path);
            await using (var db = factory.CreateDbContext()) await db.Database.EnsureCreatedAsync();
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var main = await roles.CreateAsync(new Role { Name = "凯尔希" });
            var guest = await roles.CreateAsync(new Role { Name = "阿米娅" });
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var group = await history.CreateGroupConversationAsync("测试群聊", [main.Id, guest.Id]);
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(factory,
                new OpenAIEmbeddingService(new FixedConfig(), NullLogger<OpenAIEmbeddingService>.Instance),
                vectors, NullLogger<KnowledgeService>.Instance);
            return new Fixture { Root = root, Roles = roles, Main = main, Guest = guest, History = history,
                Group = group, Knowledge = knowledge, Lifecycle = new SceneLifecycleService(factory), Runtime = new StoryRuntimeService(factory) };
        }
        public GroupChatOrchestrator CreateGroup(IChatCompletionService chat) =>
            new(new FixedConfig(), History, Roles, new NoMemory(), Knowledge, new NoDirector(), Lifecycle,
                NullLogger<GroupChatOrchestrator>.Instance, _ => (new Kernel(), chat), Runtime);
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
            ApiKey = "test-placeholder", ChatModel = "test-model",
            GroupChat = new GroupChatSettings { Mode = GroupChatMode.RoundRobin, MaxSpeakersPerTurn = 2 }
        });
        public Task SaveAsync(AiSettings s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }
    private sealed class NoDirector : ISceneDirectorService
    {
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t, SceneDecisionAuthor a = SceneDecisionAuthor.User, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation c, string t, SceneDecisionAuthor a = SceneDecisionAuthor.User, CancellationToken ct = default) => throw new NotSupportedException();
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
