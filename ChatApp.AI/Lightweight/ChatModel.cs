using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Lightweight;
using ChatApp.Core.Security;
using ChatApp.Core.Settings;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;

namespace ChatApp.AI.Lightweight;

public enum ChatPurpose { Reply, Summary, Memory, Probe, Title }
public enum ChatSpeaker { System, User, Assistant }
public sealed record ChatMessage(ChatSpeaker Speaker, string Content);

public interface IChatModel
{
    async Task<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, Action<string> chunk, CancellationToken ct)
    {
        var result = await CompleteAsync(ChatPurpose.Reply, messages, ct);
        chunk(result);
        return result;
    }

    Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct);
}

public sealed class RemoteChatModel : IChatModel, IDisposable
{
    private readonly HttpClient client;
    private readonly Kernel kernel;
    private Kernel? utilityKernel;
    private readonly AiSettings settings;

    public RemoteChatModel(ChatConnection connection, bool probe = false, bool title = false)
        : this(connection, KernelFactory.CreateChatHttpClient(connection.Endpoint,
            title ? TimeSpan.FromSeconds(15) : probe ? TimeSpan.FromSeconds(20) : null))
    {
    }

    internal RemoteChatModel(ChatConnection connection, HttpClient client)
    {
        this.client = client;
        try
        {
            var endpoint = KernelFactory.NormalizeEndpoint(connection.Endpoint);
            client.BaseAddress = endpoint;
            SecretRedaction.Register(connection.ApiKey);
            settings = new AiSettings
            {
                ApiBaseUrl = endpoint.ToString(),
                ApiKey = connection.ApiKey,
                ChatModel = connection.Model,
                EmbeddingModel = string.Empty
            };
            kernel = KernelFactory.Build(settings, chatHttpClient: client, normalizeDeepSeekChatTokens: true);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        var history = MakeHistory(messages);
        var maxTokens = purpose switch
        {
            ChatPurpose.Reply => 3200,
            ChatPurpose.Summary => 1200,
            ChatPurpose.Memory => 1600,
            ChatPurpose.Title => 64,
            _ => 64
        };
        var execution = new OpenAIPromptExecutionSettings { MaxTokens = maxTokens };
        if (purpose != ChatPurpose.Reply && KernelFactory.UsesSiliconFlowDeepSeekV4Flash(settings))
            execution.ExtensionData = new Dictionary<string, object> { ["enable_thinking"] = false };
        var official = client.BaseAddress!.IdnHost.Equals("api.deepseek.com", StringComparison.OrdinalIgnoreCase);
        var utility = purpose == ChatPurpose.Title || (official && purpose != ChatPurpose.Reply);
        var selectedKernel = utility
            ? utilityKernel ??= KernelFactory.Build(settings, chatHttpClient: client, titleRequest: true)
            : kernel;
        var service = selectedKernel.GetRequiredService<IChatCompletionService>();
        var reply = await service.GetChatMessageContentAsync(history, execution, selectedKernel, ct);
        if (reply.InnerContent is OpenAI.Chat.ChatCompletion completion &&
            completion.FinishReason != OpenAI.Chat.ChatFinishReason.Stop)
            throw new InvalidOperationException("聊天模型未完整结束本次输出，请重试。");
        if (string.IsNullOrWhiteSpace(reply.Content))
            throw new InvalidOperationException("聊天模型没有返回正文，请确认模型配置后重试。");
        return reply.Content.Trim();
    }

    private static ChatHistory MakeHistory(IReadOnlyList<ChatMessage> messages)
    {
        var history = new ChatHistory();
        foreach (var message in messages)
        {
            switch (message.Speaker)
            {
                case ChatSpeaker.System: history.AddSystemMessage(message.Content); break;
                case ChatSpeaker.User: history.AddUserMessage(message.Content); break;
                case ChatSpeaker.Assistant: history.AddAssistantMessage(message.Content); break;
            }
        }
        return history;
    }

    public async Task<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, Action<string> chunk, CancellationToken ct)
    {
        var service = kernel.GetRequiredService<IChatCompletionService>();
        var execution = new OpenAIPromptExecutionSettings { MaxTokens = 3200 };
        var result = new System.Text.StringBuilder();
        OpenAI.Chat.ChatFinishReason? finish = null;
        await foreach (var update in service.GetStreamingChatMessageContentsAsync(MakeHistory(messages), execution, kernel, ct))
        {
            if (update.InnerContent is OpenAI.Chat.StreamingChatCompletionUpdate part && part.FinishReason.HasValue)
                finish = part.FinishReason;
            if (update.Content is { Length: > 0 } content)
            {
                var normalized = content.Replace('“', '"').Replace('”', '"');
                result.Append(normalized);
                chunk(normalized);
            }
        }

        ct.ThrowIfCancellationRequested();
        if (finish != OpenAI.Chat.ChatFinishReason.Stop || string.IsNullOrWhiteSpace(result.ToString()))
            throw new InvalidOperationException("聊天模型未完整结束本次输出，请重试。");
        return result.ToString().Trim();
    }

    public void Dispose() => client.Dispose();
}
