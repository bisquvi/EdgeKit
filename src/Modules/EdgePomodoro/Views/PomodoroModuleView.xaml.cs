using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using EdgeKit.Core;
using edgeNotes.Services;

namespace edgeNotes.Views.Modules;

public partial class PomodoroModuleView : UserControl
{
    private readonly PomodoroService _pomodoro;
    private readonly AmbientSoundService _ambient;
    private readonly Func<(int Work, int Break, int Sets, bool Sound)> _getConfig;
    private readonly Action<int, int, int> _saveConfig;
    private readonly DispatcherTimer _gifTimer;

    private WriteableBitmap? _frameSurface;
    private byte[][]? _activeFramesPixels;
    private int _tileSize;
    private bool? _loadedIsBreak;
    private int _gifFrameIndex;

    // Ambient sound 3D wheel picker state
    private bool _isAmbientPickerOpen;
    private readonly List<WheelItemVisual> _wheelItems = [];
    private double _wheelCurrentOffset;
    private int _wheelTargetIndex;
    private bool _isWheelAnimating;
    private long _lastWheelTick;
    private bool _isDraggingWheel;
    private double _dragStartY;
    private double _dragStartOffset;
    private bool _dragMoved;
    private bool _isSyncingVolumeSlider;
    private bool _isVolumePopupOpen;
    private readonly DispatcherTimer _hoverCloseTimer;

    private sealed class WheelItemVisual
    {
        public required AmbientSoundTrack Track { get; init; }
        public required StackPanel Container { get; init; }
        public required Ellipse PlayingDot { get; init; }
        public required TextBlock Label { get; init; }
        public required ScaleTransform Scale { get; init; }
    }

    public PomodoroModuleView(
        PomodoroService pomodoro,
        AmbientSoundService ambient,
        Func<(int Work, int Break, int Sets, bool Sound)> getConfig,
        Action<int, int, int> saveConfig)
    {
        _pomodoro = pomodoro;
        _ambient = ambient;
        _getConfig = getConfig;
        _saveConfig = saveConfig;

        _gifTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _gifTimer.Tick += GifTimer_Tick;

        _hoverCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        _hoverCloseTimer.Tick += HoverCloseTimer_Tick;

        _isSyncingVolumeSlider = true;
        InitializeComponent();
        _isSyncingVolumeSlider = false;

        BuildAmbientWheelItems();

        _pomodoro.StateChanged += OnPomodoroStateChanged;
        _ambient.StateChanged += OnAmbientStateChanged;
        IsVisibleChanged += (_, _) => SyncGifPlayback();
        Loaded += (_, _) => RefreshVisuals();
    }

    private void OnPomodoroStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(RefreshVisuals);
    }

    private void OnAmbientStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(UpdateAmbientVisuals);
    }

    public void StopAnimations()
    {
        _gifTimer.Stop();
        _hoverCloseTimer.Stop();
        StopWheelAnimation();
        _pomodoro.StateChanged -= OnPomodoroStateChanged;
        _ambient.StateChanged -= OnAmbientStateChanged;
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
        UpdateAmbientVisuals();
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

        var shouldAnimate = !_isAmbientPickerOpen && _pomodoro.IsRunning && _activeFramesPixels.Length > 1;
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

    #region Ambient Sound Pill & 3D Circular Wheel Picker

    private void BuildAmbientWheelItems()
    {
        AmbientWheelCanvas.Children.Clear();
        _wheelItems.Clear();

        foreach (var track in AmbientSoundService.Tracks)
        {
            var scale = new ScaleTransform(1.0, 1.0);
            var dot = new Ellipse
            {
                Width = 5,
                Height = 5,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var label = new TextBlock
            {
                Text = track.DisplayName,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scale,
                Height = 22
            };
            panel.Children.Add(dot);
            panel.Children.Add(label);

            AmbientWheelCanvas.Children.Add(panel);
            _wheelItems.Add(new WheelItemVisual
            {
                Track = track,
                Container = panel,
                PlayingDot = dot,
                Label = label,
                Scale = scale
            });
        }

        SyncWheelIndexToActiveTrack();
        UpdateWheelLayout();
    }

    private void SyncWheelIndexToActiveTrack()
    {
        if (string.IsNullOrEmpty(_ambient.ActiveTrackId)) return;
        for (var i = 0; i < AmbientSoundService.Tracks.Count; i++)
        {
            if (string.Equals(AmbientSoundService.Tracks[i].Id, _ambient.ActiveTrackId, StringComparison.OrdinalIgnoreCase))
            {
                _wheelTargetIndex = i;
                if (!_isWheelAnimating && !_isDraggingWheel)
                {
                    _wheelCurrentOffset = i;
                }
                break;
            }
        }
    }

    private void UpdateAmbientVisuals()
    {
        var accent = TryFindResource("AccentBrush") as Brush ?? Brushes.MediumPurple;
        var secondary = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray;
        var danger = TryFindResource("DangerBrush") as Brush ?? Brushes.IndianRed;
        var border = TryFindResource("BorderBrush") as Brush ?? Brushes.Gray;

        var isPlaying = _ambient.IsPlaying;
        var isMuted = _ambient.IsMuted;

        // Hover action buttons
        AmbientStopButton.IsEnabled = isPlaying;
        AmbientMuteButton.IsEnabled = true;
        AmbientMuteButton.Content = isMuted ? "\uE74F" : "\uE767";
        AmbientMuteButton.Foreground = isMuted ? danger : (isPlaying ? primaryOrSecondary(accent) : secondary);
        AmbientMuteButton.ToolTip = isMuted
            ? Loc.Get("Str_PomoAmbientUnmute", "Sesi Aç")
            : Loc.Get("Str_PomoAmbientMute", "Sessize Al");
        AmbientStopButton.ToolTip = Loc.Get("Str_PomoAmbientStop", "Arka Plan Sesini Durdur");

        // Sync vertical volume slider without triggering loop
        _isSyncingVolumeSlider = true;
        AmbientVolumeSlider.Value = isMuted ? 0.0 : _ambient.Volume;
        _isSyncingVolumeSlider = false;

        Brush primaryOrSecondary(Brush active) => isPlaying ? active : secondary;

        // Main sound toggle button
        AmbientToggleButton.Content = (isPlaying && isMuted) ? "\uE74F" : "\uE8D6";
        AmbientToggleButton.Foreground = (_isAmbientPickerOpen || isPlaying) ? accent : secondary;
        AmbientToggleButton.ToolTip = _isAmbientPickerOpen
            ? Loc.Get("Str_PomoAmbientBackToGif", "Animasyona Dön")
            : Loc.Get("Str_PomoAmbientToggle", "Arka Plan Sesleri");
        AmbientControlPill.BorderBrush = (_isAmbientPickerOpen || isPlaying) ? accent : border;

        // Refresh localized labels on wheel items
        foreach (var item in _wheelItems)
        {
            item.Label.Text = item.Track.DisplayName;
        }

        if (_isAmbientPickerOpen)
        {
            UpdateWheelLayout();
        }
    }

    private void AmbientControlRoot_MouseEnter(object sender, MouseEventArgs e)
    {
        _hoverCloseTimer.Stop();
        AnimateHoverActions(expand: true);
    }

    private void AmbientControlRoot_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverCloseTimer.Stop();
        _hoverCloseTimer.Start();
    }

    private void AmbientMuteButton_MouseEnter(object sender, MouseEventArgs e)
    {
        _hoverCloseTimer.Stop();
        AnimateHoverActions(expand: true);
        AnimateVolumePopup(open: true);
    }

    private void AmbientVolumePopup_MouseEnter(object sender, MouseEventArgs e)
    {
        _hoverCloseTimer.Stop();
        AnimateHoverActions(expand: true);
        AnimateVolumePopup(open: true);
    }

    private void AmbientMuteArea_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverCloseTimer.Stop();
        _hoverCloseTimer.Start();
    }

    private void HoverCloseTimer_Tick(object? sender, EventArgs e)
    {
        _hoverCloseTimer.Stop();

        var overMuteOrVolume = AmbientMuteButton.IsMouseOver || AmbientVolumePopup.IsMouseOver || AmbientVolumeSlider.IsMouseCaptureWithin;
        if (!overMuteOrVolume && _isVolumePopupOpen)
        {
            AnimateVolumePopup(open: false);
        }

        var overRoot = AmbientControlRoot.IsMouseOver || AmbientVolumeSlider.IsMouseCaptureWithin;
        if (!overRoot)
        {
            AnimateHoverActions(expand: false);
            if (_isVolumePopupOpen)
            {
                AnimateVolumePopup(open: false);
            }
        }
    }

    private void AnimateVolumePopup(bool open)
    {
        if (_isVolumePopupOpen == open) return;
        _isVolumePopupOpen = open;

        var duration = TimeSpan.FromMilliseconds(open ? 170 : 140);
        IEasingFunction ease = open
            ? new CubicEase { EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseInOut };

        AmbientVolumePopup.BeginAnimation(FrameworkElement.HeightProperty,
            new DoubleAnimation { To = open ? 86.0 : 0.0, Duration = duration, EasingFunction = ease });
        AmbientVolumePopup.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation { To = open ? 1.0 : 0.0, Duration = duration, EasingFunction = ease });
    }

    private void AmbientVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingVolumeSlider || _ambient == null) return;
        _ambient.SetVolume(e.NewValue);
    }

    private void AmbientVolume_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        e.Handled = true;
        var current = _ambient.IsMuted ? 0.0 : _ambient.Volume;
        var delta = e.Delta > 0 ? 0.06 : -0.06;
        _ambient.SetVolume(Math.Clamp(current + delta, 0.0, 1.0));
    }

    private void AnimateHoverActions(bool expand)
    {
        var duration = TimeSpan.FromMilliseconds(expand ? 180 : 150);
        IEasingFunction ease = expand
            ? new CubicEase { EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseInOut };

        var widthAnim = new DoubleAnimation
        {
            To = expand ? 56.0 : 0.0,
            Duration = duration,
            EasingFunction = ease
        };
        var opacityAnim = new DoubleAnimation
        {
            To = expand ? 1.0 : 0.0,
            Duration = duration,
            EasingFunction = ease
        };

        AmbientHoverActions.BeginAnimation(FrameworkElement.WidthProperty, widthAnim);
        AmbientHoverActions.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
    }

    private void AmbientToggleButton_Click(object sender, RoutedEventArgs e)
    {
        SetAmbientPickerOpen(!_isAmbientPickerOpen);
    }

    private void AmbientMuteButton_Click(object sender, RoutedEventArgs e)
    {
        _ambient.ToggleMute();
    }

    private void AmbientStopButton_Click(object sender, RoutedEventArgs e)
    {
        _ambient.Stop();
    }

    private void SetAmbientPickerOpen(bool open)
    {
        if (_isAmbientPickerOpen == open) return;
        _isAmbientPickerOpen = open;

        var dur = TimeSpan.FromMilliseconds(180);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (open)
        {
            SyncWheelIndexToActiveTrack();
            _wheelCurrentOffset = _wheelTargetIndex;
            AmbientPickerContainer.Visibility = Visibility.Visible;
            UpdateWheelLayout();

            AmbientPickerContainer.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
            PhaseGifImage.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)));
            PhaseBadge.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)));
        }
        else
        {
            StopWheelAnimation();
            var hideAnim = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
            hideAnim.Completed += (_, _) =>
            {
                if (!_isAmbientPickerOpen)
                {
                    AmbientPickerContainer.Visibility = Visibility.Collapsed;
                }
            };
            AmbientPickerContainer.BeginAnimation(UIElement.OpacityProperty, hideAnim);

            PhaseGifImage.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(1.0, dur) { EasingFunction = ease });
            PhaseBadge.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0.94, dur) { EasingFunction = ease });
        }

        UpdateAmbientVisuals();
        SyncGifPlayback();
    }

    private void AmbientPicker_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        e.Handled = true;

        var step = e.Delta > 0 ? -1 : 1;
        var nextIndex = Math.Clamp(_wheelTargetIndex + step, 0, _wheelItems.Count - 1);
        if (nextIndex != _wheelTargetIndex || !_ambient.IsPlaying)
        {
            SelectWheelIndex(nextIndex, playTrack: true);
        }
    }

    private void AmbientPicker_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(AmbientPickerContainer);
        _isDraggingWheel = true;
        _dragMoved = false;
        _dragStartY = pos.Y;
        _dragStartOffset = _wheelCurrentOffset;
        StopWheelAnimation();
        AmbientPickerContainer.CaptureMouse();
        e.Handled = true;
    }

    private void AmbientPicker_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingWheel) return;
        var pos = e.GetPosition(AmbientPickerContainer);
        var deltaY = pos.Y - _dragStartY;
        if (Math.Abs(deltaY) > 4.0)
        {
            _dragMoved = true;
        }

        if (_dragMoved)
        {
            const double pixelsPerItem = 34.0;
            var rawOffset = _dragStartOffset - (deltaY / pixelsPerItem);
            // Soft rubber-band resistance at the top & bottom ends
            var maxIdx = _wheelItems.Count - 1;
            if (rawOffset < 0)
                rawOffset *= 0.35;
            else if (rawOffset > maxIdx)
                rawOffset = maxIdx + (rawOffset - maxIdx) * 0.35;

            _wheelCurrentOffset = rawOffset;
            UpdateWheelLayout();
        }
    }

    private void AmbientPicker_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingWheel) return;
        _isDraggingWheel = false;
        if (AmbientPickerContainer.IsMouseCaptured)
        {
            AmbientPickerContainer.ReleaseMouseCapture();
        }

        if (_dragMoved)
        {
            var snapped = Math.Clamp((int)Math.Round(_wheelCurrentOffset), 0, _wheelItems.Count - 1);
            SelectWheelIndex(snapped, playTrack: true);
        }
        else
        {
            // Tap/click: figure out which visible slot was clicked relative to center (y = 68)
            var clickY = e.GetPosition(AmbientPickerContainer).Y;
            var dy = clickY - 68.0;
            int step = 0;
            if (dy < -16.0) step = dy < -46.0 ? -2 : -1;
            else if (dy > 16.0) step = dy > 46.0 ? 2 : 1;

            var clickedIndex = Math.Clamp(_wheelTargetIndex + step, 0, _wheelItems.Count - 1);
            if (_ambient.IsMuted && clickedIndex == _wheelTargetIndex && _ambient.IsPlaying)
            {
                _ambient.SetMuted(false);
            }
            SelectWheelIndex(clickedIndex, playTrack: true);
        }

        e.Handled = true;
    }

    private void SelectWheelIndex(int index, bool playTrack)
    {
        if (_wheelItems.Count == 0) return;
        _wheelTargetIndex = Math.Clamp(index, 0, _wheelItems.Count - 1);
        StartWheelAnimation();

        if (playTrack)
        {
            var track = _wheelItems[_wheelTargetIndex].Track;
            if (!_ambient.IsPlaying || !string.Equals(_ambient.ActiveTrackId, track.Id, StringComparison.OrdinalIgnoreCase))
            {
                _ambient.Play(track.Id);
            }
        }
    }

    private void StartWheelAnimation()
    {
        if (_isWheelAnimating) return;
        _isWheelAnimating = true;
        _lastWheelTick = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnWheelRendering;
    }

    private void StopWheelAnimation()
    {
        if (!_isWheelAnimating) return;
        _isWheelAnimating = false;
        CompositionTarget.Rendering -= OnWheelRendering;
    }

    private void OnWheelRendering(object? sender, EventArgs e)
    {
        if (!_isAmbientPickerOpen || _isDraggingWheel)
        {
            StopWheelAnimation();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = Math.Clamp((double)(now - _lastWheelTick) / Stopwatch.Frequency, 0.001, 0.05);
        _lastWheelTick = now;

        var diff = _wheelTargetIndex - _wheelCurrentOffset;
        if (Math.Abs(diff) < 0.002)
        {
            _wheelCurrentOffset = _wheelTargetIndex;
            UpdateWheelLayout();
            StopWheelAnimation();
            return;
        }

        // Smooth exponential critically-damped ease toward target index
        var factor = 1.0 - Math.Exp(-14.0 * dt);
        _wheelCurrentOffset += diff * factor;
        UpdateWheelLayout();
    }

    private void UpdateWheelLayout()
    {
        const double centerX = 68.0;
        const double centerY = 68.0;
        const double drumRadius = 57.0;
        const double anglePerItem = 0.62; // radians per slot (~35.5°)

        var primaryBrush = TryFindResource("PrimaryTextBrush") as Brush ?? Brushes.White;
        var secondaryBrush = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.LightGray;
        var accentBrush = TryFindResource("AccentBrush") as Brush ?? Brushes.MediumPurple;

        for (var i = 0; i < _wheelItems.Count; i++)
        {
            var item = _wheelItems[i];
            var d = i - _wheelCurrentOffset;
            var absD = Math.Abs(d);

            if (absD > 2.45)
            {
                item.Container.Visibility = Visibility.Collapsed;
                continue;
            }

            item.Container.Visibility = Visibility.Visible;

            var angle = d * anglePerItem;
            var cosA = Math.Max(0.0, Math.Cos(angle));
            var y = centerY + Math.Sin(angle) * drumRadius;

            // Iconic 3D drum perspective: center is crisp & full-size; top/bottom shrink & fade out
            var scaleX = 0.58 + 0.42 * cosA;
            var scaleY = 0.42 + 0.58 * cosA;
            var opacity = Math.Pow(cosA, 1.8);

            var isCenter = absD < 0.45;
            var isActiveTrack = _ambient.IsPlaying &&
                                string.Equals(_ambient.ActiveTrackId, item.Track.Id, StringComparison.OrdinalIgnoreCase);

            item.Label.FontWeight = isCenter ? FontWeights.Bold : FontWeights.Medium;
            item.Label.Foreground = isActiveTrack
                ? accentBrush
                : (isCenter ? primaryBrush : secondaryBrush);

            item.PlayingDot.Fill = accentBrush;
            item.PlayingDot.Visibility = isActiveTrack ? Visibility.Visible : Visibility.Collapsed;
            item.PlayingDot.Opacity = _ambient.IsMuted ? 0.35 : 1.0;

            item.Scale.ScaleX = scaleX;
            item.Scale.ScaleY = scaleY;
            item.Container.Opacity = opacity;

            item.Container.Measure(new Size(124, 24));
            var itemW = Math.Min(item.Container.DesiredSize.Width, 120);
            var itemH = item.Container.DesiredSize.Height > 0 ? item.Container.DesiredSize.Height : 22.0;

            Canvas.SetLeft(item.Container, centerX - itemW / 2.0);
            Canvas.SetTop(item.Container, y - itemH / 2.0);
            Panel.SetZIndex(item.Container, isCenter ? 5 : (absD < 1.3 ? 3 : 1));
        }

        WheelUpHint.Opacity = _wheelCurrentOffset > 0.15 ? 0.48 : 0.08;
        WheelDownHint.Opacity = _wheelCurrentOffset < (_wheelItems.Count - 1.15) ? 0.48 : 0.08;
    }

    #endregion
}
