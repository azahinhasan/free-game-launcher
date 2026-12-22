# Findings on the real PC

Each **[verify]** item from `plan.md`: what was checked, when, and what was found. Login names and SteamIDs are left out on purpose.

Steam client checked on 2026-12-22 (Windows 11, Steam installed in `C:\Program Files (x86)\Steam`, 6 saved accounts, 3 libraries).

| Item | Date | Result |
|---|---|---|
| `HKCU\Software\Valve\Steam\SteamPath` | 2026-12-22 | Confirmed. Uses forward slashes and lower case (`c:/program files (x86)/steam`); normalise before use. `SteamExe` is also there. |
| `steamapps\libraryfolders.vdf` | 2026-12-22 | Confirmed. Root `libraryfolders`, children `"0"`, `"1"`, … each with `path` (escaped backslashes) and an `apps` map of appid → size. The Steam folder itself is listed as library `"0"`. |
| `appmanifest_*.acf` fields | 2026-12-22 | Confirmed: `appid`, `name`, `installdir`, `StateFlags` (4 = installed), `SizeOnDisk`, `LastOwner` (SteamID64), also `LastPlayed`. |
| `loginusers.vdf` keys | 2026-12-22 | Root `users`, children keyed by SteamID64 with `AccountName`, `PersonaName`, `RememberPassword`, `WantsOfflineMode`, `SkipOfflineModeWarning`, **`AutoLogin`**, `timestamp` (lower case). **No `mostrecent` and no `AllowAutoLogin` on this Steam version.** The signed-in account has `AutoLogin` = 1, others 0. The switcher sets `AutoLogin` and also `mostrecent`/`AllowAutoLogin` only when those keys exist. |
| `HKCU\Software\Valve\Steam\AutoLoginUser` | 2026-12-22 | Confirmed, holds the login name of the auto-login account. |
| `HKCU\Software\Valve\Steam\RememberPassword` | 2026-12-22 | **Not present** in the registry on this version. The switcher still writes it (harmless) since older versions read it. |
| `ActiveProcess\ActiveUser` | 2026-12-22 | Confirmed. DWORD holding the 32-bit account ID (SteamID64 − 76561197960265728) of the signed-in account. |
| `RunningAppID` | 2026-12-22 | **Different from the plan:** it is a DWORD value on `HKCU\Software\Valve\Steam` itself, not a subkey. Holds the running game's appid, 0 when none. |
| `userdata\<accountId>\config\localconfig.vdf` | 2026-12-22 | Confirmed. Per-app data at `UserLocalConfigStore/Software/Valve/Steam/apps/<appid>` with `LastPlayed` and `Playtime`. Key casing varies (`Apps` vs `apps`), so match without case. Entries also exist for apps never played (cloud state only), so only `LastPlayed`/`Playtime` > 0 count. |
| Cover cache `appcache\librarycache` | 2026-12-22 | **Layout changed:** one folder per appid, `librarycache\<appid>\library_600x900.jpg` (sometimes inside a hash-named subfolder). The old flat `<appid>_library_600x900.jpg` is checked too. |
| Wide picture for Home (`library_hero`) | 2026-12-22 | `librarycache\<appid>\library_hero.jpg` (992 of the cached apps on this PC have one). Used for the large game on Home; the cover is used when it is missing. |
| Epic manifests | 2026-12-22 | Not checked: Epic Games Launcher is not installed on this PC. Scanner follows the plan's field list; tested with fixtures only. |
| Ubisoft registry | 2026-12-22 | Confirmed: `HKLM\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\<gameId>` with `InstallDir` (forward slashes, trailing slash). 6 games found. |
| GOG registry value names | 2026-12-22 | Not checked: GOG Galaxy is not installed on this PC. Scanner reads `gameName`, `path`, `exe`, `launchCommand`, `workingDir`; tested with fixtures only. |
| "Ask which account to use on startup" | – | Not checked yet: needs the phase 1 switch test on the real PC. |
| `loginusers.vdf` round-trip | 2026-12-22 | A copy of the real file edited by `SteamAccountSwitcher.EditLoginUsers` keeps every key and value. Only whitespace changes (one tab between key and value instead of two), which Steam's parser ignores. |
| Phase 1 switch on the real PC (A → B → A × 5) | – | **Not run yet.** It closes Steam and changes the signed-in account, so it needs the owner at the PC: `fgl switch <account>`, `fgl play <appid>`. Covered by tests with a fake Steam. |
| Launcher links (open in launcher, uninstall) | – | `steam://nav/games/details/<appid>` and `steam://uninstall/<appid>` are standard Steam links. Epic (`com.epicgames.launcher://store/library`), Ubisoft (`uplay://`) and GOG (`goggalaxy://openGameView/<id>`) links are **not verified**: those launchers are not installed here. |
| Cover download | 2026-12-22 | Steam covers come from the local cache first; missing ones download from `shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/<appid>/library_600x900.jpg`. Games from other launchers get a plain title tile unless the user sets a cover. |
