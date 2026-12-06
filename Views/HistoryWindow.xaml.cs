using System.Windows;
using System.Windows.Controls;
using edgeNotes.Data;
using edgeNotes.Models;
using edgeNotes.Services;
using Microsoft.Win32;

namespace edgeNotes.Views;

public partial class HistoryWindow : Window
{
    private readonly DatabaseService _db;
    private bool _isInitializing = true;
    private List<HistoryRecord> _currentRecords = [];
    private List<TaskStatistics> _currentStats = [];

    public HistoryWindow(DatabaseService db)
    {
        InitializeComponent();
        _db = db;

        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;

        ApplyColumnHeaders();
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);
        EndDatePicker.SelectedDate = DateTime.Today;

        TaskFilterComboBox.ItemsSource = _db.GetAllTasksForFilter();
        TaskFilterComboBox.SelectedIndex = 0;

        _isInitializing = false;
        RefreshData();
    }

    public void RefreshLocalization()
    {
        ApplyColumnHeaders();

        _isInitializing = true;
        var selectedTaskId = (TaskFilterComboBox.SelectedItem as TaskFilterItem)?.TaskId;
        var items = _db.GetAllTasksForFilter();
        TaskFilterComboBox.ItemsSource = items;
        var matchIndex = items.FindIndex(i => i.TaskId == selectedTaskId);
        TaskFilterComboBox.SelectedIndex = matchIndex >= 0 ? matchIndex : 0;
        _isInitializing = false;

        RefreshData();
    }

    private void ApplyColumnHeaders()
    {
        ColTask.Header = Loc.Get("Str_ColTask", "Task");
        ColCompletions.Header = Loc.Get("Str_ColTotalCompletions", "Total Completions");
        ColTrackedDays.Header = Loc.Get("Str_ColTrackedDays", "Tracked Days");
        ColRate.Header = Loc.Get("Str_ColRate", "Rate");
        ColStreak.Header = Loc.Get("Str_ColStreak", "Current Streak");
    }

    private void RefreshData()
    {
        if (_isInitializing) return;

        var start = StartDatePicker.SelectedDate;
        var end = EndDatePicker.SelectedDate;
        var selectedTask = TaskFilterComboBox.SelectedItem as TaskFilterItem;
        var taskId = selectedTask?.TaskId;

        // Single query for filtered history; reused for grouping and statistics
        _currentRecords = _db.GetHistory(start, end, taskId);
        _currentStats = _db.GetTaskStatistics(_currentRecords, taskId);
        var grouped = DatabaseService.GroupHistoryRecords(_currentRecords);

        HistoryGroupsControl.ItemsSource = grouped;
        EmptyHistoryText.Visibility = grouped.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        StatsDataGrid.ItemsSource = _currentStats;

        var totalDone = _currentRecords.Count(r => r.IsCompleted);
        var totalAll = _currentRecords.Count;
        var pct = totalAll > 0 ? Math.Round((double)totalDone / totalAll * 100, 1) : 0;
        SummaryTextBlock.Text = Loc.Format("Str_HistorySummaryFormat", grouped.Count, totalDone, totalAll, pct);
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => RefreshData();

    private void Preset30Days_Click(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);
        EndDatePicker.SelectedDate = DateTime.Today;
        _isInitializing = false;
        RefreshData();
    }

    private void PresetAll_Click(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;
        StartDatePicker.SelectedDate = null;
        EndDatePicker.SelectedDate = null;
        _isInitializing = false;
        RefreshData();
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = Loc.Get("Str_ExportCsvTitle", "Export History to CSV"),
            Filter = Loc.Get("Str_ExportCsvFilter", "CSV File (*.csv)|*.csv"),
            FileName = $"edgeNotes_History_{DateTime.Today:yyyy-MM-dd}.csv"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                DatabaseService.ExportHistoryToCsv(dialog.FileName, _currentRecords);
                MessageBox.Show(this,
                    Loc.Get("Str_ExportCsvSuccess", "CSV file saved successfully."),
                    Loc.Get("Str_ExportTitle", "Export"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    Loc.Format("Str_ExportError", ex.Message),
                    Loc.Get("Str_Error", "Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = Loc.Get("Str_ExportJsonTitle", "Export History to JSON"),
            Filter = Loc.Get("Str_ExportJsonFilter", "JSON File (*.json)|*.json"),
            FileName = $"edgeNotes_History_{DateTime.Today:yyyy-MM-dd}.json"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                DatabaseService.ExportHistoryToJson(dialog.FileName, _currentRecords, _currentStats);
                MessageBox.Show(this,
                    Loc.Get("Str_ExportJsonSuccess", "JSON file saved successfully."),
                    Loc.Get("Str_ExportTitle", "Export"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    Loc.Format("Str_ExportError", ex.Message),
                    Loc.Get("Str_Error", "Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }
}
