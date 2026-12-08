using System.IO;
using Microsoft.Win32;

namespace edgeNotes.Services;

/// <summary>
/// Manages Windows startup registration via HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// Validates executable existence, respects Task Manager StartupApproved state, and keeps the
/// registered path synchronized when the executable is moved.
/// </summary>
public static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string AppValueName = "edgeKit";
    private static readonly string[] LegacyAppValueNames = ["edgeNotes", "DailyWidget"];

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var rawValue = key?.GetValue(AppValueName) as string;
            var registeredPath = NormalizeCommandPath(rawValue);
            if (string.IsNullOrWhiteSpace(registeredPath) || !File.Exists(registeredPath))
            {
                return false;
            }

            if (IsDisabledByTaskManager())
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return false;

            if (enable)
            {
                var exePath = GetCurrentExecutablePath();
                if (string.IsNullOrWhiteSpace(exePath)) return false;

                var expectedValue = $"\"{exePath}\"";
                key.SetValue(AppValueName, expectedValue, RegistryValueKind.String);
                foreach (var legacy in LegacyAppValueNames)
                    key.DeleteValue(legacy, throwOnMissingValue: false);

                // Clear any previous "Disabled" override in Task Manager StartupApproved
                ClearTaskManagerDisabledOverride();

                var actualValue = key.GetValue(AppValueName) as string;
                return string.Equals(actualValue, expectedValue, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
                foreach (var legacy in LegacyAppValueNames)
                    key.DeleteValue(legacy, throwOnMissingValue: false);
                return key.GetValue(AppValueName) == null;
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// On application startup, keeps the Windows Run registry entry pointing to the current
    /// executable path if auto-start is enabled (e.g. after moving DailyWidget.exe).
    /// Respects explicit Task Manager disable overrides.
    /// </summary>
    public static void SyncOnStartup(bool settingEnabled)
    {
        if (!settingEnabled || IsDisabledByTaskManager()) return;

        try
        {
            var currentExe = GetCurrentExecutablePath();
            if (string.IsNullOrWhiteSpace(currentExe)) return;

            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var registeredPath = NormalizeCommandPath(key?.GetValue(AppValueName) as string);

            if (!string.Equals(registeredPath, currentExe, StringComparison.OrdinalIgnoreCase))
            {
                SetEnabled(true);
            }
        }
        catch
        {
            // Do not block application startup on registry errors
        }
    }

    private static string? GetCurrentExecutablePath()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return null;

        // Avoid registering dotnet.exe host if launched without apphost
        var fileName = Path.GetFileName(exePath);
        if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return exePath;
    }

    private static string? NormalizeCommandPath(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue)) return null;

        var trimmed = rawValue.Trim();
        if (trimmed.StartsWith('"'))
        {
            var closingQuote = trimmed.IndexOf('"', 1);
            if (closingQuote > 1)
            {
                return trimmed[1..closingQuote];
            }
        }

        return trimmed.Trim('"');
    }

    private static bool IsDisabledByTaskManager()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: false);
            if (key?.GetValue(AppValueName) is byte[] bytes && bytes.Length > 0)
            {
                // In Windows StartupApproved binary format, an odd first byte (e.g. 0x01, 0x03) indicates Disabled;
                // an even first byte (e.g. 0x02, 0x06) indicates Enabled.
                return (bytes[0] & 1) == 1;
            }
        }
        catch
        {
            // Ignore read errors
        }

        return false;
    }

    private static void ClearTaskManagerDisabledOverride()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: true);
            key?.DeleteValue(AppValueName, throwOnMissingValue: false);
        }
        catch
        {
            // Ignore if key does not exist or cannot be written
        }
    }
}
