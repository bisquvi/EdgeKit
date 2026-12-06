using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using edgeNotes.Data;
using edgeNotes.Models;
using edgeNotes.Services;

namespace edgeNotes.Views;

public partial class WidgetWindow : Window
{
    private readonly DatabaseService _db;
    private readonly DesktopWindowHelper _desktopHelper = new();
    private readonly ObservableCollection<TodoTask> _permanentTasks = [];
    private readonly ObservableCollection<TodoTask> _temporaryTasks = []; // Persisted separately without stats/history

    private readonly DispatcherTimer _lockClickTimer;
    private readonly DispatcherTimer _reminderClickTimer;
    private readonly DispatcherTimer _peekWatchTimer;

    private AppSettings _settings;
    private bool _isTemporaryTab;
    private TodoTask? _pendingReminderTask;
    private bool _isReminderDialogOpen;
    private int _animGeneration;

    // Last applied backdrop state to avoid redundant DWM composition calls
    private BackdropEffect? _lastAppliedBackdrop;
    private AppTheme? _lastAppliedTheme;
    private double _lastAppliedOpacity = -1;

    // Drag & Drop state
    private Point _dragStartPoint;
    private TodoTask? _draggedTask;

    // Right-Edge Liquid Droplet Dock state
    private EdgeDockWindow? _edgeDockWindow;
    private bool _isDocked;
    private bool _isPeeking;
    private double _dockCenterY;
    private int _outsideTicks;

    public event EventHandler? OpenHistoryRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? WidgetStateChanged;
    public event EventHandler? RemindersChanged;

    public AppSettings CurrentSettings => _settings;
    public bool IsDocked => _isDocked;

    private ObservableCollection<TodoTask> ActiveTaskCollection =>
        _isTemporaryTab ? _temporaryTasks : _permanentTasks;

    public WidgetWindow(DatabaseService db, AppSettings settings)
    {
        InitializeComponent();
        _db = db;
        _settings = settings;

        TaskListBox.ItemsSource = _permanentTasks;

        // Disambiguates single click (Lock) vs double click (Always-On-Top) on LockButton
        _lockClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _lockClickTimer.Tick += (_, _) =>
        {
            _lockClickTimer.Stop();
            ToggleLock();
        };

        // Disambiguates single click (Toggle Reminder) vs double click (Configure Reminder) on ReminderButton
        _reminderClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _reminderClickTimer.Tick += (_, _) =>
        {
            _reminderClickTimer.Stop();
            var task = _pendingReminderTask;
            _pendingReminderTask = null;
            if (task != null)
            {
                ToggleTaskReminder(task);
            }
        };

        // Lightweight cursor watcher that runs ONLY while hover-peeking from the edge droplet
        _peekWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _peekWatchTimer.Tick += PeekWatchTimer_Tick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateProgressBar(animate: false);
        Closed += OnWindowClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _desktopHelper.Attach(this, _settings.IsAlwaysOnTop);
        ApplyVisualSettings();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RestorePositionAndSize();
        ApplyLockAndPinState();
        ApplyTabVisuals();
        ReloadTasksAndHeader();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _peekWatchTimer.Stop();
        _lockClickTimer.Stop();
        _reminderClickTimer.Stop();
        CloseEdgeDockWindow();
        _desktopHelper.Dispose();
    }

    private void RestorePositionAndSize()
    {
        Width = _settings.WindowWidth;
        Height = _settings.WindowHeight;

        var workArea = SystemParameters.WorkArea;
        if (_settings.WindowLeft < 0 || _settings.WindowTop < 0)
        {
            Left = workArea.Right - Width - 24;
            Top = workArea.Top + 24;
        }
        else
        {
            var vLeft = SystemParameters.VirtualScreenLeft;
            var vTop = SystemParameters.VirtualScreenTop;
            var vRight = vLeft + SystemParameters.VirtualScreenWidth;
            var vBottom = vTop + SystemParameters.VirtualScreenHeight;

            Left = Math.Clamp(_settings.WindowLeft, vLeft, Math.Max(vLeft, vRight - 80));
            Top = Math.Clamp(_settings.WindowTop, vTop, Math.Max(vTop, vBottom - 80));
        }
    }

    public void ReloadTasksAndHeader()
    {
        UpdateDateHeader();

        _permanentTasks.Clear();
        foreach (var task in _db.GetActiveTasks())
        {
            _permanentTasks.Add(task);
        }

        _temporaryTasks.Clear();
        foreach (var temp in _db.GetTempTasks())
        {
            _temporaryTasks.Add(temp);
        }

        UpdateCompletionDisplay(animateProgress: false);
    }

    private void UpdateDateHeader()
    {
        DateTextBlock.Text = DateTime.Today.ToString("d MMMM, dddd", Loc.CurrentCulture);
    }

    public void ApplySettings(AppSettings updated)
    {
        _settings = updated;
        ApplyVisualSettings();
        ApplyLockAndPinState();
        ApplyTabVisuals();
        UpdateDateHeader();
        UpdateCompletionDisplay(animateProgress: false);
        foreach (var task in _permanentTasks)
        {
            task.RefreshLocalizedProperties();
        }
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyVisualSettings()
    {
        if (_lastAppliedBackdrop == _settings.Backdrop &&
            _lastAppliedTheme == _settings.Theme &&
            Math.Abs(_lastAppliedOpacity - _settings.Opacity) < 0.001)
        {
            return;
        }

        _lastAppliedBackdrop = _settings.Backdrop;
        _lastAppliedTheme = _settings.Theme;
        _lastAppliedOpacity = _settings.Opacity;

        // Palette base colors: #101935 (Deep Navy Dark) / #FFF9D8 (Light)
        var baseColor = _settings.Theme == AppTheme.Dark
            ? Color.FromRgb(16, 25, 53)
            : Color.FromRgb(255, 249, 216);

        var effectiveAlpha = _settings.Backdrop == BackdropEffect.None
            ? (byte)Math.Clamp((int)(_settings.Opacity * 255), 76, 255)
            : (byte)Math.Clamp((int)(_settings.Opacity * 185), 48, 225);

        var brush = new SolidColorBrush(Color.FromArgb(effectiveAlpha, baseColor.R, baseColor.G, baseColor.B));
        brush.Freeze();
        RootBorder.Background = brush;

        DesktopWindowHelper.ApplyBackdrop(this, _settings.Backdrop, _settings.Theme, _settings.Opacity);
    }

    public void ToggleLock()
    {
        _settings.IsLocked = !_settings.IsLocked;
        _db.SaveSettings(_settings);
        ApplyLockAndPinState();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleAlwaysOnTop()
    {
        _settings.IsAlwaysOnTop = !_settings.IsAlwaysOnTop;
        _db.SaveSettings(_settings);

        if (!_isPeeking)
        {
            _desktopHelper.SetAlwaysOnTop(_settings.IsAlwaysOnTop);
        }

        ApplyLockAndPinState();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyLockAndPinState()
    {
        // E72E = Lock, E785 = Unlock in Segoe MDL2 Assets
        LockButton.Content = _settings.IsLocked ? "\uE72E" : "\uE785";

        if (_settings.IsAlwaysOnTop)
        {
            LockButton.Background = (Brush)FindResource("AccentBrush");
            LockButton.Foreground = (Brush)FindResource("AccentTextBrush");
            LockButton.ToolTip = Loc.Get("Str_TipLockPinned");
            PinnedBadge.Visibility = Visibility.Visible;
            AlwaysOnTopMenuItem.Header = Loc.Get("Str_MenuUnpinTop");
        }
        else
        {
            LockButton.ClearValue(BackgroundProperty);
            LockButton.ClearValue(ForegroundProperty);
            LockButton.ToolTip = _settings.IsLocked
                ? Loc.Get("Str_TipLockLocked")
                : Loc.Get("Str_TipLockDefault");
            PinnedBadge.Visibility = Visibility.Collapsed;
            AlwaysOnTopMenuItem.Header = Loc.Get("Str_MenuPinTop");
        }

        LockMenuItem.Header = _settings.IsLocked ? Loc.Get("Str_MenuUnlock") : Loc.Get("Str_MenuLock");
        ResizeThumb.Visibility = _settings.IsLocked ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SaveBounds()
    {
        if (_isDocked || _isPeeking) return;
        _settings.WindowLeft = Left;
        _settings.WindowTop = Top;
        _settings.WindowWidth = Width;
        _settings.WindowHeight = Height;
        _db.SaveSettings(_settings);
    }

    public void ShowFromTray()
    {
        if (_isDocked)
        {
            RestoreFromEdgeDock();
            return;
        }

        ResetTransformToNormal();
        Show();
        _desktopHelper.SetAlwaysOnTop(_settings.IsAlwaysOnTop);
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void HideToTray()
    {
        _peekWatchTimer.Stop();
        _isPeeking = false;
        if (_isDocked)
        {
            _isDocked = false;
            CloseEdgeDockWindow();
        }
        Hide();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    #region Tabs (Kalıcı vs Geçici)

    private void PermanentTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (!_isTemporaryTab) return;
        _isTemporaryTab = false;
        TaskListBox.ItemsSource = _permanentTasks;
        ApplyTabVisuals();
        UpdateCompletionDisplay();
    }

    private void TempTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isTemporaryTab) return;
        _isTemporaryTab = true;
        TaskListBox.ItemsSource = _temporaryTasks;
        ApplyTabVisuals();
        UpdateCompletionDisplay();
    }

    private void ApplyTabVisuals()
    {
        var accentBg = (Brush)FindResource("AccentBrush");
        var accentFg = (Brush)FindResource("AccentTextBrush");
        var mutedFg = (Brush)FindResource("SecondaryTextBrush");

        if (!_isTemporaryTab)
        {
            PermanentTabBorder.Background = accentBg;
            PermanentTabText.Foreground = accentFg;
            PermanentTabText.FontWeight = FontWeights.SemiBold;

            TempTabBorder.Background = Brushes.Transparent;
            TempTabText.Foreground = mutedFg;
            TempTabText.FontWeight = FontWeights.Medium;

            RatioLabelText.Text = Loc.Get("Str_RatioDaily");
            PlaceholderText.Text = Loc.Get("Str_PlaceholderDaily");
            EmptyStateText.Text = Loc.Get("Str_EmptyDaily");
        }
        else
        {
            TempTabBorder.Background = accentBg;
            TempTabText.Foreground = accentFg;
            TempTabText.FontWeight = FontWeights.SemiBold;

            PermanentTabBorder.Background = Brushes.Transparent;
            PermanentTabText.Foreground = mutedFg;
            PermanentTabText.FontWeight = FontWeights.Medium;

            RatioLabelText.Text = Loc.Get("Str_RatioTemp");
            PlaceholderText.Text = Loc.Get("Str_PlaceholderTemp");
            EmptyStateText.Text = Loc.Get("Str_EmptyTemp");
        }
    }

    private void UpdateCompletionDisplay(bool animateProgress = true)
    {
        var list = ActiveTaskCollection;
        var total = list.Count;
        var completed = list.Count(t => t.IsCompleted);

        RatioTextBlock.Text = $"{completed}/{total}";
        EmptyStateText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Subtle count indicator on Temp tab when it has items
        TempTabText.Text = _temporaryTasks.Count > 0
            ? Loc.Format("Str_TabTemporaryCount", _temporaryTasks.Count)
            : Loc.Get("Str_TabTemporary");

        UpdateProgressBar(animate: animateProgress);
    }

    private void UpdateProgressBar(bool animate = true)
    {
        if (ProgressFill.Parent is not Border track || track.ActualWidth <= 0) return;

        var list = ActiveTaskCollection;
        var total = list.Count;
        var completed = list.Count(t => t.IsCompleted);
        var ratio = total > 0 ? (double)completed / total : 0;
        var targetWidth = track.ActualWidth * ratio;

        if (!animate || !IsVisible)
        {
            ProgressFill.BeginAnimation(WidthProperty, null);
            ProgressFill.Width = targetWidth;
            return;
        }

        var anim = new DoubleAnimation(targetWidth, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        ProgressFill.BeginAnimation(WidthProperty, anim);
    }

    #endregion

    #region Right-Edge Liquid Droplet Dock & Hover Peek

    private void DockToRightEdge(double dockCenterY)
    {
        if (_isDocked) return;

        _isDocked = true;
        _isPeeking = false;
        _dockCenterY = dockCenterY;

        // Play liquid pull-in animation toward right edge, then hide widget & pop droplet
        PlayLiquidCollapse(() =>
        {
            Hide();
            ShowEdgeDockWindow();
            WidgetStateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void ShowEdgeDockWindow()
    {
        CloseEdgeDockWindow();

        _edgeDockWindow = new EdgeDockWindow();
        _edgeDockWindow.PositionAtRightEdge(_dockCenterY);
        _edgeDockWindow.HoverEntered += (_, _) => StartPeekFromDock();
        _edgeDockWindow.RestoreClicked += (_, _) => RestoreFromEdgeDock();
        _edgeDockWindow.Show();
        _edgeDockWindow.PlayLiquidAppear();
    }

    private void CloseEdgeDockWindow()
    {
        if (_edgeDockWindow == null) return;
        try
        {
            _edgeDockWindow.Close();
        }
        catch
        {
            // Ignore close errors
        }
        _edgeDockWindow = null;
    }

    private void StartPeekFromDock()
    {
        if (!_isDocked || _isPeeking) return;

        _isPeeking = true;
        _outsideTicks = 0;

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 18;
        Top = Math.Clamp(_dockCenterY - (Height / 2.0), workArea.Top + 12, workArea.Bottom - Height - 12);

        Show();
        _desktopHelper.SetAlwaysOnTop(true);
        PlayLiquidExpand();

        _peekWatchTimer.Start();
    }

    private void PeekWatchTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isDocked || !_isPeeking)
        {
            _peekWatchTimer.Stop();
            return;
        }

        // Keep open while a context menu or reminder dialog is active
        if (WidgetContextMenu.IsOpen || _isReminderDialogOpen)
        {
            _outsideTicks = 0;
            return;
        }

        var cursor = DesktopWindowHelper.GetCursorScreenPosition(this);
        var widgetRect = new Rect(Left - 14, Top - 14, Width + 38, Height + 28);
        var overWidget = widgetRect.Contains(cursor);

        var overDock = false;
        if (_edgeDockWindow != null && _edgeDockWindow.IsVisible)
        {
            var dockRect = new Rect(_edgeDockWindow.Left - 10, _edgeDockWindow.Top - 10,
                _edgeDockWindow.Width + 20, _edgeDockWindow.Height + 20);
            overDock = dockRect.Contains(cursor);
        }

        if (overWidget || overDock)
        {
            _outsideTicks = 0;
        }
        else
        {
            _outsideTicks++;
            if (_outsideTicks >= 2) // ~240ms outside grace
            {
                EndPeekToDock();
            }
        }
    }

    private void EndPeekToDock()
    {
        if (!_isPeeking) return;

        _peekWatchTimer.Stop();
        _isPeeking = false;

        PlayLiquidCollapse(() =>
        {
            if (_isDocked && !_isPeeking)
            {
                Hide();
            }
        });
    }

    private void RestoreFromEdgeDock()
    {
        if (!_isDocked) return;

        _peekWatchTimer.Stop();
        _isDocked = false;
        var wasPeeking = _isPeeking;
        _isPeeking = false;

        var dockWin = _edgeDockWindow;
        _edgeDockWindow = null;
        if (dockWin != null)
        {
            dockWin.PlayLiquidDisappear(() =>
            {
                try { dockWin.Close(); } catch { }
            });
        }

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 24;
        Top = Math.Clamp(_dockCenterY - (Height / 2.0), workArea.Top + 12, workArea.Bottom - Height - 12);

        if (!wasPeeking)
        {
            Show();
            PlayLiquidExpand();
        }
        else
        {
            ResetTransformToNormal();
        }

        _desktopHelper.SetAlwaysOnTop(_settings.IsAlwaysOnTop);
        SaveBounds();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PlayLiquidExpand()
    {
        _animGeneration++;
        RootBorder.RenderTransformOrigin = new Point(1, 0.5);
        RootBorder.Opacity = 0;
        RootScaleTransform.ScaleX = 0.12;
        RootScaleTransform.ScaleY = 0.28;

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.24 };
        var animX = new DoubleAnimation(0.12, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
        var animY = new DoubleAnimation(0.28, 1.0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease };
        var animOp = new DoubleAnimation(0, 1.0, TimeSpan.FromMilliseconds(180));

        RootScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        RootScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
        RootBorder.BeginAnimation(OpacityProperty, animOp);
    }

    private void PlayLiquidCollapse(Action onCompleted)
    {
        var gen = ++_animGeneration;
        RootBorder.RenderTransformOrigin = new Point(1, 0.5);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var animX = new DoubleAnimation(RootScaleTransform.ScaleX, 0.08, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
        var animY = new DoubleAnimation(RootScaleTransform.ScaleY, 0.24, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
        var animOp = new DoubleAnimation(RootBorder.Opacity, 0, TimeSpan.FromMilliseconds(170));

        animX.Completed += (_, _) =>
        {
            if (_animGeneration == gen)
            {
                onCompleted();
            }
        };

        RootScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        RootScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
        RootBorder.BeginAnimation(OpacityProperty, animOp);
    }

    private void ResetTransformToNormal()
    {
        _animGeneration++;
        RootScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RootScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RootBorder.BeginAnimation(OpacityProperty, null);
        RootScaleTransform.ScaleX = 1;
        RootScaleTransform.ScaleY = 1;
        RootBorder.Opacity = 1;
    }

    #endregion

    #region Window Drag & Resize

    private void RootBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.IsLocked || _isPeeking) return;
        if (e.OriginalSource is DependencyObject dep && IsInteractiveElement(dep)) return;

        try
        {
            DragMove();

            // Check if user dragged the widget off the right edge of the screen -> liquid droplet dock!
            var workArea = SystemParameters.WorkArea;
            if (Left + (Width * 0.72) > workArea.Right)
            {
                DockToRightEdge(Top + (Height / 2.0));
                return;
            }

            SaveBounds();
            if (!_settings.IsAlwaysOnTop)
            {
                _desktopHelper.SendToBottom();
            }
        }
        catch
        {
            // Ignore drag interruption
        }
    }

    private static bool IsInteractiveElement(DependencyObject? dep)
    {
        while (dep != null)
        {
            if (dep is ButtonBase or TextBox or ScrollBar or Thumb)
                return true;
            if (dep is Border b && b.Name is "PermanentTabBorder" or "TempTabBorder")
                return true;
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    private void ResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_settings.IsLocked) return;

        var newWidth = Width + e.HorizontalChange;
        var newHeight = Height + e.VerticalChange;

        if (newWidth >= MinWidth && newWidth <= 700)
            Width = newWidth;
        if (newHeight >= MinHeight && newHeight <= 1000)
            Height = newHeight;
    }

    private void ResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        SaveBounds();
    }

    #endregion

    #region Task CRUD (Kalıcı -> SQLite, Geçici -> Memory-Only)

    private void AddTaskFromInput()
    {
        var text = NewTaskTextBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        TodoTask created;
        if (_isTemporaryTab)
        {
            created = _db.AddTempTask(text);
            _temporaryTasks.Add(created);
        }
        else
        {
            created = _db.AddTask(text);
            _permanentTasks.Add(created);
        }

        NewTaskTextBox.Clear();
        UpdateCompletionDisplay();
        TaskListBox.ScrollIntoView(created);
    }

    private void AddTaskButton_Click(object sender, RoutedEventArgs e) => AddTaskFromInput();

    private void NewTaskTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddTaskFromInput();
            e.Handled = true;
        }
    }

    private void NewTaskTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PlaceholderText.Visibility = string.IsNullOrEmpty(NewTaskTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void TaskCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox cb && cb.DataContext is TodoTask task)
        {
            if (_isTemporaryTab)
            {
                _db.SetTempTaskCompleted(task.Id, task.IsCompleted);
            }
            else
            {
                _db.SetTaskCompleted(task.Id, task.IsCompleted);
            }
            UpdateCompletionDisplay();
        }
    }

    private void TaskTitle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is TodoTask task)
        {
            BeginEdit(task, fe);
            e.Handled = true;
        }
    }

    private void EditTask_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is TodoTask task)
        {
            BeginEdit(task, fe);
        }
    }

    private static void BeginEdit(TodoTask task, FrameworkElement source)
    {
        task.IsEditing = true;
        source.Dispatcher.BeginInvoke(() =>
        {
            var container = FindParent<ListBoxItem>(source);
            var editBox = FindChild<TextBox>(container, "EditBox");
            if (editBox != null)
            {
                editBox.Text = task.Title;
                editBox.Focus();
                editBox.SelectAll();
            }
        });
    }

    private void CommitEdit(TextBox editBox)
    {
        if (editBox.DataContext is not TodoTask task || !task.IsEditing) return;

        var newTitle = editBox.Text.Trim();
        if (!string.IsNullOrEmpty(newTitle) && newTitle != task.Title)
        {
            task.Title = newTitle;
            if (_isTemporaryTab)
            {
                _db.UpdateTempTaskTitle(task.Id, newTitle);
            }
            else
            {
                _db.UpdateTaskTitle(task.Id, newTitle);
            }
        }

        task.IsEditing = false;
    }

    private void EditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox editBox) return;

        if (e.Key == Key.Enter)
        {
            CommitEdit(editBox);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && editBox.DataContext is TodoTask task)
        {
            task.IsEditing = false;
            e.Handled = true;
        }
    }

    private void EditBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox editBox)
        {
            CommitEdit(editBox);
        }
    }

    private void DeleteTask_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is TodoTask task)
        {
            if (_isTemporaryTab)
            {
                _db.DeleteTempTask(task.Id);
                _temporaryTasks.Remove(task);
                _db.UpdateTempTaskOrder(_temporaryTasks);
            }
            else
            {
                _db.SoftDeleteTask(task.Id);
                _permanentTasks.Remove(task);
                _db.UpdateTaskOrder(_permanentTasks);
                RemindersChanged?.Invoke(this, EventArgs.Empty);
            }
            UpdateCompletionDisplay();
        }
    }

    public void SyncTaskReminderState(int taskId, bool enabled, DateTime? triggerAt)
    {
        var task = _permanentTasks.FirstOrDefault(t => t.Id == taskId);
        if (task == null) return;
        task.ReminderEnabled = enabled;
        task.ReminderTriggerAt = triggerAt;
    }

    private void ReminderButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not TodoTask task || !task.IsPermanent)
            return;

        e.Handled = true;

        if (e.ClickCount == 2)
        {
            _reminderClickTimer.Stop();
            _pendingReminderTask = null;
            OpenReminderDialog(task);
        }
        else if (e.ClickCount == 1)
        {
            _reminderClickTimer.Stop();
            _pendingReminderTask = task;
            _reminderClickTimer.Start();
        }
    }

    private void ToggleTaskReminder(TodoTask task)
    {
        if (task.ReminderEnabled)
        {
            task.ReminderEnabled = false;
            task.ReminderTriggerAt = null;
        }
        else
        {
            if (task.ReminderMode == ReminderMode.Timer)
            {
                var duration = task.ReminderDurationMinutes > 0 ? task.ReminderDurationMinutes : 30;
                task.ReminderDurationMinutes = duration;
                task.ReminderTriggerAt = DateTime.Now.AddMinutes(duration);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(task.ReminderTime))
                {
                    task.ReminderTime = "09:00";
                }

                ReminderService.TryParseTimeOfDay(task.ReminderTime, out var timeOfDay);
                var todayScheduled = DateTime.Today.Add(timeOfDay);
                task.ReminderLastFiredDate = DateTime.Now >= todayScheduled
                    ? DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : null;
                task.ReminderTriggerAt = null;
            }

            task.ReminderEnabled = true;
        }

        _db.UpdateTaskReminder(
            task.Id,
            task.ReminderEnabled,
            task.ReminderMode,
            task.ReminderTime,
            task.ReminderDurationMinutes,
            task.ReminderTriggerAt,
            task.ReminderLastFiredDate);

        RemindersChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OpenReminderDialog(TodoTask task)
    {
        _isReminderDialogOpen = true;
        try
        {
            var dialog = new ReminderDialog(task);
            if (dialog.ShowDialog() != true) return;

            task.ReminderMode = dialog.SelectedMode;
            task.ReminderTime = dialog.SelectedDailyTime;
            task.ReminderDurationMinutes = Math.Max(1, dialog.SelectedDurationMinutes);

            if (dialog.SelectedMode == ReminderMode.Daily)
            {
                ReminderService.TryParseTimeOfDay(dialog.SelectedDailyTime, out var timeOfDay);
                var todayScheduled = DateTime.Today.Add(timeOfDay);
                task.ReminderLastFiredDate = DateTime.Now >= todayScheduled
                    ? DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : null;
                task.ReminderTriggerAt = null;
            }
            else
            {
                task.ReminderTriggerAt = DateTime.Now.AddMinutes(task.ReminderDurationMinutes);
                task.ReminderLastFiredDate = null;
            }

            task.ReminderEnabled = true;

            _db.UpdateTaskReminder(
                task.Id,
                task.ReminderEnabled,
                task.ReminderMode,
                task.ReminderTime,
                task.ReminderDurationMinutes,
                task.ReminderTriggerAt,
                task.ReminderLastFiredDate);

            RemindersChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _isReminderDialogOpen = false;
        }
    }

    #endregion

    #region Drag-and-Drop Reorder

    private void TaskListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        var item = FindParent<ListBoxItem>(e.OriginalSource as DependencyObject);
        _draggedTask = item?.DataContext as TodoTask;
    }

    private void TaskListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _draggedTask = null;
    }

    private void TaskListBox_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedTask == null || _draggedTask.IsEditing)
            return;

        if (e.OriginalSource is DependencyObject dep && IsInteractiveElement(dep))
            return;

        var currentPos = e.GetPosition(null);
        var diff = _dragStartPoint - currentPos;

        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            DragDrop.DoDragDrop(TaskListBox, _draggedTask, DragDropEffects.Move);
            _draggedTask = null;
        }
    }

    private void TaskListBox_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(TodoTask))) return;

        var droppedTask = e.Data.GetData(typeof(TodoTask)) as TodoTask;
        var targetItem = FindParent<ListBoxItem>(e.OriginalSource as DependencyObject);
        var targetTask = targetItem?.DataContext as TodoTask;

        if (droppedTask == null || targetTask == null || ReferenceEquals(droppedTask, targetTask))
            return;

        var list = ActiveTaskCollection;
        var oldIndex = list.IndexOf(droppedTask);
        var newIndex = list.IndexOf(targetTask);
        if (oldIndex < 0 || newIndex < 0) return;

        list.Move(oldIndex, newIndex);
        if (_isTemporaryTab)
        {
            _db.UpdateTempTaskOrder(_temporaryTasks);
        }
        else
        {
            _db.UpdateTaskOrder(_permanentTasks);
        }
    }

    #endregion

    #region Header & Context Menu Actions

    private void LockButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        if (e.ClickCount == 2)
        {
            _lockClickTimer.Stop();
            ToggleAlwaysOnTop();
        }
        else if (e.ClickCount == 1)
        {
            _lockClickTimer.Stop();
            _lockClickTimer.Start();
        }
    }

    private void ToggleLockMenu_Click(object sender, RoutedEventArgs e) => ToggleLock();

    private void ToggleAlwaysOnTopMenu_Click(object sender, RoutedEventArgs e) => ToggleAlwaysOnTop();

    private void OpenHistory_Click(object sender, RoutedEventArgs e) =>
        OpenHistoryRequested?.Invoke(this, EventArgs.Empty);

    private void OpenSettings_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void FocusNewTask_Click(object sender, RoutedEventArgs e)
    {
        Activate();
        NewTaskTextBox.Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.N && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            NewTaskTextBox.Focus();
            NewTaskTextBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && NewTaskTextBox.IsKeyboardFocusWithin)
        {
            if (!string.IsNullOrEmpty(NewTaskTextBox.Text))
            {
                NewTaskTextBox.Clear();
            }
            else
            {
                Keyboard.ClearFocus();
            }
            e.Handled = true;
        }
    }

    private void HideWidget_Click(object sender, RoutedEventArgs e) => HideToTray();

    #endregion

    #region Visual Tree Helpers

    private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T match) return match;
            child = VisualTreeHelper.GetParent(child);
        }
        return null;
    }

    private static T? FindChild<T>(DependencyObject? parent, string name) where T : FrameworkElement
    {
        if (parent == null) return null;
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T fe && fe.Name == name) return fe;
            var found = FindChild<T>(child, name);
            if (found != null) return found;
        }
        return null;
    }

    #endregion
}
