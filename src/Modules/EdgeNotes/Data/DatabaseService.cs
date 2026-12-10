using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using EdgeKit.Core;
using edgeNotes.Models;
using Microsoft.Data.Sqlite;

namespace edgeNotes.Data;

public sealed class DatabaseService
{
    private const string DateFormat = "yyyy-MM-dd";
    private readonly string _connectionString;
    private readonly object _syncLock = new();

    public string DatabaseDirectory { get; }
    public string DatabasePath { get; }

    public DatabaseService(string databasePath)
    {
        DatabasePath = databasePath;
        DatabaseDirectory = Path.GetDirectoryName(databasePath) ?? EdgeKitPaths.DataDirectory;
        Directory.CreateDirectory(DatabaseDirectory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        InitializeDatabase();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void InitializeDatabase()
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS Tasks (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    SortOrder INTEGER NOT NULL DEFAULT 0,
                    IsCompleted INTEGER NOT NULL DEFAULT 0,
                    IsActive INTEGER NOT NULL DEFAULT 1,
                    CreatedAt TEXT NOT NULL,
                    CompletedAt TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS DailyHistory (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Date TEXT NOT NULL,
                    TaskId INTEGER NOT NULL,
                    TaskTitle TEXT NOT NULL,
                    IsCompleted INTEGER NOT NULL,
                    CompletedAt TEXT NULL,
                    UNIQUE(Date, TaskId)
                );

                CREATE INDEX IF NOT EXISTS IX_DailyHistory_Date ON DailyHistory(Date);
                CREATE INDEX IF NOT EXISTS IX_DailyHistory_TaskId ON DailyHistory(TaskId);

                CREATE TABLE IF NOT EXISTS AppSettings (
                    Key TEXT PRIMARY KEY,
                    Value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS TempTasks (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    SortOrder INTEGER NOT NULL DEFAULT 0,
                    IsCompleted INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS CalendarReminders (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Date TEXT NOT NULL,
                    Time TEXT NOT NULL,
                    Title TEXT NOT NULL,
                    IsFired INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_CalendarReminders_Date ON CalendarReminders(Date);
                """;
            cmd.ExecuteNonQuery();

            EnsureReminderColumns(conn);

            // Initialize LastActiveDate if first launch
            var lastDate = GetSettingRaw(conn, "LastActiveDate");
            if (string.IsNullOrEmpty(lastDate))
            {
                SetSettingRaw(conn, "LastActiveDate", DateTime.Today.ToString(DateFormat));
            }
        }
    }

    private static void EnsureReminderColumns(SqliteConnection conn)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA table_info(Tasks);";
            using var reader = pragmaCmd.ExecuteReader();
            while (reader.Read())
            {
                existing.Add(reader.GetString(1));
            }
        }

        var migrations = new (string Column, string Sql)[]
        {
            ("ReminderEnabled", "ALTER TABLE Tasks ADD COLUMN ReminderEnabled INTEGER NOT NULL DEFAULT 0;"),
            ("ReminderMode", "ALTER TABLE Tasks ADD COLUMN ReminderMode INTEGER NOT NULL DEFAULT 0;"),
            ("ReminderTime", "ALTER TABLE Tasks ADD COLUMN ReminderTime TEXT NULL;"),
            ("ReminderDurationMinutes", "ALTER TABLE Tasks ADD COLUMN ReminderDurationMinutes INTEGER NOT NULL DEFAULT 30;"),
            ("ReminderTriggerAt", "ALTER TABLE Tasks ADD COLUMN ReminderTriggerAt TEXT NULL;"),
            ("ReminderLastFiredDate", "ALTER TABLE Tasks ADD COLUMN ReminderLastFiredDate TEXT NULL;")
        };

        foreach (var (col, sql) in migrations)
        {
            if (existing.Contains(col)) continue;
            using var alterCmd = conn.CreateCommand();
            alterCmd.CommandText = sql;
            alterCmd.ExecuteNonQuery();
        }
    }

    #region Daily Reset

    /// <summary>
    /// Checks if the calendar date has advanced since LastActiveDate.
    /// If so, snapshots the previous day's task states into DailyHistory and resets current tasks.
    /// Returns true if a reset occurred.
    /// </summary>
    public bool PerformDailyResetIfNeeded()
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            var todayStr = DateTime.Today.ToString(DateFormat);
            var lastDateStr = GetSettingRaw(conn, "LastActiveDate");

            if (string.IsNullOrEmpty(lastDateStr))
            {
                SetSettingRaw(conn, "LastActiveDate", todayStr);
                return false;
            }

            if (string.CompareOrdinal(lastDateStr, todayStr) >= 0)
            {
                return false;
            }

            using var tx = conn.BeginTransaction();

            // Snapshot all active tasks for LastActiveDate before resetting
            using (var snapshotCmd = conn.CreateCommand())
            {
                snapshotCmd.Transaction = tx;
                snapshotCmd.CommandText = """
                    INSERT OR REPLACE INTO DailyHistory (Date, TaskId, TaskTitle, IsCompleted, CompletedAt)
                    SELECT @lastDate, Id, Title, IsCompleted, CompletedAt
                    FROM Tasks
                    WHERE IsActive = 1;
                    """;
                snapshotCmd.Parameters.AddWithValue("@lastDate", lastDateStr);
                snapshotCmd.ExecuteNonQuery();
            }

            // Reset completion states for the new day
            using (var resetCmd = conn.CreateCommand())
            {
                resetCmd.Transaction = tx;
                resetCmd.CommandText = """
                    UPDATE Tasks
                    SET IsCompleted = 0, CompletedAt = NULL
                    WHERE IsActive = 1;
                    """;
                resetCmd.ExecuteNonQuery();
            }

            // Update LastActiveDate to today
            SetSettingRaw(conn, "LastActiveDate", todayStr, tx);

            tx.Commit();
            return true;
        }
    }

    #endregion

    #region Tasks CRUD & Reorder

    public List<TodoTask> GetActiveTasks()
    {
        lock (_syncLock)
        {
            var tasks = new List<TodoTask>();
            using var conn = OpenConnection();
            var priorStreaks = GetPriorStreaksByTaskId(conn);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Title, SortOrder, IsCompleted, IsActive, CreatedAt, CompletedAt,
                       ReminderEnabled, ReminderMode, ReminderTime, ReminderDurationMinutes,
                       ReminderTriggerAt, ReminderLastFiredDate
                FROM Tasks
                WHERE IsActive = 1
                ORDER BY SortOrder ASC, Id ASC;
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt32(0);
                priorStreaks.TryGetValue(id, out var priorStreak);

                tasks.Add(new TodoTask
                {
                    Id = id,
                    Title = reader.GetString(1),
                    SortOrder = reader.GetInt32(2),
                    IsCompleted = reader.GetInt32(3) == 1,
                    IsActive = reader.GetInt32(4) == 1,
                    IsPermanent = true,
                    PriorStreak = priorStreak,
                    CreatedAt = DateTime.TryParse(reader.GetString(5), out var created) ? created : DateTime.Now,
                    CompletedAt = reader.IsDBNull(6) ? null : DateTime.TryParse(reader.GetString(6), out var comp) ? comp : null,
                    ReminderEnabled = reader.GetInt32(7) == 1,
                    ReminderMode = reader.GetInt32(8) == 1 ? ReminderMode.Timer : ReminderMode.Daily,
                    ReminderTime = reader.IsDBNull(9) ? null : reader.GetString(9),
                    ReminderDurationMinutes = reader.GetInt32(10),
                    ReminderTriggerAt = reader.IsDBNull(11) ? null : DateTime.TryParse(reader.GetString(11), null, DateTimeStyles.RoundtripKind, out var trig) ? trig : null,
                    ReminderLastFiredDate = reader.IsDBNull(12) ? null : reader.GetString(12)
                });
            }

            return tasks;
        }
    }

    private static Dictionary<int, int> GetPriorStreaksByTaskId(SqliteConnection conn)
    {
        var today = DateTime.Today;
        var todayStr = today.ToString(DateFormat);
        var datesByTask = new Dictionary<int, HashSet<string>>();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT TaskId, Date
                FROM DailyHistory
                WHERE IsCompleted = 1 AND Date < @today;
                """;
            cmd.Parameters.AddWithValue("@today", todayStr);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var taskId = reader.GetInt32(0);
                var date = reader.GetString(1);
                if (!datesByTask.TryGetValue(taskId, out var set))
                {
                    set = new HashSet<string>(StringComparer.Ordinal);
                    datesByTask[taskId] = set;
                }
                set.Add(date);
            }
        }

        var streaks = new Dictionary<int, int>(datesByTask.Count);
        foreach (var (taskId, completedDates) in datesByTask)
        {
            var cursor = today.AddDays(-1);
            var streak = 0;
            while (completedDates.Contains(cursor.ToString(DateFormat)))
            {
                streak++;
                cursor = cursor.AddDays(-1);
            }
            if (streak > 0)
            {
                streaks[taskId] = streak;
            }
        }

        return streaks;
    }

    public TodoTask AddTask(string title)
    {
        var trimmed = title.Trim();
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            int nextOrder;
            using (var orderCmd = conn.CreateCommand())
            {
                orderCmd.CommandText = "SELECT COALESCE(MAX(SortOrder), -1) + 1 FROM Tasks WHERE IsActive = 1;";
                nextOrder = Convert.ToInt32(orderCmd.ExecuteScalar());
            }

            var now = DateTime.Now;
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Tasks (Title, SortOrder, IsCompleted, IsActive, CreatedAt)
                VALUES (@title, @sortOrder, 0, 1, @createdAt);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("@title", trimmed);
            cmd.Parameters.AddWithValue("@sortOrder", nextOrder);
            cmd.Parameters.AddWithValue("@createdAt", now.ToString("O"));

            var id = Convert.ToInt32(cmd.ExecuteScalar());
            return new TodoTask
            {
                Id = id,
                Title = trimmed,
                SortOrder = nextOrder,
                IsCompleted = false,
                IsActive = true,
                CreatedAt = now
            };
        }
    }

    public void UpdateTaskTitle(int taskId, string newTitle)
    {
        var trimmed = newTitle.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;

        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE Tasks SET Title = @title WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@title", trimmed);
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetTaskCompleted(int taskId, bool isCompleted)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE Tasks
                SET IsCompleted = @completed, CompletedAt = @completedAt
                WHERE Id = @id;
                """;
            cmd.Parameters.AddWithValue("@completed", isCompleted ? 1 : 0);
            cmd.Parameters.AddWithValue("@completedAt", isCompleted ? DateTime.Now.ToString("O") : DBNull.Value);
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
        }
    }

    public void SoftDeleteTask(int taskId)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE Tasks SET IsActive = 0, ReminderEnabled = 0, ReminderTriggerAt = NULL WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateTaskReminder(
        int taskId,
        bool enabled,
        ReminderMode mode,
        string? time,
        int durationMinutes,
        DateTime? triggerAt,
        string? lastFiredDate)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE Tasks
                SET ReminderEnabled = @enabled,
                    ReminderMode = @mode,
                    ReminderTime = @time,
                    ReminderDurationMinutes = @duration,
                    ReminderTriggerAt = @triggerAt,
                    ReminderLastFiredDate = @lastFiredDate
                WHERE Id = @id;
                """;
            cmd.Parameters.AddWithValue("@enabled", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("@mode", (int)mode);
            cmd.Parameters.AddWithValue("@time", (object?)time ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@duration", Math.Max(1, durationMinutes));
            cmd.Parameters.AddWithValue("@triggerAt", triggerAt.HasValue ? triggerAt.Value.ToString("O") : DBNull.Value);
            cmd.Parameters.AddWithValue("@lastFiredDate", (object?)lastFiredDate ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
        }
    }

    public void MarkDailyReminderFired(int taskId, string firedDate)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE Tasks SET ReminderLastFiredDate = @firedDate WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@firedDate", firedDate);
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
        }
    }

    public void DisableTimerReminder(int taskId)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE Tasks SET ReminderEnabled = 0, ReminderTriggerAt = NULL WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateTaskOrder(IReadOnlyList<TodoTask> orderedTasks)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE Tasks SET SortOrder = @order WHERE Id = @id;";

            var orderParam = cmd.Parameters.Add("@order", SqliteType.Integer);
            var idParam = cmd.Parameters.Add("@id", SqliteType.Integer);

            for (var i = 0; i < orderedTasks.Count; i++)
            {
                orderedTasks[i].SortOrder = i;
                orderParam.Value = i;
                idParam.Value = orderedTasks[i].Id;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    #endregion

    #region Temporary Tasks (No History / No Daily Reset)

    public List<TodoTask> GetTempTasks()
    {
        lock (_syncLock)
        {
            var tasks = new List<TodoTask>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Title, SortOrder, IsCompleted
                FROM TempTasks
                ORDER BY SortOrder ASC, Id ASC;
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                tasks.Add(new TodoTask
                {
                    Id = reader.GetInt32(0),
                    Title = reader.GetString(1),
                    SortOrder = reader.GetInt32(2),
                    IsCompleted = reader.GetInt32(3) == 1,
                    IsActive = true,
                    IsPermanent = false
                });
            }

            return tasks;
        }
    }

    public TodoTask AddTempTask(string title)
    {
        var trimmed = title.Trim();
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            int nextOrder;
            using (var orderCmd = conn.CreateCommand())
            {
                orderCmd.CommandText = "SELECT COALESCE(MAX(SortOrder), -1) + 1 FROM TempTasks;";
                nextOrder = Convert.ToInt32(orderCmd.ExecuteScalar());
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO TempTasks (Title, SortOrder, IsCompleted)
                VALUES (@title, @sortOrder, 0);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("@title", trimmed);
            cmd.Parameters.AddWithValue("@sortOrder", nextOrder);

            var id = Convert.ToInt32(cmd.ExecuteScalar());
            return new TodoTask
            {
                Id = id,
                Title = trimmed,
                SortOrder = nextOrder,
                IsCompleted = false,
                IsActive = true,
                IsPermanent = false
            };
        }
    }

    public void UpdateTempTaskTitle(int taskId, string newTitle)
    {
        var trimmed = newTitle.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;

        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE TempTasks SET Title = @title WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@title", trimmed);
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetTempTaskCompleted(int taskId, bool isCompleted)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE TempTasks SET IsCompleted = @completed WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@completed", isCompleted ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteTempTask(int taskId)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM TempTasks WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateTempTaskOrder(IReadOnlyList<TodoTask> orderedTasks)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE TempTasks SET SortOrder = @order WHERE Id = @id;";

            var orderParam = cmd.Parameters.Add("@order", SqliteType.Integer);
            var idParam = cmd.Parameters.Add("@id", SqliteType.Integer);

            for (var i = 0; i < orderedTasks.Count; i++)
            {
                orderedTasks[i].SortOrder = i;
                orderParam.Value = i;
                idParam.Value = orderedTasks[i].Id;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    #endregion

    #region Calendar Reminders

    public HashSet<string> GetCalendarReminderDatesForYear(int year)
    {
        lock (_syncLock)
        {
            var dates = new HashSet<string>(StringComparer.Ordinal);
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT Date FROM CalendarReminders WHERE Date LIKE @prefix;";
            cmd.Parameters.AddWithValue("@prefix", $"{year:0000}-%");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                dates.Add(reader.GetString(0));
            }
            return dates;
        }
    }

    public List<CalendarReminder> GetCalendarRemindersForDate(string dateKey)
    {
        lock (_syncLock)
        {
            var items = new List<CalendarReminder>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Date, Time, Title, IsFired
                FROM CalendarReminders
                WHERE Date = @date
                ORDER BY Time ASC, Id ASC;
                """;
            cmd.Parameters.AddWithValue("@date", dateKey);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                items.Add(new CalendarReminder
                {
                    Id = reader.GetInt32(0),
                    Date = reader.GetString(1),
                    Time = reader.GetString(2),
                    Title = reader.GetString(3),
                    IsFired = reader.GetInt32(4) == 1
                });
            }
            return items;
        }
    }

    public List<CalendarReminder> GetPendingCalendarReminders()
    {
        lock (_syncLock)
        {
            var items = new List<CalendarReminder>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Date, Time, Title, IsFired
                FROM CalendarReminders
                WHERE IsFired = 0
                ORDER BY Date ASC, Time ASC, Id ASC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                items.Add(new CalendarReminder
                {
                    Id = reader.GetInt32(0),
                    Date = reader.GetString(1),
                    Time = reader.GetString(2),
                    Title = reader.GetString(3),
                    IsFired = false
                });
            }
            return items;
        }
    }

    public CalendarReminder AddCalendarReminder(string dateKey, string time, string title)
    {
        var trimmed = title.Trim();
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO CalendarReminders (Date, Time, Title, IsFired, CreatedAt)
                VALUES (@date, @time, @title, 0, @createdAt);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("@date", dateKey);
            cmd.Parameters.AddWithValue("@time", time);
            cmd.Parameters.AddWithValue("@title", trimmed);
            cmd.Parameters.AddWithValue("@createdAt", DateTime.Now.ToString("O"));
            var id = Convert.ToInt32(cmd.ExecuteScalar());

            return new CalendarReminder
            {
                Id = id,
                Date = dateKey,
                Time = time,
                Title = trimmed,
                IsFired = false
            };
        }
    }

    public void UpdateCalendarReminder(int id, string time, string title)
    {
        var trimmed = title.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;

        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE CalendarReminders
                SET Time = @time, Title = @title, IsFired = 0
                WHERE Id = @id;
                """;
            cmd.Parameters.AddWithValue("@time", time);
            cmd.Parameters.AddWithValue("@title", trimmed);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteCalendarReminder(int id)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM CalendarReminders WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void MarkCalendarReminderFired(int id)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE CalendarReminders SET IsFired = 1 WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }
    }

    #endregion

    #region History & Statistics

    public List<TaskFilterItem> GetAllTasksForFilter()
    {
        lock (_syncLock)
        {
            var items = new List<TaskFilterItem>
            {
                new() { TaskId = null, DisplayName = Loc.Get("Str_FilterAllTasks", "All Tasks") }
            };

            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Title, IsActive
                FROM Tasks
                ORDER BY IsActive DESC, SortOrder ASC, Id ASC;
                """;

            var deletedSuffix = Loc.Get("Str_DeletedSuffix", "(Deleted)");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt32(0);
                var title = reader.GetString(1);
                var isActive = reader.GetInt32(2) == 1;
                items.Add(new TaskFilterItem
                {
                    TaskId = id,
                    DisplayName = isActive ? title : $"{title} {deletedSuffix}"
                });
            }

            return items;
        }
    }

    public List<HistoryRecord> GetHistory(DateTime? startDate, DateTime? endDate, int? taskId)
    {
        lock (_syncLock)
        {
            var records = new List<HistoryRecord>();
            var startStr = startDate?.ToString(DateFormat);
            var endStr = endDate?.ToString(DateFormat);
            var todayStr = DateTime.Today.ToString(DateFormat);

            using var conn = OpenConnection();
            using (var cmd = conn.CreateCommand())
            {
                var sql = new StringBuilder("""
                    SELECT Date, TaskId, TaskTitle, IsCompleted, CompletedAt
                    FROM DailyHistory
                    WHERE 1 = 1
                    """);

                if (startStr != null)
                {
                    sql.Append(" AND Date >= @start");
                    cmd.Parameters.AddWithValue("@start", startStr);
                }

                if (endStr != null)
                {
                    sql.Append(" AND Date <= @end");
                    cmd.Parameters.AddWithValue("@end", endStr);
                }

                if (taskId.HasValue)
                {
                    sql.Append(" AND TaskId = @taskId");
                    cmd.Parameters.AddWithValue("@taskId", taskId.Value);
                }

                sql.Append(" ORDER BY Date DESC, TaskId ASC;");
                cmd.CommandText = sql.ToString();

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    records.Add(new HistoryRecord
                    {
                        Date = reader.GetString(0),
                        TaskId = reader.GetInt32(1),
                        TaskTitle = reader.GetString(2),
                        IsCompleted = reader.GetInt32(3) == 1,
                        CompletedAt = reader.IsDBNull(4) ? null : reader.GetString(4),
                        IsTodayLive = false
                    });
                }
            }

            // Include today's live state if today falls within the filter range and isn't already snapshotted
            var includeToday = (startStr == null || string.CompareOrdinal(todayStr, startStr) >= 0) &&
                               (endStr == null || string.CompareOrdinal(todayStr, endStr) <= 0);

            if (includeToday && records.All(r => r.Date != todayStr))
            {
                using var todayCmd = conn.CreateCommand();
                var sql = "SELECT Id, Title, IsCompleted, CompletedAt FROM Tasks WHERE IsActive = 1";
                if (taskId.HasValue)
                {
                    sql += " AND Id = @taskId";
                    todayCmd.Parameters.AddWithValue("@taskId", taskId.Value);
                }
                sql += " ORDER BY SortOrder ASC, Id ASC;";
                todayCmd.CommandText = sql;

                var todayRecords = new List<HistoryRecord>();
                using var reader = todayCmd.ExecuteReader();
                while (reader.Read())
                {
                    todayRecords.Add(new HistoryRecord
                    {
                        Date = todayStr,
                        TaskId = reader.GetInt32(0),
                        TaskTitle = reader.GetString(1),
                        IsCompleted = reader.GetInt32(2) == 1,
                        CompletedAt = reader.IsDBNull(3) ? null : reader.GetString(3),
                        IsTodayLive = true
                    });
                }

                records.InsertRange(0, todayRecords);
            }

            return records;
        }
    }

    public List<DayHistoryGroup> GetGroupedHistory(DateTime? startDate, DateTime? endDate, int? taskId)
        => GroupHistoryRecords(GetHistory(startDate, endDate, taskId));

    public static List<DayHistoryGroup> GroupHistoryRecords(List<HistoryRecord> records)
    {
        var todayStr = DateTime.Today.ToString(DateFormat);

        return records
            .GroupBy(r => r.Date)
            .OrderByDescending(g => g.Key, StringComparer.Ordinal)
            .Select(g => new DayHistoryGroup
            {
                DateKey = g.Key,
                DateValue = DateTime.TryParseExact(g.Key, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                    ? dt
                    : DateTime.Today,
                IsToday = g.Key == todayStr,
                Records = g.ToList()
            })
            .ToList();
    }

    public List<TaskStatistics> GetTaskStatistics(DateTime? startDate, DateTime? endDate, int? taskIdFilter)
        => GetTaskStatistics(GetHistory(startDate, endDate, taskIdFilter), taskIdFilter);

    public List<TaskStatistics> GetTaskStatistics(List<HistoryRecord> filteredHistory, int? taskIdFilter)
    {
        lock (_syncLock)
        {
            var stats = new List<TaskStatistics>();
            var allHistoryForStreak = GetHistory(null, DateTime.Today, taskIdFilter);

            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            var sql = "SELECT Id, Title, IsActive FROM Tasks";
            if (taskIdFilter.HasValue)
            {
                sql += " WHERE Id = @taskId";
                cmd.Parameters.AddWithValue("@taskId", taskIdFilter.Value);
            }
            sql += " ORDER BY IsActive DESC, SortOrder ASC, Id ASC;";
            cmd.CommandText = sql;

            var tasks = new List<(int Id, string Title, bool IsActive)>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    tasks.Add((reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2) == 1));
                }
            }

            var filteredByTask = filteredHistory.GroupBy(r => r.TaskId).ToDictionary(g => g.Key, g => g.ToList());
            var allByTask = allHistoryForStreak.GroupBy(r => r.TaskId).ToDictionary(g => g.Key, g => g.ToList());

            foreach (var (id, title, isActive) in tasks)
            {
                filteredByTask.TryGetValue(id, out var taskRecords);
                taskRecords ??= [];

                // Skip archived tasks that have no records in the selected range
                if (!isActive && taskRecords.Count == 0) continue;

                allByTask.TryGetValue(id, out var streakRecords);
                var streak = CalculateCurrentStreak(streakRecords ?? []);

                stats.Add(new TaskStatistics
                {
                    TaskId = id,
                    TaskTitle = title,
                    IsActive = isActive,
                    TotalCompletions = taskRecords.Count(r => r.IsCompleted),
                    TotalTrackedDays = taskRecords.Count,
                    CurrentStreak = streak
                });
            }

            return stats;
        }
    }

    private static int CalculateCurrentStreak(List<HistoryRecord> allTaskRecords)
    {
        if (allTaskRecords.Count == 0) return 0;

        var completedDates = new HashSet<string>(
            allTaskRecords.Where(r => r.IsCompleted).Select(r => r.Date),
            StringComparer.Ordinal);

        var today = DateTime.Today;
        var cursor = completedDates.Contains(today.ToString(DateFormat))
            ? today
            : today.AddDays(-1);

        var streak = 0;
        while (completedDates.Contains(cursor.ToString(DateFormat)))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }

        return streak;
    }

    #endregion

    #region Export

    public static void ExportHistoryToCsv(string filePath, IEnumerable<HistoryRecord> records)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Date,TaskId,Task,Status,CompletedAt");

        foreach (var r in records)
        {
            var safeTitle = EscapeCsvField(r.TaskTitle);
            var safeStatus = EscapeCsvField(r.StatusText);
            var completedAt = EscapeCsvField(r.CompletedAt ?? string.Empty);
            sb.AppendLine($"{r.Date},{r.TaskId},{safeTitle},{safeStatus},{completedAt}");
        }

        // UTF-8 with BOM so international characters render properly in Excel
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    /// <summary>
    /// Escapes a CSV field and neutralizes Excel formula injection (DDE / =, +, -, @, tab, CR).
    /// </summary>
    private static string EscapeCsvField(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        var sanitized = value;
        if (sanitized[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            sanitized = "'" + sanitized;
        }
        return $"\"{sanitized.Replace("\"", "\"\"")}\"";
    }

    public static void ExportHistoryToJson(string filePath, IEnumerable<HistoryRecord> records, IEnumerable<TaskStatistics> stats)
    {
        var payload = new
        {
            ExportedAt = DateTime.Now.ToString("O"),
            Statistics = stats,
            History = records
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

        File.WriteAllText(filePath, json, Encoding.UTF8);
    }

    #endregion

    #region Internal Settings Helpers

    private static string? GetSettingRaw(SqliteConnection conn, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Value FROM AppSettings WHERE Key = @key;";
        cmd.Parameters.AddWithValue("@key", key);
        return cmd.ExecuteScalar() as string;
    }

    private static void SetSettingRaw(SqliteConnection conn, string key, string value, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO AppSettings (Key, Value)
            VALUES (@key, @value)
            ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
            """;
        cmd.Parameters.AddWithValue("@key", key);
        cmd.Parameters.AddWithValue("@value", value);
        cmd.ExecuteNonQuery();
    }

    #endregion
}
