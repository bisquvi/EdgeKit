# EdgeKit

**EdgeKit** is an ultra-lightweight, modular Windows desktop productivity suite built with .NET 8 WPF and SQLite.  
Install only the modules you want via the interactive **EdgeKit Setup** wizard, and dynamically download, enable, disable, or uninstall modules anytime directly from **Settings**.

---

## Download & Install

Choose the installer that matches your PC:

| Option | Download | Size | Requirement |
| :--- | :--- | :--- | :--- |
| **Standard Installer** *(Recommended if .NET 8 is installed)* | [EdgeKit-Setup-win-x64.exe](https://github.com/bisquvi/EdgeNotes/releases/latest/download/EdgeKit-Setup-win-x64.exe) | ~3 MB | [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) |
| **Standalone Installer** *(No .NET required)* | [EdgeKit-Setup-win-x64-standalone.exe](https://github.com/bisquvi/EdgeNotes/releases/latest/download/EdgeKit-Setup-win-x64-standalone.exe) | ~65 MB | Windows 10 / 11 (x64) |

1. Run the installer and check at least one module to install (e.g. `edgeNotes`, `edgePomodoro`, `edgeMedia`).
2. EdgeKit installs into `%LocalAppData%\edgeKit\` and creates Start Menu / Desktop shortcuts.
3. Anytime later, open **Settings** inside EdgeKit to enable/disable installed modules, uninstall them, or download new modules directly from the catalog.

---

## Official Modules

| Module | Package | Description |
| :--- | :--- | :--- |
| **edgeNotes** | `EdgeKit.Module.Notes` | Daily & temporary checklists, calendar reminders, midnight auto-reset, history & streak analytics, CSV/JSON export. |
| **edgePomodoro** | `EdgeKit.Module.Pomodoro` | Customizable work/break sets, pixel-art animations, progress arc, and completion chimes. |
| **edgeMedia** | `EdgeKit.Module.Media` | Native Windows SMTC media controls for Spotify, YouTube, and system audio with volume slider and spinning vinyl. |

---

## Core Suite Features

- **Desktop Widget:** Frameless, translucent widget that stays on your desktop, hides from the Taskbar & `Alt+Tab`, and survives `Win+D`.
- **Right-Edge Stacked Liquid Droplet Dock:** Drag the widget past the right screen edge to collapse it into stacked color-coded droplets. Hover to peek, scroll to cycle modules, or click a droplet to restore.
- **Per-Module or Unified Palettes:** Each module brings its own Dark & Light palette, or unify the entire suite under your favorite module's theme.
- **Near-Zero Idle Footprint:** Software rendering, aggressive idle memory compaction, native Win32 tray integration, and zero background work for disabled modules.
- **Bilingual (TR / EN):** Switch live between Turkish and English in both the app and installer.

---

## Repository Architecture

```text
EdgeKit/
├── src/
│   ├── EdgeKit.Core/            # Shared plugin contracts (IEdgeModule, IEdgeKitHost, Loc, ModulePackageManager)
│   ├── EdgeKit.App/             # Base host app (WidgetWindow, EdgeDockWindow, PluginManager, Settings & Module Store)
│   ├── EdgeKit.Installer/       # Interactive WPF installer wizard (Standard & Standalone flavors)
│   └── Modules/
│       ├── EdgeNotes/           # EdgeKit.Module.Notes.dll + themes + module.json
│       ├── EdgePomodoro/        # EdgeKit.Module.Pomodoro.dll + sprites + themes + module.json
│       └── EdgeMedia/           # EdgeKit.Module.Media.dll + vinyl asset + themes + module.json
├── registry/
│   └── modules.json             # Official module catalog read by Installer & Settings
├── scripts/
│   └── build-release.ps1        # Local release builder (mirrors GitHub Actions)
├── .github/workflows/
│   └── release.yml              # Automated CI/CD: builds & publishes all assets on git tag v*
└── EdgeKit.sln
```

Want to add a new module? See [CONTRIBUTING_MODULES.md](CONTRIBUTING_MODULES.md) for the 4-step workflow.

---

## Building from Source

### Requirements
- Windows 10 or Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) (or newer)

### Build Solution
```powershell
dotnet build EdgeKit.sln -c Release
```

### Package Full Local Release
```powershell
.\scripts\build-release.ps1
```

## Data Storage

All settings, tasks, history, and downloaded modules live locally under:
```text
%LocalAppData%\edgeKit\
├── app\          # EdgeKit host executable
├── modules\      # Dynamically loaded module plugins
└── edgekit.db    # Local SQLite database (auto-migrates legacy edgeNotes DB)
```

EdgeKit has no accounts and no telemetry. Network requests are made **only** when the installer or Settings fetches `registry/modules.json` or downloads a module package you explicitly selected.
