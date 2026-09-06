using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

public class SceneAutonomyConfirmationTests
{
    [Fact]
    public async Task PrivateOpenWithEnteringRole_CreatesSceneOnlyWhenConfirmed()
    {
        var roles = new FakeRoleService(
            new Role { Id = 1, Name = "凯尔希" },
            new Role { Id = 2, Name = "阿米娅" });
        var lifecycle = new RecordingSceneLifecycleService();
        var confirmed = await RunPrivateOpenAsync(roles, lifecycle, confirm: true, enteringRoleIds: new[] { 2 });

        Assert.NotNull(confirmed);
        Assert.Equal(1, lifecycle.OpenCount);
        Assert.Equal(new[] { 2 }, lifecycle.LastOpenRequest!.Guests.Select(g => g.RoleId));

        lifecycle = new RecordingSceneLifecycleService();
        var rejected = await RunPrivateOpenAsync(roles, lifecycle, confirm: false, enteringRoleIds: new[] { 2 });

        Assert.Null(rejected);
        Assert.Equal(0, lifecycle.OpenCount);
        Assert.Empty(roles.DeletedIds);
    }

    [Fact]
    public async Task PrivateLocationOnlyOpen_CreatesSingleRoleSceneWhenConfirmed()
    {
        var roles = new FakeRoleService(new Role { Id = 1, Name = "凯尔希" });
        var lifecycle = new RecordingSceneLifecycleService();

        var result = await RunPrivateOpenAsync(
            roles, lifecycle, confirm: true, enteringRoleIds: Array.Empty<int>(), location: "医疗部");

        Assert.NotNull(result);
        Assert.Equal(1, lifecycle.OpenCount);
        Assert.Empty(lifecycle.LastOpenRequest!.Guests);
        Assert.Equal("医疗部", lifecycle.LastOpenRequest.Location);
    }

    [Fact]
    public async Task MissingConfirmationCallbackFailsClosedForOpenAndTransition()
    {
        var roles = new FakeRoleService(
            new Role { Id = 1, Name = "凯尔希" },
            new Role { Id = 2, Name = "阿米娅" });
        var lifecycle = new RecordingSceneLifecycleService();

        var opened = await RunPrivateOpenAsync(
            roles, lifecycle, confirm: null, enteringRoleIds: new[] { 2 });
        var transitioned = await RunTransitionAsync(
            roles,
            lifecycle,
            new Conversation { Id = 10, Origin = ConversationOrigin.AutoScene, SceneLocation = "办公室" },
            new SceneDecision(
                SceneAction.Continue,
                new[] { 2 },
                Array.Empty<int>(),
                new[] { 2 },
                "会议室",
                "加入新角色"),
            confirm: null);

        Assert.Null(opened);
        Assert.Null(transitioned);
        Assert.Equal(0, lifecycle.OpenCount);
        Assert.Equal(0, lifecycle.TransitionCount);
    }

    [Fact]
    public async Task AssistantAuthoredProposalOpensAfterConfirmationWithoutGeneratingNestedReply()
    {
        var roles = new FakeRoleService(
            new Role { Id = 1, Name = "凯尔希" },
            new Role { Id = 2, Name = "阿米娅" });
        var lifecycle = new RecordingSceneLifecycleService();
        var orchestrator = new ChatOrchestrator(
            null!,
            null!,
            roles,
            null!,
            null!,
            new ServiceCollection().BuildServiceProvider(),
            NullLogger<ChatOrchestrator>.Instance);
        var assistant = new Message
        {
            Id = 88,
            ConversationId = 7,
            RoleId = 1,
            Author = MessageAuthor.Assistant,
            Content = "凯尔希带你走进会议室，阿米娅已经在桌边等候。"
        };

        var opened = await orchestrator.TryOpenSceneAfterReplyAsync(
            new Conversation { Id = 7, Type = ConversationType.Private, RoleId = 1 },
            roles.Roles[1],
            assistant,
            new SceneDecision(
                SceneAction.Open,
                new[] { 2 },
                Array.Empty<int>(),
                new[] { 2 },
                "会议室",
                "AI自主推进",
                SceneName: "作战会议",
                DecisionSource: "assistant-model"),
            null,
            lifecycle,
            (_, _) => Task.FromResult(true),
            CancellationToken.None);

        Assert.True(opened);
        Assert.Equal(20, assistant.NavigateToConversationId);
        Assert.Equal(1, lifecycle.OpenCount);
        var guest = Assert.Single(lifecycle.LastOpenRequest!.Guests);
        Assert.Equal(2, guest.RoleId);
        Assert.Equal(SceneParticipantSource.AiIntroduced, guest.Source);
        Assert.Equal(88, lifecycle.LastOpenRequest.SourceMessageIdThrough);
    }

    [Fact]
    public async Task RejectedPrivateProposalDeletesUnboundHiddenRole()
    {
        var hidden = new Role
        {
            Id = 9,
            Name = "临时医生",
            IsHiddenSceneRole = true,
            CreatedForSceneSessionId = null
        };
        var roles = new FakeRoleService(new Role { Id = 1, Name = "凯尔希" }, hidden);
        var lifecycle = new RecordingSceneLifecycleService();

        var result = await RunPrivateOpenAsync(roles, lifecycle, confirm: false, enteringRoleIds: new[] { 9 });

        Assert.Null(result);
        Assert.Equal(0, lifecycle.OpenCount);
        Assert.Contains(9, roles.DeletedIds);
        Assert.DoesNotContain(9, roles.Roles.Keys);
    }

    [Fact]
    public async Task SceneTransitionHappensOnlyWhenConfirmed()
    {
        var roles = new FakeRoleService(new Role { Id = 1, Name = "凯尔希" }, new Role { Id = 2, Name = "阿米娅" });
        var lifecycle = new RecordingSceneLifecycleService();
        var current = new Conversation { Id = 10, Origin = ConversationOrigin.AutoScene, SceneLocation = "办公室" };
        var decision = new SceneDecision(
            SceneAction.Continue,
            new[] { 2 },
            Array.Empty<int>(),
            new[] { 2 },
            "会议室",
            "加入新角色",
            DecisionSource: "model");

        var confirmed = await RunTransitionAsync(roles, lifecycle, current, decision, confirm: true);
        Assert.NotNull(confirmed);
        Assert.Equal(1, lifecycle.TransitionCount);
        Assert.Equal(new[] { 2 }, lifecycle.LastTransitionRequest!.EnteringGuests.Select(g => g.RoleId));

        lifecycle = new RecordingSceneLifecycleService();
        var rejected = await RunTransitionAsync(roles, lifecycle, current, decision, confirm: false);
        Assert.Null(rejected);
        Assert.Equal(0, lifecycle.TransitionCount);
    }

    [Fact]
    public void ModelOpenRequiresEnteringRoleOrLocationChange()
    {
        var candidates = new HashSet<int> { 2 };

        Assert.Null(SceneDirectorService.NormalizePrivateModelOpen(
            new SceneDecision(SceneAction.Open, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>(), "办公室", "x"),
            "办公室",
            candidates));
        Assert.NotNull(SceneDirectorService.NormalizePrivateModelOpen(
            new SceneDecision(SceneAction.Open, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>(), "医疗部", "x"),
            "办公室",
            candidates));
        Assert.NotNull(SceneDirectorService.NormalizePrivateModelOpen(
            new SceneDecision(SceneAction.Open, new[] { 99, 2 }, Array.Empty<int>(), Array.Empty<int>(), "办公室", "x"),
            "办公室",
            candidates));
    }

    [Fact]
    public void ModelOpenDropsRoleIdsOutsideCandidateSet()
    {
        var normalized = SceneDirectorService.NormalizePrivateModelOpen(
            new SceneDecision(SceneAction.Open, new[] { 99, 2 }, Array.Empty<int>(), new[] { 99 }, "办公室", "x", DecisionSource: "model"),
            "办公室",
            new HashSet<int> { 2 });

        Assert.NotNull(normalized);
        Assert.Equal(new[] { 2 }, normalized!.EnteringRoleIds);
        Assert.DoesNotContain(99, normalized.TargetRoleIds);
        Assert.Equal("model", normalized.DecisionSource);
    }

    [Fact]
    public void ProposalShowsSceneLocationRolesAndTemporaryGroupFlag()
    {
        var proposal = ChatOrchestrator.BuildSceneOpenProposal(
            new[] { "阿米娅" }, "医疗部", "医疗部会诊", initial: true);

        Assert.Contains("医疗部", proposal.Message);
        Assert.Contains("医疗部会诊", proposal.Message);
        Assert.Contains("阿米娅", proposal.Message);
        Assert.Contains("临时群聊", proposal.Message);

        var single = ChatOrchestrator.BuildSceneOpenProposal(
            Array.Empty<string>(), "训练室", "训练", initial: true);
        Assert.Contains("单主角色临时场景", single.Message);
        Assert.Contains("不引入新角色", single.Message);

        var transition = ChatOrchestrator.BuildSceneOpenProposal(
            Array.Empty<string>(), "办公室", "讨论", initial: false, leavingRoleNames: ["阿米娅"]);
        Assert.DoesNotContain("单主角色", transition.Message);
        Assert.DoesNotContain("创建", transition.Message);
        Assert.Contains("保留该会话", transition.Message);
        Assert.Contains("离开角色：阿米娅", transition.Message);
    }

    [Fact]
    public async Task ModelDecisionSourceIsObservableForModelAndCorrectedModel()
    {
        var roles = new FakeRoleService(new Role { Id = 1, Name = "凯尔希" });
        var config = new FixedConfigurationService(new AiSettings
        {
            ApiKey = "test-key",
            ChatModel = "test-chat",
            EnableKnowledgeBase = false
        });
        var knowledge = new EmptyKnowledgeService();
        var modelDecision = new ChatMessageContent(AuthorRole.Assistant, """
            {"action":"open","enteringRoleIds":[],"leavingRoleIds":[],"targetRoleIds":[],"sceneName":"医疗部会诊","location":"医疗部","reason":"推进剧情","summary":""}
            """);
        var director = new SceneDirectorService(
            config,
            new EmptyHistoryService(),
            roles,
            knowledge,
            NullLogger<SceneDirectorService>.Instance,
            _ => (new Kernel(), new SequenceChatService(modelDecision)));

        var decision = await director.AnalyzePrivateAsync(
            new Conversation { Id = 1, Type = ConversationType.Private, RoleId = 1 },
            roles.Roles[1],
            "接下来该去检查了，我们出发吧。",
            CancellationToken.None);

        Assert.Equal(SceneAction.Open, decision.Action);
        Assert.Equal("model", decision.DecisionSource);

        var corrected = new SceneDirectorService(
            config,
            new EmptyHistoryService(),
            roles,
            knowledge,
            NullLogger<SceneDirectorService>.Instance,
            _ => (new Kernel(), new SequenceChatService(
                new ChatMessageContent(AuthorRole.Assistant, "not json"),
                modelDecision)));

        decision = await corrected.AnalyzePrivateAsync(
            new Conversation { Id = 1, Type = ConversationType.Private, RoleId = 1 },
            roles.Roles[1],
            "接下来该去检查了，我们出发吧。",
            CancellationToken.None);

        Assert.Equal(SceneAction.Open, decision.Action);
        Assert.Equal("corrected-model", decision.DecisionSource);
    }

    private static async Task<Message?> RunPrivateOpenAsync(
        FakeRoleService roles,
        RecordingSceneLifecycleService lifecycle,
        bool? confirm,
        IReadOnlyList<int> enteringRoleIds,
        string location = "会议室")
    {
        var orchestrator = new ChatOrchestrator(
            null!,
            null!,
            roles,
            null!,
            null!,
            new ServiceCollection().BuildServiceProvider(),
            NullLogger<ChatOrchestrator>.Instance);
        var decision = new SceneDecision(
            SceneAction.Open,
            enteringRoleIds,
            Array.Empty<int>(),
            enteringRoleIds,
            location,
            "自动提议",
            SceneName: "会议",
            DecisionSource: "model");

        return await orchestrator.TryOpenSceneAsync(
            new Conversation { Id = 7, Type = ConversationType.Private, RoleId = 1 },
            roles.Roles[1],
            "我们开会吧。",
            11,
            decision,
            lifecycle,
            new FakeGroupChatService(),
            confirm.HasValue ? (_, _) => Task.FromResult(confirm.Value) : null,
            null,
            CancellationToken.None);
    }

    private static async Task<(Conversation Conversation, SceneDecision Decision)?> RunTransitionAsync(
        FakeRoleService roles,
        RecordingSceneLifecycleService lifecycle,
        Conversation current,
        SceneDecision decision,
        bool? confirm)
    {
        var orchestrator = new GroupChatOrchestrator(
            null!,
            null!,
            roles,
            null!,
            null!,
            null!,
            lifecycle,
            NullLogger<GroupChatOrchestrator>.Instance);
        return await orchestrator.TryTransitionSceneAsync(
            current,
            "叫阿米娅过来。",
            decision,
            hasLocationTransition: false,
            transitionLocation: string.Empty,
            confirm.HasValue ? (_, _) => Task.FromResult(confirm.Value) : null,
            CancellationToken.None);
    }

    private sealed class FakeRoleService : IRoleService
    {
        public Dictionary<int, Role> Roles { get; }
        public List<int> DeletedIds { get; } = new();

        public FakeRoleService(params Role[] roles) =>
            Roles = roles.ToDictionary(role => role.Id);

        public Task<IReadOnlyList<Role>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Role>>(Roles.Values.ToList());

        public Task<IReadOnlyList<Role>> GetAllIncludingHiddenAsync(CancellationToken ct = default) =>
            GetAllAsync(ct);

        public Task<Role?> GetAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(Roles.GetValueOrDefault(id));

        public Task<Role> CreateAsync(Role role, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateAsync(Role role, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<int>> GetKnowledgeGroupIdsAsync(int roleId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<int>>(Array.Empty<int>());

        public Task SetKnowledgeGroupIdsAsync(int roleId, IReadOnlyCollection<int> groupIds, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteAsync(int id, CancellationToken ct = default)
        {
            DeletedIds.Add(id);
            Roles.Remove(id);
            return Task.CompletedTask;
        }

        public Task EnsurePresetsSeededAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class RecordingSceneLifecycleService : ISceneLifecycleService
    {
        public int OpenCount { get; private set; }
        public int TransitionCount { get; private set; }
        public SceneOpenRequest? LastOpenRequest { get; private set; }
        public SceneTransitionRequest? LastTransitionRequest { get; private set; }

        public Task<Conversation?> FindActiveForParentAsync(int parentConversationId, CancellationToken ct = default) =>
            Task.FromResult<Conversation?>(null);

        public Task<Conversation> OpenAsync(SceneOpenRequest request, CancellationToken ct = default)
        {
            OpenCount++;
            LastOpenRequest = request;
            return Task.FromResult(new Conversation
            {
                Id = 20,
                Type = ConversationType.Group,
                Origin = ConversationOrigin.AutoScene,
                ParentConversationId = request.ParentConversationId,
                SceneLocation = request.Location,
                SceneName = request.SceneName ?? request.Location
            });
        }

        public Task AddParticipantAsync(int conversationId, int roleId, SceneParticipantSource source, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RemoveParticipantAsync(int conversationId, int roleId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task UpdateLocationAsync(int conversationId, string location, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<Conversation> TransitionAsync(SceneTransitionRequest request, CancellationToken ct = default)
        {
            TransitionCount++;
            LastTransitionRequest = request;
            return Task.FromResult(new Conversation
            {
                Id = 30,
                Type = ConversationType.Group,
                Origin = ConversationOrigin.AutoScene,
                ParentConversationId = request.CurrentConversationId,
                SceneLocation = request.Location,
                SceneName = request.SceneName
            });
        }

        public Task<SceneCloseResult> CloseAsync(int conversationId, string summary, string reason,
            CancellationToken ct = default, string? destinationLocation = null) =>
            Task.FromResult(new SceneCloseResult(conversationId, conversationId, 0));
    }

    private sealed class FakeGroupChatService : IGroupChatService
    {
        public Task<GroupChatTurnResult> SendAsync(
            int conversationId,
            string userText,
            IProgress<GroupChatEvent>? progress = null,
            CancellationToken ct = default,
            IReadOnlyList<int>? mentionedRoleIds = null,
            bool persistUserMessage = true,
            Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
            Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null) =>
            Task.FromResult(new GroupChatTurnResult(new[]
            {
                new Message
                {
                    Id = 100,
                    ConversationId = conversationId,
                    RoleId = 1,
                    Author = MessageAuthor.Assistant,
                    Content = "已进入场景。"
                }
            }));
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class EmptyHistoryService : IChatHistoryService
    {
        public Task<Conversation?> GetConversationAsync(int conversationId, CancellationToken ct = default) =>
            Task.FromResult<Conversation?>(null);
        public Task<IReadOnlyList<Message>> GetMessagesAsync(int conversationId, int limit = 1000, CancellationToken ct = default, int? beforeId = null) =>
            Task.FromResult<IReadOnlyList<Message>>(Array.Empty<Message>());
        public Task<IReadOnlyList<ConversationMember>> GetMembersAsync(int conversationId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ConversationMember>>(Array.Empty<ConversationMember>());

        public Task<IReadOnlyList<Conversation>> GetConversationsAsync(int? roleId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Conversation> CreateConversationAsync(int roleId, string? title = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Conversation> CreateGroupConversationAsync(string title, IReadOnlyList<int> memberRoleIds, string? avatar = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Message> AddMessageAsync(Message message, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteMessageAsync(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> DeleteMessagesFromAsync(int conversationId, int messageIdInclusive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RenameConversationAsync(int conversationId, string title, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetConversationPinnedAsync(int conversationId, bool pinned, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteConversationAsync(int conversationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Message>> SearchAsync(string keyword, int? conversationId = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class EmptyKnowledgeService : IKnowledgeService
    {
        public Task<KnowledgeRetrievalResult> RetrieveAsync(KnowledgeRetrievalRequest request, CancellationToken ct = default) =>
            Task.FromResult(KnowledgeRetrievalResult.NoRelevantMatch());
        public Task<IReadOnlyList<KnowledgeDocument>> ListDocumentsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeDocument>> ListDocumentsByGroupAsync(int? groupId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<KnowledgeDocument?> GetDocumentAsync(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<KnowledgeDocument> ImportAsync(string filePath, IProgress<(int done, int total)>? progress = null, CancellationToken ct = default, int? groupId = null) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeDocument>> ImportFilesAsync(IReadOnlyList<string> filePaths, IProgress<KnowledgeImportProgress>? progress = null, CancellationToken ct = default, int? groupId = null) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeDocument>> ImportDirectoryAsync(string directoryPath, bool recursive, IProgress<(int doneFiles, int totalFiles, string currentFile)>? progress = null, CancellationToken ct = default, int? groupId = null) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeDocument>> ImportDirectoriesAsync(IReadOnlyList<string> directoryPaths, bool recursive, IProgress<KnowledgeImportProgress>? progress = null, CancellationToken ct = default, int? groupId = null) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeChunk>> GetChunksAsync(int documentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateImageMetadataAsync(int documentId, string description, string tags, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<KnowledgeDocument> RegenerateImageDescriptionAsync(int documentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeDocument>> RegenerateImageDescriptionsAsync(IReadOnlyCollection<int> documentIds, IProgress<KnowledgeImportProgress>? progress = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MessageAttachment>> CreateMessageAttachmentSnapshotsAsync(IReadOnlyCollection<int> imageDocumentIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> CreateRoleAvatarDataUriAsync(int imageDocumentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> CreateRoleAvatarDataUriFromFileAsync(string imagePath, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeImageHit>> FindRoleAvatarCandidatesAsync(string roleName, IReadOnlyCollection<int> allowedGroupIds, int maxResults = 20, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteDocumentAsync(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeGroup>> ListGroupsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<KnowledgeGroup> CreateGroupAsync(string name, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RenameGroupAsync(int id, string newName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteGroupAsync(int id, bool deleteDocuments, CancellationToken ct = default) => throw new NotSupportedException();
        public Task MoveDocumentAsync(int documentId, int? groupId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteDocumentsAsync(IReadOnlyList<int> documentIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task MoveDocumentsAsync(IReadOnlyList<int> documentIds, int? groupId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class SequenceChatService(params ChatMessageContent[] replies) : IChatCompletionService
    {
        private int _index;

        public IReadOnlyDictionary<string, object?> Attributes => new Dictionary<string, object?>();

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default)
        {
            var content = replies[Math.Min(_index++, replies.Length - 1)];
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>(new[] { content });
        }

        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
