using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public sealed record SceneOpenRequest(
    int ParentConversationId,
    int MainRoleId,
    IReadOnlyList<(int RoleId, SceneParticipantSource Source)> Guests,
    int SourceMessageIdThrough,
    string Location,
    string? DisplayTime = null);

public sealed record SceneCloseResult(int ParentConversationId, int SceneSessionId, int MovedMessageCount);

/// <summary>Owns transactional creation and teardown of application-managed scene conversations.</summary>
public interface ISceneLifecycleService
{
    Task<Conversation?> FindActiveForParentAsync(int parentConversationId, CancellationToken ct = default);
    Task<Conversation> OpenAsync(SceneOpenRequest request, CancellationToken ct = default);
    Task AddParticipantAsync(int conversationId, int roleId, SceneParticipantSource source, CancellationToken ct = default);
    Task RemoveParticipantAsync(int conversationId, int roleId, CancellationToken ct = default);
    Task UpdateLocationAsync(int conversationId, string location, CancellationToken ct = default);
    Task<SceneCloseResult> CloseAsync(int conversationId, string summary, string reason, CancellationToken ct = default);
}
