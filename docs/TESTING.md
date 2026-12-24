# Testing

The test scripts, their flags and how runs stay in the background. The rules every run follows are in [CLAUDE.md](../CLAUDE.md), *Testing*; how the mod works is in [ARCHITECTURE.md](ARCHITECTURE.md).

## Unit tests

`SosOnline.Tests\` (xUnit, net6.0) tests the modules that use no game types, compiling their source files directly (the plugin itself needs the game's interop assemblies). Today that is `Net/ScheduledEvents.cs`: a replay gives the same schedule as live play, encode/decode round trips, the trim at area entry, who receives a decision (a joiner replaying included), late events, and what a drop-in gets. And `Net/JoinTracker.cs`: one test per drop-in path (catch-up, reload in place with Approval and Auto, return to the area start, postponed and cancelled reloads, re-syncs and their hold, leaving, co-op stopping, which save transfer counts). And `Net/GuestJoin.cs`, the guest's side: a start from the title screen, catch-up, reload, approval, a failed replay, a postponed reload, a rejoin by replay and by reload, leaving, co-op stopping mid-replay or out of sync, the title screen, a welcome during the run. And `Net/BarrierReports.cs`, the host's side of the load, level-up and additive barriers: a release once every PC in the session got there, a PC that left not waited for, release order, a repeated report, clearing. And `Lockstep/LockstepEngine.cs` with a fake game per PC (`ILockstepGame`): every PC applying the same input and seed on every frame, the delay between capture and frame, Input Delay changes up and down on one frame (no input lost or repeated, empty frames when it grows), the players' hold, a player leaving, a replay of a player who left and rejoined (findings §30), a stall failing, scheduled actions. And `Net/Messages.cs`: every typed message encodes to the bytes the hand-written code sent (protocol 28) and reads back what was written. No game, no game folder:

```powershell
dotnet test SosOnline.Tests
```

## Game tests

`tests\` runs two game instances on one PC over loopback UDP (no Steam networking), with scripted input, screenshots and per-frame state logs in `BepInEx\SosOnline\`.

| Script | What it checks |
|---|---|
| `tests\solo.cmd` | Hosts with no guests, starts from save 0, screenshots, quits. |
| `tests\two-instance.cmd` | Host (UDP 27100) and guest (27101): handshake, save mirroring, synced start. Set `SCRIPT_HOST`/`SCRIPT_GUEST` to input scripts in `tests\scripts\`. |
| `tests\uitest.cmd` | Screenshots of the title screen Online menu, hosts a real Steam lobby, leaves. |
| `tests/ab-run.sh` | Runs solo battle instances in parallel (each `"port\|flags"`), e.g. timing bots with and without `--sosonline-nocomp`. |
| `tests/battle-map.sh`, `tests/map-results.sh` | Maps the game's timed-hit and block grading: one run per press offset. |
| `tests/battle-live.sh` | Two instances, a battle on both from frame 1500: prints the guest's corrections and mismatches (finding 8). |
| `tests/dropin.sh` | Three instances: a third player joins 30 s in (`JOIN_DELAY`). `HOSTFLAGS`/`JOINFLAGS` add flags, e.g. `--sosonline-nocatchup` (reload in place), `--sosonline-loadatjoin`, `--sosonline-play=0` (join from its own game). Reloads join anywhere (`--sosonline-dropinanywhere`) unless `DOOR=F`: then at a synced test door on frame F. Compares both guests' states with the host's. |
| `tests/host-joins.sh` | The host's join decisions no other test reaches, each a `tests/dropin.sh` run: `approval` (Join Mode Approval; the host lets the joiner in from its pause screen), `return` (a reload joiner with no area entry ahead; the host chooses Return to Area Start), `endmidjoin` (the host ends co-op 60 frames into the joiner's catch-up replay), `postpone` (a reload joiner's join frame falls in a level load: the join is postponed and the next reload takes it), `endmidreload` (the host ends co-op 2 frames after picking a reload joiner). Prints both join trackers' states, the pause screen choices and the drop-in checks. `tests/dropin.sh` takes `HOSTONLY` (flags for the host alone) and `ANYWHERE=0` (no area entry for a reload joiner) for these. |
| `tests/dropin-two.sh` | Host alone, then two joiners in one area; both catch up from the same area entry. With `DOOR=F`, a short `JOIN2_DELAY` and reloads (as in the sweep's `dropin-two-door`), both are waiting at a synced test door and join with one reload. |
| `tests/stage1.sh` | The host plays its own save with the lobby open; guest A joins, leaves from the pause screen (co-op to solo), guest B joins later. |
| `tests/menu-stutter.sh` | Broken character positions are put back, and the Menu opens and closes on the same frames while only the guest's PC stutters. Prints `ok`/`FAIL` lines; `SAVE=` names a save, else the newest autosave of slot 0. |
| `tests/takeover.sh` | A friend who joined by replay takes a character over while the leader plays an idle animation on the friend's PC only: the character faces the same way on both (findings §39). Prints `ok`/`FAIL` lines; `EXTRA=--sosonline-nosnapfacing` shows the failure. |
| `tests/menu-status.sh` | Pause screen and menu notice while a third player catches up. |
| `tests/battle-turns.sh` | A battle where both players take turns over a simulated lagged link (`LAG`, `JITTER`, `SPIKES`); prints both PCs' turn decisions and the first differing snapshot. Run it 3–4 times: battle splits are intermittent. |
| `tests/level-up.sh` | Two players win a battle that ends in a level up (enemies die on one hit). Prints who chose each bonus on both PCs: with `OWN=1` (Custom) each character's owner, with `OWN=0` (Original) P1, as in the game. Pass: identical `[levelup]` lines, 0 snapshots differ. `GUESTFLAGS=--sosonline-slowcleanup=6` (the sweep's `level-up-slow`): the guest unloads the scene and frees memory late (findings §38). |
| `tests/team-timing.sh` | A battle where the guest's bot presses for every character's hits and blocks and the host's never does: prints which presses counted under `MODE=none\|hitsonly\|original` and checks both PCs agree. `MANUAL=1 VISIBLE=1`: you play the host; the guest only confirms its menus. |
| `tests/save-sync.sh` | A manual save (`SAVER=host` or `guest`) over a lagged link; both PCs must open and close the question on the same frames. |
| `tests/resync.sh` | A forced divergence (`DIVERGE`): the guest rejoins by replay (or a reload); compares it with the host afterwards. `EXTRA=--sosonline-hpdivergeagain` makes the replay diverge too (the reload fallback). The sweep also runs it from the `midgame-necromancer` fixture (`resync-slowload`), whose load only ends once game time runs (findings §37). |
| `tests/catchup-decisions.sh` | Host decisions reach a joiner who catches up: a battle with a turn command (`TURNCMD`), a forced divergence (`DIVERGE`) so the guest rejoins by replay across it, and Team Timing / Team Bonus changes while it replays (`ONCATCHUP`). Prints any host decision the guest didn't run and compares the PCs after the rejoin. |
| `tests/rejoin-twice.sh` | Two rejoins in one area (findings §30): three players on the World Map (`endgame-worldmap`), P2 out of sync at `D2` and rejoining, then P3 at `D3`, whose replay must play P2's leave and rejoin too. Prints who owns which character on each PC and compares each guest with the host after its rejoin. `P2X=--sosonline-hpdivergeagain` tries the reload fallback. Not in the sweep. |
| `tests/rejoin-after-join.sh` | A friend who joined mid-session with Join Mode `MODE` (default `auto`, the players' setting rather than the tests' `catchup`) goes out of sync at `DIVERGE` and must rejoin by replay, not by a reload. Prints how it rejoined and compares it with the host afterwards. |
| `tests/reconnect.sh` | A guest's network drops for 8 s (`DROP=F:S`) mid-session; it reconnects by itself and rejoins (`MODE`, default `auto`). Compares it with the host after the rejoin. |
| `tests/rules-sync.sh` | The host's settings reach every PC however it joins: from the title screen, catching up, a reload in place (joiner and guests already in), two joiners at one area entry, a reconnect, a rejoin by replay. Each case runs one of the scripts above with the host on non-default Battle Turns and Team Timing (`TURNS`, `TEAM`), Team Timing changed mid-co-op on frame `CHANGE` (to `TEAM2`). Every snapshot carries a `rules` field, so a PC whose settings differ reports it as out of sync; pass: every PC's rules match the host's on every frame. `tests/rules-sync.sh reload` runs one case. |
| `tests/sweep.sh` | Every test above that checks the session, one after another (about an hour), plus leaving, ending, Assign Players, camping and the title-screen menus: the check before a release. Results, logs and state logs per test in `BepInEx/SosOnline/sweep`. |
| `tests/yeet.sh` | A level loaded during play: from `SAVE` (an autosave next to the Evermist Island golems) both PCs start the golem's throw at `YEET`; prints the additive barrier's steps and compares the snapshots. `DIVERGE=F` makes the guest rejoin by replay across it. |
| `tests/spike-b.sh` | Records a run, replays it from the area entry autosave, compares every frame. |
| `tests/three-player-battle.sh`, `-combos.sh`, `-menus.sh`, `-fishing.sh`, `-endgame.sh`; `tests/rejoin-paused.sh` | Three-player runs from the save fixtures in `tests/saves/` (battle, combos, menus and camping, fishing, the endgame world map; a rejoin while paused). Not in the sweep; `tests/saves/README.md` says which fixture each uses. |
| `tests/readme-shots.sh` | Retakes the README screenshots (crops with `tests/crop-shot.py`). |

Battle flags: `--sosonline-encounter=F` starts the nearest encounter on lockstep frame F (every peer). `--sosonline-bot` confirms menus and presses timed hits `--sosonline-botoffset` frames after the impact it sees; `--sosonline-bot=menu` only confirms menus. `--sosonline-botblock=N` blocks N frames after the block window opens on this PC (the window opens about 90 frames before the hit). `--sosonline-trace` logs the combat timing calls, and `--sosonline-nocomp` disables client-side timing.

Session flags:

| Flag | Effect |
|---|---|
| `--sosonline-leave=F` | Guest leaves over the network on frame F. |
| `--sosonline-kill=F` | Guest's process is killed on frame F. |
| `--sosonline-pauseleave=F` | Synced pause-menu leave of P2 on frame F. |
| `--sosonline-assigntest=F` | Opens Assign Players on frame F (from the game's pause menu, or directly when it isn't open; pass it to every instance). |
| `--sosonline-endsession=F` | The host ends co-op from its pause screen on frame F. |
| `--sosonline-pausechoose=F:Label,…` | Chooses a local pause screen entry by its label on frame F (`_` for a space), e.g. `1760:Leave_Co-op,1800:Leave`. |
| `--sosonline-campat=F` | Uses the nearest campfire as if P1 pressed Interact (pass it to every instance). An early save only gets "The campfire feels cozy". |
| `--sosonline-campstart=F`, `--sosonline-campstop=F` | The campfire's own camping toggle, past the story unlock: intro, camp, and the Rest choice when stopped. |
| `--sosonline-yeet=F` | Starts the throw of the golem nearest the leader on frame F (pass it to every instance): its level loads during play. |
| `--sosonline-breakpos=F:I:HOW[:N],…` | On frame F (every instance) party member I's `move` (position), `velocity` or `sprite` becomes NaN, N frames in a row: the repair of findings §35. |
| `--sosonline-hitch=F:MS,…` | This PC stands still for MS milliseconds on frame F. Give it to one instance to find what runs on real time. |
| `--sosonline-slowcleanup=N` | This PC's level-up scene unload and the game's memory clean-ups take longer (N more clean-ups queued first). Give it to one instance. |
| `--sosonline-nocleanup` | The game waits for both on each PC's own time, as before findings §38 (reproduces the split). |
| `--sosonline-partyprobe=A-B` | From frame A to B: every party member's exact position, facing and state. `--sosonline-partydrawn` adds how each is drawn (sprite, animation). |
| `--sosonline-mergeat=F` | Host: a joiner that has caught up joins on frame F (or as soon as it can after it), so runs repeat. |
| `--sosonline-playidle=F:I:NAME` | On frame F party member I plays its idle animation whose name contains NAME. Give it to one instance. |
| `--sosonline-nosnapfacing` | A character taken over faces the way the leader is drawn (reproduces findings §39). |
| `--sosonline-callprobeargs` | With `--sosonline-callprobe`: every call with its object and arguments. Name few types and methods (`--sosonline-callprobemethods`): too many keep the session from starting. |
| `--sosonline-menuprobe=A-B` | From frame A to B: the pause, and each open screen's unscaled animation. Diff two PCs' lines. |
| `--sosonline-place=F:I:X:Y:Z,…` | On frame F (pass it to every instance) puts party member I (0 = the leader) at that position, to reach a spot of a player's session. A spot off the walkable ground puts the character in the bubble. |
| `--sosonline-noadditive` | No barrier for levels loaded during play (reproduces findings §23). |
| `--sosonline-fakeupdate=V` | Acts as if update V was downloaded (shows **Restart to update**). |
| `--sosonline-fakeavailable=V` | Acts as if the lookup at start found V (the version line says *(Update available)*). |
| `--sosonline-versionshot` | Title screen: screenshot `ui-version` with the version line, then quit. Never opens a save. |
| `--sosonline-titlebarshot` | Title screen: opens the Online page; once another player is in the session, logs the player bar's state (`[test] player bar: …`) and screenshots `ui-titlebar`, then on the host Load Game (`ui-titlebar-saves`); leaves and quits. Pass it to the host (`--sosonline-host`, no `--sosonline-start`) and a guest. Never opens a save. |
| `--sosonline-savescreen` | Title screen: **Online** → **Host** → **Load Game** (`ui-saves-online`), Back (`ui-saves-back`), Load Game again, the first slot (`ui-saves-clicked`, the autosave when the game asks): co-op starts from it, then quits. `=game`: the title's own Load Game and its load of the first slot instead, without co-op, to compare with. Use with `--sosonline-udp=PORT` and no guests. |
| `--sosonline-sendlogs=F` | A guest chooses **Send Logs to Host** once lockstep reaches frame F. |
| `--sosonline-guardtest` | Logs where the test-run save guard sends a few paths (real folder, sandbox, mirrors); writes nothing. |
| `--sosonline-nodlc` | This instance acts as a PC without any DLC, in and out of sessions. |
| `--sosonline-name=TEXT` | A test player name; escapes like `\n` and `\u0020` for characters a command line can't carry. |
| `--sosonline-delayat=F:D,…` | The host changes **Input Delay** on frame F, as from its pause screen (D in frames, 0 for Auto). |
| `--sosonline-teamtimingat=F:MODE` | The host changes **Team Timing** on frame F, as from its pause screen (`original`, `hitsonly`, `none`). |
| `--sosonline-solotiming[=0]` | This player's **Solo Timing** on (or off with `=0`), instead of the saved setting. |
| `--sosonline-ownturns=0\|1` | Overrides the host's **Battle Turns** setting (1: Custom, 0: Original). |
| `--sosonline-joinmode=ask\|auto\|off\|catchup` | The host's **Rejoin** setting (test runs default to `catchup`, the replay first). |
| `--sosonline-door=F,…` | Every PC loads its current area again on frame F: a synced door, so a waiting friend joins (pass it to every instance in the session). |
| `--sosonline-netdrop=F:S` | From frame F this PC sends and receives nothing for S seconds, once (UDP): a lost connection. |
| `--sosonline-dropinanywhere` | Host: drop-ins by a reload happen wherever the game allows saving, not only at an area entry (for test scripts that stay in one area). |
| `--sosonline-pauseopen=F,…` | Opens this PC's own pause screen on frame F, as Start would, and logs its entries. With `--sosonline-pausechoose`, e.g. `2700` and `2720:Let_Robin_In`. |
| `--sosonline-totitle=F` | The game's pause menu (open on every PC, e.g. through the host's **Pause for Everyone**) chooses **Return to title** on frame F (pass it to every instance). Its question opens on No: `tests/scripts/host-totitle-yes.txt` moves to Yes and confirms on the host. |
| `--sosonline-startagain` | Host, with `--sosonline-start`: once co-op ended on the title screen with its guests still connected, starts it again from the same save after 5 s. |
| `--sosonline-catchupfps=N` | A joiner's catch-up replay runs at most N frames per second (uncapped by default): it is still replaying when something happens. |
| `--sosonline-optionsshots=F` | With the Options screen open (`--sosonline-pausechoose=F:Options`), each tab in turn from frame F, 20 frames apart: its rows logged (`[test] fF options: Co-op: Open on Start=On (Set by Alex) | …`), a screenshot `ui-options-<tab>`, then Back. |
| `--sosonline-optionschange=F:Label:DIR,…` | Left (-1), right (1) or Confirm (0) on that row of the Options screen, on the open tab or the first that has it (`_` for a space), e.g. `1365:Team_Timing:1`, `1480:Apply_Changes:0`; logs the rows and the display settings. |
| `--sosonline-optionsnav=F` | From frame F the Options screen reads a script of held keys instead of this PC's controllers: Down held 45 frames, Up twice, Next tab. Logs every move (`[test] options f… keys 'D': tab 0 row 1`): the repeat, wrapping and tab switch. |
| `--sosonline-soundprobe` | Logs every Wwise event the game posts (`[sound] f… Play_SELECT`). |
| `--sosonline-titleoptions=press` | Title screen: the game's own Options gets presses through the input override (next and previous tab, up, down, Back), logging its selection each second; with `--sosonline-soundprobe`, which sounds it plays. `=tree` logs its layout and its Video toggles instead. |
| `--sosonline-turncmd=F:1\|2,…` | The host takes over (1) or passes (2) the current battle turn on frame F. |
| `--sosonline-oncatchup=N:ACTION,…` | Host: N frames after a joiner starts replaying its catch-up, `teamtiming:MODE`, `teambonus:0\|1`, `turncmd:1\|2` or `end:1` (End Co-op), as from its pause screen. |
| `--sosonline-onreload=N:ACTION,…` | Host: the same actions, N frames after it picks a joiner for a reload in place or a return to the area start. |
| `--sosonline-removeat=F:SLOT` | The host removes that slot's player on frame F. |
| `--sosonline-infinitemp` | In battles every party member's MP stays at 99. |
| `--sosonline-playerturns` | In battles every party member always holds the game's free turn, so enemies never act (pass both to every instance). |
| `--sosonline-infinitehp` | In battles every party member's HP is put back to full every frame. |
| `--sosonline-enemyturns` | In battles every party turn is skipped 30 frames after it starts, so enemies keep attacking: block practice (pass both to every instance). |
| `--sosonline-noblockpose` | A block counted from a press still in flight shows no block pose (the behaviour before findings §24). |
| `--sosonline-spritedump=F,…` | Logs every loaded sprite's name, texture and size (once per name) on those frames. |
| `--sosonline-background` | Runs behind your work: muted, this PC's keyboard, mouse and pads ignored. `tests/launch.sh` passes it unless `VISIBLE=1`. |

`tests/session.sh` launches a host plus guests, staggering late joiners. It doesn't start a late joiner once the host's game has quit. `ALLFLAGS` goes to every instance (`rules-sync.sh` uses it to turn Solo Timing off, a player's own setting in the game folder's `sosonline.coop.cfg`).

**Tests run in the background** by default, so the PC stays usable during a run (sweep included). Every bash script starts its instances through `tests/launch.sh` (`start_game`):

| What | How |
|---|---|
| No window, no focus, none of your typing | `tests/start-game.ps1` starts the game on a hidden Win32 desktop (`CreateDesktop` "SosOnlineTests", never switched to). Its windows never show on yours, it can't take the foreground there (Unity activates its window on start), and keyboard and mouse input only go to the desktop on screen. Unity renders as usual there: screenshots work. Moving the window off-screen wasn't enough: Unity shows its window centred for about 0.4 s before it can be moved, and Windows often refuses a background process handing the focus back. |
| No console | BepInEx's console window (`Logging.Console` in `BepInEx\config\BepInEx.cfg`) would open for every instance: background runs turn it off; it comes back on with the display preferences (below). |
| No sound, no pads | The game gets `--sosonline-background` (`SosOnline/BackgroundRun.cs`): Wwise output muted, Rewired's keyboard, mouse and joysticks disabled, and lockstep input capture returns nothing (pads are read on any desktop). Scripts and bots still drive it. |
| One plugin load at a time | An instance with `--sosonline-udp=PORT` must write `log-PORT.txt` (up to 60 s) before `start_game` returns. Two instances loading the plugin in the same moment fight over `BepInEx\config\sosonline.coop.cfg`; the loser runs as a plain game without its test flags (a 2026-12-03 sweep's host opened a Steam lobby that way). |
| Full speed | `Application.runInBackground` stays on, and the launcher opts the process out of Windows 11 background throttling (EcoQoS and timer resolution). `menu-status.sh` took 94 s in the background against 102 s on screen, with the same results. |

To look at a background instance, a tool that switches desktops (e.g. Sysinternals Desktops) would have to open "SosOnlineTests"; usually the screenshots are enough.

`VISIBLE=1` brings back the old way: windows on screen, tiled side by side, host on the left (`tests/place-window.ps1`; `NO_TILE=1` leaves them where Unity puts them), with sound and your keyboard and pads. Use it to watch a run. The `.cmd` scripts (`solo`, `two-instance`, `uitest`) still start visible windows; `sweep.sh` starts the uitest instance through `launch.sh`.

Test instances never touch your real saves:
- Each UDP test instance plays from its own sandbox copy (`<saves>\SosOnlineTest-<port>`) and its own mirror folder.
- Delete those folders when done.

Unity stores the `-screen-*` test flags as the game's display preferences (resolution, window mode) when an instance quits. Every test instance, from `launch.sh` and the `.cmd` scripts, first runs `tests/display-prefs.sh ensure`: it backs up the game's registry key unless a backup already exists (so a later save never takes test values) and starts a watcher. Once no instance started with `--sosonline-*` flags has run for a few seconds, the watcher puts the key back, deletes the backup and turns BepInEx's console back on. That covers interrupted runs and scripts that never restore; the player's own game is never waited for. `save` and `restore` still work by hand (`restore` waits while test instances run).

These scripts need `steam_appid.txt` (containing `1244090`) in the game folder, so the exe can start directly with the test flags.

Compare runs with:

```bash
diff <(cut -d' ' -f2- "BepInEx/SosOnline/state-27100.log") <(cut -d' ' -f2- "BepInEx/SosOnline/state-27101.log")
```

The command-line flags are documented in `SosOnline/TestHarness.cs`.

## Practical notes

Close the game first; builds deploy into the game folder, and a build during a test replaces the mod under it. `steam_appid.txt` must be in the game folder. Tests run in the background, on a hidden desktop; `VISIBLE=1` to watch them.

| Command | Use |
|---|---|
| `bash tests/sweep.sh` | Everything, about an hour; results in `BepInEx/SosOnline/sweep` |
| `ENCOUNTER=650 QUIT=5000 bash tests/battle-turns.sh --sosonline-start=0a` | Battle from the newest autosave over a lagged link. Pass: `guest mismatches 0`, identical turn lines. Run 3–4 times. Add `--sosonline-nolockfix` to reproduce the old Bosslug split |
| `QUIT=1500 bash tests/save-sync.sh --sosonline-saveat=600` | P1 saves; `SAVER=guest ... --sosonline-saveby=1` for P2 |
| `DIVERGE=1600 QUIT=9500 EXTRA="--sosonline-encounter=1500 --sosonline-bot --sosonline-lag=20 --sosonline-jitter=25" bash tests/resync.sh` | Forced re-sync mid-battle (rejoin by replay); add `--sosonline-hpdivergeagain` to `EXTRA` for the reload fallback |
| `tests\uitest.cmd --sosonline-fakeupdate=1.24.9` (cmd or PowerShell) | Title screen menus, *Online > Start*, the restart popup; screenshots `ui-*-steam.png` |


## Checklist for a session with a friend over Steam

Nothing Steam-specific has been tested end to end yet (see *Not yet verified* in [STATUS.md](../STATUS.md)). Worth checking, in this order:
1. The friend sees the invite and joins from the title screen; both PCs show the friend in the HUD line (F8 opens the debug panel).
2. The friend drops in and takes a party member; both walk around for a few minutes. The HUD should keep saying *synced*.
3. Pause on one PC: only that PC shows the pause screen, the other shows "[P…] PAUSED" on the right.
4. A battle with timed hits from both players.
5. The friend leaves and rejoins (gets the same character back); the host walks into a new area first so the rejoin catches up instead of reloading.
6. Accept an invite while in your own game (one confirmation, then the join).
