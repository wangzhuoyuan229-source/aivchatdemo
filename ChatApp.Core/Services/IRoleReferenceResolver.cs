using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public interface IRoleReferenceResolver
{
    Task<RoleResolutionResult> ResolveAsync(
        Role mainRole,
        IReadOnlyList<string> names,
        SceneDecisionAuthor author,
        CancellationToken ct = default);

    Task<IReadOnlyList<PendingSceneRoleDraft>> PrepareMaterializationAsync(
        Role mainRole,
        IReadOnlyList<GroundedSceneRole> roles,
        SceneParticipantSource source,
        CancellationToken ct = default);
}
