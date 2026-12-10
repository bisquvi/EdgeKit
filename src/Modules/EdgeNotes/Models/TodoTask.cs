using System.ComponentModel;
using System.Runtime.CompilerServices;
using EdgeKit.Core;

namespace edgeNotes.Models;

public enum ReminderMode
{
    Daily = 0,
    Timer = 1
}

public sealed class TodoTask : INotifyPropertyChanged
{
    private string _title = string.Empty;
    private bool _isCompleted;
    private int _sortOrder;
    private bool _isEditing;
    private bool _isPermanent = true;
    private int _priorStreak;
    private bool _reminderEnabled;
    private ReminderMode _reminderMode = ReminderMode.Daily;
    private string? _reminderTime;
    private int _reminderDurationMinutes = 30;
    private DateTime? _reminderTriggerAt;

    public int Id { get; set; }

    public bool IsPermanent
    {
        get => _isPermanent;
        set
        {
            if (_isPermanent == value) return;
            _isPermanent = value;
            OnPropertyChanged();
            OnStreakDisplayChanged();
        }
    }

    public string Title
    {
        get => _title;
        set
        {
            if (_title == value) return;
            _title = value;
            OnPropertyChanged();
        }
    }

    public bool IsCompleted
    {
        get => _isCompleted;
        set
        {
            if (_isCompleted == value) return;
            _isCompleted = value;
            OnPropertyChanged();
            OnStreakDisplayChanged();
        }
    }

    /// <summary>
    /// Consecutive completed days ending yesterday (loaded from DailyHistory).
    /// </summary>
    public int PriorStreak
    {
        get => _priorStreak;
        set
        {
            if (_priorStreak == value) return;
            _priorStreak = value;
            OnPropertyChanged();
            OnStreakDisplayChanged();
        }
    }

    public int StreakCount => IsPermanent ? (IsCompleted ? PriorStreak + 1 : PriorStreak) : 0;

    public string StreakToolTip => Loc.Format("Str_StreakTooltip", StreakCount);

    public int SortOrder
    {
        get => _sortOrder;
        set
        {
            if (_sortOrder == value) return;
            _sortOrder = value;
            OnPropertyChanged();
        }
    }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get; set; }

    public bool ReminderEnabled
    {
        get => _reminderEnabled;
        set
        {
            if (_reminderEnabled == value) return;
            _reminderEnabled = value;
            OnPropertyChanged();
            OnReminderDisplayChanged();
        }
    }

    public ReminderMode ReminderMode
    {
        get => _reminderMode;
        set
        {
            if (_reminderMode == value) return;
            _reminderMode = value;
            OnPropertyChanged();
            OnReminderDisplayChanged();
        }
    }

    /// <summary>
    /// Daily reminder time in "HH:mm" format (used when ReminderMode == Daily).
    /// </summary>
    public string? ReminderTime
    {
        get => _reminderTime;
        set
        {
            if (_reminderTime == value) return;
            _reminderTime = value;
            OnPropertyChanged();
            OnReminderDisplayChanged();
        }
    }

    /// <summary>
    /// Duration in minutes for Timer mode (preserved across toggles).
    /// </summary>
    public int ReminderDurationMinutes
    {
        get => _reminderDurationMinutes;
        set
        {
            if (_reminderDurationMinutes == value) return;
            _reminderDurationMinutes = value;
            OnPropertyChanged();
            OnReminderDisplayChanged();
        }
    }

    /// <summary>
    /// Exact one-shot fire time for Timer mode.
    /// </summary>
    public DateTime? ReminderTriggerAt
    {
        get => _reminderTriggerAt;
        set
        {
            if (_reminderTriggerAt == value) return;
            _reminderTriggerAt = value;
            OnPropertyChanged();
            OnReminderDisplayChanged();
        }
    }

    /// <summary>
    /// Last date ("yyyy-MM-dd") the daily reminder fired, to prevent duplicate notifications.
    /// </summary>
    public string? ReminderLastFiredDate { get; set; }

    public string ReminderBadgeText
    {
        get
        {
            if (!ReminderEnabled) return string.Empty;
            if (ReminderMode == ReminderMode.Daily)
                return string.IsNullOrEmpty(ReminderTime) ? "09:00" : ReminderTime;
            return ReminderTriggerAt.HasValue
                ? ReminderTriggerAt.Value.ToString("HH:mm")
                : FormatDuration(ReminderDurationMinutes);
        }
    }

    public string ReminderToolTip
    {
        get
        {
            var summary = ReminderMode == ReminderMode.Daily
                ? Loc.Format("Str_ReminderSummaryDaily", string.IsNullOrEmpty(ReminderTime) ? "09:00" : ReminderTime)
                : ReminderEnabled && ReminderTriggerAt.HasValue
                    ? Loc.Format("Str_ReminderSummaryTimer", ReminderTriggerAt.Value.ToString("HH:mm"))
                    : Loc.Format("Str_ReminderSummaryTimer", FormatDuration(ReminderDurationMinutes));

            return ReminderEnabled
                ? Loc.Format("Str_ReminderTipOn", summary)
                : Loc.Format("Str_ReminderTipOff", summary);
        }
    }

    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value) return;
            _isEditing = value;
            OnPropertyChanged();
        }
    }

    public static string FormatDuration(int totalMinutes)
    {
        var hUnit = Loc.Get("Str_UnitHourShort", "h");
        var mUnit = Loc.Get("Str_UnitMinuteShort", "m");
        if (totalMinutes <= 0) return $"1 {mUnit}";
        var hours = totalMinutes / 60;
        var mins = totalMinutes % 60;
        if (hours > 0 && mins > 0) return $"{hours} {hUnit} {mins} {mUnit}";
        if (hours > 0) return $"{hours} {hUnit}";
        return $"{mins} {mUnit}";
    }

    public void RefreshLocalizedProperties()
    {
        OnReminderDisplayChanged();
        OnStreakDisplayChanged();
    }

    private void OnStreakDisplayChanged()
    {
        OnPropertyChanged(nameof(StreakCount));
        OnPropertyChanged(nameof(StreakToolTip));
    }

    private void OnReminderDisplayChanged()
    {
        OnPropertyChanged(nameof(ReminderBadgeText));
        OnPropertyChanged(nameof(ReminderToolTip));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
