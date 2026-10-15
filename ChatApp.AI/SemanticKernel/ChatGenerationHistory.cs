using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.AI.SemanticKernel;

/// <summary>Keeps provider generation requests in system-first, user-last form.</summary>
internal static class ChatGenerationHistory
{
    public static ChatHistory Prepare(ChatHistory source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new ChatHistory();
        var instructions = source.Where(message => message.Role == AuthorRole.System).ToArray();
        if (instructions.Length > 0)
            result.AddSystemMessage(string.Join("\n\n", instructions.Select(message => message.Content)));
        foreach (var message in source.Where(message => message.Role != AuthorRole.System))
            result.Add(message);
        if (result.LastOrDefault()?.Role == AuthorRole.Assistant)
            result.AddUserMessage("请继续回应当前用户问题，承接已确认的对话状态；不添加新的用户行动或事实。");
        return result;
    }
}
