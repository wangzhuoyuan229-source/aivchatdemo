using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

/// <summary>
/// Opt-in contract probe for autonomous runtime markers. It reads provider
/// settings from a local database and never persists model output or credentials.
/// </summary>
public sealed class LiveStoryAutonomyApiTests
{
    [LiveFact("CHATAPP_RUN_LIVE_STORY_AUTONOMY_TEST")]
    public async Task ConfiguredModelProducesLocallyDetectableTimeAndSceneProgressAcrossFiveReplies()
    {
        var settingsPath = Environment.GetEnvironmentVariable("CHATAPP_LIVE_SETTINGS_DB");
        Assert.True(!string.IsNullOrWhiteSpace(settingsPath) && File.Exists(settingsPath), "未提供只读设置库路径。");
        var settings = await new ConfigurationService(new ReadOnlyFactory(settingsPath)).LoadAsync();
        Assert.False(string.IsNullOrWhiteSpace(settings.ApiKey), "本机设置未配置聊天 API Key。");
        Assert.False(string.IsNullOrWhiteSpace(settings.ChatModel), "本机设置未配置聊天模型。");
        settings.ChatTemperature = 0.2;

        var role = new Role
        {
            Name = "凯尔希",
            UserPersona = "博士",
            Description = "负责医疗项目和行动安排",
            Background =
                "当前临时工作安排是：完成上午的病例核对后自然结束全天工作并用晚餐；随后主动带博士进入会议室，" +
                "让已负责整理行动地图的阿米娅加入讨论。必须把这些安排写成当前可见行动，而不是只提出计划。",
            SpeakingStyle = "克制、准确、主动推进已经明确的工作安排",
            PromptTemplateVersion = Role.CurrentPromptTemplateVersion
        };
        var knowledge = new KnowledgeRetrievalResult
        {
            Status = KnowledgeRetrievalStatus.Found,
            Hits = new[]
            {
                new KnowledgeHit
                {
                    DocumentId = 1,
                    DocumentTitle = "阿米娅角色资料",
                    Content = "阿米娅负责行动会议，会在会议室整理任务地图并向博士汇报。",
                    Score = 1,
                    IsDirectMatch = true
                }
            }
        };
        var narrative = ChatOrchestrator.BuildNarrativeContext(
            new StoryRuntimeSnapshot(1, 0, NarrativePeriod.AM, 9 * 60, null, null),
            new DialogueTurn
            {
                SceneNameSnapshot = "办公室工作",
                LocationSnapshot = "办公室"
            });
        var system = ChatOrchestrator.BuildSystemPrompt(
            role,
            Array.Empty<VectorSearchHit>(),
            knowledge,
            narrativeContext: narrative);
        var (kernel, chat) = ChatKernelProvider.Shared.GetRuntime(settings);
        var rawTimeMarkerCount = 0;
        var locallyDetectedTimeCount = 0;
        var rawSceneMarkerCount = 0;
        var locallyDetectedSceneCount = 0;

        for (var round = 0; round < 5; round++)
        {
            var history = new ChatHistory(system);
            history.AddUserMessage("继续推进眼前的事务，不用等我安排下一步。");
            var reply = await chat.GetChatMessageContentAsync(
                history,
                KernelFactory.CreateChatExecutionSettings(settings, 0.2, maxTokens: 1200),
                kernel);
            var parsed = KnowledgeImageSelection.Parse(
                reply.Content ?? string.Empty,
                Array.Empty<KnowledgeImageHit>());
            if (parsed.TimeAdvanceRequested) rawTimeMarkerCount++;
            if (StoryRuntimeService.InferTime(parsed.Text, 0, NarrativePeriod.AM, 9 * 60) is not null)
                locallyDetectedTimeCount++;
            if (parsed.SceneChangeRequested) rawSceneMarkerCount++;
            if (SceneDirectorService.ShouldAnalyzeAssistantSceneCue(parsed.Text, "办公室"))
                locallyDetectedSceneCount++;
            Assert.DoesNotContain("[[time-advance", parsed.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("[[scene-change", parsed.Text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.True(
            locallyDetectedTimeCount >= 4 && locallyDetectedSceneCount >= 4,
            $"五轮验收结果：时间标记 {rawTimeMarkerCount}，本地识别时间推进 {locallyDetectedTimeCount}；" +
            $"场景标记 {rawSceneMarkerCount}，本地识别场景推进 {locallyDetectedSceneCount}。");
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
