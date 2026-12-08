using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using EdgeKit.Core;
using edgeNotes.Services;

namespace edgeNotes.Views.Modules;

public partial class PomodoroModuleView : UserControl
{
    private readonly PomodoroService _pomodoro;
    private readonly Func<(int Work, int Break, int Sets, bool Sound)> _getConfig;
    private readonly Action<int, int, int> _saveConfig;
    private readonly DispatcherTimer _gifTimer;

    private WriteableBitmap? _frameSurface;
    private byte[][]? _activeFramesPixels;
    private int _tileSize;
    private bool? _loadedIsBreak;
    private int _gifFrameIndex;

    public PomodoroModuleView(
        PomodoroService pomodoro,
        Func<(int Work, int Break, int Sets, bool Sound)> getConfig,
        Action<int, int, int> saveConfig)
    {
        InitializeComponent();
        _pomodoro = pomodoro;
        _getConfig = getConfig;
        _saveConfig = saveConfig;

        _gifTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _gifTimer.Tick += GifTimer_Tick;

        _pomodoro.StateChanged += OnPomodoroStateChanged;
        IsVisibleChanged += (_, _) => SyncGifPlayback();
        Loaded += (_, _) => RefreshVisuals();
    }

    private void OnPomodoroStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(RefreshVisuals);
    }

    public void StopAnimations()
    {
        _gifTimer.Stop();
        _pomodoro.StateChanged -= OnPomodoroStateChanged;
        _activeFramesPixels = null;
        _frameSurface = null;
        PhaseGifImage.Source = null;
    }

    public void RefreshVisuals()
    {
        var mins = _pomodoro.RemainingSeconds / 60;
        var secs = _pomodoro.RemainingSeconds % 60;
        TimerTextBlock.Text = $"{mins:00}:{secs:00}";

        if (!WorkValueBox.IsKeyboardFocused)
            WorkValueBox.Text = _pomodoro.WorkMinutes.ToString();
        if (!BreakValueBox.IsKeyboardFocused)
            BreakValueBox.Text = _pomodoro.BreakMinutes.ToString();
        if (!SetsValueBox.IsKeyboardFocused)
            SetsValueBox.Text = _pomodoro.TotalSets.ToString();

        SetStatusTextBlock.Text = Loc.Format("Str_PomoSetFormat", _pomodoro.CurrentSet, _pomodoro.TotalSets);

        var (phaseText, arcBrushKey) = _pomodoro.Phase switch
        {
            PomodoroPhase.Work => (Loc.Get("Str_PomoPhaseWork", "Çalışma"), "AccentBrush"),
            PomodoroPhase.Break => (Loc.Get("Str_PomoPhaseBreak", "Mola"), "SuccessBrush"),
            PomodoroPhase.Finished => (Loc.Get("Str_PomoPhaseDone", "Tamamlandı"), "SuccessBrush"),
            _ => (Loc.Get("Str_PomoPhaseReady", "Hazır"), "AccentBrush")
        };

        PhaseTextBlock.Text = phaseText;
        var arcBrush = TryFindResource(arcBrushKey) as Brush ?? Brushes.Orange;
        ProgressArcPath.Stroke = arcBrush;

        if (_pomodoro.Phase is PomodoroPhase.Work or PomodoroPhase.Break or PomodoroPhase.Finished)
        {
            PhaseTextBlock.Foreground = arcBrush;
        }
        else
        {
            PhaseTextBlock.Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray;
        }

        // Start / Pause button state
        if (_pomodoro.IsRunning)
        {
            StartPauseIcon.Text = "\uE769"; // Pause
            StartPauseLabel.Text = Loc.Get("Str_PomoPause", "Duraklat");
        }
        else
        {
            StartPauseIcon.Text = "\uE768"; // Play
            StartPauseLabel.Text = _pomodoro.Phase is PomodoroPhase.Work or PomodoroPhase.Break
                ? Loc.Get("Str_PomoResume", "Devam Et")
                : Loc.Get("Str_PomoStart", "Başlat");
        }

        UpdateProgressArc(_pomodoro.Phase == PomodoroPhase.Finished ? 1.0 : _pomodoro.ProgressRatio);
        UpdateSetDots();
        SyncGifPlayback();
    }

    private void EnsureActivePhaseFramesLoaded(bool isBreak)
    {
        if (_loadedIsBreak == isBreak && _activeFramesPixels != null) return;

        var uri = isBreak
            ? "pack://application:,,,/EdgeKit.Module.Pomodoro;component/Assets/pomodoro_break_sheet.png"
            : "pack://application:,,,/EdgeKit.Module.Pomodoro;component/Assets/pomodoro_lofi_sheet.png";

        // Release previous phase frames before decoding next so only ONE sheet's pixels ever live in RAM
        _activeFramesPixels = null;
        _loadedIsBreak = isBreak;
        _gifFrameIndex = 0;

        try
        {
            var streamInfo = Application.GetResourceStream(new Uri(uri, UriKind.Absolute));
            if (streamInfo == null) return;

            using var stream = streamInfo.Stream;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            BitmapSource src = decoder.Frames[0];
            if (src.Format != PixelFormats.Bgra32)
            {
                src = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            }

            var tile = src.PixelHeight;
            var count = tile > 0 ? src.PixelWidth / tile : 0;
            if (count <= 0) return;

            var stride = tile * 4;
            var frames = new byte[count][];
            for (var i = 0; i < count; i++)
            {
                var buf = new byte[tile * stride];
                src.CopyPixels(new Int32Rect(i * tile, 0, tile, tile), buf, stride, 0);
                frames[i] = buf;
            }

            _tileSize = tile;
            _activeFramesPixels = frames;

            if (_frameSurface == null || _frameSurface.PixelWidth != tile)
            {
                _frameSurface = new WriteableBitmap(tile, tile, 96, 96, PixelFormats.Bgra32, null);
                PhaseGifImage.Source = _frameSurface;
            }
        }
        catch
        {
            // Keep UI resilient
        }
    }

    private void SyncGifPlayback()
    {
        if (!IsVisible)
        {
            _gifTimer.Stop();
            // Release raw frame buffers when Pomodoro view is hidden so inactive modules hold near-zero RAM
            _activeFramesPixels = null;
            _loadedIsBreak = null;
            return;
        }

        var isBreak = _pomodoro.Phase == PomodoroPhase.Break;
        EnsureActivePhaseFramesLoaded(isBreak);

        if (_activeFramesPixels == null || _activeFramesPixels.Length == 0 || _frameSurface == null)
        {
            _gifTimer.Stop();
            return;
        }

        if (_gifFrameIndex >= _activeFramesPixels.Length) _gifFrameIndex = 0;
        BlitCurrentFrame();

        var shouldAnimate = _pomodoro.IsRunning && _activeFramesPixels.Length > 1;
        if (shouldAnimate)
        {
            if (!_gifTimer.IsEnabled) _gifTimer.Start();
        }
        else
        {
            _gifTimer.Stop();
        }
    }

    private void GifTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible || _activeFramesPixels == null || _activeFramesPixels.Length == 0)
        {
            _gifTimer.Stop();
            return;
        }

        _gifFrameIndex = (_gifFrameIndex + 1) % _activeFramesPixels.Length;
        BlitCurrentFrame();
    }

    private void BlitCurrentFrame()
    {
        if (_frameSurface == null || _activeFramesPixels == null || _tileSize <= 0) return;
        var pixels = _activeFramesPixels[_gifFrameIndex];
        _frameSurface.WritePixels(new Int32Rect(0, 0, _tileSize, _tileSize), pixels, _tileSize * 4, 0);
    }

    private void UpdateProgressArc(double ratio)
    {
        const double radius = 71.75;
        const double cx = 75.0;
        const double cy = 75.0;

        if (ratio <= 0.001)
        {
            ProgressArcPath.Data = Geometry.Empty;
            return;
        }

        var clamped = Math.Min(ratio, 0.9999);
        var angleRad = (clamped * 360.0 - 90.0) * (Math.PI / 180.0);
        var startPoint = new Point(cx, cy - radius);
        var endPoint = new Point(cx + radius * Math.Cos(angleRad), cy + radius * Math.Sin(angleRad));
        var isLargeArc = clamped > 0.5;

        var figure = new PathFigure { StartPoint = startPoint, IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPoint,
            Size = new Size(radius, radius),
            IsLargeArc = isLargeArc,
            SweepDirection = SweepDirection.Clockwise
        });

        var geom = new PathGeometry();
        geom.Figures.Add(figure);
        geom.Freeze();
        ProgressArcPath.Data = geom;
    }

    private void UpdateSetDots()
    {
        SetDotsPanel.Children.Clear();
        var total = Math.Min(_pomodoro.TotalSets, 10);
        var accent = TryFindResource("AccentBrush") as Brush ?? Brushes.Orange;
        var success = TryFindResource("SuccessBrush") as Brush ?? Brushes.Green;
        var muted = TryFindResource("BorderBrush") as Brush ?? Brushes.Gray;

        for (var i = 1; i <= total; i++)
        {
            Brush fill;
            if (_pomodoro.Phase == PomodoroPhase.Finished || i < _pomodoro.CurrentSet)
                fill = success;
            else if (i == _pomodoro.CurrentSet && _pomodoro.Phase != PomodoroPhase.Idle)
                fill = accent;
            else
                fill = muted;

            SetDotsPanel.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = fill,
                Margin = new Thickness(2.5, 0, 2.5, 0)
            });
        }
    }

    private void StartPauseButton_Click(object sender, RoutedEventArgs e) => _pomodoro.ToggleStartPause();
    private void ResetButton_Click(object sender, RoutedEventArgs e) => _pomodoro.Reset();
    private void SkipButton_Click(object sender, RoutedEventArgs e) => _pomodoro.SkipPhase();

    private void WorkMinus_Click(object sender, RoutedEventArgs e) => AdjustConfig(workDelta: -GetStepAmount());
    private void WorkPlus_Click(object sender, RoutedEventArgs e) => AdjustConfig(workDelta: GetStepAmount());
    private void BreakMinus_Click(object sender, RoutedEventArgs e) => AdjustConfig(breakDelta: -GetStepAmount());
    private void BreakPlus_Click(object sender, RoutedEventArgs e) => AdjustConfig(breakDelta: GetStepAmount());
    private void SetsMinus_Click(object sender, RoutedEventArgs e) => AdjustConfig(setsDelta: -1);
    private void SetsPlus_Click(object sender, RoutedEventArgs e) => AdjustConfig(setsDelta: 1);

    private static int GetStepAmount() =>
        (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? 5 : 1;

    private void WorkPanel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        e.Handled = true;
        AdjustConfig(workDelta: (e.Delta > 0 ? 1 : -1) * GetStepAmount());
    }

    private void BreakPanel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        e.Handled = true;
        AdjustConfig(breakDelta: (e.Delta > 0 ? 1 : -1) * GetStepAmount());
    }

    private void SetsPanel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        e.Handled = true;
        AdjustConfig(setsDelta: e.Delta > 0 ? 1 : -1);
    }

    private void NumericBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !e.Text.All(char.IsDigit);
    }

    private void ValueBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitAllNumericInputs();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Keyboard.ClearFocus();
            RefreshVisuals();
            e.Handled = true;
        }
    }

    private void WorkValueBox_LostFocus(object sender, RoutedEventArgs e) => CommitAllNumericInputs();
    private void BreakValueBox_LostFocus(object sender, RoutedEventArgs e) => CommitAllNumericInputs();
    private void SetsValueBox_LostFocus(object sender, RoutedEventArgs e) => CommitAllNumericInputs();

    private void CommitAllNumericInputs()
    {
        var cfg = _getConfig();
        var newWork = int.TryParse(WorkValueBox.Text.Trim(), out var w)
            ? Math.Clamp(w, 1, 120)
            : cfg.Work;
        var newBreak = int.TryParse(BreakValueBox.Text.Trim(), out var b)
            ? Math.Clamp(b, 1, 60)
            : cfg.Break;
        var newSets = int.TryParse(SetsValueBox.Text.Trim(), out var s)
            ? Math.Clamp(s, 1, 12)
            : cfg.Sets;

        ApplyExactConfig(newWork, newBreak, newSets);
    }

    private void AdjustConfig(int workDelta = 0, int breakDelta = 0, int setsDelta = 0)
    {
        var cfg = _getConfig();
        var newWork = Math.Clamp(cfg.Work + workDelta, 1, 120);
        var newBreak = Math.Clamp(cfg.Break + breakDelta, 1, 60);
        var newSets = Math.Clamp(cfg.Sets + setsDelta, 1, 12);
        ApplyExactConfig(newWork, newBreak, newSets);
    }

    private void ApplyExactConfig(int newWork, int newBreak, int newSets)
    {
        _saveConfig(newWork, newBreak, newSets);
        RefreshVisuals();
    }
}
