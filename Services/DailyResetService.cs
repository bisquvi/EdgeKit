using edgeNotes.Data;
using Microsoft.Win32;
using Timer = System.Timers.Timer;

namespace edgeNotes.Services;

/// <summary>
/// Manages automatic midnight daily resets with near-zero idle CPU usage.
/// Schedules a single one-shot timer for the next local 00:00:01 and listens
/// to system wake (PowerModeChanged) and clock changes (TimeChanged).
/// </summary>
public sealed class DailyResetService : IDisposable
{
    private readonly DatabaseService _db;
    private readonly Timer _midnightTimer;
    private readonly object _syncLock = new();
    private bool _disposed;

    public event EventHandler? DayResetOccurred;

    public DailyResetService(DatabaseService db)
    {
        _db = db;
        _midnightTimer = new Timer { AutoReset = false };
        _midnightTimer.Elapsed += OnMidnightTimerElapsed;
    }

    public void Start()
    {
        // Check immediately on startup (handles PC being off overnight)
        CheckAndReset();

        // Listen for sleep/hibernate resume and system clock updates
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.TimeChanged += OnTimeChanged;

        ScheduleNextMidnight();
    }

    public void CheckAndReset()
    {
        if (_db.PerformDailyResetIfNeeded())
        {
            DayResetOccurred?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ScheduleNextMidnight()
    {
        lock (_syncLock)
        {
            if (_disposed) return;

            var now = DateTime.Now;
            var nextMidnight = now.Date.AddDays(1).AddSeconds(1);
            var delayMs = (nextMidnight - now).TotalMilliseconds;

            // Guard against tiny/negative intervals near midnight
            if (delayMs < 1000)
                delayMs = 1000;

            _midnightTimer.Stop();
            _midnightTimer.Interval = delayMs;
            _midnightTimer.Start();
        }
    }

    private void OnMidnightTimerElapsed(object? sender, System.Timers.ElapsedEventArgs e)
    {
        CheckAndReset();
        ScheduleNextMidnight();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            CheckAndReset();
            ScheduleNextMidnight();
        }
    }

    private void OnTimeChanged(object? sender, EventArgs e)
    {
        CheckAndReset();
        ScheduleNextMidnight();
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;

            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.TimeChanged -= OnTimeChanged;

            _midnightTimer.Stop();
            _midnightTimer.Elapsed -= OnMidnightTimerElapsed;
            _midnightTimer.Dispose();
        }
    }
}
