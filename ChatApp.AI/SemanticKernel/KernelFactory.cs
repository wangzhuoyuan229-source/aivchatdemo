using System.Net.Http;
using System.ClientModel;
using System.ClientModel.Primitives;
using ChatApp.Core.Settings;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using OpenAI;

namespace ChatApp.AI.SemanticKernel;

/// <summary>Builds a Semantic Kernel wired to an OpenAI-compatible endpoint (BYOK).</summary>
public static class KernelFactory
{
    /// <summary>
    /// Builds a kernel with chat completion + text embedding services. Pass a short
    /// <paramref name="requestTimeout"/> for connectivity probes; null keeps the
    /// default five-minute streaming timeout. A caller-supplied
    /// <paramref name="chatHttpClient"/> is reused as-is, enabling connection pooling
    /// across multiple kernels built from the same endpoint.
    /// </summary>
    public static Kernel Build(
        AiSettings settings,
        TimeSpan? requestTimeout = null,
        HttpClient? chatHttpClient = null,
        bool titleRequest = false,
        bool normalizeDeepSeekChatTokens = false)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey))
            throw new InvalidOperationException("API Key 未配置，请先在设置中填写。");
        if (string.IsNullOrWhiteSpace(settings.ChatModel))
            throw new InvalidOperationException("聊天模型未配置。");

        // Defense in depth: legacy databases or callers outside the settings UI
        // must never re-enable local inference by supplying a loopback endpoint.
        var chatClient = chatHttpClient ?? CreateChatHttpClient(settings.ApiBaseUrl, requestTimeout);
        if (chatHttpClient is not null)
        {
            chatHttpClient.BaseAddress ??= NormalizeEndpoint(settings.ApiBaseUrl);
            if (requestTimeout.HasValue)
                chatHttpClient.Timeout = requestTimeout.Value;
        }

        var builder = Kernel.CreateBuilder();
        var siliconFlow = UsesSiliconFlowDeepSeekV4Flash(settings);
        var officialDeepSeek = chatClient.BaseAddress!.IdnHost.Equals("api.deepseek.com", StringComparison.OrdinalIgnoreCase);
        if (siliconFlow || titleRequest || (officialDeepSeek && normalizeDeepSeekChatTokens))
        {
            // Title retries are owned by the persisted job. Apply provider-specific
            // settings after serialization because SK does not forward ExtensionData.
            var options = new OpenAIClientOptions
            {
                Endpoint = NormalizeEndpoint(chatClient.BaseAddress!.ToString()),
                Transport = new HttpClientPipelineTransport(chatClient),
                RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
                NetworkTimeout = Timeout.InfiniteTimeSpan
            };
            if (siliconFlow)
                options.AddPolicy(new SiliconFlowChatRequestPolicy(), PipelinePosition.PerCall);
            else if (officialDeepSeek)
                options.AddPolicy(new DeepSeekChatRequestPolicy(disableThinking: titleRequest), PipelinePosition.PerCall);
            builder.AddOpenAIChatCompletion(settings.ChatModel,
                new OpenAIClient(new ApiKeyCredential(settings.ApiKey), options));
        }
        else
        {
            builder.AddOpenAIChatCompletion(settings.ChatModel, settings.ApiKey, httpClient: chatClient);
        }
        if (!string.IsNullOrWhiteSpace(settings.EmbeddingModel))
        {
            var embeddingApiKey = ResolveEmbeddingApiKey(settings);
            var embeddingClient = CreateHttpClient(ResolveEmbeddingEndpoint(settings).ToString(), requestTimeout);
            builder.AddOpenAIEmbeddingGenerator(
                settings.EmbeddingModel,
                embeddingApiKey,
                httpClient: embeddingClient);
        }
        return builder.Build();
    }

    internal static Uri ResolveEmbeddingEndpoint(AiSettings settings) => NormalizeEndpoint(
        settings.ResolveEmbeddingApiBaseUrl());

    internal static string ResolveEmbeddingApiKey(AiSettings settings) =>
        settings.ResolveEmbeddingApiKey();

    /// <summary>
    /// Creates settings for user-facing role-play responses. SiliconFlow's
    /// DeepSeek-V4-Flash supports explicit thinking levels; role-play replies use
    /// Think High while avoiding the slower Think Max mode.
    /// </summary>
    internal static OpenAIPromptExecutionSettings CreateChatExecutionSettings(
        AiSettings settings,
        double temperature,
        int? maxTokens = null,
        double? topP = null,
        ChatThinkingEffort? thinkingEffortOverride = null)
    {
        var effectiveMaxTokens = maxTokens ??
            (settings.ResponseStyle == ChatResponseStyle.Concise ? 600 : null);
        var executionSettings = new OpenAIPromptExecutionSettings
        {
            Temperature = Math.Clamp(temperature, 0, 2),
            TopP = topP,
            MaxTokens = effectiveMaxTokens
        };

        if (UsesSiliconFlowDeepSeekV4Flash(settings))
        {
            var selectedEffort = thinkingEffortOverride ?? settings.ThinkingEffort;
            var effort = selectedEffort switch
            {
                ChatThinkingEffort.High => "high",
                ChatThinkingEffort.Medium => "medium",
                ChatThinkingEffort.Low => "low",
                _ => null
            };
            executionSettings.ReasoningEffort = effort;
            executionSettings.ExtensionData = new Dictionary<string, object>
            {
                ["enable_thinking"] = effort is not null
            };
        }

        return executionSettings;
    }

    /// <summary>
    /// Creates settings for short internal utility calls (scene routing, speaker
    /// selection, memory and context summaries). These calls never surface prose to
    /// the user, so the SiliconFlow DeepSeek thinking mode is explicitly disabled to
    /// keep pre-reply latency low.
    /// </summary>
    internal static OpenAIPromptExecutionSettings CreateUtilityExecutionSettings(
        AiSettings settings,
        double temperature,
        int? maxTokens = null,
        double? topP = null)
    {
        var executionSettings = new OpenAIPromptExecutionSettings
        {
            Temperature = Math.Clamp(temperature, 0, 2),
            TopP = topP,
            MaxTokens = maxTokens.HasValue ? Math.Clamp(maxTokens.Value, 16, 4096) : null
        };

        if (UsesSiliconFlowDeepSeekV4Flash(settings))
        {
            executionSettings.ExtensionData = new Dictionary<string, object>
            {
                ["enable_thinking"] = false
            };
        }

        return executionSettings;
    }

    internal static bool UsesSiliconFlowDeepSeekV4Flash(AiSettings settings) =>
        Uri.TryCreate(settings.ApiBaseUrl, UriKind.Absolute, out var endpoint) &&
        (endpoint.Host.Equals("siliconflow.cn", StringComparison.OrdinalIgnoreCase) ||
         endpoint.Host.EndsWith(".siliconflow.cn", StringComparison.OrdinalIgnoreCase)) &&
        string.Equals(
            settings.ChatModel.Trim(),
            AiSettings.DefaultChatModel,
            StringComparison.OrdinalIgnoreCase);

    internal static HttpClient CreateChatHttpClient(string baseUrl, TimeSpan? timeout = null)
    {
        var endpoint = NormalizeEndpoint(baseUrl);
        if (endpoint.Scheme != Uri.UriSchemeHttps ||
            !endpoint.IdnHost.Equals("api.siliconflow.cn", StringComparison.OrdinalIgnoreCase) ||
            endpoint.Port != 443)
            return CreateHttpClient(baseUrl, timeout);

        return new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = endpoint,
            Timeout = timeout ?? TimeSpan.FromMinutes(5)
        };
    }

    internal static HttpClient CreateHttpClient(string baseUrl, TimeSpan? timeout = null) => new()
    {
        BaseAddress = NormalizeEndpoint(baseUrl),
        Timeout = timeout ?? TimeSpan.FromMinutes(5)
    };

    /// <summary>
    /// Validates a hosted HTTPS endpoint and ensures it ends with "/v1"
    /// (the OpenAI SDK appends its own sub-paths).
    /// </summary>
    public static Uri NormalizeEndpoint(string baseUrl)
        => RemoteApiEndpointPolicy.NormalizeOrThrow(baseUrl);
}
