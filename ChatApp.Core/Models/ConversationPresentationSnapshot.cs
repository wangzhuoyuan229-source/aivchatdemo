namespace ChatApp.Core.Models;

public sealed record ConversationParticipantSnapshot(
    int RoleId,
    string Name,
    string Avatar,
    int DisplayOrder);

public sealed record ConversationPresentationSnapshot(
    int ConversationId,
    ConversationType Type,
    ConversationOrigin Origin,
    string Title,
    string SceneName,
    string Location,
    IReadOnlyList<ConversationParticipantSnapshot> Participants);

public sealed record PrivateChatTurnResult(
    Message Message,
    ConversationPresentationSnapshot Presentation,
    int? NavigateToConversationId = null);
