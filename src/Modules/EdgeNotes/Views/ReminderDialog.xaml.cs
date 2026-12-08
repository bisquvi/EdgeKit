using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EdgeKit.Core;
using edgeNotes.Models;
using edgeNotes.Services;

namespace edgeNotes.Views;

public partial class ReminderDialog : Window
{
    private readonly string _taskTitle;
    private bool _isInitializing = true;

    public ReminderMode SelectedMode { get; private set; }
    public string SelectedDailyTime { get; private set; } = "09:00";
    public int SelectedDurationMinutes { get; private set; } = 30;

    public ReminderDialog(TodoTask task)
    {
        InitializeComponent();

        _taskTitle = task.Title;
        TaskTitleText.Text = task.Title;

        for (var h = 0; h < 24; h++)
        {
            DailyHourCombo.Items.Add(h.ToString("D2"));
            TimerHourCombo.Items.Add(h.ToString());
        }

        for (var m = 0; m < 60; m++)
        {
            DailyMinuteCombo.Items.Add(m.ToString("D2"));
            TimerMinuteCombo.Items.Add(m.ToString());
        }

        // Load existing daily time (default 09:00)
        if (ReminderService.TryParseTimeOfDay(task.ReminderTime, out var timeOfDay))
        {
            DailyHourCombo.SelectedIndex = Math.Clamp(timeOfDay.Hours, 0, 23);
            DailyMinuteCombo.SelectedIndex = Math.Clamp(timeOfDay.Minutes, 0, 59);
        }
        else
        {
            DailyHourCombo.SelectedIndex = 9;
            DailyMinuteCombo.SelectedIndex = 0;
        }

        // Load existing timer duration (default 30 min)
        var totalMins = Math.Clamp(task.ReminderDurationMinutes > 0 ? task.ReminderDurationMinutes : 30, 1, 23 * 60 + 59);
        TimerHourCombo.SelectedIndex = totalMins / 60;
        TimerMinuteCombo.SelectedIndex = totalMins % 60;

        SelectedMode = task.ReminderMode;
        _isInitializing = false;

        ApplyModeVisuals();
        UpdatePreviews();
    }

    private void DailyModeTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (SelectedMode == ReminderMode.Daily) return;
        SelectedMode = ReminderMode.Daily;
        ApplyModeVisuals();
        UpdatePreviews();
    }

    private void TimerModeTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (SelectedMode == ReminderMode.Timer) return;
        SelectedMode = ReminderMode.Timer;
        ApplyModeVisuals();
        UpdatePreviews();
    }

    private void ApplyModeVisuals()
    {
        var accentBg = (Brush)FindResource("AccentBrush");
        var accentFg = (Brush)FindResource("AccentTextBrush");
        var mutedFg = (Brush)FindResource("SecondaryTextBrush");

        if (SelectedMode == ReminderMode.Daily)
        {
            DailyModeTab.Background = accentBg;
            DailyModeTabText.Foreground = accentFg;
            DailyModeTabText.FontWeight = FontWeights.SemiBold;

            TimerModeTab.Background = Brushes.Transparent;
            TimerModeTabText.Foreground = mutedFg;
            TimerModeTabText.FontWeight = FontWeights.Medium;

            DailyPanel.Visibility = Visibility.Visible;
            TimerPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            TimerModeTab.Background = accentBg;
            TimerModeTabText.Foreground = accentFg;
            TimerModeTabText.FontWeight = FontWeights.SemiBold;

            DailyModeTab.Background = Brushes.Transparent;
            DailyModeTabText.Foreground = mutedFg;
            DailyModeTabText.FontWeight = FontWeights.Medium;

            DailyPanel.Visibility = Visibility.Collapsed;
            TimerPanel.Visibility = Visibility.Visible;
        }
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out var minutes)) return;

        _isInitializing = true;
        TimerHourCombo.SelectedIndex = Math.Clamp(minutes / 60, 0, 23);
        TimerMinuteCombo.SelectedIndex = Math.Clamp(minutes % 60, 0, 59);
        _isInitializing = false;

        UpdatePreviews();
    }

    private void Input_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        UpdatePreviews();
    }

    private void UpdatePreviews()
    {
        var dailyHour = Math.Max(0, DailyHourCombo.SelectedIndex);
        var dailyMinute = Math.Max(0, DailyMinuteCombo.SelectedIndex);
        var timeStr = $"{dailyHour:D2}:{dailyMinute:D2}";
        DailyPreviewText.Text = Loc.Format("Str_ReminderDailyPreview", timeStr, _taskTitle);

        var timerHours = Math.Max(0, TimerHourCombo.SelectedIndex);
        var timerMinutes = Math.Max(0, TimerMinuteCombo.SelectedIndex);
        var totalMinutes = timerHours * 60 + timerMinutes;

        if (totalMinutes <= 0)
        {
            TimerPreviewText.Text = Loc.Get("Str_ReminderTimerInvalid");
            SaveButton.IsEnabled = SelectedMode == ReminderMode.Daily;
        }
        else
        {
            var targetTime = DateTime.Now.AddMinutes(totalMinutes);
            var durationLabel = TodoTask.FormatDuration(totalMinutes);
            TimerPreviewText.Text = Loc.Format("Str_ReminderTimerPreview", durationLabel, targetTime.ToString("HH:mm"), _taskTitle);
            SaveButton.IsEnabled = true;
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var dailyHour = Math.Max(0, DailyHourCombo.SelectedIndex);
        var dailyMinute = Math.Max(0, DailyMinuteCombo.SelectedIndex);
        SelectedDailyTime = $"{dailyHour:D2}:{dailyMinute:D2}";

        var timerHours = Math.Max(0, TimerHourCombo.SelectedIndex);
        var timerMinutes = Math.Max(0, TimerMinuteCombo.SelectedIndex);
        SelectedDurationMinutes = timerHours * 60 + timerMinutes;

        if (SelectedMode == ReminderMode.Timer && SelectedDurationMinutes <= 0)
        {
            return;
        }

        DialogResult = true;
    }
}
