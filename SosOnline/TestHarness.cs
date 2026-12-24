using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx;
using SosOnline.Game;
using SosOnline.Lockstep;
using SosOnline.Net;
using UnityEngine;

namespace SosOnline;

/// <summary>
/// Development harness driven by command-line flags, so two game instances on one PC can test a session end to end:
///   --sosonline-udp=PORT          use loopback UDP instead of Steam (peer id = port)
///   --sosonline-host              host automatically
///   --sosonline-join=PORT         join a UDP host automatically
///   --sosonline-start=SLOT[a]     host: start from save SLOT (suffix 'a' = autosave) once guests are in and title is up.
///                                 SLOT is the file number, counted from 0: the game's "Slot 1" is 0
///                                 (SOS_SaveSlot0.sos, Autosave_SOS_SaveSlot0.sos). The same holds for --sosonline-play.
///   --sosonline-guests=N          guests to wait for before starting (default 1, 0 = solo lockstep)
///   --sosonline-delay=N           fixed input delay in frames
///   --sosonline-script=FILE       scripted local input: "frame [sys] action holdFrames [axis]" per line
///   --sosonline-shots=F1,F2,...   screenshot at those lockstep frames
///   --sosonline-endsession=F      host: "End session" (local pause screen) at lockstep frame F
///   --sosonline-quitruns=N        with --sosonline-quit: once lockstep has stopped, quit only after N runs have ended
///   --sosonline-quit=F            quit at lockstep frame F (if lockstep stops before F: the remaining frames later, at
///                                 least one second, counted in Unity frames)
///   --sosonline-reload=F          spike A: autosave at F, reload it in place at F+120 (every PC)
///   --sosonline-ff[=nocam]        spike C: uncapped frame rate, audio muted (and cameras off)
///   --sosonline-background        run behind the user's work: muted, this PC's keyboard, mouse and pads ignored
///                                 (BackgroundRun; tests/launch.sh passes it unless VISIBLE=1)
///   --sosonline-seed=N            fixed session seed (host)
///   --sosonline-stateevery=N      state snapshot interval in frames (default 30)
///   --sosonline-hpdiverge=F[,F2]  at lockstep frame F (the first time this PC reaches it; a replay passes it again
///                                 without effect), lower the first party member's HP by 1 on this PC only, and mark
///                                 this PC's state as diverged (the "test" snapshot component), which can't be corrected
///   --sosonline-hpdivergeagain    with --sosonline-hpdiverge: fire every time the frame is reached (a cause that
///                                 reproduces on this PC, e.g. in a replay)
///   --sosonline-nolockfix         leave spell lock rolls to each PC (reproduces the Bosslug split of 2026-11-16)
///   --sosonline-nosummonfix       leave summon slot picks to each PC (reproduces the Acid Bugs' swapped slots)
///   --sosonline-pausestate=F[,F2]  log the game's pause state (paused, pause disablers) at those frames
///   --sosonline-titleoptions      open the game's Options from the title screen and log for 10 s (crash check);
///                                 =tree logs its layout, =press presses through it (tabs, up, down, Back)
///   --sosonline-soundprobe        log every Wwise event the game posts
///   --sosonline-logcursor         log every cursor move: the game's selected widget, the pause screen, the Options screen
///   --sosonline-keymap            log the keyboard keys of the UI actions
///   --sosonline-savescreen        title screen: Online > Host > Load Game (the game's save screen),
///                                 Back, Load Game, the first slot: co-op starts from it (screenshots ui-saves-*);
///                                 =game: the title's own Load Game and its load, to compare with
///   --sosonline-titleflow         title choices shown again with Online open, then Online > Host > Start > a save (menu checks)
///   --sosonline-updatecheck       title screen: Online page, Check for updates; quits after 90 s
///   --sosonline-fakeavailable=V   act as if the release lookup found V (the version line says "(Update available)")
///   --sosonline-versionshot       title screen: screenshot ui-version with the co-op version line, then quit
///   --sosonline-sendlogs=F        guest: Send Logs to Host once lockstep reaches frame F
///   --sosonline-guardtest         log where the test-run save guard sends a few paths (writes nothing)
///   --sosonline-nodlc             act as a PC without any DLC (in and out of sessions)
///   --sosonline-botblock=N        the bot blocks N frames after this PC sees the block window open
///   --sosonline-timingmeter       shows the timing meter whatever the setting says (its [timingmeter] lines are always logged)
///   --sosonline-fakedevice=KIND   this PC reports KIND as its device on Assign Players (keyboard, xbox, playstation, ps5, switch, joycon, …)
///   --sosonline-botall            the bot presses for every party member's hits and blocks, not only its player's (Team Timing tests)
///   --sosonline-teamtiming=MODE   the host's Team Timing: original, hitsonly or none
///   --sosonline-teamtimingat=F:MODE  the host changes Team Timing to MODE on frame F, as from its pause screen
///   --sosonline-oncatchup=N:ACTION,…  host: N frames after a joiner starts replaying its catch-up, ACTION
///                                 (teamtiming:MODE, teambonus:0|1, turncmd:1|2, end:1), as from its pause screen
///   --sosonline-onreload=N:ACTION,…   host: the same, N frames after a joiner is picked for a reload in place
///   --sosonline-joinmode=M        the host's Join Mode: ask, auto or catchup (test runs default to catchup)
///   --sosonline-pauseopen=F,...   open this PC's own pause screen on frame F and log its entries
///   --sosonline-totitle=F         the game's open pause menu chooses Return to title on frame F (every instance)
///   --sosonline-startagain        host: once co-op ended on the title screen with guests still in, start it again
///   --sosonline-optionschange=F:Label:DIR,…  left (-1), right (1) or Confirm (0) on that row of the Options screen ("_" for a space)
///   --sosonline-optionsnav=F      a script of held keys for the Options screen from frame F (repeat, wrapping, tab switch)
///   --sosonline-optionsshots=F    with the Options screen open, each tab from frame F (20 frames apart): rows logged, ui-options-<tab> shot, then Back
///   --sosonline-titlebarshot      title screen: the Online page; once another player is in the session, the player
///                                 bar's state in the log and screenshots (ui-titlebar, then Load Game: ui-titlebar-saves
///                                 on the host), then leave and quit. Never opens a save.
///   --sosonline-onlineshot        title screen: Online page (ui-online-page), Host (ui-online-hosting), Options
///                                 (ui-online-options), Back, Load Game (ui-online-saves), Back, stop hosting, quit. Use with --sosonline-udp=PORT.
///   --sosonline-popupanswer=L,... answer the mod's popups that offer one of these labels ("_" for a space)
///   --sosonline-npcprobe          log every frame the active NPCs and each NPC's first inactive ancestor change
///   --sosonline-summonprobe[=N]   log each summon's slot list, reservations and assignments; N > 0 draws N extra
///                                 random values before each (to show whether the pick reads the shared generator)
///   --sosonline-npcmove=TEXT      every frame, NPCs whose name contains TEXT: exact position, animator state, visibility; also the camera and the party leader (TEXT@A-B: frames A to B only)
///   --sosonline-place=F:I:X:Y:Z,…  on frame F, party member I (0 = the leader) stands at that position (every instance)
///   --sosonline-breakpos=F:I:HOW[:N],…  on frame F (every instance), party member I's position, velocity or sprite becomes
///                                 NaN (HOW: move, velocity or sprite), N frames in a row: the repair (BrokenPositions)
///   --sosonline-hitch=F:MS,…      this PC stands still for MS milliseconds on frame F (a slow frame on one PC only)
///   --sosonline-menuprobe=A-B     every frame from A to B: pause, and each open menu's animator (update mode, progress)
///   --sosonline-mergeat=F         host: a joiner that caught up joins on frame F, or as soon as it can after it (the same frame in every run)
///   --sosonline-partyprobe=A-B    every frame from A to B, each party member: object, exact position, active, look direction, state; Unity frame and delta time
///   --sosonline-partydrawn        the party probe also logs how each member is drawn (reading that can hide findings §39)
///   --sosonline-playidle=F:I:NAME  on frame F, party member I plays its idle animation whose name contains NAME (give it to one PC)
///   --sosonline-nosnapfacing      a character taken over faces the way the leader is drawn, as before findings §39
///   --sosonline-nopartyhold       party swaps end on each PC's own frame, as before findings §32 (to reproduce the split)
///   --sosonline-slowcleanup=N     a level up's unload and the game's memory clean-ups take longer on this PC (N more clean-ups before each)
///   --sosonline-nocleanup         the game waits for a level up's unload and its memory clean-ups, as before findings §38 (to reproduce the split)
///   --sosonline-noresync          guest: report differences but never ask to re-sync (to see later ones, e.g. spawns)
///   --sosonline-hpnudge=F         at lockstep frame F, lower the first party member's HP by 1 on this PC only, without
///                                 the mark: the guest's state check corrects it in place
///   --sosonline-noclock           each PC keeps its own game clock (no session clock, finding 8)
///   --sosonline-play=SLOT[a]      guest: first play save SLOT on its own (offline), then join (--sosonline-join);
///                                 host: play save SLOT with the lobby open (no --sosonline-start), friends join it there
///   --sosonline-rememberchar=ID   host: pretend each guest last played character ID ("last": the last party member)
///   --sosonline-keepcharacters    host (UDP): keep the characters remembered in the previous run's sandbox, as after a
///                                 restart of the game
///   --sosonline-swapat=F          host: at frame F, check every guest's character as if it had just begun playing, with
///                                 the last party member as the one it played before (a swap while a joiner catches up)
///   --sosonline-joinafter=S       with --sosonline-play: join S seconds after its own game is playable (default 10)
///   --sosonline-netdrop=F:S       this PC sends and receives nothing for S seconds from frame F, once (UDP; a lost connection)
///   --sosonline-door=F,…          every PC: load the current area again on frame F (a synced door, for drop-ins)
///   --sosonline-loadatjoin        every PC in the session: start a level load the frame before the first join frame
///   --sosonline-catchupfps=N      joiner: the catch-up replay runs at most N frames per second (default uncapped)
///   --sosonline-nocatchup         host: joiners always drop in by a reload in place (Stage 2), never by catching up
///   --sosonline-tracecalls=C[.M],...  log calls to those game classes (or methods) with the lockstep frame
///   --sosonline-fixedlog=F1,F2    log the physics steps run in each lockstep frame from F1 to F2
///   --sosonline-dashprobe         log the battle-entry dash anticipation timers each frame (finding 8)
/// Every state snapshot is also appended to BepInEx/SosOnline/state-&lt;id&gt;.log for offline comparison.
/// </summary>
/// <summary>Per-instance copy of this plugin's log lines (several test instances share BepInEx's log file).</summary>
internal sealed class InstanceLog : BepInEx.Logging.ILogListener
{
    private readonly StreamWriter _w;
    public InstanceLog(string path) { _w = new StreamWriter(path, false) { AutoFlush = true }; }
    public BepInEx.Logging.LogLevel LogLevelFilter => BepInEx.Logging.LogLevel.All;
    public void LogEvent(object sender, BepInEx.Logging.LogEventArgs e)
    {
        if (e.Source?.SourceName == "Sea of Stars Online Co-op") lock (_w) _w.WriteLine($"[{e.Level}] {e.Data}");
    }
    public void Dispose() => _w.Dispose();
}

internal static class TestHarness
{
    private static readonly Dictionary<string, string> Args = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<(int frame, bool sys, int action, int hold, float axis)> Script = new();
    private static readonly HashSet<int> Shots = new();
    private static int _quitFrame = -1;
    private static int _guests = 1;
    private static string _startSlot;
    private static double _titleSince = -1;
    private static bool _autoDone;
    private static StreamWriter _stateLog;
    private static string _scriptPath;

    public static string OutDir => Path.Combine(Paths.BepInExRootPath, "SosOnline");
    public static string InstanceId => Args.TryGetValue("udp", out var p) ? p : "steam";

    public static void Init()
    {
        foreach (var a in Environment.GetCommandLineArgs())
        {
            if (!a.StartsWith("--sosonline-", StringComparison.OrdinalIgnoreCase)) continue;
            var body = a.Substring("--sosonline-".Length);
            int eq = body.IndexOf('=');
            Args[eq < 0 ? body : body[..eq]] = eq < 0 ? "" : body[(eq + 1)..];
        }
        if (Args.Count == 0) return;
        Plugin.Log.LogInfo("[test] args: " + string.Join(" ", Args.Select(kv => $"{kv.Key}={kv.Value}")));

        if (Args.TryGetValue("udp", out var port))
        {
            Session.Instance.UseUdp(ushort.Parse(port));
            // Test instances never touch the real saves, nor each other's.
            // --sosonline-keepcharacters: the characters remembered in the previous run's sandbox carry over (a restart).
            var chars = Path.Combine(SaveMirror.SaveDir, $"SosOnlineTest-{port}", CharacterMemory.FileName);
            byte[] kept = Args.ContainsKey("keepcharacters") && File.Exists(chars) ? File.ReadAllBytes(chars) : null;
            SaveMirror.UseSandbox($"SosOnlineTest-{port}");
            if (kept != null) { File.WriteAllBytes(chars, kept); Plugin.Log.LogInfo("[test] kept the remembered characters"); }
            SaveMirror.MirrorFolder = $"SosOnlineSession-{port}";
            SpikeB.CopyIntoSandbox();
        }
        else
        {
            // Every test run plays from a copy: a title-screen test that started a game from "Slot 1" overwrote the
            // player's real autosave twice (2026-11-16).
            SaveMirror.UseSandbox("SosOnlineTest-steam");
            SaveMirror.MirrorFolder = "SosOnlineSession-steam";
        }
        if (Args.ContainsKey("guardtest"))
        {
            // Only asks the guard: nothing is written.
            foreach (var name in new[] { "SOS_SaveSlot0", $@"{SaveMirror.SandboxFolder}\SOS_SaveSlot0", $@"{SaveMirror.MirrorFolder}\SOS_SaveSlot0", @"SosOnlineSession\SOS_SaveSlot0", @"..\SOS_SaveSlot0" })
                Plugin.Log.LogInfo($"[test] guard: {name} -> {SaveBackup.GuardTestWrite(name)}");
        }
        if (Args.TryGetValue("fakeupdate", out var fu)) SosOnline.Update.AutoUpdate.FakeDownloaded(Version.Parse(fu));
        if (Args.TryGetValue("fakeavailable", out var fa)) SosOnline.Update.AutoUpdate.FakeAvailable(Version.Parse(fa));
        if (Args.TryGetValue("delay", out var d)) Session.Instance.ConfiguredDelay = int.Parse(d);
        if (Args.TryGetValue("guests", out var g)) _guests = int.Parse(g);
        if (Args.TryGetValue("start", out var s)) _startSlot = s;
        if (Args.TryGetValue("quit", out var q)) _quitFrame = int.Parse(q);
        if (Args.TryGetValue("shots", out var shots))
            foreach (var f in shots.Split(',', StringSplitOptions.RemoveEmptyEntries)) Shots.Add(int.Parse(f));
        Args.TryGetValue("script", out _scriptPath);
        if (Args.ContainsKey("nocomp")) TimingCompensation.Enabled = false;
        if (Args.ContainsKey("noclock")) GameClock.Enabled = false;
        if (Args.ContainsKey("nocatchup")) Session.Instance.CatchUpEnabled = false;
        if (Args.TryGetValue("botoffset", out var bo)) CombatBot.ImpactOffset = int.Parse(bo);
        if (Args.TryGetValue("botphase", out var bp)) CombatBot.Phase = int.Parse(bp);
        if (Args.TryGetValue("botlevelup", out var blu)) CombatBot.LevelUpMoves = int.Parse(blu);
        if (Args.TryGetValue("botblock", out var bb)) CombatBot.BlockOffset = int.Parse(bb);
        if (Args.ContainsKey("botall")) CombatBot.AnyActor = true;
        if (Args.ContainsKey("castprobe") || Args.ContainsKey("callprobe")) Lockstep.CombatTrace.CastProbe = true;
        if (Args.TryGetValue("readprobe", out var rp)) { var r = rp.Split(','); Lockstep.InputOverride.ReadProbeFrom = int.Parse(r[0]); Lockstep.InputOverride.ReadProbeTo = int.Parse(r[1]); }
        if (Args.TryGetValue("botswitch", out var bsw)) CombatBot.SwitchEvery = int.Parse(bsw);
        if (Args.ContainsKey("botvary")) CombatBot.VaryMoves = true;
        if (Args.ContainsKey("botboost")) CombatBot.BoostFirst = true;
        if (Args.TryGetValue("botmoon", out var bm)) CombatBot.MoonMode = bm;
        if (Args.TryGetValue("lag", out var lag)) Net.UdpTransport.LagMs = int.Parse(lag);
        if (Args.TryGetValue("jitter", out var jit)) Net.UdpTransport.JitterMs = int.Parse(jit);
        if (Args.TryGetValue("spikes", out var spk)) Net.UdpTransport.SpikePercent = int.Parse(spk);
        if (Args.TryGetValue("stateevery", out var se)) StateSync.Interval = Math.Max(1, int.Parse(se));

        Directory.CreateDirectory(OutDir);
        SpikeB.Init();
        FastForward.Init();
        BackgroundRun.Init();
        BepInEx.Logging.Logger.Listeners.Add(new InstanceLog(Path.Combine(OutDir, $"log-{InstanceId}.txt")));
        _stateLog = new StreamWriter(Path.Combine(OutDir, $"state-{InstanceId}.log"), false) { AutoFlush = true };
    }

    private static int _uiStep;
    private static double _uiAt;

    /// <summary>--sosonline-uitest: screenshots of the title screen, the Online popup and the friends popup.</summary>
    private static void UiTest()
    {
        if (!GameBridge.AtTitleScreen) return;
        double now = Time.realtimeSinceStartupAsDouble;
        if (_uiStep == 0) { _uiStep = 1; _uiAt = now + 5; return; }
        if (now < _uiAt) return;
        var title = GameBridge.FindTitleScreen();
        switch (_uiStep)
        {
            case 1: ShowTitleChoices(title); _uiAt = now + 2; break;
            case 2: Shot("ui-title"); _uiAt = now + 1; break;
            case 3: UI.NativeMenus.OpenTitleMenu(); _uiAt = now + 2; break;
            case 4: Shot("ui-online"); _uiAt = now + 1; break;
            case 5: UI.NativeMenus.ClickEntry("Host"); _uiAt = now + 5; break;
            case 6: Shot("ui-hosting"); _uiAt = now + 1; break;
            case 7: UI.NativeMenus.ClickEntry("Load Game"); _uiAt = now + 2; break;
            case 8: Shot("ui-saves"); Plugin.Log.LogInfo("[test] saves: " + string.Join(" | ", GameBridge.ListSaveSlots().Select(s => s.label))); _uiAt = now + 1; break;
            case 9: Plugin.Log.LogInfo($"[test] lobby={Session.Instance.LobbyId} phase={Session.Instance.Phase}"); Session.Instance.Leave(); _uiAt = now + 2; break;
            case 10: Shot("ui-left"); _uiAt = now + 1; break;
            case 11: UI.NativeMenus.OpenPauseMenuForTest(); _uiAt = now + 2; break;
            case 12: Shot("ui-popup"); _uiAt = now + 1; break;
            case 13: Plugin.Log.LogInfo("[test] ui test done"); Application.Quit(); break;
        }
        _uiStep++;
    }

    /// <summary>--sosonline-titleoptions: open the game's Options from the title screen, log each second, quit.</summary>
    private static void TitleOptionsTest()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (_toStep == 0) { if (!GameBridge.AtTitleScreen) return; _toStep = 1; _toAt = now + 5; Plugin.Log.LogInfo("[test] title screen: options test starts in 5 s"); return; }
        if (now < _toAt) return;
        var title = GameBridge.FindTitleScreen();
        if (_toStep == 1) { ShowTitleChoices(title); Plugin.Log.LogInfo("[test] title choices shown"); _toAt = now + 2; }
        else if (_toStep == 2) { Plugin.Log.LogInfo("[test] opening Options"); title?.OnOptions(); Plugin.Log.LogInfo("[test] OnOptions returned"); _toAt = now + 1; }
        else if (_toStep < 13)
        {
            Plugin.Log.LogInfo($"[test] options open, {_toStep - 2} s");
            var opts = Manager<UIManager>.instance?.GetView(Il2CppInterop.Runtime.Il2CppType.Of<OptionsScreen>())?.TryCast<OptionsScreen>();
            if (_toStep == 5) Shot("ui-options");
            // The screen's layout (--sosonline-titleoptions=tree): every node with its components, then each tab.
            if (Args.TryGetValue("titleoptions", out var mode) && mode == "tree" && opts != null)
            {
                if (_toStep == 6)
                {
                    DumpTree(opts.transform, 0);
                    try
                    {
                        var tc = opts.tabController;
                        Plugin.Log.LogInfo($"[tree] tab colors on={UITabController.ON_COLOR} off={UITabController.OFF_COLOR}");
                        var b = opts.crashReportsBtn;
                        Plugin.Log.LogInfo($"[tree] row colors sel={UIOptionButtonBase.enabledSelectedColor} desel={UIOptionButtonBase.enabledDeselectedColor} dissel={UIOptionButtonBase.disabledSelectedColor} disdesel={UIOptionButtonBase.disabledDeselectedColor}");
                        var m = opts.masterVolumeBtn;
                        Plugin.Log.LogInfo($"[tree] pins on={UIIntSlider.PIN_ON_COLOR} off={UIIntSlider.PIN_OFF_COLOR} level={m.level} count={m.levelPins.Count}");
                        var ui = Manager<UIManager>.instance;
                        Plugin.Log.LogInfo($"[tree] greyed={ui.greyedOptionColor} back loc={ui.coachmarkBack?.ToString()}");
                        var im = Manager<global::InputManager>.instance;
                        Plugin.Log.LogInfo($"[tree] prompt tags: prev={im.GetTextButtonImageTag(null, "UI_PrevPage", im.FirstPlayer)} next={im.GetTextButtonImageTag(null, "UI_NextPage", im.FirstPlayer)} back={im.GetTextButtonImageTag(null, "UI_Back", im.FirstPlayer)}");
                        Plugin.Log.LogInfo($"[tree] tabs wrap={tc.wrapAround}");
                        void Toggle(string n, UIMultiValueToggle t)
                        {
                            try
                            {
                                var labels = new List<string>(); if (t.labels != null) foreach (var s in t.labels) labels.Add(s);
                                var ids = new List<string>(); if (t.labelsLocIds != null) foreach (var s in t.labelsLocIds) ids.Add(s?.ToString());
                                Plugin.Log.LogInfo($"[tree] toggle {n}: idx={t.selectedIdx} mode={t.mode} labels=[{string.Join("|", labels)}] ids=[{string.Join("|", ids)}] enabled={t.IsEnabled}");
                            }
                            catch (Exception e) { Plugin.Log.LogWarning($"[tree] toggle {n}: {e.Message}"); }
                        }
                        Toggle("display", opts.displayModeBtn);
                        Toggle("windowed", opts.windowedResolutionBtn);
                        Toggle("fullscreen", opts.fullscreenResolutionBtn);
                        Toggle("exclusive", opts.exclusiveResolutionBtn);
                        Toggle("pixel", opts.pixelPerfectBtn);
                        Toggle("pixelforced", opts.pixelPerfectForcedBtn);
                        Toggle("vsync", opts.vsyncBtn);
                        var srm = Manager<ScreenResolutionManager>.instance;
                        var vs = opts.tempVideoSettings;
                        Plugin.Log.LogInfo($"[tree] temp video: mode={vs.displayMode} w={vs.windowedIdx} f={vs.fullscreenIdx} e={vs.exclusiveIdx} pp={vs.pixelPerfect} vsync={vs.vsync} manager={srm?.videoSettings.ToString()} exclusive={srm?.ExclusiveFullscreenIsAvailable} forced={srm?.IsPixelPerfectForced(ref vs)} apply={opts.applyChangesBtn?.IsEnabled} applyActive={opts.applyChangesBtn?.gameObject.activeSelf}");
                    }
                    catch (Exception e) { Plugin.Log.LogWarning($"[tree] colors: {e}"); }
                }
                if (_toStep >= 7 && _toStep <= 10) { try { opts.tabController.ShowTab(_toStep - 6, true); } catch (Exception e) { Plugin.Log.LogWarning($"[test] tab: {e.Message}"); } }
                if (_toStep >= 8 && _toStep <= 11) Shot($"ui-options-tab{_toStep - 7}");
            }
            // The game's own answers to presses (--sosonline-titleoptions=press, with --sosonline-soundprobe): tab
            // switches, Up from the first row, Back. Each press goes through the input override, as a pad's would.
            if (TryArg("titleoptions", out var pressMode) && pressMode == "press" && opts != null)
            {
                string Sel() { try { return UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject?.name ?? "-"; } catch { return "?"; } }
                Plugin.Log.LogInfo($"[test] f{Time.frameCount} game options: tab={opts.tabController.GetShownTab()} selected={Sel()}");
                switch (_toStep)
                {
                    case 4: TestPress("UI_NextPage", false); break;
                    case 5: TestPress("UI_NextPage", false); break;
                    case 6: TestPress("UI_PrevPage", false); break;
                    case 7: TestPress("UI_PrevPage", false); break;
                    case 8: TestPress("UIMoveVertical", false); break;
                    case 9: TestPress("UIMoveVertical", true); break;
                    case 10: TestPress("UIMoveVertical", true); break;
                    case 11: TestPress("UI_Back", false); break;
                }
                Plugin.Log.LogInfo($"[test] f{Time.frameCount} pressing at step {_toStep}");
            }
            _toAt = now + 1;
        }
        else { Plugin.Log.LogInfo("[test] options test done"); Application.Quit(); }
        _toStep++;
    }
    private static string _pressAction;
    private static bool _pressNeg;
    private static int _pressFrame;

    /// <summary>Test harness: presses a UI action for a few frames through the input override (outside co-op).</summary>
    private static void TestPress(string action, bool negative) { _pressAction = action; _pressNeg = negative; _pressFrame = 0; }

    private static void TickTestPress()
    {
        if (_pressAction == null || !ActionTable.TryBuild()) return;
        int a = ActionTable.IndexOf(_pressAction);
        if (a < 0 || _pressFrame > 4) { InputOverride.Active = false; _pressAction = null; return; }
        var s = new InputSnapshot();
        if (_pressFrame < 4)
        {
            var bits = _pressNeg ? ActionBits.NegButton : ActionBits.Button;
            if (_pressFrame == 0) bits |= _pressNeg ? ActionBits.NegButtonDown | ActionBits.NegRepeating : ActionBits.ButtonDown | ActionBits.Repeating;
            s.Bits[a] = bits;
            s.Axis[a] = s.AxisRaw[a] = InputSnapshot.Quantize(_pressNeg ? -1 : 1);
        }
        else if (!_pressNeg) s.Bits[a] = ActionBits.ButtonUp;
        foreach (var p in Rewired.ReInput.players.AllPlayers.ToList()) InputOverride.MapPlayer(p.id, 0);
        var ch = new InputSnapshot[InputOverride.ChannelCount];
        ch[0] = s;
        InputOverride.SetFrame(ch, true);
        InputOverride.Active = true;
        Plugin.Log.LogInfo($"[test] f{Time.frameCount} press {_pressAction}{(_pressNeg ? "-" : "+")} frame {_pressFrame}");
        _pressFrame++;
    }

    /// <summary>Logs a UI subtree: name, active, rect, components, text.</summary>
    private static void DumpTree(Transform t, int depth)
    {
        if (depth > 14) return;
        try
        {
            var rt = t.TryCast<RectTransform>();
            var comps = t.GetComponents<Component>();
            var names = new List<string>();
            foreach (var c in comps) { var n = c.GetIl2CppType().Name; if (n != "RectTransform" && n != "Transform") names.Add(n); }
            var txt = t.GetComponent<TMPro.TextMeshProUGUI>();
            var img = t.GetComponent<UnityEngine.UI.Image>();
            string look = img == null ? "" : $" img={img.sprite?.name} {img.type} {img.color} ppum={img.pixelsPerUnitMultiplier}";
            if (txt != null) look += $" font={txt.font?.name} mat={txt.fontSharedMaterial?.name} color={txt.color} align={txt.alignment} style={txt.fontStyle} spacing={txt.characterSpacing}";
            string anchors = rt == null ? "" : $" anch={rt.anchorMin}-{rt.anchorMax} pivot={rt.pivot} offs={rt.offsetMin}/{rt.offsetMax}";
            Plugin.Log.LogInfo($"[tree] {new string(' ', depth * 2)}{t.name}{(t.gameObject.activeSelf ? "" : " (off)")} {(rt == null ? "" : $"pos={rt.anchoredPosition} size={rt.rect.width:F0}x{rt.rect.height:F0}")}{anchors} [{string.Join(",", names)}]{(txt == null ? "" : $" '{Snip(txt.text)}' size={txt.fontSize}")}{look}");
        }
        catch (Exception e) { Plugin.Log.LogInfo($"[tree] {new string(' ', depth * 2)}? {e.Message}"); }
        for (int i = 0; i < t.childCount; i++) DumpTree(t.GetChild(i), depth + 1);
    }

    /// <summary>--sosonline-updatecheck: Online page → Check for updates (answers via --sosonline-popupanswer), quit after 90 s.</summary>
    private static void UpdateCheckTest()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (_ucStep == 0) { if (!GameBridge.AtTitleScreen) return; _ucStep = 1; _ucAt = now + 5; return; }
        if (now < _ucAt) return;
        if (_ucStep == 1) { ShowTitleChoices(GameBridge.FindTitleScreen()); _ucAt = now + 2; }
        else if (_ucStep == 2) { UI.NativeMenus.OpenTitleMenu(); _ucAt = now + 2; }
        else if (_ucStep == 3) { UI.NativeMenus.OpenOptionsForTest(); _ucAt = now + 1; _ucStep = 30; return; }
        else if (_ucStep == 30)
        {
            UI.ModOptionsScreen.ShowTabForTest("Help");
            Plugin.Log.LogInfo($"[test] choosing Check for Updates: {UI.ModOptionsScreen.DescribeForTest()}");
            UI.ModOptionsScreen.PressForTest(UI.SettingLabels.CheckForUpdates);
            _ucAt = now + 15; _ucStep = 4; return;
        }
        // With --sosonline-popupanswer the popup is answered by now: the Online page must have its cursor back.
        else if (_ucStep == 4) { Plugin.Log.LogInfo($"[test] after the update popup: {UI.NativeMenus.TitleMenuState()}"); Shot("ui-after-update-popup"); UI.NativeMenus.TestPressBack(); _ucAt = now + 1; }
        // B on the page (no popup): the cursor goes to Back, the page stays open.
        else if (_ucStep == 5) { Plugin.Log.LogInfo($"[test] after B on the page: {UI.NativeMenus.TitleMenuState()}"); Shot("ui-after-page-back"); _ucAt = now + (TryArg("noquit", out _) ? 600 : 1); }
        else { Plugin.Log.LogInfo("[test] update check test done"); Application.Quit(); }
        _ucStep++;
    }
    /// <summary>
    /// --sosonline-titleflow: Online > Host > Start > first save (the menu must go at once), then back to the title
    /// (only the game's own entries), then Online again. Logs the title list at each step; screenshots ui-*.
    /// </summary>
    private static void TitleFlowTest()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (now < _tfAt) return;
        string State() => UI.NativeMenus.TitleMenuState();
        switch (_tfStep)
        {
            case 0: if (!GameBridge.AtTitleScreen) return; _tfAt = now + 5; break;
            case 1: ShowTitleChoices(GameBridge.FindTitleScreen()); _tfAt = now + 2; break;
            case 2: Plugin.Log.LogInfo($"[test] title: {State()}"); UI.NativeMenus.OpenTitleMenu(); _tfAt = now + 2; break;
            // What the game does when it shows the title again (back from a game): only its own entries must remain.
            case 3: Plugin.Log.LogInfo($"[test] online: {State()}"); ShowTitleChoices(GameBridge.FindTitleScreen()); _tfAt = now + 2; break;
            case 4: Plugin.Log.LogInfo($"[test] title choices shown again with Online open: {State()}"); Shot("ui-title-back"); _tfAt = now + 1; break;
            case 5: UI.NativeMenus.OpenTitleMenu(); _tfAt = now + 2; break;
            case 6: Plugin.Log.LogInfo($"[test] online again: {State()}"); UI.NativeMenus.ClickEntry("Host"); _tfAt = now + 6; break;
            case 7: Plugin.Log.LogInfo($"[test] hosting: {State()}"); UI.NativeMenus.ClickEntry("Load Game"); _tfAt = now + 2; break;
            case 8: Plugin.Log.LogInfo($"[test] saves: {State()}"); UI.OnlineSaveScreen.ChooseSlotForTest(0); Plugin.Log.LogInfo($"[test] save chosen, same frame: {State()}"); _tfAt = now + 0.3; break;
            case 9: Plugin.Log.LogInfo($"[test] save chosen, 0.3 s: {State()}"); Shot("ui-start-chosen"); _tfAt = now + 8; break;
            // The co-op version line belongs to the title screen only.
            case 10: Plugin.Log.LogInfo($"[test] 8 s after the start: at title {GameBridge.AtTitleScreen}, version line shown {UI.VersionLabel.Shown}"); Shot("ui-ingame-8s"); _tfAt = now + 12; break;
            case 11: Plugin.Log.LogInfo($"[test] 20 s after the start: at title {GameBridge.AtTitleScreen}, version line shown {UI.VersionLabel.Shown}"); Shot("ui-ingame-20s"); _tfAt = now + 1; break;
            default: Plugin.Log.LogInfo("[test] title flow test done"); Session.Instance.Leave(); Application.Quit(); _tfStep = 99; return;
        }
        _tfStep++;
    }
    private static int _tfStep;
    private static double _tfAt;
    private static int _ssStep;
    private static double _ssAt;

    /// <summary>Whether the title screen is drawn: its root's alpha (HideScreen sets 0) and its choices.</summary>
    private static string TitleLook()
    {
        try
        {
            var t = GameBridge.FindTitleScreen();
            if (t == null) return "[no title]";
            var g = t.GetComponent<CanvasGroup>();
            return $"[title alpha {(g == null ? "-" : g.alpha.ToString("0.##"))}, choices {(t.choices != null && t.choices.activeInHierarchy)}]";
        }
        catch (Exception e) { return "[title: " + e.Message + "]"; }
    }

    /// <summary>
    /// --sosonline-savescreen: Online > Host > Load Game: the game's save screen for co-op (ui-saves-online), Back
    /// (ui-saves-back: the Online page, cursor on Load Game), Load Game again, a click on the first slot
    /// (ui-saves-clicked), its load (the co-op start), in game (ui-saves-ingame), quit. --sosonline-savescreen=game: the
    /// title's own Load Game and its load of the first slot instead, without co-op, to compare with.
    /// Use with --sosonline-udp=PORT and no guests.
    /// </summary>
    private static void SaveScreenTest()
    {
        if (Args.TryGetValue("savescreen", out var ssMode) && ssMode == "game") { GameSaveScreenTest(); return; }
        double now = Time.realtimeSinceStartupAsDouble;
        if (now < _ssAt) return;
        // A screenshot is written at the end of its frame: each shot gets a step of its own, before the next click.
        string State() => $"{UI.NativeMenus.TitleMenuState()} saves open {UI.OnlineSaveScreen.IsOpen} phase {Session.Instance.Phase}";
        switch (_ssStep)
        {
            case 0: if (!GameBridge.AtTitleScreen) return; _ssAt = now + 5; break;
            case 1: ShowTitleChoices(GameBridge.FindTitleScreen()); _ssAt = now + 2; break;
            case 2: UI.NativeMenus.OpenTitleMenu(); _ssAt = now + 2; break;
            case 3: UI.NativeMenus.ClickEntry("Host"); _ssAt = now + 5; break;
            case 4: Plugin.Log.LogInfo($"[test] hosting: {State()}"); UI.NativeMenus.ClickEntry("Load Game"); _ssAt = now + 4; break;
            case 5: Plugin.Log.LogInfo($"[test] load game: {State()}"); Shot("ui-saves-online"); _ssAt = now + 1; break;
            case 6: UI.OnlineSaveScreen.Close(); _ssAt = now + 3; break;
            case 7: Plugin.Log.LogInfo($"[test] back: {State()} {TitleLook()}"); Shot("ui-saves-back"); _ssAt = now + 1; break;
            case 8: UI.NativeMenus.ClickEntry("Load Game"); _ssAt = now + 4; break;
            case 9: Plugin.Log.LogInfo($"[test] load game again: {State()}"); UI.OnlineSaveScreen.ClickSlotForTest(0); _ssAt = now + 2; break;
            case 10: Plugin.Log.LogInfo($"[test] slot clicked: {State()}"); Shot("ui-saves-clicked"); _ssAt = now + 1; break;
            case 11:
                if (UI.OnlineSaveScreen.IsOpen && !UI.OnlineSaveScreen.ChooseAutosaveForTest()) UI.OnlineSaveScreen.ChooseSlotForTest(0);
                Plugin.Log.LogInfo($"[test] slot chosen: {State()}"); _ssAt = now + 0.5; break;
            case 12: Plugin.Log.LogInfo($"[test] 0.5 s after: {State()}"); Shot("ui-saves-starting"); _ssAt = now + 15; break;
            case 13: Plugin.Log.LogInfo($"[test] 15 s after: at title {GameBridge.AtTitleScreen} {State()}"); Shot("ui-saves-ingame"); _ssAt = now + 1; break;
            default: Plugin.Log.LogInfo("[test] save screen test done"); Session.Instance.Leave(); Application.Quit(); _ssStep = 99; return;
        }
        _ssStep++;
    }

    /// <summary>--sosonline-savescreen=game: the game's own Load Game from the title and its load of the first slot.</summary>
    private static void GameSaveScreenTest()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (now < _ssAt) return;
        SaveSelectionScreen Open() => Manager<UIManager>.instance?.GetView(Il2CppInterop.Runtime.Il2CppType.Of<SaveSelectionScreen>())?.TryCast<SaveSelectionScreen>();
        switch (_ssStep)
        {
            case 0: if (!GameBridge.AtTitleScreen) return; _ssAt = now + 5; break;
            case 1: ShowTitleChoices(GameBridge.FindTitleScreen()); _ssAt = now + 2; break;
            case 2: GameBridge.FindTitleScreen()?.OnLoadGame(); _ssAt = now + 4; break;
            case 3:
                var s = Open();
                Plugin.Log.LogInfo($"[test] game load game: screen {(s != null)} f{Time.frameCount} t{now:F3}");
                try { s?.LoadSaveFile(s.saveSlotsUI[0]); } catch (Exception e) { Plugin.Log.LogWarning($"[test] game slot choice: {e.Message}"); }
                _ssAt = now + 15; break;
            case 4: Plugin.Log.LogInfo($"[test] 15 s after: at title {GameBridge.AtTitleScreen}"); Shot("ui-saves-game"); _ssAt = now + 1; break;
            default: Plugin.Log.LogInfo("[test] save screen test done"); Application.Quit(); _ssStep = 99; return;
        }
        _ssStep++;
    }
    private static int _pnStep;
    private static double _pnAt;

    /// <summary>
    /// --sosonline-popupnav: on the title screen's Online page, opens "Restart the game now?" (Restart | Back), moves
    /// the cursor right, then left, as the pad would, and logs the buttons' and cursor's layout and screenshots
    /// (ui-popupnav-N) after each step; then Back and quit.
    /// </summary>
    private static void PopupNavTest()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (_pnStep == 0) { if (!GameBridge.AtTitleScreen) return; _pnStep = 1; _pnAt = now + 5; return; }
        if (now < _pnAt) return;
        switch (_pnStep)
        {
            case 1: ShowTitleChoices(GameBridge.FindTitleScreen()); _pnAt = now + 2; break;
            case 2: UI.NativeMenus.OpenTitleMenu(); _pnAt = now + 2; break;
            case 3: UI.NativeMenus.Popup("Restart the game now?", "Restart", "Back", i => Plugin.Log.LogInfo($"[test] popupnav answered {i}")); _pnAt = now + 2; break;
            case 4: UI.NativeMenus.LogPopupLayout("opened"); Shot("ui-popupnav-1"); _pnAt = now + 1; break;
            case 5: UI.NativeMenus.TestMovePopup(UnityEngine.EventSystems.MoveDirection.Right); _pnAt = now + 1; break;
            case 6: UI.NativeMenus.LogPopupLayout("after right"); Shot("ui-popupnav-2"); _pnAt = now + 1; break;
            case 7: UI.NativeMenus.TestMovePopup(UnityEngine.EventSystems.MoveDirection.Left); _pnAt = now + 1; break;
            case 8: UI.NativeMenus.LogPopupLayout("after left"); Shot("ui-popupnav-3"); _pnAt = now + 1; break;
            case 9: UI.NativeMenus.TestPressBack(); _pnAt = now + 2; break;
            default: Plugin.Log.LogInfo("[test] popupnav done"); Application.Quit(); break;
        }
        _pnStep++;
    }

    private static int _ucStep;
    private static int _vsStep;
    private static double _vsAt;

    /// <summary>
    /// The title choices as after a real "Press Enter": the game's prompt hidden and the press recorded. Calling
    /// ShowChoices alone left "Press Enter" drawn over the menu in screenshots.
    /// </summary>
    private static void ShowTitleChoices(TitleScreen title)
    {
        if (title == null) return;
        title.startPressed = true;
        var prompt = title.pressStartButton;
        if (prompt != null) prompt.gameObject.SetActive(false);
        title.ShowChoices();
    }

    /// <summary>--sosonline-versionshot: the title choices, a screenshot (ui-version), quit. Never opens a save.</summary>
    private static void VersionShotTest()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (_vsStep == 0) { if (!GameBridge.AtTitleScreen) return; _vsStep = 1; _vsAt = now + 5; return; }
        if (now < _vsAt) return;
        if (_vsStep == 1) { ShowTitleChoices(GameBridge.FindTitleScreen()); _vsAt = now + 2; }
        else if (_vsStep == 2) { Plugin.Log.LogInfo($"[test] version line: {UI.VersionLabel.Text}"); Shot("ui-version"); _vsAt = now + 1; }
        else { Plugin.Log.LogInfo("[test] version shot done"); Application.Quit(); }
        _vsStep++;
    }

    private static int _tbStep;
    private static double _tbAt;

    /// <summary>
    /// --sosonline-titlebarshot: the title's Online page; once another player is in the session, the player bar's state
    /// and a screenshot (ui-titlebar), then Load Game (ui-titlebar-saves, host only), then leave and quit.
    /// </summary>
    private static void TitleBarShotTest()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (_tbStep == 0) { if (!GameBridge.AtTitleScreen) return; _tbStep = 1; _tbAt = now + 5; return; }
        if (now < _tbAt) return;
        bool host = Session.Instance.IsHost;
        string Bar() => $"[test] player bar: {UI.PlayerBar.Describe()}";
        switch (_tbStep)
        {
            case 1: ShowTitleChoices(GameBridge.FindTitleScreen()); _tbAt = now + 2; break;
            case 2: UI.NativeMenus.OpenTitleMenu(); _tbAt = now + 1; break;
            case 3: if (Session.Instance.Peers.Count() == 0) { if (now > 240) Application.Quit(); return; } _tbAt = now + 6; break;
            case 4: Plugin.Log.LogInfo(Bar()); Shot("ui-titlebar"); _tbAt = now + 1; break;
            case 5: if (host) UI.NativeMenus.ClickEntry("Load Game"); _tbAt = now + 2; break;
            case 6: if (host) { Plugin.Log.LogInfo(Bar()); Shot("ui-titlebar-saves"); } _tbAt = now + (host ? 8 : 1); break;
            case 7: Plugin.Log.LogInfo("[test] title bar shot done"); Session.Instance.Leave(); _tbAt = now + 2; break;
            default: Application.Quit(); _tbStep = 99; return;
        }
        _tbStep++;
    }

    /// <summary>--sosonline-onlineshot: the title's Online page (not hosting), a screenshot (ui-online-page), quit.</summary>
    private static void OnlineShotTest()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (_vsStep == 0) { if (!GameBridge.AtTitleScreen) return; _vsStep = 1; _vsAt = now + 5; return; }
        if (now < _vsAt) return;
        // A screenshot is written at the end of the frame, so a click comes one step after its shot.
        string State() => $"{UI.NativeMenus.TitleMenuState()}, status shown {UI.NativeMenus.StatusShown}";
        switch (_vsStep)
        {
            case 1: ShowTitleChoices(GameBridge.FindTitleScreen()); _vsAt = now + 2; break;
            case 2: UI.NativeMenus.OpenTitleMenu(); _vsAt = now + 2; break;
            case 3: Shot("ui-online-page"); _vsAt = now + 1; break;
            case 4: UI.NativeMenus.ClickEntry("Host"); _vsAt = now + 4; break;
            case 5: Plugin.Log.LogInfo($"[test] hosting: {State()}"); Shot("ui-online-hosting"); _vsAt = now + 1; break;
            // Options: every tab the title screen has, and the help for Rejoin.
            case 6: UI.NativeMenus.ClickEntry("Options"); _vsAt = now + 2; break;
            case 7: Plugin.Log.LogInfo($"[test] options: {UI.ModOptionsScreen.DescribeForTest()}"); Shot("ui-online-options"); _vsAt = now + 1; break;
            case 8: UI.ModOptionsScreen.SelectForTest(UI.SettingLabels.Rejoin); _vsAt = now + 1; break;
            case 9: Shot("ui-online-options-help"); UI.ModOptionsScreen.ShowTabForTest("Battles"); _vsAt = now + 1; break;
            case 10: Plugin.Log.LogInfo($"[test] options: {UI.ModOptionsScreen.DescribeForTest()}"); Shot("ui-online-options-battles"); _vsAt = now + 1; break;
            case 11: UI.ModOptionsScreen.ShowTabForTest("Preferences"); _vsAt = now + 1; break;
            case 12: Plugin.Log.LogInfo($"[test] options: {UI.ModOptionsScreen.DescribeForTest()}"); Shot("ui-online-options-preferences"); _vsAt = now + 1; break;
            case 13: UI.ModOptionsScreen.ShowTabForTest("Help"); _vsAt = now + 1; break;
            case 14: Plugin.Log.LogInfo($"[test] options: {UI.ModOptionsScreen.DescribeForTest()}"); Shot("ui-online-options-helptab"); _vsAt = now + 1; break;
            case 15: UI.ModOptionsScreen.BackForTest(); _vsAt = now + 2; break;
            case 16: Plugin.Log.LogInfo($"[test] options closed: {State()}"); _vsAt = now + 1; break;
            case 17: Plugin.Log.LogInfo($"[test] back: {State()}"); UI.NativeMenus.ClickEntry("Load Game"); _vsAt = now + 2; break;
            case 18: Plugin.Log.LogInfo($"[test] saves: {State()}"); Shot("ui-online-saves"); _vsAt = now + 1; break;
            case 19: UI.OnlineSaveScreen.Close(); _vsAt = now + 2; break;
            case 20: Plugin.Log.LogInfo($"[test] back: {State()}"); UI.NativeMenus.ShowLongPageForTest(6); _vsAt = now + 2; break;
            case 21: Plugin.Log.LogInfo($"[test] long page: {State()}"); Shot("ui-online-long"); _vsAt = now + 1; break;
            case 22: UI.NativeMenus.ClickEntry("Back"); _vsAt = now + 1; break;
            case 23: Plugin.Log.LogInfo($"[test] back: {State()}"); Session.Instance.Leave(); _vsAt = now + 2; break;
            default: Plugin.Log.LogInfo("[test] online page shot done"); Application.Quit(); break;
        }
        _vsStep++;
    }
    private static void OptionsShot(int frame, int step)
    {
        if (!UI.ModOptionsScreen.IsOpen) return;
        var tabs = UI.ModOptionsScreen.TabNamesForTest();
        if (step >= tabs.Count) { Plugin.Log.LogInfo($"[test] f{frame} options: back"); UI.ModOptionsScreen.BackForTest(); return; }
        UI.ModOptionsScreen.ShowTabForTest(tabs[step]);
        Plugin.Log.LogInfo($"[test] f{frame} options: {UI.ModOptionsScreen.DescribeForTest()}");
        _optionsShot = $"ui-options-{tabs[step].ToLowerInvariant().Replace(' ', '-')}";
    }

    /// <summary>The Options shot to take on the next frame (the tab is drawn in its own frame first).</summary>
    internal static string _optionsShot;

    private static bool _logsSent;
    private static double _ucAt;
    private static int _toStep;
    private static double _toAt;

    internal static void ShotForTest(string name) => Shot(name);

    private static void Shot(string name) => ScreenCapture.CaptureScreenshot(Path.Combine(OutDir, $"{name}-{InstanceId}.png"));

    /// <summary>Called from the plugin's Update.</summary>
    private static bool _xrefDone, _connectedOnce;

    private static bool _sawLockstep, _wasGuest;
    private static int _quitAtUnityFrame = -1;
    private static bool _netDropped;
    private static IntPtr _turnActor;
    private static int _turnSince;
    private static bool _turnSkipped;
    private static int _runsEnded;
    private static bool _runEndCounted;

    /// <summary>
    /// --sosonline-quit counts lockstep frames, which stop when the session ends (End session, Leave, a drop-out):
    /// count the frames that were left in Unity frames instead, so the test still ends.
    /// </summary>
    private static void QuitAfterLockstep()
    {
        if (_quitFrame < 0) return;
        var engine = Session.Instance.Engine;
        if (engine.Running)
        {
            if (!_sawLockstep) _sawLockstep = true;
            _quitAtUnityFrame = -1;
            _runEndCounted = false;
            return;
        }
        // Never in a session (a joiner that found no host): give up after a few minutes. A joiner the host welcomed
        // and then let go before it played (co-op ended while it was joining) quits as after a session.
        if (!_sawLockstep)
        {
            if (Session.Instance.Role == Net.Role.Guest && Session.Instance.Phase is Phase.Lobby or Phase.AwaitingReady) _wasGuest = true;
            else if (_wasGuest) { Plugin.Log.LogInfo("[test] out of the host's session before playing; quitting"); Application.Quit(); _quitFrame = -1; return; }
            if (Time.realtimeSinceStartup > 300) { Plugin.Log.LogWarning("[test] no session after 300 s; quitting"); Application.Quit(); _quitFrame = -1; }
            return;
        }
        if (!_runEndCounted) { _runEndCounted = true; _runsEnded++; }
        // --sosonline-quitruns=N: a host that goes back to solo keeps going until N runs have ended.
        if (Args.TryGetValue("quitruns", out var qr) && _runsEnded < int.Parse(qr)) return;
        if (_quitAtUnityFrame < 0)
        {
            int left = Math.Max(60, _quitFrame - engine.Frame);
            _quitAtUnityFrame = Time.frameCount + left;
            Plugin.Log.LogInfo($"[test] lockstep stopped at frame {engine.Frame}; quitting in {left} frames");
            return;
        }
        if (Time.frameCount < _quitAtUnityFrame) return;
        Plugin.Log.LogInfo("[test] quitting after the session ended");
        _stateLog?.Flush();
        SpikeB.Close();
        FastForward.Close();
        Application.Quit();
        _quitFrame = -1;
    }

    private static string _cursorSeen;
    private static bool _keymapDone;

    /// <summary>
    /// --sosonline-logcursor: every cursor move of the menus, for tests driven by real key presses: the game's selected
    /// widget (title screen and its menus), the pause screen's entry and the Options screen's tab and row (with value).
    /// </summary>
    private static void LogCursor()
    {
        string sel = "-";
        try
        {
            var go = UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;
            if (go != null)
            {
                var label = go.GetComponentInChildren<TMPro.TextMeshProUGUI>();
                sel = go.name + (label != null && !string.IsNullOrEmpty(label.text) ? $" '{Snip(label.text)}'" : "");
            }
        }
        catch { sel = "?"; }
        string now = $"ui={sel} pause={UI.LocalPause.CursorForTest ?? "-"} options={UI.ModOptionsScreen.CursorForTest ?? "-"}";
        if (now == _cursorSeen) return;
        _cursorSeen = now;
        Plugin.Log.LogInfo($"[cursor] u{Time.frameCount} t{Time.realtimeSinceStartupAsDouble:F2} {now}");
    }

    /// <summary>--sosonline-keymap: the keyboard keys of the UI actions (first player), once Rewired is ready.</summary>
    private static void LogKeymap()
    {
        if (_keymapDone || !Rewired.ReInput.isReady || Time.frameCount < 300) return;
        _keymapDone = true;
        try
        {
            foreach (var p in Rewired.ReInput.players.Players.ToList())
            {
                var maps = new Il2CppSystem.Collections.Generic.List<Rewired.ControllerMap>();
                p.controllers.maps.GetAllMaps(Rewired.ControllerType.Keyboard, maps);
                foreach (var map in maps)
                    foreach (var e in map.AllMaps.ToList())
                    {
                        var action = Rewired.ReInput.mapping.GetAction(e.actionId)?.name ?? e.actionId.ToString();
                        if (!action.StartsWith("UI")) continue;
                        Plugin.Log.LogInfo($"[keymap] player {p.id} map {map.categoryId}/{map.layoutId} {action} {e.axisContribution} = {e.keyCode} ({e.elementIdentifierName})");
                    }
                break;
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[keymap] {e.Message}"); }
    }

    public static void Update()
    {
        BackgroundRun.Update();
        if (Args.ContainsKey("logcursor")) LogCursor();
        if (Args.ContainsKey("keymap")) LogKeymap();
        QuitAfterLockstep();
        if (!_xrefDone && Args.ContainsKey("xref") && Time.frameCount > 60) { _xrefDone = true; XrefProbe.Run(); Application.Quit(); }
        if (Args.ContainsKey("uitest")) UiTest();
        if (Args.ContainsKey("titleoptions")) { TickTestPress(); TitleOptionsTest(); }
        UI.NativeMenus.TestAnswerTick();
        if (Args.ContainsKey("updatecheck")) UpdateCheckTest();
        if (Args.ContainsKey("popupnav")) PopupNavTest();
        if (Args.ContainsKey("versionshot")) VersionShotTest();
        if (Args.ContainsKey("onlineshot")) OnlineShotTest();
        if (Args.ContainsKey("titlebarshot")) TitleBarShotTest();
        if (!_logsSent && Args.TryGetValue("sendlogs", out var sl) && Session.Instance.Phase == Phase.Running
            && Session.Instance.Engine.AppliedFrame >= int.Parse(sl))
        {
            _logsSent = true;
            Plugin.Log.LogInfo($"[test] f{Session.Instance.Engine.AppliedFrame} sending logs to the host");
            Session.Instance.SendLogsToHost();
        }
        if (Args.ContainsKey("titleflow")) TitleFlowTest();
        if (Args.ContainsKey("savescreen")) SaveScreenTest();
        StartAgain();
        if (Args.Count == 0 || _autoDone) return;
        var session = Session.Instance;

        // A host with --sosonline-play plays its own game, with the lobby open (Stage 1: friends join it there).
        if (Args.ContainsKey("host") && Args.ContainsKey("play") && !_hostPlaying) _hostPlaying = OwnGameDone();
        if (Args.ContainsKey("host") && !session.InSession && !_connectedOnce) { _connectedOnce = true; session.Host(); }
        if (Args.TryGetValue("join", out var hostPort) && !session.InSession && !_connectedOnce && OwnGameDone()) { _connectedOnce = true; session.JoinUdp(ushort.Parse(hostPort)); }

        if (_startSlot != null && session.IsHost && session.Phase == Phase.Lobby)
        {
            if (GameBridge.AtTitleScreen)
            {
                if (_titleSince < 0) _titleSince = Time.realtimeSinceStartupAsDouble;
                bool guestsIn = session.Peers.Count() >= _guests;
                if (guestsIn && Time.realtimeSinceStartupAsDouble - _titleSince > 4)
                {
                    bool auto = _startSlot.EndsWith("a");
                    int slot = int.Parse(_startSlot.TrimEnd('a'));
                    Plugin.Log.LogInfo($"[test] auto-start from slot {slot} auto={auto}");
                    session.StartFromSave(slot, auto);
                    _autoDone = true;
                }
            }
            else _titleSince = -1;
        }
    }

    private static double _ownGameSince = -1, _ownGamePlayableSince = -1;
    private static bool _hostPlaying;

    /// <summary>
    /// --sosonline-play: the guest plays its own game before joining (drop-in from gameplay rather than from the
    /// title screen). True once it has played for --sosonline-joinafter seconds (always true without the flag).
    /// </summary>
    private static bool OwnGameDone()
    {
        if (!Args.TryGetValue("play", out var slotArg)) return true;
        double now = Time.realtimeSinceStartupAsDouble;
        if (_ownGameSince < 0)
        {
            if (!GameBridge.AtTitleScreen) { _titleSince = -1; return false; }
            if (_titleSince < 0) _titleSince = now;
            if (now - _titleSince < 4) return false;
            _ownGameSince = now;
            bool auto = slotArg.EndsWith("a");
            int slot = int.Parse(slotArg.TrimEnd('a'));
            Plugin.Log.LogInfo($"[test] playing own game from slot {slot} auto={auto} before joining");
            GameBridge.EnterGameFromSlot(slot, auto);
            return false;
        }
        bool playable = GameBridge.Booted && !GameBridge.AtTitleScreen && GameBridge.Party?.Leader != null;
        if (!playable) { _ownGamePlayableSince = -1; return false; }
        if (_ownGamePlayableSince < 0) { _ownGamePlayableSince = now; Plugin.Log.LogInfo($"[test] own game playable, level {GameBridge.CurrentLevelId}"); }
        double after = Args.TryGetValue("joinafter", out var ja) ? double.Parse(ja, CultureInfo.InvariantCulture) : 10;
        if (now - _ownGamePlayableSince < after) return false;
        Plugin.Log.LogInfo($"[test] joining from own game (leader at {GameBridge.Party?.Leader?.transform.position})");
        return true;
    }

    public static bool TraceEnabled => Args.ContainsKey("trace");
    /// <summary>Started with any --sosonline-* flag (a test run): no release lookup at start.</summary>
    public static bool HasArgs => Args.Count > 0;

    public static bool TryArg(string key, out string value) => Args.TryGetValue(key, out value);

    /// <summary>Test input filter (scripts, bots), chained after the session's own filter.</summary>
    public static Func<int, int, InputSnapshot, InputSnapshot> Filter;

    public static void Attach(LockstepEngine engine)
    {
        if (SpikeB.Replaying)
        {
            // Spike B: every input comes from the recording, nothing from scripts or bots.
            Filter = SpikeB.Filter;
            return;
        }
        bool bot = Args.TryGetValue("bot", out var botMode);
        CombatBot.PerfectPresses = bot && botMode != "menu";
        if (_scriptPath == null && !bot) return;
        if (_scriptPath != null) LoadScript();
        Filter = (frame, channel, snap) =>
        {
            if (_scriptPath != null) snap = ApplyScript(frame, channel, snap);
            if (bot && channel != InputOverride.SystemChannel) snap = CombatBot.Apply(frame, snap);
            return snap;
        };
    }

    private static void LoadScript()
    {
        Script.Clear();
        if (!File.Exists(_scriptPath)) { Plugin.Log.LogError($"[test] script not found: {_scriptPath}"); return; }
        foreach (var raw in File.ReadAllLines(_scriptPath))
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            var t = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            int frame = int.Parse(t[0]);
            bool sys = t.Count > 1 && t[1] == "sys";
            if (sys) t.RemoveAt(1);
            int action = ActionTable.IndexOf(t[1]);
            if (action < 0) { Plugin.Log.LogError($"[test] unknown action '{t[1]}'. Known: {string.Join(", ", ActionTable.Names)}"); continue; }
            int hold = t.Count > 2 ? int.Parse(t[2]) : 1;
            float axis = t.Count > 3 ? float.Parse(t[3], CultureInfo.InvariantCulture) : 0f;
            Script.Add((frame, sys, action, hold, axis));
        }
        Plugin.Log.LogInfo($"[test] loaded {Script.Count} scripted inputs");
    }

    private static InputSnapshot ApplyScript(int frame, int channel, InputSnapshot snap)
    {
        bool sysChannel = channel == InputOverride.SystemChannel;
        foreach (var e in Script)
        {
            if (e.sys != sysChannel) continue;
            int rel = frame - e.frame;
            if (rel < 0 || rel > e.hold) continue;
            if (rel < e.hold)
            {
                if (e.axis < 0)
                {
                    snap.Bits[e.action] |= ActionBits.NegButton | (rel == 0 ? ActionBits.NegButtonDown : 0);
                }
                else
                {
                    snap.Bits[e.action] |= ActionBits.Button | (rel == 0 ? ActionBits.ButtonDown : 0) | ActionBits.Repeating;
                }
                float v = e.axis == 0 ? 1f : e.axis;
                snap.Axis[e.action] = InputSnapshot.Quantize(v);
                snap.AxisRaw[e.action] = InputSnapshot.Quantize(v);
            }
            else if (e.axis >= 0)
            {
                snap.Bits[e.action] |= ActionBits.ButtonUp | (e.hold < 15 ? ActionBits.ShortPress : 0);
            }
        }
        return snap;
    }

    /// <summary>Starts the closest triggerable encounter. Runs on the same frame on every peer.</summary>
    internal static void StartNearestEncounter()
    {
        var leader = GameBridge.Party?.Leader;
        if (leader == null) { Plugin.Log.LogWarning("[test] no party leader"); return; }
        var lp = leader.transform.position;
        var encounters = UnityEngine.Object.FindObjectsOfType<Encounter>()
            .Where(e => e != null)
            .OrderBy(e => (e.transform.position - lp).sqrMagnitude).ThenBy(e => e.gameObject.name)
            .ToList();
        Plugin.Log.LogInfo($"[test] encounters: {string.Join(", ", encounters.Select(e => $"{e.gameObject.name}@{(e.transform.position - lp).magnitude:F1}m trig={e.CanTrigger()}"))}");
        var target = encounters.FirstOrDefault(e => e.CanTrigger()) ?? encounters.FirstOrDefault();
        if (target == null) return;
        Plugin.Log.LogInfo($"[test] initiating encounter {target.gameObject.name}");
        target.InitiateEncounter(leader);
    }

    /// <summary>
    /// --sosonline-hpdiverge fired on this PC since its lockstep run started: the snapshot's "test" component says so,
    /// a difference no correction removes (HP alone is corrected in place since 2026-11-16).
    /// </summary>
    public static bool Diverged;
    private static readonly HashSet<int> _diverged = new();

    private static bool AtList(string flag, int frame)
    {
        if (!Args.TryGetValue(flag, out var v)) return false;
        foreach (var part in v.Split(',')) if (int.TryParse(part, out int f) && f == frame) return true;
        return false;
    }

    /// <summary>Deliberate divergence for testing the state check: this PC only.</summary>
    private static void DivergeHp(int frame, string flag)
    {
        var ids = GameBridge.Party?.CurrentParty;
        if (ids == null || ids.Count == 0) { Plugin.Log.LogWarning($"[test] {flag}: no party"); return; }
        var data = GameBridge.Stats?.GetCharacterData(ids[0]);
        if (data == null) { Plugin.Log.LogWarning($"[test] {flag}: no character data"); return; }
        int hp = data.currentHP;
        data.SetCurrentHP(hp - 1);
        Plugin.Log.LogInfo($"[test] {flag} at {frame}: {ids[0].characterId} HP {hp} -> {data.currentHP}");
    }

    public static void OnSnapshot(StateSnapshot s)
    {
        _stateLog?.WriteLine($"{s.Hash():X8} {s}");
    }

    // --sosonline-npcprobe: every frame, the active NPCs and every NPC's activation chain (its first inactive
    // ancestor), logged when they change, with Unity's own frame count. Why a replaying joiner sees an NPC early.
    private static string _npcs, _npcChain;
    private static void NpcProbe(int frame)
    {
        try
        {
            string now = Lockstep.StateSnapshot.CaptureNpcs();
            var chain = new System.Collections.Generic.List<string>();
            foreach (var n in Resources.FindObjectsOfTypeAll<NPCController>())
            {
                if (n == null || !n.gameObject.scene.IsValid()) continue;
                string off = "";
                for (var t = n.transform; t != null; t = t.parent) if (!t.gameObject.activeSelf) { off = t.name; break; }
                chain.Add($"{n.gameObject.name}:{(n.enabled ? "on" : "off")}{(off.Length > 0 ? "/inactive@" + off : "")}");
            }
            chain.Sort(StringComparer.Ordinal);
            string c = string.Join(" ", chain);
            if (now != _npcs || c != _npcChain)
                Plugin.Log.LogInfo($"[npcprobe] f{frame} (unity frame {UnityEngine.Time.frameCount - Lockstep.GameClock.FrameBase}) active [{now}] all [{c}]");
            _npcs = now;
            _npcChain = c;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[npcprobe] {e.Message}"); }
    }

    /// <summary>Logs the sprites and fonts of every visible game screen (to style the mod's own UI like the game's).</summary>
    private static void ProbeUi(int frame)
    {
        foreach (var view in UnityEngine.Object.FindObjectsOfType<View>())
        {
            if (view == null || !view.gameObject.activeInHierarchy) continue;
            Plugin.Log.LogInfo($"[uiprobe] f{frame} view {view.GetIl2CppType().Name}");
            foreach (var img in view.GetComponentsInChildren<UnityEngine.UI.Image>(false))
            {
                var sp = img.sprite;
                var rt = img.rectTransform.rect;
                Plugin.Log.LogInfo($"[uiprobe]   img {NodePath(img.transform, view.transform)} sprite={sp?.name} tex={sp?.texture?.name} border={sp?.border} type={img.type} color={img.color} size={rt.width:F0}x{rt.height:F0} ppu={sp?.pixelsPerUnit} mult={img.pixelsPerUnitMultiplier}");
            }
            foreach (var t in view.GetComponentsInChildren<TMPro.TextMeshProUGUI>(false))
                Plugin.Log.LogInfo($"[uiprobe]   txt {NodePath(t.transform, view.transform)} font={t.font?.name} mat={t.fontSharedMaterial?.name} size={t.fontSize} color={t.color} '{Snip(t.text)}'");
        }
        // --sosonline-uiprobetext=TEXT: the whole widget around any visible text containing TEXT (any screen, not only views).
        if (Args.TryGetValue("uiprobetext", out var find))
            foreach (var t in UnityEngine.Object.FindObjectsOfType<TMPro.TextMeshProUGUI>())
            {
                if (t == null || !t.gameObject.activeInHierarchy || t.text == null || t.text.IndexOf(find, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var root = t.transform;
                for (int i = 0; i < 4 && root.parent != null; i++) root = root.parent;
                Plugin.Log.LogInfo($"[uiprobe] f{frame} widget around '{Snip(t.text)}': {NodePath(t.transform, null)}");
                DumpNode(root, 0);
            }
        var canvas = Manager<UIManager>.instance?.canvasInstance;
        if (canvas != null) Plugin.Log.LogInfo($"[uiprobe] canvas {canvas.renderMode} scale={canvas.scaleFactor} ref={canvas.GetComponent<UnityEngine.UI.CanvasScaler>()?.referenceResolution} size={canvas.pixelRect}");
    }

    /// <summary>
    /// --sosonline-blankprobe=F,…: logs everything visible that would draw as a plain block: UI images with no sprite,
    /// raw images with no texture, sprite renderers and particles whose material has no texture. With the object's
    /// path and screen position, then a screenshot (blankprobe-F).
    /// </summary>
    private static void ProbeBlank(int frame)
    {
        int n = 0;
        string Where(Vector3 world, Camera cam)
        {
            if (cam == null) return $"world {world.x:F1},{world.y:F1}";
            var s = cam.WorldToScreenPoint(world);
            return $"screen {s.x:F0},{s.y:F0}";
        }
        try
        {
            foreach (var img in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Image>())
            {
                if (img == null || !img.isActiveAndEnabled || img.sprite != null || img.color.a < 0.05f) continue;
                var canvas = img.canvas;
                var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                var rt = img.rectTransform.rect;
                n++;
                Plugin.Log.LogInfo($"[blankprobe] f{frame} image without sprite: {NodePath(img.transform, null)} {rt.width:F0}x{rt.height:F0} color={img.color} mat={img.material?.name} canvas={canvas?.name}/{canvas?.renderMode} {(cam == null && canvas != null && canvas.renderMode == RenderMode.ScreenSpaceOverlay ? $"screen {img.transform.position.x:F0},{img.transform.position.y:F0}" : Where(img.transform.position, cam))}");
            }
            foreach (var raw in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.RawImage>())
            {
                if (raw == null || !raw.isActiveAndEnabled || raw.texture != null || raw.color.a < 0.05f) continue;
                n++;
                Plugin.Log.LogInfo($"[blankprobe] f{frame} raw image without texture: {NodePath(raw.transform, null)} color={raw.color}");
            }
            var main = Camera.main;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
            {
                if (r == null || !r.enabled || !r.isVisible || !r.gameObject.activeInHierarchy) continue;
                string what = null;
                if (r.TryCast<SpriteRenderer>() is { } sr)
                {
                    if (sr.sprite == null) continue; // draws nothing
                    var m = sr.sharedMaterial;
                    if (m == null) what = "sprite renderer without material";
                }
                else if (r.TryCast<ParticleSystemRenderer>() is { } pr)
                {
                    var m = pr.sharedMaterial;
                    if (m == null) what = "particles without material";
                    else if (m.HasProperty("_MainTex") && m.mainTexture == null) what = $"particles without texture (mat {m.name}, shader {m.shader?.name})";
                }
                if (what == null) continue;
                n++;
                Plugin.Log.LogInfo($"[blankprobe] f{frame} {what}: {NodePath(r.transform, null)} {Where(r.bounds.center, main)}");
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[blankprobe] {e.Message}"); }
        if (n == 0) return;
        Plugin.Log.LogInfo($"[blankprobe] f{frame}: {n} blank graphic(s)");
        Shot($"blankprobe-f{frame}");
    }

    /// <summary>--sosonline-spritedump=F,…: logs every loaded sprite (name, texture, size) once per name.</summary>
    private static void DumpSprites(int frame)
    {
        int n = 0;
        foreach (var sp in Resources.FindObjectsOfTypeAll<Sprite>())
        {
            if (sp == null || !_dumpedSprites.Add(sp.name + "|" + sp.texture?.name)) continue;
            n++;
            Plugin.Log.LogInfo($"[spritedump] {sp.name} tex={sp.texture?.name} rect={sp.rect.width:F0}x{sp.rect.height:F0} ppu={sp.pixelsPerUnit}");
        }
        Plugin.Log.LogInfo($"[spritedump] f{frame}: {n} new sprites");
    }
    private static readonly HashSet<string> _dumpedSprites = new();
    private static bool _combatValuesLogged;

    /// <summary>--sosonline-combatvalues: logs GlobalCombatSettings, special-move/heal team multipliers, triple-block flags, and DeflectMoonrangState fields on the first battle frame.</summary>
    private static void LogCombatValues(int frame)
    {
        try
        {
            var gcs = GameBridge.Combat?.globalCombatSettings ?? Resources.FindObjectsOfTypeAll<GlobalCombatSettings>().FirstOrDefault();
            if (gcs != null)
                Plugin.Log.LogInfo($"[combatvalues] f{frame} GlobalCombatSettings: basicHit={gcs.basicAttackTimedHitMultiplier} basicBonus={gcs.basicAttackAdditionalTimedHitMultiplierBonus} block={gcs.timedBlockMultiplier} doubleBlockBonus={gcs.doubleBlockMultiplierBonus} blockWin={gcs.timedBlockWindowDuration} blockCd={gcs.blockCooldown} beforeHit={gcs.beforeTimedHitWindow} afterHit={gcs.afterTimedHitWindow} atkCd={gcs.attackInputCooldown}");
            else
                Plugin.Log.LogWarning($"[combatvalues] f{frame} GlobalCombatSettings not found");

            foreach (var d in Resources.FindObjectsOfTypeAll<DeflectMoonrangState>())
                Plugin.Log.LogInfo($"[combatvalues] DeflectMoonrangState({d.name}): deflectWin={d.deflectWindowDuration} deflectCd={d.deflectCooldown} endAnimLeft={d.blockTimeLeftToEndDeflectAnimation} coopRedPerHit={d.coopTimedHitWindowMultiplierReductionPerHit}");

            var dmgValues = Resources.FindObjectsOfTypeAll<PlayerSpecialMoveDamage>()
                .Select(x => $"{x.name}:qte={x.qteSuccessMultiplier}/bonus={x.additionalTimedHitQteSuccessMultiplierBonus}")
                .Distinct().OrderBy(x => x).ToList();
            Plugin.Log.LogInfo($"[combatvalues] PlayerSpecialMoveDamage ({dmgValues.Count}): {string.Join(", ", dmgValues)}");

            var healValues = Resources.FindObjectsOfTypeAll<PlayerSpecialMoveHealEffect>()
                .Select(x => $"{x.name}:qte={x.qteSuccessMultiplier}/bonus={x.additionalTimedHitQteSuccessMultiplierBonus}")
                .Distinct().OrderBy(x => x).ToList();
            Plugin.Log.LogInfo($"[combatvalues] PlayerSpecialMoveHealEffect ({healValues.Count}): {string.Join(", ", healValues)}");

            var resValues = Resources.FindObjectsOfTypeAll<PlayerHealOrResurrect>()
                .Select(x => $"{x.name}:qte={x.qteSuccessMultiplier}/bonus={x.additionalTimedHitQteSuccessMultiplierBonus}")
                .Distinct().OrderBy(x => x).ToList();
            Plugin.Log.LogInfo($"[combatvalues] PlayerHealOrResurrect ({resValues.Count}): {string.Join(", ", resValues)}");

            var cdAll = Resources.FindObjectsOfTypeAll<CombatDamage>();
            int tripleTrue = cdAll.Count(c => c.tripleBlocksCancelDamage), tripleFalse = cdAll.Count(c => !c.tripleBlocksCancelDamage);
            Plugin.Log.LogInfo($"[combatvalues] CombatDamage tripleBlocksCancelDamage: true={tripleTrue}, false={tripleFalse} (sample true: {string.Join(", ", cdAll.Where(c => c.tripleBlocksCancelDamage).Select(c => c.name).Take(8))})");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[combatvalues] {e.Message}"); }
    }

    private static string Snip(string text)
    {
        text = (text ?? "").Replace('\n', ' ');
        return text.Length > 40 ? text[..40] : text;
    }

    /// <summary>A UI node and its active children: rect, anchors, images, texts and layout groups.</summary>
    private static void DumpNode(Transform t, int depth)
    {
        if (t == null || !t.gameObject.activeInHierarchy || depth > 8) return;
        string pad = new string(' ', 2 + depth * 2);
        var rt = t.TryCast<RectTransform>();
        string r = rt == null ? "" : $" pos={rt.anchoredPosition} size={rt.rect.width:F1}x{rt.rect.height:F1} sizeDelta={rt.sizeDelta} amin={rt.anchorMin} amax={rt.anchorMax} pivot={rt.pivot} scale={rt.localScale}";
        Plugin.Log.LogInfo($"[uiprobe]{pad}{t.name}{r}");
        var img = t.GetComponent<UnityEngine.UI.Image>();
        if (img != null && img.enabled)
        {
            var sp = img.sprite;
            Plugin.Log.LogInfo($"[uiprobe]{pad}  img sprite={sp?.name} border={sp?.border} rect={sp?.rect} type={img.type} color={img.color} ppu={sp?.pixelsPerUnit} mult={img.pixelsPerUnitMultiplier} preserve={img.preserveAspect}");
        }
        var txt = t.GetComponent<TMPro.TextMeshProUGUI>();
        if (txt != null && txt.enabled)
            Plugin.Log.LogInfo($"[uiprobe]{pad}  txt font={txt.font?.name} size={txt.fontSize} auto={txt.enableAutoSizing} color={txt.color} align={txt.alignment} margin={txt.margin} spacing={txt.characterSpacing} style={txt.fontStyle} pref={txt.preferredWidth:F1}x{txt.preferredHeight:F1} bounds={txt.textBounds.size} '{Snip(txt.text)}'");
        var h = t.GetComponent<UnityEngine.UI.HorizontalOrVerticalLayoutGroup>();
        if (h != null && h.enabled)
            Plugin.Log.LogInfo($"[uiprobe]{pad}  layout {h.GetIl2CppType().Name} padding=({h.padding.left},{h.padding.right},{h.padding.top},{h.padding.bottom}) spacing={h.spacing} align={h.childAlignment} ctrl=({h.childControlWidth},{h.childControlHeight}) expand=({h.childForceExpandWidth},{h.childForceExpandHeight})");
        var fit = t.GetComponent<UnityEngine.UI.ContentSizeFitter>();
        if (fit != null && fit.enabled) Plugin.Log.LogInfo($"[uiprobe]{pad}  fitter h={fit.horizontalFit} v={fit.verticalFit}");
        var le = t.GetComponent<UnityEngine.UI.LayoutElement>();
        if (le != null && le.enabled) Plugin.Log.LogInfo($"[uiprobe]{pad}  element min={le.minWidth}x{le.minHeight} pref={le.preferredWidth}x{le.preferredHeight} ignore={le.ignoreLayout}");
        for (int i = 0; i < t.childCount; i++) DumpNode(t.GetChild(i), depth + 1);
    }

    private static string NodePath(Transform t, Transform root)
    {
        var parts = new List<string>();
        for (; t != null && t != root; t = t.parent) parts.Add(t.name);
        parts.Reverse();
        return string.Join("/", parts);
    }

    private static bool At(string flag, int frame) => Args.TryGetValue(flag, out var v) && int.TryParse(v, out int f) && f == frame;

    private static double _againSince = -1;
    private static bool _startedAgain;

    /// <summary>
    /// --sosonline-startagain (host, with --sosonline-start): once co-op has ended and the host is back on the title
    /// screen with its guests still connected, it starts co-op again from the same save after 5 s.
    /// </summary>
    private static void StartAgain()
    {
        var session = Session.Instance;
        if (_startedAgain || !_autoDone || _startSlot == null || !Args.ContainsKey("startagain")) return;
        if (!session.IsHost || session.Phase != Phase.Lobby || !GameBridge.AtTitleScreen || session.Peers.Count() < _guests) { _againSince = -1; return; }
        if (_againSince < 0) { _againSince = Time.realtimeSinceStartupAsDouble; return; }
        if (Time.realtimeSinceStartupAsDouble - _againSince < 5) return;
        _startedAgain = true;
        bool auto = _startSlot.EndsWith("a");
        int slot = int.Parse(_startSlot.TrimEnd('a'));
        Plugin.Log.LogInfo($"[test] starting co-op again from slot {slot} auto={auto}, {session.Peers.Count()} guest(s) connected");
        session.StartFromSave(slot, auto);
    }

    /// <summary>
    /// --sosonline-totitle=F: on frame F (pass it to every instance) the game's pause menu, open on every PC (the host's
    /// Pause for Everyone, e.g. --sosonline-pauseopen and --sosonline-pausechoose=…:Pause_for_Everyone), chooses
    /// Return to title, as its own entry does on every PC at once. Its question is answered by input (a script's
    /// UI_Confirm a few frames later on the host: Yes is selected).
    /// </summary>
    private static void ToTitle(int frame)
    {
        try
        {
            var menu = UnityEngine.Object.FindObjectOfType<PauseMenu>();
            if (menu == null) { Plugin.Log.LogWarning($"[test] f{frame} totitle: the game's pause menu isn't open"); return; }
            Plugin.Log.LogInfo($"[test] f{frame} pause menu: Return to title");
            menu.ReturnToTitle();
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[test] totitle: {e.Message}"); }
    }

    /// <summary>
    /// --sosonline-campat=F: on frame F (pass it to every instance) the nearest campfire is used as if P1 pressed
    /// Interact at it, which opens the game's Camp / Cook / Rest choice. Scripted input picks from there.
    /// </summary>
    private static void Camp(int frame)
    {
        try
        {
            var spots = UnityEngine.Object.FindObjectsOfType<CampingSpot>();
            var leader = GameBridge.Party?.Leader;
            CampingSpot best = null;
            float bestD = float.MaxValue;
            foreach (var spot in spots)
            {
                float d = leader == null ? 0 : (spot.transform.position - leader.transform.position).magnitude;
                if (d < bestD) { bestD = d; best = spot; }
            }
            Plugin.Log.LogInfo($"[test] f{frame} camp: {spots.Length} campfire(s) in this area{(best != null ? $", nearest {bestD:F1} m (multiplayer {best.AllowMultiplayer}, inn {best.isInn})" : "")}");
            best?.OnCampingFireInteraction(GameBridge.PlayerForSlot(0));
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[test] camp failed: {e.Message}"); }
    }

    /// <summary>
    /// --sosonline-yeet=F: on frame F (pass it to every instance) the golem's throw nearest the leader starts, as its
    /// own cutscene starts it (<c>YeetTransitionController.StartTransition</c>). It loads its level during play.
    /// </summary>
    private static void Yeet(int frame)
    {
        try
        {
            var yeet = Manager<YeetTransitionController>.instance;
            var leader = GameBridge.Party?.Leader;
            if (yeet == null || leader == null) { Plugin.Log.LogWarning($"[test] f{frame} yeet: no controller or leader"); return; }
            YeetTransitionData best = null;
            float bestD = float.MaxValue;
            foreach (var data in yeet.transitionDatas)
            {
                if (data?.from == null || data.to == null) continue;
                float d = (data.from.transform.position - leader.transform.position).magnitude;
                Plugin.Log.LogInfo($"[test] yeet {data.from.name} -> {data.to.name} ({data.to.yeetDestinationType}), {d:F1} m");
                if (d < bestD) { bestD = d; best = data; }
            }
            if (best == null) { Plugin.Log.LogWarning($"[test] f{frame} yeet: no transitions"); return; }
            Plugin.Log.LogInfo($"[test] f{frame} yeet: {best.from.name} -> {best.to.name}");
            yeet.StartTransition(best.from, best.to, 0f);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[test] yeet failed: {e.Message}"); }
    }

    /// <summary>--sosonline-campstart=F / campstop=F: the game's own start and stop of camping at the nearest campfire.</summary>
    private static void CampForce(int frame, bool start)
    {
        try
        {
            var camp = Manager<CampingManager>.instance;
            if (camp == null) { Plugin.Log.LogWarning("[test] no camping manager"); return; }
            var leader = GameBridge.Party?.Leader;
            var spot = UnityEngine.Object.FindObjectsOfType<CampingSpot>()
                .OrderBy(s => leader == null ? 0 : (s.transform.position - leader.transform.position).sqrMagnitude).FirstOrDefault();
            // The campfire's own toggle plays the intro (party sits down) or the outro; CampingManager.StartCamping
            // only sets the camping flag.
            Plugin.Log.LogInfo($"[test] f{frame} {(start ? "start" : "stop")} camping at {(spot == null ? "no campfire" : spot.name)}");
            spot?.ToggleCamping();
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[test] camping {(start ? "start" : "stop")} failed: {e.Message}"); }
    }

    private static string _lastCampState;

    /// <summary>The camping state, logged on change, to compare the PCs frame by frame.</summary>
    private static string _lastPlaying;

    private static void CampState(int frame)
    {
        string state;
        try
        {
            var camp = Manager<CampingManager>.instance;
            state = camp == null ? "no camping manager" : $"camping {camp.IsCamping}";
        }
        catch (Exception e) { state = "error " + e.Message; }
        if (state == _lastCampState) return;
        _lastCampState = state;
        Plugin.Log.LogInfo($"[test] f{frame} {state}");
    }

    private static bool _wasLoading = true;
    private static string _lastLevel = "";
    private static readonly bool[] _wasPlaying = new bool[InputOverride.SlotCount];
    private static int _reloadSlot = -1;

    /// <summary>Logs level-loading and co-op playing transitions with their lockstep frames.</summary>
    private static void TrackTransitions(int frame)
    {
        bool loading = GameBridge.LoadingLevel;
        if (loading != _wasLoading)
        {
            string lvl = GameBridge.CurrentLevelId;
            Plugin.Log.LogInfo($"[load] f{frame} loading={loading} level={lvl}{(lvl != _lastLevel ? " (changed)" : "")}");
            if (!loading) _lastLevel = lvl;
            _wasLoading = loading;
        }
        for (int s = 0; s < InputOverride.SlotCount; s++)
        {
            bool p = GameBridge.IsPlaying(s);
            if (p != _wasPlaying[s]) { Plugin.Log.LogInfo($"[load] f{frame} P{s + 1} playing={p}"); _wasPlaying[s] = p; }
        }
    }

    private static int _lastFixedSteps = -1;

    /// <summary>--sosonline-fixedlog=FROM,TO: physics steps run in each lockstep frame from FROM to TO.</summary>
    private static void LogFixedSteps(int frame)
    {
        if (!Args.TryGetValue("fixedlog", out var v)) return;
        var range = v.Split(',');
        int steps = _lastFixedSteps < 0 ? -1 : OnlineBehaviour.FixedSteps - _lastFixedSteps;
        _lastFixedSteps = OnlineBehaviour.FixedSteps;
        if (frame >= int.Parse(range[0]) && frame <= int.Parse(range[1]))
            Plugin.Log.LogInfo($"[fixed] f{frame} {steps} step(s)");
    }

    private static PartySpawn _reloadParty;

    /// <summary>
    /// --sosonline-reload=F: spike A. Autosave at F; at F+120 reload it in place. With --sosonline-reloadpos the
    /// party respawns where it stands at F+120, and at F+240 every member is put back on its own position.
    /// </summary>
    private static void ReloadSpike(int frame)
    {
        if (!Args.TryGetValue("reload", out var v) || !int.TryParse(v, out int f)) return;
        bool restore = Args.ContainsKey("reloadpos");
        if (frame == f)
        {
            _reloadSlot = GameBridge.AutoSave();
            Plugin.Log.LogInfo($"[reload] f{frame} autosave -> slot {_reloadSlot}, leader at {GameBridge.Party?.Leader?.transform.position}");
        }
        if (frame == f + 120)
        {
            if (GameBridge.Saving) Plugin.Log.LogError($"[reload] f{frame} still saving");
            _reloadParty = restore ? GameBridge.CaptureParty() : null;
            Plugin.Log.LogInfo($"[reload] f{frame} reloading slot {_reloadSlot} in place, spawn {(_reloadParty != null ? _reloadParty.ToString() : "checkpoint")}");
            if (_reloadSlot >= 0 && GameBridge.ReloadInPlace(_reloadSlot, true, _reloadParty?.Leader, _reloadParty?.Angle ?? -1)) Session.Instance.RearmAutoJoin();
        }
        if (frame == f + 240 && _reloadParty != null)
        {
            if (GameBridge.LoadingLevel) { Plugin.Log.LogError($"[reload] f{frame} still loading, positions not restored"); return; }
            Plugin.Log.LogInfo($"[reload] f{frame} restored positions: {GameBridge.RestoreParty(_reloadParty)}");
        }
    }

    /// <summary>
    /// --sosonline-npcmove=TEXT: every frame, each active NPC whose name contains TEXT: exact position, its animator's
    /// state and time, and whether any of its renderers is visible. Diff two PCs' [npc] lines to find the first frame
    /// an NPC moves differently. TEXT@A-B logs only frames A to B: logging every frame slows a catch-up replay, and a
    /// split that depends on how fast it runs went away (findings §33).
    /// </summary>
    private static void NpcMoveProbe(int frame)
    {
        if (!Args.TryGetValue("npcmove", out var match) || match.Length == 0) return;
        int at = match.IndexOf('@');
        if (at >= 0)
        {
            var range = match.Substring(at + 1).Split('-');
            match = match.Substring(0, at);
            if (range.Length == 2 && int.TryParse(range[0], out int from) && int.TryParse(range[1], out int to)
                && (frame < from || frame > to)) return;
        }
        try
        {
            var cam = Camera.main;
            if (cam != null)
            {
                var c = cam.transform.position;
                var party = GameBridge.Party?.LeaderAndFollowers;
                var lp = party != null && party.Count > 0 && party[0] != null ? party[0].transform.position : Vector3.zero;
                Plugin.Log.LogInfo($"[npc] f{frame} camera ({c.x:R},{c.y:R},{c.z:R}) size={cam.orthographicSize:R} fov={cam.fieldOfView:R} aspect={cam.aspect:R} leader ({lp.x:R},{lp.y:R},{lp.z:R})");
            }
            foreach (var n in UnityEngine.Object.FindObjectsOfType<NPCController>())
            {
                if (n == null || !n.isActiveAndEnabled || !n.gameObject.name.Contains(match)) continue;
                var p = n.transform.position;
                string anim = "-";
                var an = n.GetComponentInChildren<Animator>();
                if (an != null)
                {
                    var st = an.GetCurrentAnimatorStateInfo(0);
                    anim = $"{st.shortNameHash}:{st.normalizedTime:R} en={an.enabled} cull={an.cullingMode}";
                }
                bool visible = false;
                foreach (var r in n.GetComponentsInChildren<Renderer>()) if (r != null && r.isVisible) { visible = true; break; }
                Plugin.Log.LogInfo($"[npc] f{frame} {n.gameObject.name} ({p.x:R},{p.y:R},{p.z:R}) {anim} vis={visible} dt={Time.deltaTime:R} scale={Time.timeScale:R}");
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[npc] probe failed: {e.Message}"); }
    }

    /// <summary>Faults put in before the state check runs on this frame.</summary>
    public static void BeforeStateCheck(int frame)
    {
        if (Args.TryGetValue("hitch", out var hitches))
            foreach (var entry in hitches.Split(','))
            {
                var t = entry.Split(':');
                if (t.Length == 2 && int.TryParse(t[0], out int f) && f == frame && int.TryParse(t[1], out int ms)) System.Threading.Thread.Sleep(ms);
            }
        if (Args.TryGetValue("breakpos", out var breaks))
            foreach (var entry in breaks.Split(','))
            {
                var t = entry.Split(':');
                if (t.Length < 3 || !int.TryParse(t[0], out int f) || !int.TryParse(t[1], out int i)) continue;
                int n = t.Length > 3 && int.TryParse(t[3], out int count) ? count : 1;
                if (frame >= f && frame < f + n) BreakPosition(frame, i, t[2]);
            }
        MenuProbe(frame);
        PlayIdle(frame);
    }

    /// <summary>--sosonline-breakpos: one party member's position stops being a number, as in the playtest of 2026-12-20.</summary>
    private static void BreakPosition(int frame, int index, string how)
    {
        try
        {
            var party = GameBridge.Party?.LeaderAndFollowers;
            if (party == null || index >= party.Count || party[index] == null) { Plugin.Log.LogWarning($"[test] f{frame} breakpos: no party member {index}"); return; }
            var c = party[index];
            var nan = new Vector3(float.NaN, float.NaN, float.NaN);
            var sprite = c.transform.Find("CharacterOffset/Character/Sprite");
            if (how == "velocity") c.velocity = nan;
            else if (how == "sprite") { sprite.localPosition = nan; sprite.localScale = nan; }
            else c.transform.position = nan;
            Plugin.Log.LogInfo($"[test] f{frame} breakpos {how}: {c.gameObject.name} at {c.transform.position}, sprite {sprite?.position} scale {sprite?.localScale}");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[test] breakpos failed: {e.Message}"); }
    }

    /// <summary>--sosonline-playidle=F:I:NAME: an idle animation on one PC only, as a replay's own idle history gives (findings §39).</summary>
    private static void PlayIdle(int frame)
    {
        if (!Args.TryGetValue("playidle", out var spec)) return;
        var p = spec.Split(':');
        if (p.Length != 3 || !int.TryParse(p[0], out int at) || !int.TryParse(p[1], out int member) || frame != at) return;
        try
        {
            var c = GameBridge.Party.LeaderAndFollowers[member];
            var idle = c.GetComponentInChildren<IdleBreakHandler>();
            var names = new List<string>();
            foreach (var data in (idle.currentIdleBreakBehaviour ?? idle.defaultIdleBreakBehaviour).idleBreaks)
            {
                names.Add(data.idleBreakState);
                if (!data.idleBreakState.Contains(p[2], StringComparison.OrdinalIgnoreCase)) continue;
                idle.PlayIdleBreaker(data);
                Plugin.Log.LogInfo($"[test] f{frame} {c.gameObject.name} plays {data.idleBreakState}");
                return;
            }
            Plugin.Log.LogWarning($"[test] playidle: {c.gameObject.name} has {string.Join(", ", names)}");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[test] playidle: {e.Message}"); }
    }

    /// <summary>--sosonline-menuprobe=A-B: diff two PCs' lines to find a menu that opens or closes on each PC's own time.</summary>
    private static void MenuProbe(int frame)
    {
        if (!Args.TryGetValue("menuprobe", out var range)) return;
        var r = range.Split('-');
        if (r.Length != 2 || !int.TryParse(r[0], out int from) || !int.TryParse(r[1], out int to) || frame < from || frame > to) return;
        try
        {
            var parts = new List<string>();
            var screens = Manager<UIManager>.instance?.screensByType;
            if (screens != null)
                foreach (var kv in screens)
                {
                    var views = kv.Value;
                    for (int v = 0; v < views.Count; v++)
                    {
                        var view = views[v];
                        if (view == null || !view.gameObject.activeInHierarchy || view.animator == null) continue;
                        var an = view.animator;
                        var st = an.GetCurrentAnimatorStateInfo(0);
                        if (an.updateMode == AnimatorUpdateMode.UnscaledTime)
                            parts.Add($"{view.gameObject.name}{(view.closing ? " closing" : "")} {st.shortNameHash}:{st.normalizedTime:F4}/{st.length:F3}s");
                    }
                }
            Plugin.Log.LogInfo($"[menuprobe] f{frame} {((Manager<PauseManager>.instance?.isPaused ?? false) ? "paused" : "running")} {string.Join(" | ", parts)}");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[menuprobe] failed: {e.Message}"); }
    }

    /// <summary>
    /// --sosonline-place=F:I:X:Y:Z,…: on frame F (pass it to every instance) party member I (0 = the leader) is put at
    /// that position, to reach a spot of a player's session without scripting the walk there.
    /// </summary>
    private static void Place(int frame)
    {
        foreach (var entry in Args["place"].Split(','))
        {
            var t = entry.Split(':');
            if (t.Length != 5 || !int.TryParse(t[0], out int f) || f != frame) continue;
            try
            {
                var party = GameBridge.Party?.LeaderAndFollowers;
                int i = int.Parse(t[1]);
                if (party == null || i >= party.Count || party[i] == null) { Plugin.Log.LogWarning($"[test] f{frame} place: no party member {i}"); continue; }
                float N(string v) => float.Parse(v, CultureInfo.InvariantCulture);
                party[i].transform.position = new Vector3(N(t[2]), N(t[3]), N(t[4]));
                Plugin.Log.LogInfo($"[test] f{frame} place: {party[i].gameObject.name} at {t[2]},{t[3]},{t[4]}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[test] place failed: {e.Message}"); }
        }
    }

    /// <summary>
    /// How a character is drawn: its visual's stored fields, its sprite and its animation. Reading the animation every
    /// frame made a fault go away (findings §39), so the party probe adds it only with --sosonline-partydrawn.
    /// </summary>
    public static string Drawn(PlayerPartyCharacter c)
    {
        var v = c.lookDirectionController.characterVisual;
        static string Name(UnityEngine.Sprite s) => s == null ? "none" : s.name;
        var an = c.GetComponentInChildren<Animator>();
        string fields = $"drawn {v.angle}/{v.prevAngle} sprite {Name(v.sprite)}/{Name(v.prevSprite)}/{NameR(v.spriteRend)} visible={v.spriteRend?.isVisible} shown={v.showSpriteRenderer} atlas={v.isValidAtlas}";
        var st = an.GetCurrentAnimatorStateInfo(0);
        return $"{fields} anim {st.shortNameHash}:{st.normalizedTime:F4} {an.cullingMode}; then {NameR(v.spriteRend)}";
        static string NameR(SpriteRenderer r) => r == null ? "none" : Name(r.sprite);
    }

    /// <summary>
    /// --sosonline-partyprobe=FROM-TO: every frame in that range, each party member's object, exact position, whether
    /// it is active, and Unity's own frame count and delta time (a catch-up runs several frames per Unity frame). Diff a
    /// live log with a replay's to find the frame the party changes on each.
    /// </summary>
    private static void PartyProbe(int frame)
    {
        if (!Args.TryGetValue("partyprobe", out var range)) return;
        var r = range.Split('-');
        if (r.Length != 2 || !int.TryParse(r[0], out int from) || !int.TryParse(r[1], out int to) || frame < from || frame > to) return;
        try
        {
            var party = GameBridge.Party?.LeaderAndFollowers;
            var parts = new List<string>();
            if (party != null)
                for (int i = 0; i < party.Count; i++)
                {
                    var c = party[i];
                    if (c == null) { parts.Add("null"); continue; }
                    var p = c.transform.position;
                    string look = "";
                    try
                    {
                        var l = c.lookDirectionController;
                        var d = l.currentLookDirection;
                        var state = new ISinglePlayerPlusCharacter(c.Pointer).StateMachine?.CurrentState?.GetIl2CppType()?.Name;
                        look = $" look {l.CurrentLookAngle} ({d.x:R},{d.y:R},{d.z:R}){(l.interpolating ? " turning" : "")} {state}";
                        if (Args.ContainsKey("partydrawn")) look += " " + Drawn(c);
                    }
                    catch { }
                    parts.Add($"{c.gameObject.name}@({p.x:R},{p.y:R},{p.z:R}){(c.gameObject.activeInHierarchy ? "" : " inactive")}{look}");
                }
            Plugin.Log.LogInfo($"[party] f{frame} unity={Time.frameCount} dt={Time.deltaTime:R} {(party == null ? "no party" : string.Join(" ", parts))}");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[party] probe failed: {e.Message}"); }
    }

    /// <summary>Frame a joiner's catch-up replay started on (host), or -1 while none is replaying.</summary>
    private static int _replayStart = -1;

    /// <summary>Frame a joiner was picked for a reload in place on (host), or -1 while none is.</summary>
    private static int _reloadStart = -1;

    /// <summary>
    /// --sosonline-oncatchup=N:ACTION,…: on the host, N frames after a joiner starts replaying its catch-up, a host
    /// decision as from its pause screen: teamtiming:MODE, teambonus:0|1, turncmd:1|2, or end:1 (End Co-op). Hits the window between the
    /// catch-up going out and the merge, which a fixed frame can't.
    /// </summary>
    /// <remarks>--sosonline-onreload=N:ACTION,…: the same, N frames after the host picked a joiner for a reload in
    /// place (or a return to the area start): the window between the announcement and the joiner playing.</remarks>
    private static void OnCatchUpActions(Session session, int frame)
    {
        HostActionsDuring("oncatchup", session, frame, session.JoinerReplaying, "a joiner started replaying", ref _replayStart);
        HostActionsDuring("onreload", session, frame, session.JoinerInReload, "a joiner was picked for a reload", ref _reloadStart);
    }

    private static void HostActionsDuring(string arg, Session session, int frame, bool active, string started, ref int start)
    {
        if (!Args.TryGetValue(arg, out var list) || !session.IsHost) return;
        if (!active) { start = -1; return; }
        if (start < 0)
        {
            start = frame;
            Plugin.Log.LogInfo($"[test] f{frame} {started}");
        }
        foreach (var item in list.Split(','))
        {
            var parts = item.Split(':');
            if (parts.Length != 3 || !int.TryParse(parts[0], out int n) || frame - start != n) continue;
            Plugin.Log.LogInfo($"[test] f{frame} {arg} {parts[1]} {parts[2]}");
            switch (parts[1])
            {
                case "teamtiming" when Enum.TryParse<Lockstep.TeamTiming.Modes>(parts[2], true, out var mode):
                    session.SetTeamTiming(mode);
                    break;
                case "teambonus":
                    session.SetTeamBonus(parts[2] != "0");
                    break;
                case "turncmd" when byte.TryParse(parts[2], out byte cmd):
                    session.TurnCommand(cmd);
                    break;
                case "end":
                    session.EndSessionScheduled("the host ended it");
                    break;
                default:
                    Plugin.Log.LogWarning($"[test] {arg}: can't read {item}");
                    break;
            }
        }
    }

    public static void OnFrame(int frame)
    {
        var session = Session.Instance;
        TrackTransitions(frame);
        LogFixedSteps(frame);
        // --sosonline-saveby=SLOT: 10 frames after the save screen opened, that player has the menu controls (in real
        // play the player who uses the save point gets them).
        if (Args.TryGetValue("saveat", out var sa) && int.TryParse(sa, out int saFrame) && frame == saFrame + 10
            && Args.TryGetValue("saveby", out var by) && int.TryParse(by, out int bySlot))
        {
            Game.GameBridge.Coop?.SetUIInputsPlayer(Game.GameBridge.PlayerForSlot(bySlot));
            Plugin.Log.LogInfo($"[test] f{frame} menu controls to slot {bySlot}");
        }
        if (At("saveat", frame))
        {
            // Every PC on this frame: open the nearest save point's save screen, as if the leader had used it.
            try
            {
                var leader = Game.GameBridge.Party?.Leader;
                Savepoint best = null;
                float bestD = float.MaxValue;
                foreach (var sp in UnityEngine.Object.FindObjectsOfType<Savepoint>())
                {
                    float d = leader == null ? 0 : (sp.transform.position - leader.transform.position).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = sp; }
                }
                var es = UnityEngine.EventSystems.EventSystem.current;
                var mod = es?.currentInputModule;
                Plugin.Log.LogInfo($"[test] event system {es?.name}, input module {mod?.GetIl2CppType()?.FullName}, all: {string.Join(", ", (es?.GetComponents<UnityEngine.EventSystems.BaseInputModule>() ?? new UnityEngine.EventSystems.BaseInputModule[0]).Select(m => m.GetIl2CppType().FullName))}");
                if (best != null) { best.ShowSaveScreen(); Plugin.Log.LogInfo($"[test] f{frame} save screen opened ({Mathf.Sqrt(bestD):F1} m away)"); }
                else Plugin.Log.LogWarning($"[test] f{frame} no save point");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[test] save screen failed: {e.Message}"); }
        }
        NpcMoveProbe(frame);
        PartyProbe(frame);
        ReloadSpike(frame);
        SpikeB.OnFrame(frame);
        FastForward.OnFrame(frame);
        if (At("leave", frame)) { Plugin.Log.LogInfo($"[test] leaving at {frame}"); session.Leave(); }
        if (At("kill", frame)) { Plugin.Log.LogInfo($"[test] killing process at {frame}"); System.Diagnostics.Process.GetCurrentProcess().Kill(); }
        if (At("endsession", frame) && session.IsHost) { Plugin.Log.LogInfo($"[test] host ends the session at {frame}"); session.EndSessionScheduled("The host ended the co-op session"); }
        if (At("pauseleave", frame)) { Plugin.Log.LogInfo($"[test] synced pause-menu leave of P2 at {frame}"); session.LeaveSlotDeterministic(1); }
        if (AtList("hpdiverge", frame) && (Args.ContainsKey("hpdivergeagain") || _diverged.Add(frame))) { DivergeHp(frame, "hpdiverge"); Diverged = true; }
        if (At("hpnudge", frame)) DivergeHp(frame, "hpnudge");
        if (AtList("localpause", frame))
        {
            try { Manager<PauseManager>.instance?.Pause(true); Plugin.Log.LogInfo($"[test] f{frame} forced local Pause(true)"); }
            catch (Exception e) { Plugin.Log.LogWarning($"[test] localpause: {e.Message}"); }
        }
        if (AtList("pausestate", frame))
            try { var pm = Manager<PauseManager>.instance; Plugin.Log.LogInfo($"[test] f{frame} pause state: paused {pm?.isPaused}, disablers {pm?.pauseDisablers}, battle {Game.GameBridge.InBattle}, can save {Game.GameBridge.CanSaveNow}"); }
            catch (Exception e) { Plugin.Log.LogWarning($"[test] pause state: {e.Message}"); }
        if (Args.ContainsKey("npcprobe")) NpcProbe(frame);
        if (At("campat", frame)) Camp(frame);
        if (At("totitle", frame)) ToTitle(frame);
        if (At("yeet", frame)) Yeet(frame);
        if (Args.ContainsKey("place")) Place(frame);
        // Camping itself, past the story unlock the campfire checks (an early save only gets "The campfire feels cozy").
        if (At("campstart", frame)) CampForce(frame, true);
        if (At("campstop", frame)) CampForce(frame, false);
        if ((Args.ContainsKey("campstart") || Args.ContainsKey("campat")) && frame % 30 == 0) CampState(frame);
        // --sosonline-pauseopen=F: the host's or guest's own pause screen opens on frame F, as if Start was pressed.
        if (AtList("pauseopen", frame)) Plugin.Log.LogInfo($"[test] f{frame} pause screen: {UI.LocalPause.OpenForTest()}");
        // --sosonline-optionsshots=F: with the Options screen open (pause screen → Options), each tab in turn from
        // frame F, 20 frames apart: its rows logged, then a screenshot (ui-options-<tab>), then Back.
        if (Args.TryGetValue("optionsshots", out var os) && int.TryParse(os, out int of) && frame >= of && (frame - of) % 20 == 0)
            OptionsShot(frame, (frame - of) / 20);
        // --sosonline-optionsnav=F: from frame F the Options screen gets a script of held keys instead of this PC's
        // controllers: Down held 45 frames (a press, then the game's repeat, wrapping past the last row), Up twice
        // (wrapping before the first), Next tab, then the controllers again.
        if (Args.TryGetValue("optionsnav", out var navAt) && int.TryParse(navAt, out int nf) && frame >= nf && frame <= nf + 100)
        {
            int k = frame - nf;
            UI.ModOptionsScreen._testKeys = k == 100 ? null : k < 45 ? "D" : k is >= 60 and < 62 or >= 70 and < 72 ? "U" : k is >= 80 and < 82 ? "N" : "";
            if (k == 0) Plugin.Log.LogInfo($"[test] f{frame} options nav starts: {UI.ModOptionsScreen.DescribeForTest()}");
        }
        // --sosonline-optionschange=F:Label:DIR,…: left (-1) or right (1) on that row of the open Options tab (or the
        // first tab that has it); DIR 0 is Confirm (a button).
        if (Args.TryGetValue("optionschange", out var oc))
            foreach (var item in oc.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = item.Split(':');
                if (parts.Length != 3 || !int.TryParse(parts[0], out int cf) || cf != frame || !int.TryParse(parts[2], out int dir)) continue;
                string label = parts[1].Replace('_', ' ');
                bool done = dir == 0 ? UI.ModOptionsScreen.PressForTest(label) : UI.ModOptionsScreen.ChangeForTest(label, dir);
                Plugin.Log.LogInfo($"[test] f{frame} options: {label} {(dir == 0 ? "confirm" : dir.ToString("+0;-0"))} -> {(done ? UI.ModOptionsScreen.DescribeForTest() : "not on any tab")} | {UI.LocalOptions.DescribeDisplay()}");
            }
        if (Args.TryGetValue("pausechoose", out var pc))
            foreach (var item in pc.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                // F:Label, "_" for a space (the test launcher splits flags on spaces).
                int colon = item.IndexOf(':');
                if (colon <= 0 || !int.TryParse(item[..colon], out int pf) || pf != frame) continue;
                string label = item[(colon + 1)..].Replace('_', ' ');
                Plugin.Log.LogInfo($"[test] f{frame} pause screen: choose '{label}' -> {(UI.LocalPause.ChooseForTest(label) ? "done" : "not on the open page")}");
            }
        if (At("uiprobe", frame)) ProbeUi(frame);
        if (Args.TryGetValue("blankprobe", out var bp) && bp.Split(',').Contains(frame.ToString())) ProbeBlank(frame);
        // --sosonline-boostat=F:LEVEL,…: on frame F every party member in battle shows boost LEVEL (the game's own
        // boost visuals, through CombatBoostLevelController.SetBoostLevel; pass it to every instance).
        if (Args.TryGetValue("boostat", out var ba))
            foreach (var item in ba.Split(','))
            {
                var parts = item.Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int bf) || bf != frame || !int.TryParse(parts[1], out int level)) continue;
                foreach (var c in UnityEngine.Object.FindObjectsOfType<CombatBoostLevelController>())
                {
                    try
                    {
                        c.SetBoostLevel(level);
                        Plugin.Log.LogInfo($"[test] f{frame} boost {c.owner?.gameObject.name} to {level}: level={c.GetBoostLevel()} boosted={c.IsBoosted()}");
                    }
                    catch (Exception e) { Plugin.Log.LogWarning($"[test] f{frame} boost {c.gameObject.name} failed: {e.Message}"); }
                }
            }
        if (Args.TryGetValue("spritedump", out var sd) && sd.Split(',').Contains(frame.ToString())) DumpSprites(frame);
        if (Args.ContainsKey("combatvalues") && !_combatValuesLogged && GameBridge.InBattle) { _combatValuesLogged = true; LogCombatValues(frame); }
        // --sosonline-turncmd=F:1|2,…: the host takes over (1) or passes (2) the current battle turn on frame F.
        // --sosonline-removeat=F:SLOT: the host removes that slot's player on frame F.
        // --sosonline-delayat=F:D,…: the host changes Input Delay to D frames on frame F, as from its pause screen.
        foreach (var (key, act) in new (string, Action<int>)[]
                 { ("turncmd", v => Session.Instance.TurnCommand((byte)v)), ("removeat", v => Session.Instance.RemovePlayer(v)), ("delayat", v => Session.Instance.SetInputDelay(v)) })
            if (Args.TryGetValue(key, out var list))
                foreach (var item in list.Split(','))
                {
                    var parts = item.Split(':');
                    if (parts.Length == 2 && int.TryParse(parts[0], out int f) && f == frame && int.TryParse(parts[1], out int v))
                    {
                        Plugin.Log.LogInfo($"[test] f{frame} {key} {v}");
                        act(v);
                    }
                }
        // --sosonline-teamtimingat=F:MODE: the host changes Team Timing on frame F, as from its pause screen.
        if (Args.TryGetValue("teamtimingat", out var tt))
        {
            var parts = tt.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], out int tf) && tf == frame && Enum.TryParse<Lockstep.TeamTiming.Modes>(parts[1], true, out var tm))
            {
                Plugin.Log.LogInfo($"[test] f{frame} teamtimingat {tm}");
                Session.Instance.SetTeamTiming(tm);
            }
        }
        // --sosonline-teambonusat=F:0|1: the host changes Team Bonus on frame F, as from its pause screen.
        if (Args.TryGetValue("teambonusat", out var tb))
        {
            var parts = tb.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], out int bf) && bf == frame)
            {
                bool on = parts[1] != "0" && !parts[1].Equals("false", StringComparison.OrdinalIgnoreCase);
                Plugin.Log.LogInfo($"[test] f{frame} teambonusat {on}");
                Session.Instance.SetTeamBonus(on);
            }
        }
        OnCatchUpActions(session, frame);
        if (At("assigntest", frame))
        {
            var pm = UnityEngine.Object.FindObjectsOfType<PauseMenu>().FirstOrDefault();
            Plugin.Log.LogInfo($"[test] opening Assign Players at {frame} (pause menu {(pm != null ? "open" : "missing")})");
            if (pm != null) pm.AssignControllers();
            else
            {
                // In co-op Start opens the local pause screen, not the game's: open the screen directly (pass the flag
                // to every instance, so it opens on the same frame everywhere).
                try
                {
                    Manager<UIManager>.instance?.InstantiateViewAsync(Il2CppInterop.Runtime.Il2CppType.Of<AssignControllersScreen>(),
                        EScreenLayers.MODAL, null, true, AnimatorUpdateMode.UnscaledTime,
                        (Action<View>)(view => view?.TryCast<AssignControllersScreen>()?.Init()));
                }
                catch (Exception e) { Plugin.Log.LogWarning($"[test] Assign Players: {e.Message}"); }
            }
        }
        if (frame % 300 == 0 && session.Engine.Running)
        {
            // Only when it changes: in a real session this was a line every 5 s.
            string playing = string.Join(",", Enumerable.Range(0, InputOverride.SlotCount).Where(GameBridge.IsPlaying).Select(i => $"P{i + 1}"));
            if (playing != _lastPlaying) Plugin.Log.LogInfo($"[test] f{frame} playing: {playing}");
            _lastPlaying = playing;
        }
        if (Args.ContainsKey("assignprobe")) Diagnostics.AssignProbe(frame);
        if (Args.TryGetValue("encounter", out var ef) && int.TryParse(ef, out int encounterFrame) && frame == encounterFrame)
            StartNearestEncounter();
        // --sosonline-awardxp=F[:N]: every PC gives the party the XP it lacks for N more levels (default 1) on frame F,
        // so the next battle won ends in a level up (pass it to every instance).
        if (Args.TryGetValue("awardxp", out var ax) && ax.Split(':') is var axp && int.TryParse(axp[0], out int axFrame) && axFrame == frame)
        {
            try
            {
                var stats = GameBridge.Stats;
                int levels = axp.Length > 1 ? int.Parse(axp[1]) : 1, given = 0;
                int level = stats.GetLevel(true, 0);
                given = stats.GetXPRemainingToNextLevel() - 1;
                for (int i = 1; i < levels; i++) given += stats.GetXPRequiredToLevelUp(level + i);
                // One XP short of the last level: the battle's own XP completes it, so the level up comes from the battle.
                stats.AwardXP(given);
                Plugin.Log.LogInfo($"[test] f{frame} awarded {given} XP (level {level}, now {stats.GetLevel(true, 0)} with unspent XP)");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[test] award XP: {e.Message}"); }
        }
        // --sosonline-onehit: in battles every enemy dies on its next hit (the game's own dieOnNextHit), so bots win
        // and the game's victory, XP and level ups follow (pass it to every instance).
        if (Args.ContainsKey("onehit") && frame % 10 == 0)
        {
            try
            {
                var cm = GameBridge.Combat;
                var actors = cm != null && cm.IsAnEncounterRunning() ? cm.CurrentEncounter?.AllActors : null;
                for (int i = 0; actors != null && i < actors.Count; i++)
                {
                    var target = actors[i]?.TryCast<EnemyCombatActor>()?.CombatTarget?.TryCast<EnemyCombatTarget>();
                    if (target == null || target.dieOnNextHit) continue;
                    target.dieOnNextHit = true;
                    Plugin.Log.LogInfo($"[test] f{frame} {actors[i].name} dies on its next hit");
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[test] one hit: {e.Message}"); }
        }
        // --sosonline-infinitemp: in battles every party member's MP stays at 99 (skills never run out).
        // --sosonline-playerturns: in battles every party member always holds the game's free turn
        // (PlayerCombatActor.GiveFreeTurn), so the party keeps acting. Pass both to every instance.
        // --sosonline-infinitehp: in battles every party member's HP is put back to full every frame.
        // --sosonline-enemyturns: every party turn is skipped 30 frames after it starts
        // (EncounterController.SkipCurrentPlayerTurn), so the enemies keep attacking: block practice.
        bool infiniteMp = Args.ContainsKey("infinitemp"), playerTurns = Args.ContainsKey("playerturns");
        bool infiniteHp = Args.ContainsKey("infinitehp"), enemyTurns = Args.ContainsKey("enemyturns");
        if (infiniteMp || playerTurns || infiniteHp || enemyTurns)
        {
            try
            {
                var cm = GameBridge.Combat;
                var encounter = cm != null && cm.IsAnEncounterRunning() ? cm.CurrentEncounter : null;
                var actors = encounter?.AllActors;
                if (enemyTurns && encounter != null)
                {
                    var ctrl = encounter.controller;
                    var turn = ctrl?.CurrentTurnMainActor;
                    var turnPtr = turn != null ? turn.Pointer : IntPtr.Zero;
                    if (turnPtr != _turnActor) { _turnActor = turnPtr; _turnSince = frame; _turnSkipped = false; }
                    if (!_turnSkipped && turn?.TryCast<PlayerCombatActor>() != null && frame - _turnSince >= 30)
                    {
                        _turnSkipped = true;
                        ctrl.SkipCurrentPlayerTurn();
                        Plugin.Log.LogInfo($"[test] f{frame} {turn.name}'s turn skipped");
                    }
                }
                for (int i = 0; actors != null && i < actors.Count; i++)
                {
                    var player = actors[i]?.TryCast<PlayerCombatActor>();
                    if (player == null) continue;
                    if (infiniteMp && player.GetCurrentMP() < 99) player.SetCurrentMP(99);
                    var target = infiniteHp ? player.CombatTarget : null;
                    if (target != null && target.GetCurrentHP() > 0 && target.GetCurrentHP() < target.GetMaxHP()) target.SetCurrentHP(target.GetMaxHP());
                    if (playerTurns && !player.HasFreeTurn)
                    {
                        player.GiveFreeTurn();
                        Plugin.Log.LogInfo($"[test] f{frame} {player.name} gets a free turn");
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[test] battle practice: {e.Message}"); }
        }
        // Once per start: a rejoined run counts frames from 0 again.
        if (Args.TryGetValue("netdrop", out var nd) && nd.Split(':') is [var ndf, var nds] && int.TryParse(ndf, out int ndFrame) && ndFrame == frame && !_netDropped)
        {
            _netDropped = true;
            Net.UdpTransport.BlackoutUntil = DateTime.UtcNow.AddSeconds(double.Parse(nds, System.Globalization.CultureInfo.InvariantCulture));
            Plugin.Log.LogInfo($"[test] f{frame} network blackout for {nds} s");
        }
        if (AtList("door", frame))
        {
            // A synced "door": every PC loads the area it is in again (pass the same frame to every instance).
            try
            {
                GameBridge.Levels.LoadLevel(new LevelLoading { levelToLoad = new LevelReference(GameBridge.CurrentLevelId), showTransition = true, removeTransitionWhenDone = true, initializerParams = new GameplayLevelInitializerParams() });
                Plugin.Log.LogInfo($"[test] f{frame} door: loading this area again");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[test] door: {e.Message}"); }
        }
        if (Args.TryGetValue("level", out var lvSpec))
        {
            int colon = lvSpec.IndexOf(':');
            if (colon > 0 && int.TryParse(lvSpec[..colon], out int lf) && lf == frame)
            {
                string guid = lvSpec[(colon + 1)..];
                try
                {
                    var levels = GameBridge.Levels;
                    var lr = new LevelReference(guid);
                    if (levels?.GetLevelDefinition(lr) != null)
                    {
                        levels.LoadLevel(new LevelLoading { levelToLoad = lr, showTransition = true, removeTransitionWhenDone = true, initializerParams = new GameplayLevelInitializerParams() });
                        Plugin.Log.LogInfo($"[test] f{frame} loading level {guid}");
                    }
                    else Plugin.Log.LogWarning($"[test] f{frame} level {guid} not found");
                }
                catch (Exception e) { Plugin.Log.LogWarning($"[test] level {guid}: {e.Message}"); }
            }
        }
        if (AtList("fish", frame))
        {
            try
            {
                var leader = GameBridge.Party?.Leader;
                var user = leader?.GetComponentInChildren<InteractiveObjectUser>();
                var trig = UnityEngine.Object.FindObjectsOfType<FishingTrigger>()
                    .OrderBy(t => leader == null ? 0 : (t.transform.position - leader.transform.position).sqrMagnitude).FirstOrDefault();
                if (trig != null && user != null)
                {
                    trig.OnInteract(user);
                    Plugin.Log.LogInfo($"[test] f{frame} started fishing at {trig.name}");
                }
                else Plugin.Log.LogWarning($"[test] f{frame} fishing trigger missing (trig={trig != null}, user={user != null})");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[test] fish failed: {e.Message}"); }
        }
        if (Shots.Contains(frame))
            ScreenCapture.CaptureScreenshot(Path.Combine(OutDir, $"shot-{InstanceId}-{frame:D6}.png"));
        if (frame == _quitFrame)
        {
            Plugin.Log.LogInfo($"[timing] stats: deferred attacks {TimingCompensation.DeferredAttacks}, attack regrades {TimingCompensation.AttackRegrades}, block checks {TimingCompensation.BlockChecks}, upgrades {TimingCompensation.BlockUpgrades}, downgrades {TimingCompensation.BlockDowngrades}, kept the game's success {TimingCompensation.KeptByGame}, look-ahead wait {Session.Instance.Engine.LookaheadWaitMs:F0} ms");
            Plugin.Log.LogInfo($"[sync] snapshot capture: {StateSnapshot.CaptureCount} taken, avg {StateSnapshot.CaptureMsTotal / Math.Max(1, StateSnapshot.CaptureCount):F2} ms, max {StateSnapshot.CaptureMsMax:F2} ms");
            RngProbe.LogSummary();
            Plugin.Log.LogInfo($"[test] quitting at frame {frame}");
            _stateLog?.Flush();
            SpikeB.Close();
            FastForward.Close();
            Application.Quit();
        }
    }
}
