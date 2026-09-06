using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public sealed record SceneOpenRequest(
    int ParentConversationId,
    int MainRoleId,
    IReadOnlyList<(int RoleId, SceneParticipantSource Source)> Guests,
    int SourceMessageIdThrough,
    string Location,
    string? DisplayTime = null,
    string? SceneName = null,
    IReadOnlyList<PendingSceneRoleDraft>? PendingGuests = null);

public sealed record SceneCloseResult(int ParentConversationId, int SceneSessionId, int MovedMessageCount);

public sealed record SceneTransitionRequest(
    int CurrentConversationId,
    IReadOnlyList<(int RoleId, SceneParticipantSource Source)> EnteringGuests,
    IReadOnlyList<int> LeavingRoleIds,
    string Location,
    string SceneName,
    string Reason,
    IReadOnlyList<PendingSceneRoleDraft>? PendingGuests = null);

/// <summary>Owns transactional creation and teardown of application-managed scene conversations.</summary>
public interface ISceneLifecycleService
{
    Task<Conversation?> FindActiveForParentAsync(int parentConversationId, CancellationToken ct = default);
    Task<Conversation?> FindActiveForRoleAsync(int roleId, CancellationToken ct = default) =>
        Task.FromResult<Conversation?>(null);
    Task<Conversation> OpenAsync(SceneOpenRequest request, CancellationToken ct = default);
    Task AddParticipantAsync(int conversationId, int roleId, SceneParticipantSource source, CancellationToken ct = default);
    Task RemoveParticipantAsync(int conversationId, int roleId, CancellationToken ct = default);
    Task UpdateLocationAsync(int conversationId, string location, CancellationToken ct = default);
    Task UpdateSceneAsync(int conversationId, string sceneName, string location, CancellationToken ct = default) =>
        UpdateLocationAsync(conversationId, location, ct);
    Task<Conversation> TransitionAsync(SceneTransitionRequest request, CancellationToken ct = default);
    Task<ConversationPresentationSnapshot> GetPresentationAsync(
        int conversationId,
        CancellationToken ct = default) =>
        Task.FromException<ConversationPresentationSnapshot>(
            new NotSupportedException("该场景生命周期实现不提供展示快照。"));
    Task<SceneCloseResult> CloseAsync(int conversationId, string summary, string reason,
        CancellationToken ct = default, string? destinationLocation = null);
}
