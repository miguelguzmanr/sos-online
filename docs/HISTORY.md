# History

Older entries moved out of [STATUS.md](../STATUS.md) on 2026-12-03, newest first: one or two lines each, then the original text word for word under *Original text*. Causes and fixes in detail are in [FINDINGS.md](FINDINGS.md).

## Summary

- **2026-11-30, v1.25.0 (`817ff76`):** one Options screen for the mod (`d8e5845`; second pass for key repeat and help wrapping, keyboard run with real key presses), co-op ending on the title screen while the host keeps hosting, the docs split (CLAUDE.md 76 KB to 12 KB; ARCHITECTURE.md and TESTING.md hold the rest). Sweep before it: 26 tests, 0 differ, 0 errors (`rules-sync` compared stale logs; fixed).
- **2026-11-30, committed after v1.25.0:** host decisions (Team Timing, Team Bonus, turn commands) reach joiners that catch up, protocol 26, test `catchup-decisions.sh`. Friends who joined mid-session now rejoin by replay, not a reload for everyone (`RequeueResynced` clears `ForceStage2`), test `rejoin-after-join.sh`. Unused pause-screen setting fields removed.
- **2026-11-29, v1.24.0:** first release with 1.<protocol>.<release> numbers (`tools/version.ps1`); same code as v0.1.119 (catch-up replay's battle turns and leftover battle menu, findings §25, protocol 24).
- **2026-11-29, `e8071e5`:** Online, Load Game opens the game's own save screen (`UI/OnlineSaveScreen.cs`).
- **2026-11-29, `e75bc16`:** Moonerang cooldown and no-reuse with timing meter grades; Team Bonus host setting (protocol 25); prompt controller-map fix for the white square when a friend turns boost on; popup cursor loss fixed; new test flags (blankprobe, boostat, popupnav, combatvalues, botmoon, botboost, teambonus, teambonusat). Steam session that evening (v1.24.0, 14 minutes): 1,625 checks in sync.
- **2026-11-29, `848441a`, `5f678ea`, v0.1.117:** timing compensation fixes, base-game custom moves (Moonerang, Sunball, Resh'an, Potion Kick, Super Solstice Strike) and 6 *Throes of the Watchmaker* moves, the `QTEResult` unboxing fix, delay floor 4 to 2 frames, Input Delay changeable during co-op (protocol 23).
- **2026-11-29:** timing meter and fairer blocks online (`UI/TimingMeter.cs`, v0.1.117); `[P2] JOINED` name repeat fix (`b2a44bd`) and no rumble in background runs (`f21e3c3`); catch-up replay battle fixes (findings §25, v0.1.119).
- **2026-11-28, v0.1.108:** friends who joined by a reload kept default Team Timing (fixed; `rules` field in snapshots); button prompts show this PC's own device (`UI/ButtonPrompts.cs`); level ups by the character's owner (findings §22); the golem's throw on Evermist Island (findings §23); Assign Players device icons; Team Timing host setting (`Lockstep/TeamTiming.cs`). Found: the `midgame-necromancer` fixture's level load never ends (not investigated).
- **2026-11-27, v0.1.98 and earlier that day:** characters remembered per save (`SosOnlineCharacters.json`, `Game/CharacterMemory.cs`); two friends named in one sentence; Rejoin setting (Require Approval, Auto, Off) and the menu rework; Zenith Academy soft lock (findings §20, protocol 17); wandering NPCs (findings §21); README screenshots; Join Mode; player bar, ultrawide, replay and log fixes. History rewritten, repository recreated as `sos-online`.
- **2026-11-26, v0.1.86 and playtest:** Battle System (Custom/Classic), host moderation, player bar and notices, 1.5 s leave delay, hidden test runs. Playtest fixes: wandering NPCs and failing catch-up replays (findings §18), Join from Steam with the game closed (findings §19). Full hidden sweep passed.
- **2026-11-25, v0.1.77:** deterministic random rolls for 193 more methods, rejoin loop fixed, crash-free upgraded blocks, DLC gate (findings §17); playtest open items (Send Logs, Assign Players split, DLC save refusal).
- **2026-11-18, v0.1.60 to v0.1.63:** save backups (v0.1.61, `Game/SaveBackup.cs`), Online page popups and manual updates (v0.1.60), README screenshots (v0.1.63).
- **2026-11-16 and earlier:** v0.1.56 check for updates; v0.1.53 removed a crashing diagnostic patch; v0.1.52 return to area start and battle determinism (findings §13). The first v0.1.53 session's open items #1 to #10 (rejoin loop, fishing, Garl save, logic clipping and others) and the verification history (2026-11-13 and 2026-11-16 runs) are in the original text below.

## Original text

### State, as it stood on 2026-12-03 (before the rewrite)

- **Branch:** `main`, released as `v0.1.117` (2026-11-29): timing compensation for every timed move (Moonerang, Sunball and the other custom moves, the DLC's), the timing meter, fairer blocks online, Input Delay changeable during co-op and a lower delay floor. Before that `v0.1.108` (2026-11-28): level ups by the character's owner, button prompts for your own device, the golem's throw barrier, device icons on Assign Players and Team Timing (below). Before that `v0.1.86` (2026-11-26). New since `v0.1.77`: crash-free upgraded blocks, log pieces paced over Steam, the DLC gate (findings §17), drop-ins wait while a scripted scene plays, hidden test runs, test logs kept apart (`logs	ests`), and the work below.
- **New in v0.1.86:**
  - **Battle System** (host setting, Host Settings): *Custom (Fixed Characters)*, the default, gives each player turn to the owner of the character it starts on and keeps the cursor on characters they own (`Lockstep/BattleTurns.cs`); *Classic (Random Characters)* is the game's own random pick. Fixed when a session starts, sent with every lockstep start (protocol 14).
  - **Host moderation** on the host's pause screen, which now opens in battles for the host: *Take over this turn*, *Pass turn to P{n}* (`Msg.TurnCommand`, scheduled; lasts only that turn) and *Remove a player* (`Msg.Removed` plus the scheduled leave).
  - **Player bar** (`UI/PlayerBar.cs`) replaces the top status line (the old line is **Mod Options** → **Advanced Status Bar**, off by default): icons only in play, names on the title and pause screens, Assign Players and the save screen; hidden over the game's full-screen menus. Whose turn, who is paused and who has a menu open are **notices** in the game's own notice style (`UI/PlayerNotice.cs`); the game's join and leave notices carry the name. The top toasts for a plain join or leave and the bottom menu banner are gone. *Waiting* needs a wait over 0.1 s.
  - **Host Settings** and **Mod Options** are two pages again.
  - Logs sent to the host carry only the session folder's saves, never the PC's own.
  - A leaving PC waits 1.5 s before disconnecting, so its last inputs reach the host (a removed player's last frames were lost and the host stalled 20 s, then ended co-op); the host also moves a silent leaver's leave to the frame after its last input.
  - `[rumble]` log line: which player the game's controller rumble is for. The game rumbles the current turn's player when another presses Interact, as in local co-op; whether to keep that online is still open.
  - **Tested:** the full sweep on 2026-11-26 (hidden): every session test 0 differ or 0 mismatches, no errors in any log. The camp test found no campfire near the user's newest save (Mooncradle), so camping itself wasn't exercised. Also three players with ownership turns, a pass, a take over and a removal over a lagged link (170/170 and 137/137 snapshots), and screenshot runs of every notice and bar status. Not yet: Steam, the Classic setting in a battle.
- **Released in v0.1.98 (2026-11-27): characters remembered per save.** The host keeps the character each friend (Steam id) last played, per save slot, in `SosOnlineCharacters.json` next to its saves (`Game/CharacterMemory.cs`), so a friend who joins that save again, after a restart too, gets it back when it's free. It replaces the host's in-memory map, which a restart lost. New test flag `--sosonline-keepcharacters` keeps the previous run's file in the sandbox. **Tested:** `tests/stage1.sh` twice: run 1 wrote the file (both guests GARL, 0 differ); run 2 with the file kept and no usable `--sosonline-rememberchar` gave both guests GARL back from the file (27/27 and 67/67 snapshots). Full sweep on 2026-11-27 (hidden): every session test 0 differ or 0 mismatches (`dropin-two`: one facing corrected in place, f3240), no errors in any log. Not yet: Steam, a save slot the host switches to mid-session.
- **Tests run hidden** (merged 2026-11-26): every bash test script starts the game on a hidden desktop, muted and deaf to this PC's keyboard, mouse and pads (`tests/launch.sh`, `--sosonline-background`); `VISIBLE=1` shows them. The `.cmd` scripts still start visible.
- **Latest release:** `v1.25.0`, 2026-11-30 (`817ff76`, published by the user): the Options screen, co-op ending on the title screen while the host keeps hosting, the docs split. After it, committed (not released): the pause screen's unused setting fields removed (three build warnings; no change in behaviour; its entries and Leave Co-op checked hidden). Then the catch-up fix for host decisions (protocol 26) and the rejoin-by-replay fix for friends who joined mid-session (below).
- **Previous release:** `v1.24.0`, 2026-11-29, the first with the new version numbers: 1.<protocol>.<release> (`tools/version.ps1`; docs/ARCHITECTURE.md, *Updates*). Same code as `v0.1.119` (same day: the catch-up replay's battle turns and leftover battle menu, findings §25) plus the numbering, and the version messages name both versions (`docs/messages.csv` rows 10, 224 and new 351, for review). Tested hidden: the title screen shows *sos-online 1.24.0-modified (1.24.1 available)*; a two-player session joins and stays in sync. Before it `v0.1.117`, 2026-11-29, after a full hidden sweep the same day (27 tests, every one 0 differ or 0 mismatches, no errors; resync's catch-up replay diverged at f1830 and it rejoined by the reload fallback, 0 differ after: see *Watch* below). Before it `v0.1.108`, 2026-11-28, after a full hidden sweep the same day (every test 0 differ or 0 mismatches, no errors; resync's mismatches are the forced ones) and new README screenshots (Team Timing panel). Before it `v0.1.98`, 2026-11-27 (v0.1.94 and v0.1.97 the same day). The repository's history was rewritten and the GitHub repository recreated as `sosonline` and renamed to `sos-online`, so the old name redirects again (v0.1.63 and older look up releases there).
- **Docs split (2026-11-30):** CLAUDE.md keeps the working rules and a summary (76 KB to 12 KB, loaded every session); the full reference moved word for word to [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) (how it works, updates, player-facing behaviour, logs) and [docs/TESTING.md](docs/TESTING.md) (scripts, flags, background runs, the Steam checklist).
- **Sweep before releasing 1.25.0 (2026-11-30, hidden, the tree committed as `d8e5845`):** all 26 tests passed: 0 errors in every log, every session test 0 differ / 0 mismatches (battle turns ×3, level up, saves, re-sync, catch-up and reload drop-ins, reconnect, doors, two joiners, stage 1, leaving, ending, guest killed, Assign Players, camping, title menus). `rules-sync` first reported FAIL from its own bug: it compared every `state-271*.log`, so old logs from other tests' ports (27110, 27170, 27171) counted as this case's guests; it now compares only `state-2710?.log` (the ones it deletes before each case), and its rerun passed all five cases. Not released yet.
- **Installed on the user's PC:** a dev build of `main` (the join tracker's fourth step and the playtest fixes, `1.27.0+405c9e2-modified`, 2026-12-03, from the tests). Friends on v1.25.0 can't join it: reinstall v1.25.0 (`dist/SosOnline-1.25.0+817ff76.zip`) or release before playing with them. The 2026-12-02 playtest ran on v1.25.0. Before that a dev build of `1.25.0-modified` (2026-11-29 evening: Moonerang cooldown/reuse + timing meter grades, **Team Bonus** host setting at protocol 25, prompt `GetPlayer()` controller-map fix for the boost white square, popup cursor fix, and new test flags). Before it a dev build of v1.24.0 (`1.24.0-modified`). Before it a dev build of the v1.24.0 code (`1.24.0+2b2cd1a-modified`). Before it a dev build of the v0.1.117 code (`0.1.112-modified`, used for the 2026-11-29 playtests). Before it v0.1.108 (played over Steam with two friends on 2026-11-28: a first session split in a battle, see the Team Timing fix below; a second one of 58 minutes, Team Timing on Original, stayed in sync: 6,494 checks, 3 position corrections).
- **Updates are manual from v0.1.60 on.** v0.1.56 and older download v0.1.60 at their next start; after that, *sos-online \<version\> (\<update\> available)* on the title screen and *Check for Updates* under **Mod Options**.
- **Test saves:** existing single/2-player scripts run from the user's newest save (`--sosonline-start=0a`), while `tests/three-player-*.sh` and `tests/rejoin-paused.sh` use the sandboxed fixtures in `tests/saves/` (`midgame-necromancer/`, `endgame-worldmap/`).

### Open items and entries dated 2026-11-30 and earlier

- **Committed: host decisions reach joiners who catch up** (2026-11-30, protocol 26). Team Timing and Team Bonus changes went only to players already in, so a joiner (or a rejoin after going out of sync) still replaying its catch-up kept the old rule and went out of sync again (`rules differs`), then fell back to a reload. Turn commands (*Take This Turn*, *Pass Turn*) had the same gap and weren't in the area log at all, so a replay across one ran the battle without it. Now all three go to replaying joiners too, like Input Delay and the releases, and turn commands are in the area log (`AreaLog.Turns`). New test `tests/catchup-decisions.sh` (in the sweep) with the new flag `--sosonline-oncatchup=N:ACTION`. **Tested** hidden: before the fix it showed the missing decisions and the replay's fallback; after it, every host decision ran on the guest, it merged by replay and 96 of 96 snapshots matched; `team-timing.sh` (0 mismatches), `battle-turns.sh` (0 mismatches, 205/205 turn lines) and `resync.sh` (0 differ) pass. Not yet: Steam, the full sweep.
- **Committed: friends who joined mid-session rejoin by replay** (2026-11-30). With Join Mode Approval or Auto (the players' settings), a friend joining a running session gets `ForceStage2` (they join by a reload in place), and nothing cleared it. When they later went out of sync, the host logged *rejoins by replay* but sent them to the next area entry and a reload for everyone. `RequeueResynced` now clears it (a rejoin is a new attempt) and decides with `WantsCatchUp`, the test the catch-up start makes, so the log says what happens. The tests missed it because test runs default to Join Mode `catchup`. New test `tests/rejoin-after-join.sh` (`MODE=auto`, in the sweep). **Tested** hidden: before, *FAIL, rejoined by a reload in place*; after, rejoined by replay in 3.4 s, 87 of 87 snapshots matched; `dropin.sh` (catch-up and reload), `resync.sh` (mid-battle) and `resync.sh` with `--sosonline-hpdivergeagain` (the reload fallback) pass. Not yet: Steam, the full sweep.

- **Committed (`d8e5845`): one Options screen for the mod** (2026-11-30, `UI/ModOptionsScreen.cs`, `UI/ModOptions.cs`, `UI/OptionsMenu.cs`; docs/ARCHITECTURE.md, *Native menus*). Our copy of the game's Options screen (panels, tab bar with Q/E, rows, value pills, level pins, hand cursor), with tabs **Co-op | Battles | Preferences | Audio | Video | Help**. It replaces the title screen's Host Settings and Mod Settings pages (one **Options** entry on the Online page) and the pause screen's Options and Host Settings pages (its **Options** opens the screen; the guest's Send Logs to Host moved to Help). Audio and Video only from the pause screen. Guests see Co-op and Battles read-only (*Set by Alex*), from a new display-only message `Msg.HostSettings` (51; protocol stays 25, unreleased). The game's own Options is now blocked during co-op for the host too (it ran on every PC). Rejoin values are **Off / Approval / Auto**, with Safest / Safe / Experimental at the start of their help. Toasts now draw above the pause and Options screens (sorting order 29700). New test flags `--sosonline-optionsshots=F` and `--sosonline-optionschange=F:Label:DIR`; `--sosonline-onlineshot` and `--sosonline-updatecheck` use the new screen. **Wording for review:** `docs/messages.csv` rows 355–364 (new) and the rows marked 2026-11-30. **Tested** hidden: the title screen (`--sosonline-onlineshot`: every tab, Back returns to the Online page with the cursor on Options); host and guest from `--sosonline-start=0a`, each opening Options from its own pause screen (all six tabs, the guest's read-only with the host's values; the host's Team Timing change from the screen reached the guest; Battle Turns stayed locked; state logs identical, 61 of 61). **Not yet:** real key and pad presses (hidden runs drive it from code), a volume change (it writes the game's options file), the game's Options being refused for the host in a shared pause, `--sosonline-updatecheck`, the README screenshot (`online-options.png` still shows the old page; `tests/readme-shots.sh online` retakes it), Steam.
  - **Second pass, after a try on the user's PC (2026-11-30):** arrows sometimes moved twice with a keyboard: the screen used Rewired's repeat, which for the UI directions has no delay (30 a second). It now reads what is held once per frame and repeats like the game's menus (its UI input module: 0.3 s, then 0.1 s). Up and down wrap. Tab switches play the game's select then confirm (found with the new `--sosonline-titleoptions=press` and `--sosonline-soundprobe`). Back to the title screen no longer adds the cursor sound. The help no longer ran off the screen: it wraps in the panel, and every setting's help describes each value, one a line (three lines at most); the guest's *Set by Alex* is a line above the rows. Video is now the game's whole Video tab (Display Mode, Window Scale or Screen Resolution, Pixel Perfect, VSync, Apply Changes through the game's `ScreenResolutionManager`); the old Display Mode row changed the options data but not the screen. Battle Turns' locked text: *Can't change while playing*. The Timing Meter help says it is only visual. **Tested** hidden: title screen (`--sosonline-onlineshot`, Back mutes the cursor sound); host plus guest (`--sosonline-optionsnav`: press, repeat after 18 frames then every 6, wrap both ways, tab sounds; Window Scale x2 → x3 with Apply Changes resized the window from 1280x720 to 1920x1080, Apply Changes then greyed; the guest's tabs with *Set by Alex*). **Wording for review:** `docs/messages.csv` rows marked *second pass* (261, 273, 275, 298, 317–320, 333, 336, 353, 360, 362, 184–186) and new rows 365–369. **Not yet:** pad presses, a fullscreen change (not tried on the hidden desktop), Steam.
  - **Keyboard run (2026-11-30)**, real key presses (SendInput) on a visible window on the second display: title screen, Online page, Options (Space/Enter open, LeftCtrl/Esc back, Q/E and PageUp/PageDown tabs, wrap, hold repeats after 0.3 s then every 0.1 s, one move per tap, Left/Right and Enter/Space change values), Host, Load Game (Back, then the autosave and the game's *Load this game?*), co-op, the pause screen (wrap), Options from it (Audio, Video, greyed Pixel Perfect, Apply Changes and Battle Turns play the disabled sound), Pause for Everyone, End Co-op. Fixed from it: Back from the save screen played the cursor sound and no back sound (now the back sound, cursor muted). Greyed rows now look like the game's: only the text greys; the dark fill shows only under the cursor; its outline sits on the row's edge as the game's (it was drawn a pixel outside, so the box was wider and the separator hid its bottom line; checked pixel by pixel against the game's greyed Apply Changes). Then fixed (2026-11-30): the mod's pause screen plays the game's menu sounds (cursor, confirm, back; Start silent as the game's pause). Going back to the title screen during co-op (Pause for Everyone → Return to title) left co-op running there with no way to end it (*Co-op running.*, only Options and Back): now co-op ends for everyone once the title has loaded, and the host keeps hosting with friends connected. **Tested** hidden: host and guest stop on the same frame, each with its toast, both still connected; `--sosonline-startagain` starts co-op again from the title with the guest (new flags `--sosonline-totitle`, `--sosonline-startagain`); pause sounds with scripted input (one select per move, back, confirm). **Wording approved** (2026-11-30): `docs/messages.csv` rows 370–371. A friend still joining when the host went back (tested: Sam catching up as a third player) stayed marked as joining on the host, whose input was ignored, so the next start stood still and everyone timed out; now joiners become lobby members when co-op stops, and the next start took all three. A joiner mid-replay at that moment (tested with `--sosonline-catchupfps=70`: Sam stopped at frame 1205 of 1877) was left in its half-replayed copy of the host's game, short of the title screen, and the host's next start waited for it forever; now such a joiner loads the title screen itself, and the next start took all three (61 snapshots, none differing). A friend waiting to be let in (Require Approval) while playing their own game was left there, and the host's next start waited for them forever with *Sending save…*; now they go to the title screen too (*Alex went to the title screen. Waiting for them to start…*), and the host's status names whom a start waits for (*Waiting for Sam…*); tested: Sam waiting in its own game, the next start took all three, Robin's 60 snapshots all matched, Sam's 59 of 60 (the other a frame of the save's load before its release, not compared in play). **Wording approved:** rows 372–373. **Not yet:** over Steam (the path has no Steam-only branch: the lobby and its rich presence stay as they were).
- **Committed (`e8071e5`): Online → Load Game opens the game's own save screen** (2026-11-29, `UI/OnlineSaveScreen.cs`). It replaces the text list of slots ("Slot 1 (Autosave)"). The game's `SaveSelectionScreen` opens in Load Game mode with copy and erase off, on the game's `PROMPT` layer, with the title hidden behind it as the game does (`TitleScreen.HideScreen`). It shows the slots, level, gold, time, area and party, and the game's own "A more recent autosave exists." choice. When a save is picked, a prefix on `SaveSelectionScreen.LoadSaveFile` starts co-op from it (`Session.StartFromSave`) instead of loading it. Back pools the screen; on its `onOutDone` the title comes back with the Online page, cursor on Load Game. If hosting stops while the screen is open, the screen closes. **Tested** hidden with the new flag `--sosonline-savescreen`: the screen matches the game's own (no Copy/Erase prompts); Back returns to the Online page; slot 1 → the autosave choice → its autosave started co-op (`slot 0 auto=True`), in game 15 s later. `--sosonline-titleflow`, `--sosonline-onlineshot` and two-instance `--sosonline-titlebarshot` also pass (the player bar shows over the save screen). **Not yet:** a real Back or B press (hidden runs ignore the keyboard and pads, so Back was triggered from code), a start with a guest picked from this screen, Steam. `--sosonline-callprobe` now also logs outside lockstep (`u<frame>`). **2026-11-30, after a try on the user's PC:** Yes on the game's "Load Game?" question now plays the game's own load sound (`loadSaveFileSFX`, which the prefix had skipped). Co-op from a save started its load 75 frames (1.25 s) after the start: `EnterGameFromSlot` goes through the title's Continue, whose coroutine (`WaitAndContinueGame`) waits 1.25 s; the game's Load Game loads on the frame of the choice. That wait is now 0 for co-op starts (`GameBridge.P_ContinueWait`, every PC alike): the load starts on lockstep frame 1. Tested hidden: alone, and host plus guest from `--sosonline-start=0a` (both load on the same frames, 31 of 31 snapshots match). `[load] LoadLevel` logs every level load with its parameters; `--sosonline-savescreen=game` runs the game's own Load Game to compare. Not yet heard: the sound (hidden runs are muted).

From the Steam session of 2026-11-29 evening (v1.24.0; the host's log and a friend's log zip):

- **The session itself was clean.** The friend's update from 0.1.108 to 1.24.0 (Check for Updates, install, restart through Steam) worked. About 14 minutes at input delay 3, ping 33–50 ms: 1,625 sync checks, all in sync, 0 corrections, longest wait 97 ms, no errors in the mod's or the game's log.
- **Fixed, committed (`e75bc16`): Moonerang cooldown, no-reuse, and timing meter grades** (`Lockstep/TimingCompensationMoves.cs`, `UI/TimingMeterMoves.cs`). Replaced `_consumedDeflectOrigin` with a per-cast origin-time `MoonSim` state machine per channel (patched `DeflectMoonrangState.StateEnter` and `MoonrangSpecialMove.DeflectProjectile`) that replays each player's `ButtonDown` presses through `GetDeflectDuration()` and `deflectCooldown` up to `hit - 1`, prevents press reuse (`UsedForCatch`), drops `KeptByGame`, consumes in-flight presses (`Engine.Consume`), and reports every player's grade via `ConsumeMoonerangMeterGrades()` (fixing *ungraded* guest presses on the timing meter). **Tested** hidden at `DELAY=8` (`lag=20ms`, `jitter=10ms`): `mash:4` failed on cooldown/expiry; `timed:4` + `timed:5` reached 96 consecutive catches (`hits=99`) with both `P1` and `P2` graded (`0 ungraded`); `timed:1` cutoff succeeded at `origin = -1` and missed at `origin = 0`; `MODE=none` showed `P1=...:success P2=...:nocount`; 0 mismatches and 0 verdict diffs across all runs.
- **Added, committed (`e75bc16`): Team Bonus host setting** (`Off | On`, default `Off`; `Plugin.cs`, `Lockstep/TeamTiming.cs`, `Net/Protocol.cs` version 25, `Net/Session.cs`, `Net/AreaLog.cs`, `Lockstep/StateSync.cs`, `UI/NativeMenus.cs`, `UI/LocalPause.cs`, `UI/SettingLabels.cs`, `docs/messages.csv` rows 321 and 352–354). When **On** and Team Timing (`Hits Only` or `None`) limits who presses, `TeamTiming.SuccessCountPostfix` boosts `TeamQTEResult.GetSuccessCount()` from `1` counted success to include the other playing players so hits, specials, heals, and blocks (including triple-block cancel with 3 players) receive the full team multiplier. **Tested** hidden at `MODE=none DELAY=4` (`--sosonline-botoffset=10`): Zale's limited hits boosted `1.3x -> 1.5x` (`1 -> 2` successes) and limited block at `BLOCK=75` (`f3518`) boosted `1 -> 2` (`0` mismatches); `tests/rules-sync.sh catchup reload` passed with `0 rules differ`.
- **Fixed, committed (`e75bc16`): white square from prompt controller-map player mismatch when friend turns boost on** (`UI/ButtonPrompts.cs`). Reproduction with `--sosonline-botboost` + `--sosonline-blankprobe` + `--sosonline-uiprobe` confirmed the prompt below Zale's menu is `AbsorbIndicator/AbsorbMenu /RemappableSpriteButton` (`29x15`, white `Image`). `RemappableSpriteButton.GetPlayer()`, `InputPrompt.GetPlayer()`, and `InputManager.GetTextButtonImageTag`'s `specifiedPlayer` returned the UI/friend player (P2) while `ButtonPrompts.LastActive` returned the host's controller; P2 has default Keyboard maps in Rewired (so keyboard-only hidden runs still showed `L.Shift`), whereas a gamepad host's P2 has no Joystick maps, causing `RemappableSpriteButton.SetButton` to clear the sprite (`imageRenderer.sprite = null`, solid white block). Redirected those three targets to `GameBridge.PlayerForSlot(Session.Instance.LocalSlot)` when `InputOverride.Active`. **Tested** hidden in the 2-player boost battle (`0` new folds in `386` patched methods, `[prompts]` redirects verified on host and guest, `sprite=KeyboardButtons_Left_Shift`, `0` mismatches). Real gamepad rendering on Steam remains to be checked live (hidden instances ignore pads).
- **Fixed and verified, committed (`e75bc16`): pause-menu popup cursor loss** (`UI/NativeMenus.cs`). Moving right then left on `"Restart the game now?"` escaped `EventSystem` selection onto `SosOnline_Entry0` behind the modal when `KeepCursorOnPopup` and `LinkButtons` were disabled (`--sosonline-popupnav`); with both enabled, selection moves cleanly from `Restart` → `Back` → `Restart`.
- **New test flags, committed (`e75bc16`)** (`SosOnline/TestHarness.cs`, `SosOnline/CombatBot.cs`): `--sosonline-blankprobe=F,…`, `--sosonline-boostat=F:LEVEL,…`, `--sosonline-popupnav`, `--sosonline-combatvalues`, `--sosonline-botmoon=mash[:N]|timed:N|offset:N`, `--sosonline-botboost`, `--sosonline-teambonus=0|1`, and `--sosonline-teambonusat=F:0|1`. `SosOnline.csproj` now references `UnityEngine.ParticleSystemModule`.

- **Committed (`848441a`), not released: battle timing compensation fixes, base-game custom moves, lower delay floor, and live mid-session delay change** (2026-11-29).
  - **Core timing fixes (`Lockstep/TimingCompensation.cs`, `Lockstep/TeamTiming.cs`):**
    - Removed the redundant double-delay `OverrideAfterHitWindowDuration` stretch on `TimedAttackHandler.GetResult`; `Grade` now outputs the winning press's applied frame so `Regrade` consumes in-flight presses, and uses `Engine.OriginOf(applied)` / `Engine.MaxPeekFrame`.
    - Fixed `PlayerCombatActor.GetBlockResult`: tracks each channel's last consumed in-flight block press origin so rapid multi-hit enemy attacks inside one block window stay blocked, fixes early-session `hit < 90` bailout when history starts after `hit - 90`, and uses `Engine.OriginOf` / `Engine.MaxPeekFrame`.
    - Replaced dead patches on IL2CPP-inlined `TimeQTEHandler.IsTooEarly`/`IsOnTime`/`IsTooLate` with a prefix on `TimeQTEHandler.IUpdatableUpdate` (looks ahead only on the `IsTooLate` timeout frame, consumes the press, dispatches `GetQTEResult(originTimeToQTE)` with a reentrancy guard) plus `GetQTEResult` origin-time grading.
    - Patched `SinglePlayerPlusBlock.IUpdatableUpdate` in `TeamTiming` so non-allowed co-op players no longer trigger phantom block poses/flashes under `HitsOnly` / `None`.
  - **Base-game custom timed moves (`Lockstep/TimingCompensationMoves.cs`, `UI/TimingMeterMoves.cs`, `UI/TimingMeter.cs`):**
    - Added deterministic decision/expiry-frame look-ahead compensation (all targets verified unfolded in `MethodAddressToToken.db`) for **Moonerang & Soonrang** (`DeflectMoonrangState.GetQTEResult`), **Sunball & Solar Rain** (`SunboyShootQTESunballState.UpdateCharging` + `SpawnSunball`/`SetLevel`), **Resh'an Basic Attack** (`ReshanBasicAttack.LateUpdate`), **Potion Kick** (`PotionKick.UpdateKicks` + `ProcessOutdatedPotions`), and **Super Solstice Strike** (`SuperSolsticeStrike._ThrowProjectilesCoroutine_d__34.MoveNext`).
    - Updated `TimingMeter` to plot press/release origins via `Engine.OriginOf(f)` and `TimingMeterMoves` to report rescued Sunball release offsets instead of *Held too long*.
  - **Lower delay floor & scheduled mid-session delay adjustment (`Lockstep/LockstepEngine.cs`, `Net/Protocol.cs`, `Net/AreaLog.cs`, `Net/Session.cs`, `Lockstep/StateSync.cs`, `UI/SettingLabels.cs`, `UI/LocalPause.cs`, `UI/Overlay.cs`, `UI/NativeMenus.cs`):**
    - Lowered `Session.MinAutoDelay` from 4 to 2 frames (~33 ms), tightened `AutoDelay()` headroom from 25 ms to 15 ms, and lowered the `Low` preset from 3 frames (50 ms) to 2 frames (35 ms).
    - Added deterministic mid-session delay switching (`LockstepEngine.ScheduleDelay`, `Msg.InputDelay = 49`, protocol **23**, `AreaLog.DelayAtEntry` / `Delays`, `StateSync` `rules` includes `delay`, `Session.SetInputDelay`), unlocked **Input Delay** in the pause screen's **Host Settings** (showing `Auto (X ms)` when Auto), wired F8 Overlay +/- buttons through `SetInputDelay`, and updated `docs/messages.csv` (rows 73, 261, 320, 321; new row 350).
  - **Committed follow-up (`5f678ea`, 2026-11-29): `QTEResult` Il2Cpp unboxing fix, base-game edge cases & *Throes of the Watchmaker* DLC discrete timed moves (`Lockstep/TimingCompensation.cs`, `Lockstep/TimingCompensationMoves.cs`, `Lockstep/TimingCompensationDlc.cs`):**
    - **Fixed critical `SetResult`/`Limit` bug in `TimingCompensation.cs`:** `QTEResult` is a non-blittable `Il2CppSystem.ValueType` (`IsValueType == false`), so `list[i] = new QTEResult(...)` invoked generic `List<T>.set_Item` without `il2cpp_object_unbox()`, copying the boxed `Il2CppObject` header (`klass*` into `result`, `null` into `owner`) and causing the game's `TeamQTEResult.HasSuccess()` to return `false` on every upgraded Moonerang catch, block, and attack. Both `SetResult` and `Limit` now rebuild `result.results` in order via `Clear()` + `TeamQTEResult.AddResult(...)` (which unboxes properly and preserves `qteId`).
    - Fixed expiry-frame arrival off-by-one (`applied = now .. MaxPeekFrame`, only consuming when `applied > now`) across `TimeQTEHandler`, Sunball, Resh'an Basic Attack, Potion Kick, and Super Solstice Strike so presses/releases arriving on the exact timeout/expiry frame itself aren't missed.
    - Added `PotionKick.KickPotion` prefix to rescue other allowed co-op players' in-flight presses for the team bonus when one player kicks a potion out of range.
    - Added deterministic compensation for all 6 discrete *Throes of the Watchmaker* DLC timed moves in `TimingCompensationDlc.cs`: **Artificer Big Bim & Terrific Troupe** (`ArtificerBigBimState._SetupGameplayCoroutine_d__33.MoveNext`), **Valere Pole Vault Drop & Terrific Troupe** (`MoongirlPoleVaultState._QTECoroutine_d__25.MoveNext` + `OnQTEResult` Team Timing), **Jugglecore** (`Jugglecore.UpdateDeflects` / `OnProjectileReachedMoongirl` / `DeflectProjectile`), **Moongirl Limbo** (`LimboBar.IsValidTarget` dodge/stand-up rescue, `PlayerLimboState.UpdateLeaning` lean grace, `GetDamageBarQTEResult` / `GetHealBarQTEResult` origin grading + Team Timing), **Item Roulette** (`ItemRouletteCarousel.OnHit` / `GetNearestUsedItem` spin-distance rewind), and **Artificer Jump Clock** (`ArtificerJumpClock.OnHandHitTarget` jump rescue + `PlayerJumpClockState.UpdateJumping` short-hop grace). (Other DLC timed moves already route through `TimedAttackHandler.GetResult`; continuous-steering moves like Cannonball Trampoline and Sunball Balancing remain uncompensated.)
  - **Verified** (2026-11-29):
    - Clean `dotnet build` (0 warnings, 0 errors), deployed to game folder; all 15 new patch targets verified unique and unfolded (`[fold] audited 378 patched methods against 80235 native functions, 1 folded` — only the pre-existing `ShouldIgnoreEventsOnNoFocus`), zero `[timing]` / `[teamtiming]` warnings or errors.
    - Hidden tests: `MODE=original DELAY=8 BLOCK=80 QUIT=5500 tests/team-timing.sh --sosonline-botoffset=10 --sosonline-timingmeter` (115 battle snapshots, 0 guest mismatches, 0 verdict diffs, 0 errors — confirmed all 4/4 regraded hits applied `1.3x` timed-hit multiplier + Valere's bonus second strike, and upgraded block at `f4837` triggered rumble + reduced damage `6` vs unblocked `9` on `f4905`); `MODE=none DELAY=8 QUIT=5000 tests/team-timing.sh --sosonline-timingmeter` (116 battle snapshots, 0 guest mismatches, 0 verdict diffs, 0 errors); plus the earlier `HitsOnly`, `battle-turns.sh`, and `rules-sync.sh` runs.
    - **Playtests** (2026-11-29, the user on a visible host, a hidden guest, simulated lag): before `5f678ea` a Moonerang catch the mod rescued still ended the move (f8803: `game=fail → SuccessBeforeEvent` logged, no deflect), as the `SetResult` bug predicts. After it: 22 of 23 and 22 of 24 catches, every rescue deflected (misses: +1 and +3 late, one no press). Live delay changes with the host on Auto at about 150 ms ping (`--sosonline-lag=50 --sosonline-jitter=10`, Auto chose 6) and `--sosonline-delayat=2400:2,4200:0,6000:8`: both PCs switched on f2409 (6→2), f4205 (2→5, Auto) and f6008 (5→8); 0 of 354 snapshots after the load differ, no errors, timing meter verdicts identical. The guest bot's hits (+1 after impact) counted 5 of 5 at delays 6, 5 and 8; the user's: hits 10 of 11, blocks 22 of 26, Sunball counted. On Low (2 frames, below that ping) the PCs waited up to 65 ms at a time; around impacts 100–130 ms waits were common at every delay.
    - **Not yet tested in gameplay:** live casts of the other custom base-game moves and 6 DLC moves (needs a DLC save), live `TimeQTEHandler` rescues, rapid multi-hit block window reuse, and Steam playtests. `--sosonline-botblock` is no use for this: it presses a fixed time after the block window opens, which varies by attack (its presses landed 25 early to 9 late); a bot that blocks relative to the hit is still to do.

- **Committed, not released: two fixes from the playtests** (2026-11-29). The game's own "[P2] JOINED" notice repeated the player's name until it ran off the screen when the name had a character the font can't draw (an emoji; the '@' of test names): the check for the name already in front compared the raw name with the cleaned one shown (`b2a44bd`, `UI/PlayerNotice.cs`). And a hidden test guest rumbled the user's pad: background runs only disable pads, and the game still rumbled them, every pad at once at a game over (`RumbleAllControllers`); background runs now skip all rumble calls (`f21e3c3`, `Patches/Patches.cs`). Both checked in hidden runs (the notice in a screenshot, a battle with no rumble).

- **Committed, not released: timing meter and fairer blocks online** (2026-11-29, `UI/TimingMeter.cs`). Playtests: timing felt off online, and a character's block pose played on another player's press (Original Team Timing, the game's own team block). To find out whether it's the game or the mod: **Mod Settings** → **Timing Meter** (also pause → Options; this PC only, default Off) shows after every timed hit and block how early or late each player pressed, in ms, with the window, the hit and each press on a bar; online also a look-ahead block that showed no pose, the wait at the hit and the input delay. Every timed input logs a `[timingmeter]` line (offsets in frames, verdicts, wait). Strings: `docs/messages.csv` rows 335-346, for review. **Tested** hidden at 8 frames of delay with timing bots: windows read -7..+13 (hits) and -8..0 (blocks), as measured; +12/+13 success, +14 miss, block -8 success, -9 miss, +1 and +8 late misses, all matching the grades. Two bugs found and fixed on the way: the meter read the mod's rewritten result entries as ungraded (it now takes the mod's grades directly), and the bands were a frame wide (the game slows after an impact; the edges now use the frames' game times). Not yet: the look-ahead block footer after the wrap fix (didn't come up again; battles from the autosave vary between runs), solo play with no co-op, Steam. **A dev build of this (not a release) is installed in the game folder.** Moonerang and Sunball added (`UI/TimingMeterMoves.cs`, strings rows 347-349) and checked in four visible solo playtests at 1 frame of delay, with `--sosonline-infinitemp` and `--sosonline-playerturns` (new test flags): Moonerang catches counted for presses 2 to 17 frames early, missed at 18+ early and 0 to 10 late (the first two catches are free); Sunball succeeded when let go 5 to 14 frames after full size, failed before it and 35+ after, and is thrown by the game 63 frames after full (*Held too long*). Neither is compensated for input delay online: at 8 frames of delay both windows are mostly used up (likely part of "timing feels off"). Blocks online fixed (findings §24): every player whose press counts is judged from their own presses (the friend's character's blocks judged only the friend's input); a block counted from a press still in flight plays the game's block pose on the hit; a hit or block the game counted on arrival is never taken away. New test flags for practice: `--sosonline-infinitehp`, `--sosonline-enemyturns` (enemies keep attacking), `--sosonline-noblockpose`. Tested hidden; not yet on screen after the last fix. Next: play blocks online at High delay with the meter, then Moonerang and Sunball compensation, then decide on the team block pose (Hits Only, or a "who pressed" marker on Original).

- **Fixed, not released: friends who joined by a reload kept the default Team Timing** (2026-11-28). The joiner's `Session.OnDropIn` read Battle Turns from the host's message and stopped before Team Timing, so a friend let in mid-session (the reload in place) played on Original while the host was on Hits Only or None. Over Steam two friends joined that way with the host on Hits Only; ~8,000 frames later one friend's press on the host's character's block counted for them and not for the host (damage 18 vs 25), and both were reported out of sync. Title-screen starts, catch-ups and the guests already in read it. Now every snapshot carries a `rules` field (Battle Turns and Team Timing as the PC applies them), so a PC on other settings reports it at the next check instead of in a later battle. New test `tests/rules-sync.sh` (in the sweep): catch-up, reload, two joiners at a door, reconnect and rejoin by replay, with non-default settings and Team Timing changed mid-co-op (new flag `--sosonline-teamtimingat=F:MODE`; a test run keeps that change in memory, not in `sosonline.coop.cfg`). **Tested** hidden: without the fix the reload case fails (joiner `rules differs` from its first snapshot); with it all five pass (catch-up across the change 129/129 snapshots, reload 72/72 and 129/129, two at a door 50/50 each, reconnect 158/158, rejoin by replay 112/112; rules differ in none).

- **Released in v0.1.108: button prompts show this PC's own device** (2026-11-28, `UI/ButtonPrompts.cs`). Every game prompt (dialogue and coachmark text, `RemappableSpriteButton` glyphs, `InputPrompt`, battle hints, the game menu's controls page) asks a Rewired player for `GetLastActiveController()` and falls back to the keyboard. It asks P1 (`InputManager.FirstPlayer`/`DefaultPlayer`), the UI player or the acting character's player. In a session this PC's devices are only on its own slot's player, so a guest with a gamepad saw keyboard keys in P1's prompts, and the host did whenever a friend drove a menu or a battle turn. Now, only while one of those prompt methods runs, asking any other player answers with this PC's player's last active controller (pad first, else keyboard, when nothing has been used yet). Found from the interop's cached native calls (`MethodXrefScanCache.db`). **Tested** hidden with `tests/menu-status.sh` (three instances, a catch-up join, the host opens the game menu): both guests log `[prompts]` redirects for `RemappableSpriteButton.GetController`, `CoachmarkAction.GetController` and `InputManager.GetTextButtonImageTag` (player 0 and the System player to their own player); none of the prompt patches is folded (the audit's one fold is `ShouldIgnoreEventsOnNoFocus`); 0 of 111 and 0 of 108 snapshots differ; the guest's game menu shows keyboard glyphs (*LCtrl Back*). Hidden instances ignore pads, so pad glyphs on a guest are **not yet seen**: check over Steam with a pad on a guest (dialogue, the game menu, a battle hint on the guest's turn). Not covered: coachmarks don't switch live when the guest changes device mid-display (they listen on their own player); Assign Players keeps the keyboard icon for every online player, as designed.

- **Released in v0.1.108: your character, your level up** (2026-11-28, `Lockstep/LevelUps.cs`, findings §22). With **Battle Turns** on Custom, the player who controls a character chooses its bonus after a battle (cursor and confirm); a character nobody playing owns keeps the game's way (P1 confirms, as in local co-op); Original is the game's way. *[P2] Level Up* notice on every PC (`docs/messages.csv` row 331, for review). Also fixed: the level up could split the PCs: its scene loads asynchronously and arrived a frame apart, so the cursor started on another star and the same confirm gave another bonus. New level-up barrier: time stands still from the fade, every PC starts the level up on the host's release frame (`Msg.LevelUpReady`/`LevelUpRelease`, in the area log; protocol 19). New test `tests/level-up.sh` (in the sweep) and flags `--sosonline-awardxp`, `--sosonline-onehit`, `--sosonline-botlevelup`. **Tested** hidden, from the user's save: Custom three times (P1 chose Valere's, P2 Zale's, P1 Garl's; 0 of 292 differ each time), Original once (P1 chose all; 0 of 291). Not yet: a catch-up replay across a level up, three players, Steam, a full sweep.
- **Found: the `midgame-necromancer` fixture's level load never finishes** (2026-11-28): from it the barrier's `scene Empty loaded at f288: game time held` is never followed by a release, snapshots say `loading` until the quit, and an encounter started at f1500 never begins (party frozen mid-dash). `tests/three-player-battle.sh` passed from it on 2026-11-25 (163/163), before findings §21 held time from the scene load, so that change may be the cause. Not investigated; the `three-player-*` scripts and `rejoin-paused.sh` use this save.

- **Released in v0.1.108: the golem's throw on Evermist Island split a guest** (findings §23; Steam session of 2026-11-27). The throw loads its level over the world map with the game's `LevelLoader`, outside the level-load barrier, and its scenes activated and started on each PC's own frame. Now their activation and start run on frames the host picks, with game time held in between (`Lockstep/AdditiveBarrier.cs`, `Net/SessionAdditive.cs`, protocol 20); catch-up replays take the frames from the area log. New `tests/yeet.sh` (needs `SAVE=` an autosave next to the golems; the host's area entry save of that night reproduces it) and flags `--sosonline-yeet=F`, `--sosonline-noadditive`. Hidden: barrier off, the guest split at f1080 and its replay too; barrier on, 0 of 71 differ (also over a 60 ms link at input delay 8); rejoining by replay across the throw, 0 of 91. Not yet: the golem's own cutscene, Steam, the sweep.

From the playtest of 2026-11-26 (v0.1.86, three players over Steam, Mountain Trail and Forbidden Cavern; host logs and seven friends' log zips). Committed on `main`, not released (findings §18, §19):

- **Fixed: wandering NPCs split the PCs on Mountain Trail, and catch-up replays failed 12 of 12.** Game time ran during the load barrier, for a different number of frames on each PC; it now stands still while a load is held. Two hidden instances from the user's newest save: 0 of 81 snapshots differ (53 before); a replay there matches the host (57 of 57).
- **Fixed: Join from Steam with the game closed got stuck** (findings §19): the request came in while the game started, its question was removed by the title screen's load, and the join waited for an answer forever; friends had to use **Online** → **Join**. Now it waits for the title screen and joins there. Verified over Steam on v0.1.98 (2026-11-27): a friend's game started from **Join Game**, held the request until the title screen, and joined as P2 four seconds after it showed.
- **Fixed, not committed: two friends named in one sentence** (2026-11-27). Toasts listed them as "Robin, Sam wants to join" or "Robin, Sam is joining"; they now read "Robin and Sam want to join" and "Robin and Sam are joining. Hold on…" (`PlayerNames.List` and `With`), and "Two friends want to join…" when two long names don't fit 80 characters. `DropInSave` sends the names one per line, so protocol 18. `docs/messages.csv` rows 8, 23, 27, 112, 309 changed and 329–330 new, for review. New sweep run `dropin-two-door`: two friends wait at a synced test door and join with one reload (`tests/dropin-two.sh` with `DOOR`); hidden, both toasts read right and 0 of 51 snapshots differ on each joiner.
- **Committed 2026-11-27, not released: Rejoin and the menu rework.**
  - **Rejoin** (Host Settings) replaces Join Mode: *Require Approval (Safest)* (default) / *Auto (Experimental)* / *Off* (title screen only). Every reload that affects everyone (new friend, reconnect, re-sync that can't replay) goes through it. Catch Up is tests only.
  - **Fixed: the Zenith Academy soft lock** (findings §20): a drop-in reloaded a mid-room autosave, and the save doesn't keep a room's own state (the placed stone, the wall it raised). Reproduced from a recording of the user's run. Now drop-ins and rejoins by a reload happen only at the next area entry, with the game's own entry autosave; players hold still from it until the reload (`LockstepEngine.HoldPlayers`, `Msg.PlayersRelease`); joiners report when their game has started (`Msg.Booted`), so the hold lasts about 2 s instead of 15. **Return to Area Start** on the host's main pause page lets a friend in at once. Protocol 17. Test scripts that stay in one area use `--sosonline-dropinanywhere`; `tests/dropin.sh` with `DOOR=F` tests the real path (sweep: `dropin-door`).
  - **Guests reconnect** for 60 s after a lost connection instead of going to the title screen (a guest gives up on a silent host after 10 s).
  - **Open on Start** replaces Open to Friends; ending co-op no longer changes it. **Battle Turns** (Original / Custom), **Status Bar** (Off / On / Advanced), **Mod Settings**, Input Delay as Auto / Low / Medium / High.
  - Pause screen: Let X In under Resume, **Players** page (Remove, Ask for Logs), **Host Settings** (Battle Turns and Input Delay locked during co-op), End/Leave Co-op last, cursor kept by label.
  - Wording: the review's fixes; `docs/messages.csv` rows 2–306 updated with dated notes, new rows 309–327, for review.
  - Tested hidden, in a separate copy of the game: the user's Zenith Academy recording replayed with a friend waiting: no reload mid-room (the wall stays), the friend joins at a test door with a 2 s hold, 0 of 60 snapshots differ. `dropin.sh` with `DOOR=2400` (Auto): 0 of 127 and 0 of 51. `stage1.sh`: 0 of 26 and 0 of 65. `resync.sh`: 0 of 174, 0 of 249 twice. New `tests/reconnect.sh` (in the sweep): the guest's network drops for 8 s, it notices after 10 s, reconnects on the first try and rejoins by a reload: 0 of 159 differ afterwards. Earlier in the day: Require Approval with **Let Robin In** at f2720, 0 of 156 and 0 of 68.
  - **Fixed: wandering NPCs still split now and then** (findings §21). The first full sweep on 2026-11-27 split one battle run of three on Mountain Trail (boulder goats), and the guest's catch-up replay split on goats too. The level's scenes load before the barrier, on a different frame per PC, and their animators ran until each PC reached the end of the load. Time now stands still (time scale 0) from the scene load to the frame before the release. Hidden battle runs from the user's newest save: 3 of 4 split before, 4 of 4 clean after, goats identical on every frame. A second full sweep with the fix: every test 0 differ or 0 mismatches (dropin-owngame: one snapshot corrected in place, as before), saves, leaving, ending, Assign Players and camping (`CampingSpot_02`) clean.
  - README screenshots by feature (online menu, player bar close-ups, own pause screen, battle turns on both PCs, joining, playing together), 15 images; `tests/readme-shots.sh` has `pause` and `turns` runs and a `picks` step that copies the chosen frames and makes the bar close-ups (`tests/crop-shot.py`). New test flag `--sosonline-npcmove=TEXT` logs matching NPCs every frame.
  - **Fixed, not released: `resync.sh`'s catch-up replay diverged in combat and fell back to a reload** (2026-11-29, findings §25; in both runs of 2026-11-29 and one of four on 2026-11-27). Two causes: the game's battle-turn order (`EncounterPlayersManager`) survives a reload and isn't in the save, so the replay gave the first turn to another player (now the host sends it with the catch-up, protocol 24, and a reload in place resets it on every PC); and the guest's own battle kept running behind the reload's transition and left a command menu open, which the replayed battle reused (now `GameBridge.ClearBattleLeftovers` closes it as the game does when the load ends). Hidden, 4 runs: all rejoined by replay, 0 of 240 differ. The same day, the sweep's tests that go through catch-ups and reloads in place (resync, the six dropin variants, reconnect, rules-sync, stage1, menu-status): every one 0 differ, no errors; resync rejoined by replay (0 of 240). Joins at area entries and reconnecting not yet tried over Steam. Not in a full sweep yet.
- **New: Join Mode** (Host Settings): *Reload (Ask Me)* by default, the host lets a friend in from its pause screen and everyone reloads; *Reload (Automatic, Experimental)*; *Catch Up*, the old way (test runs keep it unless `--sosonline-joinmode`). Protocol 15. Tested hidden with `tests/dropin.sh` (in a separate copy of the game): Ask Me, the joiner waited until the host chose **Let Robin in** at f2720, joined by a reload, 0 of 170 snapshots differ; Automatic, joined by a reload without asking, 0 of 202; Catch Up, joined by replay as before, 0 of 261. New strings are rows 297–308 of `docs/messages.csv`, for review. Not tested over Steam.
- **Fixed: a joining or rejoining player listed twice** on the host's player bar: once on their slot's row and once as a waiting joiner.
- **Fixed: the re-sync waiting screen left the session** as it showed (it read the synced Back press).
- **Fixed: auto input delay stuck at 15 frames** from one 723 ms ping sample at the join.
- **Fixed: the player bar** no longer fades in play (players took it for gone after a cutscene).
- **Fixed: ultrawide.** The mod's UI sits in the game's 16:9 picture, not behind its black bars (checked at 1680x720).
- **Changed: replays longer than 5 minutes** (was 15) reload instead; a 51,000-frame replay never finished.
- **Logs:** duplicate combat lines and the 5-second `[test] playing` line only when they change, `[rumble]` only in test runs, and a closing `[quit]` line, so a crash can be told from a quit.
- **Watch in the next session:** the shop opening on the host only (f5759, `pause differs`), the Bosslug battle split and the pause state differing in replays. All followed a level load, so likely the same cause; not reproduced.
- **Player bar on the title screen: not reproduced.** The user never saw it on the title screen during the Steam session, though friends sat in the lobby there for 30–40 s twice. On UDP it shows on the title, on the Online page and on Load Game, for host and guest, at 1280x720 and fullscreen 1920x1080, on both v0.1.86 and the working copy (`--sosonline-titlebarshot`). Now the log says when the bar shows or hides and why (`[bar] shown, 2 rows, title screen` / `[bar] hidden: …`): check the host's log after the next Steam session. Also fixed: the player icons, which load with the game's co-op HUD, replace their "P1" text stand-ins when they turn up later.
- **Not done:** a tolerance for the NPC check. It compares a hash of positions to 0.1 m; with the cause fixed it should no longer fire, and a tolerance would need the positions sent.

From the playtest of 2026-11-25 (v0.1.77, three players over Steam):

- **Next Steam session:** check that **Send Logs to Host** arrives with a crash dump in it (`[steam] send queue … full` / `drained` in the friend's log), that owners get *DLC is off: a friend doesn't have it* and everyone sees the base-game intro on a new game, and that a block or timed hit upgraded for a guest no longer crashes.
- **Assign Players split** (session 1, f26740): it opened on the host while the pause menu closed on the guests. Not reproduced; possibly the DLC difference.
- **Load Game refusal for a DLC save** (`saveRequiresTOTW` / `isInDLC`) and the host's refusal of a joiner while its game is in the DLC are untested: no save in the DLC yet.

Earlier:

From the first session on v0.1.53 (user's report, 2026-11-16 late): the Bosslug fight had two desyncs, and **in both the automatic rejoin never worked** (looped until both players returned to the title screen). Both play with controllers.

1. **Verify the rejoin loop fix live over Steam.** *Root cause found in the friend's log zips from 2026-11-16 (`v0.1.53`, fixed on `tests/three-player-save`):* `GameBridge.ReloadInPlace` called `LevelManager.LoadLevel` without closing open UI screens (`ShopMenu` from an aborted replay at `f36570`, `PauseMenu` from solo before invite at `f161`) or resetting `PauseManager`, leaving `pause=[on]` across loads and looping immediately on `mismatch #1: pause differs (local [on])`. Fixed via `MenuStatus.CloseOpenMenus` + `GameBridge.ClearMenusAndPause` on `ReloadInPlace` and `ResyncWaiting` (`tests/rejoin-paused.sh` passed `54/54` snapshots, `0` differ). Needs live Steam verification.
2. **Verify fishing minigame live over Steam.** *Root cause found & fixed on `tests/three-player-save`:* `Fish*`, `FishingLine`, and `FishZone` (`Init`, `SpawnAllFish`, `InitSceneFish`, `SpawnFish`, `InitFishInstance`, `GetRandomFishSpawnPosition`) were unwrapped in `DeterministicRandom`. Fixed (`tests/three-player-fishing.sh` passed `55/55` and `65/65` FishingLake snapshots, `0` gameplay probe hits). Needs live Steam verification.
3. **The first battle with Garl in the party desynced.** A title-menu test overwrote the host's `Autosave_SOS_SaveSlot0.sos` twice (2026-11-16 23:26, 23:30). The friend's mirror (`%USERPROFILE%\AppData\LocalLow\Sabotage Studio\Sea of Stars\SosOnlineSession\Autosave_SOS_SaveSlot0.sos`) may still hold the autosave; the user will ask for it. Checked 2026-11-17: no copy with Garl on the host PC. Both local slot-0 files, Steam Cloud (same checksums, synced 23:30:53) and the copies in Downloads hold the Forbidden Cavern state (Zale and Valere, level 2). Windows shadow copies need admin (Explorer → the save folder → Properties → Previous Versions). Every test run is sandboxed since (`SosOnlineTest-steam` for non-UDP runs).
4. **Ask the friend to copy their `SosOnlineSession` folder** before their next online session (the playtest's state may only be there; v0.1.61 backs it up by itself once installed).
5. **The reorganised Online page over Steam:** hosting adds Invite Friends, and a Join page full of friends (the status lines hide when the list reaches the copyright). Tested on UDP only; B on popups and on the page confirmed by the user with a pad.
6. **Verify over Steam with the friend:** a re-sync during a battle (catch-up log blocks over the relay), a lost battle (game over) while a friend waits to join, windows of different sizes (logic clipping, item 7), **Return to area start** (the area save goes to playing guests in one ~25 KB message), and **Later** on the *Check for updates* popup (the test helper couldn't press it).
7. **Party AI after a leave mid-battle replays differently now and then.** A second re-sync in the same area replays the guest's first leave; once, the AI's Valere moved 3.3 m differently right after it (f1680). Falls back to the reload. Next: call-probe the party AI between the leave and the next turn.
8. **Logic clipping** (`LogicClippingManager`): off-screen NPC logic is paused by camera frustum. A replay sees the Bosslug a snapshot early (f390, never two in a row). Turning clipping off broke replays. Might also differ live between PCs with different window sizes.
9. **Return to area start in a cutscene** (with *Pause for everyone*) is untested: camping in the test save still allows saving.
10. Older, not touched: guest crash after a re-sync in a battle (no repro; the log zip now includes the crash dump); `Session.MinAutoDelay` 4 (consider 2 after a stable Steam session); folded methods not covered by the deterministic-random wrappers (`CombatActor.OnPlayerPartyTurnDone`, `OnAnyCharacterTurnDone`, `OnPlayerCharacterTurnDone`, `OnEnemyCharacterTurnDone`); probes (turn, damage, clock lines) stay until battles are confirmed over Steam.

- **Released in v0.1.108: Assign Players shows each player's own device** (2026-11-28, `UI/AssignPlayersSession.cs`). Every online player had the keyboard icon. Now each PC, while the screen is open, asks the game which icon its own device gets (`InputDeviceIcon.GetControllerIcon` on `ButtonPrompts.OwnController()`), sends that kind to the others when it changes (`Msg.DeviceKind`, any to host, host to all, display only; protocol 21) and every PC draws each player's icon with the game's sprite for it (keyboard, Xbox, PlayStation, PS4/PS5 on PC, PS5, Switch, Joy-Con). New test flag `--sosonline-fakedevice=KIND`.

- **Released in v0.1.108: Team Timing** (2026-11-28, `Lockstep/TeamTiming.cs`). A new host setting, **Host Settings** → **Team Timing**: *Original* (the default, the game's own way: anyone's press can land any timed hit or block, the best one counts), *Hits Only* (a block counts only from the player who controls the blocking character) and *None* (also hits: the player who has the turn times its moves; a combo also by the players of its characters and by a player who got a turn passed to them that round). Characters nobody plays stay team-timed in every mode; skill animation QTEs count as hits. A press that doesn't count shows nothing: other players' Interact reads as not pressed inside a limited block handler or attack (`TeamTiming.Hides`, in `InputOverride`), and their entries in the game's `TeamQTEResult` become "no press" (`TimingCompensation.Limit`). On the game's timed-hit panel (right side) their row is hidden instead of showing a cross, so it doesn't read as a miss (`TeamTiming.PanelRowPostfix` on `TimedHitPlayerUI.AddResult`, display only). The host can change it during co-op; it applies from the next battle (`Msg.TeamTiming`, scheduled, in the area log; protocol 22). Moves are recognised at `EncounterController.DoCombatMove` (`AwardMPOnPlayerCombatMoveConfirmation` missed some). Strings in `docs/messages.csv` rows 332–334; the help shows only the highlighted value's two lines (three lines ran out of the pause screen's box). New test `tests/team-timing.sh` (`MODE=none|hitsonly|original`; the guest's bot presses for every character, `--sosonline-botall`). **Tested** hidden, one battle each from the user's save: None: the friend's presses on the host's character's hits didn't count, on their own turns they did, and while only the unowned Garl acted they counted (team); Hits Only: the friend's presses counted on every hit, and the host's character's block was graded on the host's press only; Original: as in the game. 0 mismatches in all three (124, 153, 153 battle snapshots). Not yet: a combo, a passed turn, the toast when the host changes it mid-co-op, the three-line help text on the title screen, a catch-up across a change, three players, Steam.


## Recently done

- **v0.1.77 (2026-11-25):** deterministic random rolls for 193 more game methods (enemy moves and casting, fishing, minigames, bosses, overworld AI, crypts; per-method seeds, loading keyed on the level load), the rejoin loop fixed (menus and pause cleared before a reload), large UDP test messages split into 32 KB pieces, **Host Settings** / **Mod Options** on the title screen's Online page, the *sos-online \<version\>* version line, and 3-player test saves and scripts. Save fixtures are stored as binary (`.gitattributes`): their length prefix broke with CRLF. Tested on UDP: the full sweep (0 mismatches; `stage1` once had 1 corrected snapshot after a local pause menu, 0 on a rerun), `rejoin-paused.sh` (53/53 after the paused rejoin), `three-player-battle` (163/163), `three-player-combos` (144/144), `three-player-fishing` (68/68), `three-player-endgame` (74/74, the earlier NPC differences gone), `three-player-menus` (1 of 133 differs at f2700 for P2, right after Assign Players closes, as before).

- **v0.1.63 (2026-11-18):** README has six screenshots (`docs/screenshots`, from `tests/readme-shots.sh` at 1280x720, names Alex/Sam/Robin; retaken 2026-11-27 with the player bar, Host Settings and the 0.92 version line). The co-op version line hides on the frame the game's own version line hides, or whenever the title screen is gone.

- **v0.1.61 (2026-11-18): save backups** (`Game/SaveBackup.cs`), after the playtest's save was lost (the second lost save; Steam Cloud only had the same files). Every save write or delete, and a new session replacing a guest's mirror, keeps the old file in `SosOnlineBackup/Saves` or `Session saves` (last 50 + one per day for 30 days); session snapshots in `SosOnlineBackup/Sessions` at co-op start, join, end and desync (last 30); the session's saves go into Send Logs to Host; test runs may only write saves in test folders (else `SosOnlineTest-blocked`, logged as an error). Tested on UDP: save-sync (manual save, logs zip with `saves/`), resync (snapshots 'desync P2' on the host, 'desync' and 'joined' on the guest; 250 snapshots, 0 differ), end-playing ('co-op ended' on both; the guest's old mirror backed up before the new session's saves), `--sosonline-guardtest`; the user's real save folder was byte-for-byte unchanged; dropin-catchup and dropin-reload 0 differ with 'joined' snapshots on the joiner.

- **v0.1.60 (2026-11-18):** the title screen's Online page and its popups. B on one of the mod's popups now chooses its last choice (Back, Later, OK): the game's own Back only moved the popup's cursor, the selection then went to the menu behind, and the unanswered popup blocked every later one (they showed as toasts). After a popup the cursor goes back to the entry that opened it; the page redraws once a check finishes (it kept *Checking for updates…*). B on the page puts the cursor on *Back*; B on *Back* goes back (confirmed by the user with a pad). A local build shows its version as *0.58-modified*. Test runs never install a release (a scripted answer once replaced the test build with v0.1.56), and the test helper's popup answers choose the right button.

- **Also in v0.1.60:** updates are manual (only a lookup at start, no download); *Online Co-op Version 0.57* in the title screen's bottom-left, mirroring the game's version line, with *(Update available)* when there is a newer release. Versions show as 0.57 instead of 0.1.57. Tested on the title screen (screenshots, both texts); *Check for updates* itself is unchanged apart from the version format.

- **v0.1.56:** *Check for updates* in the title screen's Online menu, with a confirmation before installing (on a modified build it offers the published release). The title menu's Online entries reset whenever the game shows its title choices again, and hide once a save is chosen.
- **v0.1.53:** removed the diagnostic patch on `InputManager.OnActiveControllerChanged` that crashed the game at start and in Options with a gamepad (in v0.1.52).
- **v0.1.52:** *Return to area start*; battle determinism (spell lock types, summon slots, session clock); re-sync by replay mid-battle. Details in findings §13.

## Verification history

### 2026-11-13, game build 3.0.60151

- Plugin loads; all Harmony patches apply, none on shared native code.
- Battles online: tutorial encounter at 8 frames of delay with host and guest each timing hits. Timing verdicts and all 87 state snapshots identical on both PCs.
- Title screen Online button, submenu and status line render with the game's widgets; the pause menu Online item appears.
- Steam lobby creation and leaving (real Steam).
- Two instances over UDP: connect, mirror 4 save files, start together; host walks, guest presses Join and walks Moongirl; 81 of 81 snapshots identical over 2,400 frames; identical screenshots.
- Pause menu opened by the host appears on the guest (synced menus).

### 2026-11-16, build `3fd5a2c` (Forbidden Cavern save)

Every loopback test in one sweep passes with 0 differences: saves (P1 and P2), live battle, drop-ins (catch-up, reload in place, level load on the join frame, from the joiner's own game), two joiners, menu banners, Stage 1, leaving, ending, a guest's game killed, Assign Players, title-screen menus and the restart popup. Camping runs on the same frames on both PCs.

### 2026-11-16, branch `milestone/battle-sync`

The Bosslug fight runs in step: 11 runs in a row of `battle-turns.sh` with 0 differences. A guest that gets out of sync mid-battle rejoins by replay in about 3.5 s. After the summon-slot fix, `resync.sh` passed 6 times in a row (241 of 241 snapshots identical after the rejoin).

### Not yet verified

- **Steam P2P beyond the initial sessions.** Live Steam testing is still needed for the rejoin-loop fix (#1), fishing (#2), and items #5–6 above.
- **3-player transient menu timing:** `tests/three-player-menus.sh` has a 1-frame difference for P2 at `f2700`, right after Assign Players closes at `f2672`; `stage1.sh` had a similar one once after a local pause menu (f1440, corrected in place). `three-player-endgame.sh` matched 74/74 on 2026-11-25.
- **Untested scenes & minigames:** Wheels, crypt generation, co-op additional-player QTEs, `FixedUpdate` RNG ordering, and multi-frame coroutines/open generics in scenes not yet exercised by `--sosonline-rngprobe`.
- **Long sessions, area transitions with heavy streaming, cutscenes.** Async loading is the most likely source of desyncs.
- **3-player Assign Players badge accuracy:** `tests/three-player-menus.sh` exercises 3-player Assign Players; P3's colour is approximate.
- Names with accented letters keep them, but the game's small font may not draw them.

## Known limitations (by design, for now)

- Joining mid-session waits for a moment the game allows saving. If nobody joined, left or swapped characters since the area entry, only the joiner waits; otherwise everyone briefly reloads an autosave in place (~1.5 s fade, ~2 s of progress other than positions undone).
- Guests can't open Options from the shared pause in battles and cutscenes.
- If the host leaves, the session ends; the host's save is the shared one.
- A desync of the host's own game can't be detected (the host is the reference).
- If one PC can't keep 60 fps, everyone slows down with it.
- Mod and game versions must match on every PC (checked when joining).

## From PLAN.md (done parts)

Moved from docs/PLAN.md on 2026-12-03: the parts of the plan that are finished.

#### Where the mod stood (2026-11-15)

**Drop-out is already at the target.** A player leaves on an agreed frame, their character returns to the party AI, and the others never stop.

**Drop-in is the gap.** Today a joiner:
1. is admitted as *waiting*,
2. waits for the party's next area change (or the host's *Let waiting players in now*),
3. then everyone returns to the title screen and reloads the host's autosave.

**Why.** Larian's games stream world state from the host. This mod syncs inputs only (deterministic lockstep), so a newcomer needs a simulation identical to everyone else's. The only way to get one today is a shared save load.

**Approach.** Keep lockstep. Shrink the shared reload in stages until only the joiner notices it.

### Review findings the plan depends on

| # | Finding | Where |
|---|---|---|
| 1 | **The desync check is nearly blind.** The engine reseeds `UnityEngine.Random` every frame, and the state snapshot probes the RNG right after. The probe matches on every PC by construction. Only scene names and party positions are really compared, so a divergence in HP, enemies or inventory goes undetected. | `Lockstep/LockstepEngine.cs` (reseed in `Tick`), `Lockstep/StateSync.cs` (`CaptureLocal`) |
| 2 | **Joiners are refused during a start or reload.** The host answers "try again in a moment"; the guest then leaves the lobby. There is no queue or retry. | `Net/Session.cs` (`Msg.Hello`, `Msg.Reject`) |
| 3 | **A crashed player freezes everyone for 6 s.** The engine blocks the game thread while it waits for input, and the host only drops the slot after 6 s. | `LockstepEngine.Tick`, `Session.OnStalled` |
| 4 | **Taking a character is slow.** After a start the auto-join waits 240 frames, then retries a simulated Join press every 90 frames. | `Session.AutoJoin` |
| 5 | **The reload is manual and timer-driven.** Wall-clock waits (0.5 s, 2 s), guests must already be on the title screen, and the host must start a session from the title screen. | `Session.UpdateDropIn`, `Session.StartFromSave` |
| 6 | **No loading barrier.** Levels finish loading 1–2 frames apart on different PCs. | README, *Not yet verified* |
| 7 | **The whole save folder is sent on every start**, including slots the session doesn't use. | `Game/SaveMirror.PackHostFiles` |
| 8 | **Live sessions drift around battles** (found by Stage 0's state hash). In a two-instance battle the guest corrects all party positions on every snapshot, and facing and enemy positions differ by small amounts afterwards. **Fixed:** each PC's own clock. The party's dash into a battle times its 0.1 s anticipation with `smoothDeltaTime` (Unity's average of that PC's recent frame times) against absolute `Time.time`; six frames make exactly 0.1 s, so float rounding ended it on frame 6 on one PC and frame 7 on the other. `GameClock` makes every time getter read the same on every PC. | `Lockstep/GameClock.cs` |

Finding 1 also means the README's "N of N snapshots identical" results prove less than they read: they confirm scenes and party positions only.

### Order of work

1. Stage 0.
2. Spike A (one day). Decides whether Stage 2 exists.
3. Stage 1. Independent of the spikes, so it can run alongside them.
4. Spike B, then spike C only if B passes. Decides whether Stage 3 exists.
5. Stage 2, then Stage 3, as the spikes allow.

### Appendix: spike instructions

Three short experiments that decide whether Stages 2 and 3 of this plan are possible. Each has a pass condition and a time box. Stop at the time box and record what blocked you.

| Spike | Question | Gates | Time box |
|---|---|---|---|
| A | Can a save be loaded from gameplay, without the title screen, under lockstep? | Stage 2 | 1 day |
| B | Does loading the area-entry autosave reproduce the live state at area entry? | Stage 3 | 2 days |
| C | How fast can the game replay recorded input? | Stage 3 | ½ day |

Run B only after the prerequisite below. Run C only if B passes.

#### Setup

- Game build 3.0.60151, mod built and deployed (`tools\install-to-game.ps1`).
- `steam_appid.txt` containing `1244090` in the game folder.
- Wrap every run: `tests/display-prefs.sh save` before, `tests/display-prefs.sh restore` after.
- Outputs land in `<game>\BepInEx\SosOnline\`: `log-<port>.txt`, `state-<port>.log`, screenshots.
- Test instances play from sandbox copies of the saves. Delete `SosOnlineTest-*` and `SosOnlineSession-*` in the save folder afterwards.

##### Finding game calls

The interop assemblies list every game class. To print a class's members:

```powershell
$g=(& .\tools\game-dir.ps1) + '\BepInEx'
[AppDomain]::CurrentDomain.add_AssemblyResolve({param($s,$e) $n=($e.Name -split ',')[0]; foreach($d in "$g\interop","$g\core"){ $p=Join-Path $d "$n.dll"; if(Test-Path $p){ return [Reflection.Assembly]::LoadFrom($p) } }; $null})
$a=[Reflection.Assembly]::LoadFrom("$g\interop\Assembly-CSharp.dll")
try{$t=$a.GetTypes()}catch{$t=$_.Exception.InnerException.Types | ? {$_}}
($t | ? Name -eq 'SaveManager').GetMembers('Public,Instance,Static,DeclaredOnly') | % Name | sort -Unique
```

To see what a game method calls, add it to `Targets` in `SosOnline/XrefProbe.cs` and start the game with `--sosonline-xref`. The call list is written to the log and the game quits. `--sosonline-xref=TEXT` lists the game methods that call one whose name contains TEXT instead.

Calls confirmed to exist in this build (signatures only; behaviour is what the spikes test):

| Class | Members |
|---|---|
| `SaveManager` | `AutoSave()`, `LoadSaveSlot(SaveGameSlot)`, `LoadSaveSlotAndSetLastIndex(SaveGameSlot)`, `GetAutoSaveSlot(int)`, `CreateTemporarySaveSlot()`, `UnloadSaveSlotData()`, `saving`, `CanSave()` |
| `SaveGameSlot` | `checkpointData`, `lastUsedEntranceId`, `PartyData`, `InventorySaveData`, `currencySaveData`, `characterStatsSaveData` |
| `CheckpointData` | `level`, `position`, `playerOrientation`, `savepointId` |
| `LevelManager` | `LoadLevel(LevelLoading)`, `GetInitialLevelInfo()`, `UpdateCheckpointData(ESavepointId, Vector3, int)`, `LoadingLevel`, `onLevelLoaded`, `EndCurrentLevelLoading()` |
| `TitleScreen` | `OnContinue()`, `WaitAndContinueGame()` |
| `SinglePlayerPlusPlayer` | `Join()`, `Leave()`, `BeginPlaying()`, `playing` |
| `SinglePlayerPlusManager` | `RemoveAllActivePlayers()`, `AssignCharactersToPlayers(bool, bool)`, `SnapCharactersOnCharacter(...)` |

#### Prerequisite — a state log that can see divergence

The current snapshot compares scenes and party positions only; its RNG probe always matches (see finding 1 in the plan). The spikes need more.

1. In `Lockstep/StateSync.cs`, extend `StateSnapshot` with separately logged components:
   - level id (`GameBridge.CurrentLevelId`),
   - per party member: HP, MP, position, facing,
   - gold and an inventory item count,
   - whether an encounter is running, and each combat actor's HP,
   - every enemy or NPC in the level that moves: name and position (sorted by name).
2. Remove `RngProbe`.
3. Make `ToString()` print one `key=value` group per component, so `diff` shows which one differs.
4. Add a harness flag `--sosonline-stateevery=N` (default 30) that sets the snapshot interval. Spike B needs `1`.

**Check.** Run `tests\two-instance.cmd` with the walk scripts. The two `state-*.log` files must still match. Then add a throwaway flag that changes one PC's party HP on a given frame, and confirm the next snapshot differs in the HP component only.

#### Spike A — reload in place

**Question.** While lockstep runs, can every PC load an autosave on an agreed frame and resume, without the title screen?

##### Steps

1. **Learn the load path.** Add to `XrefProbe.Targets` and run `--sosonline-xref`:
   - `TitleScreen.OnContinue`, `TitleScreen.WaitAndContinueGame`
   - `LevelManager.GetInitialLevelInfo`, `LevelManager.LoadLevel`
   - `SaveManager.LoadSaveSlot`, `SaveManager.UnloadSaveSlotData`

   Write down the sequence the title screen uses to go from a loaded save slot to a `LevelLoading`.
2. **Add `GameBridge.ReloadInPlace(int slotIndex)`.** Reproduce that sequence from gameplay: load the autosave slot, build the same `LevelLoading`, call `LevelManager.LoadLevel`. Keep `showTransition = true` so the game's own fade covers it.
3. **Add a harness flag `--sosonline-reload=F`** in `TestHarness.OnFrame`, on every PC:
   - frame F: `GameBridge.AutoSave()`. Each PC saves its own copy; guests write to their mirror folder.
   - frame F+120: log an error if `GameBridge.Saving` is still true, then call `ReloadInPlace`. Use a fixed frame, not "when saving finishes": completion time differs between PCs.
   - Lockstep keeps running throughout. Do not stop the engine.
4. **Re-join the guest.** After the load, the guest's co-op player is probably gone. Re-arm the auto-join (`Session._autoJoin`), or call `SinglePlayerPlusPlayer.Join()` on a fixed frame on every PC.
5. **Log** on every PC: the frame `LoadingLevel` becomes true, the frame it becomes false, and the frame the guest's `playing` becomes true.

##### Run

```bash
tests/display-prefs.sh save
tests/session.sh 27100 "--sosonline-start=0 --sosonline-guests=1 --sosonline-delay=3 --sosonline-script=tests/scripts/host-walk.txt --sosonline-reload=1300 --sosonline-shots=1290,1500,2300 --sosonline-quit=2400" "--sosonline-delay=3 --sosonline-script=tests/scripts/guest-join-walk.txt --sosonline-reload=1300 --sosonline-shots=1290,1500,2300 --sosonline-quit=2400"
```

Script paths are relative to the game folder; copy the scripts there or pass absolute paths. Frame 1300 is after the guest has joined (frame 1000) and walked. `--sosonline-reload` goes to **every** instance: each PC saves and reloads itself. Add `--sosonline-reloadpos` to both for the position-restore variant.

Compare:

```bash
diff <(cut -d' ' -f2- "BepInEx/SosOnline/state-27100.log") <(cut -d' ' -f2- "BepInEx/SosOnline/state-27101.log")
```

##### Pass

- No title screen in any screenshot.
- State logs identical on both PCs from the first snapshot after the reload to the end.
- The guest controls a character again without manual input.
- From frame F+120 to the party being controllable: under 5 s (300 frames).

##### Also record

- The gap, in frames, between the two PCs' "loading finished" frames. This sizes the loading barrier in Stage 0.
- Where the party reappears: the area entrance, the last save point, or where it stood.

##### Then, if it passed — position restore

Before the autosave at frame F, try `LevelManager.UpdateCheckpointData(savepointId, position, orientation)` with the leader's current position, and check whether the reload spawns the party there. If not, record the party's positions at frame F and move the party to them on a fixed frame after the load, on every PC.

Pass: the party is within 0.1 m of its pre-reload positions and the logs still match.

##### If it fails

Record which call failed or what state was left behind (stale co-op players, missing camera, input disabled). Stage 2 then falls back to the automated title-screen route.

#### Spike B — does a save reproduce the live state?

**Question.** Take PC "A", which walked into an area. Take PC "B", which loaded the autosave A made on arriving there. Fed the same inputs from the moment each finished loading, do they stay identical?

If yes, a joiner can catch up by replay and nobody else has to reload.

##### What to build

1. **Input recording.** Harness flag `--sosonline-record=FILE`. After each frame is applied, append the frame number and `InputOverride.Current` for the slot 0 and system channels (`InputSnapshot.Write`).
2. **Input replay.** Harness flag `--sosonline-replay=FILE` with `--sosonline-replayfrom=N`. In `TestHarness.Filter`, replace the local and system snapshots for target frame *f* with the recorded snapshots of frame *f − offset*, where the offset aligns the two "loading finished" frames (see below). Solo lockstep (`--sosonline-guests=0`) has only those two channels, so the filter is enough.
3. **Area-entry markers.** Log the first frame `LoadingLevel` is false after the level id changed (call it **L**), and the first later frame `GameBridge.CanSaveNow` is true (**C**).
4. **Autosave at C.** Harness flag `--sosonline-saveatentry`: on frame C call `GameBridge.AutoSave()`, and when saving ends copy the autosave file to `BepInEx\SosOnline\spike-b-autosave.sos`.

##### Prepare

- A save standing a few steps from an area transition, with a visible patrolling enemy on the far side. Put it in slot 0.
- An input script that walks through the transition, **stands still until after frame C** (so nothing persistent changes between L and C), then walks around for about 50 s, including into the enemy to start a battle. Add `--sosonline-bot` to play the battle.

##### Run A (records)

```bash
tests/session.sh 27100 "--sosonline-start=0 --sosonline-guests=0 --sosonline-delay=3 --sosonline-stateevery=1 --sosonline-script=<walk script> --sosonline-bot --sosonline-saveatentry --sosonline-record=BepInEx/SosOnline/spike-b-inputs.bin --sosonline-quit=<L + 3600>"
```

Keep `state-27100.log` as `state-A.log`. Note **L_A** from the log.

##### Run B (replays)

Copy `spike-b-autosave.sos` over the slot 0 autosave in a fresh sandbox, then:

```bash
tests/session.sh 27200 "--sosonline-start=0a --sosonline-guests=0 --sosonline-delay=3 --sosonline-stateevery=1 --sosonline-replay=BepInEx/SosOnline/spike-b-inputs.bin --sosonline-replayfrom=<L_A> --sosonline-quit=<L_B + 3600>"
```

**L_B** is B's first frame with `LoadingLevel` false after loading the save. The replay maps A's frame L_A + k to B's frame L_B + k.

The sandbox is rebuilt from your real saves at each launch (`SaveMirror.UseSandbox`), so for this run add a harness flag that copies a given file into the sandbox after it is created.

##### Compare

Shift frame numbers so L_A and L_B are both 0, drop the hash column, and diff the two state logs.

##### Pass

Every component identical from frame L+60 at the latest, for 3,000 frames, including the battle.

##### Partial results and what they mean

| What differs | Meaning |
|---|---|
| Party position or facing in the first frames only | Patchable. Record the party's positions at L on A, apply them on B at L, and rerun. |
| Enemy or NPC positions | A arrived through a door and B spawned from a save; if their patrols started at different times, this is not patchable by a simple transfer. Try aligning on the frame the level's objects activate instead of `LoadingLevel`. If still different: fail. |
| HP, inventory, gold | The save was taken after something changed. Check the script stood still until C, then rerun. |
| Battle outcomes only | Timing-sensitive state outside the hash. Add `--sosonline-trace` and compare the combat timing lines. |

##### If it fails

Stage 3 is dropped. Record the first differing component and frame. Stage 2 becomes the end state.

#### Spike C — replay speed

Run only if B passed.

**Question.** How many simulated frames per second can a PC replay?

##### Steps

1. Add `--sosonline-ff` to the replay mode: set `QualitySettings.vSyncCount = 0` and `Application.targetFrameRate = -1`, and leave `Time.captureDeltaTime` at 1/60. The simulation then advances one fixed step per rendered frame, as fast as the PC can go.
2. Mute audio while fast-forwarding.
3. Second variant: also disable the level cameras while fast-forwarding, and re-enable them at the end.
4. Log simulated frames per wall-clock second every 5 s, tagged with free roaming, battle, or loading.
5. Rerun spike B's run B with `--sosonline-ff` and confirm the state log still matches A's.

##### Pass

- State log still identical to A's.
- At least 5× real time while roaming (300 simulated frames per second).

##### Record

- Speed in each of the three situations, with and without cameras.
- The resulting rule for Stage 3: catch-up time = frames since area entry ÷ speed. Propose the cut-off above which the mod uses Stage 2 instead (starting point: 60 s).

#### Reporting

For each spike, add a short section to this file:

- pass / partial / fail,
- the numbers asked for under *Record*,
- the log lines or diff that show it,
- anything the next stage must handle.

Keep the harness flags you added; later stages reuse them as regression tests.
