# Installation and Run Guide

## Requirements

- Windows 10/11
- .NET SDK 8.0 or newer

## 1. Open the project folder

```powershell
cd D:\apps\time-track
```

## 2. Set local runtime paths (recommended)

```powershell
$env:DOTNET_CLI_HOME='D:\apps\time-track\.dotnet'
$env:NUGET_PACKAGES='D:\apps\time-track\.nuget'
$env:WINTRACK_DATA_ROOT='D:\apps\time-track\.runtime-data'
```

These keep caches and app data inside the project folder.

## 3. Restore and run

```powershell
dotnet restore WinTrack.sln
dotnet run --project src/WinTrack.App/WinTrack.App.csproj
```

## 4. Open the dashboard

- http://127.0.0.1:47391/dashboard

## Notes

- If `WINTRACK_DATA_ROOT` is not set, data is stored under `%LocalAppData%\WinTrack`.
- Optional browser collector details are in `browser-extension/README.txt`.
