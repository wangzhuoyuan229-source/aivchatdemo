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
    string SceneName = "");
