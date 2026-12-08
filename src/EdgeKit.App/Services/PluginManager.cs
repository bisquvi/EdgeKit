using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using EdgeKit.Core;

namespace edgeNotes.Services;

/// <summary>
/// Dynamically discovers, loads, hot-installs, and unloads EdgeKit IEdgeModule plugins
/// from %LocalAppData%\edgeKit\modules\ and <AppBaseDir>\modules\.
/// </summary>
public sealed class PluginManager : IDisposable
{
    private sealed class LoadedPlugin
    {
        public required IEdgeModule Module { get; init; }
        public required PluginLoadContext Context { get; init; }
        public required string DirectoryPath { get; init; }
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string pluginPath) : base(isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(pluginPath);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Share host assemblies (EdgeKit.Core, Microsoft.Data.Sqlite, WPF, etc.) with the default ALC
            if (assemblyName.Name is not null)
            {
                foreach (var loaded in Default.Assemblies)
                {
                    if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        return loaded;
                    }
                }
            }

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path != null ? LoadAssemblyWithoutLock(this, path) : null;
        }
    }

    /// <summary>
    /// Loads a plugin DLL from a short-lived FileStream so Windows never holds a file lock
    /// on %LocalAppData%\edgeKit\modules\*, enabling seamless in-place updates and uninstalls.
    /// </summary>
    private static Assembly LoadAssemblyWithoutLock(AssemblyLoadContext alc, string dllPath)
    {
        using var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return alc.LoadFromStream(fs);
    }

    private readonly List<LoadedPlugin> _plugins = [];
    private IReadOnlyList<IEdgeModule> _cachedModules = [];
    private readonly IEdgeKitHost _host;

    public IReadOnlyList<IEdgeModule> Modules => _cachedModules;

    public PluginManager(IEdgeKitHost host)
    {
        _host = host;
    }

    public static string AppLocalModulesDirectory =>
        Path.Combine(AppContext.BaseDirectory, "modules");

    public void LoadAllInstalledModules()
    {
        ModulePackageManager.CleanupPendingDeletes();

        var installed = ModulePackageManager.GetInstalledModules(
            EdgeKitPaths.UserModulesDirectory,
            AppLocalModulesDirectory);

        foreach (var (dir, manifest) in installed)
        {
            TryLoadModuleFromDirectory(dir, manifest.EntryAssembly);
        }

        SortPlugins();
    }

    public IEdgeModule? LoadModuleFromDirectory(string directoryPath, string entryAssemblyName)
    {
        var loaded = TryLoadModuleFromDirectory(directoryPath, entryAssemblyName);
        if (loaded != null)
        {
            SortPlugins();
        }
        return loaded;
    }

    private IEdgeModule? TryLoadModuleFromDirectory(string directoryPath, string entryAssemblyName)
    {
        try
        {
            var dllPath = Path.Combine(directoryPath, entryAssemblyName);
            if (!File.Exists(dllPath))
            {
                dllPath = Directory.GetFiles(directoryPath, "EdgeKit.Module.*.dll").FirstOrDefault() ?? string.Empty;
            }
            if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath)) return null;

            var alc = new PluginLoadContext(dllPath);
            var asm = LoadAssemblyWithoutLock(alc, dllPath);

            var moduleType = asm.GetTypes().FirstOrDefault(t =>
                typeof(IEdgeModule).IsAssignableFrom(t) &&
                !t.IsInterface &&
                !t.IsAbstract);

            if (moduleType == null)
            {
                alc.Unload();
                return null;
            }

            if (Activator.CreateInstance(moduleType) is not IEdgeModule module)
            {
                alc.Unload();
                return null;
            }

            // Skip if already loaded
            if (_plugins.Any(p => string.Equals(p.Module.Id, module.Id, StringComparison.OrdinalIgnoreCase)))
            {
                module.Dispose();
                alc.Unload();
                return null;
            }

            module.Initialize(_host);
            _plugins.Add(new LoadedPlugin
            {
                Module = module,
                Context = alc,
                DirectoryPath = directoryPath
            });

            return module;
        }
        catch
        {
            // Skip broken/incompatible plugin cleanly instead of crashing EdgeKit
            return null;
        }
    }

    public void UnloadModule(string moduleId)
    {
        var plugin = _plugins.FirstOrDefault(p =>
            string.Equals(p.Module.Id, moduleId, StringComparison.OrdinalIgnoreCase));

        if (plugin == null) return;

        try { plugin.Module.SetEnabled(false); } catch { }
        try { plugin.Module.Dispose(); } catch { }
        _plugins.Remove(plugin);
        RefreshCachedModules();
        try { plugin.Context.Unload(); } catch { }
    }

    public bool UnloadAndUninstallModule(string moduleId)
    {
        UnloadModule(moduleId);
        return ModulePackageManager.UninstallModule(moduleId);
    }

    public IEdgeModule? FindById(string moduleId) =>
        _plugins.FirstOrDefault(p => string.Equals(p.Module.Id, moduleId, StringComparison.OrdinalIgnoreCase))?.Module;

    public bool IsInstalled(string moduleId) => FindById(moduleId) != null;

    private void SortPlugins()
    {
        _plugins.Sort((a, b) =>
        {
            var cmp = a.Module.SortOrder.CompareTo(b.Module.SortOrder);
            return cmp != 0 ? cmp : string.Compare(a.Module.DisplayName, b.Module.DisplayName, StringComparison.OrdinalIgnoreCase);
        });
        RefreshCachedModules();
    }

    private void RefreshCachedModules()
    {
        var arr = new IEdgeModule[_plugins.Count];
        for (var i = 0; i < _plugins.Count; i++) arr[i] = _plugins[i].Module;
        _cachedModules = arr;
    }

    public void Dispose()
    {
        foreach (var plugin in _plugins)
        {
            try { plugin.Module.SetEnabled(false); } catch { }
            try { plugin.Module.Dispose(); } catch { }
            try { plugin.Context.Unload(); } catch { }
        }
        _plugins.Clear();
        _cachedModules = [];
    }
}
