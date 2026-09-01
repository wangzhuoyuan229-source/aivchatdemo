namespace ChatApp.Core.Models;

public enum NarrativePeriod
{
    AM = 0,
    PM = 1
}

public enum NarrativeTimeAdvanceSource
{
    User = 0,
    Assistant = 1
}

/// <summary>A non-persisted narrative-clock change awaiting explicit user confirmation.</summary>
public sealed record NarrativeTimeAdvanceProposal(
    int FromDayIndex,
    NarrativePeriod FromPeriod,
    int? FromMinuteOfDay,
    int ToDayIndex,
    NarrativePeriod ToPeriod,
    int? ToMinuteOfDay,
    string Reason,
    NarrativeTimeAdvanceSource Source)
{
    public string Title => "推进剧情时间？";

    public string Message =>
        $"检测到{(Source == NarrativeTimeAdvanceSource.User ? "你的表达" : "AI角色的回复")}可能推进剧情时间。\n" +
        $"当前：{NarrativeDisplay.FormatTime(FromDayIndex, FromPeriod, FromMinuteOfDay)}\n" +
        $"目标：{NarrativeDisplay.FormatTime(ToDayIndex, ToPeriod, ToMinuteOfDay)}\n" +
        $"依据：{Reason}\n\n是否推进？";
}

public enum DialogueTurnStatus
{
    Started = 0,
    Completed = 1,
    Abandoned = 2
}

public enum MemoryScopeKind
{
    PrivateRole = 0,
    GroupConversation = 1,
    Scene = 2
}

public enum MemoryIndexStatus
{
    Pending = 0,
    Indexed = 1,
    Failed = 2
}

/// <summary>Single shared story clock and active-scene lock for the local role-play world.</summary>
public class StorySession
{
    public int Id { get; set; }
    public int DayIndex { get; set; }
    public NarrativePeriod Period { get; set; } = NarrativePeriod.AM;
    public int? MinuteOfDay { get; set; }
    public int? ActiveSceneConversationId { get; set; }
    public int? ActiveSceneSessionId { get; set; }
    public int NextTurnIndex { get; set; }
    public int Revision { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>One user input plus every role reply caused by that input.</summary>
public class DialogueTurn
{
    public int Id { get; set; }
    public int StorySessionId { get; set; }
    public int TurnIndex { get; set; }
    public int ConversationId { get; set; }
    public int? SceneSessionId { get; set; }
    public int? UserMessageId { get; set; }
    public DialogueTurnStatus Status { get; set; } = DialogueTurnStatus.Started;
    public MemoryScopeKind MemoryScopeKind { get; set; }
    public int MemoryScopeId { get; set; }
    public int DayIndex { get; set; }
    public NarrativePeriod Period { get; set; } = NarrativePeriod.AM;
    public int? MinuteOfDay { get; set; }
    public string SceneNameSnapshot { get; set; } = string.Empty;
    public string LocationSnapshot { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
}

/// <summary>Auditable monotonic change to the shared narrative clock.</summary>
public class NarrativeTimelineEvent
{
    public int Id { get; set; }
    public int StorySessionId { get; set; }
    public int? DialogueTurnId { get; set; }
    public int? SourceMessageId { get; set; }
    public int FromDayIndex { get; set; }
    public NarrativePeriod FromPeriod { get; set; }
    public int? FromMinuteOfDay { get; set; }
    public int ToDayIndex { get; set; }
    public NarrativePeriod ToPeriod { get; set; }
    public int? ToMinuteOfDay { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Last three-turn memory boundary for one private/group/scene visibility scope.</summary>
public class MemoryCheckpoint
{
    public int Id { get; set; }
    public int StorySessionId { get; set; }
    public MemoryScopeKind ScopeKind { get; set; }
    public int ScopeId { get; set; }
    public int LastSummarizedTurnIndex { get; set; } = -1;
}

/// <summary>Role-level visibility binding for one shared memory record.</summary>
public class MemoryEntryParticipant
{
    public int Id { get; set; }
    public int MemoryEntryId { get; set; }
    public int RoleId { get; set; }
}

public static class NarrativeDisplay
{
    public static string FormatTime(int dayIndex, NarrativePeriod period, int? minuteOfDay = null)
    {
        var label = $"Day {Math.Max(0, dayIndex)} · {period}";
        if (minuteOfDay is not int minute) return label;
        minute = Math.Clamp(minute, 0, 1439);
        return $"{label} {minute / 60:00}:{minute % 60:00}";
    }

    public static string FormatSceneTitle(
        string? sceneName,
        int dayIndex,
        NarrativePeriod period,
        int? minuteOfDay,
        IEnumerable<string> participantNames)
    {
        var normalizedScene = string.IsNullOrWhiteSpace(sceneName) ? "当前场景" : sceneName.Trim();
        var names = participantNames
            .Select(name => name.Trim())
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var participants = string.Join("、", names);
        if (participants.Length == 0) participants = "暂无角色";
        return $"{normalizedScene}｜{FormatTime(dayIndex, period, minuteOfDay)}｜{participants}";
    }
}
