# CodexQuotaTray

Windows tray widget for Codex ChatGPT rate limits.

It starts the local Codex app-server with:

```powershell
codex.exe app-server --listen stdio://
```

Then it sends JSON-RPC requests:

1. `initialize`
2. `initialized`
3. `account/rateLimits/read`

The UI keeps the last successful data visible while a refresh is in progress. New values replace old values only after a successful response.

## Build

This project intentionally uses the Windows built-in .NET Framework compiler, so it does not require the .NET SDK.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The output is:

```text
CodexQuotaTray.exe
```

For a one-shot protocol test:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -ConsoleBuild
.\CodexQuotaTray.exe --once
```

## Use

Run:

```powershell
.\CodexQuotaTray.exe
```

The app shows a small always-on-top panel near the bottom right, a tray icon, and a normal taskbar button.

The taskbar button shows the current quota in Windows-native ways:

- the taskbar icon contains two mini battery bars: `5` for the 5-hour limit and `W` for the weekly limit
- the taskbar progress bar mirrors the remaining quota
- hovering the taskbar button shows the live panel preview

Left-click the tray icon to restore or minimize the panel. Right-click for refresh, startup, log folder, and exit.

The app also shows a slim floating quota band just above the Windows taskbar. It is intentionally placed above the taskbar instead of inside it, so it does not cover pinned apps, tray icons, or the clock.

Drag the floating band to move it. The app remembers the custom position for the current Windows user. Use the tray menu item `任务栏浮层` to turn this band on or off, or `重置浮层位置` to return it to the automatic taskbar-adjacent position.

## Data Mapping

The app reads:

- `usedPercent`
- `windowDurationMins`
- `resetsAt`

Remaining quota is calculated as:

```text
100 - usedPercent
```

Rows are selected by duration:

- `300` minutes -> `5小时`
- around `10080` minutes -> `周限额`

## Logs

Logs are written to:

```text
%LOCALAPPDATA%\CodexQuotaTray\quota-tray.log
```

## Notes

The app prefers:

```text
%LOCALAPPDATA%\OpenAI\Codex\bin\codex.exe
```

It falls back to `codex.exe` on PATH only if the local install path is unavailable.
