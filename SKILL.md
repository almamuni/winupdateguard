---
name: win-update-guard
description: >-
  Build, customize, rebuild, or troubleshoot WinUpdateGuard — a lightweight native
  Windows 11 utility that locks Windows Update & notifications system-wide and attaches
  a native WinUI 3-styled "Update: OFF / ON" toggle button and disabled "Check for updates"
  shield directly inside Windows 11 Settings -> Windows Update. Use when the user asks to
  modify, update, re-icon, rebuild, or create similar Windows Settings overlay / Windows Update
  blocker .exe installers.
---

# WinUpdateGuard Skill

## Project Location

`C:\Users\Mamun\.gemini\antigravity\scratch\WinUpdateGuard\`

Key files:
- `UpdateEngine.cs` — System-wide Windows Update lock/unlock engine & 5-second Watchdog.
- `OverlayManager.cs` — Resilient UI Automation tracker + native Windows 11 Fluent Design attached button (`Update: OFF` / `Update: ON`) + opaque Disabled `Check for updates` Click-Guard Shield.
- `Program.cs` — Single-instance tray app, `--boot` / `--lock` / `--unlock` / `--uninstall` CLI modes (with native confirmation popup on `--uninstall`).
- `MainWindow.cs` — Optional control panel accessible from the System Tray menu.
- `SetupProgram.cs` — Classic Windows Setup Wizard (`WinUpdateGuard_Setup.exe`) embedding `WinUpdateGuard.exe`, creating Desktop/Start Menu shortcuts, registering Apps & Features, and scheduling instant logon auto-start.
- `app.manifest` — `requireAdministrator` + `PerMonitorV2` DPI awareness.
- `app.ico` — Multi-resolution (16, 24, 32, 48, 64, 128, 256px) transparent ICO embedded into both `.exe` binaries.
- `build.ps1` — Zero-dependency `.NET Framework 4.8` (`csc.exe`) build script producing `WinUpdateGuard.exe` and standalone `WinUpdateGuard_Setup.exe`.

## Critical Engineering Rules (Do Not Regress)

1. **Never use cross-process `GWLP_HWNDPARENT` on UWP `ApplicationFrameWindow`:**
   - Setting `GWLP_HWNDPARENT` from an elevated Win32 app to Windows 11 Settings causes the overlay to hide/clip or get destroyed when Settings closes.
   - Always position overlays directly above Settings using `GetWindow(settingsHwnd, GW_HWNDPREV)` + `SetWindowPos(..., SWP_NOACTIVATE)` and keep a dedicated unowned `_uiDispatcher` control + `EnsureFormsAlive()`.
2. **Never break the Windows Update Settings UI:**
   - Do **not** disable `UsoSvc` and do **not** set `DisableWindowsUpdateAccess = 1` (causes `"Something went wrong"` in Settings).
   - Do **not** set `WUServer = http://127.0.0.1` / `UseWUServer = 1` (causes `"Error encountered"` / `"Retry"` loop).
   - Instead, lock updates cleanly via: `wuauserv` + `DoSvc` Disabled, `NoAutoUpdate = 1`, `DoNotConnectToWindowsUpdateInternetLocations = 1`, `UpdateNotificationLevel = 2`, UpdateOrchestrator/WindowsUpdate Scheduled Tasks Disabled, Pause-to-2099 UX settings, 5s Watchdog, and the opaque Disabled `"Check for updates"` Click-Guard Shield.
3. **Native Windows 11 Visual Polish & Stability:**
   - Use Windows 11's default system font (`Segoe UI Variable Text`, fallback `Segoe UI`), `4px` corner radius (`Height * 0.13`), and subtle `1px` top-edge highlight border.
   - Keep button position fixed across LOCKED/UNLOCKED transitions (zero horizontal shift) and only call `SetWindowPos` when bounds or Z-order actually change (zero flicker).
   - Set `UseMnemonic = false` on all WinForms Labels and Buttons so `&` characters render literally.
4. **Instant Boot Auto-Start & Standard Uninstall:**
   - Register the logon Scheduled Task with `Delay = 'PT0S'`, `Priority = 4`, `RunLevel = Highest`, and `MultipleInstances = IgnoreNew`.
   - Launch silently with `--boot` after Setup Finish and open `ms-settings:windowsupdate` directly (no extra control popup).
   - Keep `UninstallString` pointing to `"C:\Program Files\WinUpdateGuard\WinUpdateGuard.exe" --uninstall`, which shows a Yes/No confirmation dialog, stops the running instance, restores Windows Update, removes shortcuts/task/registry/folder, and confirms completion.

## Build & Verification

Run in PowerShell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Users\Mamun\.gemini\antigravity\scratch\WinUpdateGuard\build.ps1"
```

Verify:
- Zero compiler warnings and zero errors.
- Both `WinUpdateGuard.exe` and standalone `WinUpdateGuard_Setup.exe` are updated with the latest timestamp.

## Updating the App Icon

To replace the icon from any `.png`:
1. Regenerate `app.ico` with 7 square transparent PNG frames (`16, 24, 32, 48, 64, 128, 256` px) using `System.Drawing`.
2. Run `build.ps1` — `/win32icon:"$dir\app.ico"` embeds it into Task Manager, Desktop/Start Menu shortcuts, System Tray, Apps & Features, and the Setup Installer.
