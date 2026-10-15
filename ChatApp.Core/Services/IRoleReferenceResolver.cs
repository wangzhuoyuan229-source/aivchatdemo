using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public interface IRoleReferenceResolver
{
    Task<RoleResolutionResult> ResolveAsync(
        Role mainRole,
        IReadOnlyList<string> names,
        SceneDecisionAuthor author,
        CancellationToken ct = default);

    /// <summary>Resolves names using the complete source text so explicit identity corrections remain authoritative.</summary>
    Task<RoleResolutionResult> ResolveInContextAsync(
        Role mainRole,
        IReadOnlyList<string> names,
        SceneDecisionAuthor author,
        string sourceText,
        CancellationToken ct = default) => ResolveAsync(mainRole, names, author, ct);

    Task<IReadOnlyList<PendingSceneRoleDraft>> PrepareMaterializationAsync(
        Role mainRole,
        IReadOnlyList<GroundedSceneRole> roles,
        SceneParticipantSource source,
        CancellationToken ct = default);
}
