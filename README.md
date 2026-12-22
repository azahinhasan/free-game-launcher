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

## Set up from scratch

Step by step on a new Windows PC:

1. Install [Git](https://git-scm.com/download/win).
2. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). Check it in a new terminal:

   ```powershell
   dotnet --version   # must match the version in global.json, or be a newer 10.0 patch
   ```

3. Get the code and go into it:

   ```powershell
   git clone <repo-url> free-game-launcher
   cd free-game-launcher
   ```

4. Restore packages, build, and run the tests (all must pass):

   ```powershell
   dotnet restore
   dotnet build
   dotnet test
   ```

5. Start the app (see [Run for development](#run-for-development)). On the first start it finds your launchers and games by itself; its data goes to `%LocalAppData%\FreeGameLauncher`.

To start over with an empty app, close it and delete `%LocalAppData%\FreeGameLauncher`.

## Run for development

```powershell
dotnet run --project src/FreeGameLauncher.App         # build and start the app
dotnet watch --project src/FreeGameLauncher.App       # same, with hot reload (see below)
dotnet test                                           # run the tests
dotnet run --project src/FreeGameLauncher.Cli -- doctor   # run a CLI command
```

In Visual Studio: open `FreeGameLauncher.slnx`, set **FreeGameLauncher.App** as the startup project and press F5.

Only one copy of the app runs at a time, so close the installed app before starting a development build.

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

## Build the installable exe

One command builds a single self-contained exe (users need nothing else installed):

```powershell
.\publish.ps1
```

If PowerShell blocks the script, run `powershell -ExecutionPolicy Bypass -File .\publish.ps1` instead.

Output, in the `installable` folder at the root of the repo (not committed to git):

```text
installable\FreeGameLauncher-0.1.0.exe   the app; copy it anywhere and double-click it
installable\OFL.txt                      licence of the Space Grotesk font, keep it next to the exe
```

The number in the file name is the app version. To make a new version, change `<Version>` in [Directory.Build.props](Directory.Build.props) and run the script again.

The exe is about 75 MB because it carries .NET with it. Do not turn on trimming (`PublishTrimmed`); WPF does not support it.

No setup wizard is made yet. To add one later, point an installer tool such as [Inno Setup](https://jrsoftware.org/isinfo.php) at the exe above.

## Data

The app stores its data in `%LocalAppData%\FreeGameLauncher` (library database, settings, covers, backups, logs).
