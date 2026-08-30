using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Settings;

namespace ChatApp.Tests;

public class KernelFactoryTests
{
    [Fact]
    public void DefaultsPreferDeepSeekV4Flash()
    {
        var settings = new AiSettings();

        Assert.Equal("https://api.siliconflow.cn/v1", settings.ApiBaseUrl);
        Assert.Equal("deepseek-ai/DeepSeek-V4-Flash", settings.ChatModel);
        Assert.Equal("Qwen/Qwen3-Embedding-0.6B", settings.EmbeddingModel);
        Assert.Equal("Qwen/Qwen3-VL-8B-Instruct", settings.VisionModel);
    }

    [Fact]
    public void SiliconFlowDeepSeekV4FlashUsesThinkHigh()
    {
        var settings = new AiSettings();

        var executionSettings = KernelFactory.CreateChatExecutionSettings(settings, 0.65);

        Assert.NotNull(executionSettings.ExtensionData);
        Assert.True(Assert.IsType<bool>(executionSettings.ExtensionData["enable_thinking"]));
        Assert.Equal("high", executionSettings.ReasoningEffort);
    }

    [Theory]
    [InlineData("https://api.deepseek.com/v1", "deepseek-v4-flash")]
    [InlineData("https://api.siliconflow.cn/v1", "Qwen/Qwen3-32B")]
    public void ProviderSpecificThinkingFlagIsNotSentToOtherModels(string endpoint, string model)
    {
        var settings = new AiSettings { ApiBaseUrl = endpoint, ChatModel = model };

        var executionSettings = KernelFactory.CreateChatExecutionSettings(settings, 0.65);

        Assert.True(executionSettings.ExtensionData is null ||
                    !executionSettings.ExtensionData.ContainsKey("enable_thinking"));
    }

    [Fact]
    public void HostedEndpointIsNormalizedToV1()
    {
        var endpoint = KernelFactory.NormalizeEndpoint("https://api.deepseek.com");

        Assert.Equal("https://api.deepseek.com/v1", endpoint.ToString().TrimEnd('/'));
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080/v1")]
    [InlineData("https://localhost:8080/v1")]
    [InlineData("https://192.168.1.20/v1")]
    [InlineData("https://10.0.0.5/v1")]
    [InlineData("https://model-server.local/v1")]
    public void LocalAndPrivateEndpointsAreRejected(string endpoint)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => KernelFactory.NormalizeEndpoint(endpoint));

        Assert.Contains("不支持", ex.Message);
    }

    [Fact]
    public void EmbeddingEndpointAndKeyCanUseAnIndependentHostedApi()
    {
        var settings = new AiSettings
        {
            UseUnifiedApi = false,
            ApiBaseUrl = "https://api.deepseek.com/v1",
            ApiKey = "deepseek-secret",
            EmbeddingApiBaseUrl = "https://embedding.example.test/openai/v1/",
            EmbeddingApiKey = "embedding-secret"
        };

        Assert.Equal(
            "https://embedding.example.test/openai/v1",
            KernelFactory.ResolveEmbeddingEndpoint(settings).ToString().TrimEnd('/'));
        Assert.Equal("embedding-secret", KernelFactory.ResolveEmbeddingApiKey(settings));
    }

    [Fact]
    public void EmbeddingInputsAreSplitIntoProviderCompatibleBatches()
    {
        var inputs = Enumerable.Range(0, 25).Select(index => $"chunk-{index}").ToArray();

        var batches = OpenAIEmbeddingService.CreateBatches(
            inputs,
            OpenAIEmbeddingService.MaxInputsPerRequest);

        Assert.Equal(3, batches.Count);
        Assert.Equal(new[] { 10, 10, 5 }, batches.Select(batch => batch.Texts.Count));
        Assert.Equal(new[] { 0, 10, 20 }, batches.Select(batch => batch.Offset));
        Assert.Equal(inputs, batches.SelectMany(batch => batch.Texts));
    }

    [Fact]
    public void LegacyLocalSettingsMigrateWithoutReusingPlaceholderKey()
    {
        var settings = new AiSettings
        {
            ApiBaseUrl = "http://127.0.0.1:8080/v1",
            ApiKey = "local",
            ChatModel = "default_model",
            EmbeddingModel = "local-embedding",
            EnableKnowledgeBase = true,
            EnableLongTermMemory = true
        };

        Assert.True(settings.MigrateToRemoteApiOnly());
        Assert.Equal(AiSettings.DefaultApiBaseUrl, settings.ApiBaseUrl);
        Assert.Equal(AiSettings.DefaultChatModel, settings.ChatModel);
        Assert.Empty(settings.ApiKey);
        Assert.Empty(settings.EmbeddingModel);
        Assert.False(settings.EnableKnowledgeBase);
        Assert.False(settings.EnableLongTermMemory);
    }

    [Theory]
    [InlineData("deepseek-chat")]
    [InlineData("deepseek-reasoner")]
    public void RetiredDeepSeekAliasesMigrateToV4Flash(string legacyModel)
    {
        var settings = new AiSettings
        {
            ApiBaseUrl = "https://api.deepseek.com/v1",
            ChatModel = legacyModel
        };

        Assert.True(settings.MigrateToRemoteApiOnly());
        Assert.Equal("deepseek-v4-flash", settings.ChatModel);
    }

    [Fact]
    public void ExistingDeepSeekV4FlashSelectionIsNotOverwritten()
    {
        var settings = new AiSettings
        {
            ApiBaseUrl = "https://api.deepseek.com/v1",
            ChatModel = "deepseek-v4-flash",
            EmbeddingModel = string.Empty
        };

        Assert.False(settings.MigrateToRemoteApiOnly());
        Assert.Equal("deepseek-v4-flash", settings.ChatModel);
        Assert.Empty(settings.EmbeddingModel);
    }

    [Fact]
    public void InvalidSiliconFlowDsv4FlashAliasMigratesToSupportedModelId()
    {
        var settings = new AiSettings
        {
            ApiBaseUrl = "https://api.siliconflow.cn/v1",
            ChatModel = "dsv4flash"
        };

        Assert.True(settings.MigrateToRemoteApiOnly());
        Assert.Equal("deepseek-ai/DeepSeek-V4-Flash", settings.ChatModel);
    }

    [Theory]
    [InlineData(ChatThinkingEffort.High, "high", true)]
    [InlineData(ChatThinkingEffort.Medium, "medium", true)]
    [InlineData(ChatThinkingEffort.Low, "low", true)]
    [InlineData(ChatThinkingEffort.Off, null, false)]
    public void MainRolePlayThinkingEffortIsConfigurable(
        ChatThinkingEffort effort,
        string? expectedReasoningEffort,
        bool expectedThinkingEnabled)
    {
        var settings = new AiSettings { ThinkingEffort = effort };

        var executionSettings = KernelFactory.CreateChatExecutionSettings(settings, 0.65);

        Assert.Equal(expectedReasoningEffort, executionSettings.ReasoningEffort);
        Assert.Equal(
            expectedThinkingEnabled,
            Assert.IsType<bool>(executionSettings.ExtensionData!["enable_thinking"]));
    }

    [Fact]
    public void ThinkingEffortOverrideWinsForShortInputs()
    {
        var settings = new AiSettings { ThinkingEffort = ChatThinkingEffort.High };

        var executionSettings = KernelFactory.CreateChatExecutionSettings(
            settings,
            0.65,
            thinkingEffortOverride: ChatThinkingEffort.Low);

        Assert.Equal("low", executionSettings.ReasoningEffort);
        Assert.True(Assert.IsType<bool>(executionSettings.ExtensionData!["enable_thinking"]));
    }

    [Fact]
    public void ConciseResponseStyleCapsMainReplyTokens()
    {
        var settings = new AiSettings { ResponseStyle = ChatResponseStyle.Concise };

        var executionSettings = KernelFactory.CreateChatExecutionSettings(settings, 0.65);

        Assert.Equal(600, executionSettings.MaxTokens);
    }

    [Fact]
    public void ImmersiveResponseStyleKeepsDefaultTokenBehavior()
    {
        var settings = new AiSettings { ResponseStyle = ChatResponseStyle.Immersive };

        var executionSettings = KernelFactory.CreateChatExecutionSettings(settings, 0.65);

        Assert.Null(executionSettings.MaxTokens);
    }
}
