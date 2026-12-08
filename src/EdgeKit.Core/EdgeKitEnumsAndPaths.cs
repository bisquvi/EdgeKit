using System.IO;

namespace EdgeKit.Core;

public enum AppTheme
{
    Dark,
    Light
}

public enum BackdropEffect
{
    None,
    Acrylic,
    Mica
}

public enum AppLanguage
{
    Turkish,
    English
}

public static class EdgeKitPaths
{
    /// <summary>
    /// Base GitHub repository used for module catalog and releases.
    /// Note: GitHub automatically redirects bisquvi/EdgeNotes -> bisquvi/EdgeKit once renamed.
    /// </summary>
    public const string DefaultRepoOwner = "bisquvi";
    public const string DefaultRepoName = "EdgeNotes";

    public static string CatalogUrl =>
        $"https://raw.githubusercontent.com/{DefaultRepoOwner}/{DefaultRepoName}/main/registry/modules.json";

    public static string LatestReleaseDownloadBaseUrl =>
        $"https://github.com/{DefaultRepoOwner}/{DefaultRepoName}/releases/latest/download";

    public static string DataDirectory
    {
        get
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "edgeKit");
        }
    }

    public static string DatabasePath => Path.Combine(DataDirectory, "edgekit.db");
    public static string UserModulesDirectory => Path.Combine(DataDirectory, "modules");
    public static string AppInstallDirectory => Path.Combine(DataDirectory, "app");
    public static string AppExecutablePath => Path.Combine(AppInstallDirectory, "edgeKit.exe");
    public static string PendingDeleteMarkerFile => ".pending-delete";
}
