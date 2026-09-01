using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatApp.Infrastructure.Repositories;

public class RoleService : IRoleService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ILogger<RoleService> _logger;
    private readonly IVectorStore? _vectors;
    private readonly ISceneLifecycleService? _sceneLifecycle;
    private readonly IStoryRuntimeService? _storyRuntime;

    public RoleService(
        IDbContextFactory<AppDbContext> factory,
        ILogger<RoleService> logger,
        IVectorStore? vectors = null,
        ISceneLifecycleService? sceneLifecycle = null,
        IStoryRuntimeService? storyRuntime = null)
    {
        _factory = factory;
        _logger = logger;
        _vectors = vectors;
        _sceneLifecycle = sceneLifecycle;
        _storyRuntime = storyRuntime;
    }

    public async Task<IReadOnlyList<Role>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Roles.AsNoTracking().Where(r => !r.IsHiddenSceneRole).OrderBy(r => r.Id).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Role>> GetAllIncludingHiddenAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Roles.AsNoTracking().OrderBy(r => r.Id).ToListAsync(ct);
    }

    public async Task<Role?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
    }

    public async Task<Role> CreateAsync(Role role, CancellationToken ct = default)
    {
        role.IsPreset = false;
        role.CreatedAt = DateTime.UtcNow;
        await using var db = await _factory.CreateDbContextAsync(ct);
        db.Roles.Add(role);
        await db.SaveChangesAsync(ct);
        return role;
    }

    public async Task UpdateAsync(Role role, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        db.Roles.Update(role);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<int>> GetKnowledgeGroupIdsAsync(int roleId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.RoleKnowledgeGroups.AsNoTracking()
            .Where(x => x.RoleId == roleId)
            .OrderBy(x => x.KnowledgeGroupId)
            .Select(x => x.KnowledgeGroupId)
            .ToListAsync(ct);
    }

    public async Task SetKnowledgeGroupIdsAsync(int roleId, IReadOnlyCollection<int> groupIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(groupIds);

        await using var db = await _factory.CreateDbContextAsync(ct);
        if (!await db.Roles.AnyAsync(r => r.Id == roleId, ct))
            throw new KeyNotFoundException($"角色不存在：{roleId}");

        var normalized = groupIds.Where(id => id > 0).Distinct().OrderBy(id => id).ToArray();
        if (normalized.Length > 0)
        {
            var existingGroupIds = await db.KnowledgeGroups
                .Where(g => normalized.Contains(g.Id))
                .Select(g => g.Id)
                .ToListAsync(ct);
            var missing = normalized.Except(existingGroupIds).ToArray();
            if (missing.Length > 0)
                throw new KeyNotFoundException($"知识分组不存在：{string.Join(", ", missing)}");
        }

        var current = await db.RoleKnowledgeGroups.Where(x => x.RoleId == roleId).ToListAsync(ct);
        db.RoleKnowledgeGroups.RemoveRange(current.Where(x => !normalized.Contains(x.KnowledgeGroupId)));
        var currentIds = current.Select(x => x.KnowledgeGroupId).ToHashSet();
        foreach (var groupId in normalized.Where(id => !currentIds.Contains(id)))
        {
            db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup
            {
                RoleId = roleId,
                KnowledgeGroupId = groupId
            });
        }

        await db.SaveChangesAsync(ct);
        _logger.LogInformation("Role {RoleId} knowledge bindings replaced with {Count} group(s).", roleId, normalized.Length);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        // Close/leave any live auto-scene state while the role still exists so the
        // global story lock and scene titles are updated through the normal lifecycle.
        await CloseActiveScenesForRoleAsync(id, ct);

        await using var db = await _factory.CreateDbContextAsync(ct);
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null) return;
        var attachmentStorageKeys = new HashSet<string>(StringComparer.Ordinal);
        var memoryVectorIds = await db.MemoryEntries
            .Where(memory => memory.RoleId == id && memory.ExternalId != string.Empty)
            .Select(memory => memory.ExternalId)
            .Distinct()
            .ToListAsync(ct);

        // 级联删除：先收集私聊会话 ID，删除其下所有消息，再删会话、记忆条目，最后删角色本身
        var conversationIds = await db.Conversations
            .Where(c => c.RoleId == id)
            .Select(c => c.Id)
            .ToListAsync(ct);
        var deletedConversationIds = new List<int>(conversationIds);

        if (conversationIds.Count > 0)
        {
            var messageIds = await db.Messages.Where(m => conversationIds.Contains(m.ConversationId))
                .Select(m => m.Id).ToListAsync(ct);
            var attachments = await db.MessageAttachments.Where(a => messageIds.Contains(a.MessageId)).ToListAsync(ct);
            foreach (var attachment in attachments) attachmentStorageKeys.Add(attachment.StorageKey);
            db.MessageAttachments.RemoveRange(attachments);
            db.Messages.RemoveRange(db.Messages.Where(m => conversationIds.Contains(m.ConversationId)));
            db.Conversations.RemoveRange(db.Conversations.Where(c => c.RoleId == id));
        }

        // 群聊成员清理：移除该角色在所有群聊中的成员记录，
        // 并删除因成员被清空而变空的群聊（连同其消息）。
        var groupIdsWithRole = await db.Conversations
            .Where(c => c.Type == ConversationType.Group
                && db.ConversationMembers.Any(m => m.ConversationId == c.Id && m.RoleId == id))
            .Select(c => c.Id)
            .ToListAsync(ct);

        if (groupIdsWithRole.Count > 0)
        {
            db.ConversationMembers.RemoveRange(
                db.ConversationMembers.Where(m => m.RoleId == id));
            await db.SaveChangesAsync(ct);

            var emptyGroupIds = await db.Conversations
                .Where(c => c.Type == ConversationType.Group
                    && groupIdsWithRole.Contains(c.Id)
                    && !db.ConversationMembers.Any(m => m.ConversationId == c.Id))
                .Select(c => c.Id)
                .ToListAsync(ct);

            if (emptyGroupIds.Count > 0)
            {
                deletedConversationIds.AddRange(emptyGroupIds);
                var messageIds = await db.Messages.Where(m => emptyGroupIds.Contains(m.ConversationId))
                    .Select(m => m.Id).ToListAsync(ct);
                var attachments = await db.MessageAttachments.Where(a => messageIds.Contains(a.MessageId)).ToListAsync(ct);
                foreach (var attachment in attachments) attachmentStorageKeys.Add(attachment.StorageKey);
                db.MessageAttachments.RemoveRange(attachments);
                db.Messages.RemoveRange(db.Messages.Where(m => emptyGroupIds.Contains(m.ConversationId)));
                db.Conversations.RemoveRange(db.Conversations.Where(c => emptyGroupIds.Contains(c.Id)));
            }
        }

        db.MemoryEntries.RemoveRange(db.MemoryEntries.Where(m => m.RoleId == id));
        db.RoleKnowledgeGroups.RemoveRange(db.RoleKnowledgeGroups.Where(x => x.RoleId == id));
        db.Roles.Remove(role);

        // Safety net: if the lifecycle could not run above, never leave the global
        // story lock pointing at a conversation/session owned by the deleted role.
        await RepairRoleSceneStateAfterDeleteAsync(db, deletedConversationIds, id, ct);

        await db.SaveChangesAsync(ct);
        if (_vectors is not null)
        {
            foreach (var vectorId in memoryVectorIds)
            {
                try { await _vectors.DeleteAsync(vectorId, CancellationToken.None); }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete shared memory vector {VectorId} for role {RoleId}.", vectorId, id);
                }
            }
        }
        foreach (var storageKey in attachmentStorageKeys.Where(key => !string.IsNullOrWhiteSpace(key)))
        {
            try
            {
                var path = AppPaths.ResolveMessageAttachmentStorageKey(storageKey);
                if (File.Exists(path)) File.Delete(path);
            }
            catch { /* database deletion remains authoritative */ }
        }

        if (_storyRuntime is not null)
        {
            try
            {
                // Trigger dangling-scene self-repair once more after the deletion commits.
                await _storyRuntime.GetOrCreateAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Story-lock repair after role deletion {RoleId} failed.", id);
            }
        }

        _logger.LogInformation("Deleted role {Id} ({IsPreset}) along with {Conv} conversation(s).", id, role.IsPreset, conversationIds.Count);
    }

    private async Task CloseActiveScenesForRoleAsync(int roleId, CancellationToken ct)
    {
        if (_sceneLifecycle is null) return;

        List<int> mainSceneConversationIds = [];
        List<int> guestSceneConversationIds = [];
        await using (var db = await _factory.CreateDbContextAsync(ct))
        {
            var sessions = await db.SceneSessions.AsNoTracking()
                .Where(session => session.Status != SceneSessionStatus.Closed &&
                                  session.TransientConversationId != null &&
                                  (session.MainRoleId == roleId ||
                                   db.ConversationMembers.Any(member =>
                                       member.ConversationId == session.TransientConversationId &&
                                       member.RoleId == roleId &&
                                       member.Presence == SceneParticipantPresence.Present)))
                .ToListAsync(ct);

            foreach (var session in sessions)
            {
                var conversationId = session.TransientConversationId!.Value;
                if (session.MainRoleId == roleId)
                {
                    mainSceneConversationIds.Add(conversationId);
                    continue;
                }

                var member = await db.ConversationMembers.AsNoTracking()
                    .FirstOrDefaultAsync(item =>
                        item.ConversationId == conversationId &&
                        item.RoleId == roleId &&
                        item.Presence == SceneParticipantPresence.Present, ct);
                if (member is not null)
                    guestSceneConversationIds.Add(conversationId);
            }
        }

        foreach (var conversationId in mainSceneConversationIds)
        {
            try
            {
                await _sceneLifecycle.CloseAsync(
                    conversationId,
                    "角色已被删除，相关自动场景一并结束。",
                    "删除角色",
                    ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to close active scene {ConversationId} while deleting role {RoleId}.", conversationId, roleId);
            }
        }

        foreach (var conversationId in guestSceneConversationIds)
        {
            try
            {
                await _sceneLifecycle.RemoveParticipantAsync(conversationId, roleId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to remove role {RoleId} from active scene {ConversationId} before deletion.", roleId, conversationId);
            }
        }
    }

    private static async Task RepairRoleSceneStateAfterDeleteAsync(
        AppDbContext db,
        IReadOnlyCollection<int> deletedConversationIds,
        int roleId,
        CancellationToken ct)
    {
        var orphanSessions = await db.SceneSessions
            .Where(session => session.MainRoleId == roleId && session.Status != SceneSessionStatus.Closed)
            .ToListAsync(ct);

        var invalidConversationIds = deletedConversationIds.Where(id => id > 0).ToHashSet();
        foreach (var session in orphanSessions)
        {
            if (session.TransientConversationId is int conversationId)
                invalidConversationIds.Add(conversationId);
            session.Status = SceneSessionStatus.Closed;
            session.EndedAt = DateTime.UtcNow;
            session.TransientConversationId = null;
            if (string.IsNullOrWhiteSpace(session.Summary))
                session.Summary = "角色已被删除，相关自动场景一并结束。";
            session.ClosureReason = "删除角色";
            if (string.IsNullOrWhiteSpace(session.FinalTitleSnapshot))
                session.FinalTitleSnapshot = session.CurrentTitle;
        }

        if (invalidConversationIds.Count == 0) return;
        var stories = await db.StorySessions
            .Where(story => story.ActiveSceneConversationId != null &&
                            invalidConversationIds.Contains(story.ActiveSceneConversationId.Value))
            .ToListAsync(ct);
        foreach (var story in stories)
        {
            story.ActiveSceneConversationId = null;
            story.ActiveSceneSessionId = null;
            story.Revision++;
            story.UpdatedAt = DateTime.UtcNow;
        }
    }

    public async Task EnsurePresetsSeededAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        if (await db.Roles.AnyAsync(r => r.IsPreset, ct))
        {
            _logger.LogDebug("Preset roles already seeded.");
            return;
        }

        foreach (var preset in PresetRoles.All)
        {
            preset.IsPreset = true;
            db.Roles.Add(preset);
        }
        await db.SaveChangesAsync(ct);
        _logger.LogInformation("Seeded {Count} preset roles.", PresetRoles.All.Length);
    }
}
