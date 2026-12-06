using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using edgeNotes.Data;
using edgeNotes.Models;
using edgeNotes.Services;
using edgeNotes.Views;

namespace edgeNotes;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\edgeNotes_SingleInstance_Mutex_v1";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private DatabaseService? _db;
    private DailyResetService? _resetService;
    private ReminderService? _reminderService;
    private TrayIconService? _trayService;
    private WidgetWindow? _widgetWindow;
    private HistoryWindow? _historyWindow;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Bypass WPF Direct3D9 hardware pipeline (prevents Intel/GPU D3D9-on-12 shader compiler
        // igc1464.dll / igd9trinity64.dll from allocating ~650 MB RAM & 45+ threads for a tiny widget)
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            // App is already running in background/desktop
            Shutdown();
            return;
        }

        _db = new DatabaseService();
        var settings = _db.LoadSettings();
        StartupService.SyncOnStartup(settings.StartWithWindows);
        ApplyTheme(settings.Theme);
        Loc.SetLanguage(settings.Language);

        _resetService = new DailyResetService(_db);
        _resetService.DayResetOccurred += OnDayResetOccurred;
        _resetService.Start();

        _widgetWindow = new WidgetWindow(_db, settings);
        _widgetWindow.OpenHistoryRequested += (_, _) => OpenHistory();
        _widgetWindow.OpenSettingsRequested += (_, _) => OpenSettings();
        _widgetWindow.WidgetStateChanged += (_, _) => SyncTrayState();
        _widgetWindow.RemindersChanged += (_, _) => _reminderService?.RefreshSchedule();
        _widgetWindow.Show();

        _trayService = new TrayIconService();
        _trayService.ToggleVisibilityRequested += (_, _) => ToggleWidgetVisibility();
        _trayService.ToggleLockRequested += (_, _) => _widgetWindow.ToggleLock();
        _trayService.OpenHistoryRequested += (_, _) => OpenHistory();
        _trayService.OpenSettingsRequested += (_, _) => OpenSettings();
        _trayService.NotificationClicked += (_, _) => _widgetWindow?.ShowFromTray();
        _trayService.ExitRequested += (_, _) => ExitApplication();
        SyncTrayState();

        _reminderService = new ReminderService(_db);
        _reminderService.ReminderTriggered += OnReminderTriggered;
        _reminderService.Start();

        // Compact startup allocations once UI reaches idle
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, TrimMemoryFootprint);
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

    private void OnDayResetOccurred(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() => _widgetWindow?.ReloadTasksAndHeader());
        _reminderService?.RefreshSchedule();
    }

    private void OnReminderTriggered(object? sender, ReminderTriggeredEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            _trayService?.ShowNotification(
                Loc.Get("Str_ReminderTitle", "Reminder"),
                Loc.Format("Str_ReminderNotificationBody", e.TaskTitle));
            if (e.IsOneShot)
            {
                _widgetWindow?.SyncTaskReminderState(e.TaskId, enabled: false, triggerAt: null);
            }
        });
    }

    private void ToggleWidgetVisibility()
    {
        if (_widgetWindow == null) return;

        if (_widgetWindow.IsVisible || _widgetWindow.IsDocked)
        {
            _widgetWindow.HideToTray();
        }
        else
        {
            _widgetWindow.ShowFromTray();
        }

        SyncTrayState();
    }

    private void SyncTrayState()
    {
        if (_trayService == null || _widgetWindow == null) return;
        _trayService.UpdateState(_widgetWindow.IsVisible || _widgetWindow.IsDocked, _widgetWindow.CurrentSettings.IsLocked);
    }

    private void OpenHistory()
    {
        if (_db == null) return;

        if (_historyWindow != null && _historyWindow.IsLoaded)
        {
            _historyWindow.Activate();
            return;
        }

        _historyWindow = new HistoryWindow(_db);
        _historyWindow.Closed += (_, _) =>
        {
            _historyWindow = null;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, TrimMemoryFootprint);
        };
        _historyWindow.Show();
    }

    private void OpenSettings()
    {
        if (_db == null || _widgetWindow == null) return;

        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_db, _widgetWindow.CurrentSettings, updated =>
        {
            var languageChanged = Loc.CurrentLanguage != updated.Language;
            ApplyTheme(updated.Theme);
            if (languageChanged)
            {
                Loc.SetLanguage(updated.Language);
                _trayService?.RefreshLocalization();
                _historyWindow?.RefreshLocalization();
            }
            _widgetWindow.ApplySettings(updated);
        }, ExitApplication);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, TrimMemoryFootprint);
        };
        _settingsWindow.Show();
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
        _historyWindow?.Close();
        _settingsWindow?.Close();
        _widgetWindow?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _reminderService?.Dispose();
        _trayService?.Dispose();
        _resetService?.Dispose();
        if (_ownsMutex)
        {
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* ignore */ }
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
