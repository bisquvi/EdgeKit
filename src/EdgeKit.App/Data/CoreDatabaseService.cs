using System.Globalization;
using System.IO;
using System.Text.Json;
using EdgeKit.Core;
using edgeNotes.Models;
using Microsoft.Data.Sqlite;

namespace edgeNotes.Data;

/// <summary>
/// Manages core EdgeKit settings and legacy database migration inside %LocalAppData%\edgeKit\edgekit.db.
/// Individual modules (e.g. edgeNotes) manage their own domain tables in the same SQLite file.
/// </summary>
public sealed class CoreDatabaseService
{
    private readonly string _connectionString;
    private readonly object _syncLock = new();

    public string DatabaseDirectory { get; }
    public string DatabasePath { get; }

    public CoreDatabaseService()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        DatabaseDirectory = EdgeKitPaths.DataDirectory;

        Directory.CreateDirectory(DatabaseDirectory);
        DatabasePath = EdgeKitPaths.DatabasePath;

        MigrateLegacyDatabaseIfNeeded(localAppData);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        InitializeDatabase();
    }

    private void MigrateLegacyDatabaseIfNeeded(string localAppData)
    {
        if (File.Exists(DatabasePath)) return;

        var candidates = new[]
        {
            Path.Combine(localAppData, "edgeNotes", "edgenotes.db"),
            Path.Combine(localAppData, "DailyWidget", "dailywidget.db")
        };

        var legacyDb = candidates.FirstOrDefault(File.Exists);
        if (legacyDb == null) return;

        try
        {
            File.Copy(legacyDb, DatabasePath, overwrite: false);

            var legacyWal = legacyDb + "-wal";
            if (File.Exists(legacyWal))
                File.Copy(legacyWal, DatabasePath + "-wal", overwrite: true);

            var legacyShm = legacyDb + "-shm";
            if (File.Exists(legacyShm))
                File.Copy(legacyShm, DatabasePath + "-shm", overwrite: true);
        }
        catch
        {
            // Ignore migration errors and fall back to fresh DB initialization
        }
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

                CREATE TABLE IF NOT EXISTS AppSettings (
                    Key TEXT PRIMARY KEY,
                    Value TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public string? GetSetting(string key)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            return GetSettingRaw(conn, key);
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            SetSettingRaw(conn, key, value);
        }
    }

    public AppSettings LoadSettings()
    {
        lock (_syncLock)
        {
            var settings = new AppSettings();
            using var conn = OpenConnection();

            if (double.TryParse(GetSettingRaw(conn, "WindowLeft"), NumberStyles.Float, CultureInfo.InvariantCulture, out var left))
                settings.WindowLeft = left;
            if (double.TryParse(GetSettingRaw(conn, "WindowTop"), NumberStyles.Float, CultureInfo.InvariantCulture, out var top))
                settings.WindowTop = top;
            if (double.TryParse(GetSettingRaw(conn, "WindowWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out var width))
                settings.WindowWidth = Math.Clamp(width, 240, 700);
            if (double.TryParse(GetSettingRaw(conn, "WindowHeight"), NumberStyles.Float, CultureInfo.InvariantCulture, out var height))
                settings.WindowHeight = Math.Clamp(height, 220, 1000);
            if (double.TryParse(GetSettingRaw(conn, "Opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out var opacity))
                settings.Opacity = Math.Clamp(opacity, 0.30, 1.0);
            if (Enum.TryParse<AppTheme>(GetSettingRaw(conn, "Theme"), out var theme))
                settings.Theme = theme;
            if (Enum.TryParse<BackdropEffect>(GetSettingRaw(conn, "Backdrop"), out var backdrop))
                settings.Backdrop = backdrop;
            if (Enum.TryParse<AppLanguage>(GetSettingRaw(conn, "Language"), out var language))
                settings.Language = language;
            if (bool.TryParse(GetSettingRaw(conn, "IsLocked"), out var isLocked))
                settings.IsLocked = isLocked;
            if (bool.TryParse(GetSettingRaw(conn, "IsAlwaysOnTop"), out var isAlwaysOnTop))
                settings.IsAlwaysOnTop = isAlwaysOnTop;
            if (bool.TryParse(GetSettingRaw(conn, "StartWithWindows"), out var startWithWindows))
                settings.StartWithWindows = startWithWindows;
            if (bool.TryParse(GetSettingRaw(conn, "UseUnifiedModuleTheme"), out var useUnified))
                settings.UseUnifiedModuleTheme = useUnified;

            // Load generic module states (or migrate from legacy EnableNotes/EnablePomodoro/EnableMedia keys)
            var moduleStatesJson = GetSettingRaw(conn, "ModuleEnabledStatesJson");
            if (!string.IsNullOrWhiteSpace(moduleStatesJson))
            {
                try
                {
                    var dict = JsonSerializer.Deserialize<Dictionary<string, bool>>(moduleStatesJson);
                    if (dict != null)
                    {
                        settings.ModuleEnabledStates = new Dictionary<string, bool>(dict, StringComparer.OrdinalIgnoreCase);
                    }
                }
                catch
                {
                    // Fall back to defaults
                }
            }
            else
            {
                if (bool.TryParse(GetSettingRaw(conn, "EnableNotes"), out var enNotes))
                    settings.ModuleEnabledStates["edge-notes"] = enNotes;
                if (bool.TryParse(GetSettingRaw(conn, "EnablePomodoro"), out var enPomo))
                    settings.ModuleEnabledStates["edge-pomodoro"] = enPomo;
                if (bool.TryParse(GetSettingRaw(conn, "EnableMedia"), out var enMedia))
                    settings.ModuleEnabledStates["edge-media"] = enMedia;
            }

            var activeId = GetSettingRaw(conn, "ActiveModuleId");
            if (!string.IsNullOrWhiteSpace(activeId))
            {
                settings.ActiveModuleId = activeId;
            }
            else
            {
                var legacyActive = GetSettingRaw(conn, "ActiveModule");
                if (!string.IsNullOrWhiteSpace(legacyActive))
                {
                    settings.ActiveModuleId = MapLegacyModuleName(legacyActive);
                }
            }

            var unifiedId = GetSettingRaw(conn, "UnifiedThemeModuleId");
            if (!string.IsNullOrWhiteSpace(unifiedId))
            {
                settings.UnifiedThemeModuleId = unifiedId;
            }
            else
            {
                var legacyUnified = GetSettingRaw(conn, "UnifiedThemeModule");
                if (!string.IsNullOrWhiteSpace(legacyUnified))
                {
                    settings.UnifiedThemeModuleId = MapLegacyModuleName(legacyUnified);
                }
            }

            return settings;
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            SetSettingRaw(conn, "WindowLeft", settings.WindowLeft.ToString(CultureInfo.InvariantCulture), tx);
            SetSettingRaw(conn, "WindowTop", settings.WindowTop.ToString(CultureInfo.InvariantCulture), tx);
            SetSettingRaw(conn, "WindowWidth", settings.WindowWidth.ToString(CultureInfo.InvariantCulture), tx);
            SetSettingRaw(conn, "WindowHeight", settings.WindowHeight.ToString(CultureInfo.InvariantCulture), tx);
            SetSettingRaw(conn, "Opacity", settings.Opacity.ToString(CultureInfo.InvariantCulture), tx);
            SetSettingRaw(conn, "Theme", settings.Theme.ToString(), tx);
            SetSettingRaw(conn, "Backdrop", settings.Backdrop.ToString(), tx);
            SetSettingRaw(conn, "Language", settings.Language.ToString(), tx);
            SetSettingRaw(conn, "IsLocked", settings.IsLocked.ToString(), tx);
            SetSettingRaw(conn, "IsAlwaysOnTop", settings.IsAlwaysOnTop.ToString(), tx);
            SetSettingRaw(conn, "StartWithWindows", settings.StartWithWindows.ToString(), tx);
            SetSettingRaw(conn, "UseUnifiedModuleTheme", settings.UseUnifiedModuleTheme.ToString(), tx);
            SetSettingRaw(conn, "ActiveModuleId", settings.ActiveModuleId, tx);
            SetSettingRaw(conn, "UnifiedThemeModuleId", settings.UnifiedThemeModuleId, tx);
            SetSettingRaw(conn, "ModuleEnabledStatesJson", JsonSerializer.Serialize(settings.ModuleEnabledStates), tx);

            tx.Commit();
        }
    }

    private static string MapLegacyModuleName(string legacy) => legacy switch
    {
        "Pomodoro" => "edge-pomodoro",
        "Media" => "edge-media",
        _ => "edge-notes"
    };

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
}
