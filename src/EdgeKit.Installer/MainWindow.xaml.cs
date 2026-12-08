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
        FlavorText.Text = IsStandaloneInstaller ? "v2.0 (Standalone)" : "v2.0 (.NET 8)";
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyLocalizedLabels();
        InstallButton.IsEnabled = false;

        ModulesListPanel.Children.Clear();
        ModulesListPanel.Children.Add(new TextBlock
        {
            Text = IsEn ? "Loading module list..." : "Modül listesi yükleniyor...",
            Foreground = (Brush)FindResource("TextMuted"),
            FontSize = 12
        });

        try
        {
            _catalog = await ModulePackageManager.FetchCatalogAsync();
        }
        catch
        {
            _catalog = ModulePackageManager.CreateFallbackCatalog();
        }

        BuildModuleRows();
        UpdateSelectionState();
    }

    private bool IsEn => _language == AppLanguage.English;

    private void ApplyLocalizedLabels()
    {
        Title = IsEn ? "EdgeKit Setup" : "EdgeKit Kurulum";
        TitleHeaderText.Text = IsEn ? "EdgeKit Setup" : "EdgeKit Kurulum";
        LangToggleButton.Content = IsEn ? "TR" : "EN";
        SubtitleText.Text = IsEn
            ? "Select the modules to install. You can add or remove modules later in Settings."
            : "Kurmak istediğiniz modülleri seçin. Modüller daha sonra Ayarlar'dan yönetilebilir.";
        ModulesSectionLabel.Text = IsEn
            ? "Modules (select at least 1):"
            : "Modüller (en az 1 seçili olmalı):";
        NoSelectionWarningText.Text = IsEn
            ? "Select at least 1 module to continue."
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

    private void BuildModuleRows()
    {
        ModulesListPanel.Children.Clear();
        _rows.Clear();

        var alreadyInstalled = ModulePackageManager
            .GetInstalledModules(EdgeKitPaths.UserModulesDirectory)
            .Select(x => x.Manifest.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var hasExistingInstall = alreadyInstalled.Count > 0;
        var textMain = (Brush)FindResource("TextMain");
        var textMuted = (Brush)FindResource("TextMuted");
        var lineBrush = (Brush)FindResource("LineBrush");

        for (var i = 0; i < _catalog.Modules.Count; i++)
        {
            var entry = _catalog.Modules[i];
            var isChecked = hasExistingInstall
                ? alreadyInstalled.Contains(entry.Id)
                : entry.Recommended;

            var rowPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };

            var headerStack = new StackPanel { Orientation = Orientation.Horizontal };
            var cb = new CheckBox
            {
                IsChecked = isChecked,
                VerticalAlignment = VerticalAlignment.Center,
                Content = entry.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = textMain
            };
            cb.Checked += (_, _) => UpdateSelectionState();
            cb.Unchecked += (_, _) => UpdateSelectionState();
            headerStack.Children.Add(cb);

            headerStack.Children.Add(new TextBlock
            {
                Text = $"  v{entry.Version}",
                FontSize = 11,
                Foreground = textMuted,
                VerticalAlignment = VerticalAlignment.Center
            });

            var desc = new TextBlock
            {
                Text = entry.GetDescription(_language),
                FontSize = 11.5,
                Foreground = textMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(20, 2, 0, 0)
            };

            rowPanel.Children.Add(headerStack);
            rowPanel.Children.Add(desc);
            ModulesListPanel.Children.Add(rowPanel);

            if (i < _catalog.Modules.Count - 1)
            {
                ModulesListPanel.Children.Add(new Border
                {
                    Height = 1,
                    Background = lineBrush,
                    Opacity = 0.55,
                    Margin = new Thickness(0, 2, 0, 4)
                });
            }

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

        NoSelectionWarningText.Visibility = selectedCount == 0 && _rows.Count > 0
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
            StopRunningEdgeKit();

            var totalSteps = 1 + selectedModules.Count;
            var stepIndex = 0;

            var appUrl = IsStandaloneInstaller
                ? _catalog.AppPackages.StandaloneUrl
                : _catalog.AppPackages.FrameworkDependentUrl;
            var appSha = IsStandaloneInstaller
                ? _catalog.AppPackages.StandaloneSha256
                : _catalog.AppPackages.FrameworkDependentSha256;

            ProgressStatusText.Text = IsEn
                ? "Downloading EdgeKit..."
                : "EdgeKit indiriliyor...";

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

            ProgressStatusText.Text = IsEn ? "Creating shortcuts..." : "Kısayollar oluşturuluyor...";
            CreateShortcuts(createDesktop: DesktopShortcutCheckBox.IsChecked == true);
            if (StartWithWindowsCheckBox.IsChecked == true)
            {
                RegisterStartup(EdgeKitPaths.AppExecutablePath);
            }

            InstallProgressBar.Value = 100;
            ProgressStatusText.Text = IsEn
                ? "Installation complete."
                : "Kurulum tamamlandı.";
            ProgressStatusText.Foreground = (Brush)FindResource("SuccessText");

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
            catch { }
            finally { proc.Dispose(); }
        }
    }

    private static void CreateShortcuts(bool createDesktop)
    {
        var exePath = EdgeKitPaths.AppExecutablePath;
        if (!File.Exists(exePath)) return;

        var startMenuDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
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
        catch { }
    }

    private static void RegisterStartup(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: true);
            key?.SetValue(StartupValueName, $"\"{exePath}\"");
        }
        catch { }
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
        catch { }

        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
