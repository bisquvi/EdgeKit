using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using EdgeKit.Core;
using edgeNotes.Services;
using edgeNotes.Views.Modules;

namespace EdgeKit.Module.Media;

public sealed class MediaModule : IEdgeModule
{
    private MediaControlService? _mediaService;
    private bool _isEnabled;

    public string Id => "edge-media";
    public string DisplayName => "edgeMedia";
    public string Version => "2.0.0";
    public int SortOrder => 20;
    public string IconGlyph => "\uE8D6";
    public ModuleDropletStyle DropletStyle => new("#A3FFD6", "#1C1678", "\uE8D6");

    public event EventHandler? HeaderTitleChanged;

    public string GetShortName() => Loc.Get("Str_ModuleMediaShort", "Medya");
    public string GetLocalizedName() => Loc.Get("Str_PaletteMedia", "edgeMedia (Neon Mint)");

    public void Initialize(IEdgeKitHost host)
    {
        _mediaService = new MediaControlService();
        _mediaService.StateUpdated += (_, _) => HeaderTitleChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetEnabled(bool enabled)
    {
        _isEnabled = enabled;
        _mediaService?.SetEnabled(enabled);
    }

    public Color GetBaseColor(AppTheme theme) =>
        theme == AppTheme.Dark
            ? Color.FromRgb(28, 22, 120)     // #1C1678
            : Color.FromRgb(241, 255, 248);  // #F1FFF8

    public ResourceDictionary CreatePaletteDictionary(AppTheme theme)
    {
        var path = theme == AppTheme.Dark
            ? "pack://application:,,,/EdgeKit.Module.Media;component/Themes/MediaDarkTheme.xaml"
            : "pack://application:,,,/EdgeKit.Module.Media;component/Themes/MediaLightTheme.xaml";
        return new ResourceDictionary { Source = new Uri(path, UriKind.Absolute) };
    }

    public UIElement CreateView()
    {
        return new MediaModuleView(_mediaService ?? throw new InvalidOperationException("MediaModule not initialized."));
    }

    public void OnActivated(UIElement view)
    {
        if (view is MediaModuleView mv)
        {
            mv.RefreshVisuals();
        }
    }

    public void OnDeactivated(UIElement view)
    {
        _mediaService?.SetViewActive(false);
    }

    public void OnViewDetaching(UIElement view)
    {
        if (view is MediaModuleView mv)
        {
            mv.StopAnimations();
        }
        _mediaService?.SetViewActive(false);
    }

    public void OnWidgetVisibilityChanged(bool isWidgetVisible, bool isModuleActive)
    {
        _mediaService?.SetViewActive(_isEnabled && isWidgetVisible && isModuleActive);
    }

    public void OnThemeOrLanguageChanged(UIElement? view)
    {
        if (view is MediaModuleView mv)
        {
            mv.RefreshVisuals();
        }
    }

    public string? GetHeaderTitle()
    {
        var s = _mediaService?.CurrentState;
        if (s != null && s.HasSession)
        {
            return string.IsNullOrWhiteSpace(s.SourceApp)
                ? Loc.Get("Str_MediaDefaultSource", "Medya")
                : s.SourceApp;
        }
        return Loc.Get("Str_MediaNoSource", "Aktif medya yok");
    }

    public ModuleHeaderAnimation? GetHeaderAnimation() =>
        new("pack://application:,,,/EdgeKit.Module.Media;component/Assets/cat_header_sheet.png",
            FrameIntervalMs: 155,
            DisplaySize: 53);

    public bool IsBlockingAutoHide(UIElement? view) => false;
    public bool HandleKeyDown(UIElement? view, KeyEventArgs e) => false;
    public IReadOnlyList<ModuleHeaderAction> GetHeaderActions() => [];
    public IReadOnlyList<ModuleMenuAction> GetContextMenuActions() => [];
    public UIElement? CreateSettingsSection() => null;

    public void Dispose()
    {
        _mediaService?.Dispose();
        _mediaService = null;
    }
}
