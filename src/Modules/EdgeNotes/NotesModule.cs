using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using EdgeKit.Core;
using edgeNotes.Data;
using edgeNotes.Services;
using edgeNotes.Views;
using edgeNotes.Views.Modules;

namespace EdgeKit.Module.Notes;

public sealed class NotesModule : IEdgeModule
{
    private IEdgeKitHost? _host;
    private DatabaseService? _db;
    private DailyResetService? _resetService;
    private ReminderService? _reminderService;
    private NotesModuleView? _currentView;
    private HistoryWindow? _historyWindow;

    public string Id => "edge-notes";
    public string DisplayName => "edgeNotes";
    public string Version => "2.2.0";
    public int SortOrder => 0;
    public string IconGlyph => "\uE762";
    public ModuleDropletStyle DropletStyle => new("#FF9D50", "#101935", "\uE762");

    public event EventHandler? HeaderTitleChanged;

    public string GetShortName() => Loc.Get("Str_ModuleNotesShort", "Notlar");
    public string GetLocalizedName() => Loc.Get("Str_PaletteNotes", "edgeNotes (Amber / Gece)");

    public void Initialize(IEdgeKitHost host)
    {
        _host = host;
        _db = new DatabaseService(host.DatabasePath);
    }

    public void SetEnabled(bool enabled)
    {
        if (_db == null) return;

        if (enabled)
        {
            if (_resetService == null)
            {
                _resetService = new DailyResetService(_db);
                _resetService.DayResetOccurred += OnDayResetOccurred;
                _resetService.Start();
            }

            if (_reminderService == null)
            {
                _reminderService = new ReminderService(_db);
                _reminderService.ReminderTriggered += OnReminderTriggered;
                _reminderService.Start();
            }
        }
        else
        {
            StopBackgroundServices();
        }
    }

    private void StopBackgroundServices()
    {
        if (_resetService != null)
        {
            _resetService.DayResetOccurred -= OnDayResetOccurred;
            _resetService.Dispose();
            _resetService = null;
        }

        if (_reminderService != null)
        {
            _reminderService.ReminderTriggered -= OnReminderTriggered;
            _reminderService.Dispose();
            _reminderService = null;
        }
    }

    private void OnDayResetOccurred(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            _currentView?.ReloadTasks();
            HeaderTitleChanged?.Invoke(this, EventArgs.Empty);
        });
        _reminderService?.RefreshSchedule();
    }

    private void OnReminderTriggered(object? sender, ReminderTriggeredEventArgs e)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (e.IsCalendarReminder)
            {
                _host?.ShowNotification(
                    Loc.Get("Str_CalReminderNotifTitle", "Takvim Hatırlatıcı"),
                    e.TaskTitle);
                _currentView?.RefreshCalendar();
                return;
            }

            _host?.ShowNotification(
                Loc.Get("Str_ReminderTitle", "Reminder"),
                Loc.Format("Str_ReminderNotificationBody", e.TaskTitle));

            if (e.IsOneShot)
            {
                _currentView?.SyncTaskReminderState(e.TaskId, enabled: false, triggerAt: null);
            }
        });
    }

    public Color GetBaseColor(AppTheme theme) =>
        theme == AppTheme.Dark
            ? Color.FromRgb(16, 25, 53)     // #101935
            : Color.FromRgb(255, 249, 216); // #FFF9D8

    public ResourceDictionary CreatePaletteDictionary(AppTheme theme)
    {
        var path = theme == AppTheme.Dark
            ? "pack://application:,,,/EdgeKit.Module.Notes;component/Themes/DarkTheme.xaml"
            : "pack://application:,,,/EdgeKit.Module.Notes;component/Themes/LightTheme.xaml";
        return new ResourceDictionary { Source = new Uri(path, UriKind.Absolute) };
    }

    public UIElement CreateView()
    {
        if (_db == null) throw new InvalidOperationException("NotesModule not initialized.");
        var view = new NotesModuleView(_db);
        view.RemindersChanged += OnViewRemindersChanged;
        view.ReloadTasks();
        _currentView = view;
        return view;
    }

    private void OnViewRemindersChanged(object? sender, EventArgs e)
    {
        _reminderService?.RefreshSchedule();
    }

    public void OnActivated(UIElement view)
    {
        if (view is NotesModuleView nv)
        {
            nv.RefreshLocalizationAndTheme();
            nv.UpdateProgressBar(animate: false);
        }
    }

    public void OnDeactivated(UIElement view) { }

    public void OnViewDetaching(UIElement view)
    {
        if (view is NotesModuleView nv)
        {
            nv.RemindersChanged -= OnViewRemindersChanged;
            nv.StopTimers();
            if (ReferenceEquals(_currentView, nv))
            {
                _currentView = null;
            }
        }
    }

    public void OnWidgetVisibilityChanged(bool isWidgetVisible, bool isModuleActive) { }

    public void OnThemeOrLanguageChanged(UIElement? view)
    {
        if (view is NotesModuleView nv)
        {
            nv.RefreshLocalizationAndTheme();
        }
        _historyWindow?.RefreshLocalization();
        HeaderTitleChanged?.Invoke(this, EventArgs.Empty);
    }

    public string? GetHeaderTitle() => null;

    public ModuleHeaderAnimation? GetHeaderAnimation() =>
        new("pack://application:,,,/EdgeKit.Module.Notes;component/Assets/octopus_bg_sheet.png",
            FrameIntervalMs: 170,
            DisplaySize: 53);

    public bool IsBlockingAutoHide(UIElement? view) =>
        view is NotesModuleView nv && nv.IsReminderDialogOpen;

    public bool HandleKeyDown(UIElement? view, KeyEventArgs e)
    {
        if (view is not NotesModuleView nv) return false;

        if (e.Key == Key.N && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            nv.FocusNewTaskInput();
            return true;
        }

        if (e.Key == Key.Escape && nv.HandleEscapeKey())
        {
            return true;
        }

        return false;
    }

    public IReadOnlyList<ModuleHeaderAction> GetHeaderActions() =>
    [
        new ModuleHeaderAction(
            "notes-history",
            "\uE81C",
            () => Loc.Get("Str_MenuHistory", "Geçmiş & İstatistikler"),
            OpenHistory)
    ];

    public IReadOnlyList<ModuleMenuAction> GetContextMenuActions() =>
    [
        new ModuleMenuAction(
            "notes-add-task",
            () => Loc.Get("Str_MenuAddTask", "Yeni Görev Ekle"),
            () =>
            {
                _host?.SwitchToModule(Id);
                _host?.RequestActivateWidget();
                _currentView?.FocusNewTaskInput();
            },
            OnlyWhenActive: true),
        new ModuleMenuAction(
            "notes-history",
            () => Loc.Get("Str_MenuHistory", "Geçmiş & İstatistikler"),
            OpenHistory,
            OnlyWhenActive: false)
    ];

    public UIElement? CreateSettingsSection() => null;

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
            _host?.ScheduleIdleMemoryTrim();
        };
        _historyWindow.Show();
    }

    public void Dispose()
    {
        StopBackgroundServices();
        _historyWindow?.Close();
        _historyWindow = null;
        _currentView = null;
    }
}
