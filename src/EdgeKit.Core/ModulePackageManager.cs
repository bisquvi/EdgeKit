using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace EdgeKit.Core;

/// <summary>
/// Handles fetching the remote module catalog, downloading and verifying module/app ZIP packages,
/// and managing installed module directories on disk. Shared by EdgeKit.App and EdgeKit.Installer.
/// </summary>
public static class ModulePackageManager
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(60)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("EdgeKit/2.0");
        return client;
    }

    public static async Task<ModuleCatalog> FetchCatalogAsync(string? catalogUrl = null, CancellationToken ct = default)
    {
        var url = string.IsNullOrWhiteSpace(catalogUrl) ? EdgeKitPaths.CatalogUrl : catalogUrl;
        using var response = await Http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var catalog = await JsonSerializer.DeserializeAsync<ModuleCatalog>(stream, JsonOptions, ct).ConfigureAwait(false);
        return catalog ?? new ModuleCatalog();
    }

    public static ModuleCatalog CreateFallbackCatalog()
    {
        var dlBase = EdgeKitPaths.LatestReleaseDownloadBaseUrl;
        return new ModuleCatalog
        {
            SchemaVersion = 1,
            AppVersion = "2.1.0",
            AppPackages = new AppPackageDownloads
            {
                FrameworkDependentUrl = $"{dlBase}/EdgeKit-App-win-x64.zip",
                StandaloneUrl = $"{dlBase}/EdgeKit-App-win-x64-standalone.zip"
            },
            Modules =
            [
                new ModuleCatalogEntry
                {
                    Id = "edge-notes",
                    Name = "edgeNotes",
                    Version = "2.0.0",
                    IconGlyph = "\uE762",
                    AccentHex = "#FF9D50",
                    DescriptionTr = "Günlük & geçici yapılacaklar listesi, takvim hatırlatıcıları, geçmiş ve istatistikler.",
                    DescriptionEn = "Daily & temporary checklists, calendar reminders, history, and streak statistics.",
                    PackageUrl = $"{dlBase}/EdgeKit.Module.Notes.zip",
                    EntryAssembly = "EdgeKit.Module.Notes.dll",
                    Recommended = true
                },
                new ModuleCatalogEntry
                {
                    Id = "edge-pomodoro",
                    Name = "edgePomodoro",
                    Version = "2.0.0",
                    IconGlyph = "\uE916",
                    AccentHex = "#5A72FF",
                    DescriptionTr = "Özelleştirilebilir çalışma/mola setleri, piksel animasyonlar ve bildirim sesleri.",
                    DescriptionEn = "Customizable work/break intervals, pixel animations, and completion chimes.",
                    PackageUrl = $"{dlBase}/EdgeKit.Module.Pomodoro.zip",
                    EntryAssembly = "EdgeKit.Module.Pomodoro.dll",
                    Recommended = true
                },
                new ModuleCatalogEntry
                {
                    Id = "edge-media",
                    Name = "edgeMedia",
                    Version = "2.0.0",
                    IconGlyph = "\uE8D6",
                    AccentHex = "#A3FFD6",
                    DescriptionTr = "Spotify, YouTube ve sistem medyası için oynatma, ses kontrolü ve dönen plak görünümü.",
                    DescriptionEn = "Playback controls, volume slider, and spinning vinyl for Spotify, YouTube, and system media.",
                    PackageUrl = $"{dlBase}/EdgeKit.Module.Media.zip",
                    EntryAssembly = "EdgeKit.Module.Media.dll",
                    Recommended = true
                },
                new ModuleCatalogEntry
                {
                    Id = "edge-calculation",
                    Name = "edgeCalculation",
                    Version = "2.1.0",
                    IconGlyph = "\uE8EF",
                    AccentHex = "#F28B82",
                    DescriptionTr = "Normal/bilimsel hesap makinesi ve para birimi, ağırlık, uzunluk, sıcaklık, hacim, alan, hız ve veri birim çevirici.",
                    DescriptionEn = "Standard & scientific calculator plus currency, weight, length, temperature, volume, area, speed, and data unit converter.",
                    PackageUrl = $"{dlBase}/EdgeKit.Module.Calculation.zip",
                    EntryAssembly = "EdgeKit.Module.Calculation.dll",
                    Recommended = true
                }
            ]
        };
    }

    public static void CleanupPendingDeletes()
    {
        var root = EdgeKitPaths.UserModulesDirectory;
        if (!Directory.Exists(root)) return;

        foreach (var dir in Directory.GetDirectories(root))
        {
            var marker = Path.Combine(dir, EdgeKitPaths.PendingDeleteMarkerFile);
            if (!File.Exists(marker)) continue;

            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Will retry on next launch
            }
        }
    }

    public static List<(string DirectoryPath, InstalledModuleManifest Manifest)> GetInstalledModules(params string[] searchRoots)
    {
        var results = new List<(string, InstalledModuleManifest)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;

            foreach (var dir in Directory.GetDirectories(root))
            {
                if (File.Exists(Path.Combine(dir, EdgeKitPaths.PendingDeleteMarkerFile)))
                    continue;

                var manifestPath = Path.Combine(dir, "module.json");
                if (!File.Exists(manifestPath)) continue;

                try
                {
                    var json = File.ReadAllText(manifestPath);
                    var manifest = JsonSerializer.Deserialize<InstalledModuleManifest>(json, JsonOptions);
                    if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id)) continue;
                    if (!seen.Add(manifest.Id)) continue;

                    results.Add((dir, manifest));
                }
                catch
                {
                    // Skip malformed module manifest
                }
            }
        }

        return results;
    }

    public static async Task<string> DownloadAndInstallModuleAsync(
        ModuleCatalogEntry entry,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var safeId = SanitizeFolderName(entry.Id);
        var targetDir = Path.Combine(EdgeKitPaths.UserModulesDirectory, safeId);
        await DownloadAndExtractZipAsync(entry.PackageUrl, targetDir, entry.Sha256, progress, ct).ConfigureAwait(false);

        // Ensure module.json exists even if the package didn't include one
        var manifestPath = Path.Combine(targetDir, "module.json");
        if (!File.Exists(manifestPath))
        {
            var manifest = new InstalledModuleManifest
            {
                Id = entry.Id,
                Name = entry.Name,
                Version = entry.Version,
                EntryAssembly = entry.EntryAssembly
            };
            await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions), ct).ConfigureAwait(false);
        }

        // Remove any stale pending-delete marker
        var marker = Path.Combine(targetDir, EdgeKitPaths.PendingDeleteMarkerFile);
        if (File.Exists(marker))
        {
            try { File.Delete(marker); } catch { }
        }

        return targetDir;
    }

    public static async Task DownloadAndExtractZipAsync(
        string url,
        string destinationDirectory,
        string? expectedSha256 = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var tempZip = Path.Combine(Path.GetTempPath(), $"edgekit_{Guid.NewGuid():N}.zip");
        var stagingDir = Path.Combine(Path.GetTempPath(), $"edgekit_stage_{Guid.NewGuid():N}");

        try
        {
            using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var totalBytes = response.Content.Headers.ContentLength ?? -1L;

                await using var contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await contentStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    readTotal += read;
                    if (totalBytes > 0)
                    {
                        progress?.Report(Math.Clamp((double)readTotal / totalBytes, 0, 1));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                var actualHash = ComputeSha256(tempZip);
                if (!string.Equals(actualHash, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"SHA256 verification failed for {url}. Expected {expectedSha256}, got {actualHash}.");
                }
            }

            Directory.CreateDirectory(stagingDir);
            ZipFile.ExtractToDirectory(tempZip, stagingDir, overwriteFiles: true);

            Directory.CreateDirectory(destinationDirectory);
            CopyDirectoryOverwrite(stagingDir, destinationDirectory);
            progress?.Report(1.0);
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
        }
    }

    public static bool UninstallModule(string moduleId)
    {
        var safeId = SanitizeFolderName(moduleId);
        var dir = Path.Combine(EdgeKitPaths.UserModulesDirectory, safeId);
        if (!Directory.Exists(dir)) return true;

        try
        {
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            // DLL is likely still locked by the current process; mark for deletion on next startup
            try
            {
                File.WriteAllText(Path.Combine(dir, EdgeKitPaths.PendingDeleteMarkerFile), DateTime.UtcNow.ToString("O"));
            }
            catch
            {
                // Ignore
            }
            return false;
        }
    }

    public static string ComputeSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private static string SanitizeFolderName(string id)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(id.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static void CopyDirectoryOverwrite(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var destSub = Path.Combine(destDir, Path.GetFileName(subDir));
            CopyDirectoryOverwrite(subDir, destSub);
        }
    }
}
