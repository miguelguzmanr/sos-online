# Sea of Stars Online Co-op

[![Latest release](https://img.shields.io/github/v/release/miguelguzmanr/sos-online?label=release)](https://github.com/miguelguzmanr/sos-online/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/miguelguzmanr/sos-online/total)](https://github.com/miguelguzmanr/sos-online/releases)

Play **Sea of Stars: Sunset Edition** co-op online with your Steam friends. The game already has local co-op for up to three players; this mod lets players 2 and 3 join from their own PCs.

## Features

- **Up to three players** over Steam, using the game's own co-op. To the game, your friends are simply players 2 and 3.
- **Drop in, drop out.** Friends join a game in progress from a Steam invite or the friends list and take a party member; anyone can leave while the others keep playing.
- **Timed hits and blocks feel right online.** Each press is judged by when you made it, not when it reached the other PCs. The host chooses whether everyone can time every hit and block, as in the game, or each player times their own (**Team Timing**).
- **Native menus.** An **Online** entry on the title screen and pause menu, built from the game's own widgets.
- **Your saves stay yours.** Friends play on a copy of the host's save; their own saves are never touched.
- **Fixes itself.** If a friend's game gets out of sync, it corrects itself or rejoins in a few seconds.
- **Signed updates, on your terms.** The title screen shows the mod's version and says when an update is available; you choose when to install it.

## Screenshots

Taken from test sessions with three copies of the game on one PC, at 1280x720, with the test names Alex (the host), Sam and Robin. The game's own art and UI are untouched; the player bar, the notices on the right and the menus marked here are the mod's. Where two images sit side by side, they are the same moment on two players' PCs.

### Online menu

The title screen's **Online** entry: host, join a friend, pick the save, and settings with a line of help for each.

| | |
|---|---|
| ![The Online page on the title screen](docs/screenshots/online-menu.png) | ![Options, with help text](docs/screenshots/online-options.png) |

### Player bar

Who is playing, top left. In play it shows only each player's icon, plus a status when one matters; on pause screens and menus it adds names and words. **Joining** and **Wants to join** while a friend comes in, **Paused** while a player has their own pause screen open, **Waiting** when your game is waiting for that player's input (a slow connection).

| In play | On a pause screen | On a slow connection |
|---|---|---|
| ![Player bar in play: icons, Robin joining](docs/screenshots/bar-play.png) | ![Player bar with names: Alex paused, Robin wants to join](docs/screenshots/bar-names.png) | ![Player bar: Sam waiting](docs/screenshots/bar-waiting.png) |

### A pause screen of your own

Start opens a pause screen on your PC only; the game keeps running for everyone else, who see *[P1] Paused* on the right. The host's has **Let Robin In** while a friend waits, and Options, Players and End Co-op. **Pause for Everyone** opens the game's own pause menu on every PC, as in local co-op.

| Alex (host), paused | Sam, the same moment |
|---|---|
| ![The host's own pause screen, with Let Robin In](docs/screenshots/pause-host.png) | ![The game keeps running for Sam, with a Paused notice for P1](docs/screenshots/pause-friend.png) |

### Your character, your turn

In battles each player gets the turns of their own character, and the cursor stays on characters they control. A notice says whose turn it is. (Options → **Battles** → **Battle Turns**: **Original** is the game's own way, a random player each turn.) The host can take over a turn or pass it to another player from their battle pause page, for example when a friend is away.

| Alex: *Your turn* | Sam, the same moment: *[P1]'s turn* |
|---|---|
| ![Alex's turn, on Alex's PC](docs/screenshots/turn-host.png) | ![Alex's turn, on Sam's PC](docs/screenshots/turn-friend.png) |
| **Alex's battle pause page** | **Sam: *[P2] Your turn*** |
| ![The host's battle pause page: Take This Turn, Pass Turn](docs/screenshots/battle-menu-host.png) | ![Sam's turn, on Sam's PC](docs/screenshots/battle-menu-friend.png) |

### Team Timing

In the game anyone can press for any timed hit or block, and the best press counts. Options → **Battles** → **Team Timing** keeps that (**Original**, the default), or lets each player time their own: with **Hits Only** you block for your own character; with **None** you also time the hits of your own turns, and a combo is timed by the players of its characters. Characters nobody plays stay team-timed. The timed-hit panel on the right shows only the players whose presses count.

| Alex attacks: only Alex's row (a miss here) | Sam attacks: only Sam's row |
|---|---|
| ![Timed-hit panel with only P1's row](docs/screenshots/timing-host.png) | ![Timed-hit panel with only P2's row](docs/screenshots/timing-friend.png) |

### Timing meter

Options → **Preferences** → **Timing Meter** shows after every timed hit and block how early or late each player pressed, on a bar with the timing window. Online it also says how long your game waited for the others. It only shows the timing; it never changes it. Off by default, and only on your PC.

| Alex's hit, 50 ms late | Sam's hit, 17 ms late, on Sam's PC |
|---|---|
| ![Timing meter: P1 50 ms late](docs/screenshots/meter-host.png) | ![Timing meter: P2 17 ms late](docs/screenshots/meter-friend.png) |
| **Everyone presses for the same hit** | |
| ![Timing meter: three players, one hit, one row each](docs/screenshots/meter-all.png) | |

### Joining a game in progress

A friend can join while you play. Once the host lets them in, they join at the next area entry: everyone holds still for a moment while their game loads, then they take a party member.

| Everyone holds while Robin joins | Robin is in |
|---|---|
| ![Robin is joining. Hold on…](docs/screenshots/join-hold.png) | ![Robin plays, on Robin's PC](docs/screenshots/join-joined.png) |

### Playing together

| | |
|---|---|
| ![Assign Players, online: each player picks a character](docs/screenshots/assign-players.png) | ![Two players exploring, in sync](docs/screenshots/two-players.png) |
| ![Three players in one game](docs/screenshots/three-players.png) | |

## Installation

> [!WARNING]
> The only official download is the [Releases page](https://github.com/miguelguzmanr/sos-online/releases/latest) of this repository.

Everyone in a session needs **the same version of the mod** and of the game. Install it once; after that, update from the game's **Online** menu.

You need Sea of Stars on Steam (Windows) and `SosOnline-<version>.zip` from the [latest release](https://github.com/miguelguzmanr/sos-online/releases/latest).

1. **Install BepInEx 6 (IL2CPP).** Download [BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip) and extract it into the game folder, next to `SeaOfStars.exe`. To find the folder: Steam → right-click Sea of Stars → *Manage* → *Browse local files*.
2. **Start the game once from Steam** and wait for the title screen. The first start takes a minute or two longer while BepInEx prepares itself; a console window opens next to the game. Then quit.
3. **Extract the mod zip** into the same game folder. It adds `BepInEx\plugins\SosOnline\SosOnline.dll`.
4. Start the game from Steam. The title screen now has an **Online** entry.

<details>
<summary>Updates</summary>

The bottom-left corner of the title screen shows the mod's version, e.g. *sos-online 1.25.0*, and shows *(\<version\> available)* when there's a newer release. Nothing is downloaded until you ask:

1. Title screen → **Online** → **Options** → **Help** → **Check for Updates** → **Install**. The update is installed only if its signature matches.
2. **Restart** (through Steam), or **Later**: it runs from the next start.

At start the mod makes one request to GitHub to see whether there's a newer release; nothing personal is sent.

</details>

<details>
<summary>Updating by hand, uninstalling</summary>

- To update by hand, extract the new zip over the old one.
- To uninstall, delete `BepInEx\plugins\SosOnline`. To remove BepInEx too, delete `winhttp.dll` from the game folder.

</details>

## Playing

**Start from your own game.**
1. **Host:** pause → **Online** → **Open**, then **Invite**.
2. **Friend:** accept the invite, or use **Join Game** in the Steam friends list.
3. **Host:** pause → **Let Robin In**. When the party next enters an area, everyone holds still for a moment and reloads, and the friend takes a party member. **Return to Area Start** (same pause screen) lets them in at once; the area starts over.

The host's **Options** → **Co-op** → **Rejoin** decides how friends join: **Approval**, the default, as above; **Auto**, the same without asking (experimental); **Off** only while the host is on the title screen (the safest). **Open on Start** (same tab) opens your game to friends every time it starts.

**Or start together:** title screen → **Online** → **Host**; friends join, then **Load Game** and pick a save.

**During a session:**
- **Pause** (Start / Esc) pauses only your screen; the game keeps running for everyone. **Pause for Everyone** opens the game's own pause menu on every PC, e.g. for **Assign Players** (choose who plays whom).
- **Battles:** each player takes the turns of their own character, and a notice on the right says whose turn it is. The host can switch back to the game's own random turns in **Options** → **Battles** → **Battle Turns** → **Original**.
- **Timed hits and blocks:** anyone can time them, as in the game. With **Options** → **Battles** → **Team Timing** → **Hits Only** each player blocks for their own character; with **None** each player also times their own turns' hits. The host can change it during co-op (pause → **Options**); it applies from the next battle.
- The players and their connection show in the top-left corner. **Status Bar** (**Options** → **Preferences**) hides it during play (**Off**) or adds a detailed line (**Advanced**).
- **Timing Meter** (same places, off by default) shows after every timed hit and block how early or late each player pressed, to help you learn the timing.
- **Leave Co-op** (pause screen): your character goes back to the party AI and the others keep playing. The host's **End Co-op** ends it for everyone.
- A friend who joins a save they played before gets their last character in it back, if it's free.
- If a friend loses the connection, their game reconnects by itself for a minute and rejoins like above.
- **Host:** pause → **Players** removes a player. In a battle, Start opens a host page to take a stuck turn (**Take This Turn**) or pass it to the next player.
- Use a gamepad or keyboard; the mouse is not synchronized.
- Saves made during co-op are the host's. Options (volume, display) stay each PC's own.

**Backups.** The mod keeps old versions of your saves, so a save that gets overwritten isn't lost. They're in your save folder (`%USERPROFILE%\AppData\LocalLow\Sabotage Studio\Sea of Stars`), under `SosOnlineBackup`:
- `Saves`: earlier versions of each of your save files (the last 50, plus one per day for 30 days).
- `Session saves`: the same for the host's saves your game played during co-op.
- `Sessions`: the saves as they were when co-op started, ended, or got out of sync.

To go back to one, quit the game and copy the file over the one in the save folder, renamed to its original name (for example `Autosave_SOS_SaveSlot0.sos`).

## Known limitations

- A friend joining mid-session waits until the party enters a new area (or the host returns to the area start); then everyone holds still for a moment and sees a short fade.
- If the host leaves, the session ends.
- If one PC can't keep 60 fps, everyone slows down with it.
- Tested mostly on one PC with several game instances; real sessions over Steam are still being shaken out. Reports are welcome.

## Something went wrong?

**Friends:** choose **Send Logs to Host** (**Options** → **Help**, from the pause screen or the title screen's **Online** page). Your game sends your recent logs, a copy of the session's save, and a crash dump if the game crashed, to the host only.

**Host:** press **F8** → **Open logs folder** (or **Options** → **Help** → **Open Logs Folder**), and attach the newest `sosonline-*.log` and `state-*.log` to an [issue](https://github.com/miguelguzmanr/sos-online/issues), with roughly what happened and when. The logs contain the Steam names of the players in the session; nothing else personal.

## Credits

- [BepInEx](https://github.com/BepInEx/BepInEx), [Il2CppInterop](https://github.com/BepInEx/Il2CppInterop) and [HarmonyX](https://github.com/BepInEx/HarmonyX), which make the mod possible.
- [Sabotage Studio](https://sabotagestudio.com/), for Sea of Stars and its local co-op. This mod is unofficial and not affiliated with Sabotage Studio.

---

Building from source, how it works and how it's tested: see [CLAUDE.md](CLAUDE.md), [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) and [docs/TESTING.md](docs/TESTING.md).
