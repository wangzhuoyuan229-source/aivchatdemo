using System.Collections.Concurrent;
using ChatApp.Core.Lightweight;
using ChatApp.Core.Security;
using ChatApp.Infrastructure.Lightweight;

namespace ChatApp.AI.Lightweight;

public sealed class ConversationTitleService(ConversationStore store)
{
    private readonly ConcurrentDictionary<(int Id, int Generation), byte> active = new();

    public async Task<bool> GenerateAsync(int conversationId, IChatModel model, CancellationToken ct = default)
    {
        // Let quick version changes settle before opening SQLite or reserving a request.
        await Task.Delay(180, ct).ConfigureAwait(false);
        var draft = store.ReadTitleDraft(conversationId);
        if (draft is null || (string.IsNullOrWhiteSpace(draft.UserText) && string.IsNullOrWhiteSpace(draft.ReplyText)))
            return false;

        var key = (conversationId, draft.Generation);
        if (!active.TryAdd(key, 0))
            return false;

        try
        {
            while (draft.Attempts < 2)
            {
                if (draft.Attempts == 1)
                    await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!store.TryReserveTitleAttempt(draft))
                    return false;

                draft = draft with { Attempts = draft.Attempts + 1 };
                var title = await RequestTitleAsync(model, draft, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (title is not null)
                    return store.TryFinishTitle(draft, title);
            }

            return store.TryFinishTitle(draft, null);
        }
        finally
        {
            active.TryRemove(key, out _);
        }
    }

    private static async Task<string?> RequestTitleAsync(IChatModel model, ConversationTitleDraft draft, CancellationToken ct)
    {
        var excerpts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(draft.UserText))
            excerpts.Add("用户发言\n" + Excerpt(draft.UserText));
        if (!string.IsNullOrWhiteSpace(draft.ReplyText))
            excerpts.Add("故事正文\n" + Excerpt(draft.ReplyText));

        try
        {
            var response = await model.CompleteAsync(ChatPurpose.Title,
                [new(ChatSpeaker.System, ChatPrompts.Title), new(ChatSpeaker.User, string.Join("\n\n", excerpts))], ct)
                .ConfigureAwait(false);
            var title = SecretRedaction.Redact(response).Trim().Trim('"', '“', '”', '「', '」', '《', '》').Trim();
            return title.Length is > 0 and <= 24 && !title.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')
                ? title
                : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // A model or transport failure leaves the timestamp visible.
            return null;
        }
    }

    private static string Excerpt(string content)
    {
        const int limit = 2400;
        content = SecretRedaction.Redact(content);
        if (content.Length <= limit)
            return content;

        var end = char.IsHighSurrogate(content[limit - 1]) ? limit - 1 : limit;
        return content[..end];
    }
}
