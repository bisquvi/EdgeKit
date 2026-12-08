using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EdgeKit.Core;
using edgeNotes.Services;

namespace edgeNotes.Views.Modules;

public partial class MediaModuleView : UserControl
{
    private readonly MediaControlService _media;
    private readonly DispatcherTimer _marqueePauseTimer;

    private bool _updatingVolumeSlider;
    private bool _playPauseInFlight;
    private bool _isVinylSpinning;
    private string _currentTitleText = string.Empty;
    private int _marqueeGeneration;

    public MediaModuleView(MediaControlService media)
    {
        _media = media;
        _updatingVolumeSlider = true;
        InitializeComponent();
        _updatingVolumeSlider = false;

        _marqueePauseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.0) };
        _marqueePauseTimer.Tick += MarqueePauseTimer_Tick;

        _media.StateUpdated += OnMediaStateUpdated;
        SizeChanged += (_, _) => UpdateTimelineWidth(_media.CurrentState);
        IsVisibleChanged += (_, _) => OnViewVisibilityChanged();
        Loaded += (_, _) => ApplySnapshot(_media.CurrentState);
    }

    private void OnMediaStateUpdated(object? sender, MediaStateSnapshot snapshot)
    {
        Dispatcher.Invoke(() => ApplySnapshot(snapshot));
    }

    public void StopAnimations()
    {
        _media.StateUpdated -= OnMediaStateUpdated;
        StopMarqueeToEllipsis();
        UpdateVinylSpinState(false);
    }

    public void RefreshVisuals()
    {
        ApplySnapshot(_media.CurrentState);
    }

    private void OnViewVisibilityChanged()
    {
        var visible = IsVisible;
        UpdateVinylSpinState(visible && _media.CurrentState.HasSession && _media.CurrentState.IsPlaying);

        if (visible)
        {
            RestartMarqueeIfNeeded(forceReset: true);
        }
        else
        {
            StopMarqueeToEllipsis();
        }
    }

    private void ApplySnapshot(MediaStateSnapshot s)
    {
        string title;
        if (s.HasSession)
        {
            title = string.IsNullOrWhiteSpace(s.Title)
                ? Loc.Get("Str_MediaUntitled", "Bilinmeyen Medya")
                : s.Title;
            TrackArtistText.Text = string.IsNullOrWhiteSpace(s.Artist)
                ? (string.IsNullOrWhiteSpace(s.SourceApp) ? Loc.Get("Str_MediaDefaultSource", "Medya") : s.SourceApp)
                : s.Artist;
            PlayPauseButton.Content = s.IsPlaying ? "\uE769" : "\uE768";
        }
        else
        {
            title = Loc.Get("Str_MediaNothingPlaying", "Şu an çalan medya yok");
            TrackArtistText.Text = Loc.Get("Str_MediaHint", "Spotify, YouTube veya YouTube Music açın");
            PlayPauseButton.Content = "\uE768";
        }

        if (!string.Equals(_currentTitleText, title, StringComparison.Ordinal))
        {
            _currentTitleText = title;
            TrackTitleEllipsisText.Text = title;
            TrackTitleMarqueeText.Text = title;
            RestartMarqueeIfNeeded(forceReset: true);
        }

        UpdateVinylSpinState(IsVisible && s.HasSession && s.IsPlaying);

        PrevButton.IsEnabled = s.HasSession;
        NextButton.IsEnabled = s.HasSession;
        PlayPauseButton.IsEnabled = s.HasSession;
        SeekBackButton.IsEnabled = s.HasSession;
        SeekForwardButton.IsEnabled = s.HasSession;

        PositionText.Text = FormatTime(s.Position);
        DurationText.Text = FormatTime(s.Duration);
        UpdateTimelineWidth(s);

        // Sync volume slider without triggering feedback loop
        _updatingVolumeSlider = true;
        VolumeSlider.Value = s.VolumePercent;
        _updatingVolumeSlider = false;

        VolumePercentText.Text = $"{s.VolumePercent}%";
        MuteButton.Content = s.IsMuted || s.VolumePercent == 0 ? "\uE74F" : "\uE767";
    }

    #region Spinning Pixel-Art Vinyl

    private void UpdateVinylSpinState(bool shouldSpin)
    {
        if (shouldSpin == _isVinylSpinning) return;
        _isVinylSpinning = shouldSpin;

        if (shouldSpin)
        {
            var currentAngle = VinylRotateTransform.Angle % 360.0;
            var anim = new DoubleAnimation(currentAngle, currentAngle + 360.0, TimeSpan.FromSeconds(7.5))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            VinylRotateTransform.BeginAnimation(RotateTransform.AngleProperty, anim);
        }
        else
        {
            // Freeze cleanly at current angle with zero background animation cost
            var heldAngle = VinylRotateTransform.Angle % 360.0;
            VinylRotateTransform.BeginAnimation(RotateTransform.AngleProperty, null);
            VinylRotateTransform.Angle = heldAngle;
        }
    }

    #endregion

    #region Smooth Marquee Title Scroll

    private void TitleClipHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible)
        {
            RestartMarqueeIfNeeded(forceReset: true);
        }
    }

    private void StopMarqueeToEllipsis()
    {
        _marqueeGeneration++;
        _marqueePauseTimer.Stop();
        TitleMarqueeTransform.BeginAnimation(TranslateTransform.XProperty, null);
        TitleMarqueeTransform.X = 0;
        TitleMarqueeCanvas.Visibility = Visibility.Collapsed;
        TrackTitleEllipsisText.Visibility = Visibility.Visible;
    }

    private void RestartMarqueeIfNeeded(bool forceReset)
    {
        if (!IsVisible || TitleClipHost.ActualWidth <= 0)
        {
            StopMarqueeToEllipsis();
            return;
        }

        TrackTitleMarqueeText.Measure(new Size(double.PositiveInfinity, 20));
        var textWidth = TrackTitleMarqueeText.DesiredSize.Width;
        var hostWidth = TitleClipHost.ActualWidth;

        if (textWidth <= hostWidth + 1)
        {
            StopMarqueeToEllipsis();
            return;
        }

        if (!forceReset && _marqueePauseTimer.IsEnabled) return;

        // Show crisp "..." ellipsis briefly at start, then begin gentle marquee slide
        StopMarqueeToEllipsis();
        _marqueePauseTimer.Interval = TimeSpan.FromSeconds(1.8);
        _marqueePauseTimer.Start();
    }

    private void MarqueePauseTimer_Tick(object? sender, EventArgs e)
    {
        _marqueePauseTimer.Stop();
        if (!IsVisible || TitleClipHost.ActualWidth <= 0) return;

        TrackTitleMarqueeText.Measure(new Size(double.PositiveInfinity, 20));
        var overflow = TrackTitleMarqueeText.DesiredSize.Width - TitleClipHost.ActualWidth;
        if (overflow <= 1)
        {
            StopMarqueeToEllipsis();
            return;
        }

        var gen = ++_marqueeGeneration;

        // Switch from "..." ellipsis to clipped smooth scrolling text
        TrackTitleEllipsisText.Visibility = Visibility.Collapsed;
        TitleMarqueeCanvas.Visibility = Visibility.Visible;
        TitleMarqueeTransform.X = 0;

        // Gentle ~26 px/sec reading speed + slight extra margin at the end
        var travel = overflow + 10.0;
        var durationSec = Math.Clamp(travel / 26.0, 2.2, 18.0);

        var anim = new DoubleAnimation(0, -travel, TimeSpan.FromSeconds(durationSec))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };

        anim.Completed += (_, _) =>
        {
            if (_marqueeGeneration != gen || !IsVisible) return;

            // Brief pause at end of title, then return cleanly to start ("...") and repeat
            var endPause = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
            endPause.Tick += (_, _) =>
            {
                endPause.Stop();
                if (_marqueeGeneration != gen || !IsVisible) return;
                RestartMarqueeIfNeeded(forceReset: true);
            };
            endPause.Start();
        };

        TitleMarqueeTransform.BeginAnimation(TranslateTransform.XProperty, anim);
    }

    #endregion

    private void UpdateTimelineWidth(MediaStateSnapshot s)
    {
        if (TimelineTrack.ActualWidth <= 0) return;
        if (!s.HasSession || s.Duration <= TimeSpan.Zero)
        {
            TimelineFill.Width = 0;
            return;
        }

        var ratio = Math.Clamp(s.Position.TotalSeconds / s.Duration.TotalSeconds, 0.0, 1.0);
        TimelineFill.Width = TimelineTrack.ActualWidth * ratio;
    }

    private static string FormatTime(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes}:{ts.Seconds:00}";
    }

    private async void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playPauseInFlight) return;
        _playPauseInFlight = true;
        try
        {
            await _media.TogglePlayPauseAsync();
        }
        finally
        {
            _playPauseInFlight = false;
        }
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e) =>
        await _media.NextAsync();

    private async void PrevButton_Click(object sender, RoutedEventArgs e) =>
        await _media.PreviousAsync();

    private async void SeekBackButton_Click(object sender, RoutedEventArgs e) =>
        await _media.SeekBySecondsAsync(-5);

    private async void SeekForwardButton_Click(object sender, RoutedEventArgs e) =>
        await _media.SeekBySecondsAsync(5);

    private void MuteButton_Click(object sender, RoutedEventArgs e) =>
        _media.ToggleMute();

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingVolumeSlider || !IsLoaded || VolumePercentText == null) return;
        var val = (int)Math.Round(e.NewValue);
        VolumePercentText.Text = $"{val}%";
        _media.SetVolume(val);
    }
}
