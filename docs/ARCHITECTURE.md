# Architecture

How the mod works, in full: the reference behind [CLAUDE.md](../CLAUDE.md), which has the summary and the working rules. Tests and test flags are in [TESTING.md](TESTING.md).

## How it works

**Deterministic lockstep over the game's own input.**
- Every peer runs the full game from the same save.
- Each frame, every peer sends its controller input to the others.
- Every peer feeds all players' inputs into the game at the same frame, with a fixed 1/60 s time step.
- Same code, same input, same time step: everyone runs the same simulation. Local co-op does the rest. A remote player is, to the game, simply local player 2 or 3.

| Piece | What it does | Code |
|---|---|---|
| Input override | Rewired's `Player.GetButton*/GetAxis*` (all 25 getters) answer from the synced frame. Every game system (movement, menus, combat, the co-op Join and Leave) reads input through them. | `Lockstep/InputOverride.cs` |
| Input capture | Reads the local hardware through the original getters: 13 flags (down, up, repeat, short or long press, …) and axis values for each of the game's 59 actions. | `Lockstep/InputCapture.cs` |
| Lockstep engine | Runs in Rewired's update. Captures input for frame N + delay and sends it. Waits for every player's input for frame N, applies it, and reseeds `UnityEngine.Random` from (session seed, frame). The delay changes only when the host changes **Input Delay** during co-op (`Session.SetInputDelay`): every PC switches on a frame the host picks a few frames ahead (a scheduled event, below). Auto is worked out from the ping then, not kept up to date. | `Lockstep/LockstepEngine.cs` |
| Scheduled events | The host's timed decisions: **Team Timing**, **Team Bonus**, **Input Delay**, battle-turn commands and the character a returning friend gets back. The host picks a frame a few frames ahead, sends it as one message (`Msg.ScheduledEvent`: frame, kind, event) to every peer running frames (playing, or replaying a catch-up), and every PC applies it on that frame. The area log keeps the ones since the area entry, with the settings' values at the entry, so a catch-up replay applies them on the same frames. A guest that gets one for a frame it has already applied counts as out of sync and rejoins. Each kind is a small record in one table; Session supplies what it does (`TeamTiming.Apply`, `BattleTurns.Apply`, …). The module uses no game types and has unit tests (`SosOnline.Tests`). | `Net/ScheduledEvents.cs` |
| Shared game clock | Unity's time getters (`time`, unscaled time, `smoothDeltaTime`, `frameCount`) are hooked at the native level and read the same on every PC: local time plus an offset re-based on every level load's release. Each PC's own clock made 0.1 s timers end a frame apart (float rounding at a different magnitude), which drifted every battle. | `Lockstep/GameClock.cs` |
| Device routing | During a session your pads and keyboard drive your slot's player. The game's automatic controller (re)assignment and its pause on focus loss or Steam overlay are suspended, because they would only happen on one PC. | `Patches/Patches.cs` |
| Levels loaded during play | The golem's throw and other levels the game loads next to the current one (`LevelLoader`, outside a level load) activate their scenes and start on frames the host picks, with game time held in between; replays take those frames from the area log. | `Lockstep/AdditiveBarrier.cs`, `Net/SessionAdditive.cs` |
| Save backups | Before the game writes or deletes a save file, and before a new session replaces a guest's mirror, the old file goes to `SosOnlineBackup\Saves\<file>\` (own saves) or `SosOnlineBackup\Session saves\<file>\` (the mirror), named by when it was written; identical content is skipped; the last 50 per file plus one per day for 30 days are kept. When co-op starts, ends, a guest joins, or a desync is found, the session's saves are copied to `SosOnlineBackup\Sessions\<date-time> <what>\` (last 30). Test runs keep their backups inside their sandbox and may only write saves inside `SosOnlineTest-*` or `SosOnlineSession-*`: anything else is redirected to `SosOnlineTest-blocked` with an error. | `Game/SaveBackup.cs` |
| Save mirroring | The host sends the save the session plays from (that slot and the index) to the guests. Guests redirect the game's save I/O to `SosOnlineSession\`, so their own saves are never read or overwritten. Options stay each PC's own. | `Game/SaveMirror.cs` |
| Host fixes | Every 30 frames the host sends a snapshot: scenes, RNG, party positions. Guests compare it with their own state at that frame, correct small position drift in place, and report real divergence as a desync. | `Lockstep/StateSync.cs` |
| Session and transport | Friends-only Steam lobby, Steam Networking Messages (relayed by Valve, NAT handled), star topology through the host, handshake checks (mod protocol, game version, input configuration). | `Net/Session.cs`, `Net/Transport.cs`, `Steam/SteamApi.cs` |
| Steam joins | `+connect_lobby` at launch, overlay invites and friends-list **Join Game** while running (observed from Facepunch's callback dispatcher). | `Steam/SteamInvites.cs` |
| DLC | During a session a DLC counts only if every player owns it. The game checks DLC per PC (`PlatformManager.IsDLCUsable`), so an owner played other scenes and got other new-game items than a friend from the same save. Each PC sends the DLC it owns in its hello; the host fixes the session's set (at the start, narrowed on a joiner's join frame, which then always reloads in place) and every PC answers from it. A save in the DLC can't be played with a friend who lacks it. | `Game/DlcGate.cs` |

### Client-side timing for timed hits and blocks

**The problem.**
- Under lockstep, every press reaches the game exactly *delay* frames after the player made it. At 50–100 ms of ping that is about 3–8 frames.
- Sea of Stars' timing windows are about the same size, so judging presses on arrival would turn timing into a ping lottery. At 8 frames of delay a perfectly timed hit misses.

**The fix.**
- Every timing decision is judged against the moment the player actually pressed, relative to what they saw.
- With lockstep delay D, inputs up to D frames ahead of the current frame are already captured by every peer; they are what players pressed while seeing the current frame. So every peer can grade each press identically from its *origin* frame, with no extra round trip.
- The cost is a short wait on impact frames when a peer's input is still in flight.

| Mechanic | Decision point | How it is judged |
|---|---|---|
| **Timed attack** | `TimedAttackHandler.GetResult` at impact (asynchronous) | The call is deferred by D frames, and the game's after-hit window is stretched by D so late-arriving presses still count. The verdict is replaced with a grade from origin times using the game's own rules. Before impact: the latest press within `beforeWindow`. After impact: the first press within `afterWindow` of the impact. The game's frame quantization is reproduced (a press read in the frame that times out still counts). |
| **Timed block** | `PlayerCombatActor.GetBlockResult` at the enemy hit (synchronous) | Look ahead D frames for the presses of every player whose press counts (everyone on Original Team Timing, the character's player on Hits Only and None). Success if the latest press made at or before the hit still had its block up (block duration), with the same frame rule. A press used retroactively is consumed so the block doesn't replay late, and the game's own block (`TimedBlockHandler.DoBlock`, pose and flash) is played on the hit frame instead (`--sosonline-noblockpose` leaves it out). |
| **Time-to-event QTEs** | `TimeQTEHandler` | Windows are evaluated as of D frames ago. *Not exercised yet: no such QTE in the test battle.* |

**Verified** with timing bots that press relative to what they see on screen (`tests/ab-run.sh`):
- **Attacks:** the game's local rule is success for presses from 7 frames before to 13 frames after impact. At D = 8 with compensation, every edge case matched: −8 fail, −7/−3 before-success, +1/+6/+12/+13 after-success, +14 fail.
- **Blocks:** the local rule is 8 frames before to the hit. At D = 8: −9 fail, −8/−3/0 success, +1 fail.
- **Without compensation:** a press 6 frames after impact fails, a block 3 frames before the hit fails, and a too-early block 9 frames before the hit succeeds.
- **Online:** host and guest each made their own timed hits at D = 8. The timing verdicts were identical on both PCs and 87 of 87 state snapshots matched. Look-ahead waited 49–101 ms in total over the whole battle on loopback.

**Trade-offs:**
- A timed hit resolves up to D frames later than in local play: the damage number appears about 0.1 s later at D = 8.
- A missed one waits that much longer before the game moves on.
- **The game's success is never taken away.** The game judges each press when it arrives (D frames late) and shows its flash, checkmark and block pose then. A hit or block the game counted stays counted, even when the press was too early as made: a press counts if it was in time when made or when it arrived. Taking it away showed a checkmark and then the hurt animation (findings §24). The cost: online, presses up to D frames too early also count, so timing is a little more forgiving than offline.
- Visual feedback otherwise follows the game's own check, so the success sparkle can still be missing for a hit the mod upgraded. The damage always follows the graded result.

### Team Timing

Host setting **Team Timing** (`Lockstep/TeamTiming.cs`; `--sosonline-teamtiming=original|hitsonly|none`): whose presses count for a timed hit or block. **Original** (default) is the game's own team timing: anyone's press counts, the best one wins. **Hits Only**: a block counts only from the player who controls the blocking character. **None**: also hits; the player who has the turn times its moves, a combo also its characters' players and a player who got the turn passed. Characters nobody plays stay team-timed.
- Moves are recognised at `EncounterController.DoCombatMove`. Other players' Interact reads as not pressed inside a limited attack or block (`TeamTiming.Hides`, asked by `InputOverride`), and their entries in the game's `TeamQTEResult` become "no press" (`TimingCompensation.Limit`).
- The game's timed-hit panel (right side) hides the row of a player whose press didn't count, so it doesn't read as a miss; it comes back with their next hit (`PanelRowPostfix`, display only).
- The host can change it during co-op; it applies from the next battle (a scheduled event, in the area log). Joiners still replaying a catch-up get the change live, like players already in.

### Timing meter

**Options** → **Preferences** → **Timing Meter** (`Settings.TimingMeter`, `TimingMeter` in `sosonline.coop.cfg`, default Off; `--sosonline-timingmeter` turns it on for a test run). This PC only, display only (`UI/TimingMeter.cs`).
- After every timed hit and block, a panel on the right shows how early or late each player pressed, in ms, against the hit as they saw it. Its bar runs from 30 frames before the hit to 30 after: the window as a band, the hit as a white line, one mark per press in the player's colour. Rows: *50 ms early*, *On time*, *Missed: 200 ms early*, *Didn't count: …* (Team Timing). Online it also says *Blocked in time. No block pose shown.* (a look-ahead block whose press was consumed), *Waited N ms for the others* (over 30 ms of stall around the hit) and the input delay.
- Online, presses come from the applied frames' synced input (origin = applied frame − delay, `LockstepEngine.PeekApplied`, which never waits); a consumed block press is handed over by `TimingCompensation`. Solo, from `Player.GetButtonDown("Interact")` per game player each frame in battle, in `Time.frameCount`.
- Grades come from the result the game gets (after the mod's grading and Team Timing). Windows in frames: a hit `floor(before·60)` before and `floor(after·60)+1` after, a block `floor(duration·60)+1` before.
- Every timed input is logged once its late presses are in (20 frames after the window): `[timingmeter] hit f1234 window=-7..+13 delay=8 wait=12ms poseskipped=0 P1=-3:success P2=+15:miss`. Online always; solo for blocks always and for hits while the meter is on (the hit's result is wrapped only then).
- **Moonerang and Sunball** (`UI/TimingMeterMoves.cs`) time themselves outside the timed-hit and block calls, so the meter reads their own decisions. No window band: only the moment and the presses.
  - Moonerang: each catch (`MoonrangSpecialMove.OnProjectileReachedPlayer`); caught means `DeflectProjectile` ran inside it. The first two catches (`hitCount` below `freeHits`) need no press and are shown only when they end the move. Measured at 1 frame of delay: presses 2 to 17 frames before the catch counted; 18 and more before, and 0 to 10 after, missed.
  - Sunball: the release (Interact up) against the frame the ball reached full size (level 1 at `SpawnSunball`, a level every 42 frames by `SunballProjectile.SetLevel`, up to `sunballMaxLevel` 4). The verdict is the state's `playerQTEResult` at `ThrowSunball`: SuccessPerfect for releases 5 to 14 frames after full size, FailDidNoPress before it and 35 or more after. Held on, the game throws it 63 frames after full size: *Held too long*.
  - Neither is compensated for input delay online yet.

### Drop-in / drop-out

**Drop-out.** A player can leave at any time; the others keep playing.

| How they leave | What happens |
|---|---|
| Pause screen → **Leave Co-op**, or pause menu → **Online** → **Leave** | The game's pause menu is driven by synced input, so every PC runs the choice on the same frame. The player's inputs already sent are still used; the slot is empty from frame + delay + 1, on every PC. |
| Quitting, or the title-screen **Leave** | The host picks the leave frame: the first frame after the last input it received from them, which it has already forwarded to everyone. It broadcasts that frame. |
| Crash or lost connection | The host notices at once when Steam reports the connection lost, or after 2 s without input from that player, then does the same as above. |

- On the leave frame, every PC calls the game's own `SinglePlayerPlusPlayer.Leave()`, and their character goes back to the party AI.
- The leaver keeps playing solo on their copy of the host's save.
- Only the host ending co-op ends it for everyone. The host then leaves the Steam lobby 1.5 s after the end frame (guests stop on that frame first), so a friend who was still joining can't start a new session. **Open on Start** stays as the host set it.
- **Back to the title screen** (Pause for Everyone → **Return to title**, which runs on every PC): once the title level's load is released, the host ends co-op on a frame it picks, as with **End Co-op**, but keeps hosting: friends stay connected and wait on the title screen (*Co-op ended. You're still hosting.* / *Co-op ended. Waiting for Alex to start…*), and the host's next **Load Game** starts co-op with them again (`Session.EndIfBackAtTitle`). A friend who was still joining (waiting or catching up) is then an ordinary lobby member, so that start takes them too; one that wasn't on the title screen (catching up, its replay short of the others' return, or waiting to be let in while playing its own game, which joining replaces anyway) loads it itself (`GameBridge.LoadTitleScreen`). While the start waits, the host's status names who isn't ready yet (*Waiting for Sam…*). Before, co-op kept running on the title screen and the Online page offered no way to end it.
- **Back to solo.** Whenever lockstep stops on a PC (a leave, the end, a lost connection), that PC moves its keyboard and pads to the game's P1, who controls the leader, and makes every other co-op player leave, so the party AI takes their character. If the game refuses a leave (a battle, a cutscene) it retries every second. A guest that is re-syncing is left alone: it drops in again.

**Drop-in.** Lockstep syncs inputs, not world state, so a newcomer can't be streamed into a running game. It rebuilds the game instead: by a short reload for everyone, or by a replay on the joiner's PC.

*Rejoin* (host setting, **Options** → **Co-op** → **Rejoin**: **Off**, **Approval**, **Auto**; `Settings.Rejoin`, `Rejoin` in `sosonline.coop.cfg`). It covers every reload that affects everyone: a new friend, a guest reconnecting, a guest that got out of sync and can't catch up.
- **Require Approval (Safest)**, the default: the friend waits until the host lets them in. The host gets a toast (*Robin wants to join. Pause to let them in.*, or *Robin needs a reload to rejoin. Pause to let them in.*), a held *[P3] Wants to join* notice and, right under **Resume** on its own pause screen (also its battle and Return to Area Start pages), **Let Robin In** (`Session.LetIn`). Then everyone reloads in place (below) at the next area entry. The friend sees *Waiting for Alex to let you in…*, then *Alex let you in. You'll join in the next area.* (`Msg.Welcome` is sent again).
- **Auto (Experimental)**: the same reload without asking.
- **Off**: friends join only while the host is on the title screen (`Can't join: Alex is playing. Join when they're on the title screen.`). A guest that gets out of sync and can't catch up is let go (*your game went out of sync. Regroup at the title screen.*), and guests don't reconnect.
- A re-syncing guest (a desync) first tries a quiet catch-up replay (below) in every mode but Off's let-go; only when that can't work does it need the reload, and the setting decides.
- **Catch Up** (tests only, `--sosonline-joinmode=catchup`, the default of test runs): the replay first for new friends too, the reload as its fallback. Not in the menus.
- Choosing **Return to Area Start** (host's pause screen, while someone waits) lets everyone who waits in at once: the area starts over from its entry save.

*Reconnecting.* A guest that loses the host (Steam reports the connection lost, or 10 s without its input; the host drops a silent guest after 2 s) while co-op runs, with Rejoin not Off and co-op not ended by the host, doesn't go back to the title screen: it shows *Lost connection to Alex. Reconnecting…* and tries the same lobby (or UDP address) every 5 s for 60 s, giving up an attempt the host hasn't answered (`Session.LostHost`, `TryReconnect`). The host has dropped the slot by then, so the guest comes back as a rejoin, under the Rejoin setting. A guest the host removed, or one whose host ended co-op, doesn't retry. After 60 s: *Couldn't reconnect to Alex*.

*Catching up (only the joiner waits).*
- On every level load's last frame (the area entry), every PC autosaves. The host keeps a copy of that save, the inputs of every frame since, its state snapshots, and its scheduled events since then (`Net/AreaLog.cs`).
- A joiner gets that save, loads it, and replays the inputs since the area entry with rendering and sound off (about 800 frames per second on loopback), checking the host's snapshots as it goes. Then it follows the live inputs.
- Once it is level with the session, the host picks a merge frame: every PC adds the player there and the joiner takes a party member. The players already in never stop.
- If a player joined or left since the area entry, the replay would be over 5 minutes, it disagrees with a host snapshot, or it takes over 2 minutes, the joiner drops in by a reload instead (below).

*Reload in place.* Everyone reloads the area entry autosave in place, behind the game's own fade, without leaving gameplay. Only at an area entry: the save doesn't hold a room's own state, so a reload mid-room undid it (a placed stone and the wall it raised came back unsolved; findings §20).
- A friend who joins mid-session is admitted as *waiting*. Their game tells the host once it has finished starting (`Msg.Booted`). At the next level load the host schedules (`BeginDropInAtEntry`, when it picks the release frame), the drop-in comes along: every PC autosaves on the release frame anyway (`AreaLog.SaveAtEntry`), and that save is the drop-in's. If the game doesn't save there (a scene at the entry), the next area entry tries again. Lockstep keeps running.
- **Players hold still** from that frame until the join frame (`LockstepEngine.HoldPlayers`): every player's input is applied as empty (the system channel still runs), so nothing done in between, such as pulling a lever, is undone by the reload. Everyone sees *Robin is joining. Hold on…*. The hold ends (`Msg.PlayersRelease`, scheduled like other host messages) if the joiner isn't ready within 20 s, the area changes or a battle or scene starts; the next area entry tries again. The area log records the held (empty) input, so a replay crosses a hold.
- The host sends its saves to the joiner, who loads them into its mirror folder wherever it is (title screen or its own game, once the game has finished booting) and reports ready.
- The host picks a join frame a few frames ahead and sends it, with where every party member stands, to everyone. The joiner starts lockstep on that frame with the inputs the host has buffered for it.
- On the join frame every PC, the joiner included, loads the autosave in place (`GameBridge.ReloadInPlace`): the leader spawns where it stood, the loading barrier ends the load on one frame everywhere, and two frames later every party member is put back on its own position.
- Co-op players aren't in the save, so on the join frame every PC lets the guests leave co-op, and each guest takes a party member again automatically: the mod presses the game's co-op **Join** for them, through synced input. The same happens after a session start.
- Nothing happens between the autosave and the join frame (the hold), so no progress is undone.
- If a level load or battle is running on the join frame, every PC sees it on that frame and the join is postponed until the next area entry.
- Test scripts that walk inside one area keep the old trigger with `--sosonline-dropinanywhere` (a fresh autosave once the game has allowed saving for half a second); `tests/dropin.sh` with `DOOR=F` tests the real path through a synced test door (`--sosonline-door=F`).

**Assign Players.** The game's own screen, made session-aware.
- Offline it is device-driven. A gamepad joins by pressing a button (the screen polls every *local* device), and finishing moves devices between the game's players P1–P3.
- Online:
  - The screen is rebuilt identically on every PC (the players currently playing, plus whoever opened it).
  - Players join and confirm with their synced input. Keyboard players work too, through fallbacks from the regular UI actions.
  - The game's device shuffling is ignored during sessions.
  - On submit, each session slot is remapped to the player number its cursor chose, on every PC. Cursor, ready and the game's character assignment already run on synced input.
  - The keyboard stands in as every online player's device on the screen, but each player's icon shows the device they use (keyboard, Xbox, PlayStation, Switch or Joy-Con pad, the game's own sprites). Each PC finds its own with the game's own choice (`InputDeviceIcon.GetControllerIcon` on its last active controller, the same as the button prompts) while the screen is open and sends it when it changes (`Msg.DeviceKind`, display only); until it arrives the keyboard shows. Each icon shows the player's name under it and is tinted in their colour (P1 cyan, P2 amber, P3 pink), so it reads as theirs even in another player's column. Two players can pick the same character, as in the game; their icons stack in that column.

**Verified** (loopback, 2–3 instances):

| Scenario | Result |
|---|---|
| Guest leaves | Applied on frame 905; the host keeps playing alone. |
| Guest process killed | The host drops the slot after 2 s and keeps playing. |
| Synced pause-menu leave | Applied on frame 905 on both PCs. |
| Third player joins mid-session (drop-in in place) | The joiner is booting when it joins; the first autosave goes stale and is replaced. Existing players: 92–95 frames (about 1.6 s) from the join frame to the load's release, never via the title screen; both guests play again 5 frames later and the joiner walks its character. After the join, the joiner's state matches the host's exactly (73–81 of 73–81 snapshots, four runs); guest 1 differs only by up to 1 cm in positions, within the 2 cm correction, with no mismatch reported. |
| Assign Players | Opened online; P2's cursor took the P1 column. After confirm, on both PCs the guest drives P1/Zale and the host P2/Valere. The screen closes through the game's own path; all 57 snapshots match. |

### Battle turns

**The game's way** (traced 2026-11-26): a battle starts by unassigning every co-op character. For each player turn the game takes the next character from the turn queue (`EncounterController.GetNextActor`), picks a player at random from the seeded RNG (one turn per player per round), makes every party actor answer to that player (`PlayerCombatActor.SetPlayer`) and calls `SetCurrentPlayer`. That player can move the cursor to any character that still acts. The game waits for them: an idle player stalls the battle.

**Your character, your turn** (`Lockstep/BattleTurns.cs`, host setting **Battle Turns**: **Custom** by default; **Original** is the game's own way, fixed when the session starts and sent with every lockstep start):
- Outside battles every PC records which character each slot controls, on the applied frame (synced state).
- `SetCurrentPlayer` gets the owner of the character the turn starts on; when nobody playing owns it, the game's pick (or, if that player has nothing left this round, the owner of the first character still to act). The actors are set to answer to that player.
- The cursor starts on the current player's own character (or one nobody owns), and moving it skips characters other players own.

**Host commands** (host pause screen, which opens in battles for the host only; the game has no pause there): **Take This Turn** and **Pass Turn to P2** go out as scheduled events on a frame every PC can still schedule; on it every PC calls `SetCurrentPlayer` for the receiver, who may then control any character until that turn ends. Nothing happens if no player is choosing a command by then. **Players** → a player → **Remove** (also outside battles) sends `Msg.Removed` and the usual scheduled leave. Turn commands are in the area log, so a catch-up replay runs them on their frames; a joiner already replaying gets new ones live (protocol 26).

**Level ups** (`Lockstep/LevelUps.cs`, the same **Battle Turns** setting). The game's way (traced 2026-11-28): after a won battle `LevelUpSequence` fades out, loads its own `LevelUp` scene, and `LevelUpSceneController` levels up one character at a time, each with a `LevelUpScreen` of stars (the bonus choices). The cursor moves with the UI player's input (`SinglePlayerPlusManager.GetUIInputsPlayer`), but the screen's `Update` confirms with the game's first player (`InputManager.FirstPlayer`, P1): in local co-op P1 picks every bonus.
- With **Custom**, as a character's level up starts (`LevelUpCharacter`, and again at `LevelUpScreen.Init`), every PC makes its owner (the same record as battle turns) the UI player, and the screen's `Update` checks the owner's synced confirm instead of P1's. A character nobody playing owns keeps the game's way. The UI player goes back to the game's own at `EndLevelUp`.
- *[P2] Level Up* shows on every PC while the screen is open (`MenuStatus`).
- **Level-up barrier.** The `LevelUp` scene loads asynchronously and arrived a frame apart on two PCs, so the whole level up ran a frame apart, the character stood half a step away and the cursor started on another star: the same confirm picked another bonus (split). Now game time stands still from the end of the fade (`LevelUpSequence.OnTransitionInDone`, the same frame everywhere); `LevelUpSceneController.DoLevelUp` waits until every PC has the scene (`Msg.LevelUpReady`), and every PC starts it on the release frame the host picks (`Msg.LevelUpRelease`, in the area log for replays; protocol 19). The hold starts and ends on the same frames everywhere, so the clock needs no new base; state isn't compared meanwhile (`LevelUps.Holding`).
- Test: `tests/level-up.sh` (`OWN=1` Custom, `OWN=0` Original), with `--sosonline-awardxp=F` (XP one short of the next level), `--sosonline-onehit` (enemies die on their next hit) and `--sosonline-botlevelup=N` (the bot moves the cursor N stars right, then confirms).

### Native-code safety

IL2CPP folds identical native functions (empty virtuals, trivial getters and setters, shared generic code) into one. Detouring such a function also hooks every method sharing it, with unrelated `this` objects. Two defenses (`NativeCode.cs`):
- **Audit at load.** The plugin enumerates every method of every class in the IL2CPP runtime (80,235 native functions) and removes any of its own patches that land on shared code. The current build audits 103 patched methods with 0 shared.
  - Early on, this caught three such patches: `SteamPlatform.IsInFocus` was shared with Rewired joystick-map getters. All three were replaced.
- **Runtime class guard.** Every instance patch first checks the real IL2CPP class of `this`. This also covers sharing with generic instantiations, which metadata can't enumerate. For example, `InputManager.SetControllerAssignmentMode` turned out to share code with `ObjectPool<T>` methods.

### Native menus

The menus use the game's own widgets, so they look, sound and navigate like the rest of the UI. This follows the sh2-online approach.

- **Title screen:**
  - An **Online** entry, copied from the Options button.
  - Choosing it swaps the title list for the co-op entries, with a status line under them.
  - Entries: **Host**, **Join** (friends who are hosting; *No friends are hosting right now* when none), **Load Game** (the game's own save screen, `UI/OnlineSaveScreen.cs`: its slots, details and autosave choice, without copy and erase; the chosen save starts co-op instead of loading), **Invite Friends** (Steam overlay), **Options** (the mod's Options screen, below), **Ask for Logs**, **Stop Hosting** / **Leave Co-op**, **Back** (each only when it applies).
  - **Open on Start** opens the game to friends every time it starts, title screen included. Opening by hand (**Host**, or pause → **Online** → **Open**) and ending co-op never change it. The status under the list is one line (the players are on the player bar), so the list stays above the game's copyright row (the status is hidden on a page long enough to reach it). Entries are in Title Case. B puts the cursor on **Back**; B on **Back** goes back, and the cursor lands on the entry that opened the page. Once an update is downloaded, **Restart to Update (1.24.0 -> 1.24.1)** comes first.
- **Options screen** (`UI/ModOptionsScreen.cs`, this PC only): one screen with tabs, drawn in the look of the game's own Options screen (its panels, tab bar with the Q/E prompts, rows, value pills, level pins and hand cursor; measured with `--sosonline-titleoptions=tree`), on the mod's canvas. Opened from the title screen's **Online** → **Options** (the title screen hides behind it, as for the game's Options) and from the pause screen's **Options**.
  - Tabs: **Co-op** (**Open on Start**, **Rejoin**, **Input Delay**: Auto, Low, Medium, High = 0, 2, 5, 8 frames, Auto from the ping, at least 2), **Battles** (**Battle Turns**, greyed during co-op with *Can't change while playing*; **Team Timing**; **Team Bonus**), **Preferences** (**Status Bar**, **Timing Meter**), **Audio** and **Video** (`UI/LocalOptions.cs`; only from the pause screen) and **Help** (**Check for Updates**, outside co-op; **Send Logs to Host** for a guest; **Ask for Logs** for a host with friends; **Open Logs Folder**). Under the rows, centred across the panel, the help for the highlighted one (a greyed row's reason first, in blue): a setting's help describes each of its values, one value a line (*Off: …*, *On: …*), the same whatever the value; it has room for three lines.
  - Audio and Video are the game's own tabs (labels and values from the game). Volumes and Brightness apply at once with the game's setters and are written to this PC's options file when the screen closes. Display Mode (Exclusive Fullscreen only where the game offers it), Window Scale (windowed) or Screen Resolution, Pixel Perfect (greyed On where the game forces it) and VSync are staged and applied by **Apply Changes** (greyed while nothing changed), through the game's own `ScreenResolutionManager.EnqueueApplyVideoSettings`, as its Video tab does; leaving without applying drops them.
  - Co-op and Battles are the host's: a guest sees the host's values read-only (greyed), with *Set by Alex* on a line above the rows. The host sends them whenever they change (`Msg.HostSettings`, display only); every PC's rules still come with lockstep as before.
  - Maintaining it: `UI/ModOptions.cs` lists the tabs and rows (adding a setting is one row there), `UI/OptionsMenu.cs` is the model (tabs, rows: a choice, a slider or a button, each read through delegates every frame), `UI/SettingLabels.cs` holds names, values and help, `UI/ModOptionsScreen.cs` draws any tab list and navigates it. On the title screen it reads Rewired (every player); during co-op the pause screen hands it this PC's captured input, which goes to the game as neutral input. Left and right change a value (a choice also with Confirm), Q and E switch tabs (with the game's tab sounds: select, then confirm), Back closes. Input is read once per frame from what is held: a direction moves when pressed and, held, repeats with the game's own menu repeat (its UI input module: 0.3 s, then every 0.1 s); Rewired's repeat for the UI directions has no delay, so a tap moved twice. Up and down wrap past the ends, as the game's lists do. Back to the title screen mutes the cursor sound for a few frames (`NativeMenus.QuietSelect`): the title re-selecting its button would add it to Back's own. It hides while one of the mod's popups (the update check's answer) is open; toasts show above it, the player bar hides under it.
- **Pause menu:**
  - An **Online** item, added with the game's own `PauseMenu.AddPauseMenuItem`.
  - It opens the game's standard two-choice popup.
  - During a session the pause menu is driven by synced input, so its choices act as deterministic commands. *End Co-op* stops co-op on every PC on the same frame, and everyone keeps playing solo from an identical state. Its choices may depend only on synced state, so **Restart** (which depends on this PC's download) is offered there only outside a running session.
  - The game's popup buttons are sized for "Yes"/"No"; the mod widens each to its label, up to 200 reference pixels (about 25 characters), and cuts a longer one with an ellipsis.
- **Text:** the mod's strings go through the game's localization (`LocalizationManager.GetText` patched for a private `SosOnline` category).
  - Every player-facing string is listed in [docs/messages.csv](messages.csv): where it shows, its length and its source line. Wording changes are reviewed there first.
  - Toasts (the notices at the top) hold at most 80 characters: one short sentence about what happened, at most what to do. Longer text is cut at a word and logged as a warning. They stay 2.5 s + 0.06 s per character (3.5–12 s).
  - Player names are cleaned where they enter the mod (`UI/PlayerNames.cs`): no control, zero-width or line-break characters, `<` and `>` replaced so a name can't inject text markup, at most 24 characters, and "Player N" when the game's fonts can't draw most of it.
- **Player bar** (`UI/PlayerBar.cs`): a column at the top left, in the frame of the game's co-op notices (no ornament). One row per player: their P icon (the game's `icn-player-square-N`, by the game's player number) and, only when it matters, a status icon: *Joining* or *Waiting* (this PC waited over 0.1 s for their input in the last 1.5 s) with the game's clock, *Paused* with its paused clock, *Re-syncing* or the ping above 150 ms with its warning sign. In play it shows icons only, all the time. On the title screen, the pause screens (the mod's own and the game's), Assign Players and the save screen it stays and adds names and the status words; over the game's other menus (main menu, shops, map), which have a panel there, it hides. Each column is as wide as its widest entry, so rows never move when a status comes or goes.
- **Player notices** (`UI/PlayerNotice.cs`): the look and place of the game's own co-op notice ("[P3] LEFT", right side; measured with `--sosonline-uiprobetext`), stacked above the game's own. *[P2]'s turn* / *[P1] Your turn* for 2.5 s when a battle turn goes to another player; *[P2] Paused* on the other PCs while that player has their own pause screen open; *[P2] Assign Players* (the menu in use) on every PC while a player has the game's menu open for everyone. The game's own join and leave notices stay; during a session they get the player's name in front: *[P3] ROBIN LEFT*. The top toasts are for session events (co-op started or ended, a lost connection, updates).
- **Pause screen** (`UI/LocalPause.cs`, this PC only). Host: **Resume**, **Let Robin In** (one per friend waiting), **Return to Area Start** (while someone waits), **Options**, **Pause for Everyone**, **Players** (each player → **Remove**; **Ask for Logs**), **End Co-op**. Guest: Resume, Options, Pause for Everyone, **Leave Co-op**. **Options** opens the Options screen (the pause screen hides behind it). The game's own Options (from **Pause for Everyone** or a shared pause) is closed during co-op for everyone, the host included: it runs on every PC, so a change there would change every PC's own options (*Open Options from your own pause screen* on the PC of the player who chose it). Battle page (host): Resume, Let Robin In, **Take This Turn**, **Pass Turn to P2**, Players. Where saving isn't allowed while a friend waits: Resume, Let Robin In, **Return to Area Start**, Pause for Everyone. The cursor stays on the same entry by label when the list changes; Confirm or left/right cycle a setting. It plays the game's menu sounds: the cursor, a choice (confirm) and Back; Start opens and closes it silently, as the game's own pause.
- **Status Bar** (Options → Preferences; this PC only): **On** (default) shows the player bar; **Off** hides it in play but not on the title screen or the mod's pause screen; **Advanced** also shows the old one-line status (players, ping, sync, waits) at the top right. The old `AdvancedStatusBar` setting is migrated to Advanced.
- **F8** opens a small debug panel.

## Updates (manual)

Updates are manual since 2026-11-17 (`Update/AutoUpdate.cs`); before, the mod downloaded and installed every newer release at start.

- **At start** the mod only looks up the [latest release](https://github.com/miguelguzmanr/sos-online/releases/latest) (one request to `api.github.com`; not in test runs). If it's newer, `AutoUpdate.Available` is set.
- **Title screen version line** (`UI/VersionLabel.cs`): *sos-online 1.24.0*, plus *(1.24.1 available)*, bottom-left. It's a copy of the game's own version text (`VersionInfo`), moved to the root canvas (the game's line sits in a layout group) and mirrored: as far from the left edge as the game's drawn text is from the right edge, same bottom.
- **Version numbers: 1.&lt;protocol&gt;.&lt;release&gt;** (`tools/version.ps1`, stamped by the build). The middle number is `Protocol.Version`: two PCs with the same one can play together. The last counts releases on that protocol, from the `v1.<protocol>.*` tags: a tagged commit gets its tag's number, any other commit the next one, so a dev build reads as the release it would become (with `-modified` when the tree has changes). A protocol change starts again at `.0`. The tag, the title screen, the zip and the handshake messages show the same number; the commit (`1.24.0+e3d3ca0`) is only in the logs. Releases up to v0.1.119 were 0.1.&lt;commit count&gt;; `AutoUpdate.Display` still shows those as "0.119", and updates compare numerically, so 1.24.0 is newer.
- **A different version:** the host refuses another protocol with *Can't join: you have 1.23.0, Alex has 1.24.0*; a Steam lobby carries the host's version (`sosonline_version`), so a joiner on another protocol sees *You have 1.23.0. The host has 1.24.0.* before connecting. The same protocol but another build is let in, with a toast on the host (*Robin has 1.24.1. You have 1.24.2.*).
- **Check for Updates** (title screen → Online → Options → Help) looks up the release and asks: *Up to date (1.24.0).*, or *Update 1.24.1 is available.* → Install / Back. It downloads the zip and installs the DLL only if its signature matches the release key built into the mod (the running DLL is renamed to `.old`; nothing downloaded is loaded in the running game). On a locally modified build (`…-modified`) it offers the published release even when that isn't newer.
- **Restart to update (1.24.0 -> 1.24.1)** then appears in the Online menu (and **Restart** in the pause menu's Online popup, outside a running session). It quits the game; a hidden PowerShell waits for it to exit and starts it again through Steam (`steam://rungameid/1244090`).
- If someone joins with a different version, the host refuses them and names both versions.
- The old `AutoUpdate` setting in `BepInEx\config\sosonline.coop.cfg` is no longer read.

## Player-facing behaviour, in full

The README has the short version for players; this is the complete one.

**Start from your own game (no title screen).**
1. **Host:** pause → **Online** → **Open**. A Steam lobby stays open while you play. To open it every time the game starts, turn on **Options** → **Co-op** → **Open on Start**. **Invite Friends** opens the Steam overlay.
2. **Friend:** accept the invite, or use **Join Game** in the Steam friends list. From the title screen, **Online** → **Join** works too. Accepting while in your own game asks once, then replaces your game with the host's.
3. With **Rejoin** on **Require Approval** (the default) the host pauses and chooses **Let Robin In**. When the party next enters an area, everyone holds still for a moment and sees a short fade. To let them in at once, the host chooses **Return to Area Start** (the area starts over). Then the friend takes a party member automatically.

**Or start together from the title screen:** Title screen → **Online** → **Host**, friends join, then **Load Game** and pick a save.

**During a session:**
- **Pause** (Start / Esc) opens a pause screen on your PC only; the game keeps running for everyone and the others see "[P2] PAUSED" on the right. It has **Options** (the host's co-op and battle settings, read-only for guests; this PC's preferences, volumes and display; help), **Pause for Everyone** and **Leave Co-op** (the host: **Players** and **End Co-op** for everyone). In battles and cutscenes the game's own pause still stops everyone.
- **Pause for Everyone** opens the game's own pause menu on every PC, as in local co-op: the game stops for everyone and only you move in it. Use it for **Assign Players**, **Return to title** and the like.
- **Choosing who plays whom:** pause → **Pause for Everyone** → **Assign Players**; each player moves their own cursor. A friend who joins a save they played before gets the character they last played in it back, if it's free; the host remembers it per save slot and Steam id, across game starts (`SosOnlineCharacters.json` next to the saves, `Game/CharacterMemory.cs`).
- **Leaving:** pause → **Leave Co-op**. Your character goes back to the party AI and the others keep playing; your own game is yours again (your pad and keyboard drive the leader). When the last friend leaves, the host simply keeps playing; the lobby stays open.
- **Ending:** the host's pause → **End Co-op**. Everyone keeps playing on their own; the lobby closes.
- **Lost connection:** a friend's game tries to reconnect for a minute (*Reconnecting…*) and comes back like a rejoin, so nobody has to go back to the title screen.
- **Camping** works as in local co-op (tested on loopback: intro, camp, Rest and the end of camp on the same frames on both PCs).
- If a friend's game gets out of sync, it fixes itself: small differences (HP, MP, combo points, positions) are corrected in place; otherwise their PC rejoins by replaying the area behind a loading screen (a few seconds, even mid-battle), or, if that can't work, with a short reload for everyone at the next area entry (with Require Approval, once the host lets them in).
- **Check for Updates** (title screen, Online → Options → Help): looks for a newer release now and asks before installing it; on a locally modified build it offers the published release instead, so the PC is back on a build everyone has. Then Restart (through Steam) or Later.
- **Return to Area Start** (host): while a friend waits to join, the host's pause screen offers it (where saving isn't allowed, a page with only Resume, Let Robin In, this and, outside battles, Pause for Everyone). Everyone goes back to how things were on entering the area, and the friend joins right away; progress since then is lost.

Use a gamepad or keyboard; the mouse is not synchronized. Saves made during co-op are written by the host as usual. On guests they go to a separate session folder, so the guests' own saves are never touched and the host keeps the shared progress. Options stay each PC's own.

## Logs

Every start of the game writes its own log, so nothing is lost when you restart.

**Friends: press a button.** While connected to the host's session (also after a crash: rejoin first), choose **Send Logs to Host**. It's in **Options** → **Help**, from the pause screen (Esc, outside battles and cutscenes) or the title screen's **Online** page. Your game zips your last two starts' logs, BepInEx's `LogOutput.log` (which also has the game's own messages) and the session's save files (`saves/`, about 24 KB each: the state a desync report needs; only from the session folder, never your own saves), and sends them to the host only. If the game crashed since, the zip also includes the newest Windows crash dump of the game (`%LOCALAPPDATA%\CrashDumps\SeaOfStars.exe.*.dmp`, a snapshot of the game's memory at the crash). The host gets a toast and the zip in `BepInEx\SosOnline\logs\received`. The host can also choose **Ask for Logs** (pause → **Players**, or the title screen's Online page), which shows friends a reminder; they still decide.

**By hand** (the host's own logs, or without a session), from the same session on **both PCs**:

1. Open the logs folder: press **F8** in game → **Open logs folder**, or **Options** → **Help** → **Open Logs Folder** (title screen → **Online**, or the pause screen). It is `BepInEx\SosOnline\logs` in the game folder.
2. Send the newest `sosonline-<date-time>.log` and `state-<date-time>.log` (the file names carry when the game was started). If you restarted the game since the problem, take the pair from that earlier start; the last 10 starts are kept. Test runs (any `--sosonline-*` flag) write their timestamped logs to `BepInEx\SosOnline\logs\tests` instead (last 40 starts, rotated on their own), so they never push real logs out; their **Send logs** and **Open logs folder** use that folder too. The per-instance `log-<port>.txt` and `state-<port>.log` the test scripts read stay in `BepInEx\SosOnline`.
3. Say roughly what happened and when (the log lines carry the time of day).
4. If the game crashed, also send `BepInEx\LogOutput.log` from the game folder (it has the game's own messages) and the newest `SeaOfStars.exe.*.dmp` from `%LOCALAPPDATA%\CrashDumps\` (Windows' crash dump of the game). Sea of Stars writes no `Player.log`.

What's in them: everything the mod logged (joins, drop-ins, desyncs, pauses, leaves, and `[coop]` lines saying who controls which character with which devices, written when that changes), the game's own errors, the mod build (the commit, e.g. `1.24.0+e3d3ca0`), the game version, Windows version and graphics card, and a session summary every minute (players, ping, input delay, sync checks). The state file has a snapshot of the game state every half second, so the host's and a guest's can be compared frame by frame. The logs contain the Steam names of the players in the session and Steam lobby ids (sometimes a player's Steam id); nothing else personal.

If the friend runs a different build than the host, the host gets a message when they join: use the same zip on both PCs.
