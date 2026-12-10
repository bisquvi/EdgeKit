using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EdgeKit.Core;
using edgeNotes.Data;
using edgeNotes.Models;
using edgeNotes.Services;

namespace edgeNotes.Views.Modules;

public partial class NotesModuleView : UserControl
{
    private readonly DatabaseService _db;
    private readonly ObservableCollection<TodoTask> _permanentTasks = [];
    private readonly ObservableCollection<TodoTask> _temporaryTasks = [];
    private readonly DispatcherTimer _reminderClickTimer;
    private readonly DispatcherTimer _fireAnimTimer;

    private byte[][]? _fireFrames;
    private int _fireTileSize;
    private int _fireFrameIndex;

    public static readonly DependencyProperty FireStreakSurfaceProperty =
        DependencyProperty.Register(
            nameof(FireStreakSurface),
            typeof(WriteableBitmap),
            typeof(NotesModuleView),
            new PropertyMetadata(null));

    public WriteableBitmap? FireStreakSurface
    {
        get => (WriteableBitmap?)GetValue(FireStreakSurfaceProperty);
        private set => SetValue(FireStreakSurfaceProperty, value);
    }

    private enum NotesTab
    {
        Permanent,
        Temporary,
        Calendar
    }

    private NotesTab _activeTab = NotesTab.Permanent;
    private bool _isTemporaryTab => _activeTab == NotesTab.Temporary;
    private TodoTask? _pendingReminderTask;

    // Calendar state (strictly current year)
    private readonly ObservableCollection<CalendarReminder> _selectedDayReminders = [];
    private int _calYear = DateTime.Today.Year;
    private int _calMonth = DateTime.Today.Month;
    private DateTime _calSelectedDate = DateTime.Today;
    private HashSet<string> _calDatesWithReminders = [];
    private int? _editingCalReminderId;

    // Smooth live drag-and-drop reorder state
    private sealed class DragSlotInfo
    {
        public required int Index { get; init; }
        public required ListBoxItem Container { get; init; }
        public required double OriginTopY { get; init; }
        public required double Height { get; init; }
        public required double SlotHeight { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required TranslateTransform Translate { get; init; }
        public double TargetOffset { get; set; }
        public double OriginCenterY => OriginTopY + (Height / 2.0);
    }

    private Point _dragStartPoint;
    private TodoTask? _draggedTask;
    private bool _isLiveDragging;
    private bool _isSettlingDrop;
    private int _dragOriginalIndex = -1;
    private int _currentDropIndex = -1;
    private List<DragSlotInfo> _dragSlots = [];

    public bool IsReminderDialogOpen { get; private set; }

    public event EventHandler? RemindersChanged;

    private ObservableCollection<TodoTask> ActiveTaskCollection =>
        _isTemporaryTab ? _temporaryTasks : _permanentTasks;

    public NotesModuleView(DatabaseService db)
    {
        InitializeComponent();
        _db = db;
        TaskListBox.ItemsSource = _permanentTasks;
        CalRemindersList.ItemsSource = _selectedDayReminders;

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

        _fireAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(115) };
        _fireAnimTimer.Tick += FireAnimTimer_Tick;

        UpdateDateWatermark();

        SizeChanged += (_, _) => UpdateProgressBar(animate: false);
        IsVisibleChanged += (_, _) => SyncFirePlayback();
        Loaded += (_, _) =>
        {
            UpdateDateWatermark();
            ApplyTabVisuals();
            UpdateProgressBar(animate: false);
            SyncFirePlayback();
        };
    }

    public void StopTimers()
    {
        _reminderClickTimer.Stop();
        _fireAnimTimer.Stop();
        _fireFrames = null;
        FireStreakSurface = null;
    }

    private void UpdateDateWatermark()
    {
        var today = DateTime.Today;
        var culture = Loc.CurrentCulture;
        DateDayNumberText.Text = today.Day.ToString(CultureInfo.InvariantCulture);
        DateMonthNameText.Text = culture.TextInfo.ToTitleCase(today.ToString("MMMM", culture));
        DateDayNameText.Text = culture.TextInfo.ToTitleCase(today.ToString("dddd", culture));
    }

    private void EnsureFireFramesLoaded()
    {
        if (_fireFrames != null && FireStreakSurface != null) return;

        const string uri = "pack://application:,,,/EdgeKit.Module.Notes;component/Assets/fire_streak_sheet.png";
        try
        {
            var streamInfo = Application.GetResourceStream(new Uri(uri, UriKind.Absolute));
            if (streamInfo == null) return;

            using var stream = streamInfo.Stream;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            BitmapSource src = decoder.Frames[0];
            if (src.Format != PixelFormats.Bgra32)
            {
                src = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            }

            var tile = src.PixelHeight;
            var count = tile > 0 ? src.PixelWidth / tile : 0;
            if (count <= 0) return;

            var stride = tile * 4;
            var frames = new byte[count][];
            for (var i = 0; i < count; i++)
            {
                var buf = new byte[tile * stride];
                src.CopyPixels(new Int32Rect(i * tile, 0, tile, tile), buf, stride, 0);
                frames[i] = buf;
            }

            _fireTileSize = tile;
            _fireFrames = frames;
            _fireFrameIndex = 0;

            if (FireStreakSurface == null || FireStreakSurface.PixelWidth != tile)
            {
                FireStreakSurface = new WriteableBitmap(tile, tile, 96, 96, PixelFormats.Bgra32, null);
            }
        }
        catch
        {
            // Keep UI resilient
        }
    }

    private void SyncFirePlayback()
    {
        var hasActiveFlame = IsVisible
                             && _activeTab == NotesTab.Permanent
                             && _permanentTasks.Any(t => t.IsCompleted);

        if (!hasActiveFlame)
        {
            _fireAnimTimer.Stop();
            return;
        }

        EnsureFireFramesLoaded();
        if (_fireFrames == null || _fireFrames.Length == 0 || FireStreakSurface == null)
        {
            _fireAnimTimer.Stop();
            return;
        }

        RenderFireFrame(_fireFrameIndex % _fireFrames.Length);
        if (!_fireAnimTimer.IsEnabled)
        {
            _fireAnimTimer.Start();
        }
    }

    private void FireAnimTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible
            || _activeTab != NotesTab.Permanent
            || _fireFrames == null
            || _fireFrames.Length == 0
            || FireStreakSurface == null
            || !_permanentTasks.Any(t => t.IsCompleted))
        {
            _fireAnimTimer.Stop();
            return;
        }

        _fireFrameIndex = (_fireFrameIndex + 1) % _fireFrames.Length;
        RenderFireFrame(_fireFrameIndex);
    }

    private void RenderFireFrame(int index)
    {
        var surface = FireStreakSurface;
        if (surface == null || _fireFrames == null || index < 0 || index >= _fireFrames.Length)
            return;

        var stride = _fireTileSize * 4;
        surface.WritePixels(new Int32Rect(0, 0, _fireTileSize, _fireTileSize), _fireFrames[index], stride, 0);
    }

    private static void PlayStreakIgniteAnimation(FrameworkElement checkBox)
    {
        var container = FindParent<ListBoxItem>(checkBox);
        var badge = FindChild<StackPanel>(container, "StreakBadge");
        if (badge?.RenderTransform is not ScaleTransform scale) return;

        var pop = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(360)
        };
        pop.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.35, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(
            1.35,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(170)),
            new BackEase { Amplitude = 0.55, EasingMode = EasingMode.EaseOut }));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(
            1.0,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    public void ReloadTasks()
    {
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

        UpdateDateWatermark();
        ApplyTabVisuals();
        UpdateCompletionDisplay(animateProgress: false);
        SyncFirePlayback();
    }

    public void RefreshLocalizationAndTheme()
    {
        UpdateDateWatermark();
        ApplyTabVisuals();
        UpdateCompletionDisplay(animateProgress: false);
        foreach (var task in _permanentTasks)
        {
            task.RefreshLocalizedProperties();
        }
        if (_activeTab == NotesTab.Calendar)
        {
            RefreshCalendar();
        }
    }

    public void RefreshCalendar()
    {
        var currentYear = DateTime.Today.Year;
        if (_calYear != currentYear)
        {
            _calYear = currentYear;
            _calMonth = DateTime.Today.Month;
            _calSelectedDate = DateTime.Today;
        }

        _calDatesWithReminders = _db.GetCalendarReminderDatesForYear(_calYear);
        RenderCalendarWeekdays();
        RenderCalendarMonth();
        LoadSelectedDayReminders();
    }

    public void SyncTaskReminderState(int taskId, bool enabled, DateTime? triggerAt)
    {
        var task = _permanentTasks.FirstOrDefault(t => t.Id == taskId);
        if (task == null) return;
        task.ReminderEnabled = enabled;
        task.ReminderTriggerAt = triggerAt;
    }

    public void FocusNewTaskInput()
    {
        NewTaskTextBox.Focus();
        NewTaskTextBox.SelectAll();
    }

    public bool HandleEscapeKey()
    {
        if (!NewTaskTextBox.IsKeyboardFocusWithin) return false;
        if (!string.IsNullOrEmpty(NewTaskTextBox.Text))
        {
            NewTaskTextBox.Clear();
        }
        else
        {
            Keyboard.ClearFocus();
        }
        return true;
    }

    private void PermanentTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (_activeTab == NotesTab.Permanent) return;
        ClearCalendarVisualsIfLeaving();
        _activeTab = NotesTab.Permanent;
        TaskListBox.ItemsSource = _permanentTasks;
        ApplyTabVisuals();
        UpdateCompletionDisplay();
    }

    private void TempTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (_activeTab == NotesTab.Temporary) return;
        ClearCalendarVisualsIfLeaving();
        _activeTab = NotesTab.Temporary;
        TaskListBox.ItemsSource = _temporaryTasks;
        ApplyTabVisuals();
        UpdateCompletionDisplay();
    }

    private void ClearCalendarVisualsIfLeaving()
    {
        if (_activeTab != NotesTab.Calendar) return;
        CancelCalendarEditMode();
        CalDaysGrid.Children.Clear();
        CalWeekdaysGrid.Children.Clear();
        _selectedDayReminders.Clear();
        _calDatesWithReminders = [];
    }

    private void CalendarTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (_activeTab == NotesTab.Calendar) return;
        _activeTab = NotesTab.Calendar;
        ApplyTabVisuals();
        RefreshCalendar();
    }

    private void ApplyTabVisuals()
    {
        var accentBg = (Brush)FindResource("AccentBrush");
        var accentFg = (Brush)FindResource("AccentTextBrush");
        var mutedFg = (Brush)FindResource("SecondaryTextBrush");

        PermanentTabBorder.Background = _activeTab == NotesTab.Permanent ? accentBg : Brushes.Transparent;
        PermanentTabText.Foreground = _activeTab == NotesTab.Permanent ? accentFg : mutedFg;
        PermanentTabText.FontWeight = _activeTab == NotesTab.Permanent ? FontWeights.SemiBold : FontWeights.Medium;

        TempTabBorder.Background = _activeTab == NotesTab.Temporary ? accentBg : Brushes.Transparent;
        TempTabText.Foreground = _activeTab == NotesTab.Temporary ? accentFg : mutedFg;
        TempTabText.FontWeight = _activeTab == NotesTab.Temporary ? FontWeights.SemiBold : FontWeights.Medium;

        CalendarTabBorder.Background = _activeTab == NotesTab.Calendar ? accentBg : Brushes.Transparent;
        CalendarTabText.Foreground = _activeTab == NotesTab.Calendar ? accentFg : mutedFg;
        CalendarTabText.FontWeight = _activeTab == NotesTab.Calendar ? FontWeights.SemiBold : FontWeights.Medium;

        var isCalendar = _activeTab == NotesTab.Calendar;
        RatioPanel.Visibility = isCalendar ? Visibility.Collapsed : Visibility.Visible;
        ProgressTrack.Visibility = isCalendar ? Visibility.Collapsed : Visibility.Visible;
        TaskListContainer.Visibility = isCalendar ? Visibility.Collapsed : Visibility.Visible;
        AddTaskFooter.Visibility = isCalendar ? Visibility.Collapsed : Visibility.Visible;
        CalendarViewContainer.Visibility = isCalendar ? Visibility.Visible : Visibility.Collapsed;
        SyncFirePlayback();

        if (_activeTab == NotesTab.Permanent)
        {
            RatioLabelText.Text = Loc.Get("Str_RatioDaily");
            PlaceholderText.Text = Loc.Get("Str_PlaceholderDaily");
            EmptyStateText.Text = Loc.Get("Str_EmptyDaily");
        }
        else if (_activeTab == NotesTab.Temporary)
        {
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

        TempTabText.Text = _temporaryTasks.Count > 0
            ? Loc.Format("Str_TabTemporaryCount", _temporaryTasks.Count)
            : Loc.Get("Str_TabTemporary");

        UpdateProgressBar(animate: animateProgress);
    }

    public void UpdateProgressBar(bool animate = true)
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

    #region Task CRUD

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
                SyncFirePlayback();
                if (task.IsCompleted)
                {
                    PlayStreakIgniteAnimation(cb);
                }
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
                _db.UpdateTempTaskTitle(task.Id, newTitle);
            else
                _db.UpdateTaskTitle(task.Id, newTitle);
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
                SyncFirePlayback();
                RemindersChanged?.Invoke(this, EventArgs.Empty);
            }
            UpdateCompletionDisplay();
        }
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
                    task.ReminderTime = "09:00";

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
        IsReminderDialogOpen = true;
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
            IsReminderDialogOpen = false;
        }
    }

    #endregion

    #region Smooth Live Drag-and-Drop Reorder

    private void TaskListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isSettlingDrop) return;
        if (e.OriginalSource is DependencyObject dep && IsInteractiveElement(dep))
        {
            _draggedTask = null;
            return;
        }

        _dragStartPoint = e.GetPosition(TaskListBox);
        var item = FindParent<ListBoxItem>(e.OriginalSource as DependencyObject);
        var task = item?.DataContext as TodoTask;
        _draggedTask = (task != null && !task.IsEditing) ? task : null;
    }

    private void TaskListBox_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isSettlingDrop) return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (_isLiveDragging)
            {
                FinishLiveDrag(commit: true);
            }
            return;
        }

        if (_draggedTask == null || _draggedTask.IsEditing) return;

        var currentPos = e.GetPosition(TaskListBox);
        var deltaY = currentPos.Y - _dragStartPoint.Y;

        if (!_isLiveDragging)
        {
            if (Math.Abs(deltaY) < 5.0) return;
            if (!StartLiveDrag(_draggedTask))
            {
                _draggedTask = null;
                return;
            }
        }

        UpdateLiveDragPosition(deltaY);
    }

    private void TaskListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isLiveDragging)
        {
            e.Handled = true;
            FinishLiveDrag(commit: true);
        }
        _draggedTask = null;
    }

    private void TaskListBox_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isLiveDragging)
        {
            FinishLiveDrag(commit: true);
        }
    }

    private bool StartLiveDrag(TodoTask task)
    {
        var list = ActiveTaskCollection;
        var origIndex = list.IndexOf(task);
        if (origIndex < 0 || list.Count <= 1) return false;

        var slots = new List<DragSlotInfo>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            if (TaskListBox.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container)
                return false;

            var topLeft = container.TranslatePoint(new Point(0, 0), TaskListBox);
            var scale = new ScaleTransform(1.0, 1.0);
            var translate = new TranslateTransform(0.0, 0.0);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);

            container.RenderTransformOrigin = new Point(0.5, 0.5);
            container.RenderTransform = group;
            Panel.SetZIndex(container, i == origIndex ? 100 : 1);

            slots.Add(new DragSlotInfo
            {
                Index = i,
                Container = container,
                OriginTopY = topLeft.Y,
                Height = container.ActualHeight,
                SlotHeight = container.ActualHeight + 4.0, // matches Margin="0,0,0,4"
                Scale = scale,
                Translate = translate
            });
        }

        _dragSlots = slots;
        _dragOriginalIndex = origIndex;
        _currentDropIndex = origIndex;
        _isLiveDragging = true;

        // Subtle lifted card appearance on the dragged item
        var draggedSlot = _dragSlots[origIndex];
        draggedSlot.Container.Opacity = 0.95;
        draggedSlot.Scale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1.02, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        draggedSlot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1.02, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        var border = FindChild<Border>(draggedSlot.Container, "ItemBorder");
        if (border != null)
        {
            border.Background = TryFindResource("CardBgBrush") as Brush;
            border.BorderBrush = TryFindResource("AccentBrush") as Brush;
        }

        TaskListBox.CaptureMouse();
        return true;
    }

    private void UpdateLiveDragPosition(double rawDeltaY)
    {
        if (!_isLiveDragging || _dragSlots.Count == 0) return;

        var dragged = _dragSlots[_dragOriginalIndex];
        var minDelta = _dragSlots[0].OriginTopY - dragged.OriginTopY - 4;
        var last = _dragSlots[^1];
        var maxDelta = (last.OriginTopY + last.Height) - (dragged.OriginTopY + dragged.Height) + 4;
        var clampedDelta = Math.Clamp(rawDeltaY, minDelta, maxDelta);

        // Dragged card follows the cursor directly in real time (gliding right over siblings)
        dragged.Translate.BeginAnimation(TranslateTransform.YProperty, null);
        dragged.Translate.Y = clampedDelta;

        var draggedCenterY = dragged.OriginCenterY + clampedDelta;
        var newDropIndex = _dragOriginalIndex;

        if (clampedDelta < 0)
        {
            for (var i = 0; i < _dragOriginalIndex; i++)
            {
                if (draggedCenterY < _dragSlots[i].OriginCenterY)
                {
                    newDropIndex = i;
                    break;
                }
            }
        }
        else if (clampedDelta > 0)
        {
            for (var i = _dragSlots.Count - 1; i > _dragOriginalIndex; i--)
            {
                if (draggedCenterY > _dragSlots[i].OriginCenterY)
                {
                    newDropIndex = i;
                    break;
                }
            }
        }

        _currentDropIndex = newDropIndex;

        // Smoothly slide crossed siblings out of the way so the target gap opens fluidly
        var shiftAmount = dragged.SlotHeight;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        for (var i = 0; i < _dragSlots.Count; i++)
        {
            if (i == _dragOriginalIndex) continue;

            double targetOffset = 0.0;
            if (i >= _currentDropIndex && i < _dragOriginalIndex)
            {
                targetOffset = shiftAmount;
            }
            else if (i <= _currentDropIndex && i > _dragOriginalIndex)
            {
                targetOffset = -shiftAmount;
            }

            var sibling = _dragSlots[i];
            if (Math.Abs(sibling.TargetOffset - targetOffset) > 0.5)
            {
                sibling.TargetOffset = targetOffset;
                sibling.Translate.BeginAnimation(
                    TranslateTransform.YProperty,
                    new DoubleAnimation(targetOffset, TimeSpan.FromMilliseconds(165)) { EasingFunction = ease });
            }
        }
    }

    private void FinishLiveDrag(bool commit)
    {
        if (!_isLiveDragging) return;
        _isLiveDragging = false;
        _isSettlingDrop = true;

        if (ReferenceEquals(Mouse.Captured, TaskListBox))
        {
            TaskListBox.ReleaseMouseCapture();
        }

        var fromIndex = _dragOriginalIndex;
        var toIndex = commit ? _currentDropIndex : _dragOriginalIndex;
        var slots = _dragSlots;

        if (slots.Count == 0 || fromIndex < 0 || fromIndex >= slots.Count)
        {
            ResetDragVisuals(slots);
            _isSettlingDrop = false;
            return;
        }

        // Compute exact Y offset where the opened target slot sits
        double landingTopY = slots[fromIndex].OriginTopY;
        if (toIndex < fromIndex)
        {
            landingTopY = slots[toIndex].OriginTopY;
        }
        else if (toIndex > fromIndex)
        {
            var sumBelow = 0.0;
            for (var i = fromIndex + 1; i <= toIndex; i++)
                sumBelow += slots[i].SlotHeight;
            landingTopY = slots[fromIndex].OriginTopY + sumBelow;
        }

        var dragged = slots[fromIndex];
        var targetY = landingTopY - dragged.OriginTopY;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        dragged.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
        dragged.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });

        var settleAnim = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(125)) { EasingFunction = ease };
        settleAnim.Completed += (_, _) =>
        {
            ResetDragVisuals(slots);

            if (commit && fromIndex != toIndex)
            {
                var list = ActiveTaskCollection;
                if (fromIndex >= 0 && fromIndex < list.Count && toIndex >= 0 && toIndex < list.Count)
                {
                    list.Move(fromIndex, toIndex);
                    if (_isTemporaryTab)
                        _db.UpdateTempTaskOrder(_temporaryTasks);
                    else
                        _db.UpdateTaskOrder(_permanentTasks);
                }
            }

            _dragSlots = [];
            _dragOriginalIndex = -1;
            _currentDropIndex = -1;
            _isSettlingDrop = false;
        };

        dragged.Translate.BeginAnimation(TranslateTransform.YProperty, settleAnim);
    }

    private static void ResetDragVisuals(List<DragSlotInfo> slots)
    {
        foreach (var s in slots)
        {
            s.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            s.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            s.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            s.Container.RenderTransform = null;
            s.Container.Opacity = 1.0;
            Panel.SetZIndex(s.Container, 0);

            var border = FindChild<Border>(s.Container, "ItemBorder");
            if (border != null)
            {
                border.ClearValue(Border.BackgroundProperty);
                border.BorderBrush = Brushes.Transparent;
            }
        }
    }

    #region Minimalist Current-Year Calendar

    private void RenderCalendarWeekdays()
    {
        CalWeekdaysGrid.Children.Clear();
        var muted = TryFindResource("MutedTextBrush") as Brush ?? Brushes.Gray;
        var days = Loc.CurrentLanguage == AppLanguage.English
            ? new[] { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" }
            : new[] { "Pt", "Sa", "Ça", "Pe", "Cu", "Ct", "Pz" };

        foreach (var d in days)
        {
            CalWeekdaysGrid.Children.Add(new TextBlock
            {
                Text = d,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = muted
            });
        }
    }

    private void RenderCalendarMonth()
    {
        var firstDay = new DateTime(_calYear, _calMonth, 1);
        CalMonthTitleText.Text = firstDay.ToString("MMMM yyyy", Loc.CurrentCulture);
        CalPrevMonthBtn.IsEnabled = _calMonth > 1;
        CalNextMonthBtn.IsEnabled = _calMonth < 12;

        CalDaysGrid.Children.Clear();

        // Monday = 0 .. Sunday = 6
        var startOffset = ((int)firstDay.DayOfWeek + 6) % 7;
        var daysInMonth = DateTime.DaysInMonth(_calYear, _calMonth);
        var totalCells = (startOffset + daysInMonth) <= 35 ? 35 : 42;
        CalDaysGrid.Rows = totalCells / 7;
        var today = DateTime.Today;

        var primaryBrush = TryFindResource("PrimaryTextBrush") as Brush ?? Brushes.Black;
        var mutedBrush = TryFindResource("MutedTextBrush") as Brush ?? Brushes.Gray;
        var accentBrush = TryFindResource("AccentBrush") as Brush ?? Brushes.Orange;
        var accentTextBrush = TryFindResource("AccentTextBrush") as Brush ?? Brushes.Black;
        var hoverBrush = TryFindResource("HoverBgBrush") as Brush ?? Brushes.LightGray;

        for (var cell = 0; cell < totalCells; cell++)
        {
            var dayNum = cell - startOffset + 1;
            if (dayNum < 1 || dayNum > daysInMonth)
            {
                CalDaysGrid.Children.Add(new Grid { Height = 20 });
                continue;
            }

            var date = new DateTime(_calYear, _calMonth, dayNum);
            var dateKey = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var isSelected = date.Date == _calSelectedDate.Date;
            var isToday = date.Date == today;
            var hasReminder = _calDatesWithReminders.Contains(dateKey);

            var tile = new Border
            {
                Height = 20,
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = isSelected ? accentBrush : Brushes.Transparent,
                BorderBrush = (!isSelected && isToday) ? accentBrush : Brushes.Transparent,
                BorderThickness = (!isSelected && isToday) ? new Thickness(1.2) : new Thickness(0),
                Tag = date
            };

            var content = new Grid();
            content.Children.Add(new TextBlock
            {
                Text = dayNum.ToString(),
                FontSize = 10.5,
                FontWeight = (isSelected || isToday) ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = hasReminder ? new Thickness(0, 0, 0, 2) : new Thickness(0),
                Foreground = isSelected
                    ? accentTextBrush
                    : (date < today ? mutedBrush : primaryBrush)
            });

            if (hasReminder)
            {
                content.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 3.5,
                    Height = 3.5,
                    Fill = isSelected ? accentTextBrush : accentBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 1)
                });
            }

            tile.Child = content;
            tile.MouseEnter += (_, _) =>
            {
                if (!isSelected) tile.Background = hoverBrush;
            };
            tile.MouseLeave += (_, _) =>
            {
                if (!isSelected) tile.Background = Brushes.Transparent;
            };
            tile.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                CancelCalendarEditMode();
                _calSelectedDate = date;
                RenderCalendarMonth();
                LoadSelectedDayReminders();
            };

            CalDaysGrid.Children.Add(tile);
        }
    }

    private void LoadSelectedDayReminders()
    {
        CalSelectedDateText.Text = _calSelectedDate.ToString("d MMMM, dddd", Loc.CurrentCulture);
        var key = _calSelectedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        _selectedDayReminders.Clear();
        foreach (var item in _db.GetCalendarRemindersForDate(key))
        {
            _selectedDayReminders.Add(item);
        }

        CalEmptyText.Visibility = _selectedDayReminders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CalPrevMonth_Click(object sender, RoutedEventArgs e)
    {
        if (_calMonth <= 1) return;
        _calMonth--;
        RenderCalendarMonth();
    }

    private void CalNextMonth_Click(object sender, RoutedEventArgs e)
    {
        if (_calMonth >= 12) return;
        _calMonth++;
        RenderCalendarMonth();
    }

    private void CalTitleTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        CalPlaceholderText.Visibility = string.IsNullOrEmpty(CalTitleTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void CalInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddCalendarReminderFromInput();
            e.Handled = true;
        }
    }

    private void AddCalReminder_Click(object sender, RoutedEventArgs e) => AddCalendarReminderFromInput();

    private void AddCalendarReminderFromInput()
    {
        var title = CalTitleTextBox.Text.Trim();
        if (string.IsNullOrEmpty(title)) return;

        var rawTime = CalTimeTextBox.Text.Trim();
        if (!TryNormalizeTime(rawTime, out var normalizedTime))
        {
            CalTimeTextBox.Focus();
            CalTimeTextBox.SelectAll();
            return;
        }

        var dateKey = _calSelectedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (_editingCalReminderId.HasValue)
        {
            _db.UpdateCalendarReminder(_editingCalReminderId.Value, normalizedTime, title);
            CancelCalendarEditMode();
        }
        else
        {
            _db.AddCalendarReminder(dateKey, normalizedTime, title);
            CalTimeTextBox.Text = normalizedTime;
            CalTitleTextBox.Clear();
        }

        _calDatesWithReminders.Add(dateKey);
        RenderCalendarMonth();
        LoadSelectedDayReminders();
        RemindersChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EditCalReminder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is CalendarReminder item)
        {
            _editingCalReminderId = item.Id;
            CalTimeTextBox.Text = item.Time;
            CalTitleTextBox.Text = item.Title;
            CalEditModeBadge.Visibility = Visibility.Visible;
            CalCancelEditButton.Visibility = Visibility.Visible;
            CalSubmitButton.Content = "✓";
            CalTitleTextBox.Focus();
            CalTitleTextBox.SelectAll();
        }
    }

    private void CancelEditCalReminder_Click(object sender, RoutedEventArgs e)
    {
        CancelCalendarEditMode();
    }

    private void CancelCalendarEditMode()
    {
        _editingCalReminderId = null;
        CalEditModeBadge.Visibility = Visibility.Collapsed;
        CalCancelEditButton.Visibility = Visibility.Collapsed;
        CalSubmitButton.Content = "+";
        CalTitleTextBox.Clear();
    }

    private void DeleteCalReminder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is CalendarReminder item)
        {
            if (_editingCalReminderId == item.Id)
            {
                CancelCalendarEditMode();
            }
            _db.DeleteCalendarReminder(item.Id);
            _calDatesWithReminders = _db.GetCalendarReminderDatesForYear(_calYear);
            RenderCalendarMonth();
            LoadSelectedDayReminders();
            RemindersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool TryNormalizeTime(string input, out string normalized)
    {
        normalized = "09:00";
        if (string.IsNullOrWhiteSpace(input)) return false;

        var parts = input.Split(':', '.');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m)) return false;
        if (h < 0 || h > 23 || m < 0 || m > 59) return false;

        normalized = $"{h:00}:{m:00}";
        return true;
    }

    #endregion

    private static bool IsInteractiveElement(DependencyObject? dep)
    {
        while (dep != null)
        {
            if (dep is ButtonBase or TextBox or ScrollBar or Thumb)
                return true;
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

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
