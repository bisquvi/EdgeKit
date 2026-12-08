using System.Windows.Threading;

namespace edgeNotes.Services;

public enum PomodoroPhase
{
    Idle,
    Work,
    Break,
    Finished
}

public sealed class PomodoroPhaseCompletedEventArgs : EventArgs
{
    public PomodoroPhase CompletedPhase { get; init; }
    public PomodoroPhase NextPhase { get; init; }
    public int CompletedSet { get; init; }
    public int TotalSets { get; init; }
}

/// <summary>
/// Ultra-lightweight Pomodoro timer engine.
/// Timer only runs while actively counting down; completely stops when paused or module is disabled.
/// </summary>
public sealed class PomodoroService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private bool _isEnabled = true;
    private bool _isRunning;
    private bool _disposed;

    public int WorkMinutes { get; private set; } = 25;
    public int BreakMinutes { get; private set; } = 5;
    public int TotalSets { get; private set; } = 4;
    public bool SoundEnabled { get; set; } = true;

    public PomodoroPhase Phase { get; private set; } = PomodoroPhase.Idle;
    public int CurrentSet { get; private set; } = 1;
    public int RemainingSeconds { get; private set; }
    public int TotalPhaseSeconds { get; private set; }
    public bool IsRunning => _isRunning;
    public bool IsEnabled => _isEnabled;

    public double ProgressRatio =>
        TotalPhaseSeconds > 0
            ? Math.Clamp(1.0 - ((double)RemainingSeconds / TotalPhaseSeconds), 0.0, 1.0)
            : 0.0;

    public event EventHandler? StateChanged;
    public event EventHandler<PomodoroPhaseCompletedEventArgs>? PhaseCompleted;

    public PomodoroService(int workMinutes, int breakMinutes, int totalSets, bool soundEnabled)
    {
        WorkMinutes = Math.Clamp(workMinutes, 1, 120);
        BreakMinutes = Math.Clamp(breakMinutes, 1, 60);
        TotalSets = Math.Clamp(totalSets, 1, 12);
        SoundEnabled = soundEnabled;

        TotalPhaseSeconds = WorkMinutes * 60;
        RemainingSeconds = TotalPhaseSeconds;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += Timer_Tick;
    }

    public void SetEnabled(bool enabled)
    {
        if (_isEnabled == enabled) return;
        _isEnabled = enabled;

        if (!_isEnabled)
        {
            _timer.Stop();
            _isRunning = false;
            Phase = PomodoroPhase.Idle;
            CurrentSet = 1;
            TotalPhaseSeconds = WorkMinutes * 60;
            RemainingSeconds = TotalPhaseSeconds;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Configure(int workMinutes, int breakMinutes, int totalSets, bool soundEnabled)
    {
        WorkMinutes = Math.Clamp(workMinutes, 1, 120);
        BreakMinutes = Math.Clamp(breakMinutes, 1, 60);
        TotalSets = Math.Clamp(totalSets, 1, 12);
        SoundEnabled = soundEnabled;

        if (!_isRunning && Phase is PomodoroPhase.Idle or PomodoroPhase.Finished)
        {
            Phase = PomodoroPhase.Idle;
            CurrentSet = 1;
            TotalPhaseSeconds = WorkMinutes * 60;
            RemainingSeconds = TotalPhaseSeconds;
        }
        else if (CurrentSet > TotalSets)
        {
            CurrentSet = TotalSets;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleStartPause()
    {
        if (!_isEnabled) return;

        if (_isRunning)
        {
            Pause();
        }
        else
        {
            Start();
        }
    }

    public void Start()
    {
        if (!_isEnabled || _isRunning) return;

        if (Phase is PomodoroPhase.Idle or PomodoroPhase.Finished)
        {
            Phase = PomodoroPhase.Work;
            CurrentSet = 1;
            TotalPhaseSeconds = WorkMinutes * 60;
            RemainingSeconds = TotalPhaseSeconds;
        }

        _isRunning = true;
        _timer.Start();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Pause()
    {
        if (!_isRunning) return;
        _isRunning = false;
        _timer.Stop();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Reset()
    {
        _timer.Stop();
        _isRunning = false;
        Phase = PomodoroPhase.Idle;
        CurrentSet = 1;
        TotalPhaseSeconds = WorkMinutes * 60;
        RemainingSeconds = TotalPhaseSeconds;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SkipPhase()
    {
        if (!_isEnabled) return;
        if (Phase is PomodoroPhase.Idle or PomodoroPhase.Finished)
        {
            Start();
            return;
        }

        AdvancePhase(playSoundAndNotify: false);
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (!_isEnabled || !_isRunning)
        {
            _timer.Stop();
            return;
        }

        if (RemainingSeconds > 1)
        {
            RemainingSeconds--;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        RemainingSeconds = 0;
        AdvancePhase(playSoundAndNotify: true);
    }

    private void AdvancePhase(bool playSoundAndNotify)
    {
        var completedPhase = Phase;
        var completedSet = CurrentSet;
        PomodoroPhase nextPhase;

        if (Phase == PomodoroPhase.Work)
        {
            if (CurrentSet >= TotalSets)
            {
                // All sets completed!
                _timer.Stop();
                _isRunning = false;
                Phase = PomodoroPhase.Finished;
                nextPhase = PomodoroPhase.Finished;
                RemainingSeconds = 0;

                if (playSoundAndNotify && SoundEnabled)
                {
                    SoundHelper.PlayAllSetsCompleted();
                }
            }
            else
            {
                Phase = PomodoroPhase.Break;
                nextPhase = PomodoroPhase.Break;
                TotalPhaseSeconds = BreakMinutes * 60;
                RemainingSeconds = TotalPhaseSeconds;

                if (playSoundAndNotify && SoundEnabled)
                {
                    SoundHelper.PlayWorkCompleted();
                }
            }
        }
        else
        {
            // Break finished -> next Work set
            CurrentSet = Math.Min(TotalSets, CurrentSet + 1);
            Phase = PomodoroPhase.Work;
            nextPhase = PomodoroPhase.Work;
            TotalPhaseSeconds = WorkMinutes * 60;
            RemainingSeconds = TotalPhaseSeconds;

            if (playSoundAndNotify && SoundEnabled)
            {
                SoundHelper.PlayBreakCompleted();
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);

        if (playSoundAndNotify)
        {
            PhaseCompleted?.Invoke(this, new PomodoroPhaseCompletedEventArgs
            {
                CompletedPhase = completedPhase,
                NextPhase = nextPhase,
                CompletedSet = completedSet,
                TotalSets = TotalSets
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _isRunning = false;
    }
}
