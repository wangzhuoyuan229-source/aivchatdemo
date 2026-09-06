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

/// <summary>
/// Opt-in read-only live probe. Set CHATAPP_RUN_LIVE_SCENE_TEST=1 and
/// CHATAPP_LIVE_SETTINGS_DB to an existing local settings database.
/// The test never writes that database and never prints credentials.
/// </summary>
public sealed class LiveSceneApiTests
{
    [LiveFact("CHATAPP_RUN_LIVE_SCENE_TEST")]
    public async Task FirstGreetingUsesRealApiAndReportsStreamingBeforeCompletion()
    {
        var settings = await LoadLiveSettingsAsync();
        var tempRoot = Path.Combine(Path.GetTempPath(), $"chatapp-live-greeting-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(tempRoot, "greeting.db");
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
            var knowledge = new KnowledgeService(
                factory,
                new OpenAIEmbeddingService(configuration, NullLogger<OpenAIEmbeddingService>.Instance),
                vectors,
                NullLogger<KnowledgeService>.Instance);
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance, vectors);
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var role = await roles.CreateAsync(new Role
            {
                Name = "凯尔希",
                UserPersona = "博士",
                Background = "你正在办公室开始一天的工作。",
                PromptTemplateVersion = Role.CurrentPromptTemplateVersion
            });
            var conversation = await history.CreateConversationAsync(role.Id, "首次问候验收");
            using var services = new ServiceCollection().BuildServiceProvider();
            var chat = new ChatOrchestrator(
                configuration,
                history,
                roles,
                new NoopMemoryService(),
                knowledge,
                services,
                NullLogger<ChatOrchestrator>.Instance);
            var progress = new CapturingProgress();

            var greeting = await chat.GreetAsync(conversation.Id, progress);

            Assert.NotEmpty(progress.Deltas);
            Assert.False(string.IsNullOrWhiteSpace(greeting.Content));
            Assert.Equal(greeting.Content.Trim(), string.Concat(progress.Deltas).Trim());
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [LiveFact("CHATAPP_RUN_LIVE_SCENE_TEST")]
    public async Task ConfiguredModelHandlesSceneRoutingAndLongFormRoleplay()
    {
        var settings = await LoadLiveSettingsAsync();

        var (kernel, chat) = ChatKernelProvider.Shared.GetRuntime(settings);
        var directorHistory = new ChatHistory(
            "你是场景调度器，只输出JSON：action, enteringRoleIds, leavingRoleIds, targetRoleIds, location, reason, summary。" +
            "只有角色实际来到当前时空才open；括号内注视决定targetRoleIds。");
        directorHistory.AddUserMessage(
            "主角色1凯尔希，候选2阿米娅、3缪尔赛思。用户扮演博士。" +
            "当前在会议室，用户说：（门打开，阿米娅抱着文件走进来。我看向阿米娅）");
        var directorReply = await chat.GetChatMessageContentAsync(directorHistory,
            KernelFactory.CreateUtilityExecutionSettings(settings, 0.1, maxTokens: 400), kernel);
        var decision = SceneDirectorService.ParseDecision(directorReply.Content, false);
        Assert.True(decision?.Action == SceneAction.Open,
            $"导演输出未识别为 open：{directorReply.Content}");
        Assert.Contains(2, decision.EnteringRoleIds);
        Assert.Contains(2, decision.TargetRoleIds);

        var roleplayHistory = new ChatHistory(
            "你正在进行中文角色扮演。用户扮演博士，凯尔希是主角色，阿米娅刚进入会议室。" +
            "镜头聚焦博士；合理描写博士可观察到的动作和处境，但不替博士说话或决定。" +
            "让凯尔希和阿米娅保持不同立场并自然互动，适量环境动作描写，一次回复多句话；" +
            "推进文件审批和下午体检工作，同时自然提及吃饭或休息。最后给博士开放式行动入口。");
        roleplayHistory.AddUserMessage("（博士放下笔，看向她们两人）情况怎么样？");
        var roleplayReply = await chat.GetChatMessageContentAsync(roleplayHistory,
            KernelFactory.CreateChatExecutionSettings(settings, settings.ChatTemperature), kernel);
        var content = roleplayReply.Content?.Trim() ?? string.Empty;
        Assert.True(content.Length >= 120, "真实模型回复过短，未达到多角色场景的最低验证长度。");
        Assert.Contains("凯尔希", content);
        Assert.Contains("阿米娅", content);
    }

    [LiveFact("CHATAPP_RUN_LIVE_SCENE_TEST")]
    public async Task ConfiguredModelCreatesAndRetiresGroundedTemporaryRoleInIsolatedDatabase()
    {
        var settings = await LoadLiveSettingsAsync();
        Assert.False(string.IsNullOrWhiteSpace(settings.ResolveEmbeddingApiKey()), "本机设置未配置 Embedding API Key。");
        Assert.False(string.IsNullOrWhiteSpace(settings.EmbeddingModel), "本机设置未配置 Embedding 模型。");
        settings.EnableKnowledgeBase = true;
        settings.EnableLongTermMemory = false;
        settings.KnowledgeTopK = 12;
        settings.KnowledgeMinScore = 0;
        settings.KnowledgeContextCharBudget = 8000;
        settings.GroupChat.MaxSpeakersPerTurn = 1;

        var tempRoot = Path.Combine(Path.GetTempPath(), $"chatapp-live-scene-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(tempRoot, "scene.db");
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
            var knowledge = new KnowledgeService(
                factory,
                embedding,
                vectors,
                NullLogger<KnowledgeService>.Instance);
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance, vectors);
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var lifecycle = new SceneLifecycleService(factory, vectors, NullLogger<SceneLifecycleService>.Instance);
            var director = new SceneDirectorService(
                configuration,
                history,
                roles,
                knowledge,
                NullLogger<SceneDirectorService>.Instance);

            var mainRole = await roles.CreateAsync(new Role
            {
                Name = "凯尔希",
                UserPersona = "博士",
                Description = "罗德岛医疗项目负责人",
                PromptTemplateVersion = Role.CurrentPromptTemplateVersion
            });
            var group = await knowledge.CreateGroupAsync("隔离测试知识");
            await roles.SetKnowledgeGroupIdsAsync(mainRole.Id, [group.Id]);
            var knowledgePath = Path.Combine(tempRoot, "阿米娅角色资料.txt");
            await File.WriteAllTextAsync(knowledgePath,
                "阿米娅是罗德岛行动会议的负责人。她会提前抵达会议室，整理任务地图、巡逻路线和行动文件，并向博士汇报早会安排。\n" +
                "当博士出门参加早会时，阿米娅应当已经在会议室准备资料并自然开始会议。");
            await knowledge.ImportAsync(knowledgePath, groupId: group.Id);

            var parent = await history.CreateConversationAsync(mainRole.Id, "凯尔希私聊");
            var runtime = new StoryRuntimeService(factory);
            await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id,
                RoleId = mainRole.Id,
                Author = MessageAuthor.Assistant,
                Content = "明早需要参加行动会议，负责人会提前准备任务地图。",
                SpeakerNameSnapshot = mainRole.Name
            });
            var triggerText = "（出门开早会）";
            var dialogueTurn = await runtime.StartTurnAsync(parent.Id);
            var trigger = await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id,
                RoleId = mainRole.Id,
                Author = MessageAuthor.User,
                Content = triggerText,
                DialogueTurnId = dialogueTurn.Id
            });
            await runtime.AttachUserMessageAsync(dialogueTurn.Id, trigger.Id);
            await runtime.ApplyTimeCueAsync(dialogueTurn.Id, triggerText);

            var resolver = new GroundedRoleReferenceResolver(roles, knowledge);
            var plan = await director.PlanPrivateAsync(parent, mainRole, triggerText);

            Assert.Equal(SceneRoutingAction.OpenAutoScene, plan.Routing);
            var pendingRole = Assert.Single(plan.EnteringRoles);
            Assert.Equal("阿米娅", pendingRole.Name);
            Assert.True(pendingRole.RequiresMaterialization);
            Assert.DoesNotContain(
                await roles.GetAllIncludingHiddenAsync(),
                role => role.IsHiddenSceneRole);
            var drafts = await resolver.PrepareMaterializationAsync(
                mainRole,
                plan.EnteringRoles,
                SceneParticipantSource.AiIntroduced);

            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                mainRole.Id,
                Array.Empty<(int RoleId, SceneParticipantSource Source)>(),
                trigger.Id,
                plan.Location,
                SceneName: plan.SceneName,
                PendingGuests: drafts));
            var temporaryRole = Assert.Single(
                await roles.GetAllIncludingHiddenAsync(),
                role => role.IsHiddenSceneRole);
            Assert.Equal("阿米娅", temporaryRole.Name);
            Assert.Equal(new[] { group.Id }, await roles.GetKnowledgeGroupIdsAsync(temporaryRole.Id));
            Assert.Contains("Day 0 · AM", scene.Title);
            Assert.Contains("凯尔希", scene.Title);
            Assert.Contains("阿米娅", scene.Title);
            var groupChat = new GroupChatOrchestrator(
                configuration,
                history,
                roles,
                new NoopMemoryService(),
                knowledge,
                director,
                lifecycle,
                NullLogger<GroupChatOrchestrator>.Instance,
                runtime,
                resolver);
            var liveTurn = await groupChat.SendAsync(
                scene.Id,
                triggerText,
                mentionedRoleIds: [temporaryRole.Id],
                persistUserMessage: false,
                confirmSceneOpenAsync: (_, _) => Task.FromResult(true));
            var liveReply = Assert.Single(liveTurn.Messages);
            Assert.Equal(temporaryRole.Id, liveReply.RoleId);
            Assert.Equal("阿米娅", liveReply.SpeakerNameSnapshot);
            Assert.True(liveReply.Content.Length >= 20, "真实临时角色回复过短。");
            Assert.DoesNotContain("加入群聊", liveReply.Content);
            Assert.DoesNotContain("角色登场", liveReply.Content);

            var secondKnowledgePath = Path.Combine(tempRoot, "阿维纳角色资料.txt");
            await File.WriteAllTextAsync(secondKnowledgePath,
                "阿维纳负责基建部会议记录、设备排期与材料核对。她进入会议室后会同凯尔希、阿米娅一起向博士说明判断。\n" +
                "阿维纳的职责与身份在罗德岛基建部档案中有明确记录。");
            await knowledge.ImportAsync(secondKnowledgePath, groupId: group.Id);
            var expandedTurn = await groupChat.SendAsync(
                scene.Id,
                "阿维纳走进会议室。我看向凯尔希、阿米娅和阿维纳，请你们分别告诉我判断。",
                confirmSceneOpenAsync: (_, _) => Task.FromResult(true));
            Assert.NotNull(expandedTurn.Presentation);
            Assert.Equal(
                ["凯尔希", "阿米娅", "阿维纳"],
                expandedTurn.Presentation!.Participants.Select(participant => participant.Name));
            Assert.Equal(3, expandedTurn.Messages.Count);
            var expandedSpeakers = expandedTurn.Messages
                .Select(message => message.SpeakerNameSnapshot)
                .ToHashSet();
            Assert.Equal(3, expandedSpeakers.Count);
            Assert.Contains("凯尔希", expandedSpeakers);
            Assert.Contains("阿米娅", expandedSpeakers);
            Assert.Contains("阿维纳", expandedSpeakers);

            var transitionTurn = await groupChat.SendAsync(
                scene.Id,
                "和阿米娅一起去休息室。",
                mentionedRoleIds: [temporaryRole.Id],
                confirmSceneOpenAsync: (_, _) => Task.FromResult(true));
            Assert.Null(transitionTurn.NavigateToConversationId);
            Assert.NotNull(transitionTurn.Presentation);
            Assert.Equal(scene.Id, transitionTurn.Presentation!.ConversationId);
            scene = (await history.GetConversationAsync(scene.Id))!;
            Assert.Equal("休息室", scene.SceneLocation);
            Assert.Contains("阿米娅", scene.Title);
            Assert.Contains(
                await history.GetMessagesAsync(scene.Id),
                message => message.Author == MessageAuthor.User && message.Content.Contains("去休息室"));

            await lifecycle.RemoveParticipantAsync(scene.Id, temporaryRole.Id);
            Assert.NotNull(await roles.GetAsync(temporaryRole.Id));
            Assert.DoesNotContain("阿米娅", (await history.GetConversationAsync(scene.Id))!.Title);
            await lifecycle.AddParticipantAsync(scene.Id, temporaryRole.Id, SceneParticipantSource.AiIntroduced);
            Assert.Single(
                await roles.GetAllIncludingHiddenAsync(),
                role => role.Id == temporaryRole.Id && role.IsHiddenSceneRole);
            Assert.Contains("阿米娅", (await history.GetConversationAsync(scene.Id))!.Title);
            await lifecycle.RemoveParticipantAsync(scene.Id, temporaryRole.Id);
            Assert.NotNull(await roles.GetAsync(mainRole.Id));
            await lifecycle.CloseAsync(scene.Id, "阿米娅完成早会准备后离场。", "早会结束");
            Assert.Null(await history.GetConversationAsync(scene.Id));
            Assert.Null(await roles.GetAsync(temporaryRole.Id));
            Assert.NotNull(await roles.GetAsync(mainRole.Id));
            var mergedReply = Assert.Single(
                await history.GetMessagesAsync(parent.Id),
                message => message.Id == liveReply.Id);
            Assert.Equal("阿米娅", mergedReply.SpeakerNameSnapshot);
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

    private sealed class CapturingProgress : IProgress<string>
    {
        public List<string> Deltas { get; } = new();
        public void Report(string value) => Deltas.Add(value);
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

    private sealed class NoopMemoryService : IMemoryService
    {
        public Task<MemoryReplyContext> PrepareForReplyAsync(
            int conversationId,
            int roleId,
            string query,
            CancellationToken ct = default) =>
            Task.FromResult(new MemoryReplyContext(Array.Empty<VectorSearchHit>(), string.Empty));
        public Task RememberAsync(int sourceRoleId, int? conversationId, string content, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task ProcessConversationAsync(int conversationId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchHit>>(Array.Empty<VectorSearchHit>());
        public Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MemoryEntry>>(Array.Empty<MemoryEntry>());
        public Task UpdateAsync(int memoryId, string content, CancellationToken ct = default) => Task.CompletedTask;
        public Task ForgetAsync(int memoryId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken ct = default) => Task.CompletedTask;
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
