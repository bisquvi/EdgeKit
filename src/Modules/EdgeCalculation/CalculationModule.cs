using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using EdgeKit.Core;
using EdgeKit.Module.Calculation.Services;
using EdgeKit.Module.Calculation.Views;

namespace EdgeKit.Module.Calculation;

public sealed class CalculationModule : IEdgeModule
{
    private IEdgeKitHost? _host;
    private CurrencyRateService? _currencyService;

    public string Id => "edge-calculation";
    public string DisplayName => "edgeCalculation";
    public string Version => "2.1.3";
    public int SortOrder => 30;
    public string IconGlyph => "\uE8EF";
    public ModuleDropletStyle DropletStyle => new("#F28B82", "#101935", "\uE8EF");

    public event EventHandler? HeaderTitleChanged
    {
        add { }
        remove { }
    }

    public string GetShortName() => Loc.Get("Str_ModuleCalculationShort", "Hesap");
    public string GetLocalizedName() => Loc.Get("Str_PaletteCalculation", "edgeCalculation (Pastel Kırmızı)");

    public void Initialize(IEdgeKitHost host)
    {
        _host = host;
        _currencyService = new CurrencyRateService(host);
    }

    public void SetEnabled(bool enabled)
    {
        // Zero background timers or idle work
    }

    public Color GetBaseColor(AppTheme theme) =>
        theme == AppTheme.Dark
            ? Color.FromRgb(16, 25, 53)     // #101935 (edgeNotes dark surface)
            : Color.FromRgb(255, 249, 216); // #FFF9D8 (edgeNotes light surface)

    public ResourceDictionary CreatePaletteDictionary(AppTheme theme)
    {
        var path = theme == AppTheme.Dark
            ? "pack://application:,,,/EdgeKit.Module.Calculation;component/Themes/CalculationDarkTheme.xaml"
            : "pack://application:,,,/EdgeKit.Module.Calculation;component/Themes/CalculationLightTheme.xaml";
        return new ResourceDictionary { Source = new Uri(path, UriKind.Absolute) };
    }

    public UIElement CreateView()
    {
        if (_currencyService == null)
            throw new InvalidOperationException("CalculationModule not initialized.");
        return new CalculationModuleView(_currencyService);
    }

    public void OnActivated(UIElement view)
    {
        if (view is CalculationModuleView cv) cv.RefreshLocalization();
    }

    public void OnDeactivated(UIElement view) { }
    public void OnViewDetaching(UIElement view) { }
    public void OnWidgetVisibilityChanged(bool isWidgetVisible, bool isModuleActive) { }

    public void OnThemeOrLanguageChanged(UIElement? view)
    {
        if (view is CalculationModuleView cv) cv.RefreshLocalization();
    }

    public string? GetHeaderTitle() => null;

    public ModuleHeaderAnimation? GetHeaderAnimation() =>
        new("pack://application:,,,/EdgeKit.Module.Calculation;component/Assets/axolotl_header_sheet.png",
            FrameIntervalMs: 175,
            DisplaySize: 53);
    public bool IsBlockingAutoHide(UIElement? view) => false;

    public bool HandleKeyDown(UIElement? view, KeyEventArgs e)
    {
        return view is CalculationModuleView cv && cv.HandleCalculatorKey(e);
    }

    public IReadOnlyList<ModuleHeaderAction> GetHeaderActions() => [];
    public IReadOnlyList<ModuleMenuAction> GetContextMenuActions() => [];
    public UIElement? CreateSettingsSection() => null;

    public void Dispose()
    {
        _currencyService = null;
        _host = null;
    }
}
