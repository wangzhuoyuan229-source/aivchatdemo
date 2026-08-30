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

/// <summary>
/// Opt-in read-only live probe. Set CHATAPP_RUN_LIVE_SCENE_TEST=1 and
/// CHATAPP_LIVE_SETTINGS_DB to an existing local settings database.
/// The test never writes that database and never prints credentials.
/// </summary>
public sealed class LiveSceneApiTests
{
    [Fact]
    public async Task ConfiguredModelHandlesSceneRoutingAndLongFormRoleplay()
    {
        if (Environment.GetEnvironmentVariable("CHATAPP_RUN_LIVE_SCENE_TEST") != "1") return;
        var settings = await LoadLiveSettingsAsync();

        var kernel = KernelFactory.Build(settings);
        var chat = kernel.GetRequiredService<IChatCompletionService>();
        var directorHistory = new ChatHistory(
            "你是场景调度器，只输出JSON：action, enteringRoleIds, leavingRoleIds, targetRoleIds, location, reason, summary。" +
            "只有角色实际来到当前时空才open；括号内注视决定targetRoleIds。");
        directorHistory.AddUserMessage(
            "主角色1凯尔希，候选2阿米娅、3缪尔赛思。用户扮演博士。" +
            "当前在会议室，用户说：（门打开，阿米娅抱着文件走进来。我看向阿米娅）");
        var directorReply = await chat.GetChatMessageContentAsync(directorHistory,
            KernelFactory.CreateChatExecutionSettings(settings, 0.1), kernel);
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

    [Fact]
    public async Task ConfiguredModelCreatesAndRetiresGroundedTemporaryRoleInIsolatedDatabase()
    {
        if (Environment.GetEnvironmentVariable("CHATAPP_RUN_LIVE_SCENE_TEST") != "1") return;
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

            var decision = await director.AnalyzePrivateAsync(parent, mainRole, triggerText);

            Assert.Equal(SceneAction.Open, decision.Action);
            var temporaryRole = Assert.Single(
                await roles.GetAllIncludingHiddenAsync(),
                role => role.IsHiddenSceneRole);
            Assert.Equal("阿米娅", temporaryRole.Name);
            Assert.Contains(temporaryRole.Id, decision.EnteringRoleIds);
            Assert.Contains(temporaryRole.Id, decision.TargetRoleIds);
            Assert.Equal(new[] { group.Id }, await roles.GetKnowledgeGroupIdsAsync(temporaryRole.Id));

            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                mainRole.Id,
                [(temporaryRole.Id, SceneParticipantSource.AiIntroduced)],
                trigger.Id,
                decision.Location,
                SceneName: decision.SceneName));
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
                runtime);
            var liveTurn = await groupChat.SendAsync(
                scene.Id,
                triggerText,
                mentionedRoleIds: [temporaryRole.Id],
                persistUserMessage: false);
            var liveReply = Assert.Single(liveTurn.Messages);
            Assert.Equal(temporaryRole.Id, liveReply.RoleId);
            Assert.Equal("阿米娅", liveReply.SpeakerNameSnapshot);
            Assert.True(liveReply.Content.Length >= 20, "真实临时角色回复过短。");
            Assert.DoesNotContain("加入群聊", liveReply.Content);
            Assert.DoesNotContain("角色登场", liveReply.Content);

            var transitionTurn = await groupChat.SendAsync(
                scene.Id,
                "和阿米娅一起去休息室。",
                mentionedRoleIds: [temporaryRole.Id]);
            Assert.NotNull(transitionTurn.NavigateToConversationId);
            Assert.NotEqual(scene.Id, transitionTurn.NavigateToConversationId);
            Assert.Null(await history.GetConversationAsync(scene.Id));
            scene = (await history.GetConversationAsync(transitionTurn.NavigateToConversationId!.Value))!;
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
