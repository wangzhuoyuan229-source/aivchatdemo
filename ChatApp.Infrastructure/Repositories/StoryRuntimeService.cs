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
        await RepairActiveSceneReferenceAsync(db, story, ct);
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
        await RepairActiveSceneReferenceAsync(db, story, ct);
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
        await RepairActiveSceneReferenceAsync(db, story, ct);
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

    public async Task<NarrativeTimeAdvanceProposal?> PreviewTimeCueAsync(
        int dialogueTurnId,
        string text,
        NarrativeTimeAdvanceSource source,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var turn = await db.DialogueTurns.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == dialogueTurnId, ct);
        if (turn is null) return null;
        var story = await db.StorySessions.AsNoTracking()
            .FirstAsync(item => item.Id == turn.StorySessionId, ct);
        if (await db.NarrativeTimelineEvents.AsNoTracking()
            .AnyAsync(item => item.IdempotencyKey == $"turn:{turn.Id}:time", ct))
            return null;

        var inferred = InferTime(text, story.DayIndex, story.Period, story.MinuteOfDay);
        if (inferred is null ||
            inferred.Value.DayIndex == story.DayIndex &&
            inferred.Value.Period == story.Period &&
            inferred.Value.MinuteOfDay == story.MinuteOfDay)
            return null;

        var sourceLabel = source == NarrativeTimeAdvanceSource.User ? "用户" : "AI角色";
        return new NarrativeTimeAdvanceProposal(
            story.DayIndex,
            story.Period,
            story.MinuteOfDay,
            inferred.Value.DayIndex,
            inferred.Value.Period,
            inferred.Value.MinuteOfDay,
            inferred.Value.Reason.Replace("用户", sourceLabel, StringComparison.Ordinal),
            source);
    }

    public async Task<StoryRuntimeSnapshot> ApplyTimeCueAsync(
        int dialogueTurnId,
        string text,
        CancellationToken ct = default) =>
        await ApplyTimeCueCoreAsync(dialogueTurnId, null, text, "用户", ct);

    public async Task<StoryRuntimeSnapshot> ApplyAssistantTimeCueAsync(
        int dialogueTurnId,
        int assistantMessageId,
        string text,
        CancellationToken ct = default) =>
        await ApplyTimeCueCoreAsync(dialogueTurnId, assistantMessageId, text, "AI角色", ct);

    private async Task<StoryRuntimeSnapshot> ApplyTimeCueCoreAsync(
        int dialogueTurnId,
        int? assistantMessageId,
        string text,
        string sourceLabel,
        CancellationToken ct)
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
                    SourceMessageId = assistantMessageId ?? turn.UserMessageId,
                    FromDayIndex = story.DayIndex,
                    FromPeriod = story.Period,
                    FromMinuteOfDay = story.MinuteOfDay,
                    ToDayIndex = inferred.Value.DayIndex,
                    ToPeriod = inferred.Value.Period,
                    ToMinuteOfDay = inferred.Value.MinuteOfDay,
                    Reason = inferred.Value.Reason.Replace("用户", sourceLabel, StringComparison.Ordinal),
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
        if (assistantMessageId is int assistantId)
        {
            var assistantMessage = await db.Messages.FirstOrDefaultAsync(item => item.Id == assistantId, ct);
            if (assistantMessage is not null) ApplySnapshot(assistantMessage, turn);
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

        if (HasNonCurrentTimeContext(value)) return null;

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

        if (reason.Length == 0)
        {
            var landmark = InferLandmarkTime(value, currentDay, currentPeriod, currentMinute);
            if (landmark is not null) return landmark;
        }

        if (reason.Length == 0 || day < currentDay || day == currentDay && period < currentPeriod) return null;
        return new InferredNarrativeTime(day, period, minute, reason);
    }

    private static bool HasNonCurrentTimeContext(string text) => Regex.IsMatch(
        text,
        @"(?:回忆|回想|想起|还记得|曾经|过去).{0,32}(?:早上|上午|中午|下午|晚上|夜幕|暮色|天色|夕阳|早餐|早饭|午餐|午饭|晚餐|晚饭|吃饭|收工|工作|睡|醒|抵达)|
          (?:如果|假如|要是|可能|也许|打算|计划|准备|以后|将来|改天).{0,24}(?:吃饭|用餐|收工|工作|天黑|入夜|睡|醒|出发|抵达|结束)|
          (?:没有|并未|尚未|还没|不要|别).{0,14}(?:吃饭|用餐|收工|工作|天黑|入夜|夜幕|睡|醒|出发|抵达|结束)",
        RegexOptions.IgnorePatternWhitespace);

    private static InferredNarrativeTime? InferLandmarkTime(
        string text,
        int currentDay,
        NarrativePeriod currentPeriod,
        int? currentMinute)
    {
        if (Regex.IsMatch(text, @"(?:熄灯|关灯|拉灭灯|上床|合眼|闭眼).{0,10}(?:入睡|睡下|睡着|沉入梦乡)|(?:入睡|睡下|睡着|沉入梦乡).{0,10}(?:一夜|直到天亮)|一夜(?:悄然)?过去"))
            return new InferredNarrativeTime(currentDay + 1, NarrativePeriod.AM, 8 * 60, "用户以过夜动作推进到次日清晨");

        if (Regex.IsMatch(text, @"(?:清晨|晨光|天亮).{0,12}(?:醒来|睁眼|起床)|(?:醒来|睁眼|起床).{0,12}(?:清晨|晨光|天亮)"))
        {
            var nextDay = currentPeriod == NarrativePeriod.PM || currentMinute is >= 8 * 60
                ? currentDay + 1
                : currentDay;
            return new InferredNarrativeTime(nextDay, NarrativePeriod.AM, 8 * 60, "用户以醒来动作推进到清晨");
        }

        if (Regex.IsMatch(text, @"(?:早餐|早饭).{0,10}(?:开始|端上|摆上|吃完|用完|结束)|(?:开始|端上|摆上|吃完|用完|结束).{0,10}(?:早餐|早饭)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 8 * 60, "用户以早餐动作推进时间");
        if (Regex.IsMatch(text, @"(?:午餐|午饭).{0,10}(?:开始|端上|摆上|吃完|用完|结束|解决)|(?:开始|端上|摆上|吃完|用完|结束|解决).{0,10}(?:午餐|午饭)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 12 * 60, "用户以午餐动作推进时间");
        if (Regex.IsMatch(text, @"(?:晚餐|晚饭).{0,10}(?:开始|端上|摆上|吃完|用完|结束|解决)|(?:开始|端上|摆上|吃完|用完|结束|解决).{0,10}(?:晚餐|晚饭)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 18 * 60 + 30, "用户以晚餐动作推进时间");
        if (Regex.IsMatch(text, @"(?:结束|完成|处理完).{0,12}(?:一天|全天|今日|最后).{0,10}(?:工作|任务|文件)|(?:一天|全天|今日|最后).{0,10}(?:工作|任务|文件).{0,10}(?:结束|完成|合上)|(?:工作告一段落|结束今天的工作|今日收工|终于收工|合上最后一份文件)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 18 * 60, "用户以全天工作结束推进时间");
        if (currentPeriod == NarrativePeriod.AM && Regex.IsMatch(text, @"(?:长途|数小时|一路颠簸|漫长车程|漫长路程).{0,18}(?:抵达|到达|结束)|(?:抵达|到达|车程结束|路程结束).{0,18}(?:长途|数小时|一路颠簸|目的地)"))
            return new InferredNarrativeTime(currentDay, NarrativePeriod.PM, 15 * 60, "用户以长途抵达动作推进时间");
        if (Regex.IsMatch(text, @"(?:夜幕(?:已经|悄然|渐渐)?降临|暮色(?:四合|降临|渐浓)|华灯初上|夕阳(?:西下|落尽)|天色(?:已经|渐渐|逐渐)?(?:暗下|变暗|已晚)|正式入夜)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 18 * 60 + 30, "用户以夜幕降临推进时间");
        return null;
    }

    private static InferredNarrativeTime? ForwardWithinDay(
        int currentDay,
        NarrativePeriod currentPeriod,
        int? currentMinute,
        int targetMinute,
        string reason)
    {
        var targetPeriod = targetMinute < 12 * 60 ? NarrativePeriod.AM : NarrativePeriod.PM;
        if (targetPeriod < currentPeriod) return null;
        if (targetPeriod == currentPeriod && currentMinute.HasValue && targetMinute <= currentMinute.Value) return null;
        return new InferredNarrativeTime(currentDay, targetPeriod, targetMinute, reason);
    }

    private static async Task RepairActiveSceneReferenceAsync(
        AppDbContext db,
        StorySession story,
        CancellationToken ct)
    {
        if (story.ActiveSceneConversationId is not int conversationId) return;

        var scene = await db.Conversations.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == conversationId, ct);
        var sessionId = story.ActiveSceneSessionId;
        var session = sessionId is int sid
            ? await db.SceneSessions.FirstOrDefaultAsync(item => item.Id == sid, ct)
            : null;
        var isValid = scene is not null &&
                      scene.Type == ConversationType.Group &&
                      scene.Origin == ConversationOrigin.AutoScene &&
                      scene.SceneSessionId == sessionId &&
                      session is not null &&
                      session.Status == SceneSessionStatus.Active &&
                      session.TransientConversationId == conversationId;
        if (isValid) return;

        story.ActiveSceneConversationId = null;
        story.ActiveSceneSessionId = null;
        story.Revision++;
        story.UpdatedAt = DateTime.UtcNow;

        if (session is not null && session.Status != SceneSessionStatus.Closed)
        {
            session.Status = SceneSessionStatus.Closed;
            session.EndedAt = DateTime.UtcNow;
            session.TransientConversationId = null;
            if (string.IsNullOrWhiteSpace(session.Summary))
                session.Summary = "关联会话已不存在，场景由运行时完整性修复自动关闭。";
            session.ClosureReason = "integrity-repair";
            if (string.IsNullOrWhiteSpace(session.FinalTitleSnapshot))
                session.FinalTitleSnapshot = session.CurrentTitle;
        }

        await db.SaveChangesAsync(ct);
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
