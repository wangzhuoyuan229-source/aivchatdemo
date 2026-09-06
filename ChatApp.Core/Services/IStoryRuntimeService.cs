using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public sealed record StoryRuntimeSnapshot(
    int StorySessionId,
    int DayIndex,
    NarrativePeriod Period,
    int? MinuteOfDay,
    int? ActiveSceneConversationId,
    int? ActiveSceneSessionId)
{
    public string DisplayTime => NarrativeDisplay.FormatTime(DayIndex, Period, MinuteOfDay);
}

public interface IStoryRuntimeService
{
    Task<StoryRuntimeSnapshot> GetOrCreateAsync(CancellationToken ct = default);
    Task<StoryRuntimeSnapshot> GetForConversationAsync(int conversationId, CancellationToken ct = default);
    Task<DialogueTurn> StartTurnAsync(int conversationId, CancellationToken ct = default);
    Task<DialogueTurn?> FindOpenTurnAsync(int storySessionId, CancellationToken ct = default);
    Task<DialogueTurn> AttachOpenTurnAsync(int storySessionId, int conversationId, CancellationToken ct = default);
    Task AttachUserMessageAsync(int dialogueTurnId, int userMessageId, CancellationToken ct = default);
    Task<bool> HasTimeAdvanceAsync(int dialogueTurnId, CancellationToken ct = default) => Task.FromResult(false);
    Task<NarrativeTimeAdvanceProposal?> PreviewTimeCueAsync(
        int dialogueTurnId,
        string text,
        NarrativeTimeAdvanceSource source,
        CancellationToken ct = default);
    Task<StoryRuntimeSnapshot> ApplyTimeCueAsync(int dialogueTurnId, string text, CancellationToken ct = default);

    /// <summary>
    /// Applies a validated assistant-authored time cue and updates the persisted
    /// assistant message snapshot. Callers must only invoke this after consuming
    /// the model's hidden time-advance marker.
    /// </summary>
    Task<StoryRuntimeSnapshot> ApplyAssistantTimeCueAsync(
        int dialogueTurnId,
        int assistantMessageId,
        string text,
        CancellationToken ct = default);
    Task CompleteTurnAsync(int dialogueTurnId, CancellationToken ct = default);
    Task ReopenTurnAsync(int dialogueTurnId, CancellationToken ct = default);
    Task AbandonTurnAsync(int dialogueTurnId, CancellationToken ct = default);
}
