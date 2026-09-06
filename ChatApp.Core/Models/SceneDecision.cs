namespace ChatApp.Core.Models;

public enum SceneAction
{
    None = 0,
    Open = 1,
    Continue = 2,
    Close = 3
}

public sealed record SceneDecision(
    SceneAction Action,
    IReadOnlyList<int> EnteringRoleIds,
    IReadOnlyList<int> LeavingRoleIds,
    IReadOnlyList<int> TargetRoleIds,
    string Location,
    string Reason,
    string Summary = "",
    string SceneName = "",
    string DecisionSource = "",
    IReadOnlyList<string>? PendingKnowledgeRoleNames = null,
    IReadOnlyList<string>? EnteringRoleNames = null);

/// <summary>
/// A pending automatic-scene opening that the UI can present for user confirmation
/// before any scene row is created.
/// </summary>
public sealed record SceneOpenProposal(
    string Title,
    string Message,
    IReadOnlyList<string> EnteringRoleNames,
    string Location,
    string SceneName);
