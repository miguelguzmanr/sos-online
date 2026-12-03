# CLAUDE.md

Guidance for Claude Code (and any developer) working in this repository. The README is for players; everything technical lives here and in `docs/`.

**Sea of Stars Online Co-op** is a BepInEx 6 (IL2CPP) plugin for **Sea of Stars: Sunset Edition** (Steam, Windows) that turns the game's local co-op (up to three players) into online co-op between Steam friends, by deterministic lockstep over the game's own input. The game ships Steamworks (`steam_api64.dll`, initialized by the game through Facepunch.Steamworks); the mod calls Steam's flat API directly.

## Start here

1. **Read [STATUS.md](STATUS.md) first.** It holds the current state (branch, latest release, what is installed on the user's PC, what is committed/pushed/published), the open items by priority, and what has and hasn't been verified.
2. Then, as needed:
   - [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): how the mod works, in full (lockstep pieces, timing, drop-in, battle turns, menus, updates, player-facing behaviour, logs). Read the section for what you change.
   - [docs/TESTING.md](docs/TESTING.md): every test script and test flag, background runs, the Steam checklist.
   - [docs/FINDINGS.md](docs/FINDINGS.md): causes and fixes found so far, in detail (numbered sections; other docs cite them as "findings §N"). New findings get the next number.
   - [docs/PLAN.md](docs/PLAN.md): the drop-in / drop-out plan: its stages, progress and risks.
   - [docs/HISTORY.md](docs/HISTORY.md): older STATUS entries and the finished parts of the plan (spike instructions). Read only when you need the background.
   - [docs/messages.csv](docs/messages.csv): every player-facing string, with where it shows, its length and its source line.
3. Before ending a session with meaningful changes, update STATUS.md (state, what changed, open items). Don't add handoff files to the repo; a handoff for a fresh chat goes through the `handoff` skill (see *Long sessions*).

Determinism is the whole game: anything a PC reads that isn't synced input or synced state (clocks, hardware, focus, random, async I/O, UI timing) eventually splits the PCs.

## Long sessions

A Stop hook (`.claude/hooks/context-handoff.js`, set up in `.claude/settings.json`) checks the chat's size at the end of every turn. From about 375K tokens, approaching the 400K limit, it asks Claude to finish the current step, update STATUS.md, call the `handoff` skill (`.claude/skills/handoff`, from mattpocock/skills), and post a short message starting with "Handoff from the previous chat". The handoff document goes to `%TEMP%`, not the repo. It asks again every further 25K tokens until that message is posted. The user can also type `/handoff` at any time.

## Layout

```
SosOnline/          plugin source (net6.0, references the game's BepInEx interop assemblies)
  Game/             game wrappers, save mirroring
  Lockstep/         input capture/override, lockstep engine, state sync
  Net/              session, protocol, transports (Steam, UDP)
  Steam/            steam_api64 flat-API bindings, invites
  UI/               native menus, localization bridge, toasts, debug panel
  Update/           manual updates from signed GitHub releases
SosOnline.Tests/    unit tests (xUnit) of modules that use no game types: dotnet test SosOnline.Tests
tests/              multi-instance test scripts (sweep.sh runs them all), input scripts, save fixtures
tools/install-to-game.ps1   build and install into your own game folder (installs BepInEx first if missing)
tools/make-release-zip.ps1  build the signed zip players install, in dist/ (nothing uploaded)
tools/publish-release.ps1   push main and create the GitHub release (runs make-release-zip.ps1)
tools/new-signing-key.ps1   create the release signing key (once)
```

## How it works

**Deterministic lockstep over the game's own input.** Every peer runs the full game from the same save; each frame every peer sends its controller input to the others and feeds all players' inputs into the game on the same frame, with a fixed 1/60 s time step. A remote player is, to the game, simply local player 2 or 3. Around that: a shared game clock, synced level loads, save mirroring to the guests, host snapshots every 30 frames to catch divergence, client-side timing for timed hits and blocks, drop-in by catch-up replay or reload in place, and the native menus.

The full reference is [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): the lockstep pieces and their code, client-side timing, Team Timing, the timing meter, drop-in / drop-out, battle turns and level ups, native-code safety, the native menus, updates, the player-facing behaviour in full, and logs. Read the section for the area you change.

## Writing player-facing text

Every string a player sees (toasts, errors, status lines, popups and their choices, menu and pause entries, settings and their help, notices, loading screens) should read like Sea of Stars' own UI: as short as it can be, with only what helps the player decide or understand what happened.

**Workflow:**
1. **Look the string up first**, in the code and in `docs/messages.csv`. A string that already exists gets its own row updated (same `id`, `current_text` as the code shows it now, `text` the proposal), never a duplicate row. Rows marked *Removed* in `review_notes` were taken out on purpose; say why before bringing one back.
2. **Match the neighbours:** read the rows of the same `kind` and `where`. Where the user's edits (their `review_notes`) differ from these notes, the edits win.
3. **Measure** with placeholders filled at their longest: player names are up to 24 characters (12 on Assign Players tags). A `{names}` list must read for one name and for several ("Robin, Sam wants to join" doesn't), and a fallback like "the host" must read too.
4. **Write the CSV rows before the code**, with `review_notes` saying what changed and the date, and list them for review. The file is UTF-8 with a byte order mark.

| Kind | Limit |
|---|---|
| Toast, or an error shown as one | 80 characters filled (`Toast.MaxChars`); aim for 30–50 |
| Popup choice | about 25 characters (`NativeMenus.MaxChoiceWidth`) |
| Menu and pause entries, settings | 1–3 words, like the game's own entries |
| Status line under the Online list | one line |

**Wording:**
- **Players' words, not ours:** "co-op", not "session"; "join", not "drop in"; "out of sync", not "desync"; "rejoin", not "re-sync". No lockstep, catch-up, peer, slot, mirror, snapshot, frame or protocol.
- **Only what changes the decision.** Keep consequences that matter ("Any progress since your last save will be lost."), and drop trailing explanations.
- **Buttons lean on the question:** "End co-op for everyone?" → **End** / **Back**.
- **Name players** ("Robin joined"), use "you" for the reader and "they" for a player, and use game terms as the game writes them (*Title screen*, *party*, *area*, *[P2]*).
- **A little warmth when things go right** ("You're in!", "Welcome back!"), and none in errors: say what happened and what to do.
- **Contractions as in speech:** "can't", never "cannot". No noun-verb contractions: "Robin is joining", not "Robin's joining".

**Punctuation and capitals:**
- **Toasts, errors and status lines:**
  - one sentence has no final period ("Join a friend first");
  - two or more sentences get periods ("Co-op ended. You may continue playing.");
  - "!" stays;
  - anything in progress ends with `…` ("Joining…").
- **Popup text and pause hints** are ordinary sentences with periods.
- **Entries, choices, titles and notices** have no final punctuation, except "?" on a confirming title ("Remove P2 Robin?").
- **No em dashes** in UI text; use a colon or a second short sentence.
- **Title Case** for menu and pause entries, popup choices, page titles and setting names (**Let Robin In**, **Return to Area Start**). **Sentence case** for sentences and for option rows that mirror the game's (*Master volume*). "Co-op" is capitalized only at the start of a sentence or in a Title Case label.

## Build and install

**Game folder.** Every tool, test script and the build find Sea of Stars through `tools/game-dir.ps1`: `-GameDir`, else the `SOS_GAME_DIR` environment variable, else `game-dir.txt` in the repository root, else Steam's library folders. The folder it finds is written to `game-dir.txt`, which is gitignored: never put a PC's own path in a committed file. Test scripts get it as `$GAME` from `tests/game-dir.sh` (the `.cmd` scripts call the resolver directly).

Requirements: Sea of Stars on Steam (Windows) and the .NET 6+ SDK.

```powershell
powershell -ExecutionPolicy Bypass -File tools\install-to-game.ps1
```

- The first run installs BepInEx 6 IL2CPP (it asks first). Start the game once so BepInEx can generate its interop assemblies, quit, then run the script again to build and install the plugin.
- To pack a zip without releasing it (needs PowerShell 7):

```powershell
pwsh -File tools\make-release-zip.ps1
```

  It writes `dist\SosOnline-<version>.zip`, signed when the release key exists.

## Releasing

Needs PowerShell 7, the GitHub CLI (`gh`, logged in), and the release signing key.

1. Once: `pwsh -File tools\new-signing-key.ps1` creates the key in `%APPDATA%\SosOnline\release-signing-key.txt` and prints the public key, which goes in `SosOnline\Update\AutoUpdate.cs`. **Back up the private key and never commit it.** Without it, players need one manual install of a build signed with a new key.
2. For each release, commit everything on `main`, then run:

```powershell
pwsh -File tools\publish-release.ps1
```

   It pushes `main`, fetches the tags, builds and signs `dist\SosOnline-1.<protocol>.<release>+<commit>.zip`, and creates release `v1.<protocol>.<release>` (`tools/version.ps1`: the protocol from `Protocol.cs`, the release number one past the last tag on that protocol). Nothing to choose per release; bumping `Protocol.Version` starts a new `1.<protocol>.0`. Players see *(Update available)* at their next game start and install it from the Online menu.

## Testing

`tests/` runs several game instances on one PC over loopback UDP, hidden on their own desktop, with scripted input, screenshots and per-frame state logs. Scripts, flags, the sweep and the Steam checklist: [docs/TESTING.md](docs/TESTING.md). `bash tests/sweep.sh` (about an hour) is the check before a release.

Close the game first; builds deploy into the game folder, and a build during a test replaces the mod under it. `steam_appid.txt` must be in the game folder. Tests run in the background, on a hidden desktop; `VISIBLE=1` to watch them.

- Battle bugs need `--sosonline-lag`/`--sosonline-jitter`: loopback hides real-time dependence.
- **Save slot numbers count from 0.** `--sosonline-start=SLOT[a]` and `--sosonline-play=SLOT` take the file number, not the number the game shows: the game's "Slot 1" is `0` (`SOS_SaveSlot0.sos`; with `a`, `Autosave_SOS_SaveSlot0.sos`), "Slot 2" is `1`, and so on. A slot with no file fails with `Save slot N (auto=…) not found` and the test starts nothing. When the user names a slot, subtract one, and check the file exists in `%USERPROFILE%\AppData\LocalLow\Sabotage Studio\Sea of Stars` first.
- Tests run from the user's newest save (`--sosonline-start=0a`, `--sosonline-play=0`), so what they reach changes when the user plays. STATUS.md notes where that save currently is (area, encounter frame, nearest campfire).
- Run hygiene: display preferences come back by themselves ([docs/TESTING.md](docs/TESTING.md)); delete `SosOnlineTest-*` and `SosOnlineSession-<port>` in `%USERPROFILE%\AppData\LocalLow\Sabotage Studio\Sea of Stars` afterwards, never `SosOnlineSession` or `SosOnlineBackup`.
- Choose local pause entries by label (`--sosonline-pausechoose=1760:Leave_Co-op,1800:Leave`), not by cursor moves: the entry list changes.
- Message wording: `docs/messages.csv` lists every player-facing string; the user reviews it there. See *Writing player-facing text*.

## Investigation techniques that worked

- Interop assemblies (`BepInEx\interop\*.dll`) can be reflected from PowerShell (copy them to a scratch folder, `Assembly.LoadFrom` with an `AssemblyResolve` handler) to list types, methods and properties. No method bodies: behaviour has to be found by logging.
- `--sosonline-callprobe=TypeA,TypeB` logs the first call per frame of every method on those types; diffing two PCs' call sequences finds the first divergent call.
- `--sosonline-uiprobe=F` logs every visible screen's images and texts (sprites, fonts, colours): how the Assign Players colours and the game's save screen layout were found.
- `NativeCode.IsFolded`: never patch a method that shares native code with others; prefer postfixes on methods already patched.
- Il2CppInterop rejects `null` for object parameters of native calls (`Il2CppObjectBaseToPtrNotNull`).
