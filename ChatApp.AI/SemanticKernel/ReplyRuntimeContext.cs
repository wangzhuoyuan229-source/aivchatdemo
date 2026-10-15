using System.Text.Encodings.Web;
using System.Text.Json;
using ChatApp.Core.Models;

namespace ChatApp.AI.SemanticKernel;

internal sealed record ReplyRuntimeContext(bool HasCancelledSceneChange, bool CancelledThisTurn,
    string CancelledRequest, IReadOnlyList<string> RenewedUserRequests,
    IReadOnlyList<string> CancelledTargets, string? CancelledLocation)
{
    internal const string SceneCancellationRule =
        "用户拒绝的同一邀请、人物入退场或转场保持取消；嗯、好等短回应不撤销取消。" +
        "不得重新建议、征询或执行刚取消的同一变化；可以承接已确认进展并做本人准备。" +
        "后续用户明确提出新的相关需求时，须由场景决策流程重新确认，不能用历史请求或助手复述恢复旧邀请。";

    public static ReplyRuntimeContext FromMessages(IReadOnlyList<Message> messages, string currentInput,
        bool cancelledThisTurn = false)
    {
        var index = -1;
        for (var i = messages.Count - 1; i >= 0; i--)
            if (messages[i].Author == MessageAuthor.System && IsDeclinedNotice(messages[i].Content))
            { index = i; break; }
        var request = index >= 0 ? messages.Take(index).LastOrDefault(message => message.Author == MessageAuthor.User)?.Content ?? "" : "";
        var renewed = index < 0 ? Array.Empty<string>() : messages.Skip(index + 1)
            .Where(message => message.Author == MessageAuthor.User).Select(message => message.Content).Append(currentInput)
            .Where(text => !string.IsNullOrWhiteSpace(text) && !ShortReplyProgressionPolicy.IsShortContinuation(text))
            .Distinct(StringComparer.Ordinal).ToArray();
        CancelledSceneChange? change = null;
        if (index >= 0 && messages[index].Content.StartsWith(NoticePrefix, StringComparison.Ordinal))
        {
            try { change = JsonSerializer.Deserialize<CancelledSceneChange>(messages[index].Content[NoticePrefix.Length..]); }
            catch (JsonException) { /* Legacy notices have no object metadata. Keep the cancellation active. */ }
        }
        return new(index >= 0 || cancelledThisTurn, cancelledThisTurn,
            cancelledThisTurn ? currentInput : request, cancelledThisTurn ? [] : renewed,
            change?.Targets ?? [], change?.Location);
    }

    private const string NoticePrefix = SceneDirectorService.DeclinedSceneNotice + "\n[取消的场景变化]";
    private sealed record CancelledSceneChange(string[] Targets, string? Location);

    public static bool IsDeclinedNotice(string text) => text == SceneDirectorService.DeclinedSceneNotice ||
        text.StartsWith(NoticePrefix, StringComparison.Ordinal);

    public static string CreateDeclinedNotice(IEnumerable<string> targets, string? location) => NoticePrefix +
        JsonSerializer.Serialize(new CancelledSceneChange(targets.Distinct(StringComparer.Ordinal).ToArray(), location));

    public ReplyRuntimeContext WithCurrentDecline(bool declined, string currentInput,
        IReadOnlyList<string>? targets = null, string? location = null) =>
        declined ? this with { HasCancelledSceneChange = true, CancelledThisTurn = true,
            CancelledRequest = currentInput, RenewedUserRequests = [],
            CancelledTargets = targets ?? CancelledTargets, CancelledLocation = location ?? CancelledLocation } : this;

    public string ToPrompt() => !HasCancelledSceneChange ? "" :
        "【场景取消运行时边界】\n" + SceneCancellationRule + "\n" +
        JsonSerializer.Serialize(this, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
