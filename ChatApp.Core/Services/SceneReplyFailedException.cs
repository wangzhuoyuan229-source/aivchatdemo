using ChatApp.Core.Security;

namespace ChatApp.Core.Services;

/// <summary>A confirmed scene exists even though its initial reply did not finish.</summary>
public sealed class SceneReplyFailedException(int sceneConversationId, Exception innerException)
    : Exception(UserFacingError.FromException(innerException), innerException)
{
    public int SceneConversationId { get; } = sceneConversationId;
    public bool WasCanceled => InnerException is OperationCanceledException;
}
