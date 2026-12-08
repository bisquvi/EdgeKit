using System.Text.Json.Serialization;

namespace EdgeKit.Core;

public sealed class ModuleCatalog
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("appVersion")]
    public string AppVersion { get; set; } = "2.0.0";

    [JsonPropertyName("appPackages")]
    public AppPackageDownloads AppPackages { get; set; } = new();

    [JsonPropertyName("modules")]
    public List<ModuleCatalogEntry> Modules { get; set; } = [];
}

public sealed class AppPackageDownloads
{
    [JsonPropertyName("frameworkDependentUrl")]
    public string FrameworkDependentUrl { get; set; } = string.Empty;

    [JsonPropertyName("frameworkDependentSha256")]
    public string? FrameworkDependentSha256 { get; set; }

    [JsonPropertyName("standaloneUrl")]
    public string StandaloneUrl { get; set; } = string.Empty;

    [JsonPropertyName("standaloneSha256")]
    public string? StandaloneSha256 { get; set; }
}

public sealed class ModuleCatalogEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("iconGlyph")]
    public string IconGlyph { get; set; } = "\uE74C";

    [JsonPropertyName("accentHex")]
    public string AccentHex { get; set; } = "#FF9D50";

    [JsonPropertyName("descriptionTr")]
    public string DescriptionTr { get; set; } = string.Empty;

    [JsonPropertyName("descriptionEn")]
    public string DescriptionEn { get; set; } = string.Empty;

    [JsonPropertyName("packageUrl")]
    public string PackageUrl { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }

    [JsonPropertyName("entryAssembly")]
    public string EntryAssembly { get; set; } = string.Empty;

    [JsonPropertyName("recommended")]
    public bool Recommended { get; set; } = true;

    public string GetDescription(AppLanguage language) =>
        language == AppLanguage.English && !string.IsNullOrWhiteSpace(DescriptionEn)
            ? DescriptionEn
            : DescriptionTr;
}

public sealed class InstalledModuleManifest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("entryAssembly")]
    public string EntryAssembly { get; set; } = string.Empty;
}
