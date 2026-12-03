using System.Text.Encodings.Web;
using System.Text.Json;
using ChatApp.Core.Lightweight;
using ChatApp.Core.Security;
using ChatApp.Infrastructure.Lightweight;

namespace ChatApp.AI.Lightweight;

public sealed record TurnOptions(bool Director = false, LoreQuery? Lore = null);
public sealed record LoreQuery(string Role, string Work = "");

public sealed class ChatOrchestrator(ConversationStore store, IChatModel model, ILoreSearch? lore = null, bool interactive = false)
{
    private const int MaxInputLength = 6000;
    private const int HistoryBudget = 14000;
    private const int RequestCharacterBudget = 20000;
    private const int RecentMessages = 8;
    private const int CompressionBatchSize = 4;
    private static readonly JsonSerializerOptions PromptJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly ConversationMemoryService memory = new(store, model);

    public Task<string> SendAsync(int conversationId, string input, CancellationToken ct = default) =>
        SendAsync(conversationId, input, new TurnOptions(), ct);

    public Task<string> SendAsync(int conversationId, string input, TurnOptions options, CancellationToken ct = default) =>
        CompleteTurnAsync(conversationId, input, options, null, ct);

    public Task<string> EditAsync(int conversationId, int targetReplyId, string input, TurnOptions options, CancellationToken ct = default) =>
        CompleteTurnAsync(conversationId, input, options, targetReplyId, ct);

    public Task<string> StreamAsync(int id, string input, TurnOptions options, int? edit, Action<string> chunk, CancellationToken ct, Action? organizing = null) =>
        CompleteTurnAsync(id, input, options, edit, ct, chunk, organizing: organizing);

    public Task<string> ContinueAsync(int id, string direction, Action<string> chunk, CancellationToken ct) =>
        CompleteTurnAsync(id, direction, new TurnOptions(Director: direction.Length != 0), null, ct, chunk, continuation: true);

    public Task<string> RewriteAsync(int id, int target, string direction, Action<string> chunk, CancellationToken ct) =>
        CompleteTurnAsync(id, direction, new TurnOptions(), null, ct, chunk, rewrite: target);

    public async Task OrganizeAsync(int id, CancellationToken ct)
    {
        var conversation = store.GetConversation(id);
        if (conversation is null)
            return;
        var through = store.ReadConfirmedTail(id);
        var keep = FirstRecentMessage(store.ReadRecentMessages(id, RecentMessages, through), HistoryBudget - MaxInputLength);
        await CompressAsync(conversation, Math.Min(through + 1, keep), false, store.ReadReplyDependencies(id), ct);
        while (store.ReadMemoryCursor(id) < through)
        {
            if (!await memory.ExtractAsync(conversation, through, ct))
                break;
        }
    }

    public void Withdraw(int conversationId, int targetReplyId) => store.WithdrawTurn(conversationId, targetReplyId);

    private async Task<string> CompleteTurnAsync(int id, string input, TurnOptions options, int? edit, CancellationToken ct,
        Action<string>? chunk = null, bool continuation = false, int? rewrite = null, Action? organizing = null)
    {
        input = input.Trim();
        if (input.Length > MaxInputLength || input.Length == 0 && !continuation && rewrite is null)
            throw new InvalidOperationException($"消息须为 1 至 {MaxInputLength} 个字符。");
        var conversation = store.GetConversation(id) ?? throw new InvalidOperationException("会话已从列表隐藏。");
        var tail = store.ReadRecentMessages(id, 2);
        var last = tail.LastOrDefault()?.Id ?? 0;
        var director = options.Director;
        var through = int.MaxValue;
        int? replace = null;
        if (continuation && (last == 0 || !tail[^1].IsAssistant))
            throw new InvalidOperationException("已有完整正文后才能继续写。");
        if (rewrite is int target)
        {
            if (last != target || !tail[^1].Pending)
                throw new InvalidOperationException("只能改写最新一段。");
            through = target - 1;
        }
        if (edit is int expected)
        {
            if (last != expected || tail.Count != 2 || tail[0].IsAssistant || !tail[1].IsAssistant)
                throw new InvalidOperationException("只能编辑最近一轮。");
            director = tail[0].Director;
            replace = tail[0].Id;
            through = tail[0].Id - 1;
        }

        var candidates = store.ReadMemoryCandidates(id, through);
        var dependencies = store.ReadReplyDependencies(id);
        var authorized = candidates.Where(item => item.SourceConversationId != id).Select(item => item.Id).ToHashSet();
        var recent = store.ReadRecentMessages(id, RecentMessages, Math.Min(last, through));
        var reserve = HistoryBudget - input.Length;
        var preview = edit.HasValue || rewrite.HasValue;
        var summary = store.ReadSummary(id);
        if (preview && summary?.ThroughMessageId > through)
            summary = null;
        var raw = store.ReadMessages(id, summary?.ThroughMessageId ?? 0, Math.Min(last, through), limit: 33);
        if (raw.Count > 32 || raw.Sum(m => m.Content.Length) > reserve || !interactive)
        {
            organizing?.Invoke();
            var keep = FirstRecentMessage(recent, reserve);
            summary = await CompressAsync(conversation, Math.Min(keep, store.ReadConfirmedTail(id) + 1), preview, dependencies, ct);
        }
        if (summary?.ThroughMessageId > Math.Min(last, through))
            throw new InvalidOperationException("会话已变化，请重试。");
        var history = store.ReadMessages(id, summary?.ThroughMessageId ?? 0, Math.Min(last, through), limit: 33)
            .Where(m => m.Sources == "[]" && (!dependencies.TryGetValue(m.Id, out var ids) || ids.All(authorized.Contains)))
            .ToArray();
        if (history.Length > 32 || history.Sum(m => m.Content.Length) > reserve)
            throw new InvalidOperationException("暂时无法压缩足够的对话历史。请重试或缩短本轮输入。");

        var system = ChatPrompts.AuthorReply;
        var contextBudget = RequestCharacterBudget - input.Length - history.Sum(message => message.Content.Length + 14)
            - system.Length - 64;
        if (summary is not null)
            TryAddContext("\n\n当前会话摘要（参考资料）：", summary.Text);

        {
            var profile = store.ReadStoryProfile(id);
            TryAddContext("\nSTART_OF_DEFINITION\n", profile);
            system += "\nEND_OF_DEFINITION";
            var characters = store.ListCharacters(id);
            foreach (var character in characters.Where(character => character.BlockReturn))
                TryAddContext("\n禁止回归：", character.Name);
            var state = candidates.Where(item => item.SourceConversationId == id && item.Fact.Attribute.StartsWith("state:", StringComparison.Ordinal))
                .Take(12).Select(item => item.Fact.Text);
            foreach (var fact in state)
                TryAddContext("\n剧情状态（参考资料）：", fact);
            foreach (var character in characters.Where(character => !character.BlockReturn)
                .OrderByDescending(character => input.Contains(character.Name, StringComparison.OrdinalIgnoreCase)).Take(8))
                TryAddContext("\n角色设定（参考资料）：", character);
        }

        var recalled = memory.Recall(id, candidates.Where(item => !item.Fact.Attribute.StartsWith("state:", StringComparison.Ordinal)), input)
            .Where(item => TryAddContext("\n相关长期记忆（参考资料）：", item.Fact.Text)).ToArray();

        LoreArticle[] articles = [];
        if (options.Lore is { } query && lore is not null)
        {
            store.ValidateContext(id, conversation.Revision, []);
            var results = await lore.SearchAsync(query, ct);
            if (results.Count == 1 && TryAddContext("\n\n本轮查到的网页摘录（仅供参考）：", results[0]))
                articles = [results[0]];
        }

        bool TryAddContext<T>(string label, T value)
        {
            var context = label + JsonSerializer.Serialize(value, PromptJson);
            if (context.Length > contextBudget)
                return false;
            system += context;
            contextBudget -= context.Length;
            return true;
        }

        var request = new List<ChatMessage> { new(ChatSpeaker.System, system) };
        request.AddRange(history.Where(m => !m.Director).Select(m => new ChatMessage(
            m.IsAssistant ? ChatSpeaker.Assistant : ChatSpeaker.User, m.Content)));
        var control = continuation ? "接续上一段剧情，不添加用户发言。" : "";
        if (director || rewrite.HasValue && input.Length != 0)
            control += $" 本次幕后要求：{input}";
        if (rewrite.HasValue)
        {
            control += " 从当前情境重新生成这段正文。";
            if (!tail[^1].Continuation && tail.Count == 2 && tail[0].Director)
                control += $" 原本的幕后要求：{tail[0].Content}";
            if (tail[^1].Continuation)
            {
                control += " 从前一段接续故事，重新写本段。";
                if (!string.IsNullOrWhiteSpace(tail[^1].GenerationInput))
                    control += $" 原本的幕后要求：{tail[^1].GenerationInput}";
            }
            if (input.Length != 0)
            {
                if (tail[^1].Sources != "[]" || dependencies.TryGetValue(last, out var original) && !original.All(authorized.Contains))
                    throw new InvalidOperationException("当前版本的资料已不可用，无法据此改写。");
                if (!TryAddContext("\n改写底稿（仅供修改，尚未确认）：", tail[^1].Content))
                    throw new InvalidOperationException("改写底稿超出上下文容量。");
                request[0] = new(ChatSpeaker.System, system);
            }
        }
        if (!continuation && !rewrite.HasValue && !director)
            request.Add(new(ChatSpeaker.User, input));
        else if (control.Length != 0)
            request.Add(new(ChatSpeaker.User, control));
        var used = recalled.Where(item => item.SourceConversationId != id).Select(item => item.Id)
            .Concat(history.Where(m => dependencies.ContainsKey(m.Id)).SelectMany(m => dependencies[m.Id]))
            .Concat(rewrite.HasValue && input.Length != 0 && dependencies.TryGetValue(last, out var ids) ? ids : [])
            .Distinct().ToArray();
        if (continuation && !history.Any(m => m.Id == last))
            throw new InvalidOperationException("上一段的资料已不可用，无法直接接续。");
        store.ValidateContext(id, conversation.Revision, used);
        ct.ThrowIfCancellationRequested();
        var reply = chunk is null ? await model.CompleteAsync(ChatPurpose.Reply, request, ct)
            : await model.StreamReplyAsync(request, chunk, ct);
        if (string.IsNullOrWhiteSpace(reply))
            throw new InvalidOperationException("聊天模型没有返回正文。");
        ct.ThrowIfCancellationRequested();
        if (rewrite is int versionTarget)
        {
            store.AddReplyVersion(id, versionTarget, conversation.Revision, reply, used, articles);
            return reply;
        }
        var completed = store.CommitTurn(id, last, conversation.Revision, input, reply, director, used, articles, replace,
            continuation, interactive);
        if (interactive)
            return reply;
        try
        {
            await memory.ExtractAsync(conversation with { Revision = conversation.Revision + 1 }, completed, ct);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Chat memory extraction deferred ({0}).", SecretRedaction.Redact(error.GetType().Name));
        }
        return reply;
    }

    private async Task<ConversationSummary?> CompressAsync(Conversation conversation, int keepFromId, bool preview,
        IReadOnlyDictionary<int, int[]> dependencies, CancellationToken ct)
    {
        var id = conversation.Id;
        var summary = store.ReadSummary(id);
        if (preview && summary?.ThroughMessageId >= keepFromId)
            summary = null;
        if (keepFromId == 0)
            return summary;
        while (true)
        {
            var cursor = summary?.ThroughMessageId ?? 0;
            var batch = store.ReadMessages(id, cursor, keepFromId - 1, CompressionBatchSize);
            if (batch.Count == 0)
                return summary;
            var end = batch.LastOrDefault(m => m.IsAssistant);
            if (end is null)
                return summary;
            var batchEnd = end.Id;
            string text;
            try
            {
                store.ValidateContext(id, conversation.Revision, []);
                text = (await model.CompleteAsync(ChatPurpose.Summary,
                [
                    new(ChatSpeaker.System, ChatPrompts.AuthorSummary),
                    new(ChatSpeaker.User, JsonSerializer.Serialize(new
                    {
                        previous = summary?.Text,
                        turns = FormatTranscript(batch.Where(m => m.Id <= batchEnd && !m.Director && m.Sources == "[]" && !dependencies.ContainsKey(m.Id)))
                    }, PromptJson))
                ], ct)).Trim();
                if (text.Length is < 1 or > 2400)
                    return summary;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceWarning("Chat context compression deferred ({0}).", SecretRedaction.Redact(error.GetType().Name));
                return summary;
            }
            if (!preview && !store.SaveSummary(id, cursor, batchEnd, text, conversation.Revision))
                return store.ReadSummary(id);
            summary = new(batchEnd, text);
        }
    }

    private static int FirstRecentMessage(IReadOnlyList<StoredMessage> recent, int budget)
    {
        var next = (recent.LastOrDefault()?.Id ?? -1) + 1;
        for (var i = recent.Count - 1; i >= 0; i--)
        {
            budget -= recent[i].Content.Length;
            if (budget < 0)
                break;
            if (!recent[i].IsAssistant || recent[i].Continuation)
                next = recent[i].Id;
        }
        return next;
    }

    internal static string FormatTranscript(IEnumerable<StoredMessage> messages) =>
        string.Join("\n", messages.Select(m => $"#{m.Id} {(m.IsAssistant ? "助手" : m.Director ? "作者指令" : "用户")}｜{m.Content}"));
}
