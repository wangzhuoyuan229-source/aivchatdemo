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

public sealed class KnowledgeNameSceneTests
{
    [Fact]
    public async Task UserTypoResolvesExistingRoleAndDeduplicatesCanonicalName()
    {
        await using var fixture = await Fixture.CreateAsync(existingNames: ["逻各斯"]);

        var resolution = await fixture.Resolver.ResolveAsync(
            fixture.MainRole, ["罗格斯", "逻各斯"], SceneDecisionAuthor.User);
        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, "罗格斯走进来。我看向罗格斯。");

        var role = Assert.Single(resolution.Resolved);
        Assert.Equal(20, role.ExistingRoleId);
        Assert.Equal("逻各斯", role.Name);
        Assert.Empty(resolution.Unresolved);
        Assert.Equal(SceneRoutingAction.OpenAutoScene, plan.Routing);
        Assert.Equal(20, Assert.Single(plan.EnteringRoles).ExistingRoleId);
        Assert.Equal(20, Assert.Single(plan.AddressedRoles).ExistingRoleId);
        Assert.Equal(2, (await fixture.Roles.GetAllIncludingHiddenAsync()).Count);
    }

    [Theory]
    [InlineData(false, SceneDecisionAuthor.User)]
    [InlineData(true, SceneDecisionAuthor.User)]
    [InlineData(false, SceneDecisionAuthor.Assistant)]
    [InlineData(true, SceneDecisionAuthor.Assistant)]
    public async Task ModelCannotAttachAnUnmentionedRoleIdToADifferentGroundedName(
        bool activeScene, SceneDecisionAuthor author)
    {
        var model = new GuessingDirectorModel();
        await using var fixture = await Fixture.CreateAsync(
            existingNames: ["档案员", "阿米娅"], boundNames: ["逻各斯"], model: model);
        var conversation = activeScene
            ? await fixture.Lifecycle.OpenAsync(new SceneOpenRequest(
                fixture.Parent.Id, fixture.MainRole.Id, [(21, SceneParticipantSource.UserIntroduced)], 0, "办公室"))
            : fixture.Parent;
        var input = author == SceneDecisionAuthor.User ? "今天开会，罗格斯走进来。" : "今天开会，逻各斯走进来。";

        var plan = activeScene
            ? await fixture.Director.PlanSceneAsync(conversation, input, author)
            : await fixture.Director.PlanPrivateAsync(conversation, fixture.MainRole, input, author);

        Assert.True(model.Calls > 0);
        var entered = Assert.Single(plan.EnteringRoles);
        Assert.Equal("逻各斯", entered.Name);
        Assert.True(entered.RequiresMaterialization);
        Assert.Null(entered.ExistingRoleId);
        Assert.DoesNotContain(plan.AddressedRoles, role => role.ExistingRoleId == 20 || role.Name == "档案员");
        Assert.Equal("逻各斯", Assert.Single(plan.AddressedRoles).Name);
        Assert.Equal(activeScene ? SceneRoutingAction.ContinueAutoScene : SceneRoutingAction.OpenAutoScene, plan.Routing);
    }

    [Theory]
    [InlineData(false, SceneDecisionAuthor.User)]
    [InlineData(true, SceneDecisionAuthor.User)]
    [InlineData(false, SceneDecisionAuthor.Assistant)]
    [InlineData(true, SceneDecisionAuthor.Assistant)]
    public async Task ModelCannotAddUnmentionedExistingOrKnowledgeNamesToEntryOrTargets(
        bool activeScene, SceneDecisionAuthor author)
    {
        var model = new GuessingDirectorModel(includeUnmentionedNames: true);
        await using var fixture = await Fixture.CreateAsync(
            existingNames: ["档案员", "阿米娅"], boundNames: ["逻各斯", "温蒂"], model: model);
        var conversation = activeScene
            ? await fixture.Lifecycle.OpenAsync(new SceneOpenRequest(
                fixture.Parent.Id, fixture.MainRole.Id, [(21, SceneParticipantSource.UserIntroduced)], 0, "办公室"))
            : fixture.Parent;
        var input = author == SceneDecisionAuthor.User ? "今天开会，罗格斯走进来。" : "今天开会，逻各斯走进来。";

        var plan = activeScene
            ? await fixture.Director.PlanSceneAsync(conversation, input, author)
            : await fixture.Director.PlanPrivateAsync(conversation, fixture.MainRole, input, author);

        Assert.True(model.Calls > 0);
        Assert.Equal("逻各斯", Assert.Single(plan.EnteringRoles).Name);
        Assert.Equal("逻各斯", Assert.Single(plan.AddressedRoles).Name);
        Assert.DoesNotContain(plan.EnteringRoles.Concat(plan.AddressedRoles), role =>
            role.Name is "档案员" or "温蒂");
        Assert.Equal(activeScene ? SceneRoutingAction.ContinueAutoScene : SceneRoutingAction.OpenAutoScene, plan.Routing);
    }

    [Fact]
    public async Task UserTypoMaterializesOnlyCanonicalRoleFromBoundKnowledge()
    {
        await using var fixture = await Fixture.CreateAsync(boundNames: ["逻各斯"]);

        var resolution = await fixture.Resolver.ResolveAsync(
            fixture.MainRole, ["罗格斯", "逻各斯"], SceneDecisionAuthor.User);
        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, "罗格斯走进来。");

        Assert.Equal("逻各斯", Assert.Single(resolution.Resolved).Name);
        Assert.Empty(resolution.Unresolved);
        Assert.Equal(SceneRoutingAction.OpenAutoScene, plan.Routing);
        var role = Assert.Single(plan.EnteringRoles);
        Assert.Equal("逻各斯", role.Name);
        Assert.Null(role.ExistingRoleId);
        Assert.True(role.RequiresMaterialization);
        Assert.Equal(new[] { 1 }, role.EvidenceDocumentIds);
        var drafts = await fixture.Resolver.PrepareMaterializationAsync(
            fixture.MainRole, plan.EnteringRoles, SceneParticipantSource.UserIntroduced);
        var scene = await fixture.Lifecycle.OpenAsync(new SceneOpenRequest(
            fixture.Parent.Id, fixture.MainRole.Id, [], 0, "办公室", PendingGuests: drafts));

        var created = Assert.Single(await fixture.Roles.GetAllIncludingHiddenAsync(), item => item.IsHiddenSceneRole);
        Assert.Equal("逻各斯", created.Name);
        Assert.Equal(new[] { 1 }, await fixture.Roles.GetKnowledgeGroupIdsAsync(created.Id));
        Assert.Contains(await fixture.History.GetMembersAsync(scene.Id), member => member.RoleId == created.Id);
    }

    [Fact]
    public async Task SceneTypoAddressesThePresentRoleAndKeepsPresenceEventSemantics()
    {
        await using var fixture = await Fixture.CreateAsync(existingNames: ["逻各斯"]);
        var scene = await fixture.Lifecycle.OpenAsync(new SceneOpenRequest(
            fixture.Parent.Id, fixture.MainRole.Id, [(20, SceneParticipantSource.UserIntroduced)], 0, "办公室"));

        var addressed = await fixture.Director.PlanSceneAsync(scene, "我看向罗格斯。");
        var departed = await fixture.Director.PlanSceneAsync(scene, "罗格斯离开了。");
        var returned = await fixture.Director.PlanSceneAsync(scene, "罗格斯离开了，随后罗格斯回来了。");

        Assert.Equal(20, Assert.Single(addressed.AddressedRoles).ExistingRoleId);
        Assert.Empty(addressed.EnteringRoles);
        Assert.Equal(new[] { 20 }, departed.LeavingRoleIds);
        Assert.Equal(SceneRoutingAction.CloseAutoScene, departed.Routing);
        Assert.Empty(returned.LeavingRoleIds);
        Assert.Equal(SceneRoutingAction.ContinueAutoScene, returned.Routing);
    }

    [Theory]
    [InlineData("不要叫罗格斯过来。")]
    [InlineData("明天去找罗格斯。")]
    [InlineData("旧记录写着“罗格斯走进来”。")]
    public async Task UserTypoDoesNotTurnNonCurrentEventsIntoEntry(string text)
    {
        await using var fixture = await Fixture.CreateAsync(existingNames: ["逻各斯"]);

        var plan = await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole, text);

        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
    }

    [Fact]
    public async Task AssistantTypoDoesNotCreateOrAdmitACanonicalRole()
    {
        await using var fixture = await Fixture.CreateAsync(boundNames: ["逻各斯"]);

        var resolution = await fixture.Resolver.ResolveAsync(
            fixture.MainRole, ["罗格斯"], SceneDecisionAuthor.Assistant);
        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, "罗格斯走进来。", SceneDecisionAuthor.Assistant);

        Assert.Empty(resolution.Resolved);
        Assert.Equal(new[] { "罗格斯" }, resolution.Unresolved);
        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
        Assert.Single(await fixture.Roles.GetAllIncludingHiddenAsync());
    }

    [Fact]
    public async Task UserTypoCannotUseNamesFromUnboundKnowledge()
    {
        await using var fixture = await Fixture.CreateAsync(unboundNames: ["逻各斯"]);

        var resolution = await fixture.Resolver.ResolveAsync(
            fixture.MainRole, ["罗格斯"], SceneDecisionAuthor.User);
        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, "罗格斯走进来。");

        Assert.Empty(resolution.Resolved);
        Assert.Equal(new[] { "罗格斯" }, resolution.Unresolved);
        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
    }

    [Fact]
    public async Task AmbiguousUserTypoDoesNotChooseOrCreateARole()
    {
        await using var fixture = await Fixture.CreateAsync(boundNames: ["逻各斯", "罗格丝"]);

        var resolution = await fixture.Resolver.ResolveAsync(
            fixture.MainRole, ["罗格斯"], SceneDecisionAuthor.User);
        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, "罗格斯走进来。");

        Assert.Empty(resolution.Resolved);
        Assert.Equal(new[] { "罗格斯" }, resolution.Unresolved);
        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
    }

    [Fact]
    public async Task UserTypoDoesNotDiscoverAnUnrelatedHiddenRole()
    {
        await using var fixture = await Fixture.CreateAsync(existingNames: ["逻各斯"]);
        var hidden = (await fixture.Roles.GetAsync(20))!;
        hidden.IsHiddenSceneRole = true;
        await fixture.Roles.UpdateAsync(hidden);
        await fixture.Roles.SetKnowledgeGroupIdsAsync(hidden.Id, [2]);

        var resolution = await fixture.Resolver.ResolveAsync(
            fixture.MainRole, ["罗格斯"], SceneDecisionAuthor.User);
        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, "罗格斯走进来。");

        Assert.Empty(resolution.Resolved);
        Assert.Equal(new[] { "罗格斯" }, resolution.Unresolved);
        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
    }

    [Fact]
    public async Task ExactExistingRoleTakesPriorityOverASimilarKnowledgeName()
    {
        await using var fixture = await Fixture.CreateAsync(
            existingNames: ["罗格斯"], boundNames: ["逻各斯"]);

        var resolution = await fixture.Resolver.ResolveAsync(
            fixture.MainRole, ["罗格斯"], SceneDecisionAuthor.User);
        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, "罗格斯走进来。");

        var role = Assert.Single(resolution.Resolved);
        Assert.Equal(20, role.ExistingRoleId);
        Assert.Equal("罗格斯", role.Name);
        Assert.Equal(20, Assert.Single(plan.EnteringRoles).ExistingRoleId);
        Assert.False(Assert.Single(plan.EnteringRoles).RequiresMaterialization);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AmbiguousUserNameCannotFallBackToTheDirectorModel(bool existingIdentity, bool activeScene)
    {
        var model = new GuessingDirectorModel();
        await using var fixture = await Fixture.CreateAsync(
            existingNames: existingIdentity ? ["逻各斯", "罗格丝", "阿米娅"] : ["阿米娅"],
            boundNames: existingIdentity ? [] : ["逻各斯", "罗格丝"],
            model: model);
        var conversation = activeScene
            ? await fixture.Lifecycle.OpenAsync(new SceneOpenRequest(
                fixture.Parent.Id, fixture.MainRole.Id,
                [(existingIdentity ? 22 : 20, SceneParticipantSource.UserIntroduced)], 0, "办公室"))
            : fixture.Parent;

        var plan = activeScene
            ? await fixture.Director.PlanSceneAsync(conversation, "今天开会，罗格斯走进来。")
            : await fixture.Director.PlanPrivateAsync(conversation, fixture.MainRole, "今天开会，罗格斯走进来。");

        Assert.Equal(0, model.Calls);
        Assert.Equal(activeScene ? SceneRoutingAction.ContinueAutoScene : SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
        Assert.Empty(plan.AddressedRoles);
        Assert.Equal(new[] { "罗格斯" }, plan.UnresolvedRoleNames);
    }

    [Fact]
    public async Task AmbiguousNameStillAllowsAnIndependentExplicitEntryAndMove()
    {
        var model = new GuessingDirectorModel();
        await using var fixture = await Fixture.CreateAsync(
            existingNames: ["阿米娅"], boundNames: ["逻各斯", "罗格丝"], model: model);

        var plan = await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole,
            "我们走进会议室，阿米娅走进来，罗格斯随后走进来。");

        Assert.Equal(0, model.Calls);
        Assert.Equal(SceneRoutingAction.OpenAutoScene, plan.Routing);
        Assert.Equal("会议室", plan.Location);
        Assert.Equal(20, Assert.Single(plan.EnteringRoles).ExistingRoleId);
        Assert.Equal(new[] { "罗格斯" }, plan.UnresolvedRoleNames);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectorCannotReinterpretAnExplicitlyDistinguishedName(bool existingIdentity)
    {
        var model = new GuessingDirectorModel(useUserSpelling: true);
        await using var fixture = await Fixture.CreateAsync(
            existingNames: existingIdentity ? ["逻各斯"] : [], boundNames: ["逻各斯"], model: model);
        const string input = "不是逻各斯，是罗格斯走进来。";

        var plan = await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole, input);

        Assert.True(model.Calls > 0);
        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
        Assert.Empty(plan.AddressedRoles);
        Assert.Equal(new[] { "罗格斯" }, plan.UnresolvedRoleNames);
        Assert.DoesNotContain(await fixture.Roles.GetAllIncludingHiddenAsync(), role => role.IsHiddenSceneRole);
    }

    [Fact]
    public async Task ContextResolutionKeepsCorrectionsWithoutChangingStandaloneAliasResolution()
    {
        await using var fixture = await Fixture.CreateAsync(boundNames: ["逻各斯"]);

        var inContext = await fixture.Resolver.ResolveInContextAsync(
            fixture.MainRole, ["罗格斯"], SceneDecisionAuthor.User, "不是逻各斯，是罗格斯走进来。");
        var standalone = await fixture.Resolver.ResolveAsync(
            fixture.MainRole, ["罗格斯"], SceneDecisionAuthor.User);

        Assert.Empty(inContext.Resolved);
        Assert.Equal(new[] { "罗格斯" }, inContext.Unresolved);
        Assert.Equal("逻各斯", Assert.Single(standalone.Resolved).Name);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"chatapp-name-scenes-{Guid.NewGuid():N}.db");
        public Role MainRole { get; private set; } = null!;
        public Conversation Parent { get; private set; } = null!;
        public RoleService Roles { get; private set; } = null!;
        public ChatHistoryService History { get; private set; } = null!;
        public SceneLifecycleService Lifecycle { get; private set; } = null!;
        public SceneDirectorService Director { get; private set; } = null!;
        public GroundedRoleReferenceResolver Resolver { get; private set; } = null!;

        public static async Task<Fixture> CreateAsync(
            string[]? existingNames = null, string[]? boundNames = null, string[]? unboundNames = null,
            IChatCompletionService? model = null)
        {
            var fixture = new Fixture();
            try
            {
                var factory = new Factory(fixture.path);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    await db.Database.EnsureCreatedAsync();
                    db.Roles.Add(new Role { Id = 10, Name = "凯尔希", UserPersona = "博士" });
                    db.Roles.AddRange((existingNames ?? []).Select((name, index) => new Role { Id = 20 + index, Name = name }));
                    db.KnowledgeGroups.AddRange(
                        new KnowledgeGroup { Id = 1, Name = "绑定资料" },
                        new KnowledgeGroup { Id = 2, Name = "未绑定资料" });
                    db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 10, KnowledgeGroupId = 1 });
                    var documents = (boundNames ?? []).Select(name => (Name: name, GroupId: 1))
                        .Concat((unboundNames ?? []).Select(name => (Name: name, GroupId: 2)))
                        .Select((item, index) => new KnowledgeDocument
                        {
                            Id = index + 1,
                            GroupId = item.GroupId,
                            Title = item.Name + "角色资料",
                            FileName = item.Name + ".md",
                            FileType = "md"
                        }).ToList();
                    db.KnowledgeDocuments.AddRange(documents);
                    db.KnowledgeChunks.AddRange(documents.Select(document => new KnowledgeChunk
                    {
                        DocumentId = document.Id,
                        ChunkIndex = 0,
                        ExternalId = $"knowledge:{document.Id}:0",
                        Content = $"{Path.GetFileNameWithoutExtension(document.FileName)}是罗德岛干员。"
                    }));
                    await db.SaveChangesAsync();
                }

                fixture.Roles = new RoleService(factory, NullLogger<RoleService>.Instance);
                fixture.History = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
                fixture.Lifecycle = new SceneLifecycleService(factory);
                fixture.MainRole = (await fixture.Roles.GetAsync(10))!;
                fixture.Parent = await fixture.History.CreateConversationAsync(10);
                fixture.Parent = await fixture.History.UpdatePrivateSceneAsync(fixture.Parent.Id, "资料核对", "办公室");
                var vectors = new SqliteVectorStore(
                    NullLogger<SqliteVectorStore>.Instance, $"Data Source={fixture.path};Pooling=False");
                var knowledge = new KnowledgeService(factory, new ZeroEmbedding(), vectors, NullLogger<KnowledgeService>.Instance);
                fixture.Resolver = new GroundedRoleReferenceResolver(fixture.Roles, knowledge);
                fixture.Director = model is null
                    ? new SceneDirectorService(new EmptyConfiguration(), fixture.History,
                        fixture.Roles, knowledge, NullLogger<SceneDirectorService>.Instance, fixture.Resolver)
                    : new SceneDirectorService(new EmptyConfiguration(configured: true), fixture.History,
                        fixture.Roles, knowledge, NullLogger<SceneDirectorService>.Instance, _ => (new Kernel(), model));
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public ValueTask DisposeAsync()
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Factory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class ZeroEmbedding : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) => Task.FromResult(new[] { 0f, 0f });
        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0f, 0f }).ToArray());
    }

    private sealed class EmptyConfiguration(bool configured = false) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(configured
            ? new AiSettings { ApiKey = "test-key", ChatModel = "test-model", EnableKnowledgeBase = false }
            : new AiSettings());
        public Task SaveAsync(AiSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class GuessingDirectorModel(bool useUserSpelling = false,
        bool includeUnmentionedNames = false) : IChatCompletionService
    {
        public int Calls { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
            [
                new ChatMessageContent(AuthorRole.Assistant,
                    includeUnmentionedNames
                        ? """{"action":"open","enteringRoleIds":[],"enteringRoleNames":["逻各斯","档案员"],"enteringKnowledgeRoleNames":["温蒂"],"leavingRoleIds":[],"targetRoleIds":[],"location":"办公室","sceneName":"会议讨论","reason":"猜测参加会议的人物"}"""
                        : useUserSpelling
                        ? """{"action":"open","enteringRoleIds":[],"enteringRoleNames":["罗格斯"],"leavingRoleIds":[],"targetRoleIds":[],"location":"办公室","sceneName":"会议讨论","reason":"按用户称呼引入角色"}"""
                        : """{"action":"open","enteringRoleIds":[20],"enteringRoleNames":["逻各斯"],"leavingRoleIds":[],"targetRoleIds":[20],"location":"办公室","sceneName":"会议讨论","reason":"猜测用户称呼"}""")
            ]);
        }

        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
