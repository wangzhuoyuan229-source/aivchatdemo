namespace ChatApp.Core.Models;

public enum SceneRoutingAction
{
    StayPrivate = 0,
    OpenAutoScene = 1,
    ContinueAutoScene = 2,
    CloseAutoScene = 3
}

public enum SceneBoundaryKind
{
    None = 0,
    ContinuousChange = 1,
    HardCut = 2
}

public enum SceneDecisionAuthor
{
    User = 0,
    Assistant = 1
}

public enum RoleReferenceEvidence
{
    ExistingRole = 0,
    UserExplicitExistingRole = 1,
    SharedKnowledgeGroup = 2,
    BoundDocumentTitle = 3,
    BoundKnowledgeContent = 4
}

public sealed record GroundedSceneRole(
    int? ExistingRoleId,
    string Name,
    RoleReferenceEvidence Evidence,
    IReadOnlyList<int> EvidenceDocumentIds,
    bool RequiresMaterialization);

/// <summary>
/// Validated, side-effect-free scene plan. Unlike <see cref="SceneDecision"/>,
/// every role reference in this record has passed the role/knowledge boundary.
/// </summary>
public sealed record SceneTurnPlan(
    SceneRoutingAction Routing,
    SceneBoundaryKind Boundary,
    string Location,
    string SceneName,
    IReadOnlyList<GroundedSceneRole> EnteringRoles,
    IReadOnlyList<int> LeavingRoleIds,
    IReadOnlyList<GroundedSceneRole> AddressedRoles,
    IReadOnlyList<string> UnresolvedRoleNames,
    string Reason,
    string DecisionSource);

public sealed record GroundedRoleEvidence(
    string Name,
    RoleReferenceEvidence Evidence,
    IReadOnlyList<int> DocumentIds);

public sealed record RoleResolutionResult(
    IReadOnlyList<GroundedSceneRole> Resolved,
    IReadOnlyList<string> Unresolved);

public sealed record PendingSceneRoleDraft(
    string Name,
    string Avatar,
    string Background,
    string UserPersona,
    IReadOnlyList<int> SourceDocumentIds,
    IReadOnlyList<int> KnowledgeGroupIds,
    SceneParticipantSource Source);
