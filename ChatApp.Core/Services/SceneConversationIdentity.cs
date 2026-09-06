using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public static class SceneConversationIdentity
{
    public static async Task<int?> ResolveMainRoleIdAsync(
        IChatHistoryService history, Conversation conversation, CancellationToken ct = default)
    {
        if (conversation.Type == ConversationType.Private) return conversation.RoleId;
        if (conversation.Origin != ConversationOrigin.AutoScene || conversation.ParentConversationId is not { } parentId)
            return null;

        var parent = await history.GetConversationAsync(parentId, ct);
        if (parent?.Type != ConversationType.Private || parent.RoleId is not { } roleId)
            return null;

        var members = await history.GetMembersAsync(conversation.Id, ct);
        return members.Any(member => member.RoleId == roleId) ? roleId : null;
    }
}
