using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

/// <summary>
/// Orchestrates a chat turn: persists user message, assembles context
/// (system prompt + long-term memory + knowledge base + short-term window),
/// streams the assistant reply and persists it.
/// </summary>
public interface IChatService
{
    /// <summary>Sends user text and returns the assistant's final message.
    /// Streaming deltas are reported via <paramref name="streamingProgress"/>.
    /// <paramref name="confirmSceneOpenAsync"/> is invoked before an automatic scene is created and
    /// <paramref name="confirmTimeAdvanceAsync"/> before narrative time changes; null rejects the
    /// corresponding proposal so headless callers cannot bypass confirmation.</summary>
    /// <exception cref="SceneReplyFailedException">A confirmed scene was created but its first reply failed;
    /// enter the exception's scene conversation to continue without losing the confirmed state.</exception>
    Task<Message> SendAsync(
        int conversationId,
        string userText,
        IProgress<string>? streamingProgress = null,
        CancellationToken ct = default,
        Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
        Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null);

    /// <summary>
    /// Regenerates the latest assistant reply: the previous assistant message is deleted
    /// and a replacement is generated from the same preceding context without persisting
    /// a duplicate user message.
    /// </summary>
    Task<Message> RegenerateAsync(
        int conversationId,
        IProgress<string>? streamingProgress = null,
        CancellationToken ct = default,
        Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
        Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null);

    /// <summary>Produces the role's greeting for a new (or empty) conversation.</summary>
    Task<Message> GreetAsync(int conversationId, CancellationToken ct = default);

    /// <summary>Produces and streams the role's greeting for first-load feedback.</summary>
    Task<Message> GreetAsync(
        int conversationId,
        IProgress<string>? streamingProgress,
        CancellationToken ct = default) => GreetAsync(conversationId, ct);
}
