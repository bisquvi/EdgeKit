using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using EdgeKit.Core;
using edgeNotes.Data;
using edgeNotes.Models;
using edgeNotes.Services;

namespace edgeNotes.Views;

public partial class SettingsWindow : Window
{
    private readonly CoreDatabaseService _db;
    private readonly AppSettings _settings;
    private readonly PluginManager _pluginManager;
    private readonly Action<AppSettings> _onSettingsChanged;
    private readonly Action<string, bool> _onModuleInstalledOrRemoved;
    private readonly Func<string, string, string, bool, bool, IEdgeModule?> _onModuleUpdated;
    private readonly Action _onExitRequested;
    private readonly DispatcherTimer _opacitySaveTimer;

    private ModuleCatalog? _catalog;
    private bool _isLoading = true;
    private bool _isBulkUpdating;
    private bool _hasPendingOpacitySave;

    public SettingsWindow(
        CoreDatabaseService db,
        AppSettings settings,
        PluginManager pluginManager,
        Action<AppSettings> onSettingsChanged,
        Action<string, bool> onModuleInstalledOrRemoved,
        Func<string, string, string, bool, bool, IEdgeModule?> onModuleUpdated,
        Action onExitRequested)
    {
        InitializeComponent();
        _db = db;
        _settings = settings;
        _pluginManager = pluginManager;
        _onSettingsChanged = onSettingsChanged;
        _onModuleInstalledOrRemoved = onModuleInstalledOrRemoved;
        _onModuleUpdated = onModuleUpdated;
        _onExitRequested = onExitRequested;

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

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoading = true;

        LanguageComboBox.SelectedIndex = _settings.Language == AppLanguage.English ? 1 : 0;
        ThemeComboBox.SelectedIndex = _settings.Theme == AppTheme.Dark ? 0 : 1;
        UseUnifiedThemeCheckBox.IsChecked = _settings.UseUnifiedModuleTheme;
        UnifiedThemePanel.Visibility = _settings.UseUnifiedModuleTheme ? Visibility.Visible : Visibility.Collapsed;
        BackdropComboBox.SelectedIndex = _settings.Backdrop switch
        {
            BackdropEffect.Acrylic => 0,
            BackdropEffect.Mica => 1,
            _ => 2
        };

        OpacitySlider.Value = _settings.Opacity;
        UpdateOpacityText(_settings.Opacity);
        LockPositionCheckBox.IsChecked = _settings.IsLocked;

        var regEnabled = StartupService.IsEnabled();
        _settings.StartWithWindows = regEnabled;
        StartWithWindowsCheckBox.IsChecked = regEnabled;

        RebuildUnifiedThemeCombo();
        RebuildInstalledModulesUI();

        _isLoading = false;

        await LoadCatalogAsync();
    }

    private void RebuildUnifiedThemeCombo()
    {
        UnifiedThemeComboBox.Items.Clear();
        var selectedIdx = 0;
        var idx = 0;

        foreach (var mod in _pluginManager.Modules)
        {
            UnifiedThemeComboBox.Items.Add(new ComboBoxItem
            {
                Content = mod.GetLocalizedName(),
                Tag = mod.Id
            });

            if (string.Equals(mod.Id, _settings.UnifiedThemeModuleId, StringComparison.OrdinalIgnoreCase))
            {
                selectedIdx = idx;
            }
            idx++;
        }

        if (UnifiedThemeComboBox.Items.Count > 0)
        {
            UnifiedThemeComboBox.SelectedIndex = selectedIdx;
        }
    }

    private void RebuildInstalledModulesUI()
    {
        InstalledModulesPanel.Children.Clear();
        var modules = _pluginManager.Modules;

        var outdatedModules = GetOutdatedModules();
        var hasAppUpdate = HasHostAppUpdate();
        var totalUpdates = outdatedModules.Count + (hasAppUpdate ? 1 : 0);

        if (totalUpdates > 0 && !_isBulkUpdating)
        {
            UpdateAllModulesButton.Content = Loc.Format("Str_ModulesUpdateAll", totalUpdates);
            UpdateAllModulesButton.Visibility = Visibility.Visible;
            UpdateAllModulesButton.IsEnabled = true;
        }
        else if (!_isBulkUpdating)
        {
            UpdateAllModulesButton.Visibility = Visibility.Collapsed;
        }

        var secondaryStyle = TryFindResource("SecondaryButtonStyle") as Style;
        var accentStyle = TryFindResource("AccentButtonStyle") as Style;

        if (hasAppUpdate && _catalog != null)
        {
            var appRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            appRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            appRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var appLabel = new TextBlock
            {
                Text = Loc.Format("Str_AppUpdateAvailable", _catalog.AppVersion),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 8, 0),
                Foreground = TryFindResource("AccentBrush") as Brush ?? Brushes.Orange
            };
            Grid.SetColumn(appLabel, 0);
            appRow.Children.Add(appLabel);

            var appUpdateBtn = new Button
            {
                Content = Loc.Get("Str_AppUpdateButton", "Uygulamayı Güncelle"),
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (accentStyle != null) appUpdateBtn.Style = accentStyle;
            appUpdateBtn.Click += async (_, _) => await UpdateHostAppAsync(appUpdateBtn);

            Grid.SetColumn(appUpdateBtn, 1);
            appRow.Children.Add(appUpdateBtn);
            InstalledModulesPanel.Children.Add(appRow);
        }

        if (modules.Count == 0)
        {
            InstalledModulesPanel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Str_ModulesNoneInstalled", "Henüz yüklü modül yok."),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray
            });
            return;
        }

        foreach (var mod in modules)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                Content = $"{mod.DisplayName}  (v{mod.Version})",
                IsChecked = _settings.IsModuleEnabled(mod.Id),
                VerticalAlignment = VerticalAlignment.Center
            };
            cb.SetResourceReference(ForegroundProperty, "PrimaryTextBrush");

            var modId = mod.Id;
            cb.Checked += (_, _) =>
            {
                if (_isLoading) return;
                _settings.SetModuleEnabled(modId, true);
                ApplyAndSave();
            };
            cb.Unchecked += (_, _) =>
            {
                if (_isLoading) return;
                _settings.SetModuleEnabled(modId, false);
                ApplyAndSave();
            };

            Grid.SetColumn(cb, 0);
            row.Children.Add(cb);

            var actionsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var uninstallBtn = new Button
            {
                Content = Loc.Get("Str_ModulesUninstall", "Kaldır"),
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (secondaryStyle != null) uninstallBtn.Style = secondaryStyle;

            // Check if a newer version exists in the remote catalog
            var catalogMatch = _catalog?.Modules.FirstOrDefault(c =>
                string.Equals(c.Id, mod.Id, StringComparison.OrdinalIgnoreCase));
            if (catalogMatch != null && IsNewerVersion(catalogMatch.Version, mod.Version))
            {
                var updateBtn = new Button
                {
                    Content = Loc.Format("Str_ModulesUpdate", catalogMatch.Version),
                    Padding = new Thickness(9, 3, 9, 3),
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (accentStyle != null) updateBtn.Style = accentStyle;

                var capturedCatalogEntry = catalogMatch;
                updateBtn.Click += async (_, _) =>
                    await UpdateInstalledModuleAsync(modId, capturedCatalogEntry, updateBtn, uninstallBtn);

                actionsPanel.Children.Add(updateBtn);
            }

            var modDisplay = mod.DisplayName;
            uninstallBtn.Click += (_, _) =>
            {
                var confirm = MessageBox.Show(
                    this,
                    Loc.Format("Str_ModulesUninstallConfirm", modDisplay),
                    "edgeKit",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (confirm != MessageBoxResult.Yes) return;

                _onModuleInstalledOrRemoved(modId, false);
                _isLoading = true;
                RebuildUnifiedThemeCombo();
                RebuildInstalledModulesUI();
                RebuildAvailableModulesUI();
                _isLoading = false;
            };

            actionsPanel.Children.Add(uninstallBtn);
            Grid.SetColumn(actionsPanel, 1);
            row.Children.Add(actionsPanel);
            InstalledModulesPanel.Children.Add(row);

            // Render optional module-specific settings (e.g. Pomodoro notification sound)
            try
            {
                var extra = mod.CreateSettingsSection();
                if (extra != null)
                {
                    var wrapper = new Border
                    {
                        Margin = new Thickness(20, -2, 0, 8),
                        Child = extra
                    };
                    InstalledModulesPanel.Children.Add(wrapper);
                }
            }
            catch
            {
                // Ignore module custom settings failure
            }
        }
    }

    private async Task LoadCatalogAsync()
    {
        RefreshCatalogButton.IsEnabled = false;
        AvailableModulesPanel.Children.Clear();
        AvailableModulesPanel.Children.Add(new TextBlock
        {
            Text = Loc.Get("Str_ModulesLoadingCatalog", "Modül kataloğu yükleniyor..."),
            FontSize = 12,
            Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray
        });

        try
        {
            _catalog = await ModulePackageManager.FetchCatalogAsync();
        }
        catch
        {
            _catalog = ModulePackageManager.CreateFallbackCatalog();
        }
        finally
        {
            RefreshCatalogButton.IsEnabled = true;
        }

        var prevLoading = _isLoading;
        _isLoading = true;
        RebuildInstalledModulesUI();
        RebuildAvailableModulesUI();
        _isLoading = prevLoading;
    }

    private List<(IEdgeModule Module, ModuleCatalogEntry Entry)> GetOutdatedModules()
    {
        var list = new List<(IEdgeModule, ModuleCatalogEntry)>();
        if (_catalog == null) return list;

        foreach (var mod in _pluginManager.Modules)
        {
            var match = _catalog.Modules.FirstOrDefault(c =>
                string.Equals(c.Id, mod.Id, StringComparison.OrdinalIgnoreCase));
            if (match != null && IsNewerVersion(match.Version, mod.Version))
            {
                list.Add((mod, match));
            }
        }

        return list;
    }

    private static string GetCurrentAppVersion()
    {
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        return ver != null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "2.0.0";
    }

    private bool HasHostAppUpdate()
    {
        if (_catalog == null || string.IsNullOrWhiteSpace(_catalog.AppVersion)) return false;
        var isStandalone = File.Exists(Path.Combine(AppContext.BaseDirectory, "coreclr.dll"));
        var pkgUrl = isStandalone
            ? _catalog.AppPackages.StandaloneUrl
            : _catalog.AppPackages.FrameworkDependentUrl;
        if (string.IsNullOrWhiteSpace(pkgUrl)) return false;

        return IsNewerVersion(_catalog.AppVersion, GetCurrentAppVersion());
    }

    private async void UpdateAllModules_Click(object sender, RoutedEventArgs e)
    {
        if (_isBulkUpdating || _catalog == null) return;

        var outdated = GetOutdatedModules();
        var hasAppUpdate = HasHostAppUpdate();
        var total = outdated.Count + (hasAppUpdate ? 1 : 0);
        if (total == 0) return;

        _isBulkUpdating = true;
        UpdateAllModulesButton.IsEnabled = false;
        RefreshCatalogButton.IsEnabled = false;

        var completed = 0;
        var errors = new List<string>();

        try
        {
            foreach (var (mod, entry) in outdated)
            {
                completed++;
                UpdateAllModulesButton.Content = Loc.Format("Str_ModulesUpdatingProgress", completed, total);

                var wasEnabled = _settings.IsModuleEnabled(mod.Id);
                var wasActive = string.Equals(_settings.ActiveModuleId, mod.Id, StringComparison.OrdinalIgnoreCase);

                try
                {
                    var targetDir = await ModulePackageManager.DownloadAndInstallModuleAsync(entry);
                    var reloaded = _onModuleUpdated(mod.Id, targetDir, entry.EntryAssembly, wasEnabled, wasActive);
                    if (reloaded == null)
                    {
                        errors.Add($"{mod.DisplayName}: assembly could not be loaded.");
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"{mod.DisplayName}: {ex.Message}");
                }
            }

            if (hasAppUpdate && errors.Count == 0)
            {
                completed++;
                UpdateAllModulesButton.Content = Loc.Format("Str_ModulesUpdatingProgress", completed, total);
                await UpdateHostAppAsync(UpdateAllModulesButton);
                return;
            }
        }
        finally
        {
            _isBulkUpdating = false;
            RefreshCatalogButton.IsEnabled = true;

            _isLoading = true;
            RebuildUnifiedThemeCombo();
            RebuildInstalledModulesUI();
            RebuildAvailableModulesUI();
            _isLoading = false;
        }

        if (errors.Count > 0)
        {
            MessageBox.Show(
                this,
                Loc.Format("Str_ModulesUpdateError", string.Join("\n", errors)),
                "edgeKit",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async Task UpdateHostAppAsync(Button triggerButton)
    {
        if (_catalog == null) return;

        var isStandalone = File.Exists(Path.Combine(AppContext.BaseDirectory, "coreclr.dll"));
        var pkgUrl = isStandalone
            ? _catalog.AppPackages.StandaloneUrl
            : _catalog.AppPackages.FrameworkDependentUrl;
        if (string.IsNullOrWhiteSpace(pkgUrl)) return;

        triggerButton.IsEnabled = false;
        triggerButton.Content = Loc.Get("Str_AppUpdating", "Uygulama güncelleniyor...");

        try
        {
            var stagingDir = Path.Combine(EdgeKitPaths.DataDirectory, "_app_update_staging");
            await ModulePackageManager.DownloadAndExtractZipAsync(pkgUrl, stagingDir);

            var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var exePath = Path.Combine(appDir, "edgeKit.exe");
            var pid = Environment.ProcessId;
            var scriptPath = Path.Combine(Path.GetTempPath(), $"edgekit_selfupdate_{pid}.cmd");

            var script = $"""
                @echo off
                chcp 65001 >nul
                setlocal
                :waitloop
                tasklist /FI "PID eq {pid}" 2>nul | find /I "{pid}" >nul
                if not errorlevel 1 (
                    timeout /t 1 /nobreak >nul
                    goto waitloop
                )
                xcopy "{stagingDir}\*" "{appDir}\" /E /Y /Q >nul
                rmdir /S /Q "{stagingDir}" >nul 2>&1
                start "" "{exePath}"
                del "%~f0" >nul 2>&1
                """;

            await File.WriteAllTextAsync(scriptPath, script, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{scriptPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });

            _onExitRequested();
        }
        catch (Exception ex)
        {
            triggerButton.IsEnabled = true;
            triggerButton.Content = Loc.Get("Str_AppUpdateButton", "Uygulamayı Güncelle");
            MessageBox.Show(
                this,
                Loc.Format("Str_AppUpdateError", ex.Message),
                "edgeKit",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static bool IsNewerVersion(string? catalogVersion, string? installedVersion)
    {
        if (!TryParseCleanVersion(catalogVersion, out var catVer)) return false;
        if (!TryParseCleanVersion(installedVersion, out var instVer)) return true;
        return catVer > instVer;
    }

    private static bool TryParseCleanVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var cleaned = raw.Trim().TrimStart('v', 'V');
        var dashIdx = cleaned.IndexOf('-');
        if (dashIdx > 0) cleaned = cleaned[..dashIdx];

        if (!Version.TryParse(cleaned, out var parsed) || parsed == null) return false;
        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build),
            Math.Max(0, parsed.Revision));
        return true;
    }

    private async Task UpdateInstalledModuleAsync(
        string moduleId,
        ModuleCatalogEntry entry,
        Button updateBtn,
        Button uninstallBtn)
    {
        updateBtn.IsEnabled = false;
        uninstallBtn.IsEnabled = false;
        updateBtn.Content = Loc.Get("Str_ModulesUpdating", "Güncelleniyor...");

        var wasEnabled = _settings.IsModuleEnabled(moduleId);
        var wasActive = string.Equals(_settings.ActiveModuleId, moduleId, StringComparison.OrdinalIgnoreCase);

        try
        {
            // Download and extract new files BEFORE unloading the running module so network errors leave the module untouched
            var targetDir = await ModulePackageManager.DownloadAndInstallModuleAsync(entry);
            var reloaded = _onModuleUpdated(moduleId, targetDir, entry.EntryAssembly, wasEnabled, wasActive);
            if (reloaded == null)
            {
                throw new InvalidOperationException("Updated module assembly could not be loaded.");
            }

            _isLoading = true;
            RebuildUnifiedThemeCombo();
            RebuildInstalledModulesUI();
            RebuildAvailableModulesUI();
            _isLoading = false;
        }
        catch (Exception ex)
        {
            updateBtn.IsEnabled = true;
            uninstallBtn.IsEnabled = true;
            updateBtn.Content = Loc.Format("Str_ModulesUpdate", entry.Version);
            MessageBox.Show(
                this,
                Loc.Format("Str_ModulesUpdateError", ex.Message),
                "edgeKit",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void RebuildAvailableModulesUI()
    {
        AvailableModulesPanel.Children.Clear();
        if (_catalog == null)
        {
            AvailableModulesPanel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Str_ModulesCatalogError", "Katalog alınamadı."),
                FontSize = 12,
                Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray
            });
            return;
        }

        var notInstalled = _catalog.Modules
            .Where(m => !_pluginManager.IsInstalled(m.Id))
            .ToList();

        if (notInstalled.Count == 0)
        {
            AvailableModulesPanel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Str_ModulesAllInstalled", "Katalogdaki tüm modüller yüklü."),
                FontSize = 12,
                Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray
            });
            return;
        }

        var accentStyle = TryFindResource("AccentButtonStyle") as Style;

        foreach (var entry in notInstalled)
        {
            var card = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            var titleStack = new StackPanel { Orientation = Orientation.Horizontal };
            titleStack.Children.Add(new TextBlock
            {
                Text = entry.IconGlyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                Foreground = TryFindResource("AccentBrush") as Brush ?? Brushes.Orange
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = $"{entry.Name}  v{entry.Version}",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = TryFindResource("PrimaryTextBrush") as Brush ?? Brushes.Black
            });

            info.Children.Add(titleStack);
            info.Children.Add(new TextBlock
            {
                Text = entry.GetDescription(_settings.Language),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
                Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray
            });

            Grid.SetColumn(info, 0);
            card.Children.Add(info);

            var downloadBtn = new Button
            {
                Content = Loc.Get("Str_ModulesDownload", "İndir"),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (accentStyle != null) downloadBtn.Style = accentStyle;

            var capturedEntry = entry;
            downloadBtn.Click += async (_, _) => await DownloadAndInstallModuleAsync(capturedEntry, downloadBtn);

            Grid.SetColumn(downloadBtn, 1);
            card.Children.Add(downloadBtn);

            AvailableModulesPanel.Children.Add(card);
        }
    }

    private async Task DownloadAndInstallModuleAsync(ModuleCatalogEntry entry, Button triggerBtn)
    {
        triggerBtn.IsEnabled = false;
        triggerBtn.Content = Loc.Get("Str_ModulesDownloading", "İndiriliyor...");

        try
        {
            var targetDir = await ModulePackageManager.DownloadAndInstallModuleAsync(entry);
            var loaded = _pluginManager.LoadModuleFromDirectory(targetDir, entry.EntryAssembly);
            if (loaded != null)
            {
                _onModuleInstalledOrRemoved(loaded.Id, true);
                _isLoading = true;
                RebuildUnifiedThemeCombo();
                RebuildInstalledModulesUI();
                RebuildAvailableModulesUI();
                _isLoading = false;
            }
            else
            {
                throw new InvalidOperationException("Module assembly could not be loaded.");
            }
        }
        catch (Exception ex)
        {
            triggerBtn.IsEnabled = true;
            triggerBtn.Content = Loc.Get("Str_ModulesDownload", "İndir");
            MessageBox.Show(
                this,
                Loc.Format("Str_ModulesDownloadError", ex.Message),
                "edgeKit",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async void RefreshCatalog_Click(object sender, RoutedEventArgs e)
    {
        await LoadCatalogAsync();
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

        var langChanged = false;
        if (LanguageComboBox.SelectedItem is ComboBoxItem langItem &&
            Enum.TryParse<AppLanguage>(langItem.Tag?.ToString(), out var language))
        {
            langChanged = _settings.Language != language;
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

        _settings.UseUnifiedModuleTheme = UseUnifiedThemeCheckBox.IsChecked == true;
        if (UnifiedThemeComboBox.SelectedItem is ComboBoxItem paletteItem &&
            paletteItem.Tag is string paletteModId &&
            !string.IsNullOrWhiteSpace(paletteModId))
        {
            _settings.UnifiedThemeModuleId = paletteModId;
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

        if (langChanged)
        {
            _isLoading = true;
            RebuildUnifiedThemeCombo();
            RebuildInstalledModulesUI();
            RebuildAvailableModulesUI();
            _isLoading = false;
        }
    }

    private void SettingsControl_Changed(object sender, RoutedEventArgs e) => ApplyAndSave();

    private void UnifiedThemeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (UnifiedThemePanel != null)
        {
            UnifiedThemePanel.Visibility = UseUnifiedThemeCheckBox.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        ApplyAndSave();
    }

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
                Loc.Get("Str_AppTitle", "edgeKit"),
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

    private void ExitApp_Click(object sender, RoutedEventArgs e) => _onExitRequested();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
