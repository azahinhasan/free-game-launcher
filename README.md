# Free Game Launcher

A Windows desktop app that shows every installed game (Steam, Epic, Ubisoft, GOG, Battle.net, EA app, Riot, your game folders and manually added) in one library and starts any of them with one click. If a Steam game belongs to an account that is not signed in, it switches Steam to the right account first.

Built with C# / .NET 10 and WPF. Windows only.

## Requirements

- Windows 10 or 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (version pinned in [global.json](global.json))
- Optional: Visual Studio 2026 or VS Code with the C# Dev Kit

Users of the published app do **not** need .NET installed; the build is self-contained.

## Project layout

```text
FreeGameLauncher.slnx
  src/FreeGameLauncher.Core      all logic: models, sync, accounts, launching, settings, storage
  src/FreeGameLauncher.Cli       command-line tool (fgl.exe) used to prove each feature
  src/FreeGameLauncher.App       WPF app (FreeGameLauncher.exe)
  tests/FreeGameLauncher.Tests   xUnit tests and fixture files
  docs/FINDINGS.md               what was confirmed on the real PC
```

## Develop

```powershell
dotnet build                                          # build everything
dotnet test                                           # run tests
dotnet run --project src/FreeGameLauncher.App         # run the app
dotnet run --project src/FreeGameLauncher.Cli -- doctor   # run a CLI command
```

### CLI commands

The CLI (`fgl`) proves each feature without the UI. It uses the same data folder as the app.

| Command | What it does |
|---|---|
| `doctor` | Check Steam and the registry |
| `scan steam` | List installed Steam games and their owner account |
| `accounts` | List saved Steam accounts (`*` = signed in) |
| `switch <account>` | Switch Steam to an account (login name, display name or SteamID64). **Closes and restarts Steam** |
| `play <appid> [account]` | Start a Steam game, switching account first if needed, and track playtime |
| `sync` | Scan all launchers and update the library |
| `list [--all]` | List the library (`--all` includes hidden, removed and not installed) |

Example: `dotnet run --project src/FreeGameLauncher.Cli -- scan steam`

### Hot reload

```powershell
dotnet watch --project src/FreeGameLauncher.App
```

`dotnet watch` applies C# code changes to the running app without restarting it. If a change can't be applied live (for example adding a new class field in some cases), it asks to restart; press `a` to always restart automatically.

XAML changes are **not** hot reloaded by `dotnet watch`; it rebuilds and restarts the app for them. For live XAML editing, run the app from Visual Studio (F5) with XAML Hot Reload turned on.

The CLI and tests also work with watch:

```powershell
dotnet watch --project src/FreeGameLauncher.Cli -- doctor
dotnet watch test
```

## Build a release exe

```powershell
dotnet publish src/FreeGameLauncher.App -c Release -r win-x64 --self-contained
```

Output: `src/FreeGameLauncher.App/bin/Release/net10.0-windows/win-x64/publish/FreeGameLauncher.exe`. Copy the whole `publish` folder; the exe needs the files next to it.

For one single exe file instead of a folder:

```powershell
dotnet publish src/FreeGameLauncher.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Do not turn on trimming (`PublishTrimmed`); WPF does not support it.

## Build an installer

No installer is set up yet. The plan is to wrap the `publish` folder above with an installer tool such as [Inno Setup](https://jrsoftware.org/isinfo.php): publish first, then point the Inno Setup script at the `publish` folder to produce `FreeGameLauncher-Setup.exe`.

## Data

The app stores its data in `%LocalAppData%\FreeGameLauncher` (library database, settings, covers, backups, logs).
