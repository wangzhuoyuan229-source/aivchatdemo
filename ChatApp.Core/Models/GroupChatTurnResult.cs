namespace ChatApp.Core.Models;

public sealed record GroupChatTurnResult(
    IReadOnlyList<Message> Messages,
    int? NavigateToConversationId = null,
    bool SceneClosed = false,
    ConversationPresentationSnapshot? Presentation = null);
