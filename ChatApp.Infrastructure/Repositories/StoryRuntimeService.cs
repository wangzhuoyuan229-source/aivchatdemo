using System.Text.RegularExpressions;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ChatApp.Infrastructure.Repositories;

public sealed class StoryRuntimeService : IStoryRuntimeService
{
    private readonly IDbContextFactory<AppDbContext> _factory;

    public StoryRuntimeService(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<StoryRuntimeSnapshot> GetOrCreateAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var story = await GetOrCreateEntityAsync(db, ct);
        return ToSnapshot(story);
    }

    public async Task<StoryRuntimeSnapshot> GetForConversationAsync(int conversationId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conversation = await db.Conversations.FirstOrDefaultAsync(item => item.Id == conversationId, ct)
            ?? throw new InvalidOperationException("会话不存在。");
        var story = conversation.StorySessionId is int storyId
            ? await db.StorySessions.FirstOrDefaultAsync(item => item.Id == storyId, ct)
            : null;
        if (story is null)
        {
            story = await GetOrCreateEntityAsync(db, ct);
            conversation.StorySessionId = story.Id;
            await db.SaveChangesAsync(ct);
        }
        return ToSnapshot(story);
    }

    public async Task<DialogueTurn> StartTurnAsync(int conversationId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var conversation = await db.Conversations.FirstOrDefaultAsync(item => item.Id == conversationId, ct)
            ?? throw new InvalidOperationException("会话不存在。");
        var story = conversation.StorySessionId is int storyId
            ? await db.StorySessions.FirstOrDefaultAsync(item => item.Id == storyId, ct)
            : null;
        if (story is null)
        {
            story = await GetOrCreateEntityAsync(db, ct);
            conversation.StorySessionId = story.Id;
        }
        if (story.ActiveSceneConversationId is int activeId && activeId != conversationId)
            throw new InvalidOperationException("当前剧情时间已有活动场景，请先返回该场景继续或结束剧情。");

        var open = await db.DialogueTurns.FirstOrDefaultAsync(item =>
            item.StorySessionId == story.Id && item.Status == DialogueTurnStatus.Started, ct);
        if (open is not null)
            throw new InvalidOperationException("上一轮对话仍在生成，请稍后再试。");

        var (scopeKind, scopeId) = ResolveMemoryScope(conversation);
        var turn = new DialogueTurn
        {
            StorySessionId = story.Id,
            TurnIndex = story.NextTurnIndex,
            ConversationId = conversation.Id,
            SceneSessionId = conversation.SceneSessionId,
            MemoryScopeKind = scopeKind,
            MemoryScopeId = scopeId,
            DayIndex = story.DayIndex,
            Period = story.Period,
            MinuteOfDay = story.MinuteOfDay,
            SceneNameSnapshot = ResolveSceneName(conversation),
            LocationSnapshot = conversation.SceneLocation,
            Status = DialogueTurnStatus.Started,
            StartedAt = DateTime.UtcNow
        };
        story.NextTurnIndex++;
        story.Revision++;
        story.UpdatedAt = DateTime.UtcNow;
        db.DialogueTurns.Add(turn);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return turn;
    }

    public async Task<DialogueTurn?> FindOpenTurnAsync(int storySessionId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.DialogueTurns.AsNoTracking()
            .Where(item => item.StorySessionId == storySessionId && item.Status == DialogueTurnStatus.Started)
            .OrderByDescending(item => item.TurnIndex)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<DialogueTurn> AttachOpenTurnAsync(
        int storySessionId,
        int conversationId,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var turn = await db.DialogueTurns.FirstOrDefaultAsync(item =>
            item.StorySessionId == storySessionId && item.Status == DialogueTurnStatus.Started, ct)
            ?? throw new InvalidOperationException("没有可以接续的对话轮次。");
        var conversation = await db.Conversations.FirstAsync(item => item.Id == conversationId, ct);
        var (scopeKind, scopeId) = ResolveMemoryScope(conversation);
        turn.ConversationId = conversation.Id;
        turn.SceneSessionId = conversation.SceneSessionId;
        turn.MemoryScopeKind = scopeKind;
        turn.MemoryScopeId = scopeId;
        turn.SceneNameSnapshot = ResolveSceneName(conversation);
        turn.LocationSnapshot = conversation.SceneLocation;
        await db.SaveChangesAsync(ct);
        return turn;
    }

    public async Task AttachUserMessageAsync(int dialogueTurnId, int userMessageId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var turn = await db.DialogueTurns.FirstAsync(item => item.Id == dialogueTurnId, ct);
        turn.UserMessageId = userMessageId;
        var message = await db.Messages.FirstOrDefaultAsync(item => item.Id == userMessageId, ct);
        if (message is not null) ApplySnapshot(message, turn);
        await db.SaveChangesAsync(ct);
    }

    public async Task<StoryRuntimeSnapshot> ApplyTimeCueAsync(
        int dialogueTurnId,
        string text,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var turn = await db.DialogueTurns.FirstAsync(item => item.Id == dialogueTurnId, ct);
        var story = await db.StorySessions.FirstAsync(item => item.Id == turn.StorySessionId, ct);
        var inferred = InferTime(text, story.DayIndex, story.Period, story.MinuteOfDay);
        if (inferred is not null &&
            (inferred.Value.DayIndex != story.DayIndex || inferred.Value.Period != story.Period ||
             inferred.Value.MinuteOfDay != story.MinuteOfDay))
        {
            var idempotencyKey = $"turn:{turn.Id}:time";
            var exists = await db.NarrativeTimelineEvents.AnyAsync(item => item.IdempotencyKey == idempotencyKey, ct);
            if (!exists)
            {
                db.NarrativeTimelineEvents.Add(new NarrativeTimelineEvent
                {
                    StorySessionId = story.Id,
                    DialogueTurnId = turn.Id,
                    SourceMessageId = turn.UserMessageId,
                    FromDayIndex = story.DayIndex,
                    FromPeriod = story.Period,
                    FromMinuteOfDay = story.MinuteOfDay,
                    ToDayIndex = inferred.Value.DayIndex,
                    ToPeriod = inferred.Value.Period,
                    ToMinuteOfDay = inferred.Value.MinuteOfDay,
                    Reason = inferred.Value.Reason,
                    IdempotencyKey = idempotencyKey
                });
                story.DayIndex = inferred.Value.DayIndex;
                story.Period = inferred.Value.Period;
                story.MinuteOfDay = inferred.Value.MinuteOfDay;
                story.Revision++;
                story.UpdatedAt = DateTime.UtcNow;
            }
        }

        turn.DayIndex = story.DayIndex;
        turn.Period = story.Period;
        turn.MinuteOfDay = story.MinuteOfDay;
        if (turn.UserMessageId is int messageId)
        {
            var message = await db.Messages.FirstOrDefaultAsync(item => item.Id == messageId, ct);
            if (message is not null) ApplySnapshot(message, turn);
        }
        await RefreshActiveScenePresentationAsync(db, story, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToSnapshot(story);
    }

    public async Task CompleteTurnAsync(int dialogueTurnId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var turn = await db.DialogueTurns.FirstOrDefaultAsync(item => item.Id == dialogueTurnId, ct);
        if (turn is null || turn.Status == DialogueTurnStatus.Completed) return;
        turn.Status = DialogueTurnStatus.Completed;
        turn.CompletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task ReopenTurnAsync(int dialogueTurnId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var turn = await db.DialogueTurns.FirstOrDefaultAsync(item => item.Id == dialogueTurnId, ct);
        if (turn is null) return;
        turn.Status = DialogueTurnStatus.Started;
        turn.CompletedAt = null;
        await db.SaveChangesAsync(ct);
    }

    public async Task AbandonTurnAsync(int dialogueTurnId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var turn = await db.DialogueTurns.FirstOrDefaultAsync(item => item.Id == dialogueTurnId, ct);
        if (turn is null || turn.Status == DialogueTurnStatus.Completed) return;
        turn.Status = DialogueTurnStatus.Abandoned;
        turn.CompletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    internal static InferredNarrativeTime? InferTime(
        string? text,
        int currentDay,
        NarrativePeriod currentPeriod,
        int? currentMinute)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        var day = currentDay;
        var period = currentPeriod;
        var minute = currentMinute;
        var reason = string.Empty;

        var dayLabel = Regex.Match(value, @"Day\s*(?<day>\d+)", RegexOptions.IgnoreCase);
        if (dayLabel.Success && int.TryParse(dayLabel.Groups["day"].Value, out var explicitDay) && explicitDay >= currentDay)
        {
            day = explicitDay;
            reason = "用户明确指定剧情天数";
        }
        else
        {
            var elapsed = Regex.Match(value, @"(?:过了|经过)?(?<days>\d+)\s*天(?:后|以后)");
            if (elapsed.Success && int.TryParse(elapsed.Groups["days"].Value, out var days) && days > 0)
            {
                day += Math.Min(days, 3650);
                reason = "用户明确推进剧情天数";
            }
            else if (Regex.IsMatch(value, @"次日|翌日|第二天|一天后"))
            {
                day++;
                period = NarrativePeriod.AM;
                minute = null;
                reason = "用户明确推进到下一天";
            }
        }

        if (Regex.IsMatch(value, @"\bPM\b|下午|傍晚|晚上|夜里|中午", RegexOptions.IgnoreCase) &&
            (day > currentDay || currentPeriod == NarrativePeriod.AM))
        {
            period = NarrativePeriod.PM;
            minute = null;
            reason = reason.Length > 0 ? reason : "用户明确推进到下午或夜晚";
        }
        else if (Regex.IsMatch(value, @"\bAM\b|清晨|早上|上午", RegexOptions.IgnoreCase) &&
                 (day > currentDay || currentPeriod == NarrativePeriod.AM))
        {
            period = NarrativePeriod.AM;
            minute = null;
            reason = reason.Length > 0 ? reason : "用户明确指定上午时段";
        }

        var clock = Regex.Match(value, @"(?<!\d)(?<hour>[01]?\d|2[0-3]):(?<minute>[0-5]\d)(?!\d)");
        if (clock.Success && int.TryParse(clock.Groups["hour"].Value, out var hour) &&
            int.TryParse(clock.Groups["minute"].Value, out var minutePart))
        {
            var exactMinute = hour * 60 + minutePart;
            var exactPeriod = hour < 12 ? NarrativePeriod.AM : NarrativePeriod.PM;
            var notBackward = day > currentDay || exactPeriod > currentPeriod ||
                              (exactPeriod == currentPeriod && (!currentMinute.HasValue || exactMinute >= currentMinute));
            if (notBackward)
            {
                period = exactPeriod;
                minute = exactMinute;
                reason = reason.Length > 0 ? reason : "用户明确指定剧情时刻";
            }
        }

        if (reason.Length == 0 || day < currentDay || day == currentDay && period < currentPeriod) return null;
        return new InferredNarrativeTime(day, period, minute, reason);
    }

    private static async Task<StorySession> GetOrCreateEntityAsync(AppDbContext db, CancellationToken ct)
    {
        var story = await db.StorySessions.OrderBy(item => item.Id).FirstOrDefaultAsync(ct);
        if (story is not null) return story;
        story = new StorySession();
        db.StorySessions.Add(story);
        await db.SaveChangesAsync(ct);
        return story;
    }

    private static (MemoryScopeKind Kind, int Id) ResolveMemoryScope(Conversation conversation) =>
        conversation.Origin == ConversationOrigin.AutoScene && conversation.SceneSessionId is int sceneId
            ? (MemoryScopeKind.Scene, sceneId)
            : conversation.Type == ConversationType.Group
                ? (MemoryScopeKind.GroupConversation, conversation.Id)
                : (MemoryScopeKind.PrivateRole, conversation.RoleId ?? 0);

    private static string ResolveSceneName(Conversation conversation) =>
        string.IsNullOrWhiteSpace(conversation.SceneName)
            ? conversation.Type == ConversationType.Private ? "私聊" : "当前场景"
            : conversation.SceneName.Trim();

    private static void ApplySnapshot(Message message, DialogueTurn turn)
    {
        message.DialogueTurnId = turn.Id;
        message.NarrativeDayIndex = turn.DayIndex;
        message.NarrativePeriod = turn.Period;
        message.NarrativeMinuteOfDay = turn.MinuteOfDay;
        message.SceneNameSnapshot = turn.SceneNameSnapshot;
    }

    private static async Task RefreshActiveScenePresentationAsync(
        AppDbContext db,
        StorySession story,
        CancellationToken ct)
    {
        if (story.ActiveSceneConversationId is not int conversationId) return;
        var conversation = await db.Conversations.FirstOrDefaultAsync(item => item.Id == conversationId, ct);
        if (conversation?.SceneSessionId is not int sceneSessionId) return;
        var session = await db.SceneSessions.FirstOrDefaultAsync(item => item.Id == sceneSessionId, ct);
        if (session is null) return;
        var names = await (from member in db.ConversationMembers
                           join role in db.Roles on member.RoleId equals role.Id
                           where member.ConversationId == conversationId &&
                                 member.Presence == SceneParticipantPresence.Present
                           orderby member.DisplayOrder
                           select role.Name).ToListAsync(ct);
        session.CurrentDayIndex = story.DayIndex;
        session.CurrentPeriod = story.Period;
        session.CurrentMinuteOfDay = story.MinuteOfDay;
        session.DisplayTime = NarrativeDisplay.FormatTime(story.DayIndex, story.Period, story.MinuteOfDay);
        session.CurrentTitle = NarrativeDisplay.FormatSceneTitle(
            session.SceneName, story.DayIndex, story.Period, story.MinuteOfDay, names);
        conversation.Title = session.CurrentTitle;
        conversation.UpdatedAt = DateTime.UtcNow;
    }

    private static StoryRuntimeSnapshot ToSnapshot(StorySession story) => new(
        story.Id,
        story.DayIndex,
        story.Period,
        story.MinuteOfDay,
        story.ActiveSceneConversationId,
        story.ActiveSceneSessionId);
}

internal readonly record struct InferredNarrativeTime(
    int DayIndex,
    NarrativePeriod Period,
    int? MinuteOfDay,
    string Reason);
