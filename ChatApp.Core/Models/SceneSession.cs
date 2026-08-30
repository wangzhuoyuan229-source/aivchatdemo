namespace ChatApp.Core.Models;

public enum SceneSessionStatus
{
    Opening = 0,
    Active = 1,
    Closing = 2,
    Closed = 3
}

/// <summary>Durable audit record for an automatically-created multi-role scene.</summary>
public class SceneSession
{
    public int Id { get; set; }
    public int ParentConversationId { get; set; }
    public int? TransientConversationId { get; set; }
    public int MainRoleId { get; set; }
    public SceneSessionStatus Status { get; set; } = SceneSessionStatus.Opening;
    public string SceneName { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string DisplayTime { get; set; } = string.Empty;
    public int? StartDayIndex { get; set; }
    public NarrativePeriod? StartPeriod { get; set; }
    public int? StartMinuteOfDay { get; set; }
    public int? CurrentDayIndex { get; set; }
    public NarrativePeriod? CurrentPeriod { get; set; }
    public int? CurrentMinuteOfDay { get; set; }
    public int? EndDayIndex { get; set; }
    public NarrativePeriod? EndPeriod { get; set; }
    public int? EndMinuteOfDay { get; set; }
    public string CurrentTitle { get; set; } = string.Empty;
    public string FinalTitleSnapshot { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string ClosureReason { get; set; } = string.Empty;
    public int SourceMessageIdThrough { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EndedAt { get; set; }
}

/// <summary>Persistent participant audit retained after the transient conversation is removed.</summary>
public class SceneSessionParticipant
{
    public int Id { get; set; }
    public int SceneSessionId { get; set; }
    public int RoleId { get; set; }
    public SceneParticipantSource EntrySource { get; set; }
    public string RoleNameSnapshot { get; set; } = string.Empty;
    public string RoleAvatarSnapshot { get; set; } = string.Empty;
    public int? JoinedDayIndex { get; set; }
    public NarrativePeriod? JoinedPeriod { get; set; }
    public int? JoinedMinuteOfDay { get; set; }
    public int? LeftDayIndex { get; set; }
    public NarrativePeriod? LeftPeriod { get; set; }
    public int? LeftMinuteOfDay { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LeftAt { get; set; }
}
