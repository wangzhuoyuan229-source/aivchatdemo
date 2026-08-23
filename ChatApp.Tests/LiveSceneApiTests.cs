using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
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
        var settingsPath = Environment.GetEnvironmentVariable("CHATAPP_LIVE_SETTINGS_DB");
        Assert.True(!string.IsNullOrWhiteSpace(settingsPath) && File.Exists(settingsPath), "未提供只读设置库路径。");

        var configuration = new ConfigurationService(new ReadOnlyFactory(settingsPath));
        var settings = await configuration.LoadAsync();
        Assert.False(string.IsNullOrWhiteSpace(settings.ApiKey), "本机设置未配置聊天 API Key。");
        Assert.False(string.IsNullOrWhiteSpace(settings.ChatModel), "本机设置未配置聊天模型。");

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
