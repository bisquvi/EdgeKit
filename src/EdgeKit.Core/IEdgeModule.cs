using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace EdgeKit.Core;

public sealed record ModuleDropletStyle(string FillHex, string IconHex, string IconGlyph);

public sealed record ModuleHeaderAnimation(
    string SpriteSheetPackUri,
    int FrameIntervalMs = 175,
    double DisplaySize = 53);

public sealed record ModuleHeaderAction(
    string Id,
    string IconGlyph,
    Func<string> GetTooltip,
    Action Execute);

public sealed record ModuleMenuAction(
    string Id,
    Func<string> GetHeader,
    Action Execute,
    bool OnlyWhenActive = true);

/// <summary>
/// Services exposed by EdgeKit.App to every dynamically loaded module.
/// </summary>
public interface IEdgeKitHost
{
    string DataDirectory { get; }
    string DatabasePath { get; }
    AppTheme CurrentTheme { get; }
    AppLanguage CurrentLanguage { get; }

    string? GetSetting(string key);
    void SetSetting(string key, string value);

    void ShowNotification(string title, string body);
    void ScheduleIdleMemoryTrim();
    void SwitchToModule(string moduleId);
    void RequestActivateWidget();
}

/// <summary>
/// Contract implemented by every EdgeKit module plugin (e.g., edgeNotes, edgePomodoro, edgeMedia).
/// </summary>
public interface IEdgeModule : IDisposable
{
    /// <summary>Stable unique identifier (matches registry/modules.json id, e.g. "edge-notes").</summary>
    string Id { get; }

    /// <summary>Display name (e.g. "edgeNotes").</summary>
    string DisplayName { get; }

    /// <summary>Short localized label shown in the widget switcher bar.</summary>
    string GetShortName();

    /// <summary>Localized display name for settings and palette selection.</summary>
    string GetLocalizedName();

    /// <summary>Semantic version of the module.</summary>
    string Version { get; }

    /// <summary>Default sort order in the switcher bar and dock (lower comes first).</summary>
    int SortOrder { get; }

    /// <summary>Segoe MDL2 Assets icon glyph.</summary>
    string IconGlyph { get; }

    /// <summary>Visual styling for the right-edge liquid droplet dock.</summary>
    ModuleDropletStyle DropletStyle { get; }

    /// <summary>Raised when the module wants the widget header title to refresh.</summary>
    event EventHandler? HeaderTitleChanged;

    /// <summary>Initializes the module with host services. Called once after plugin load.</summary>
    void Initialize(IEdgeKitHost host);

    /// <summary>Starts or stops the module's background services when enabled/disabled.</summary>
    void SetEnabled(bool enabled);

    /// <summary>Base surface tint color for DWM backdrop and border tinting.</summary>
    Color GetBaseColor(AppTheme theme);

    /// <summary>Creates the palette ResourceDictionary for the given theme.</summary>
    ResourceDictionary CreatePaletteDictionary(AppTheme theme);

    /// <summary>Creates the WPF view hosted inside WidgetWindow.</summary>
    UIElement CreateView();

    /// <summary>Called when the module becomes the active visible tab.</summary>
    void OnActivated(UIElement view);

    /// <summary>Called when another module becomes active or this module is hidden.</summary>
    void OnDeactivated(UIElement view);

    /// <summary>Called right before the view is removed/unloaded (stop timers and animations).</summary>
    void OnViewDetaching(UIElement view);

    /// <summary>Called whenever the host widget window visibility changes.</summary>
    void OnWidgetVisibilityChanged(bool isWidgetVisible, bool isModuleActive);

    /// <summary>Called when app theme or language changes.</summary>
    void OnThemeOrLanguageChanged(UIElement? view);

    /// <summary>Returns header title text, or null to hide the header title for this module.</summary>
    string? GetHeaderTitle();

    /// <summary>Optional pixel-art sprite sheet animation displayed in the widget header bar.</summary>
    ModuleHeaderAnimation? GetHeaderAnimation() => null;

    /// <summary>Returns true if a modal/popup inside the module should prevent dock hover-peek auto-hide.</summary>
    bool IsBlockingAutoHide(UIElement? view);

    /// <summary>Handles keyboard shortcuts when this module is active. Return true if handled.</summary>
    bool HandleKeyDown(UIElement? view, KeyEventArgs e);

    /// <summary>Optional header icon buttons shown when this module is active.</summary>
    IReadOnlyList<ModuleHeaderAction> GetHeaderActions();

    /// <summary>Optional context menu items provided by this module.</summary>
    IReadOnlyList<ModuleMenuAction> GetContextMenuActions();

    /// <summary>Optional module-specific settings UI rendered inside SettingsWindow.</summary>
    UIElement? CreateSettingsSection();
}
