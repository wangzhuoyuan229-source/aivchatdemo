using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

/// <summary>
/// Orchestrates a group-chat turn: persists the user message, picks speakers
/// (round-robin or director-driven hybrid), streams each speaker's reply and
/// persists it. Streaming events are reported via <paramref name="progress"/>.
/// </summary>
public interface IGroupChatService
{
    /// <summary>Returns all assistant messages produced this turn.
    /// <paramref name="confirmSceneOpenAsync"/> is invoked before an automatic scene transition and
    /// <paramref name="confirmTimeAdvanceAsync"/> before narrative time changes; null rejects the
    /// corresponding proposal so headless callers cannot bypass confirmation.</summary>
    Task<GroupChatTurnResult> SendAsync(
        int conversationId,
        string userText,
        IProgress<GroupChatEvent>? progress = null,
        CancellationToken ct = default,
        IReadOnlyList<int>? mentionedRoleIds = null,
        bool persistUserMessage = true,
        Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
        Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null);
}
