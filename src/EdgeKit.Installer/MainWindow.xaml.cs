using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EdgeKit.Core;
using Microsoft.Win32;

namespace EdgeKit.Installer;

public partial class MainWindow : Window
{
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "edgeKit";

#if INSTALLER_STANDALONE
    private const bool IsStandaloneInstaller = true;
#else
    private const bool IsStandaloneInstaller = false;
#endif

    private sealed class SelectableModuleRow
    {
        public required ModuleCatalogEntry Entry { get; init; }
        public required CheckBox CheckBox { get; init; }
        public required TextBlock DescriptionBlock { get; init; }
    }

    private readonly List<SelectableModuleRow> _rows = [];
    private ModuleCatalog _catalog = ModulePackageManager.CreateFallbackCatalog();
    private AppLanguage _language = AppLanguage.Turkish;
    private bool _isInstalling;
    private bool _isCompleted;

    public MainWindow()
    {
        InitializeComponent();
        InstallPathText.Text = EdgeKitPaths.DataDirectory;
        FlavorBadgeText.Text = IsStandaloneInstaller ? "v2.0 • Standalone" : "v2.0 • .NET 8";
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyLocalizedLabels();
        InstallButton.IsEnabled = false;

        ModulesListPanel.Children.Clear();
        ModulesListPanel.Children.Add(new TextBlock
        {
            Text = IsEn ? "Loading module catalog..." : "Modül kataloğu yükleniyor...",
            Foreground = (Brush)FindResource("TextSecondary"),
            FontSize = 12.5
        });

        try
        {
            _catalog = await ModulePackageManager.FetchCatalogAsync();
        }
        catch
        {
            _catalog = ModulePackageManager.CreateFallbackCatalog();
        }

        BuildModuleCards();
        UpdateSelectionState();
    }

    private bool IsEn => _language == AppLanguage.English;

    private void ApplyLocalizedLabels()
    {
        Title = IsEn ? "EdgeKit Setup" : "EdgeKit Kurulum";
        LangToggleButton.Content = IsEn ? "TR" : "EN";
        SubtitleText.Text = IsEn
            ? "Choose the modules you want to install. You can always add or remove modules later from Settings."
            : "Kurmak istediğiniz modülleri seçin. Daha sonra Ayarlar'dan ekleyip kaldırabilirsiniz.";
        ModulesSectionLabel.Text = IsEn
            ? "Available Modules (at least 1 required)"
            : "Modüller (en az 1 modül seçilmelidir)";
        NoSelectionWarningText.Text = IsEn
            ? "Please select at least 1 module to continue."
            : "Devam etmek için en az 1 modül seçmelisiniz.";
        DesktopShortcutCheckBox.Content = IsEn ? "Create Desktop shortcut" : "Masaüstü kısayolu oluştur";
        StartWithWindowsCheckBox.Content = IsEn ? "Start with Windows" : "Windows ile otomatik başlat";
        CancelButton.Content = IsEn ? "Close" : "Kapat";
        InstallButton.Content = IsEn ? "Install" : "Kur";
        LaunchButton.Content = IsEn ? "Launch EdgeKit" : "EdgeKit'i Başlat";

        foreach (var row in _rows)
        {
            row.DescriptionBlock.Text = row.Entry.GetDescription(_language);
        }

        UpdateSelectionState();
    }

    private void BuildModuleCards()
    {
        ModulesListPanel.Children.Clear();
        _rows.Clear();

        var alreadyInstalled = ModulePackageManager
            .GetInstalledModules(EdgeKitPaths.UserModulesDirectory)
            .Select(x => x.Manifest.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var hasExistingInstall = alreadyInstalled.Count > 0;
        var converter = new BrushConverter();

        foreach (var entry in _catalog.Modules)
        {
            var isChecked = hasExistingInstall
                ? alreadyInstalled.Contains(entry.Id)
                : entry.Recommended;

            var card = new Border
            {
                Background = (Brush)FindResource("BgBrush"),
                BorderBrush = (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var cb = new CheckBox
            {
                IsChecked = isChecked,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            cb.Checked += (_, _) => UpdateSelectionState();
            cb.Unchecked += (_, _) => UpdateSelectionState();
            Grid.SetColumn(cb, 0);
            grid.Children.Add(cb);

            var info = new StackPanel();
            var header = new StackPanel { Orientation = Orientation.Horizontal };

            Brush accentBrush;
            try
            {
                accentBrush = (Brush)(converter.ConvertFromString(entry.AccentHex) ?? FindResource("AccentBrush"));
            }
            catch
            {
                accentBrush = (Brush)FindResource("AccentBrush");
            }

            header.Children.Add(new TextBlock
            {
                Text = entry.IconGlyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = accentBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            });

            header.Children.Add(new TextBlock
            {
                Text = entry.Name,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center
            });

            header.Children.Add(new TextBlock
            {
                Text = $"  v{entry.Version}",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Center
            });

            var desc = new TextBlock
            {
                Text = entry.GetDescription(_language),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            };

            info.Children.Add(header);
            info.Children.Add(desc);
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            card.Child = grid;
            card.MouseLeftButtonUp += (_, _) =>
            {
                if (_isInstalling || _isCompleted) return;
                cb.IsChecked = !(cb.IsChecked == true);
            };

            ModulesListPanel.Children.Add(card);
            _rows.Add(new SelectableModuleRow
            {
                Entry = entry,
                CheckBox = cb,
                DescriptionBlock = desc
            });
        }
    }

    private void UpdateSelectionState()
    {
        var selectedCount = _rows.Count(r => r.CheckBox.IsChecked == true);
        SelectedCountText.Text = IsEn ? $"{selectedCount} selected" : $"{selectedCount} seçili";

        NoSelectionBanner.Visibility = selectedCount == 0 && _rows.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!_isInstalling && !_isCompleted)
        {
            InstallButton.IsEnabled = selectedCount > 0;
        }
    }

    private void LangToggle_Click(object sender, RoutedEventArgs e)
    {
        _language = _language == AppLanguage.Turkish ? AppLanguage.English : AppLanguage.Turkish;
        ApplyLocalizedLabels();
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        var selectedModules = _rows
            .Where(r => r.CheckBox.IsChecked == true)
            .Select(r => r.Entry)
            .ToList();

        if (selectedModules.Count == 0)
        {
            UpdateSelectionState();
            return;
        }

        _isInstalling = true;
        InstallButton.IsEnabled = false;
        LangToggleButton.IsEnabled = false;
        OptionsPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        foreach (var r in _rows) r.CheckBox.IsEnabled = false;

        try
        {
            // Stop any running EdgeKit instance so app files can be overwritten cleanly
            StopRunningEdgeKit();

            var totalSteps = 1 + selectedModules.Count; // 1 base app + N modules
            var stepIndex = 0;

            // Step 1: Download & extract EdgeKit.App
            var appUrl = IsStandaloneInstaller
                ? _catalog.AppPackages.StandaloneUrl
                : _catalog.AppPackages.FrameworkDependentUrl;
            var appSha = IsStandaloneInstaller
                ? _catalog.AppPackages.StandaloneSha256
                : _catalog.AppPackages.FrameworkDependentSha256;

            ProgressStatusText.Text = IsEn
                ? "Downloading EdgeKit core application..."
                : "EdgeKit ana uygulaması indiriliyor...";

            var appProgress = new Progress<double>(p =>
            {
                InstallProgressBar.Value = ((stepIndex + p) / totalSteps) * 100.0;
            });

            await ModulePackageManager.DownloadAndExtractZipAsync(
                appUrl,
                EdgeKitPaths.AppInstallDirectory,
                appSha,
                appProgress);
            stepIndex++;

            // Step 2: Download & extract each selected module
            foreach (var mod in selectedModules)
            {
                ProgressStatusText.Text = IsEn
                    ? $"Installing {mod.Name}..."
                    : $"{mod.Name} kuruluyor...";

                var modProgress = new Progress<double>(p =>
                {
                    InstallProgressBar.Value = ((stepIndex + p) / totalSteps) * 100.0;
                });

                await ModulePackageManager.DownloadAndInstallModuleAsync(mod, modProgress);
                stepIndex++;
            }

            // Step 3: Shortcuts & startup registration
            ProgressStatusText.Text = IsEn ? "Creating shortcuts..." : "Kısayollar oluşturuluyor...";
            CreateShortcuts(createDesktop: DesktopShortcutCheckBox.IsChecked == true);
            if (StartWithWindowsCheckBox.IsChecked == true)
            {
                RegisterStartup(EdgeKitPaths.AppExecutablePath);
            }

            InstallProgressBar.Value = 100;
            ProgressStatusText.Text = IsEn
                ? "Installation complete! EdgeKit is ready."
                : "Kurulum tamamlandı! EdgeKit kullanıma hazır.";
            ProgressStatusText.Foreground = (Brush)FindResource("SuccessBrush");

            _isCompleted = true;
            InstallButton.Visibility = Visibility.Collapsed;
            LaunchButton.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            _isInstalling = false;
            OptionsPanel.Visibility = Visibility.Visible;
            ProgressPanel.Visibility = Visibility.Collapsed;
            LangToggleButton.IsEnabled = true;
            foreach (var r in _rows) r.CheckBox.IsEnabled = true;
            UpdateSelectionState();

            MessageBox.Show(
                this,
                IsEn ? $"Installation failed:\n{ex.Message}" : $"Kurulum sırasında hata oluştu:\n{ex.Message}",
                "EdgeKit Setup",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static void StopRunningEdgeKit()
    {
        foreach (var proc in Process.GetProcessesByName("edgeKit"))
        {
            try
            {
                proc.CloseMainWindow();
                if (!proc.WaitForExit(1500))
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore
            }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static void CreateShortcuts(bool createDesktop)
    {
        var exePath = EdgeKitPaths.AppExecutablePath;
        if (!File.Exists(exePath)) return;

        var startMenuDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs));
        CreateLnk(Path.Combine(startMenuDir, "EdgeKit.lnk"), exePath);

        if (createDesktop)
        {
            var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            CreateLnk(Path.Combine(desktopDir, "EdgeKit.lnk"), exePath);
        }
    }

    private static void CreateLnk(string shortcutPath, string targetPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;

            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(targetPath);
            shortcut.IconLocation = targetPath + ",0";
            shortcut.Description = "EdgeKit Desktop Productivity Suite";
            shortcut.Save();
        }
        catch
        {
            // Non-fatal shortcut error
        }
    }

    private static void RegisterStartup(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: true);
            key?.SetValue(StartupValueName, $"\"{exePath}\"");
        }
        catch
        {
            // Ignore startup registration error
        }
    }

    private void Launch_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(EdgeKitPaths.AppExecutablePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = EdgeKitPaths.AppExecutablePath,
                    WorkingDirectory = EdgeKitPaths.AppInstallDirectory,
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            // Ignore launch error
        }

        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
