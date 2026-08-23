using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatApp.Infrastructure.Repositories;

public sealed class SceneLifecycleService : ISceneLifecycleService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly IVectorStore? _vectors;
    private readonly ILogger<SceneLifecycleService>? _logger;

    public SceneLifecycleService(
        IDbContextFactory<AppDbContext> factory,
        IVectorStore? vectors = null,
        ILogger<SceneLifecycleService>? logger = null)
    {
        _factory = factory;
        _vectors = vectors;
        _logger = logger;
    }

    public async Task<Conversation?> FindActiveForParentAsync(int parentConversationId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Conversations.AsNoTracking().FirstOrDefaultAsync(c =>
            c.Origin == ConversationOrigin.AutoScene &&
            c.ParentConversationId == parentConversationId &&
            c.Type == ConversationType.Group, ct);
    }

    public async Task<Conversation> OpenAsync(SceneOpenRequest request, CancellationToken ct = default)
    {
        if (request.Guests.Count == 0) throw new ArgumentException("自动场景至少需要一位入镜角色。", nameof(request));

        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var parent = await db.Conversations.FirstOrDefaultAsync(c => c.Id == request.ParentConversationId, ct)
            ?? throw new InvalidOperationException("主私聊不存在。");
        if (parent.Type != ConversationType.Private || parent.RoleId != request.MainRoleId)
            throw new InvalidOperationException("自动场景只能从匹配主角色的私聊创建。");

        var existing = await db.Conversations.FirstOrDefaultAsync(c =>
            c.Origin == ConversationOrigin.AutoScene && c.ParentConversationId == parent.Id, ct);
        if (existing is not null) return existing;

        var mainRole = await db.Roles.AsNoTracking().FirstAsync(r => r.Id == request.MainRoleId, ct);
        var location = string.IsNullOrWhiteSpace(request.Location) ? "当前场景" : request.Location.Trim();
        var displayTime = string.IsNullOrWhiteSpace(request.DisplayTime)
            ? DateTime.Now.ToString("MM-dd HH:mm")
            : request.DisplayTime.Trim();
        var scene = new SceneSession
        {
            ParentConversationId = parent.Id,
            MainRoleId = mainRole.Id,
            Status = SceneSessionStatus.Opening,
            Location = location,
            DisplayTime = displayTime,
            SourceMessageIdThrough = request.SourceMessageIdThrough,
            StartedAt = DateTime.UtcNow
        };
        db.SceneSessions.Add(scene);
        await db.SaveChangesAsync(ct);

        var conversation = new Conversation
        {
            Type = ConversationType.Group,
            RoleId = null,
            Origin = ConversationOrigin.AutoScene,
            ParentConversationId = parent.Id,
            SceneSessionId = scene.Id,
            SceneSourceMessageIdThrough = request.SourceMessageIdThrough,
            SceneLocation = location,
            Title = $"{mainRole.Name}+{displayTime}+{location}",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync(ct);

        var participantMap = new List<(int RoleId, SceneParticipantSource Source)>
        {
            (mainRole.Id, SceneParticipantSource.MainRole)
        };
        participantMap.AddRange(request.Guests);
        var distinct = participantMap.GroupBy(x => x.RoleId).Select(g => g.First()).ToList();
        for (var index = 0; index < distinct.Count; index++)
        {
            var joinedAt = DateTime.UtcNow;
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = conversation.Id,
                RoleId = distinct[index].RoleId,
                DisplayOrder = index,
                Presence = SceneParticipantPresence.Present,
                EntrySource = distinct[index].Source,
                JoinedAt = joinedAt
            });
            db.SceneSessionParticipants.Add(new SceneSessionParticipant
            {
                SceneSessionId = scene.Id,
                RoleId = distinct[index].RoleId,
                EntrySource = distinct[index].Source,
                JoinedAt = joinedAt
            });
        }

        scene.TransientConversationId = conversation.Id;
        scene.Status = SceneSessionStatus.Active;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return conversation;
    }

    public async Task AddParticipantAsync(int conversationId, int roleId, SceneParticipantSource source, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var scene = await RequireAutoSceneAsync(db, conversationId, ct);
        var member = await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == scene.Id && m.RoleId == roleId, ct);
        if (member is null)
        {
            var order = await db.ConversationMembers.Where(m => m.ConversationId == scene.Id).CountAsync(ct);
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = scene.Id,
                RoleId = roleId,
                DisplayOrder = order,
                EntrySource = source,
                Presence = SceneParticipantPresence.Present,
                JoinedAt = DateTime.UtcNow
            });
            db.SceneSessionParticipants.Add(new SceneSessionParticipant
            {
                SceneSessionId = scene.SceneSessionId!.Value,
                RoleId = roleId,
                EntrySource = source,
                JoinedAt = DateTime.UtcNow
            });
        }
        else
        {
            member.Presence = SceneParticipantPresence.Present;
            member.EntrySource = source;
            var participant = await db.SceneSessionParticipants.FirstOrDefaultAsync(p =>
                p.SceneSessionId == scene.SceneSessionId && p.RoleId == roleId, ct);
            if (participant is not null)
            {
                participant.EntrySource = source;
                participant.LeftAt = null;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveParticipantAsync(int conversationId, int roleId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var scene = await RequireAutoSceneAsync(db, conversationId, ct);
        var mainRoleId = await db.SceneSessions.Where(s => s.Id == scene.SceneSessionId).Select(s => s.MainRoleId).SingleAsync(ct);
        if (roleId == mainRoleId) return;
        var member = await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == scene.Id && m.RoleId == roleId, ct);
        if (member is null) return;

        member.Presence = SceneParticipantPresence.Left;
        var participant = await db.SceneSessionParticipants.FirstOrDefaultAsync(p =>
            p.SceneSessionId == scene.SceneSessionId && p.RoleId == roleId, ct);
        if (participant is not null) participant.LeftAt = DateTime.UtcNow;

        // Only application-created hidden roles are disposable. Visible roles belong to the
        // user's role library (including presets) and leaving a scene must never delete them.
        var isTemporaryRole = await db.Roles.AnyAsync(role => role.Id == roleId && role.IsHiddenSceneRole, ct);
        var usedElsewhere = isTemporaryRole && await db.ConversationMembers.AnyAsync(other =>
            other.ConversationId != scene.Id && other.RoleId == roleId &&
            other.Presence == SceneParticipantPresence.Present, ct);
        var ownsPrivateConversation = isTemporaryRole && await db.Conversations.AnyAsync(conversation =>
            conversation.RoleId == roleId, ct);
        var memoryVectorIds = isTemporaryRole && !usedElsewhere && !ownsPrivateConversation
            ? await db.MemoryEntries
                .Where(memory => memory.RoleId == roleId && memory.ExternalId != string.Empty)
                .Select(memory => memory.ExternalId)
                .Distinct()
                .ToListAsync(ct)
            : new List<string>();

        if (isTemporaryRole && !usedElsewhere && !ownsPrivateConversation)
        {
            db.MemoryEntries.RemoveRange(db.MemoryEntries.Where(memory => memory.RoleId == roleId));
            db.RoleKnowledgeGroups.RemoveRange(db.RoleKnowledgeGroups.Where(binding => binding.RoleId == roleId));
            db.Roles.RemoveRange(db.Roles.Where(role => role.Id == roleId && role.IsHiddenSceneRole));
        }
        await db.SaveChangesAsync(ct);
        await DeleteMemoryVectorsAsync(memoryVectorIds);
    }

    public async Task UpdateLocationAsync(int conversationId, string location, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(location)) return;
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conversation = await RequireAutoSceneAsync(db, conversationId, ct);
        var session = await db.SceneSessions.SingleAsync(s => s.Id == conversation.SceneSessionId, ct);
        conversation.SceneLocation = location.Trim();
        conversation.Title = $"{conversation.Title.Split('+')[0]}+{session.DisplayTime}+{conversation.SceneLocation}";
        session.Location = conversation.SceneLocation;
        await db.SaveChangesAsync(ct);
    }

    public async Task<SceneCloseResult> CloseAsync(int conversationId, string summary, string reason, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var conversation = await RequireAutoSceneAsync(db, conversationId, ct);
        var session = await db.SceneSessions.SingleAsync(s => s.Id == conversation.SceneSessionId, ct);
        session.Status = SceneSessionStatus.Closing;
        await db.SaveChangesAsync(ct);

        var sceneRoleIds = await db.ConversationMembers
            .Where(member => member.ConversationId == conversation.Id)
            .Select(member => member.RoleId)
            .Distinct()
            .ToListAsync(ct);
        var temporaryRoleIds = await db.Roles
            .Where(role => role.IsHiddenSceneRole && role.Id != session.MainRoleId && sceneRoleIds.Contains(role.Id))
            .Select(role => role.Id)
            .ToListAsync(ct);
        if (temporaryRoleIds.Count > 0)
        {
            var usedByOtherConversations = await db.ConversationMembers
                .Where(member => member.ConversationId != conversation.Id &&
                    temporaryRoleIds.Contains(member.RoleId) &&
                    member.Presence == SceneParticipantPresence.Present)
                .Select(member => member.RoleId)
                .Distinct()
                .ToListAsync(ct);
            var ownsPrivateConversation = await db.Conversations
                .Where(item => item.RoleId.HasValue && temporaryRoleIds.Contains(item.RoleId.Value))
                .Select(item => item.RoleId!.Value)
                .Distinct()
                .ToListAsync(ct);
            temporaryRoleIds = temporaryRoleIds
                .Except(usedByOtherConversations)
                .Except(ownsPrivateConversation)
                .ToList();
        }
        var temporaryMemoryVectorIds = temporaryRoleIds.Count == 0
            ? new List<string>()
            : await db.MemoryEntries
                .Where(memory => temporaryRoleIds.Contains(memory.RoleId) && memory.ExternalId != string.Empty)
                .Select(memory => memory.ExternalId)
                .Distinct()
                .ToListAsync(ct);

        var messages = await db.Messages.Where(m => m.ConversationId == conversation.Id).ToListAsync(ct);
        foreach (var message in messages)
        {
            message.ConversationId = session.ParentConversationId;
            message.SceneSessionId = session.Id;
        }
        var memories = await db.MemoryEntries.Where(m => m.ConversationId == conversation.Id).ToListAsync(ct);
        foreach (var memory in memories) memory.ConversationId = session.ParentConversationId;

        var normalizedSummary = string.IsNullOrWhiteSpace(summary)
            ? $"多角色场景于{session.DisplayTime}在{session.Location}结束。"
            : summary.Trim();
        session.Summary = normalizedSummary;
        session.ClosureReason = reason?.Trim() ?? string.Empty;
        session.Status = SceneSessionStatus.Closed;
        session.EndedAt = DateTime.UtcNow;
        session.TransientConversationId = null;

        var parent = await db.Conversations.SingleAsync(c => c.Id == session.ParentConversationId, ct);
        parent.UpdatedAt = DateTime.UtcNow;
        db.ConversationMembers.RemoveRange(db.ConversationMembers.Where(m => m.ConversationId == conversation.Id));
        db.Conversations.Remove(conversation);
        if (temporaryRoleIds.Count > 0)
        {
            db.MemoryEntries.RemoveRange(db.MemoryEntries.Where(memory => temporaryRoleIds.Contains(memory.RoleId)));
            db.RoleKnowledgeGroups.RemoveRange(db.RoleKnowledgeGroups.Where(binding => temporaryRoleIds.Contains(binding.RoleId)));
            db.Roles.RemoveRange(db.Roles.Where(role => temporaryRoleIds.Contains(role.Id)));
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await DeleteMemoryVectorsAsync(temporaryMemoryVectorIds);
        return new SceneCloseResult(session.ParentConversationId, session.Id, messages.Count);
    }

    private async Task DeleteMemoryVectorsAsync(IReadOnlyList<string> vectorIds)
    {
        if (_vectors is null) return;
        foreach (var vectorId in vectorIds)
        {
            try
            {
                await _vectors.DeleteAsync(vectorId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to delete memory vector for temporary scene role.");
            }
        }
    }

    private static async Task<Conversation> RequireAutoSceneAsync(AppDbContext db, int conversationId, CancellationToken ct)
    {
        var conversation = await db.Conversations.FirstOrDefaultAsync(c => c.Id == conversationId, ct)
            ?? throw new InvalidOperationException("场景会话不存在。");
        if (conversation.Type != ConversationType.Group || conversation.Origin != ConversationOrigin.AutoScene ||
            conversation.ParentConversationId is null || conversation.SceneSessionId is null)
            throw new InvalidOperationException("拒绝操作：该会话不是应用自动创建的场景群聊。");
        return conversation;
    }
}
