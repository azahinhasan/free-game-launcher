<div align="center">

# Free Game Launcher

**All your PC games in one place. It switches to the right Steam account for you.**

[![Latest version](https://img.shields.io/github/v/release/azahinhasan/free-game-launcher?label=version&labelColor=17211C&color=7FE0A8)](https://github.com/azahinhasan/free-game-launcher/releases/latest)
[![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-202D26?labelColor=17211C)](https://github.com/azahinhasan/free-game-launcher/releases/latest)
[![License: MIT](https://img.shields.io/github/license/azahinhasan/free-game-launcher?labelColor=17211C&color=202D26)](LICENSE)

[<img src="docs/images/download.svg" alt="Download for Windows" width="280" height="56">](https://github.com/azahinhasan/free-game-launcher/releases/latest)

</div>

![Free Game Launcher: Home with recently played games, Steam accounts, weekly playtime, a Steam account switch in progress and the game details panel](docs/images/preview.png)

## What it does

- **One library for every launcher.** Finds your games from Steam, Epic Games, Ubisoft Connect, GOG, Battle.net, EA app, Riot Client and the Xbox app (PC Game Pass) by itself, plus any folders of games without a launcher and any .exe you add.
- **Steam account switching.** Click Play on a game owned by another Steam account and the app switches Steam to that account, then starts the game.
- **Playtime.** Imports your history from Steam, Epic and Battle.net, tracks every game you start from the app, and shows what you played this week.
- **Stays up to date.** Notices installs and uninstalls, finds the same game listed twice, and fetches missing covers.
- **Yours, on your PC.** The library stays in `%LocalAppData%\FreeGameLauncher`. The app never stores passwords, and only a game's name or ID is sent to the Steam store, Epic's picture server or Wikipedia to find a cover (you can turn that off).
- **Updates.** Settings, Advanced, Check for updates looks for a newer release on GitHub, downloads it and installs it.

## Install

1. Open the [latest release](https://github.com/azahinhasan/free-game-launcher/releases/latest) and download **FreeGameLauncher-Setup-&lt;version&gt;.exe**.
2. Run it. It installs for your Windows user without admin rights and adds a Start menu entry.
3. Start Free Game Launcher. It finds your launchers and games on the first start.

There is also a portable **FreeGameLauncher-Portable-&lt;version&gt;.exe** that runs without installing. Neither needs .NET or anything else installed.

> **Windows protected your PC?** The app is not code signed yet, so Windows SmartScreen may warn the first time. Choose **More info**, then **Run anyway**. On PCs with Smart App Control turned on, Windows blocks unsigned apps completely until the app is signed.

To update, install the newer setup over the old one; your library and settings are kept. To uninstall, use Windows Settings, Apps.

## Supported launchers

| Launcher | Finds games | Playtime from the launcher | Last played from the launcher |
|---|---|---|---|
| Steam | Yes, every library folder | Yes, all saved accounts | Yes |
| Epic Games | Yes, old and new launcher | Yes | Yes |
| Battle.net | Yes | No | Yes |
| Ubisoft Connect | Yes | No | No |
| EA app | Yes | No | No |
| GOG | Yes | No | No |
| Riot Client | Yes | No | No |
| Xbox app / PC Game Pass | Yes | No | No |
| Game folders and added .exe files | Yes | No | No |

Every game started from the app has its playtime tracked, whatever launcher it comes from.

---

## For developers

Built with C# / .NET 10 and WPF. Windows only. Release notes are in [RELEASE_NOTES.md](RELEASE_NOTES.md), and what was checked on a real PC is in [docs/FINDINGS.md](docs/FINDINGS.md).

### Requirements

- Windows 10 or 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (version pinned in [global.json](global.json))
- Optional: Visual Studio 2026 or VS Code with the C# Dev Kit

Users of the published app do **not** need .NET installed; the build is self-contained.

### Project layout

```text
FreeGameLauncher.slnx
  src/FreeGameLauncher.Core      all logic: models, sync, accounts, launching, settings, storage
  src/FreeGameLauncher.Cli       command-line tool (fgl.exe) used to prove each feature
  src/FreeGameLauncher.App       WPF app (FreeGameLauncher.exe)
  tests/FreeGameLauncher.Tests   xUnit tests and fixture files
  docs/FINDINGS.md               what was confirmed on the real PC
```

### Set up from scratch

Step by step on a new Windows PC:

1. Install [Git](https://git-scm.com/download/win).
2. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). Check it in a new terminal:

   ```powershell
   dotnet --version   # must match the version in global.json, or be a newer 10.0 patch
   ```

3. Get the code and go into it:

   ```powershell
   git clone https://github.com/azahinhasan/free-game-launcher.git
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

### Run for development

```powershell
dotnet run --project src/FreeGameLauncher.App         # build and start the app
dotnet watch --project src/FreeGameLauncher.App       # same, with hot reload (see below)
dotnet test                                           # run the tests
dotnet run --project src/FreeGameLauncher.Cli -- doctor   # run a CLI command
```

In Visual Studio: open `FreeGameLauncher.slnx`, set **FreeGameLauncher.App** as the startup project and press F5.

Only one copy of the app runs at a time, so close the installed app before starting a development build.

#### CLI commands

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

#### Hot reload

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

### Build the installable exe and the installer

One command builds both (users need nothing else installed):

```powershell
.\publish.ps1
```

If PowerShell blocks the script, run `powershell -ExecutionPolicy Bypass -File .\publish.ps1` instead.

Output, in the `installable` folder at the root of the repo (not committed to git):

```text
installable\FreeGameLauncher-Setup-1.1.0.exe   installer: Start menu entry, optional desktop icon, uninstaller
installable\FreeGameLauncher-Portable-1.1.0.exe         portable app: copy it anywhere and double-click it
installable\OFL.txt                            licence of the Space Grotesk font, keep it next to the portable exe
```

The number in the file names is the app version. To make a new version, change `<Version>` in [Directory.Build.props](Directory.Build.props) and run the script again. An installer with a higher version updates the installed app in place.

The installer needs [Inno Setup 6](https://jrsoftware.org/isdl.php) on the build PC; without it the script makes only the portable exe and says so. The installer script is [setup-script/FreeGameLauncher.iss](setup-script/FreeGameLauncher.iss). It installs for the current user without admin rights (or for all users, if chosen), asks to close a running copy first, and on uninstall removes the startup entry and asks whether to delete the library in `%LocalAppData%\FreeGameLauncher` (the default keeps it).

The exe is about 75 MB because it carries .NET with it. Do not turn on trimming (`PublishTrimmed`); WPF does not support it.

#### Code signing

Without a signature, Windows SmartScreen warns "Windows protected your PC" (users can still run the app), and on PCs with **Smart App Control** on, Windows blocks the app with no way around it. Only a code signing certificate from a certificate authority in Microsoft's Trusted Root Program fixes that; a self-made certificate does not, and even a real one builds SmartScreen reputation over a few weeks of downloads. Options: an OV certificate from a certificate authority, or Microsoft's Azure Artifact Signing (open to individual developers in the USA and Canada only). Then:

```powershell
.\publish.ps1 -CertThumbprint <sha1 thumbprint>   # certificate in your Windows certificate store, or a token
$env:FGL_CERT_PASSWORD = '...'; .\publish.ps1 -CertFile C:\keys\code.pfx   # .pfx file
```

The script signs, with SHA-256 and a timestamp, every file of ours that is not already signed (the app, its libraries such as SQLite and Serilog, the portable exe), and Inno Setup signs the installer and the uninstaller, using `signtool.exe` from the Windows SDK. Smart App Control checks every file that runs, so all of them must be signed. The installer installs the normal folder build rather than the single exe, because the single exe unpacks its SQLite library into a temp folder at every start, which Smart App Control blocks and antivirus scanners distrust. Never commit the certificate; `*.pfx` and `*.p12` are in `.gitignore`.

### Publish a release

1. Change `<Version>` in [Directory.Build.props](Directory.Build.props) and add the changes to [RELEASE_NOTES.md](RELEASE_NOTES.md).
2. Run `.\publish.ps1` (with a certificate, if you have one).
3. On GitHub, draft a new release with the tag `v<version>` (for example `v1.0.0`), paste the release notes, and attach `installable\FreeGameLauncher-Setup-<version>.exe` and `installable\FreeGameLauncher-Portable-<version>.exe`.
4. Publish it. The version badge and the Download button at the top of this page point to the newest release by themselves.

Installed copies find the release under Settings, Advanced, Check for updates. They read the newest release from GitHub, so keep the tag as `v<version>` and the setup file name as `FreeGameLauncher-Setup-<version>.exe`, and do not mark the release as a pre-release (pre-releases are not offered).

### Data

The app stores its data in `%LocalAppData%\FreeGameLauncher` (library database, settings, covers, backups, logs).

## License

[MIT](LICENSE). The Space Grotesk font is under the SIL Open Font License ([OFL.txt](src/FreeGameLauncher.App/Fonts/OFL.txt)).
