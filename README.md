<div align="center">

# EdgeKit

**An ultra-lightweight, modular Windows desktop productivity suite built with .NET 8 WPF & SQLite.**

Pick only the modules you need during installation - and dynamically download, enable, disable, or uninstall modules anytime directly from **Settings**.

<p>
  <a href="https://github.com/bisquvi/EdgeKit/releases/latest/download/EdgeKit-Setup-win-x64.exe"><strong>Download Standard Setup (~250 KB)</strong></a>
  &nbsp;•&nbsp;
  <a href="https://github.com/bisquvi/EdgeKit/releases/latest/download/EdgeKit-Setup-win-x64-standalone.exe"><strong>Download Standalone Setup (No .NET Needed)</strong></a>
  &nbsp;•&nbsp;
  <a href="CONTRIBUTING_MODULES.md"><strong>Build a Module</strong></a>
</p>

<br />

<img src="docs/media/hero-showcase.png" alt="EdgeKit Suite - edgeNotes, edgePomodoro, and edgeMedia in Light Mode" width="100%" />

</div>

---

## Download & Install

Choose the installer that fits your machine:

| Edition | Download Link | Size | Requirement |
| :--- | :--- | :---: | :--- |
| **Standard Installer** *(Recommended)* | [EdgeKit-Setup-win-x64.exe](https://github.com/bisquvi/EdgeKit/releases/latest/download/EdgeKit-Setup-win-x64.exe) | ~250 KB | [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) |
| **Standalone Installer** *(All-in-One)* | [EdgeKit-Setup-win-x64-standalone.exe](https://github.com/bisquvi/EdgeKit/releases/latest/download/EdgeKit-Setup-win-x64-standalone.exe) | ~70 MB | Windows 10 / 11 (x64) |

1. Launch **EdgeKit Setup** and select at least one module (`edgeNotes`, `edgePomodoro`, `edgeMedia`, `edgeCalculation`, etc.).
2. EdgeKit installs cleanly to `%LocalAppData%\edgeKit\` with optional Desktop & Start Menu shortcuts.
3. Open **Settings** anytime to toggle modules on/off, update or uninstall them, or download newly published modules from the catalog.

<div align="center">
  <table>
    <tr>
      <td align="center" width="52%">
        <img src="docs/media/installer-setup.png" alt="EdgeKit Interactive Setup Wizard" width="100%" /><br />
        <sub><b>Interactive Setup Wizard</b> - Choose the modules you want (at least 1 required)</sub>
      </td>
      <td align="center" width="48%">
        <img src="docs/media/settings-modules.png" alt="Settings - In-App Module Manager" width="100%" /><br />
        <sub><b>In-App Module Manager</b> - Enable, disable, uninstall, or download modules live</sub>
      </td>
    </tr>
  </table>
</div>

---

## Live Demos & Official Modules

### Right-Edge Stacked Liquid Droplet Dock & Module Switcher

Drag the widget past the right edge of your screen to collapse it into color-coded liquid droplets. Hover to peek, scroll the mouse wheel to cycle modules, or click any droplet to restore.

<div align="center">
  <img src="docs/media/suite-dock-demo.gif" alt="EdgeKit Right-Edge Droplet Dock & Module Switching Demo" width="440" />
</div>

### Module Highlights

<div align="center">
  <table>
    <tr>
      <td align="center" width="50%">
        <img src="docs/media/pomodoro-demo.gif" alt="edgePomodoro Focus Timer Demo" width="320" /><br />
        <b>edgePomodoro</b><br />
        <sub>Customizable work/break intervals, multi-set tracking, progress arc, pixel-art animations, and completion chimes.</sub>
      </td>
      <td align="center" width="50%">
        <img src="docs/media/media-demo.gif" alt="edgeMedia Player Demo" width="320" /><br />
        <b>edgeMedia</b><br />
        <sub>Native Windows SMTC controls for Spotify, YouTube, and system audio with volume slider and spinning pixel vinyl.</sub>
      </td>
    </tr>
  </table>
</div>

### edgeCalculation - Calculator & Unit Converter

Switch between **Standard** and **Scientific** calculator modes (`sin`, `cos`, `tan`, `log`, `ln`, `√`, powers, factorials, `DEG/RAD`, full keyboard input) or jump to the **Unit Converter** tab for live/offline currency exchange rates and instant conversions across weight (`kg`/`lb`), length (`cm`/`in`, `km`/`mi`), temperature, volume, area, speed, and data units - dressed in a soft pastel red palette.

<div align="center">
  <img src="docs/media/calculation-showcase.png" alt="edgeCalculation - Scientific Calculator and Unit Converter in Light Mode" width="660" />
</div>

| Module | Package | Highlights |
| :--- | :--- | :--- |
| **edgeNotes** | `EdgeKit.Module.Notes` | Daily & temporary checklists, animated octopus header, stacked orange date display, Duolingo-style pixel-art fire streaks, midnight auto-reset, calendar reminders, drag-and-drop reorder, history & streak analytics, CSV/JSON export. |
| **edgePomodoro** | `EdgeKit.Module.Pomodoro` | Focus & break timer with animated purple mantis header, customizable sets, circular progress ring, pixel animations, and optional chime notifications. |
| **edgeMedia** | `EdgeKit.Module.Media` | Play/pause, skip, ±5s seek, master volume & mute control, animated cat header, and spinning vinyl disc synced to active Windows media sessions. |
| **edgeCalculation** | `EdgeKit.Module.Calculation` | Standard & scientific calculator with animated axolotl header plus live/offline currency and unit converter (kg/lb, cm/in, km/mi, temperature, volume, area, speed, data). |

---

## Dark Mode & Per-Module Palettes

Every module ships with its own handcrafted **Light** and **Dark** color palette - or you can unify the entire suite under a single palette in Settings, paired with Acrylic, Soft Blur (Mica), or solid backdrops.

<div align="center">
  <img src="docs/media/themes-dark.png" alt="EdgeKit Dark Mode Palettes" width="100%" />
</div>

---

## Quick Gestures

| Action | Control |
| :--- | :--- |
| Lock or unlock position & size | Single-click **Lock** button |
| Toggle Always on Top | Double-click **Lock** button |
| Collapse to right-edge droplet dock | Drag widget off the right screen edge |
| Cycle active modules | Mouse wheel on header, switcher bar, or edge dock |
| Show or hide widget | Double-click system tray icon |
| Inline edit task *(edgeNotes)* | Double-click task text |
| Reorder tasks *(edgeNotes)* | Drag and drop task rows |
| Focus new task input *(edgeNotes)* | `Ctrl + N` |

---

## How It Compares

| Feature | EdgeKit | TickTick | Microsoft To Do | Rainmeter |
| :--- | :---: | :---: | :---: | :---: |
| Open source & 100% free | ✅ | ❌ | ❌ | ✅ |
| No account required | ✅ | ❌ | ❌ | ✅ |
| Offline-first, data stays on your PC | ✅ | ❌ | ❌ | ✅ |
| Pick-your-modules installer & 1-click module manager | ✅ | ❌ | ❌ | ⚠️ |
| Desktop widget + right-edge collapsible droplet dock | ✅ | ⚠️ | ❌ | ⚠️ |
| Daily habit auto-reset, calendar reminders & CSV/JSON export | ✅ | ✅ | ⚠️ | ❌ |
| Focus / Pomodoro timer & break notifications | ✅ | ✅ | ❌ | ⚠️ |
| Native Windows media & volume controls | ✅ | ❌ | ❌ | ⚠️ |
| Built-in scientific calculator & unit/currency converter | ✅ | ❌ | ❌ | ⚠️ |
| Ultra-low idle footprint (native Windows UI, no Electron) | ✅ | ❌ | ✅ | ✅ |

<sub>✅ yes · ⚠️ partial, manual skin configuration, or paid plan only · ❌ no. Based on each product's public Windows desktop offering as of December 2026. Spot something outdated? <a href="https://github.com/bisquvi/EdgeKit/issues">Open an issue</a>.</sub>

---

## Modular Architecture

```text
EdgeKit/
├── src/
│   ├── EdgeKit.Core/            # Shared plugin contracts (IEdgeModule, IEdgeKitHost, Loc, ModulePackageManager)
│   ├── EdgeKit.App/             # Host app (WidgetWindow, EdgeDockWindow, PluginManager, Settings & Module Store)
│   ├── EdgeKit.Installer/       # Interactive WPF setup wizard (Standard & Standalone flavors)
│   └── Modules/
│       ├── EdgeNotes/           # EdgeKit.Module.Notes.dll + themes + module.json
│       ├── EdgePomodoro/        # EdgeKit.Module.Pomodoro.dll + sprites + themes + module.json
│       ├── EdgeMedia/           # EdgeKit.Module.Media.dll + vinyl asset + themes + module.json
│       └── EdgeCalculation/     # EdgeKit.Module.Calculation.dll + pastel red themes + module.json
├── registry/
│   └── modules.json             # Official module catalog read by Installer & Settings
├── scripts/
│   └── build-release.ps1        # Local release packager (mirrors GitHub Actions)
├── .github/workflows/
│   └── release.yml              # Automated CI/CD: builds & publishes all assets on git tag v*
└── EdgeKit.sln
```

Want to create and publish a new module? Read [CONTRIBUTING_MODULES.md](CONTRIBUTING_MODULES.md).

---

## Building from Source

```powershell
# Build entire solution
dotnet build EdgeKit.sln -c Release

# Package full local release (Installers + App ZIPs + Module ZIPs + SHA256SUMS)
.\scripts\build-release.ps1
```

## Privacy & Data Storage

All tasks, history, settings, and installed plugins stay strictly on your machine under `%LocalAppData%\edgeKit\`.  
EdgeKit has **no accounts, no tracking, and no telemetry** - network requests happen only when you fetch the module catalog or download a module you explicitly selected.
