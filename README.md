# ThemeToggleTray

A system tray icon that switches Windows 11 between light and dark mode with one click.

PowerToys **Light Switch** can only be triggered by a timed schedule or a keyboard shortcut —
there is no clickable affordance ([PowerToys #43121](https://github.com/microsoft/PowerToys/issues/43121)).
This fills that gap in about 250 lines.

- **Left-click** the tray icon to flip between light and dark.
- The icon shows a **sun** in light mode and a **moon** in dark mode, and it tracks the *actual*
  current theme — so it stays correct even when something else changes it (the Light Switch
  hotkey, the Settings app, a schedule).
- **Right-click** for *Start with Windows* and *Exit*.

No admin rights needed. Everything it touches is per-user.

## Install

Download the ZIP from [Releases](../../releases), unblock it, and run `ThemeToggleTray.exe`.

Run it from anywhere — the first time you tick *Start with Windows*, it copies itself to
`%LOCALAPPDATA%\ThemeToggleTray\` and restarts from there, so the startup entry can't be broken by
later tidying up your `Downloads` folder. You can then delete the copy you originally ran.

The exe is unsigned, so SmartScreen will warn on first run: **More info → Run anyway**.

To uninstall: untick *Start with Windows*, then right-click → *Exit*, then delete
`%LOCALAPPDATA%\ThemeToggleTray\`.

## How it works

Windows stores the theme in two per-user DWORDs (`1` = light, `0` = dark):

```
HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize
    AppsUseLightTheme
    SystemUsesLightTheme
```

Toggling writes both and broadcasts `WM_SETTINGCHANGE` / `ImmersiveColorSet` so the shell and
modern apps repaint. This is exactly what Light Switch does — there is nothing privileged about it.

To keep the icon honest, the app watches that registry key with `RegNotifyChangeKeyValue` on a
dedicated thread rather than polling. The thread is deliberately *not* from the thread pool:
[the API requires a persistent thread](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regnotifychangekeyvalue),
otherwise the event fires every time the pool thread terminates instead of only on a real change.

If PowerToys Light Switch is installed, its `changeApps` / `changeSystem` settings are read and
honoured, so both tools write the same values. The two coexist fine.

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
./install.ps1   # build, install to %LOCALAPPDATA%, register startup, launch
./pack.ps1      # build the self-contained release ZIP
```

`install.ps1` produces a small framework-dependent build for the local machine (~180 KB, needs the
.NET Desktop Runtime). `pack.ps1` produces the self-contained single file shipped in releases
(~47 MB, no prerequisites).

## Limitations

- Some legacy Win32 surfaces (older Control Panel dialogs, already-open common dialogs) don't
  repaint until relaunched. This is a Windows behaviour and affects Light Switch identically.
- Wallpaper and accent colour are not changed, only the light/dark mode.
- x64 only.

## Licence

MIT — see [LICENSE](LICENSE).
