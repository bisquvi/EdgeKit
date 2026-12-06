# edgeNotes

**edgeNotes** is an ultra-lightweight desktop task and daily notes widget for Windows, built with .NET 8 WPF and SQLite.

## User Interfaces

`edgeNotes` provides three distinct modes for managing daily habits and quick notes:

1. **Desktop Widget:** A frameless, translucent checklist that stays on your desktop, hides from the Taskbar and `Alt+Tab`, and remains visible after pressing `Win+D`.
2. **Right-Edge Droplet Dock:** Drag the widget past the right edge of your screen to collapse it into a compact droplet tab. Hover over the tab to peek at your list, or click it to restore the widget.
3. **History & Statistics Window:** Browse daily completion logs, filter by date range or task, inspect completion rates and active streaks, and export your records.

## Features

`edgeNotes` keeps a minimal footprint while covering everyday task management:

* **Daily and Temporary Lists:** Daily tasks automatically reset at midnight and record completion history. Temporary tasks stay separate and are never tracked in statistics.
* **Smart Reminders:** Configure recurring daily alarms at a fixed time or one-shot countdown timers with native Windows tray notifications.
* **Fast Editing and Ordering:** Double-click any task title for inline editing, or drag and drop items to reorder your list.
* **Window Control:** Single-click the lock icon to lock position and size, or double-click it to toggle Always on Top.
* **Visual Customization:** Switch between Light and Dark themes, choose Acrylic, Soft Blur, or solid backdrops, and adjust window opacity.
* **Bilingual Support:** Switch live between English and Turkish from the Settings window.
* **Export Formats:** Export history and statistics to CSV and JSON.
* **Near-Zero Idle Footprint:** Uses software rendering, aggressive memory conservation, native Win32 system tray integration, and event-driven one-shot timers.

## Quick Gestures

| Action | Control |
| :--- | :--- |
| Lock or unlock position and size | Single-click Lock button |
| Toggle Always on Top | Double-click Lock button |
| Toggle task reminder on or off | Single-click Reminder icon |
| Configure reminder time or timer | Double-click Reminder icon |
| Edit task inline | Double-click task text |
| Reorder tasks | Drag and drop task rows |
| Collapse to right-edge droplet | Drag widget off the right screen edge |
| Show or hide widget | Double-click system tray icon |
| Focus new task input | `Ctrl + N` |

## Installation

### Requirements

* Windows 10 or Windows 11
* .NET 8 SDK or newer

### Build and Run

```powershell
dotnet build edgeNotes.csproj -c Release
dotnet run --project edgeNotes.csproj -c Release
```

### Publish Single-File Executable

```powershell
dotnet publish edgeNotes.csproj -c Release -r win-x64 --self-contained false -o publish
```

## Data Storage

All tasks, history records, and settings are stored locally on your machine:

```text
%LocalAppData%\edgeNotes\edgenotes.db
```

`edgeNotes` runs completely offline with no network requests, no external accounts, and no telemetry.

## License

This project is licensed under the [MIT License](LICENSE).
