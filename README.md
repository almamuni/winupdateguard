# WinUpdateGuard

**WinUpdateGuard** is an ultra-lightweight native Windows 11 utility that gives you total control over Windows Update. It attaches a native **Update: OFF / ON** toggle button directly inside **Settings → Windows Update**, right beside the "Check for updates" button.

Until you switch it ON yourself, Windows cannot check for, download, or notify about updates on its own. No system files are edited, and the Settings page never breaks.

## Presentation

See the [presentation](WinUpdateGuard-Presentation.pdf) for a visual walkthrough, or read the [presentation script](PRESENTATION_SCRIPT.md).

## Why WinUpdateGuard?

Windows 11 has no permanent switch to keep updates off. Pause lasts only a few weeks, the Windows Update Medic Service re-enables services you disabled manually, and many third-party tools break the Windows Update page with "Something went wrong" errors.

WinUpdateGuard solves this cleanly with a 3-layer protection architecture:

1. **UI Layer** - a native Fluent Design toggle button plus a Click-Guard Shield inside the Settings page; while locked, "Check for updates" stays natively Disabled
2. **OS Layer** - `wuauserv` and `DoSvc` services, update scheduled tasks, and official registry policies keep updates and notifications off system-wide, while `UsoSvc` stays running so Settings never crashes
3. **Watchdog Layer** - a 5-second auto-enforcement loop instantly re-locks anything Windows tries to re-enable

## Features

- **Native Settings integration** - Segoe UI Variable Text, exact 4px corner radius, locked/unlocked states matching Windows 11 design
- **Stable overlay** - Win32 Z-order sync keeps the button attached; it never blinks, moves, or disappears
- **Ultra-lightweight** - the app is only 77 KB and the single installer is 130 KB, with no extra runtime
- **Instant startup** - zero-delay high-priority logon task starts it in the background right after sign-in
- **System tray control panel** - optional MainWindow accessible from the tray menu
- **Clean uninstall** - remove it from Settings → Apps → Installed apps and everything returns to normal

## Installation

1. Download **[WinUpdateGuard_Setup.exe](WinUpdateGuard_Setup.exe)** from this repository.
2. Run the classic Setup Wizard. Desktop and Start Menu shortcuts are created, and auto-start is configured.
3. Open **Settings → Windows Update** and use the **Update: OFF / ON** button beside "Check for updates".

## Source Code

The full source code is available in this repository (`Program.cs`, `UpdateEngine.cs`, `OverlayManager.cs`, `MainWindow.cs`, `SetupProgram.cs`, `build.ps1`) and as [WinUpdateGuard_Source.zip](WinUpdateGuard_Source.zip). It builds with the built-in .NET Framework 4.8 compiler via `build.ps1`. See [SKILL.md](SKILL.md) for architecture and engineering details.

## Requirements

- Windows 11
- .NET Framework 4.8 (included with Windows)

## License

MIT License. See [LICENSE](LICENSE).
