using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatApp.Infrastructure.Repositories;

public class ChatHistoryService : IChatHistoryService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ILogger<ChatHistoryService> _logger;
    private readonly IVectorStore? _vectors;
    private readonly ISceneLifecycleService? _sceneLifecycle;
    private readonly IStoryRuntimeService? _storyRuntime;

    public ChatHistoryService(
        IDbContextFactory<AppDbContext> factory,
        ILogger<ChatHistoryService> logger,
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

    public async Task<IReadOnlyList<Conversation>> GetConversationsAsync(int? roleId = null, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var q = db.Conversations.AsNoTracking();
        if (roleId.HasValue) q = q.Where(c => c.RoleId == roleId.Value);
        return await q
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.UpdatedAt)
            .ToListAsync(ct);
    }

    public async Task<Conversation> CreateConversationAsync(int roleId, string? title = null, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var storySessionId = await ResolveStorySessionIdAsync(db, ct);
        var conv = new Conversation
        {
            RoleId = roleId,
            StorySessionId = storySessionId,
            Type = ConversationType.Private,
            Title = title ?? $"对话 {DateTime.Now:MM-dd HH:mm}",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Conversations.Add(conv);
        await db.SaveChangesAsync(ct);
        return conv;
    }

    public async Task<Conversation> CreateGroupConversationAsync(string title, IReadOnlyList<int> memberRoleIds,
        string? avatar = null, CancellationToken ct = default)
    {
        if (memberRoleIds is null || memberRoleIds.Count < 2)
            throw new ArgumentException("群聊至少需要 2 个成员角色。", nameof(memberRoleIds));

        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var storySessionId = await ResolveStorySessionIdAsync(db, ct);

        var conv = new Conversation
        {
            RoleId = null,
            StorySessionId = storySessionId,
            Type = ConversationType.Group,
            Title = string.IsNullOrWhiteSpace(title) ? $"群聊 {DateTime.Now:MM-dd HH:mm}" : title,
            Avatar = avatar?.Trim() ?? string.Empty,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Conversations.Add(conv);
        await db.SaveChangesAsync(ct);

        for (int i = 0; i < memberRoleIds.Count; i++)
        {
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = conv.Id,
                RoleId = memberRoleIds[i],
                DisplayOrder = i,
                JoinedAt = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return conv;
    }

    public async Task<IReadOnlyList<ConversationMember>> GetMembersAsync(int conversationId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.ConversationMembers.AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.Presence == SceneParticipantPresence.Present)
            .OrderBy(m => m.DisplayOrder)
            .ToListAsync(ct);
    }

    public async Task<Conversation?> GetConversationAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Conversations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
    }

    public async Task<Conversation> UpdatePrivateSceneAsync(
        int conversationId,
        string sceneName,
        string location,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conversation = await db.Conversations.FirstOrDefaultAsync(item => item.Id == conversationId, ct)
            ?? throw new InvalidOperationException("私聊会话不存在。");
        if (conversation.Type != ConversationType.Private)
            throw new InvalidOperationException("只能通过此入口更新私聊场景。");
        if (!string.IsNullOrWhiteSpace(sceneName)) conversation.SceneName = sceneName.Trim();
        if (!string.IsNullOrWhiteSpace(location)) conversation.SceneLocation = location.Trim();
        conversation.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return conversation;
    }

    public async Task<IReadOnlyList<Message>> GetMessagesAsync(int conversationId, int limit = 1000, CancellationToken ct = default, int? beforeId = null)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conversation = await db.Conversations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == conversationId, ct);
        var q = db.Messages.AsNoTracking()
            .Include(m => m.Attachments)
            .Where(m => m.ConversationId == conversationId ||
                (conversation != null && conversation.Origin == ConversationOrigin.AutoScene &&
                 conversation.ParentConversationId != null && conversation.SceneSourceMessageIdThrough != null &&
                 m.ConversationId == conversation.ParentConversationId && m.Id <= conversation.SceneSourceMessageIdThrough));
        if (beforeId.HasValue)
            q = q.Where(m => m.Id < beforeId.Value);
        var recent = await q
            .OrderByDescending(m => m.Id)
            .Take(limit)
            .ToListAsync(ct);
        recent.Reverse();
        return recent;
    }

    public async Task<Message> AddMessageAsync(Message message, CancellationToken ct = default)
    {
        message.CreatedAt = DateTime.UtcNow;
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var conv = await db.Conversations.FirstOrDefaultAsync(c => c.Id == message.ConversationId, ct);
            if (conv is null)
                throw new InvalidOperationException("会话不存在，消息未保存。");
            db.Messages.Add(message);
            conv.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return message;
        }
        catch
        {
            DeleteAttachmentFiles(message.Attachments.Select(a => a.StorageKey));
            throw;
        }
    }

    public async Task DeleteMessageAsync(int messageId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var msg = await db.Messages.Include(m => m.Attachments).FirstOrDefaultAsync(m => m.Id == messageId, ct);
        if (msg is null) return;
        var storageKeys = msg.Attachments.Select(a => a.StorageKey).ToList();
        db.MessageAttachments.RemoveRange(msg.Attachments);
        db.Messages.Remove(msg);
        await db.SaveChangesAsync(ct);
        DeleteAttachmentFiles(storageKeys);
    }

    public async Task<int> DeleteMessagesFromAsync(int conversationId, int messageIdInclusive, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var targetMessages = await db.Messages
            .Where(m => m.ConversationId == conversationId && m.Id >= messageIdInclusive)
            .Select(m => new { m.Id, m.DialogueTurnId })
            .ToListAsync(ct);
        var targets = targetMessages.Select(message => message.Id).ToList();
        if (targets.Count == 0) return 0;

        var affectedTurnIds = targetMessages
            .Where(message => message.DialogueTurnId.HasValue)
            .Select(message => message.DialogueTurnId!.Value)
            .Distinct()
            .ToList();
        var affectedTurns = await db.DialogueTurns
            .Where(turn => affectedTurnIds.Contains(turn.Id))
            .ToListAsync(ct);
        var invalidatedVectorIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in affectedTurns.GroupBy(turn => new
                 {
                     turn.StorySessionId,
                     turn.MemoryScopeKind,
                     turn.MemoryScopeId
                 }))
        {
            var firstTurnIndex = scope.Min(turn => turn.TurnIndex);
            var memories = await db.MemoryEntries
                .Where(entry => entry.StorySessionId == scope.Key.StorySessionId &&
                                entry.ScopeKind == scope.Key.MemoryScopeKind &&
                                entry.ScopeId == scope.Key.MemoryScopeId &&
                                entry.EndTurnIndex.HasValue &&
                                entry.EndTurnIndex.Value >= firstTurnIndex)
                .ToListAsync(ct);
            var memoryIds = memories.Select(memory => memory.Id).ToList();
            foreach (var externalId in memories.Select(memory => memory.ExternalId)
                         .Where(id => !string.IsNullOrWhiteSpace(id)))
                invalidatedVectorIds.Add(externalId);
            if (memoryIds.Count > 0)
            {
                db.MemoryEntryParticipants.RemoveRange(db.MemoryEntryParticipants
                    .Where(binding => memoryIds.Contains(binding.MemoryEntryId)));
                db.MemoryEntries.RemoveRange(memories);
            }

            var checkpoint = await db.MemoryCheckpoints.FirstOrDefaultAsync(item =>
                item.StorySessionId == scope.Key.StorySessionId &&
                item.ScopeKind == scope.Key.MemoryScopeKind &&
                item.ScopeId == scope.Key.MemoryScopeId, ct);
            if (checkpoint is not null && checkpoint.LastSummarizedTurnIndex >= firstTurnIndex)
            {
                var previousEnd = await db.MemoryEntries.AsNoTracking()
                    .Where(entry => entry.StorySessionId == scope.Key.StorySessionId &&
                                    entry.ScopeKind == scope.Key.MemoryScopeKind &&
                                    entry.ScopeId == scope.Key.MemoryScopeId &&
                                    entry.EndTurnIndex.HasValue &&
                                    entry.EndTurnIndex.Value < firstTurnIndex)
                    .MaxAsync(entry => (int?)entry.EndTurnIndex, ct);
                checkpoint.LastSummarizedTurnIndex = previousEnd ?? -1;
            }
        }

        foreach (var turn in affectedTurns)
        {
            turn.Status = DialogueTurnStatus.Abandoned;
            turn.CompletedAt = null;
        }

        var attachments = await db.MessageAttachments.Where(a => targets.Contains(a.MessageId)).ToListAsync(ct);
        var storageKeys = attachments.Select(a => a.StorageKey).ToList();
        db.MessageAttachments.RemoveRange(attachments);
        db.Messages.RemoveRange(db.Messages.Where(m => targets.Contains(m.Id)));
        await db.SaveChangesAsync(ct);
        DeleteAttachmentFiles(storageKeys);
        if (_vectors is not null)
        {
            foreach (var vectorId in invalidatedVectorIds)
            {
                try
                {
                    await _vectors.DeleteAsync(vectorId, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete invalidated memory vector {VectorId}.", vectorId);
                }
            }
        }
        return targets.Count;
    }

    public async Task RenameConversationAsync(int conversationId, string title, CancellationToken ct = default)
    {
        var normalized = title.Trim();
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conv = await db.Conversations.FirstOrDefaultAsync(c => c.Id == conversationId, ct);
        if (conv is null || string.IsNullOrWhiteSpace(normalized)) return;
        conv.Title = normalized;
        await db.SaveChangesAsync(ct);
    }

    public async Task SetConversationPinnedAsync(int conversationId, bool pinned, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conv = await db.Conversations.FirstOrDefaultAsync(c => c.Id == conversationId, ct);
        if (conv is null || conv.IsPinned == pinned) return;
        conv.IsPinned = pinned;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteConversationAsync(int conversationId, CancellationToken ct = default)
    {
        // Close live auto-scene state before deleting its parent private conversation.
        await CloseRelatedScenesBeforeConversationDeleteAsync(conversationId, ct);

        await using var db = await _factory.CreateDbContextAsync(ct);
        var conv = await db.Conversations.FirstOrDefaultAsync(c => c.Id == conversationId, ct);
        if (conv is null) return;

        var deletedConversationIds = new List<int> { conversationId };
        if (conv.Type == ConversationType.Private)
        {
            deletedConversationIds.AddRange(await db.Conversations
                .Where(c => c.ParentConversationId == conversationId &&
                            c.Type == ConversationType.Group &&
                            c.Origin == ConversationOrigin.AutoScene)
                .Select(c => c.Id)
                .ToListAsync(ct));
        }
        deletedConversationIds = deletedConversationIds.Distinct().ToList();

        var messageIds = await db.Messages.Where(m => deletedConversationIds.Contains(m.ConversationId))
            .Select(m => m.Id).ToListAsync(ct);
        var attachments = await db.MessageAttachments.Where(a => messageIds.Contains(a.MessageId)).ToListAsync(ct);
        var storageKeys = attachments.Select(a => a.StorageKey).ToList();
        var memories = await db.MemoryEntries
            .Where(m => m.ConversationId != null && deletedConversationIds.Contains(m.ConversationId.Value))
            .ToListAsync(ct);
        var memoryIds = memories.Select(memory => memory.Id).ToList();
        var memoryVectorIds = memories.Select(m => m.ExternalId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var sceneSessionIds = await db.Conversations
            .Where(c => deletedConversationIds.Contains(c.Id) && c.SceneSessionId != null)
            .Select(c => c.SceneSessionId!.Value)
            .Distinct()
            .ToListAsync(ct);
        var sessions = await db.SceneSessions
            .Where(session => sceneSessionIds.Contains(session.Id) && session.Status != SceneSessionStatus.Closed)
            .ToListAsync(ct);
        foreach (var session in sessions)
        {
            session.Status = SceneSessionStatus.Closed;
            session.EndedAt = DateTime.UtcNow;
            session.TransientConversationId = null;
            if (string.IsNullOrWhiteSpace(session.Summary))
                session.Summary = "关联会话已被删除，场景自动结束。";
            session.ClosureReason = "删除会话";
            if (string.IsNullOrWhiteSpace(session.FinalTitleSnapshot))
                session.FinalTitleSnapshot = session.CurrentTitle;
        }

        var stories = await db.StorySessions
            .Where(story => story.ActiveSceneConversationId != null &&
                            deletedConversationIds.Contains(story.ActiveSceneConversationId.Value))
            .ToListAsync(ct);
        foreach (var story in stories)
        {
            story.ActiveSceneConversationId = null;
            story.ActiveSceneSessionId = null;
            story.Revision++;
            story.UpdatedAt = DateTime.UtcNow;
        }

        db.MessageAttachments.RemoveRange(attachments);
        db.Messages.RemoveRange(db.Messages.Where(m => deletedConversationIds.Contains(m.ConversationId)));
        db.ConversationMembers.RemoveRange(db.ConversationMembers.Where(m => deletedConversationIds.Contains(m.ConversationId)));
        db.MemoryEntryParticipants.RemoveRange(
            db.MemoryEntryParticipants.Where(binding => memoryIds.Contains(binding.MemoryEntryId)));
        db.MemoryEntries.RemoveRange(memories);
        db.Conversations.RemoveRange(db.Conversations.Where(c => deletedConversationIds.Contains(c.Id)));
        await db.SaveChangesAsync(ct);
        DeleteAttachmentFiles(storageKeys);
        if (_vectors is not null)
        {
            foreach (var vectorId in memoryVectorIds)
            {
                try
                {
                    await _vectors.DeleteAsync(vectorId, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete memory vector {VectorId} after deleting conversation {ConversationId}.",
                        vectorId, conversationId);
                }
            }
        }

        if (_storyRuntime is not null)
        {
            try
            {
                await _storyRuntime.GetOrCreateAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Story-lock repair after conversation deletion {ConversationId} failed.", conversationId);
            }
        }
    }

    private async Task CloseRelatedScenesBeforeConversationDeleteAsync(int conversationId, CancellationToken ct)
    {
        if (_sceneLifecycle is null) return;

        List<int> sceneConversationIds = [];
        await using (var db = await _factory.CreateDbContextAsync(ct))
        {
            var conv = await db.Conversations.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == conversationId, ct);
            if (conv is null) return;

            if (conv.Type == ConversationType.Group &&
                conv.Origin == ConversationOrigin.AutoScene &&
                conv.SceneSessionId is int autoSceneSessionId)
            {
                var session = await db.SceneSessions.AsNoTracking()
                    .FirstOrDefaultAsync(item => item.Id == autoSceneSessionId, ct);
                if (session is { Status: not SceneSessionStatus.Closed, TransientConversationId: var transientId } &&
                    transientId == conv.Id)
                    sceneConversationIds.Add(conv.Id);
            }
            else if (conv.Type == ConversationType.Private)
            {
                sceneConversationIds = await db.Conversations
                    .Where(c => c.ParentConversationId == conv.Id &&
                                c.Type == ConversationType.Group &&
                                c.Origin == ConversationOrigin.AutoScene &&
                                c.SceneSessionId != null)
                    .Select(c => c.Id)
                    .ToListAsync(ct);
            }
        }

        foreach (var sceneConversationId in sceneConversationIds)
        {
            try
            {
                await _sceneLifecycle.CloseAsync(
                    sceneConversationId,
                    "所属会话已被删除，场景自动结束。",
                    "删除会话",
                    ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to close scene {ConversationId} before deleting conversation {ParentConversationId}.",
                    sceneConversationId, conversationId);
            }
        }
    }

    public async Task<IReadOnlyList<Message>> SearchAsync(string keyword, int? conversationId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return Array.Empty<Message>();
        await using var db = await _factory.CreateDbContextAsync(ct);
        var pattern = $"%{keyword}%";
        var q = db.Messages.AsNoTracking().Include(m => m.Attachments)
            .Where(m => EF.Functions.Like(m.Content, pattern));
        if (conversationId.HasValue) q = q.Where(m => m.ConversationId == conversationId.Value);
        return await q.OrderByDescending(m => m.Id).Take(200).ToListAsync(ct);
    }

    private static void DeleteAttachmentFiles(IEnumerable<string> storageKeys)
    {
        foreach (var key in storageKeys.Where(k => !string.IsNullOrWhiteSpace(k)))
        {
            try
            {
                var path = AppPaths.ResolveMessageAttachmentStorageKey(key);
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // Database state is authoritative; stale files may be cleaned manually.
            }
        }
    }

    private static async Task<int> ResolveStorySessionIdAsync(AppDbContext db, CancellationToken ct)
    {
        var story = await db.StorySessions.OrderBy(item => item.Id).FirstOrDefaultAsync(ct);
        if (story is not null) return story.Id;
        story = new StorySession();
        db.StorySessions.Add(story);
        await db.SaveChangesAsync(ct);
        return story.Id;
    }
}
