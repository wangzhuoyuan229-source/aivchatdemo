namespace ChatApp.Core.Settings;

public sealed record ChatProvider(string Name, string Endpoint, string Model)
{
    public static readonly ChatProvider[] Presets =
    [
        new("DeepSeek", "https://api.deepseek.com/v1", "deepseek-flash"),
        new("硅基流动", RemoteApiEndpointPolicy.DefaultBaseUrl, AiSettings.DefaultChatModel),
        new("OpenAI", "https://api.openai.com/v1", "gpt-4o-mini"),
        new("OpenRouter", "https://openrouter.ai/api/v1", "openrouter/auto"),
        new("阿里云百炼（中国内地）", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus")
    ];

    public static ChatProvider? Suggest(string key) => key switch
    {
        var k when k.StartsWith("sk-proj-", StringComparison.Ordinal) => Presets[2],
        var k when k.StartsWith("sk-or-v1-", StringComparison.Ordinal) => Presets[3],
        _ => null
    };

    public override string ToString() => Name;
}
