using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using edgeNotes.Data;
using edgeNotes.Models;
using edgeNotes.Services;

namespace edgeNotes.Views;

public partial class SettingsWindow : Window
{
    private readonly DatabaseService _db;
    private readonly AppSettings _settings;
    private readonly Action<AppSettings> _onSettingsChanged;
    private readonly Action _onExitRequested;
    private readonly DispatcherTimer _opacitySaveTimer;
    private bool _isLoading = true;
    private bool _hasPendingOpacitySave;

    public SettingsWindow(
        DatabaseService db,
        AppSettings settings,
        Action<AppSettings> onSettingsChanged,
        Action onExitRequested)
    {
        InitializeComponent();
        _db = db;
        _settings = settings;
        _onSettingsChanged = onSettingsChanged;
        _onExitRequested = onExitRequested;

        // Debounce SQLite writes while dragging OpacitySlider so dragging stays fluid
        _opacitySaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _opacitySaveTimer.Tick += (_, _) =>
        {
            _opacitySaveTimer.Stop();
            if (_hasPendingOpacitySave)
            {
                _hasPendingOpacitySave = false;
                _db.SaveSettings(_settings);
            }
        };

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoading = true;

        LanguageComboBox.SelectedIndex = _settings.Language == AppLanguage.English ? 1 : 0;
        ThemeComboBox.SelectedIndex = _settings.Theme == AppTheme.Dark ? 0 : 1;
        BackdropComboBox.SelectedIndex = _settings.Backdrop switch
        {
            BackdropEffect.Acrylic => 0,
            BackdropEffect.Mica => 1,
            _ => 2
        };

        OpacitySlider.Value = _settings.Opacity;
        UpdateOpacityText(_settings.Opacity);
        LockPositionCheckBox.IsChecked = _settings.IsLocked;

        // Reflect actual registry status
        var regEnabled = StartupService.IsEnabled();
        _settings.StartWithWindows = regEnabled;
        StartWithWindowsCheckBox.IsChecked = regEnabled;

        _isLoading = false;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _opacitySaveTimer.Stop();
        if (_hasPendingOpacitySave)
        {
            _hasPendingOpacitySave = false;
            _db.SaveSettings(_settings);
        }
    }

    private void UpdateOpacityText(double opacity)
    {
        if (OpacityValueText != null)
        {
            OpacityValueText.Text = Loc.Format("Str_PercentFormat", Math.Round(opacity * 100));
        }
    }

    private void ApplyAndSave(bool deferDatabaseWrite = false)
    {
        if (_isLoading) return;

        if (LanguageComboBox.SelectedItem is ComboBoxItem langItem &&
            Enum.TryParse<AppLanguage>(langItem.Tag?.ToString(), out var language))
        {
            _settings.Language = language;
        }

        if (ThemeComboBox.SelectedItem is ComboBoxItem themeItem &&
            Enum.TryParse<AppTheme>(themeItem.Tag?.ToString(), out var theme))
        {
            _settings.Theme = theme;
        }

        if (BackdropComboBox.SelectedItem is ComboBoxItem backdropItem &&
            Enum.TryParse<BackdropEffect>(backdropItem.Tag?.ToString(), out var backdrop))
        {
            _settings.Backdrop = backdrop;
        }

        _settings.Opacity = Math.Round(OpacitySlider.Value, 2);
        _settings.IsLocked = LockPositionCheckBox.IsChecked == true;

        if (deferDatabaseWrite)
        {
            _hasPendingOpacitySave = true;
            _opacitySaveTimer.Stop();
            _opacitySaveTimer.Start();
        }
        else
        {
            _hasPendingOpacitySave = false;
            _opacitySaveTimer.Stop();
            _db.SaveSettings(_settings);
        }

        _onSettingsChanged(_settings);
        UpdateOpacityText(_settings.Opacity);
    }

    private void SettingsControl_Changed(object sender, RoutedEventArgs e) => ApplyAndSave();

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateOpacityText(e.NewValue);
        ApplyAndSave(deferDatabaseWrite: true);
    }

    private void StartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        var enable = StartWithWindowsCheckBox.IsChecked == true;
        var success = StartupService.SetEnabled(enable);

        if (!success)
        {
            _isLoading = true;
            var actual = StartupService.IsEnabled();
            StartWithWindowsCheckBox.IsChecked = actual;
            _settings.StartWithWindows = actual;
            _isLoading = false;

            MessageBox.Show(
                this,
                Loc.Get("Str_StartupError"),
                Loc.Get("Str_AppTitle", "edgeNotes"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        _settings.StartWithWindows = enable;
        _db.SaveSettings(_settings);
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        var helpWindow = new HelpWindow { Owner = this };
        helpWindow.ShowDialog();
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _db.DatabaseDirectory,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch error
        }
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        _onExitRequested();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
