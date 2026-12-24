# Free Game Launcher 1.0.1

Fixes for starting Battle.net games and for checking for updates.

## Download

- FreeGameLauncher-Setup-1.0.1.exe: the installer. Run it over 1.0.0; your library and settings are kept.
- FreeGameLauncher-1.0.1.exe: the portable version.

## Fixed

- Battle.net games now start when you press Play. Before, the app only opened Battle.net on the game's page, and you had to press Play there yourself.
- If Battle.net is closed when you press Play, the app opens it and starts the game as soon as Battle.net has signed in. This can take 10 to 20 seconds.
- Pressing Play on a game while another one is still starting no longer shows "still starting" with no way to cancel. The app stops waiting for the first game and starts the one you chose.
- Pressing Play while another game is running now says which game is running, and offers Stop tracking. That game keeps running; only its playtime stops being counted.
- Check for updates no longer says "Could not reach GitHub" when your connection is fine. GitHub allows only a few checks an hour from one internet address, and many providers share one address between their customers. The app now asks GitHub in a way that has no such limit.

If Check for updates in 1.0.0 shows "Could not reach GitHub", download and run FreeGameLauncher-Setup-1.0.1.exe once yourself. Later updates work from Settings.

## Known limits

- The app knows the Battle.net codes for current Call of Duty games, Overwatch, World of Warcraft, Diablo, Hearthstone, StarCraft and Heroes of the Storm. A game it does not know may still only open Battle.net. If that happens with your game, please report it.

# Free Game Launcher 1.0.0

The first release. Free Game Launcher shows all the games installed on your Windows PC in one library and starts any of them with one click. If a Steam game belongs to a different Steam account, it switches Steam to that account for you first.

## Download

- FreeGameLauncher-Setup-1.0.0.exe: the installer. It adds a Start menu entry and an optional desktop icon, and you can uninstall it from Windows settings. It does not need admin rights.
- FreeGameLauncher-1.0.0.exe: the portable version. Copy it anywhere and double-click it; nothing is installed.

Neither needs anything else installed. Windows 10 or 11, 64-bit.

## Your games in one place

- Finds games from Steam, Epic Games, Ubisoft Connect, GOG, Battle.net, EA app, Riot Client and the Xbox app (PC Game Pass) by itself.
- Game folders: point the app at folders with games that have no launcher, and every game in them is added, now and when new ones appear.
- Add any other game by choosing its .exe, or by dragging it onto the window.
- Notices when you install or uninstall a game and updates the library.
- Each launcher can be turned off, synced on its own, or pointed at a different folder in Settings.
- Cover pictures come from Steam's own cache, from Epic's store pictures for Epic games, from the Steam store for games from other launchers, and from Wikipedia for games not sold on Steam.

## Steam accounts

- Every Steam account saved on this PC shows on Home, with a Switch button.
- Play a game that belongs to another account and the app switches Steam to that account, then starts the game.
- Accounts that share the same Steam name show their login name, so you can tell them apart.

## Playtime

- Imports playtime and last played from Steam and Epic, and last played from Battle.net, so your history is there from the first start.
- Tracks every game you start from the app, including games from folders and games you added yourself.
- Home shows your playtime this week. A game's details show its total, this week, the number of sessions and the last session.
- Recently played on Home lists about 15 games, most recent first.

## Library

- Filter by launcher and by Steam account, mark favourites, hide games, add tags and notes, and rename games.
- Finds the same game listed twice and lets you keep one copy.
- Clear and scan again: takes out every game found by a launcher or folder and finds them all again. A backup is made first.

## The app

- Runs in the system tray. Minimising, closing and starting with Windows can each send it to the tray; all of these are in Settings.
- Light and dark themes, or the same as Windows.
- Check for updates in Settings, Advanced: the app downloads the newest release from GitHub and installs it.
- Back up, restore, and move your library to another PC.
- Your library stays on your PC. The app never stores passwords.

## Known limits

- EA app, Ubisoft Connect and Riot Client do not keep playtime where the app can read it, so only games started from the app are counted for them.
- Starting games through Battle.net, EA app, Riot Client and the Xbox app has not been tested on a real PC yet.
- The app is not code signed yet. Windows may show "Windows protected your PC" the first time; choose More info, then Run anyway.
- On PCs where Smart App Control is turned on (Windows Security, App and browser control), Windows blocks apps that are not signed and not yet known to Microsoft, with no option to run them. This release will be blocked there until it is signed.
