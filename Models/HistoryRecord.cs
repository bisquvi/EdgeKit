using edgeNotes.Services;

namespace edgeNotes.Models;

public sealed class HistoryRecord
{
    public string Date { get; set; } = string.Empty; // yyyy-MM-dd
    public int TaskId { get; set; }
    public string TaskTitle { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    public string? CompletedAt { get; set; }
    public bool IsTodayLive { get; set; }

    public string StatusText => IsCompleted
        ? Loc.Get("Str_StatusCompleted", "Completed")
        : Loc.Get("Str_StatusNotCompleted", "Not Completed");
}

public sealed class DayHistoryGroup
{
    public string DateKey { get; set; } = string.Empty;
    public DateTime DateValue { get; set; }
    public bool IsToday { get; set; }
    public List<HistoryRecord> Records { get; set; } = [];

    public int CompletedCount => Records.Count(r => r.IsCompleted);
    public int TotalCount => Records.Count;
    public string RatioText => $"{CompletedCount}/{TotalCount}";

    public string DisplayDate => IsToday
        ? $"{DateValue.ToString("d MMMM yyyy, dddd", Loc.CurrentCulture)} ({Loc.Get("Str_Today", "Today")})"
        : DateValue.ToString("d MMMM yyyy, dddd", Loc.CurrentCulture);
}

public sealed class TaskStatistics
{
    public int TaskId { get; set; }
    public string TaskTitle { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public int TotalCompletions { get; set; }
    public int TotalTrackedDays { get; set; }
    public int CurrentStreak { get; set; }

    public double CompletionRate => TotalTrackedDays > 0
        ? Math.Round((double)TotalCompletions / TotalTrackedDays * 100, 1)
        : 0;

    public string CompletionRateText => Loc.Format("Str_PercentFormat", CompletionRate);
    public string StreakText => $"{CurrentStreak} {Loc.Get("Str_UnitDay", "days")}";
    public string DisplayTitle => IsActive ? TaskTitle : $"{TaskTitle} {Loc.Get("Str_DeletedSuffix", "(Deleted)")}";
}

public sealed class TaskFilterItem
{
    public int? TaskId { get; set; }
    public string DisplayName { get; set; } = string.Empty;

    public override string ToString() => DisplayName;
}
