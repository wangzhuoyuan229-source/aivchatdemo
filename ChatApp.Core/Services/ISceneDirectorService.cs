using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public interface ISceneDirectorService
{
    Task<SceneDecision> AnalyzePrivateAsync(Conversation conversation, Role mainRole, string userText, CancellationToken ct = default);
    Task<SceneDecision> AnalyzeSceneAsync(Conversation conversation, string userText, CancellationToken ct = default);
}
