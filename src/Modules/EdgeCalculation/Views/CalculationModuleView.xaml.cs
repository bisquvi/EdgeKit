using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EdgeKit.Core;
using EdgeKit.Module.Calculation.Services;

namespace EdgeKit.Module.Calculation.Views;

public partial class CalculationModuleView : UserControl
{
    private readonly CurrencyRateService _currencyService;

    private bool _isConverterTab;
    private bool _isScientificMode;
    private bool _useDegrees = true;
    private bool _justEvaluated;
    private bool _isInitializingConverter = true;

    private string _currentExpression = string.Empty;
    private UnitCategory _activeCategory = UnitCategory.Currency;
    private IReadOnlyList<UnitItem> _currentUnits = [];

    public CalculationModuleView(CurrencyRateService currencyService)
    {
        InitializeComponent();
        _currencyService = currencyService;

        Loaded += (_, _) =>
        {
            RefreshLocalization();
            UpdateTabVisuals();
        };

        PopulateCategories();
    }

    private bool IsEn => Loc.CurrentLanguage == AppLanguage.English;

    public void RefreshLocalization()
    {
        CalcTabLabel.Text = Loc.Get("Str_CalcTabCalculator", IsEn ? "Calculator" : "Hesap Makinesi");
        ConverterTabLabel.Text = Loc.Get("Str_CalcTabConverter", IsEn ? "Converter" : "Birim Çevirici");
        ModeToggleButton.Content = _isScientificMode
            ? Loc.Get("Str_CalcModeStandard", IsEn ? "Standard" : "Normal")
            : Loc.Get("Str_CalcModeScientific", IsEn ? "Scientific" : "Bilimsel");
        CopyCalcButton.ToolTip = Loc.Get("Str_CalcCopy", IsEn ? "Copy" : "Kopyala");
        CopyConvButton.ToolTip = Loc.Get("Str_CalcCopy", IsEn ? "Copy" : "Kopyala");
        RefreshRatesButton.ToolTip = Loc.Get("Str_CalcRefreshRates", IsEn ? "Refresh rates" : "Kurları güncelle");
        SwapUnitsButton.ToolTip = Loc.Get("Str_CalcSwapUnits", IsEn ? "Swap units" : "Birimleri değiştir");
        FromLabel.Text = Loc.Get("Str_CalcFrom", IsEn ? "From" : "Kaynak");
        ToLabel.Text = Loc.Get("Str_CalcTo", IsEn ? "Result" : "Sonuç");

        UpdateTabVisuals();
        RebuildCategoryLabelsPreservingSelection();
    }

    private void UpdateTabVisuals()
    {
        var accentBg = TryFindResource("AccentBrush") as Brush ?? Brushes.IndianRed;
        var accentFg = TryFindResource("AccentTextBrush") as Brush ?? Brushes.Black;
        var mutedFg = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray;

        CalcTabBorder.Background = !_isConverterTab ? accentBg : Brushes.Transparent;
        CalcTabLabel.Foreground = !_isConverterTab ? accentFg : mutedFg;
        CalcTabLabel.FontWeight = !_isConverterTab ? FontWeights.SemiBold : FontWeights.Medium;

        ConverterTabBorder.Background = _isConverterTab ? accentBg : Brushes.Transparent;
        ConverterTabLabel.Foreground = _isConverterTab ? accentFg : mutedFg;
        ConverterTabLabel.FontWeight = _isConverterTab ? FontWeights.SemiBold : FontWeights.Medium;

        CalculatorPanel.Visibility = !_isConverterTab ? Visibility.Visible : Visibility.Collapsed;
        ConverterPanel.Visibility = _isConverterTab ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CalcTab_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _isConverterTab = false;
        UpdateTabVisuals();
        await Task.CompletedTask;
    }

    private async void ConverterTab_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _isConverterTab = true;
        UpdateTabVisuals();

        if (_activeCategory == UnitCategory.Currency)
        {
            await EnsureCurrencyRatesLoadedAsync(force: false);
        }
        UpdateConversion();
    }

    #region Calculator Logic

    private void ModeToggle_Click(object sender, RoutedEventArgs e)
    {
        _isScientificMode = !_isScientificMode;
        ScientificKeypad.Visibility = _isScientificMode ? Visibility.Visible : Visibility.Collapsed;
        AngleModeButton.Visibility = _isScientificMode ? Visibility.Visible : Visibility.Collapsed;
        ModeToggleButton.Content = _isScientificMode
            ? Loc.Get("Str_CalcModeStandard", IsEn ? "Standard" : "Normal")
            : Loc.Get("Str_CalcModeScientific", IsEn ? "Scientific" : "Bilimsel");
    }

    private void AngleMode_Click(object sender, RoutedEventArgs e)
    {
        _useDegrees = !_useDegrees;
        AngleModeButton.Content = _useDegrees ? "DEG" : "RAD";
    }

    private void CalcInput_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string token)
        {
            AppendToken(token);
        }
    }

    private void AppendToken(string token)
    {
        var isOperator = token is "+" or "-" or "×" or "÷" or "%" or "^" or "^2" or "!";

        if (_justEvaluated)
        {
            if (isOperator)
            {
                _currentExpression = DisplayText.Text == "Hata" || DisplayText.Text == "Error"
                    ? "0"
                    : DisplayText.Text;
            }
            else
            {
                _currentExpression = string.Empty;
                ExpressionText.Text = string.Empty;
            }
            _justEvaluated = false;
        }

        _currentExpression += token;
        DisplayText.Text = string.IsNullOrEmpty(_currentExpression) ? "0" : _currentExpression;
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _currentExpression = string.Empty;
        _justEvaluated = false;
        ExpressionText.Text = string.Empty;
        DisplayText.Text = "0";
    }

    private void Backspace_Click(object sender, RoutedEventArgs e)
    {
        if (_justEvaluated)
        {
            Clear_Click(sender, e);
            return;
        }

        if (_currentExpression.Length > 0)
        {
            _currentExpression = _currentExpression[..^1];
            DisplayText.Text = string.IsNullOrEmpty(_currentExpression) ? "0" : _currentExpression;
        }
    }

    private void Negate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentExpression))
        {
            if (DisplayText.Text is not ("0" or "Hata" or "Error"))
            {
                _currentExpression = DisplayText.Text;
            }
            else return;
        }

        _currentExpression = _currentExpression.StartsWith('-')
            ? _currentExpression[1..]
            : "-" + _currentExpression;
        _justEvaluated = false;
        DisplayText.Text = _currentExpression;
    }

    private void Reciprocal_Click(object sender, RoutedEventArgs e)
    {
        var expr = string.IsNullOrEmpty(_currentExpression) ? DisplayText.Text : _currentExpression;
        if (string.IsNullOrWhiteSpace(expr) || expr is "0" or "Hata" or "Error") return;

        _currentExpression = $"1/({expr})";
        EvaluateCurrent();
    }

    private void Equals_Click(object sender, RoutedEventArgs e) => EvaluateCurrent();

    private void EvaluateCurrent()
    {
        if (string.IsNullOrWhiteSpace(_currentExpression)) return;

        try
        {
            var result = MathExpressionEvaluator.Evaluate(_currentExpression, _useDegrees);
            var formatted = MathExpressionEvaluator.FormatNumber(result);
            ExpressionText.Text = $"{_currentExpression} =";
            DisplayText.Text = formatted;
            _currentExpression = formatted;
            _justEvaluated = true;
        }
        catch
        {
            ExpressionText.Text = _currentExpression;
            DisplayText.Text = IsEn ? "Error" : "Hata";
            _currentExpression = string.Empty;
            _justEvaluated = true;
        }
    }

    private void CopyCalcResult_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(DisplayText.Text))
                Clipboard.SetText(DisplayText.Text);
        }
        catch { }
    }

    public bool HandleCalculatorKey(KeyEventArgs e)
    {
        if (_isConverterTab) return false;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C)
        {
            CopyCalcResult_Click(this, new RoutedEventArgs());
            return true;
        }

        if (e.Key == Key.Escape)
        {
            Clear_Click(this, new RoutedEventArgs());
            return true;
        }

        if (e.Key == Key.Back)
        {
            Backspace_Click(this, new RoutedEventArgs());
            return true;
        }

        if (e.Key == Key.Enter || e.Key == Key.Return)
        {
            EvaluateCurrent();
            return true;
        }

        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        string? token = e.Key switch
        {
            Key.D0 when !shift => "0",
            Key.D1 when !shift => "1",
            Key.D2 when !shift => "2",
            Key.D3 when !shift => "3",
            Key.D4 when !shift => "4",
            Key.D5 when !shift => "5",
            Key.D6 when !shift => "6",
            Key.D7 when !shift => "7",
            Key.D8 when !shift => "8",
            Key.D9 when !shift => "9",
            Key.D8 when shift => "(",
            Key.D9 when shift => ")",
            Key.NumPad0 => "0",
            Key.NumPad1 => "1",
            Key.NumPad2 => "2",
            Key.NumPad3 => "3",
            Key.NumPad4 => "4",
            Key.NumPad5 => "5",
            Key.NumPad6 => "6",
            Key.NumPad7 => "7",
            Key.NumPad8 => "8",
            Key.NumPad9 => "9",
            Key.Add => "+",
            Key.Subtract or Key.OemMinus => "-",
            Key.Multiply => "×",
            Key.Divide or Key.OemQuestion => "÷",
            Key.Decimal or Key.OemPeriod or Key.OemComma => ".",
            Key.OemPlus when shift => "+",
            Key.OemPlus => null,
            _ => null
        };

        if (e.Key == Key.OemPlus && !shift)
        {
            EvaluateCurrent();
            return true;
        }

        if (token != null)
        {
            AppendToken(token);
            return true;
        }

        return false;
    }

    #endregion

    #region Unit Converter Logic

    private void PopulateCategories()
    {
        _isInitializingConverter = true;
        CategoryComboBox.Items.Clear();

        foreach (var (cat, tr, en) in UnitConverterService.Categories)
        {
            CategoryComboBox.Items.Add(new ComboBoxItem
            {
                Content = IsEn ? en : tr,
                Tag = cat
            });
        }

        CategoryComboBox.SelectedIndex = 0;
        _activeCategory = UnitCategory.Currency;
        PopulateUnitsForCategory(_activeCategory, defaultFromIdx: 1, defaultToIdx: 0);
        _isInitializingConverter = false;
        UpdateConversion();
    }

    private void RebuildCategoryLabelsPreservingSelection()
    {
        if (CategoryComboBox.Items.Count == 0) return;
        _isInitializingConverter = true;

        var selectedCatIdx = Math.Max(0, CategoryComboBox.SelectedIndex);
        var fromIdx = Math.Max(0, FromUnitComboBox.SelectedIndex);
        var toIdx = Math.Max(0, ToUnitComboBox.SelectedIndex);

        CategoryComboBox.Items.Clear();
        foreach (var (cat, tr, en) in UnitConverterService.Categories)
        {
            CategoryComboBox.Items.Add(new ComboBoxItem
            {
                Content = IsEn ? en : tr,
                Tag = cat
            });
        }
        CategoryComboBox.SelectedIndex = Math.Min(selectedCatIdx, CategoryComboBox.Items.Count - 1);

        PopulateUnitsForCategory(_activeCategory, fromIdx, toIdx);
        _isInitializingConverter = false;
        UpdateConversion();
    }

    private void PopulateUnitsForCategory(UnitCategory category, int defaultFromIdx = 0, int defaultToIdx = 1)
    {
        _currentUnits = UnitConverterService.GetUnits(category);
        FromUnitComboBox.Items.Clear();
        ToUnitComboBox.Items.Clear();

        foreach (var unit in _currentUnits)
        {
            FromUnitComboBox.Items.Add(new ComboBoxItem { Content = unit.GetDisplayLabel(), Tag = unit });
            ToUnitComboBox.Items.Add(new ComboBoxItem { Content = unit.GetDisplayLabel(), Tag = unit });
        }

        if (_currentUnits.Count > 0)
        {
            FromUnitComboBox.SelectedIndex = Math.Clamp(defaultFromIdx, 0, _currentUnits.Count - 1);
            ToUnitComboBox.SelectedIndex = Math.Clamp(defaultToIdx, 0, _currentUnits.Count - 1);
        }

        var isCurrency = category == UnitCategory.Currency;
        RefreshRatesButton.Visibility = isCurrency ? Visibility.Visible : Visibility.Collapsed;
        RateStatusText.Visibility = isCurrency ? Visibility.Visible : Visibility.Collapsed;
        UpdateRateStatusLabel();
    }

    private async void CategoryComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingConverter) return;
        if (CategoryComboBox.SelectedItem is not ComboBoxItem item || item.Tag is not UnitCategory cat) return;

        _isInitializingConverter = true;
        _activeCategory = cat;
        // For Currency default USD -> TRY; for others default index 0 -> index 1
        var defFrom = cat == UnitCategory.Currency ? 1 : 0;
        var defTo = cat == UnitCategory.Currency ? 0 : 1;
        PopulateUnitsForCategory(cat, defFrom, defTo);
        _isInitializingConverter = false;

        if (cat == UnitCategory.Currency)
        {
            await EnsureCurrencyRatesLoadedAsync(force: false);
        }
        UpdateConversion();
    }

    private void UnitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingConverter) return;
        UpdateConversion();
    }

    private void FromValueBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializingConverter) return;
        UpdateConversion();
    }

    private void SwapUnits_Click(object sender, RoutedEventArgs e)
    {
        if (FromUnitComboBox.Items.Count < 2) return;
        _isInitializingConverter = true;
        var oldFrom = FromUnitComboBox.SelectedIndex;
        FromUnitComboBox.SelectedIndex = ToUnitComboBox.SelectedIndex;
        ToUnitComboBox.SelectedIndex = oldFrom;
        _isInitializingConverter = false;
        UpdateConversion();
    }

    private async void RefreshRates_Click(object sender, RoutedEventArgs e)
    {
        await EnsureCurrencyRatesLoadedAsync(force: true);
        UpdateConversion();
    }

    private async Task EnsureCurrencyRatesLoadedAsync(bool force)
    {
        RefreshRatesButton.IsEnabled = false;
        RateStatusText.Text = IsEn ? "Updating exchange rates..." : "Kurlar güncelleniyor...";

        await _currencyService.RefreshIfStaleAsync(force);

        RefreshRatesButton.IsEnabled = true;
        UpdateRateStatusLabel();
    }

    private void UpdateRateStatusLabel()
    {
        if (_activeCategory != UnitCategory.Currency) return;

        if (_currencyService.LastUpdatedUtc.HasValue)
        {
            var localTime = _currencyService.LastUpdatedUtc.Value.ToLocalTime();
            RateStatusText.Text = IsEn
                ? $"Live rates ({localTime:dd MMM HH:mm})"
                : $"Canlı kur ({localTime:dd MMM HH:mm})";
        }
        else
        {
            RateStatusText.Text = IsEn ? "Offline reference rates" : "Çevrimdışı referans kurlar";
        }
    }

    private void UpdateConversion()
    {
        if (FromUnitComboBox == null || ToUnitComboBox == null || ToValueText == null || FromValueBox == null)
            return;

        if (FromUnitComboBox.SelectedItem is not ComboBoxItem fromItem || fromItem.Tag is not UnitItem fromUnit ||
            ToUnitComboBox.SelectedItem is not ComboBoxItem toItem || toItem.Tag is not UnitItem toUnit)
        {
            return;
        }

        var raw = (FromValueBox.Text ?? string.Empty).Trim().Replace(',', '.');
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var inputVal))
        {
            ToValueText.Text = "-";
            UnitSummaryText.Text = string.Empty;
            return;
        }

        var converted = UnitConverterService.Convert(_activeCategory, inputVal, fromUnit, toUnit, _currencyService);
        var formatted = FormatConvertedValue(converted, _activeCategory);
        ToValueText.Text = $"{formatted} {toUnit.Symbol}";

        var unitOne = UnitConverterService.Convert(_activeCategory, 1.0, fromUnit, toUnit, _currencyService);
        UnitSummaryText.Text = $"1 {fromUnit.Symbol} = {FormatConvertedValue(unitOne, _activeCategory)} {toUnit.Symbol}";
    }

    private static string FormatConvertedValue(double value, UnitCategory category)
    {
        if (Math.Abs(value) < 1e-12) return "0";
        if (category == UnitCategory.Currency)
        {
            return Math.Abs(value) >= 100
                ? value.ToString("0.##", CultureInfo.InvariantCulture)
                : value.ToString("0.####", CultureInfo.InvariantCulture);
        }
        return MathExpressionEvaluator.FormatNumber(value);
    }

    private void CopyConvResult_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(ToValueText.Text) && ToValueText.Text != "-")
                Clipboard.SetText(ToValueText.Text);
        }
        catch { }
    }

    #endregion
}
