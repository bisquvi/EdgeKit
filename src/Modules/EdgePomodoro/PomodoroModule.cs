using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EdgeKit.Core;
using edgeNotes.Services;
using edgeNotes.Views.Modules;

namespace EdgeKit.Module.Pomodoro;

public sealed class PomodoroModule : IEdgeModule
{
    private IEdgeKitHost? _host;
    private PomodoroService? _pomodoroService;
    private AmbientSoundService? _ambientSoundService;
    private int _workMinutes = 25;
    private int _breakMinutes = 5;
    private int _totalSets = 4;
    private bool _soundEnabled = true;

    public string Id => "edge-pomodoro";
    public string DisplayName => "edgePomodoro";
    public string Version => "2.2.3";
    public int SortOrder => 10;
    public string IconGlyph => "\uE916";
    public ModuleDropletStyle DropletStyle => new("#00105B", "#C9B5E0", "\uE916");

    public event EventHandler? HeaderTitleChanged
    {
        add { }
        remove { }
    }

    public string GetShortName() => Loc.Get("Str_ModulePomodoroShort", "Pomodoro");
    public string GetLocalizedName() => Loc.Get("Str_PalettePomodoro", "edgePomodoro (Lacivert / Altın)");

    public void Initialize(IEdgeKitHost host)
    {
        _host = host;

        if (int.TryParse(host.GetSetting("PomodoroWorkMinutes"), out var w))
            _workMinutes = Math.Clamp(w, 1, 120);
        if (int.TryParse(host.GetSetting("PomodoroBreakMinutes"), out var b))
            _breakMinutes = Math.Clamp(b, 1, 60);
        if (int.TryParse(host.GetSetting("PomodoroTotalSets"), out var s))
            _totalSets = Math.Clamp(s, 1, 12);
        if (bool.TryParse(host.GetSetting("PomodoroSoundEnabled"), out var snd))
            _soundEnabled = snd;

        _pomodoroService = new PomodoroService(_workMinutes, _breakMinutes, _totalSets, _soundEnabled);
        _pomodoroService.PhaseCompleted += OnPhaseCompleted;
        _ambientSoundService = new AmbientSoundService();
        if (double.TryParse(host.GetSetting("PomodoroAmbientVolume"), NumberStyles.Float, CultureInfo.InvariantCulture, out var vol))
        {
            _ambientSoundService.SetVolume(vol);
        }
        _ambientSoundService.StateChanged += OnAmbientStateChanged;
    }

    private void OnAmbientStateChanged(object? sender, EventArgs e)
    {
        if (_ambientSoundService != null && !_ambientSoundService.IsMuted)
        {
            _host?.SetSetting("PomodoroAmbientVolume", _ambientSoundService.Volume.ToString("0.###", CultureInfo.InvariantCulture));
        }
    }

    private void OnPhaseCompleted(object? sender, PomodoroPhaseCompletedEventArgs e)
    {
        var title = Loc.Get("Str_ModulePomodoro", "edgePomodoro");
        string body;
        if (e.NextPhase == PomodoroPhase.Finished)
            body = Loc.Format("Str_PomoNotifAllDone", e.TotalSets);
        else if (e.CompletedPhase == PomodoroPhase.Work)
            body = Loc.Format("Str_PomoNotifWorkDone", e.CompletedSet, e.TotalSets);
        else
            body = Loc.Format("Str_PomoNotifBreakDone", e.CompletedSet + 1, e.TotalSets);

        _host?.ShowNotification(title, body);
    }

    public void SetEnabled(bool enabled)
    {
        _pomodoroService?.SetEnabled(enabled);
        if (!enabled)
        {
            _ambientSoundService?.Stop();
        }
    }

    public Color GetBaseColor(AppTheme theme) =>
        theme == AppTheme.Dark
            ? Color.FromRgb(0, 16, 91)      // #00105B
            : Color.FromRgb(252, 249, 236); // #FCF9EC

    public ResourceDictionary CreatePaletteDictionary(AppTheme theme)
    {
        var path = theme == AppTheme.Dark
            ? "pack://application:,,,/EdgeKit.Module.Pomodoro;component/Themes/PomodoroDarkTheme.xaml"
            : "pack://application:,,,/EdgeKit.Module.Pomodoro;component/Themes/PomodoroLightTheme.xaml";
        return new ResourceDictionary { Source = new Uri(path, UriKind.Absolute) };
    }

    public UIElement CreateView()
    {
        if (_pomodoroService == null || _ambientSoundService == null || _host == null)
            throw new InvalidOperationException("PomodoroModule not initialized.");

        return new PomodoroModuleView(
            _pomodoroService,
            _ambientSoundService,
            () => (_workMinutes, _breakMinutes, _totalSets, _soundEnabled),
            (w, b, s) =>
            {
                _workMinutes = w;
                _breakMinutes = b;
                _totalSets = s;
                _host.SetSetting("PomodoroWorkMinutes", w.ToString(CultureInfo.InvariantCulture));
                _host.SetSetting("PomodoroBreakMinutes", b.ToString(CultureInfo.InvariantCulture));
                _host.SetSetting("PomodoroTotalSets", s.ToString(CultureInfo.InvariantCulture));
                _pomodoroService.Configure(w, b, s, _soundEnabled);
            });
    }

    public void OnActivated(UIElement view)
    {
        if (view is PomodoroModuleView pv) pv.RefreshVisuals();
    }

    public void OnDeactivated(UIElement view) { }

    public void OnViewDetaching(UIElement view)
    {
        if (view is PomodoroModuleView pv) pv.StopAnimations();
    }

    public void OnWidgetVisibilityChanged(bool isWidgetVisible, bool isModuleActive) { }

    public void OnThemeOrLanguageChanged(UIElement? view)
    {
        if (view is PomodoroModuleView pv) pv.RefreshVisuals();
    }

    public string? GetHeaderTitle() => null; // Pomodoro hides the header title

    public ModuleHeaderAnimation? GetHeaderAnimation() =>
        new("pack://application:,,,/EdgeKit.Module.Pomodoro;component/Assets/mantis_header_sheet.png",
            FrameIntervalMs: 175,
            DisplaySize: 53);
    public bool IsBlockingAutoHide(UIElement? view) => false;
    public bool HandleKeyDown(UIElement? view, KeyEventArgs e) => false;
    public IReadOnlyList<ModuleHeaderAction> GetHeaderActions() => [];
    public IReadOnlyList<ModuleMenuAction> GetContextMenuActions() => [];

    public UIElement CreateSettingsSection()
    {
        var cb = new CheckBox
        {
            Content = Loc.Get("Str_SettingsPomodoroSound", "Pomodoro bitiş bildirim sesi"),
            IsChecked = _soundEnabled,
            FontSize = 11.5,
            Margin = new Thickness(0, 4, 0, 2)
        };
        cb.SetResourceReference(Control.ForegroundProperty, "SecondaryTextBrush");
        cb.Checked += (_, _) => UpdateSound(true);
        cb.Unchecked += (_, _) => UpdateSound(false);
        return cb;
    }

    private void UpdateSound(bool enabled)
    {
        _soundEnabled = enabled;
        _host?.SetSetting("PomodoroSoundEnabled", enabled.ToString());
        _pomodoroService?.Configure(_workMinutes, _breakMinutes, _totalSets, _soundEnabled);
    }

    public void Dispose()
    {
        if (_ambientSoundService != null)
        {
            _ambientSoundService.StateChanged -= OnAmbientStateChanged;
            _ambientSoundService.Dispose();
            _ambientSoundService = null;
        }

        if (_pomodoroService != null)
        {
            _pomodoroService.PhaseCompleted -= OnPhaseCompleted;
            _pomodoroService.Dispose();
            _pomodoroService = null;
        }
    }
}
