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
    Task<StoryRuntimeSnapshot> ApplyTimeCueAsync(int dialogueTurnId, string text, CancellationToken ct = default);
    Task CompleteTurnAsync(int dialogueTurnId, CancellationToken ct = default);
    Task ReopenTurnAsync(int dialogueTurnId, CancellationToken ct = default);
    Task AbandonTurnAsync(int dialogueTurnId, CancellationToken ct = default);
}
