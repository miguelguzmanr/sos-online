# Status

Current state of the project, for whoever picks it up next. Update it at the end of every working session: replace what changed, don't append a diary. Technical background is in [CLAUDE.md](CLAUDE.md), [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) and [docs/TESTING.md](docs/TESTING.md); causes and fixes in detail are in [docs/FINDINGS.md](docs/FINDINGS.md), the drop-in plan and its progress in [docs/PLAN.md](docs/PLAN.md). Older entries (released or superseded work, earlier open items, verification history) are in [docs/HISTORY.md](docs/HISTORY.md).

*Last updated: 2026-12-03.*

## State right now

- **Branch:** `main`. **Latest release:** `v1.25.0`, 2026-11-30 (`817ff76`, published by the user): the Options screen, co-op ending on the title screen while the host keeps hosting, the docs split. Previous: `v1.24.0` (2026-11-29, first with the 1.<protocol>.<release> numbers, `tools/version.ps1`), `v0.1.117`, `v0.1.108`, `v0.1.98`, `v0.1.86`.
- **Committed after v1.25.0, not released** (all on `main`; protocol 27): host decisions reach joiners that catch up (protocol 26); friends who joined mid-session rejoin by replay; one module for the host's timed decisions (protocol 27); the 2026-12-02 playtest fixes (`405c9e2`); the join tracker, four steps. Details below and in HISTORY.md. The user chose not to release a 1.25.1 for now.
- **Installed on the user's PC:** a dev build of `main` (`1.27.0+405c9e2-modified`, 2026-12-03, from the tests). Friends on v1.25.0 can't join it: reinstall v1.25.0 (`dist/SosOnline-1.25.0+817ff76.zip`) or release before playing with them. The 2026-12-02 playtest ran on v1.25.0.
- **Updates are manual from v0.1.60 on.** v0.1.56 and older download v0.1.60 at their next start; after that, *sos-online \<version\> (\<update\> available)* on the title screen and *Check for Updates* under **Mod Options**.
- **Tests** run hidden (`VISIBLE=1` shows them). Single and two-player scripts run from the user's newest save (`--sosonline-start=0a`); `tests/three-player-*.sh` and `tests/rejoin-paused.sh` use the sandboxed fixtures in `tests/saves/` (`midgame-necromancer/`, `endgame-worldmap/`).

## Open items, by priority

1. **Full sweep before the next release** (`bash tests/sweep.sh`). The last full sweep (2026-12-01, 29 runs, hidden, tree with the join tracker's first step) passed: no errors, 0 `[jointracker] mismatch` in 135 state changes; `dropin-owngame` had one facing corrected in place (f3330). The join tracker's steps two to four and the playtest fixes were tested by the individual join tests only.
2. **Steam verification of the 2026-12-02 fixes** (findings §26, `405c9e2`, every PC needs the load fix):
   - Stuck loading screens: the cutscene load after Malkomud and the Mines from its autosave waited for game time at scale 0 and never ended. A load still going 600 frames after it started now lets game time run on every PC (`GameClock.WatchLoad`).
   - 50 fps all evening with guests shown waiting: automatic Input Delay counted one trip. With two guests it now counts guest to host to guest (`Session.AutoDelay`; 4 frames at 32 ms).
   - Tested hidden: the user's autosave copy loads (both PCs end at f613, 233 checks, 0 corrections); three players at 32 to 48 ms: 58.8 fps at 2 frames, 59.9 at the new 5. Loopback didn't reproduce the 50 fps.
3. **Join tracker** (`Net/JoinTracker.cs` for the host, `Net/GuestJoin.cs` for the joiner; docs/ARCHITECTURE.md, *Drop-in*, *Join states*). Done: first step 2026-12-01 (ran beside the flags, 27 tests), second step 2026-12-02 (drives the host; the per-friend flags are gone from `Peer`), third and fourth steps 2026-12-02/03 (the joiner's tracker runs, then drives it; the guest flags `_resyncing`, `_awaitingMirrorReload`, `WaitingForResync`, `_askedToJoin` are gone).
   - State changes are logged in every run (`[jointracker] f… Sam: Replaying`, `[guestjoin] f… Replaying`).
   - One behaviour change: a guest out of sync when co-op stops, or waiting to rejoin when the host goes to the title screen, goes back to a solo game at once.
   - Tests: 57 unit tests (`dotnet test SosOnline.Tests`); new `tests/host-joins.sh` (in the sweep: Join Mode Approval, Return to Area Start with a reload joiner, the host ending co-op mid-replay with `--sosonline-oncatchup=N:end:1`); `dropin.sh` takes `HOSTONLY` and `ANYWHERE=0`; test joiners the host lets go quit at once (`TestHarness.QuitAfterLockstep`). Join tests and `resync` with `--sosonline-hpdivergeagain` pass hidden on the fourth step.
   - Still no test: postponed reloads, a stop mid-join.
   - Fixed 2026-12-03 (found by `rejoin-after-join` in the join sweep): when the host's rejoin files reached an out-of-sync guest before its leave frame, the tracker dropped them and the guest waited behind the rejoin screen forever. They now load when it leaves the run. Hidden: `rejoin-after-join` twice (by replay, 88/88 each), `resync` (240/240), `resync` with `--sosonline-hpdivergeagain` (reload fallback, 129/129); 58 unit tests.
4. **Scheduled events** (2026-12-01, protocol 27, `Net/ScheduledEvents.cs`, xUnit project `SosOnline.Tests/`): Team Timing, Team Bonus, Input Delay, battle-turn commands and characters given back share one message (`Msg.ScheduledEvent`), one area-log list and one recipient rule (every peer running frames, a replaying joiner included). A decision arriving after its frame logs `[events] … arrived after it` and counts as out of sync. A friend joining by a reload in place gets the Team Timing and Team Bonus values on its join frame and every decision already scheduled. Tested hidden (`catchup-decisions`, `team-timing`, `battle-turns`, `dropin`, `resync`, `rejoin-after-join`, `rules-sync`: 0 differ). Not tested: a real late decision. **Open:** a guest already playing reads the rules in `DropInReload` and applies them at once, not on the join frame, so a Team Timing change scheduled close to a drop-in could switch that PC a few frames off the others.
5. **Not yet tested over Steam:** live casts of the other custom base-game moves and the 6 DLC moves (needs a DLC save); live `TimeQTEHandler` rescues and rapid multi-hit block reuse (a bot that blocks relative to the hit is still to do); Load Game refusal for a DLC save and the host refusing a joiner while in the DLC; the rejoin-loop fix and the fishing fix (both found 2026-11-16, tests pass); the reorganised Online page; a re-sync in battle over the relay; a lost battle while a friend waits; Return to Area Start (also in a cutscene with Pause for Everyone); **Send Logs to Host** with a crash dump; the DLC notice and base-game intro; upgraded blocks no longer crashing.
6. **Not reproduced, watch in logs:** the shop opening on the host only (f5759, `pause differs`), a Bosslug split and pause state differing in replays (all followed a level load); Assign Players opening on the host while the pause menu closed on the guests (f26740, maybe the DLC difference); the player bar missing on the title screen during a Steam session (the log now says why: `[bar] shown …` / `[bar] hidden: …`).
7. **Found, not investigated:** the `midgame-necromancer` fixture's level load never finishes (from it `scene Empty loaded: game time held` is never released and an encounter at f1500 never starts), perhaps since findings §21 held time from the scene load; `three-player-*` and `rejoin-paused.sh` use it.
8. **Older, not touched:** party AI replaying differently after a leave mid-battle (Valere moved 3.3 m at f1680; falls back to a reload); logic clipping (`LogicClippingManager`) shows a replay the Bosslug a snapshot early and might differ live between PCs with different window sizes; guest crash after a re-sync in a battle (no repro; the log zip includes the crash dump); folded methods not covered by the deterministic-random wrappers (`CombatActor.OnPlayerPartyTurnDone`, `OnAnyCharacterTurnDone`, `OnPlayerCharacterTurnDone`, `OnEnemyCharacterTurnDone`); battle probes (turn, damage, clock lines) stay until battles are confirmed over Steam; a tolerance for the NPC position check (not needed with the cause fixed); the game's controller rumble goes to the current turn's player when another presses Interact, as locally (`[rumble]`), keep or not is open; the host's save lost on 2026-11-16 (autosave overwritten by a title-menu test) is not recoverable, every test run is sandboxed since.

## Verification

Verified, as of the last sweeps (history in HISTORY.md): plugin loads and every Harmony patch applies, none on shared native code; two- and three-player sessions over UDP loopback in sync (battles, saves, drop-ins by catch-up and reload, rejoin, doors, two joiners, camping, title menus); Steam lobby, a 14-minute v1.24.0 Steam session with a friend at delay 3 (1,625 checks, 0 corrections) and the 2026-12-02 three-player session on v1.25.0.

Not yet verified:
- Steam P2P beyond those sessions (items 2, 5 above).
- 3-player transient menu timing: `three-player-menus.sh` has a 1-frame difference for P2 at f2700 right after Assign Players closes (f2672); `stage1.sh` had one once after a local pause menu (f1440, corrected in place).
- Untested scenes and minigames: Wheels, crypt generation, co-op additional-player QTEs, `FixedUpdate` RNG ordering, multi-frame coroutines and open generics in scenes `--sosonline-rngprobe` hasn't covered.
- Long sessions, heavy area streaming, cutscenes (async loading is the most likely source of desyncs).
- 3-player Assign Players badge colour for P3 is approximate; accented names are kept but the game's small font may not draw them.

## Known limitations (by design, for now)

- Joining mid-session waits for a moment the game allows saving. If nobody joined, left or swapped characters since the area entry, only the joiner waits; otherwise everyone briefly reloads an autosave.
- Guests can't open Options from the shared pause in battles and cutscenes.
- If the host leaves, the session ends; the host's save is the shared one.
- A desync of the host's own game can't be detected (the host is the reference).
- If one PC can't keep 60 fps, everyone slows down with it.
- Mod and game versions must match on every PC (checked when joining).
