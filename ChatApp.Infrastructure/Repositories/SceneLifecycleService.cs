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
        return await (from conversation in db.Conversations.AsNoTracking()
                      join session in db.SceneSessions.AsNoTracking()
                          on conversation.SceneSessionId equals session.Id
                      where conversation.Origin == ConversationOrigin.AutoScene &&
                            conversation.ParentConversationId == parentConversationId &&
                            conversation.Type == ConversationType.Group &&
                            session.Status == SceneSessionStatus.Active
                      select conversation).FirstOrDefaultAsync(ct);
    }

    public async Task<Conversation?> FindActiveForRoleAsync(int roleId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await (from conversation in db.Conversations.AsNoTracking()
                      join member in db.ConversationMembers.AsNoTracking()
                          on conversation.Id equals member.ConversationId
                      join session in db.SceneSessions.AsNoTracking()
                          on conversation.SceneSessionId equals session.Id
                      where conversation.Origin == ConversationOrigin.AutoScene &&
                            conversation.Type == ConversationType.Group &&
                            session.Status == SceneSessionStatus.Active &&
                            member.RoleId == roleId &&
                            member.Presence == SceneParticipantPresence.Present
                      orderby conversation.UpdatedAt descending
                      select conversation).FirstOrDefaultAsync(ct);
    }

    public async Task<Conversation> OpenAsync(SceneOpenRequest request, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var parent = await db.Conversations.FirstOrDefaultAsync(c => c.Id == request.ParentConversationId, ct)
            ?? throw new InvalidOperationException("主私聊不存在。");
        if (parent.Type != ConversationType.Private || parent.RoleId != request.MainRoleId)
            throw new InvalidOperationException("自动场景只能从匹配主角色的私聊创建。");
        var pendingGuests = await MaterializePendingRolesAsync(db, request.PendingGuests, ct);
        var allGuests = request.Guests
            .Concat(pendingGuests)
            .GroupBy(guest => guest.RoleId)
            .Select(group => group.Last())
            .ToList();

        var story = parent.StorySessionId is int storyId
            ? await db.StorySessions.FirstOrDefaultAsync(item => item.Id == storyId, ct)
            : null;
        if (story is null)
        {
            story = await db.StorySessions.OrderBy(item => item.Id).FirstOrDefaultAsync(ct) ?? new StorySession();
            if (story.Id == 0) db.StorySessions.Add(story);
            await db.SaveChangesAsync(ct);
            parent.StorySessionId = story.Id;
        }
        if (story.ActiveSceneConversationId is int activeSceneConversationId)
        {
            var active = await db.Conversations.FirstOrDefaultAsync(item => item.Id == activeSceneConversationId, ct);
            if (active?.ParentConversationId == parent.Id) return active;
            throw new InvalidOperationException("当前剧情时间已有活动场景，请先结束该场景。");
        }

        var existing = await db.Conversations.FirstOrDefaultAsync(c =>
            c.Origin == ConversationOrigin.AutoScene && c.ParentConversationId == parent.Id, ct);
        if (existing is not null) return existing;

        var mainRole = await db.Roles.AsNoTracking().FirstAsync(r => r.Id == request.MainRoleId, ct);
        var location = string.IsNullOrWhiteSpace(request.Location) ? "当前场景" : request.Location.Trim();
        var sceneName = string.IsNullOrWhiteSpace(request.SceneName)
            ? location == "当前场景" ? "当前场景" : $"{location}交谈"
            : request.SceneName.Trim();
        var displayTime = string.IsNullOrWhiteSpace(request.DisplayTime)
            ? NarrativeDisplay.FormatTime(story.DayIndex, story.Period, story.MinuteOfDay)
            : request.DisplayTime.Trim();
        var scene = new SceneSession
        {
            ParentConversationId = parent.Id,
            MainRoleId = mainRole.Id,
            Status = SceneSessionStatus.Opening,
            SceneName = sceneName,
            Location = location,
            DisplayTime = displayTime,
            StartDayIndex = story.DayIndex,
            StartPeriod = story.Period,
            StartMinuteOfDay = story.MinuteOfDay,
            CurrentDayIndex = story.DayIndex,
            CurrentPeriod = story.Period,
            CurrentMinuteOfDay = story.MinuteOfDay,
            SourceMessageIdThrough = request.SourceMessageIdThrough,
            StartedAt = DateTime.UtcNow
        };
        db.SceneSessions.Add(scene);
        await db.SaveChangesAsync(ct);

        var guestIds = allGuests.Select(item => item.RoleId).Distinct().ToList();
        if (await db.Roles.CountAsync(role => guestIds.Contains(role.Id), ct) != guestIds.Count)
            throw new InvalidOperationException("场景包含不存在的参与角色。");
        var guestNames = await db.Roles.AsNoTracking()
            .Where(role => guestIds.Contains(role.Id))
            .ToDictionaryAsync(role => role.Id, role => role.Name, ct);
        var participantNames = new[] { mainRole.Name }
            .Concat(allGuests.Select(item => guestNames.GetValueOrDefault(item.RoleId, $"角色 #{item.RoleId}")))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var title = NarrativeDisplay.FormatSceneTitle(
            sceneName, story.DayIndex, story.Period, story.MinuteOfDay, participantNames);
        scene.CurrentTitle = title;

        var conversation = new Conversation
        {
            Type = ConversationType.Group,
            RoleId = null,
            StorySessionId = story.Id,
            Origin = ConversationOrigin.AutoScene,
            ParentConversationId = parent.Id,
            SceneSessionId = scene.Id,
            SceneSourceMessageIdThrough = request.SourceMessageIdThrough,
            SceneLocation = location,
            SceneName = sceneName,
            Title = title,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync(ct);

        var participantMap = new List<(int RoleId, SceneParticipantSource Source)>
        {
            (mainRole.Id, SceneParticipantSource.MainRole)
        };
        participantMap.AddRange(allGuests);
        var distinct = participantMap.GroupBy(x => x.RoleId).Select(g => g.First()).ToList();
        var participantRoles = await db.Roles
            .Where(role => distinct.Select(item => item.RoleId).Contains(role.Id))
            .ToDictionaryAsync(role => role.Id, ct);
        for (var index = 0; index < distinct.Count; index++)
        {
            var joinedAt = DateTime.UtcNow;
            var participantRole = participantRoles[distinct[index].RoleId];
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
                RoleNameSnapshot = participantRole.Name,
                RoleAvatarSnapshot = participantRole.Avatar,
                JoinedDayIndex = story.DayIndex,
                JoinedPeriod = story.Period,
                JoinedMinuteOfDay = story.MinuteOfDay,
                JoinedAt = joinedAt
            });
            if (participantRole.IsHiddenSceneRole && participantRole.CreatedForSceneSessionId is null)
                participantRole.CreatedForSceneSessionId = scene.Id;
        }

        scene.TransientConversationId = conversation.Id;
        scene.Status = SceneSessionStatus.Active;
        story.ActiveSceneConversationId = conversation.Id;
        story.ActiveSceneSessionId = scene.Id;
        story.Revision++;
        story.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return conversation;
    }

    public async Task AddParticipantAsync(int conversationId, int roleId, SceneParticipantSource source, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var scene = await RequireAutoSceneAsync(db, conversationId, ct);
        var session = await db.SceneSessions.SingleAsync(item => item.Id == scene.SceneSessionId, ct);
        var story = await RequireStoryAsync(db, scene, ct);
        var role = await db.Roles.FirstOrDefaultAsync(item => item.Id == roleId, ct)
            ?? throw new InvalidOperationException("入场角色不存在。");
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
                RoleNameSnapshot = role.Name,
                RoleAvatarSnapshot = role.Avatar,
                JoinedDayIndex = story.DayIndex,
                JoinedPeriod = story.Period,
                JoinedMinuteOfDay = story.MinuteOfDay,
                JoinedAt = DateTime.UtcNow
            });
            if (role.IsHiddenSceneRole && role.CreatedForSceneSessionId is null)
                role.CreatedForSceneSessionId = session.Id;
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
                participant.LeftDayIndex = null;
                participant.LeftPeriod = null;
                participant.LeftMinuteOfDay = null;
            }
        }
        await db.SaveChangesAsync(ct);
        await RefreshTitleAsync(db, scene, session, story, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveParticipantAsync(int conversationId, int roleId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var scene = await RequireAutoSceneAsync(db, conversationId, ct);
        var session = await db.SceneSessions.SingleAsync(s => s.Id == scene.SceneSessionId, ct);
        var story = await RequireStoryAsync(db, scene, ct);
        var mainRoleId = session.MainRoleId;
        if (roleId == mainRoleId) return;
        var member = await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == scene.Id && m.RoleId == roleId, ct);
        if (member is null) return;

        member.Presence = SceneParticipantPresence.Left;
        var participant = await db.SceneSessionParticipants.FirstOrDefaultAsync(p =>
            p.SceneSessionId == scene.SceneSessionId && p.RoleId == roleId, ct);
        if (participant is not null)
        {
            participant.LeftAt = DateTime.UtcNow;
            participant.LeftDayIndex = story.DayIndex;
            participant.LeftPeriod = story.Period;
            participant.LeftMinuteOfDay = story.MinuteOfDay;
        }

        // Hidden scene roles remain persisted until the scene closes so the same
        // grounded identity can re-enter without creating a duplicate role.
        await db.SaveChangesAsync(ct);
        await RefreshTitleAsync(db, scene, session, story, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateLocationAsync(int conversationId, string location, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(location)) return;
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conversation = await RequireAutoSceneAsync(db, conversationId, ct);
        var session = await db.SceneSessions.SingleAsync(s => s.Id == conversation.SceneSessionId, ct);
        var story = await RequireStoryAsync(db, conversation, ct);
        conversation.SceneLocation = location.Trim();
        session.Location = conversation.SceneLocation;
        await RefreshTitleAsync(db, conversation, session, story, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateSceneAsync(
        int conversationId,
        string sceneName,
        string location,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conversation = await RequireAutoSceneAsync(db, conversationId, ct);
        var session = await db.SceneSessions.SingleAsync(item => item.Id == conversation.SceneSessionId, ct);
        var story = await RequireStoryAsync(db, conversation, ct);
        if (!string.IsNullOrWhiteSpace(sceneName))
        {
            session.SceneName = sceneName.Trim();
            conversation.SceneName = session.SceneName;
        }
        if (!string.IsNullOrWhiteSpace(location))
        {
            session.Location = location.Trim();
            conversation.SceneLocation = session.Location;
        }
        await RefreshTitleAsync(db, conversation, session, story, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<Conversation> TransitionAsync(
        SceneTransitionRequest request,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var current = await RequireAutoSceneAsync(db, request.CurrentConversationId, ct);
        var session = await db.SceneSessions.SingleAsync(item => item.Id == current.SceneSessionId, ct);
        var story = await RequireStoryAsync(db, current, ct);
        var pendingGuests = await MaterializePendingRolesAsync(db, request.PendingGuests, ct);
        var entering = request.EnteringGuests
            .Concat(pendingGuests)
            .Where(guest => guest.RoleId != session.MainRoleId)
            .GroupBy(guest => guest.RoleId)
            .Select(group => group.Last())
            .ToList();
        var enteringIds = entering.Select(guest => guest.RoleId).ToList();
        if (await db.Roles.CountAsync(role => enteringIds.Contains(role.Id), ct) != enteringIds.Count)
            throw new InvalidOperationException("场景变更包含不存在的参与角色。");

        var members = await db.ConversationMembers
            .Where(member => member.ConversationId == current.Id)
            .ToListAsync(ct);
        var participants = await db.SceneSessionParticipants
            .Where(participant => participant.SceneSessionId == session.Id)
            .ToListAsync(ct);
        var roles = await db.Roles
            .Where(role => enteringIds.Contains(role.Id))
            .ToDictionaryAsync(role => role.Id, ct);
        var now = DateTime.UtcNow;

        foreach (var roleId in request.LeavingRoleIds.Distinct().Where(id => id != session.MainRoleId))
        {
            var member = members.FirstOrDefault(item => item.RoleId == roleId);
            if (member is not null) member.Presence = SceneParticipantPresence.Left;
            var participant = participants.FirstOrDefault(item => item.RoleId == roleId);
            if (participant is null) continue;
            participant.LeftAt = now;
            participant.LeftDayIndex = story.DayIndex;
            participant.LeftPeriod = story.Period;
            participant.LeftMinuteOfDay = story.MinuteOfDay;
        }

        var nextOrder = members.Count == 0 ? 0 : members.Max(member => member.DisplayOrder) + 1;
        foreach (var guest in entering)
        {
            var member = members.FirstOrDefault(item => item.RoleId == guest.RoleId);
            if (member is null)
            {
                member = new ConversationMember
                {
                    ConversationId = current.Id,
                    RoleId = guest.RoleId,
                    DisplayOrder = nextOrder++,
                    EntrySource = guest.Source,
                    Presence = SceneParticipantPresence.Present,
                    JoinedAt = now
                };
                db.ConversationMembers.Add(member);
                members.Add(member);
            }
            else
            {
                member.Presence = SceneParticipantPresence.Present;
                member.EntrySource = guest.Source;
            }

            var participant = participants.FirstOrDefault(item => item.RoleId == guest.RoleId);
            if (participant is null)
            {
                var role = roles[guest.RoleId];
                participant = new SceneSessionParticipant
                {
                    SceneSessionId = session.Id,
                    RoleId = guest.RoleId,
                    EntrySource = guest.Source,
                    RoleNameSnapshot = role.Name,
                    RoleAvatarSnapshot = role.Avatar,
                    JoinedDayIndex = story.DayIndex,
                    JoinedPeriod = story.Period,
                    JoinedMinuteOfDay = story.MinuteOfDay,
                    JoinedAt = now
                };
                db.SceneSessionParticipants.Add(participant);
                participants.Add(participant);
                if (role.IsHiddenSceneRole && role.CreatedForSceneSessionId is null)
                    role.CreatedForSceneSessionId = session.Id;
            }
            else
            {
                participant.EntrySource = guest.Source;
                participant.LeftAt = null;
                participant.LeftDayIndex = null;
                participant.LeftPeriod = null;
                participant.LeftMinuteOfDay = null;
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Location))
        {
            current.SceneLocation = request.Location.Trim();
            session.Location = current.SceneLocation;
        }
        if (!string.IsNullOrWhiteSpace(request.SceneName))
        {
            current.SceneName = request.SceneName.Trim();
            session.SceneName = current.SceneName;
        }
        story.Revision++;
        story.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await RefreshTitleAsync(db, current, session, story, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return current;
    }

    public async Task<ConversationPresentationSnapshot> GetPresentationAsync(
        int conversationId,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conversation = await db.Conversations.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == conversationId, ct)
            ?? throw new InvalidOperationException("会话不存在。");
        var participants = conversation.Type == ConversationType.Private
            ? await db.Roles.AsNoTracking()
                .Where(role => role.Id == conversation.RoleId)
                .Select(role => new ConversationParticipantSnapshot(role.Id, role.Name, role.Avatar, 0))
                .ToListAsync(ct)
            : await (from member in db.ConversationMembers.AsNoTracking()
                     join role in db.Roles.AsNoTracking() on member.RoleId equals role.Id
                     where member.ConversationId == conversation.Id &&
                           member.Presence == SceneParticipantPresence.Present
                     orderby member.DisplayOrder
                     select new ConversationParticipantSnapshot(
                         role.Id,
                         role.Name,
                         role.Avatar,
                         member.DisplayOrder)).ToListAsync(ct);
        return new ConversationPresentationSnapshot(
            conversation.Id,
            conversation.Type,
            conversation.Origin,
            conversation.Title,
            conversation.SceneName,
            conversation.SceneLocation,
            participants);
    }

    private static async Task<IReadOnlyList<(int RoleId, SceneParticipantSource Source)>> MaterializePendingRolesAsync(
        AppDbContext db,
        IReadOnlyList<PendingSceneRoleDraft>? drafts,
        CancellationToken ct)
    {
        if (drafts is null || drafts.Count == 0)
            return Array.Empty<(int RoleId, SceneParticipantSource Source)>();

        var result = new List<(int RoleId, SceneParticipantSource Source)>();
        foreach (var draft in drafts
                     .Where(item => !string.IsNullOrWhiteSpace(item.Name))
                     .GroupBy(item => item.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                     .Select(group => group.First()))
        {
            var name = draft.Name.Trim();
            var role = await db.Roles.FirstOrDefaultAsync(
                item => item.Name.ToLower() == name.ToLower(),
                ct);
            if (role is null)
            {
                role = new Role
                {
                    Name = name,
                    Avatar = draft.Avatar,
                    Description = "由当前角色知识库建立的临时场景角色",
                    Background = draft.Background,
                    UserPersona = draft.UserPersona,
                    IsHiddenSceneRole = true,
                    SceneSourceDocumentIds = MessageCitations.Format(draft.SourceDocumentIds),
                    PromptTemplateVersion = Role.CurrentPromptTemplateVersion
                };
                db.Roles.Add(role);
                await db.SaveChangesAsync(ct);
            }
            foreach (var groupId in draft.KnowledgeGroupIds.Where(id => id > 0).Distinct())
            {
                if (!await db.RoleKnowledgeGroups.AnyAsync(
                        binding => binding.RoleId == role.Id && binding.KnowledgeGroupId == groupId,
                        ct))
                {
                    db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup
                    {
                        RoleId = role.Id,
                        KnowledgeGroupId = groupId
                    });
                }
            }
            result.Add((role.Id, draft.Source));
        }
        await db.SaveChangesAsync(ct);
        return result;
    }

    public async Task<SceneCloseResult> CloseAsync(int conversationId, string summary, string reason,
        CancellationToken ct = default, string? destinationLocation = null)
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
            .Where(role => role.IsHiddenSceneRole &&
                           role.Id != session.MainRoleId &&
                           sceneRoleIds.Contains(role.Id) &&
                           role.CreatedForSceneSessionId == session.Id)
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
        var temporaryMemoryIds = temporaryRoleIds.Count == 0
            ? new List<int>()
            : await db.MemoryEntries
                .Where(memory => temporaryRoleIds.Contains(memory.RoleId))
                .Select(memory => memory.Id)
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
        var story = await RequireStoryAsync(db, conversation, ct);
        session.EndDayIndex = story.DayIndex;
        session.EndPeriod = story.Period;
        session.EndMinuteOfDay = story.MinuteOfDay;
        session.FinalTitleSnapshot = string.IsNullOrWhiteSpace(session.CurrentTitle)
            ? conversation.Title
            : session.CurrentTitle;
        session.TransientConversationId = null;

        var parent = await db.Conversations.SingleAsync(c => c.Id == session.ParentConversationId, ct);
        parent.UpdatedAt = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(destinationLocation) && destinationLocation != "当前场景" &&
            !destinationLocation.Trim().Equals(parent.SceneLocation, StringComparison.OrdinalIgnoreCase))
        {
            parent.SceneLocation = destinationLocation.Trim();
            parent.SceneName = parent.SceneLocation + "交谈";
        }
        var sceneTurns = await db.DialogueTurns
            .Where(turn => turn.SceneSessionId == session.Id)
            .ToListAsync(ct);
        foreach (var turn in sceneTurns) turn.ConversationId = parent.Id;
        db.ConversationMembers.RemoveRange(db.ConversationMembers.Where(m => m.ConversationId == conversation.Id));
        db.Conversations.Remove(conversation);
        if (temporaryRoleIds.Count > 0)
        {
            db.MemoryEntryParticipants.RemoveRange(db.MemoryEntryParticipants.Where(binding =>
                temporaryMemoryIds.Contains(binding.MemoryEntryId)));
            db.MemoryEntries.RemoveRange(db.MemoryEntries.Where(memory => temporaryRoleIds.Contains(memory.RoleId)));
            db.RoleKnowledgeGroups.RemoveRange(db.RoleKnowledgeGroups.Where(binding => temporaryRoleIds.Contains(binding.RoleId)));
            db.Roles.RemoveRange(db.Roles.Where(role => temporaryRoleIds.Contains(role.Id)));
        }
        if (story.ActiveSceneConversationId == conversation.Id)
        {
            story.ActiveSceneConversationId = null;
            story.ActiveSceneSessionId = null;
            story.Revision++;
            story.UpdatedAt = DateTime.UtcNow;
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

    private static async Task<StorySession> RequireStoryAsync(
        AppDbContext db,
        Conversation conversation,
        CancellationToken ct)
    {
        if (conversation.StorySessionId is int storyId)
            return await db.StorySessions.FirstAsync(item => item.Id == storyId, ct);
        var story = await db.StorySessions.OrderBy(item => item.Id).FirstOrDefaultAsync(ct) ?? new StorySession();
        if (story.Id == 0)
        {
            db.StorySessions.Add(story);
            await db.SaveChangesAsync(ct);
        }
        conversation.StorySessionId = story.Id;
        return story;
    }

    private static async Task RefreshTitleAsync(
        AppDbContext db,
        Conversation conversation,
        SceneSession session,
        StorySession story,
        CancellationToken ct)
    {
        var names = await (from member in db.ConversationMembers
                           join role in db.Roles on member.RoleId equals role.Id
                           where member.ConversationId == conversation.Id &&
                                 member.Presence == SceneParticipantPresence.Present
                           orderby member.DisplayOrder
                           select role.Name).ToListAsync(ct);
        session.CurrentDayIndex = story.DayIndex;
        session.CurrentPeriod = story.Period;
        session.CurrentMinuteOfDay = story.MinuteOfDay;
        session.DisplayTime = NarrativeDisplay.FormatTime(story.DayIndex, story.Period, story.MinuteOfDay);
        session.CurrentTitle = NarrativeDisplay.FormatSceneTitle(
            session.SceneName, story.DayIndex, story.Period, story.MinuteOfDay, names);
        conversation.SceneName = session.SceneName;
        conversation.Title = session.CurrentTitle;
        conversation.UpdatedAt = DateTime.UtcNow;
    }
}
