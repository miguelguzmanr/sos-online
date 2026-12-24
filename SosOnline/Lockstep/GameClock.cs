using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using Il2CppInterop.Runtime;

namespace SosOnline.Lockstep;

/// <summary>
/// One game clock for every PC in a session (finding 8 of the drop-in plan).
///
/// Each PC's <c>Time.time</c> counts from the moment that game started, so the same lockstep frame has a different
/// absolute time on every PC. The game measures durations against absolute times and compares them in float
/// arithmetic, whose rounding depends on the magnitude. A duration of exactly N frames can then end one frame earlier
/// on one PC than on another: the party's dash into a battle (0.1 s anticipation = 6 frames) computed progress
/// 1.0000004 on one PC and 0.9999998 on the other, and the whole battle ran a frame apart from there.
///
/// While a session clock is set, Unity's own time getters (the native icalls, so every caller is covered) read
/// identically on every PC:
/// <list type="bullet">
/// <item><c>time</c>, <c>timeAsDouble</c>: an agreed base on an agreed lockstep frame plus every frame's step since
/// (<see cref="SessionTime"/>). Re-based on each level load's release, which also absorbs frames one PC ran with
/// another time scale before lockstep took over (a title screen paused because its window had no focus).</item>
/// <item><c>fixedTime</c>: the base minus the aligned physics phase, plus whole fixed steps since.</item>
/// <item><c>unscaledTime</c>, <c>unscaledDeltaTime</c>: wall-clock time otherwise. During lockstep, 1/60 s per frame.</item>
/// <item><c>smoothDeltaTime</c>: Unity's average of each PC's own recent frame times. During lockstep, <c>deltaTime</c>
/// (the game times the dash into a battle with it).</item>
/// <item><c>frameCount</c>: <see cref="FrameBase"/> + lockstep frame.</item>
/// </list>
/// The clock is kept after the session ends so time never runs backwards; a new base is only ever set ahead of every
/// PC's clock.
/// </summary>
internal static class GameClock
{
    /// <summary>frameCount on lockstep frame 0. Far above any real frame count, so setting it never goes backwards.</summary>
    public const int FrameBase = 10_000_000;

    /// <summary>Unscaled time per lockstep frame: the fixed step <see cref="Game.GameBridge.LockTime"/> sets.</summary>
    public const float Step = 1f / 60f;

    public static bool Enabled = true;
    public static bool Set { get; private set; }

    private static double _offset;
    private static int _frameOffset;
    // Unscaled time: counted per lockstep frame while one runs (_ticking), local wall-clock time + offset otherwise.
    private static bool _ticking;
    private static double _unscaled, _unscaledOffset;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate float FloatFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate double DoubleFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IntFn();

    private static DoubleFn _timeD, _unscaledD, _realD;

    /// <summary>
    /// realtimeSinceStartup during lockstep: the session's unscaled time plus this constant (the same on every PC), so
    /// it reads identically everywhere and starts above any real value a PC had (under ~14 h of play). It was the
    /// game's wall clock: a PC waiting for the network kept counting it while frames stood still, so real-time waits
    /// (WaitForSecondsRealtime in the battle's turn logic) ended on different frames, and the next actor differed
    /// (tests/battle-turns.sh with lag, f2756, 2026-11-15).
    /// </summary>
    private const double RealShift = 50000;
    private static double _realOffset;

    /// <summary>
    /// timeSinceLevelLoad while a session clock is set: game time since the last base, i.e. since the last level
    /// load's release, which is the same on every PC. Unity counts it from each PC's own load end, about 4 s apart
    /// in a test session (2026-11-15).
    /// </summary>
    private static DoubleFn _levelD;
    private static double _levelStart;

    /// <summary>
    /// fixedTime trails time by whatever physics time a PC skipped before (frames longer than maximumDeltaTime, e.g.
    /// while loading): about 4 s more on one test PC than the other, with the same phase within a frame. Inside a
    /// physics step Unity's time also reads fixedTime, so FixedUpdate code saw times 4 s apart on the two PCs. During
    /// a session both read the synced time minus the shared phase: whole skipped steps are added back
    /// (<see cref="_fixedShift"/>, set with each base).
    /// </summary>
    private static DoubleFn _fixedD;
    private static double _fixedShift;
    private delegate byte BoolFn();
    private static BoolFn _inFixed, _focusedOrig;

    private static bool InFixedStep()
    {
        try { return _inFixed != null && _inFixed() != 0; } catch { return false; }
    }
    private static FloatFn _unscaledDelta, _smoothDelta, _delta;
    private static IntFn _frame;

    /// <summary>
    /// Unity frame whose step <see cref="AlignPhysicsPhase"/> stretched, or -1. Each PC stretches it by its own amount
    /// (its own physics phase), so its deltaTime differed between PCs: 0.0332 s on one and 0.0280 s on the other, and
    /// every walking NPC came out of a load release 1 cm apart (Brisk, playtest 2026-12-03, findings §29). On that
    /// frame every PC reads the usual step instead; the stretch still moves the physics phase.
    /// </summary>
    private static int _stretchedFrame = -1;

    private static float Delta()
    {
        if (_delta == null) return 0;
        float d = _delta();
        if (_stretchedFrame < 0 || d == 0 || InFixedStep()) return d;
        try
        {
            if (_frame() != _stretchedFrame) return d;
            return Step * UnityEngine.Time.timeScale;
        }
        catch { return d; }
    }
    private static readonly List<object> _keepAlive = new();

    public static void Install()
    {
        if (!Enabled) return;
        try
        {
            // The original (trampoline) is only known once the detour is applied: until then, read 0. Any exception
            // thrown in here would crash the game, so the hooks stay trivial.
            var inFixed = IL2CPP.il2cpp_resolve_icall("UnityEngine.Time::get_inFixedTimeStep()");
            if (inFixed != IntPtr.Zero) _inFixed = Marshal.GetDelegateForFunctionPointer<BoolFn>(inFixed);
            _timeD = Detour<DoubleFn>("get_timeAsDouble", Time);
            Detour<FloatFn>("get_time", () => (float)Time());
            _fixedD = Detour<DoubleFn>("get_fixedTimeAsDouble", FixedTime);
            Detour<FloatFn>("get_fixedTime", () => (float)FixedTime());
            _unscaledD = Detour<DoubleFn>("get_unscaledTimeAsDouble", () => _unscaledD == null ? 0 : Unscaled());
            Detour<FloatFn>("get_unscaledTime", () => (float)Unscaled());
            _unscaledDelta = Detour<FloatFn>("get_unscaledDeltaTime", () => _ticking ? Step : _unscaledDelta == null ? 0 : _unscaledDelta());
            // Unity smooths deltaTime over each PC's own frame history; the game uses it for timers (the dash).
            _smoothDelta = Detour<FloatFn>("get_smoothDeltaTime", () => _ticking ? UnityEngine.Time.deltaTime : _smoothDelta == null ? 0 : _smoothDelta());
            _delta = Detour<FloatFn>("get_deltaTime", Delta);
            _frame = Detour<IntFn>("get_frameCount", () => _frame == null ? 0 : _frame() + (Set ? _frameOffset : 0));
            _realD = Detour<DoubleFn>("get_realtimeSinceStartupAsDouble", () => _realD == null ? 0 : Real());
            _levelD = Detour<DoubleFn>("get_timeSinceLevelLoadAsDouble", () => _levelD == null ? 0 : Level());
            Detour<FloatFn>("get_timeSinceLevelLoad", () => (float)Level());
            Detour<FloatFn>("get_realtimeSinceStartup", () => (float)Real());
            // Application.isFocused: the game's saving (among others) waits while the window isn't focused. During
            // lockstep every PC must behave the same whichever window has focus (a save completed only on the PC
            // whose player answered, 2026-11-15).
            var focused = IL2CPP.il2cpp_resolve_icall("UnityEngine.Application::get_isFocused()");
            if (focused != IntPtr.Zero)
            {
                BoolFn replacement = () => InputOverride.Active ? (byte)1 : (_focusedOrig == null ? (byte)1 : _focusedOrig());
                _keepAlive.Add(replacement);
                _keepAlive.Add(INativeDetour.CreateAndApply(focused, replacement, out _focusedOrig));
                _keepAlive.Add(_focusedOrig);
            }
            Plugin.Log.LogInfo("[clock] time getters hooked");
        }
        catch (Exception e)
        {
            Enabled = false;
            Plugin.Log.LogError($"[clock] could not hook the time getters, sessions use each PC's own clock: {e}");
        }
    }

    // Session time, while lockstep ticks. Local time plus an offset read the same to about 1e-14 only: each PC's
    // Unity sums its frame steps onto its own, larger clock, and the rounding depends on the magnitude
    // (45.42000099129975 vs 45.420000991299744 at f1417, 2026-11-16). Every PC's frame step is the same float
    // (captureDeltaTime x timeScale), so the session sums those steps itself, from the base.
    private static double _session, _lastLocal, _fixedSession, _fixedLocal0, _fixedDt;
    private static int _lastFrameSeen = int.MinValue;

    /// <summary>
    /// Adds the steps of the frames since the last call. Only outside a physics step (local time reads fixedTime
    /// inside one). The difference of two local times is the step plus rounding far below a float's precision:
    /// rounding it to float gives the exact step.
    /// </summary>
    private static void Advance()
    {
        int f = _frame();
        if (f == _lastFrameSeen) return;
        double now = _timeD();
        _session += (float)(now - _lastLocal);
        _lastLocal = now;
        _lastFrameSeen = f;
    }

    private static double SessionTime()
    {
        if (InFixedStep()) return SessionFixed();
        Advance();
        return _session;
    }

    private static double SessionFixed() =>
        _fixedDt > 0 ? _fixedSession + Math.Round((_fixedD() - _fixedLocal0) / _fixedDt) * _fixedDt : _fixedD() + _offset + _fixedShift;

    private static double Time() => _timeD == null ? 0 : _ticking ? SessionTime() : _timeD() + (Set ? _offset + (InFixedStep() ? _fixedShift : 0) : 0);

    private static double FixedTime() => _fixedD == null ? 0 : _ticking ? SessionFixed() : _fixedD() + (Set ? _offset + _fixedShift : 0);

    /// <summary>Once per Unity frame (Rewired's Update, outside physics): keeps the step sum unbroken.</summary>
    public static void OnFrame()
    {
        if (_ticking && _timeD != null && _frame != null && !InFixedStep()) Advance();
    }

    private static double Unscaled() => _ticking ? _unscaled : _unscaledD() + (Set ? _unscaledOffset : 0);

    private static double Level() => _ticking && _timeD != null ? Math.Max(0, Time() - _levelStart) : _levelD();

    private static double Real() => _ticking ? _unscaled + RealShift : _realD() + _realOffset;

    private static T Detour<T>(string getter, T replacement) where T : Delegate
    {
        var target = IL2CPP.il2cpp_resolve_icall($"UnityEngine.Time::{getter}()");
        if (target == IntPtr.Zero) throw new InvalidOperationException($"icall Time.{getter} not found");
        _keepAlive.Add(replacement);
        _keepAlive.Add(INativeDetour.CreateAndApply(target, replacement, out T original));
        _keepAlive.Add(original);
        return original;
    }

    /// <summary>This PC's game time now (the session clock if one is set).</summary>
    public static double Now => UnityEngine.Time.timeAsDouble;

    /// <summary>Unity's own game time on this PC, which its native code reads (probes).</summary>
    public static double LocalNow => _timeD == null ? 0 : _timeD();

    /// <summary>
    /// On lockstep frame <paramref name="lockstepFrame"/>, on every PC: from now on game time (scaled and unscaled)
    /// reads <paramref name="timeBase"/> plus the time that passes, and frameCount reads FrameBase + lockstep frame.
    /// </summary>
    public static void SetBase(double timeBase, int lockstepFrame)
    {
        if (!Enabled || _timeD == null) return;
        double before = Now;
        _offset = timeBase - _timeD();
        _unscaled = timeBase;
        _levelStart = timeBase;
        if (_aligning)
        {
            _aligning = false;
            UnityEngine.Time.captureDeltaTime = Step;
        }
        if (_fixedD != null)
        {
            // Whole fixed steps fixedTime trails time by; the rest (the phase) is the same on every PC.
            double dt = UnityEngine.Time.fixedDeltaTime, lag = _timeD() - _fixedD();
            _fixedShift = dt > 0 ? Math.Floor(lag / dt + 1e-6) * dt : 0;
        }
        _frameOffset = FrameBase + lockstepFrame - _frame();
        double phaseNow = _fixedD != null && UnityEngine.Time.fixedDeltaTime > 0 ? Mod(_timeD() - _fixedD(), UnityEngine.Time.fixedDeltaTime) : double.NaN;
        _session = timeBase;
        _lastLocal = _timeD();
        _lastFrameSeen = _frame();
        // The phase is aligned before each load release (the same on every PC to well within 1e-5 s).
        _fixedDt = double.IsNaN(phaseNow) ? 0 : UnityEngine.Time.fixedDeltaTime;
        _fixedLocal0 = _fixedD != null ? _fixedD() : 0;
        _fixedSession = double.IsNaN(phaseNow) ? 0 : timeBase - Math.Round(phaseNow, 5);
        Set = true;
        _ticking = true;
        Plugin.Log.LogInfo($"[clock] f{lockstepFrame}: game time {before:F3} -> {timeBase:F3}, physics phase {phaseNow:F5}");
    }

    /// <summary>
    /// Physics runs every fixedDeltaTime (0.02 s) against 1/60 s frames, so one frame in six gets no physics step;
    /// which one depends on the phase between time and fixedTime. Boundaries are 1/300 s apart, and two PCs' phases
    /// were ~0.001 s apart: about one session in three the PCs stepped physics on different frames and battles split
    /// (tests/battle-turns.sh, 2026-11-15). On the frame before each load release (the game is held in loading),
    /// every PC stretches that one frame so its phase lands on <see cref="TargetPhase"/>, midway between boundaries.
    /// </summary>
    private const double TargetPhase = 0.005;
    private static bool _aligning;
    private static int _alignTicks;

    /// <summary>Call on the frame before a load release: the next frame's step brings the physics phase to target.</summary>
    public static void AlignPhysicsPhase()
    {
        if (!Enabled || _timeD == null || _fixedD == null) return;
        try
        {
            ReleaseScale(); // the release's stretched frame is the first to move game time again
            double dt = UnityEngine.Time.fixedDeltaTime;
            float scale = UnityEngine.Time.timeScale;
            if (dt <= 0 || scale <= 0) { Plugin.Log.LogWarning($"[clock] physics phase not aligned (time scale {scale})"); return; }
            double phase = Mod(_timeD() - _fixedD(), dt);
            // Game time advances captureDeltaTime * timeScale: pick the step whose scaled length lands on the target.
            double extra = Mod(TargetPhase - phase - Step * scale, dt);
            UnityEngine.Time.captureDeltaTime = (float)(Step + extra / scale);
            _stretchedFrame = _frame != null ? _frame() + 1 : -1;
            _aligning = true;
            _alignTicks = 0;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[clock] physics phase not aligned: {e.Message}"); }
    }

    private static double Mod(double x, double m) => ((x % m) + m) % m;

    /// <summary>
    /// Frame step while a level load is held: next to nothing, but not 0 (a capture step of 0 turns the fixed step
    /// off). Scaled game time stands fully still on top of it (<see cref="HoldForLoad"/>).
    /// </summary>
    private const float HoldStep = 0.0001f;
    private static bool _holding, _scaleHeld;
    private static float _heldScale = 1f;

    /// <summary>
    /// A level's scenes loaded on this PC (<see cref="LoadBarrier.Install"/>), or its load reached its end, and the
    /// load waits for the release frame: game time stands still until the frame before it. The level's objects
    /// already run, and each PC holds a different number of frames (its own loading speed, and the slowest loader
    /// decides the release): NPC patrols walked 14 frames longer on one PC than the other, which split every NPC on
    /// Mountain Trail (2026-11-26). A replaying joiner holds far longer than the live PCs did.
    /// The time scale is 0 meanwhile, so scaled time doesn't move at all: with only the small step, the boulder goats'
    /// animators still ended the hold 0.001 of a cycle apart (9 frames x 0.0001 s, 2026-11-27).
    /// </summary>
    /// <returns>True if time was running and is held from now on.</returns>
    public static bool HoldForLoad()
    {
        if (!Enabled || _holding || _loadTimeFreed) return false;
        try
        {
            UnityEngine.Time.captureDeltaTime = HoldStep;
            _holding = true;
            _heldScale = UnityEngine.Time.timeScale;
            if (_heldScale > 0) { UnityEngine.Time.timeScale = 0f; _scaleHeld = true; }
            return true;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[clock] time not held: {e.Message}"); return false; }
    }

    /// <summary>Game time runs again at the time scale it had before the hold (the frame before a release, or the end).</summary>
    private static void ReleaseScale()
    {
        if (!_scaleHeld) return;
        _scaleHeld = false;
        try { if (UnityEngine.Time.timeScale == 0f) UnityEngine.Time.timeScale = _heldScale; } catch { }
    }

    /// <summary>The held load was released (or dropped): frames take their usual step again.</summary>
    public static void EndLoadHold()
    {
        if (!_holding) return;
        _holding = false;
        ReleaseScale();
        if (_aligning) return; // the stretched step is already set; SetBase restores Step
        try { UnityEngine.Time.captureDeltaTime = Step; } catch { }
    }

    /// <summary>Lockstep applied a frame (every PC, once per frame).</summary>
    public static void Tick(int frame)
    {
        // The stretched step lasts one frame; restored by SetBase, or here if no release followed.
        if (_aligning && ++_alignTicks > 1) { _aligning = false; UnityEngine.Time.captureDeltaTime = Step; }
        if (_ticking) _unscaled += Step;
        WatchLoad(frame);
    }

    /// <summary>Frames a level load may hold game time, counted from the frame it started.</summary>
    public const int LoadTimeLimit = 600;
    private static int _loadStart = -1;
    private static bool _loadTimeFreed;

    /// <summary>
    /// Some level loads only reach their end once game time has passed: the Mines from the autosave by the entrance,
    /// and the cutscene after Malkomud, waited about 0.1 s of game time, so with time held they never ended and every
    /// PC sat on the loading screen (2026-12-02). A load still going <see cref="LoadTimeLimit"/> frames after it
    /// started lets game time run, at the usual step, until its release. Every PC starts a load on the same lockstep
    /// frame (synced input), so every PC lets time run on the same frame and the PCs stay alike; a PC whose scenes
    /// load only after that frame no longer holds time for this load.
    /// </summary>
    private static void WatchLoad(int frame)
    {
        bool loading;
        try { loading = SosOnline.Game.GameBridge.LoadingLevel; } catch { loading = false; }
        _replayWait = 0;
        if (!loading) { _loadStart = -1; _loadTimeFreed = false; return; }
        if (_loadStart < 0) _loadStart = frame;
        if (_loadTimeFreed || frame - _loadStart < LoadTimeLimit) return;
        FreeLoadTime($"f{frame}: the level load from f{_loadStart}");
    }

    private static int _replayWait;

    /// <summary>
    /// The same limit for a joiner whose replay holds its first frame until the area has loaded (once per Unity frame):
    /// no lockstep frame runs, so <see cref="WatchLoad"/> never counts and these loads kept the joiner on the loading
    /// screen for good (findings §37). The replay waits at the usual 60 fps, so the limit is the same 10 s.
    /// </summary>
    public static void WatchReplayLoad()
    {
        if (_replayWait == 0) _loadTimeFreed = false; // a load left behind by the run this PC fell out of
        if (++_replayWait != LoadTimeLimit) return;
        FreeLoadTime("the replay's area load");
    }

    private static void FreeLoadTime(string load)
    {
        _loadTimeFreed = true;
        Plugin.Log.LogWarning($"[clock] {load} hasn't ended; game time runs until its release");
        if (!_holding) return;
        ReleaseScale();
        if (!_aligning) try { UnityEngine.Time.captureDeltaTime = Step; } catch { }
    }

    /// <summary>Lockstep stopped: unscaled time follows the wall clock again, from where the session clock is.</summary>
    public static void Stop()
    {
        if (!_ticking || _unscaledD == null) return;
        // Time carries on from the session's value, on the local clock again.
        if (_timeD != null && !InFixedStep()) { Advance(); _offset = _session - _timeD(); }
        _ticking = false;
        _unscaledOffset = _unscaled - _unscaledD();
        if (_realD != null) _realOffset = _unscaled + RealShift - _realD(); // carry on from the session's value
    }

    /// <summary>
    /// Host: a base for a frame <paramref name="framesAhead"/> frames from now, when every PC's clock already agrees
    /// to within a few frames (a level load's release): a quarter second ahead of this PC's clock then.
    /// </summary>
    public static double BaseIn(int framesAhead) => Math.Round(Now + framesAhead * (double)Step + 0.25, 2);

    /// <summary>A base every PC can move to without going back in time: whole seconds, two ahead of the latest clock.</summary>
    public static double NextBase(double latestClock) => Math.Ceiling(Math.Max(latestClock, Now)) + 2;
}
