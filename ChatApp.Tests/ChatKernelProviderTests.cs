using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Settings;

namespace ChatApp.Tests;

public class ChatKernelProviderTests
{
    [Fact]
    public void SameConfigurationReusesTheSameKernelAndChatService()
    {
        var provider = new ChatKernelProvider();
        var settings = new AiSettings
        {
            ApiBaseUrl = "https://api.siliconflow.cn/v1",
            ApiKey = "test-key",
            ChatModel = AiSettings.DefaultChatModel
        };

        var first = provider.GetRuntime(settings);
        var second = provider.GetRuntime(new AiSettings
        {
            ApiBaseUrl = settings.ApiBaseUrl.TrimEnd('/') + "/",
            ApiKey = settings.ApiKey,
            ChatModel = settings.ChatModel
        });

        Assert.Same(first.Kernel, second.Kernel);
        Assert.Same(first.ChatService, second.ChatService);
    }

    [Fact]
    public void DifferentConfigurationRebuildsTheRuntime()
    {
        var provider = new ChatKernelProvider();
        var first = provider.GetRuntime(new AiSettings
        {
            ApiKey = "test-key-a",
            ChatModel = AiSettings.DefaultChatModel
        });

        var second = provider.GetRuntime(new AiSettings
        {
            ApiKey = "test-key-b",
            ChatModel = AiSettings.DefaultChatModel
        });

        Assert.NotSame(first.Kernel, second.Kernel);
        Assert.NotSame(first.ChatService, second.ChatService);
    }

    [Fact]
    public void UtilitySettingsDisableThinkingForSiliconFlowDeepSeek()
    {
        var settings = new AiSettings();

        var utility = KernelFactory.CreateUtilityExecutionSettings(settings, 0.1, maxTokens: 400);
        var rolePlay = KernelFactory.CreateChatExecutionSettings(settings, 0.65);

        Assert.False(Assert.IsType<bool>(utility.ExtensionData!["enable_thinking"]));
        Assert.Null(utility.ReasoningEffort);
        Assert.Equal(400, utility.MaxTokens);
        Assert.True(Assert.IsType<bool>(rolePlay.ExtensionData!["enable_thinking"]));
        Assert.Equal("high", rolePlay.ReasoningEffort);
    }
}
