using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public interface ISceneDirectorService
{
    /// <summary>Suggests a possible next interaction, without asserting that it happened.</summary>
    Task<SceneTurnPlan?> ProposePrivateAsync(
        Conversation conversation, Role mainRole, string userText, CancellationToken ct = default) =>
        Task.FromResult<SceneTurnPlan?>(null);

    /// <summary>Suggests new participants for an existing automatic scene without admitting them.</summary>
    Task<SceneTurnPlan?> ProposeSceneAsync(
        Conversation conversation, string userText, CancellationToken ct = default) =>
        Task.FromResult<SceneTurnPlan?>(null);

    Task<SceneDecision> AnalyzePrivateAsync(Conversation conversation, Role mainRole, string userText, CancellationToken ct = default);
    Task<SceneTurnPlan> PlanPrivateAsync(
        Conversation conversation,
        Role mainRole,
        string userText,
        SceneDecisionAuthor author = SceneDecisionAuthor.User,
        CancellationToken ct = default);
    Task<SceneDecision> AnalyzeAssistantPrivateAsync(
        Conversation conversation,
        Role mainRole,
        string assistantText,
        CancellationToken ct = default) =>
        AnalyzePrivateAsync(conversation, mainRole, assistantText, ct);
    Task<IReadOnlyList<Role>> MaterializeKnowledgeRolesAsync(
        Role mainRole,
        IReadOnlyList<string> roleNames,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Role>>(Array.Empty<Role>());
    Task<SceneDecision> AnalyzeSceneAsync(Conversation conversation, string userText, CancellationToken ct = default);
    Task<SceneTurnPlan> PlanSceneAsync(
        Conversation conversation,
        string userText,
        SceneDecisionAuthor author = SceneDecisionAuthor.User,
        CancellationToken ct = default);
}
