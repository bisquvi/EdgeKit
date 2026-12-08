using System.Globalization;
using edgeNotes.Data;
using edgeNotes.Models;
using Microsoft.Win32;
using Timer = System.Timers.Timer;

namespace edgeNotes.Services;

public sealed class ReminderTriggeredEventArgs : EventArgs
{
    public int TaskId { get; }
    public string TaskTitle { get; }
    public bool IsOneShot { get; }
    public bool IsCalendarReminder { get; }

    public ReminderTriggeredEventArgs(int taskId, string taskTitle, bool isOneShot, bool isCalendarReminder = false)
    {
        TaskId = taskId;
        TaskTitle = taskTitle;
        IsOneShot = isOneShot;
        IsCalendarReminder = isCalendarReminder;
    }
}

/// <summary>
/// Ultra-lightweight reminder scheduler with near-zero idle CPU usage.
/// Computes the earliest upcoming reminder (daily or one-shot timer) and arms a single one-shot timer.
/// </summary>
public sealed class ReminderService : IDisposable
{
    private const string DateFormat = "yyyy-MM-dd";
    private const double MaxTimerIntervalMs = 24 * 60 * 60 * 1000.0; // 24 hours cap for System.Timers.Timer safety

    private readonly DatabaseService _db;
    private readonly Timer _timer;
    private readonly object _syncLock = new();
    private bool _disposed;

    public event EventHandler<ReminderTriggeredEventArgs>? ReminderTriggered;

    public ReminderService(DatabaseService db)
    {
        _db = db;
        _timer = new Timer { AutoReset = false };
        _timer.Elapsed += OnTimerElapsed;
    }

    public void Start()
    {
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.TimeChanged += OnTimeChanged;
        CheckDueAndScheduleNext();
    }

    public void RefreshSchedule()
    {
        CheckDueAndScheduleNext();
    }

    private void CheckDueAndScheduleNext()
    {
        List<ReminderTriggeredEventArgs> firedEvents = [];

        lock (_syncLock)
        {
            if (_disposed) return;

            _timer.Stop();

            var now = DateTime.Now;
            var todayStr = now.ToString(DateFormat, CultureInfo.InvariantCulture);
            var tasks = _db.GetActiveTasks();
            DateTime? earliestNext = null;

            foreach (var task in tasks)
            {
                if (!task.ReminderEnabled) continue;

                if (task.ReminderMode == ReminderMode.Daily)
                {
                    if (!TryParseTimeOfDay(task.ReminderTime, out var timeOfDay))
                    {
                        timeOfDay = new TimeSpan(9, 0, 0);
                    }

                    var todayScheduled = now.Date.Add(timeOfDay);
                    var alreadyFiredToday = string.Equals(task.ReminderLastFiredDate, todayStr, StringComparison.Ordinal);

                    if (!alreadyFiredToday && now >= todayScheduled)
                    {
                        _db.MarkDailyReminderFired(task.Id, todayStr);
                        firedEvents.Add(new ReminderTriggeredEventArgs(task.Id, task.Title, isOneShot: false));

                        var tomorrowScheduled = todayScheduled.AddDays(1);
                        if (earliestNext == null || tomorrowScheduled < earliestNext.Value)
                            earliestNext = tomorrowScheduled;
                    }
                    else
                    {
                        var nextOccurrence = alreadyFiredToday ? todayScheduled.AddDays(1) : todayScheduled;
                        if (earliestNext == null || nextOccurrence < earliestNext.Value)
                            earliestNext = nextOccurrence;
                    }
                }
                else if (task.ReminderMode == ReminderMode.Timer)
                {
                    if (!task.ReminderTriggerAt.HasValue)
                    {
                        _db.DisableTimerReminder(task.Id);
                        continue;
                    }

                    var triggerAt = task.ReminderTriggerAt.Value;
                    if (now >= triggerAt)
                    {
                        _db.DisableTimerReminder(task.Id);
                        firedEvents.Add(new ReminderTriggeredEventArgs(task.Id, task.Title, isOneShot: true));
                    }
                    else
                    {
                        if (earliestNext == null || triggerAt < earliestNext.Value)
                            earliestNext = triggerAt;
                    }
                }
            }

            // Also check pending Calendar reminders (days or months ahead)
            var calReminders = _db.GetPendingCalendarReminders();
            foreach (var cr in calReminders)
            {
                var triggerAt = cr.GetTriggerDateTime();
                if (!triggerAt.HasValue)
                {
                    _db.MarkCalendarReminderFired(cr.Id);
                    continue;
                }

                if (now >= triggerAt.Value)
                {
                    _db.MarkCalendarReminderFired(cr.Id);
                    firedEvents.Add(new ReminderTriggeredEventArgs(cr.Id, cr.Title, isOneShot: true, isCalendarReminder: true));
                }
                else
                {
                    if (earliestNext == null || triggerAt.Value < earliestNext.Value)
                        earliestNext = triggerAt.Value;
                }
            }

            if (earliestNext.HasValue)
            {
                var delayMs = (earliestNext.Value - DateTime.Now).TotalMilliseconds;
                // Add a small 250ms buffer so DateTime.Now is guaranteed >= target when Elapsed fires
                delayMs = Math.Clamp(delayMs + 250.0, 500.0, MaxTimerIntervalMs);
                _timer.Interval = delayMs;
                _timer.Start();
            }
        }

        // Fire events outside the lock to prevent deadlocks with UI thread
        foreach (var ev in firedEvents)
        {
            ReminderTriggered?.Invoke(this, ev);
        }
    }

    public static bool TryParseTimeOfDay(string? timeStr, out TimeSpan result)
    {
        if (!string.IsNullOrWhiteSpace(timeStr) &&
            TimeSpan.TryParseExact(timeStr.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        result = new TimeSpan(9, 0, 0);
        return false;
    }

    private void OnTimerElapsed(object? sender, System.Timers.ElapsedEventArgs e)
    {
        CheckDueAndScheduleNext();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            CheckDueAndScheduleNext();
        }
    }

    private void OnTimeChanged(object? sender, EventArgs e)
    {
        CheckDueAndScheduleNext();
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;

            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.TimeChanged -= OnTimeChanged;

            _timer.Stop();
            _timer.Elapsed -= OnTimerElapsed;
            _timer.Dispose();
        }
    }
}
