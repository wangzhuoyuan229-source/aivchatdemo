namespace ChatApp.Core.Settings;

public enum ChatResponseStyle { Immersive, Concise }
public enum ChatThinkingEffort { High, Medium, Low, Off }

/// <summary>Connection settings consumed by the shared kernel factory.</summary>
public sealed class AiSettings
{
    public const string DefaultChatModel = "deepseek-ai/DeepSeek-V4-Flash";

    public string ApiBaseUrl { get; init; } = string.Empty;
    public string ApiKey { get; init; } = string.Empty;
    public string ChatModel { get; init; } = string.Empty;

    // Compatibility members for the shared factory. Lightweight callers only
    // populate chat connection settings.
    public string EmbeddingModel { get; init; } = string.Empty;
    public string ResolveEmbeddingApiBaseUrl() => ApiBaseUrl;
    public string ResolveEmbeddingApiKey() => ApiKey;
    public ChatResponseStyle ResponseStyle { get; init; }
    public ChatThinkingEffort ThinkingEffort { get; init; }
}
