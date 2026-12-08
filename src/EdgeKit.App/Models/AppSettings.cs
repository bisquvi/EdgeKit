using EdgeKit.Core;

namespace edgeNotes.Models;

public sealed class AppSettings
{
    public double WindowLeft { get; set; } = -1; // -1 = auto position top-right
    public double WindowTop { get; set; } = -1;
    public double WindowWidth { get; set; } = 320;
    public double WindowHeight { get; set; } = 420;
    public double Opacity { get; set; } = 0.88;
    public AppTheme Theme { get; set; } = AppTheme.Light;
    public BackdropEffect Backdrop { get; set; } = BackdropEffect.Acrylic;
    public AppLanguage Language { get; set; } = AppLanguage.Turkish;
    public bool IsLocked { get; set; } = false;
    public bool IsAlwaysOnTop { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;

    // Generic plugin enable/disable map keyed by IEdgeModule.Id (e.g. "edge-notes")
    public Dictionary<string, bool> ModuleEnabledStates { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string ActiveModuleId { get; set; } = "edge-notes";

    // Per-module vs unified palette preference
    public bool UseUnifiedModuleTheme { get; set; } = false;
    public string UnifiedThemeModuleId { get; set; } = "edge-notes";

    public bool IsModuleEnabled(string moduleId) =>
        !ModuleEnabledStates.TryGetValue(moduleId, out var enabled) || enabled;

    public void SetModuleEnabled(string moduleId, bool enabled)
    {
        ModuleEnabledStates[moduleId] = enabled;
    }

    public List<IEdgeModule> GetEnabledModules(IReadOnlyList<IEdgeModule> loadedModules)
    {
        var list = new List<IEdgeModule>(loadedModules.Count);
        foreach (var mod in loadedModules)
        {
            if (IsModuleEnabled(mod.Id))
            {
                list.Add(mod);
            }
        }
        return list;
    }
}
