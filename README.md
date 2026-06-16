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

The app shows a small always-on-top panel near the bottom right and a tray icon. Left-click the tray icon to show or hide the panel. Right-click for refresh, startup, log folder, and exit.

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
