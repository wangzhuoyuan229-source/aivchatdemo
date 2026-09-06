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

    public async Task<bool> HasTimeAdvanceAsync(int dialogueTurnId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.NarrativeTimelineEvents.AsNoTracking()
            .AnyAsync(item => item.IdempotencyKey == $"turn:{dialogueTurnId}:time", ct);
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

        var mealContext = await GetPreviousMealContextAsync(db, turn, ct);
        var inferred = InferTime(text, story.DayIndex, story.Period, story.MinuteOfDay, mealContext);
        if (inferred is null ||
            inferred.Value.DayIndex == story.DayIndex &&
            inferred.Value.Period == story.Period &&
            inferred.Value.MinuteOfDay == story.MinuteOfDay)
            return null;

        return new NarrativeTimeAdvanceProposal(
            story.DayIndex,
            story.Period,
            story.MinuteOfDay,
            inferred.Value.DayIndex,
            inferred.Value.Period,
            inferred.Value.MinuteOfDay,
            inferred.Value.Reason,
            source);
    }

    public async Task<StoryRuntimeSnapshot> ApplyTimeCueAsync(
        int dialogueTurnId,
        string text,
        CancellationToken ct = default) =>
        await ApplyTimeCueCoreAsync(dialogueTurnId, null, text, ct);

    public async Task<StoryRuntimeSnapshot> ApplyAssistantTimeCueAsync(
        int dialogueTurnId,
        int assistantMessageId,
        string text,
        CancellationToken ct = default) =>
        await ApplyTimeCueCoreAsync(dialogueTurnId, assistantMessageId, text, ct);

    private async Task<StoryRuntimeSnapshot> ApplyTimeCueCoreAsync(
        int dialogueTurnId,
        int? assistantMessageId,
        string text,
        CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var turn = await db.DialogueTurns.FirstAsync(item => item.Id == dialogueTurnId, ct);
        var story = await db.StorySessions.FirstAsync(item => item.Id == turn.StorySessionId, ct);
        var mealContext = await GetPreviousMealContextAsync(db, turn, ct);
        var inferred = InferTime(text, story.DayIndex, story.Period, story.MinuteOfDay, mealContext);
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
        int? currentMinute,
        IReadOnlyList<string>? precedingMessages = null)
    {
        IReadOnlyList<string> clauses = NarrativeEventText.GetCurrentClauses(text)
            .Where(clause => !IsStandingSchedule(clause)).ToArray();
        if (clauses.Count == 0) return null;
        var value = string.Join("，", clauses);
        var day = currentDay;
        var period = currentPeriod;
        var minute = currentMinute;
        var reason = string.Empty;

        var dayLabel = Regex.Match(value, @"Day\s*(?<day>\d+)", RegexOptions.IgnoreCase);
        if (dayLabel.Success && int.TryParse(dayLabel.Groups["day"].Value, out var explicitDay) && explicitDay >= currentDay)
        {
            day = explicitDay;
            reason = "叙事明确指定剧情天数";
        }
        else
        {
            var elapsed = Regex.Match(value, @"(?:过了|经过)?(?<days>[\d零〇一二两三四五六七八九十百千]+)\s*天(?:后|以后)");
            if (elapsed.Success && TryParseNumber(elapsed.Groups["days"].Value, out var days) && days > 0)
            {
                day += Math.Min(days, 3650);
                reason = "叙事明确推进剧情天数";
            }
            else if (Regex.IsMatch(value,
                @"(?:^|，)(?:次日|翌日|第二天)|(?:到了|来到|推进到|现在(?:已经)?是|此刻(?:已经)?是)(?:次日|翌日|第二天)"))
            {
                day++;
                period = NarrativePeriod.AM;
                minute = null;
                reason = "叙事明确推进到下一天";
            }
        }

        // Clock readings are stronger evidence than approximate meal or work
        // landmarks. Use the last current reading, including Chinese half hours.
        var clocks = Regex.Matches(value,
            @"(?<period>AM|PM|上午|早上|凌晨|清晨|中午|下午|午后|傍晚|晚上|夜里)?\s*(?<!\d)(?:" +
            @"(?<hour>[01]?\d|2[0-3])[:：](?<minute>[0-5]\d)(?!\d)|" +
            @"(?<hour>[\d零〇一二两三四五六七八九十]+)[点时](?:(?<half>半)|(?<minute>[\d零〇一二两三四五六七八九十]+)分?)?)",
            RegexOptions.IgnoreCase);
        InferredNarrativeTime? approximateClock = null;
        foreach (Match clock in clocks.Cast<Match>().Reverse())
        {
            if (!TryParseNumber(clock.Groups["hour"].Value, out var hour) || hour > 23) continue;
            var minutePart = 0;
            if (clock.Groups["half"].Success) minutePart = 30;
            else if (clock.Groups["minute"].Success &&
                     (!TryParseNumber(clock.Groups["minute"].Value, out minutePart) || minutePart > 59)) continue;
            var clockPeriod = clock.Groups["period"].Value;
            var difference = Regex.Match(value[..clock.Index],
                @"差(?<offset>[\d零〇一二两三四五六七八九十百]+)分(?:钟)?(?:到)?\s*$");
            if (!difference.Success)
                difference = Regex.Match(value[(clock.Index + clock.Length)..],
                    @"^差(?<offset>[\d零〇一二两三四五六七八九十百]+)分(?:钟)?");
            int? minuteOffset = difference.Success &&
                TryParseNumber(difference.Groups["offset"].Value, out var offset) && offset is > 0 and < 1440
                ? offset : null;
            if (!minuteOffset.HasValue && (Regex.IsMatch(value[..clock.Index],
                    @"(?:快(?:要)?(?:到)?|不到|未到|将近|接近|差[\d零〇一二两三四五六七八九十]+分(?:钟)?(?:到)?)\s*$") ||
                Regex.IsMatch(value[(clock.Index + clock.Length)..],
                    @"^(?:不到|左右|上下|前后|差[\d零〇一二两三四五六七八九十]+分(?:钟)?)")))
            {
                // "Before eight" is not an 20:00 reading. Keep only a supported
                // period; never manufacture the unknown offset from that hour.
                if (Regex.IsMatch(clockPeriod, @"傍晚|晚上|夜里") || hour >= 18)
                    approximateClock = ForwardWithinDay(day, currentPeriod, currentMinute, 1110,
                        "叙事只提供晚间近似钟点，按晚间事件约定锚点 18:30 推断");
                else if (currentPeriod == NarrativePeriod.AM &&
                         (Regex.IsMatch(clockPeriod, @"PM|下午|午后", RegexOptions.IgnoreCase) || hour >= 12))
                    approximateClock = new InferredNarrativeTime(day, NarrativePeriod.PM, null,
                        "叙事只提供下午近似钟点，未指定具体分钟");
                continue;
            }
            if (clockPeriod.Length == 0 && !minuteOffset.HasValue && !clock.Groups["half"].Success && !clock.Groups["minute"].Success &&
                !Regex.IsMatch(value[..clock.Index],
                    @"(?:现在|此刻|已是|已经|到了)(?:是)?\s*$|" +
                    @"(?:指针(?:刚过|指向|停在)|(?:时钟|挂钟|钟表|手表)(?:显示|指向)(?:为)?(?:刚过)?)\s*$") &&
                !Regex.IsMatch(value[(clock.Index + clock.Length)..], @"^(?:整|左右|刚过|钟)"))
                continue;
            if (hour <= 12 && Regex.IsMatch(clockPeriod, @"PM|中午|下午|午后|傍晚|晚上|夜里", RegexOptions.IgnoreCase))
                hour = hour % 12 + 12;
            else if (hour == 12 && Regex.IsMatch(clockPeriod, @"AM|上午|早上|凌晨|清晨", RegexOptions.IgnoreCase))
                hour = 0;
            else if (clockPeriod.Length == 0 && !clock.Value.Contains(':') && !clock.Value.Contains('：'))
            {
                var precedingLandmark = InferLandmarkTime(value[..clock.Index], day,
                    day > currentDay ? NarrativePeriod.AM : currentPeriod, day > currentDay ? null : currentMinute);
                if (precedingLandmark is not null)
                {
                    day = precedingLandmark.Value.DayIndex;
                    period = precedingLandmark.Value.Period;
                }
                if (hour < 12 && period == NarrativePeriod.PM) hour += 12;
            }
            var clockMinute = hour * 60 + minutePart - (minuteOffset ?? 0);
            var clockDay = day;
            if (clockMinute < 0)
            {
                clockMinute += 1440;
                clockDay--;
            }
            return ForwardTime(clockDay, clockMinute < 720 ? NarrativePeriod.AM : NarrativePeriod.PM, clockMinute,
                "叙事明确指定剧情时刻", currentDay, currentPeriod, currentMinute);
        }

        var duration = Regex.Match(value,
            @"(?<amount>半|[\d零〇一二两三四五六七八九十百千]+)\s*(?<unit>小时|分钟)(?:后|以后)|" +
            @"(?:过了|经过|睡了|睡着了|休息了|等待了)(?<amount>半|[\d零〇一二两三四五六七八九十百千]+)\s*(?<unit>小时|分钟)");
        if (duration.Success && currentMinute.HasValue)
        {
            var amount = duration.Groups["amount"].Value;
            var elapsedMinutes = amount == "半" ? (duration.Groups["unit"].Value == "小时" ? 30 : 0) :
                TryParseNumber(amount, out var number) ? Math.Min(number, 3650 * 24) *
                    (duration.Groups["unit"].Value == "小时" ? 60 : 1) : 0;
            if (elapsedMinutes > 0)
            {
                var total = currentMinute.Value + Math.Min(elapsedMinutes, 3650 * 24 * 60);
                var targetMinute = total % (24 * 60);
                return ForwardTime(day + total / (24 * 60), targetMinute < 720 ? NarrativePeriod.AM : NarrativePeriod.PM,
                    targetMinute, "根据已发生的时长推进剧情", currentDay, currentPeriod, currentMinute);
            }
        }

        var observedTime = InferObservedPeriod(clauses, day == currentDay ? precedingMessages : null, day,
            day > currentDay ? NarrativePeriod.AM : currentPeriod, day > currentDay ? null : currentMinute);
        observedTime ??= approximateClock;
        var landmark = InferLandmarkTime(value, day, day > currentDay ? NarrativePeriod.AM : currentPeriod,
            day > currentDay ? null : currentMinute);
        if (observedTime is not null && (landmark is null ||
            observedTime.Value.DayIndex > landmark.Value.DayIndex ||
            observedTime.Value.DayIndex == landmark.Value.DayIndex &&
            (observedTime.Value.MinuteOfDay ?? (observedTime.Value.Period == NarrativePeriod.PM ? 720 : 0)) >
            (landmark.Value.MinuteOfDay ?? (landmark.Value.Period == NarrativePeriod.PM ? 720 : 0))))
            landmark = observedTime;
        if (landmark is not null)
            return ForwardTime(landmark.Value.DayIndex, landmark.Value.Period, landmark.Value.MinuteOfDay,
                landmark.Value.Reason, currentDay, currentPeriod, currentMinute);

        // A period name in a schedule or descriptive aside is not a transition.
        var periodCue = Regex.Match(value,
            @"(?:现在|此刻|眼下|已是|已经|到了|来到|正值|时至|转眼|进入).{0,4}(?<period>AM|PM|清晨|早上|上午|中午|下午|午后|傍晚|晚上|夜里)|" +
            @"(?:^|，)(?<period>AM|PM|清晨|早上|上午|中午|下午|午后|傍晚|晚上|夜里)(?:继续|开始|时分|了)",
            RegexOptions.IgnoreCase);
        if (!periodCue.Success && day > currentDay)
            periodCue = Regex.Match(value, @"(?<period>AM|PM|清晨|早上|上午|中午|下午|午后|傍晚|晚上|夜里)", RegexOptions.IgnoreCase);
        if (periodCue.Success)
        {
            var targetPeriod = Regex.IsMatch(periodCue.Groups["period"].Value, @"PM|中午|下午|午后|傍晚|晚上|夜里", RegexOptions.IgnoreCase)
                ? NarrativePeriod.PM : NarrativePeriod.AM;
            if (targetPeriod != period || day > currentDay)
            {
                period = targetPeriod;
                minute = null;
            }
            reason = reason.Length > 0 ? reason : "叙事明确指定剧情时段";
        }

        return reason.Length == 0 ? null :
            ForwardTime(day, period, minute, reason, currentDay, currentPeriod, currentMinute);
    }

    private static async Task<IReadOnlyList<string>> GetPreviousMealContextAsync(
        AppDbContext db, DialogueTurn turn, CancellationToken ct)
    {
        var previousTurns = await db.DialogueTurns.AsNoTracking()
            .Where(item => item.StorySessionId == turn.StorySessionId &&
                item.TurnIndex < turn.TurnIndex && item.TurnIndex >= turn.TurnIndex - 4)
            .OrderByDescending(item => item.TurnIndex).ToListAsync(ct);
        var continuousIds = new List<int>();
        foreach (var previous in previousTurns)
        {
            if (previous.TurnIndex != turn.TurnIndex - continuousIds.Count - 1 ||
                previous.ConversationId != turn.ConversationId || previous.DayIndex != turn.DayIndex ||
                previous.Status != DialogueTurnStatus.Completed)
                break;
            continuousIds.Add(previous.Id);
        }
        if (continuousIds.Count == 0) return Array.Empty<string>();
        var messages = await db.Messages.AsNoTracking()
            .Where(item => item.ConversationId == turn.ConversationId &&
                item.DialogueTurnId.HasValue && continuousIds.Contains(item.DialogueTurnId.Value) &&
                item.Author != MessageAuthor.System)
            .OrderBy(item => item.Id).ToListAsync(ct);
        return continuousIds.Select(id => string.Join("\n",
            messages.Where(message => message.DialogueTurnId == id).Select(message => message.Content))).ToArray();
    }

    private static InferredNarrativeTime? InferObservedPeriod(
        IReadOnlyList<string> clauses, IReadOnlyList<string>? precedingMessages,
        int currentDay, NarrativePeriod currentPeriod, int? currentMinute)
    {
        // A meal name is a pending reference, never a time advance by itself.
        // Only actual eating in this reply may consume a recent meal plan.
        int? mealMinute = null;
        foreach (var message in precedingMessages ?? Array.Empty<string>())
        {
            // Look back only through a continuous meal episode. A new task or
            // an empty intervening turn ends the pending meal reference.
            var currentContext = string.Join("，", NarrativeEventText.GetCurrentClauses(message));
            if (!Regex.IsMatch(currentContext,
                    @"早餐|早饭|午餐|午饭|晚餐|晚饭|食堂|餐厅|点餐|取餐|食物|餐盘|托盘|餐具|餐巾|筷子|调羹|面包|热汤|进食|用餐|吃饭") ||
                Regex.IsMatch(currentContext, @"(?:先不|暂不|取消|不吃|不去).{0,8}(?:饭|餐|食堂)|(?:饭|餐).{0,8}(?:取消|放一边)"))
                break;
            foreach (var clause in Regex.Split(message, @"[。！？!?；;，,（）()\r\n]+"))
            {
                if (IsStandingSchedule(clause) || Regex.IsMatch(clause,
                    @"明天|明日|后天|下周|下次|昨天|昨晚|上次|回忆|回想|记得|曾经|如果|假如|要是|不要|不吃|没吃|没有|引用|写着|写道|读到|提到|" +
                    @"关门|关闭"))
                    continue;
                var meal = Regex.Match(clause, @"早餐|早饭|午餐|午饭|晚餐|晚饭");
                if (meal.Success && (Regex.IsMatch(clause[(meal.Index + meal.Length)..], @"^(?:后|先)") ||
                    Regex.IsMatch(clause[..meal.Index], @"先|去|准备|一起|带你")))
                {
                    mealMinute = MealMinute(meal.Value);
                    break;
                }
            }
            if (mealMinute.HasValue) break;
        }

        InferredNarrativeTime? observed = null;
        var clausesAfterMeal = 0;
        foreach (var clause in clauses)
        {
            var meal = Regex.Match(clause, @"早餐|早饭|午餐|午饭|晚餐|晚饭");
            if (meal.Success)
            {
                mealMinute = MealMinute(meal.Value);
                clausesAfterMeal = 0;
            }

            // Period modifiers of the observed environment do not depend on the
            // particular verb the model chooses. In "from morning to noon",
            // the final period describes the destination, not the old state.
            const string periodPattern = @"清晨|早上|上午|中午|正午|午间|下午|午后|傍晚|黄昏|晚上|晚间|夜间|夜里|深夜|晚餐时段";
            const string environmentPattern = @"阳光|日光|天光|光线|日影|天色|灯光|暖光|冷光|风|空气|气息|脚步声|巡查人员";
            var periods = Regex.Matches(clause, periodPattern);
            var finalPeriod = periods.Count > 0 ? periods[^1].Value : string.Empty;
            var environmentalPeriod = Regex.IsMatch(clause,
                $@"(?:{periodPattern})(?:的)?(?:[^，。]{{0,4}})?(?:{environmentPattern})") ||
                finalPeriod.Length > 0 && Regex.IsMatch(clause, environmentPattern) &&
                Regex.IsMatch(clause, @"(?:已经|已|正).{0,12}(?:转为|变为|切换成|移到|进入|来到|已到)");
            var intrinsicEveningEnvironment = Regex.IsMatch(clause, @"夕照|夕阳|晚霞|落日|夜色|夜风|晚风");
            var evening = Regex.IsMatch(finalPeriod, @"傍晚|黄昏|晚上|晚间|夜间|夜里|深夜|晚餐时段");
            var afternoon = Regex.IsMatch(finalPeriod, @"午间|午后|下午|中午|正午");
            var finishedPeriodActivity = Regex.IsMatch(clause,
                @"(?:上午|早上|下午|午后|今晚|晚上|晚间)的?.{0,12}(?:核对|工作|任务).{0,8}(?:结束|收尾|完成)");
            var explicitEvening = Regex.IsMatch(clause,
                @"(?:现在|此刻|眼下|已是|已经|到了|正值|时至|转眼|进入)(?:是|到)?(?:了)?(?:傍晚|晚上|夜里|深夜)");
            if (intrinsicEveningEnvironment || environmentalPeriod && evening || explicitEvening ||
                Regex.IsMatch(clause, @"晚餐时段(?:已经|已)?(?:刚过|过半|开始|结束)") ||
                finishedPeriodActivity && Regex.IsMatch(clause, @"今晚|晚上|晚间"))
                observed = ForwardWithinDay(currentDay, currentPeriod, currentMinute, 1110,
                    "叙事显示当前已到晚间，按傍晚事件约定锚点 18:30 推断") ?? observed;
            else if ((environmentalPeriod || finishedPeriodActivity) && afternoon &&
                     currentPeriod == NarrativePeriod.AM && observed is null)
                observed = new InferredNarrativeTime(currentDay, NarrativePeriod.PM, null,
                    "叙事显示当前已到午间或下午，未指定具体分钟");

            var actualMeal = !Regex.IsMatch(clause, @"(?:要|去|等|准备|打算).{0,8}(?:吃|用餐|进食)") &&
                Regex.IsMatch(clause,
                    @"(?:坐下|安静|已经|已经在|正在).{0,12}(?:吃完|吃好|用餐|进食)|正(?:在)?(?:吃|喝|用餐|进食)|" +
                    @"(?:她|他|两人).{0,8}(?:进食|用餐)|餐盘.{0,8}(?:见底|收拢|叠好)|用完餐|吃完最后|" +
                    @"(?:最后|剩下)(?:一口|一块|一碗|的)?.{0,8}(?:吃完|喝完)|" +
                    @"(?:餐|饭)(?:在.{0,20})?(?:已经)?结束");
            if (actualMeal && mealMinute.HasValue && clausesAfterMeal <= 12)
            {
                var mealTime = ForwardWithinDay(currentDay, currentPeriod, currentMinute, mealMinute.Value,
                    "叙事中的实际用餐承接已说明的餐别，按用餐事件约定锚点推断");
                if (mealTime is not null && (observed is null ||
                    mealTime.Value.MinuteOfDay > (observed.Value.MinuteOfDay ?? 720)))
                    observed = mealTime;
            }
            clausesAfterMeal++;
        }
        return observed;
    }

    private static int MealMinute(string meal) => meal is "早餐" or "早饭" ? 480 :
        meal is "午餐" or "午饭" ? 720 : 1110;

    private static bool IsStandingSchedule(string text) => Regex.IsMatch(text,
        @"营业时间|供应时间|结束时间|开放时间|(?:每天|每日|通常|一般|总是|规定).{0,12}(?:早餐|午餐|晚餐|早饭|午饭|晚饭|上午|下午|午间|晚间|开门|关门|营业)|" +
        @"(?:早餐|午餐|晚餐|早饭|午饭|晚饭|食堂|餐厅).{0,12}(?:每天|每日|通常|一般|总是|规定)");

    private static InferredNarrativeTime? ForwardTime(
        int day, NarrativePeriod period, int? minute, string reason,
        int currentDay, NarrativePeriod currentPeriod, int? currentMinute)
    {
        if (day < currentDay) return null;
        if (day == currentDay)
        {
            if (period < currentPeriod) return null;
            if (period == currentPeriod)
            {
                if (!minute.HasValue || currentMinute.HasValue && minute <= currentMinute) return null;
            }
        }
        return new InferredNarrativeTime(day, period, minute, reason);
    }

    private static bool TryParseNumber(string value, out int number)
    {
        if (int.TryParse(value, out number)) return number >= 0;
        number = 0;
        var digit = 0;
        foreach (var character in value)
        {
            var unit = character switch { '十' => 10, '百' => 100, '千' => 1000, _ => 0 };
            if (unit > 0)
            {
                number += Math.Max(1, digit) * unit;
                digit = 0;
                continue;
            }
            digit = character == '两' ? 2 : "零一二三四五六七八九".IndexOf(character == '〇' ? '零' : character);
            if (digit < 0) return false;
        }
        number += digit;
        return value.Length > 0;
    }

    private static InferredNarrativeTime? InferLandmarkTime(
        string text,
        int currentDay,
        NarrativePeriod currentPeriod,
        int? currentMinute)
    {
        if (Regex.IsMatch(text, @"(?:入睡|睡下|睡着|睡了|沉入梦乡).{0,12}(?:一夜|整晚|直到天亮)|一夜(?:悄然)?过去"))
            return new InferredNarrativeTime(currentDay + 1, NarrativePeriod.AM, 8 * 60, "根据已发生的过夜动作，按次日清晨 08:00 约定锚点推断");

        if (Regex.IsMatch(text, @"(?:清晨|晨光|天亮).{0,12}(?:醒来|睁眼|起床)|(?:醒来|睁眼|起床).{0,12}(?:清晨|晨光|天亮)"))
        {
            var nextDay = currentPeriod == NarrativePeriod.PM
                ? currentDay + 1
                : currentDay;
            return new InferredNarrativeTime(nextDay, NarrativePeriod.AM, 8 * 60, "根据清晨醒来事件，按 08:00 约定锚点推断");
        }

        // A completed work clause must not supply the verb for a later meal
        // plan. Match meal landmarks within one current clause only.
        var mealText = string.Join("，", Regex.Split(text, @"[，,。！？!?；;\r\n]+")
            .Where(clause => !Regex.IsMatch(clause,
                @"(?:先去(?!了)|再去(?!了)|去把|准备|打算|要去|等你|等我们|请).{0,12}(?:早餐|早饭|午餐|午饭|晚餐|晚饭|吃|用餐)")));
        if (Regex.IsMatch(mealText, @"(?:早餐|早饭)[^，]{0,10}(?:开始|端上|摆上|吃完|用完|结束)|(?:开始|端上|摆上|吃完|用完|结束)[^，]{0,10}(?:早餐|早饭)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 8 * 60, "根据已发生的早餐事件，按 08:00 约定锚点推断");
        if (Regex.IsMatch(mealText, @"(?:午餐|午饭)[^，]{0,10}(?:开始|端上|摆上|吃完|用完|结束|解决了)|(?:开始|端上|摆上|吃完|用完|结束|解决了|解决完)[^，]{0,10}(?:午餐|午饭)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 12 * 60, "根据已发生的午餐事件，按 12:00 约定锚点推断");
        if (Regex.IsMatch(mealText, @"(?:晚餐|晚饭)[^，]{0,10}(?:开始|端上|摆上|吃完|用完|结束|解决了)|(?:开始|端上|摆上|吃完|用完|结束|解决了|解决完)[^，]{0,10}(?:晚餐|晚饭)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 18 * 60 + 30, "根据已发生的晚餐事件，按 18:30 约定锚点推断");
        if (Regex.IsMatch(text, @"(?:结束|完成|处理完).{0,12}(?:一天|全天|今日|最后).{0,10}(?:工作|任务|文件)|(?:一天|全天|今日|最后).{0,10}(?:工作|任务|文件).{0,10}(?:结束|完成|合上)|(?:工作告一段落|结束今天的工作|今日收工|终于收工|合上最后一份文件)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 18 * 60, "根据全天工作结束事件，按 18:00 约定锚点推断");
        if (currentPeriod == NarrativePeriod.AM && Regex.IsMatch(text, @"(?:长途|数小时|一路颠簸|漫长车程|漫长路程).{0,18}(?:抵达|到达|结束)|(?:抵达|到达|车程结束|路程结束).{0,18}(?:长途|数小时|一路颠簸|目的地)"))
            return new InferredNarrativeTime(currentDay, NarrativePeriod.PM, 15 * 60, "根据长途抵达事件，按 15:00 约定锚点推断");
        if (Regex.IsMatch(text, @"(?:夜幕(?:已经|悄然|渐渐)?降临|暮色(?:四合|降临|渐浓)|华灯初上|夕阳(?:西下|落尽)|天色(?:已经|渐渐|逐渐)?(?:暗下|变暗|已晚)|正式入夜)"))
            return ForwardWithinDay(currentDay, currentPeriod, currentMinute, 18 * 60 + 30, "根据夜幕降临事件，按 18:30 约定锚点推断");
        if (currentPeriod == NarrativePeriod.AM &&
            Regex.IsMatch(text, @"(?:已经|早已|已然|时间)过午|时过正午|正午(?:已经|已然|早已)?已?过"))
            return new InferredNarrativeTime(currentDay, NarrativePeriod.PM, null, "叙事明确叙述已过正午，未指定具体分钟");
        if (currentPeriod == NarrativePeriod.AM && Regex.IsMatch(text,
                @"(?:午间|午后)(?:的)?(?:食堂|餐厅|街道|走廊).{0,8}(?:已有|已经|正|传来|响起|排着|坐满)"))
            return new InferredNarrativeTime(currentDay, NarrativePeriod.PM, null, "叙事中的当前午间场景，未指定具体分钟");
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
