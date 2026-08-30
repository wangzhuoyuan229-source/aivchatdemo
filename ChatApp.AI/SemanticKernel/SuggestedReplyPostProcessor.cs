using System.Text.Json;
using System.Text.RegularExpressions;
using ChatApp.Core.Settings;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.AI.SemanticKernel;

/// <summary>
/// Deterministic post-processor that makes suggested replies available even when the
/// role-play model omitted its hidden markers. It never modifies visible prose.
/// </summary>
internal static partial class SuggestedReplyPostProcessor
{
    private const int MaxOptionLength = 12;
    private const int MaxFallbackTokens = 120;

    public static async Task<IReadOnlyList<string>> EnsureAsync(
        string visibleReply,
        IReadOnlyList<string> markerOptions,
        AiSettings settings,
        CancellationToken ct)
    {
        var normalized = NormalizeOptions(markerOptions, stripLeadingVerb: false);
        if (normalized.Count > 0) return normalized;

        if (string.IsNullOrWhiteSpace(visibleReply) || !HasUserQuestion(visibleReply))
            return Array.Empty<string>();

        var deterministic = ExtractDeterministicOptions(visibleReply);
        if (deterministic.Count >= 2) return deterministic;

        var generated = await TryGenerateWithModelAsync(visibleReply, settings, ct);
        return generated.Count >= 2 ? generated : BuildSafeFallback(visibleReply);
    }

    internal static bool HasUserQuestion(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return false;
        var tail = reply.Length <= 600 ? reply : reply[^600..];
        return tail.Contains('？') ||
               tail.Contains('?') ||
               QuestionMarkerRegex().IsMatch(tail);
    }

    internal static IReadOnlyList<string> ExtractDeterministicOptions(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return Array.Empty<string>();
        var compact = Regex.Replace(reply, @"\s+", "");
        var options = new List<string>();

        AddIfUseful(options, ExtractAlternativePair(compact, AlternativePairRegex()));
        AddIfUseful(options, ExtractAlternativePair(compact, EitherOrRegex()));
        AddIfUseful(options, ExtractNumberedOptions(reply));
        AddIfUseful(options, ExtractAlternativePair(compact, TwoPathsRegex()));

        return NormalizeOptions(options);
    }

    private static IReadOnlyList<string> ExtractAlternativePair(string text, Regex regex)
    {
        var match = regex.Match(text);
        if (!match.Success) return Array.Empty<string>();
        return new[] { CleanOption(match.Groups["a"].Value), CleanOption(match.Groups["b"].Value) };
    }

    private static IReadOnlyList<string> ExtractNumberedOptions(string reply)
    {
        var matches = NumberedOptionRegex().Matches(reply)
            .Select(match => CleanOption(match.Groups["option"].Value))
            .Where(option => option.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToList();
        return matches.Count >= 2 ? matches : Array.Empty<string>();
    }

    private static IReadOnlyList<string> BuildSafeFallback(string reply)
    {
        if (Regex.IsMatch(reply, @"是不是|是否|要不要|想不想|可以吗|行吗|好吗|愿不愿意"))
            return new[] { "可以", "再想想" };
        if (Regex.IsMatch(reply, @"选择|还是|或者|二选一|你决定|你来选|先做哪个"))
            return new[] { "第一个方案", "第二个方案" };
        return new[] { "按你的判断来", "再说明一下" };
    }

    private static async Task<IReadOnlyList<string>> TryGenerateWithModelAsync(
        string reply,
        AiSettings settings,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.ChatModel))
            return Array.Empty<string>();
        try
        {
            var (kernel, chat) = ChatKernelProvider.Shared.GetRuntime(settings);
            var history = new ChatHistory(
                "你是参考回复提取器。判断角色最后一段是否真的需要用户回答、选择或确认。" +
                "需要时输出JSON：{\"options\":[\"方向一\",\"方向二\"]}，每个方向不超过12个汉字，" +
                "不能替用户做重大决定；不需要时输出{\"options\":[]}。只输出JSON。");
            history.AddUserMessage($"角色回复：\n{reply}");
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(TimeSpan.FromSeconds(15));
            var result = await chat.GetChatMessageContentAsync(
                history,
                KernelFactory.CreateUtilityExecutionSettings(settings, 0.1, maxTokens: MaxFallbackTokens),
                kernel,
                attemptCts.Token);
            return ParseGeneratedOptions(result.Content);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IReadOnlyList<string> ParseGeneratedOptions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start) return Array.Empty<string>();
        try
        {
            using var json = JsonDocument.Parse(raw[start..(end + 1)]);
            if (!json.RootElement.TryGetProperty("options", out var options) ||
                options.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();
            return NormalizeOptions(
                options.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()),
                stripLeadingVerb: false);
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    private static IReadOnlyList<string> NormalizeOptions(
        IEnumerable<string?> options,
        bool stripLeadingVerb = true) =>
        options.Where(option => !string.IsNullOrWhiteSpace(option))
            .Select(option => stripLeadingVerb ? CleanOption(option) : CleanOptionPreserving(option))
            .Where(option => option.Length is > 0 and <= MaxOptionLength)
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToList();

    private static string CleanOption(string? value)
    {
        var option = CleanOptionPreserving(value);
        option = Regex.Replace(
            option,
            @"^(?:先|要|想|选|走|是|去|可以|应该|不如|要么)",
            string.Empty);
        return option.Trim();
    }

    private static string CleanOptionPreserving(string? value)
    {
        var option = Regex.Replace(
            value ?? string.Empty,
            @"^[\s，。、“”""'（）()·\-–—:：]+|[\s，。、“”""'（）()·\-–—]+$",
            string.Empty);
        option = option.Trim('「', '」', '『', '』', '“', '”', '"', '\'');
        return option.Trim();
    }

    private static void AddIfUseful(List<string> target, IReadOnlyList<string> candidates)
    {
        var cleaned = NormalizeOptions(candidates);
        if (cleaned.Count < 2) return;
        foreach (var option in cleaned)
            if (!target.Contains(option, StringComparer.Ordinal))
                target.Add(option);
        if (target.Count > 3) target.RemoveRange(3, target.Count - 3);
    }

    [GeneratedRegex(@"(?:是不是|是否|要不要|想不想|可以吗|行吗|好吗|愿不愿意|还是|或者|你决定|你来选|选哪个|先做哪个|怎么办|怎么选)")]
    private static partial Regex QuestionMarkerRegex();

    [GeneratedRegex(@"(?:是|选|走|先|要|想)\s*(?<a>[^还是?？。！\n]{1,16})\s*(?:还是|或者|或)\s*(?<b>[^?？。！\n]{1,16})")]
    private static partial Regex AlternativePairRegex();

    [GeneratedRegex(@"要么\s*(?<a>[^，。？?！\n]{1,16})\s*，?\s*要么\s*(?<b>[^，。？?！\n]{1,16})")]
    private static partial Regex EitherOrRegex();

    [GeneratedRegex(@"一条\s*(?:路|方案|选择)?\s*[是就]?\s*(?<a>[^，。？?！\n]{1,16}).{0,8}另一条\s*(?:路|方案|选择)?\s*[是就]?\s*(?<b>[^，。？?！\n]{1,16})")]
    private static partial Regex TwoPathsRegex();

    [GeneratedRegex(@"(?:^|\n)\s*(?:[1-3][.、．)]|[一二三][、.．)]?)\s*(?<option>[^\n]{1,24})")]
    private static partial Regex NumberedOptionRegex();
}
