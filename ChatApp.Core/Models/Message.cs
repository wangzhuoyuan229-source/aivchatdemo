namespace ChatApp.Core.Models;

/// <summary>Author of a chat message.</summary>
public enum MessageAuthor
{
    User = 0,
    Assistant = 1,
    System = 2
}

/// <summary>A single chat message inside a conversation.</summary>
public class Message
{
    public int Id { get; set; }

    public int ConversationId { get; set; }

    public int RoleId { get; set; }

    public MessageAuthor Author { get; set; }

    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated knowledge-document ids whose content grounded this reply
    /// (citation tracing). Empty when the reply used no knowledge hits.
    /// </summary>
    public string CitedDocumentIds { get; set; } = string.Empty;

    /// <summary>
    /// Newline-separated, model-provided reply directions shown as editable references.
    /// Empty when the assistant did not ask the user to decide or respond.
    /// </summary>
    public string SuggestedReplies { get; set; } = string.Empty;

    /// <summary>Stable speaker metadata used after an automatic scene is merged back into private history.</summary>
    public string SpeakerNameSnapshot { get; set; } = string.Empty;

    public string SpeakerAvatarSnapshot { get; set; } = string.Empty;

    public int? SceneSessionId { get; set; }

    public int? DialogueTurnId { get; set; }

    public int? NarrativeDayIndex { get; set; }

    public NarrativePeriod? NarrativePeriod { get; set; }

    public int? NarrativeMinuteOfDay { get; set; }

    public string SceneNameSnapshot { get; set; } = string.Empty;

    /// <summary>Token/character count for the message (for context-window accounting).</summary>
    public int TokenEstimate { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<MessageAttachment> Attachments { get; set; } = new();

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public int? NavigateToConversationId { get; set; }

    /// <summary>Parses <see cref="CitedDocumentIds"/> into a distinct, ordered id list.</summary>
    public IReadOnlyList<int> GetCitedDocumentIdList() => MessageCitations.Parse(CitedDocumentIds);

    public IReadOnlyList<string> GetSuggestedReplyList() => MessageSuggestions.Parse(SuggestedReplies);
}

public static class MessageSuggestions
{
    public static IReadOnlyList<string> Parse(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? Array.Empty<string>()
            : value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(option => option.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Take(3)
                .ToList();

    public static string Format(IEnumerable<string> options) => string.Join(
        '\n',
        options.Select(option => option.Trim())
            .Where(option => option.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(3));
}

/// <summary>Helpers for the comma-separated citation column on <see cref="Message"/>.</summary>
public static class MessageCitations
{
    public static IReadOnlyList<int> Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<int>();
        var result = new List<int>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out var id) && id > 0 && !result.Contains(id))
                result.Add(id);
        }
        return result;
    }

    public static string Format(IEnumerable<int> documentIds) =>
        string.Join(",", documentIds.Distinct());
}

public enum MessageAttachmentKind
{
    Image = 0
}

/// <summary>An immutable snapshot attached to a persisted chat message.</summary>
public class MessageAttachment
{
    public int Id { get; set; }

    public int MessageId { get; set; }

    public MessageAttachmentKind Kind { get; set; } = MessageAttachmentKind.Image;

    /// <summary>Relative key below the managed chat-attachment directory.</summary>
    public string StorageKey { get; set; } = string.Empty;

    public string MimeType { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Caption { get; set; } = string.Empty;

    public int? SourceKnowledgeDocumentId { get; set; }

    public Message? Message { get; set; }
}

/// <summary>
/// A conversation session. For <see cref="ConversationType.Private"/> it is bound
/// to a single role via <see cref="RoleId"/>; for <see cref="ConversationType.Group"/>
/// <see cref="RoleId"/> is null and members live in <c>ConversationMember</c>.
/// </summary>
public class Conversation
{
    public int Id { get; set; }

    /// <summary>Bound role for private chats; null for group chats.</summary>
    public int? RoleId { get; set; }

    public ConversationType Type { get; set; } = ConversationType.Private;

    /// <summary>Manual conversations are user-owned; only AutoScene conversations may be removed automatically.</summary>
    public ConversationOrigin Origin { get; set; } = ConversationOrigin.Manual;

    public int? ParentConversationId { get; set; }

    public int? SceneSessionId { get; set; }

    public int? StorySessionId { get; set; }

    public int? SceneSourceMessageIdThrough { get; set; }

    public string SceneLocation { get; set; } = string.Empty;

    public string SceneName { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    /// <summary>Optional custom avatar for group chats; empty uses a member-avatar collage.</summary>
    public string Avatar { get; set; } = string.Empty;

    /// <summary>Pinned conversations sort above unpinned ones regardless of recency.</summary>
    public bool IsPinned { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public enum ConversationOrigin
{
    Manual = 0,
    AutoScene = 1
}
