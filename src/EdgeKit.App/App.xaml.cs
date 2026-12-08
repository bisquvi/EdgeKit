using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using EdgeKit.Core;
using edgeNotes.Data;
using edgeNotes.Models;
using edgeNotes.Services;
using edgeNotes.Views;

namespace edgeNotes;

public partial class App : Application, IEdgeKitHost
{
    private const string SingleInstanceMutexName = "Local\\edgeNotes_SingleInstance_Mutex_v1";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private CoreDatabaseService? _db;
    private PluginManager? _pluginManager;
    private TrayIconService? _trayService;
    private WidgetWindow? _widgetWindow;
    private SettingsWindow? _settingsWindow;
    private AppSettings _currentSettings = new();

    public string DataDirectory => _db?.DatabaseDirectory ?? EdgeKitPaths.DataDirectory;
    public string DatabasePath => _db?.DatabasePath ?? EdgeKitPaths.DatabasePath;
    public AppTheme CurrentTheme => _currentSettings.Theme;
    public AppLanguage CurrentLanguage => _currentSettings.Language;

    static App()
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _db = new CoreDatabaseService();
        _currentSettings = _db.LoadSettings();
        StartupService.SyncOnStartup(_currentSettings.StartWithWindows);
        ApplyTheme(_currentSettings.Theme);
        Loc.SetLanguage(_currentSettings.Language);

        _pluginManager = new PluginManager(this);
        _pluginManager.LoadAllInstalledModules();

        // Sync background services for every loaded module
        foreach (var mod in _pluginManager.Modules)
        {
            mod.SetEnabled(_currentSettings.IsModuleEnabled(mod.Id));
        }

        _widgetWindow = new WidgetWindow(_db, _currentSettings, _pluginManager);
        _widgetWindow.OpenSettingsRequested += (_, _) => OpenSettings();
        _widgetWindow.WidgetStateChanged += (_, _) => SyncTrayState();

        var enabledModules = _currentSettings.GetEnabledModules(_pluginManager.Modules);
        if (enabledModules.Count > 0)
        {
            _widgetWindow.Show();
        }
        else if (_pluginManager.Modules.Count == 0)
        {
            // No modules installed yet -> open Settings so the user can download modules directly
            OpenSettings();
        }

        _trayService = new TrayIconService();
        _trayService.ToggleVisibilityRequested += (_, _) => ToggleWidgetVisibility();
        _trayService.ToggleLockRequested += (_, _) => _widgetWindow.ToggleLock();
        _trayService.OpenHistoryRequested += (_, _) => TriggerNotesHistoryIfAvailable();
        _trayService.OpenSettingsRequested += (_, _) => OpenSettings();
        _trayService.NotificationClicked += (_, _) => _widgetWindow?.ShowFromTray();
        _trayService.ExitRequested += (_, _) => ExitApplication();
        SyncTrayState();

        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, TrimMemoryFootprint);
    }

    private void TriggerNotesHistoryIfAvailable()
    {
        var notes = _pluginManager?.FindById("edge-notes");
        var historyAction = notes?.GetHeaderActions().FirstOrDefault(a => a.Id == "notes-history");
        historyAction?.Execute();
    }

    #region IEdgeKitHost Implementation

    public string? GetSetting(string key) => _db?.GetSetting(key);
    public void SetSetting(string key, string value) => _db?.SetSetting(key, value);

    public void ShowNotification(string title, string body)
    {
        Dispatcher.Invoke(() => _trayService?.ShowNotification(title, body));
    }

    void IEdgeKitHost.ScheduleIdleMemoryTrim() => ScheduleIdleMemoryTrim();

    public void SwitchToModule(string moduleId)
    {
        Dispatcher.Invoke(() => _widgetWindow?.SwitchToModule(moduleId));
    }

    public void RequestActivateWidget()
    {
        Dispatcher.Invoke(() =>
        {
            _widgetWindow?.ShowFromTray();
            _widgetWindow?.Activate();
        });
    }

    #endregion

    private static DispatcherTimer? _idleTrimTimer;

    public static void ScheduleIdleMemoryTrim()
    {
        var disp = Current?.Dispatcher;
        if (disp == null) return;

        disp.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_idleTrimTimer == null)
            {
                _idleTrimTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, disp)
                {
                    Interval = TimeSpan.FromMilliseconds(1400)
                };
                _idleTrimTimer.Tick += (_, _) =>
                {
                    _idleTrimTimer.Stop();
                    TrimMemoryFootprint();
                };
            }

            _idleTrimTimer.Stop();
            _idleTrimTimer.Start();
        });
    }

    public static void TrimMemoryFootprint()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();

        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            EmptyWorkingSet(proc.Handle);
        }
    }

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hwProc);

    private void ToggleWidgetVisibility()
    {
        if (_widgetWindow == null) return;

        if (_widgetWindow.IsVisible || _widgetWindow.IsDocked)
            _widgetWindow.HideToTray();
        else
            _widgetWindow.ShowFromTray();

        SyncTrayState();
    }

    private void SyncTrayState()
    {
        if (_trayService == null || _widgetWindow == null) return;
        _trayService.UpdateState(_widgetWindow.IsVisible || _widgetWindow.IsDocked, _widgetWindow.CurrentSettings.IsLocked);
    }

    private void OpenSettings()
    {
        if (_db == null || _widgetWindow == null || _pluginManager == null) return;

        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _db,
            _widgetWindow.CurrentSettings,
            _pluginManager,
            OnSettingsUpdated,
            OnModuleInstalledOrRemoved,
            OnModuleUpdatedInPlace,
            ExitApplication);

        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, TrimMemoryFootprint);
        };
        _settingsWindow.Show();
    }

    private void OnSettingsUpdated(AppSettings updated)
    {
        _currentSettings = updated;
        var languageChanged = Loc.CurrentLanguage != updated.Language;
        ApplyTheme(updated.Theme);
        if (languageChanged)
        {
            Loc.SetLanguage(updated.Language);
            _trayService?.RefreshLocalization();
        }

        if (_pluginManager != null)
        {
            foreach (var mod in _pluginManager.Modules)
            {
                mod.SetEnabled(updated.IsModuleEnabled(mod.Id));
            }
        }

        if (_widgetWindow != null && _pluginManager != null)
        {
            var hadNoVisibleWindow = !_widgetWindow.IsVisible && !_widgetWindow.IsDocked;
            _widgetWindow.ApplySettings(updated);
            if (hadNoVisibleWindow && updated.GetEnabledModules(_pluginManager.Modules).Count > 0)
            {
                _widgetWindow.ShowFromTray();
            }
        }
    }

    private void OnModuleInstalledOrRemoved(string moduleId, bool wasInstalled)
    {
        if (_widgetWindow == null || _pluginManager == null || _db == null) return;

        if (!wasInstalled)
        {
            _widgetWindow.DetachModuleView(moduleId);
            _pluginManager.UnloadAndUninstallModule(moduleId);
            _currentSettings.ModuleEnabledStates.Remove(moduleId);
        }
        else
        {
            _currentSettings.SetModuleEnabled(moduleId, true);
            var mod = _pluginManager.FindById(moduleId);
            mod?.SetEnabled(true);
        }

        _db.SaveSettings(_currentSettings);
        OnSettingsUpdated(_currentSettings);
    }

    private IEdgeModule? OnModuleUpdatedInPlace(string moduleId, string targetDir, string entryAssembly, bool wasEnabled, bool wasActive)
    {
        if (_widgetWindow == null || _pluginManager == null || _db == null) return null;

        _widgetWindow.DetachModuleView(moduleId);
        _pluginManager.UnloadModule(moduleId);

        var reloaded = _pluginManager.LoadModuleFromDirectory(targetDir, entryAssembly);
        if (reloaded != null)
        {
            _currentSettings.SetModuleEnabled(reloaded.Id, wasEnabled);
            if (wasActive && wasEnabled)
            {
                _currentSettings.ActiveModuleId = reloaded.Id;
            }
            reloaded.SetEnabled(wasEnabled);
        }

        _db.SaveSettings(_currentSettings);
        OnSettingsUpdated(_currentSettings);
        return reloaded;
    }

    private void ApplyTheme(AppTheme theme)
    {
        var merged = Resources.MergedDictionaries;
        if (merged.Count == 0) return;

        var themeUri = theme == AppTheme.Dark
            ? new Uri("Themes/DarkTheme.xaml", UriKind.Relative)
            : new Uri("Themes/LightTheme.xaml", UriKind.Relative);

        merged[0] = new ResourceDictionary { Source = themeUri };
    }

    private void ExitApplication()
    {
        _widgetWindow?.SaveBounds();
        _settingsWindow?.Close();
        _widgetWindow?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pluginManager?.Dispose();
        _trayService?.Dispose();
        if (_ownsMutex)
        {
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* ignore */ }
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
