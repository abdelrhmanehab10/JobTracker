# WinTrack (Windows Activity Tracker)

WinTrack is a Windows-first, local-only activity tracker designed as a privacy-focused replacement for ActivityWatch.

## MVP features implemented

- Foreground app/window tracking (process + title, best-effort exe path)
- Idle/AFK detection using Windows last-input time
- Durable local storage (SQLite with WAL journaling)
- Tray application lifecycle (background run, quick controls, dashboard entry)
- Local dashboard and API on `http://127.0.0.1:47391`
- Export (`CSV`/`JSON`) and JSON import endpoints
- Optional browser collector endpoint with token auth
- Startup on login registration (best-effort, no admin)

## Important environment note

In restricted environments, set:

```powershell
$env:WINTRACK_DATA_ROOT = "D:\apps\time-track\.runtime-data"
```

Without this, the app uses `%LocalAppData%\WinTrack` by default.

## Run

```powershell
$env:DOTNET_CLI_HOME='D:\apps\time-track\.dotnet'
$env:NUGET_PACKAGES='D:\apps\time-track\.nuget'
$env:WINTRACK_DATA_ROOT='D:\apps\time-track\.runtime-data'
dotnet run --project src/WinTrack.App/WinTrack.App.csproj
```

Open dashboard: `http://127.0.0.1:47391/dashboard`

## API quick reference

- `GET /health`
- `GET /api/v1/summary?from=<iso>&to=<iso>&groupBy=app|title|idle|category`
- `GET /api/v1/timeline?from=<iso>&to=<iso>&bucketMinutes=15`
- `GET /api/v1/recent`
- `GET /api/v1/categories`
- `POST /api/v1/categories` body `{ "name": "Client A", "matchAny": ["jira", "clienta.com"] }`
- `DELETE /api/v1/categories/{name}`
- `POST /api/v1/private-mode` body `{ "enabled": true|false }`
- `POST /api/v1/export` body `{ "format": "json|csv", "fromUtc": null, "toUtc": null }`
- `POST /api/v1/import` body `{ "path": "D:\\path\\events.json" }`
- `POST /api/v1/browser/events` (token required, optional module)

## Config

Config file is created at `<data root>/config.json`.

Defaults:

- `heartbeatSeconds`: 5
- `pollSeconds`: 1
- `idleThresholdSeconds`: 300
- `browserCollectorEnabled`: false
- `privateMode`: false
- `excludedApps`: []
- `redactTitlePatterns`: []
- `categories`: []

## Browser extension (optional)

See `browser-extension/README.txt`.

Token is written to `<data root>/browser-token.txt` and must be configured in extension local storage.

## Storage format

- Database: `<data root>/data/wintrack.db`
- Engine: SQLite (`Microsoft.Data.Sqlite`)
- Safety: WAL mode + `synchronous=FULL`
