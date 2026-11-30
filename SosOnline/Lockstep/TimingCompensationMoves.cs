using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Rewired;
using SosOnline.Net;
using UnityEngine;

namespace SosOnline.Lockstep;

/// <summary>
/// Input-delay compensation for base-game combat moves that time inputs outside <see cref="TimedAttackHandler"/>,
/// <see cref="PlayerCombatActor.GetBlockResult"/>, and <see cref="TimeQTEHandler"/>:
///  - Moonerang &amp; Soonrang (<c>DeflectMoonrangState.GetQTEResult</c>)
///  - Sunball &amp; Solar Rain (<c>SunboyShootQTESunballState.UpdateCharging</c>)
///  - Resh'an Basic Attack (<c>ReshanBasicAttack.LateUpdate</c>)
///  - Potion Kick (<c>PotionKick.UpdateKicks</c> / <c>ProcessOutdatedPotions</c>)
///  - Super Solstice Strike (<c>SuperSolsticeStrike._ThrowProjectilesCoroutine_d__34.MoveNext</c>)
///
/// Every hook looks ahead into already-captured lockstep inputs only on discrete decision/expiry frames so normal
/// frames incur zero <see cref="LockstepEngine.Peek"/> overhead, and every peer runs the same deterministic logic.
/// </summary>
internal static class TimingCompensationMoves
{
    private static LockstepEngine Engine => Session.Instance.Engine;
    private static bool Active => TimingCompensation.Active;

    public static int MoonerangUpgrades, SunballUpgrades, ReshanUpgrades, PotionKickUpgrades, SuperSolsticeShots;

    private sealed class MoonSim
    {
        public bool Deflecting;
        public float EndTime;
        public float NextValidTime;
        public int PressApplied = -1;
        public int PressOrigin = -1;
        public bool UsedForCatch;

        public void Reset(float time)
        {
            Deflecting = false;
            EndTime = 0f;
            NextValidTime = time;
            PressApplied = -1;
            PressOrigin = -1;
            UsedForCatch = false;
        }
    }

    // Moonerang: per-cast origin-time deflect simulation across catches, plus grades for TimingMeterMoves.
    private static IntPtr _moonStatePtr;
    private static int _moonSimOrigin = -1;
    private static readonly MoonSim[] _moonSims = { new(), new(), new() };
    private static List<UI.TimingMeter.Grade> _moonMeterGrades;

    // Sunball: applied frame each Sunball level was reached + upgraded release for TimingMeterMoves.
    private static readonly Dictionary<int, int> _sunballLevelFrame = new();
    private static (int number, int originFrame)? _sunballMeterRelease;

    // Potion Kick: applied frames each kickable potion was within validKickMaxPotionDistance.
    private static readonly Dictionary<IntPtr, List<int>> _potionInRangeFrames = new();

    // Super Solstice Strike: per-coroutine tracking for tail-end input look-ahead when jumpProgress crosses endShootJumpProgress.
    private static IntPtr _solsticePtr;
    private static int _solsticeLastInWindowFrame = -1;
    private static bool _solsticeTailHandled;

    public static void Reset()
    {
        _moonStatePtr = IntPtr.Zero;
        _moonSimOrigin = -1;
        for (int i = 0; i < _moonSims.Length; i++) _moonSims[i].Reset(0f);
        _moonMeterGrades = null;
        _sunballLevelFrame.Clear();
        _sunballMeterRelease = null;
        _potionInRangeFrames.Clear();
        _solsticePtr = IntPtr.Zero;
        _solsticeLastInWindowFrame = -1;
        _solsticeTailHandled = false;
    }

    /// <summary>Returns the per-player grades from the Moonerang catch graded last, for the timing meter.</summary>
    public static List<UI.TimingMeter.Grade> ConsumeMoonerangMeterGrades()
    {
        var g = _moonMeterGrades;
        _moonMeterGrades = null;
        return g;
    }

    /// <summary>Returns the true release origin for a Sunball throw rescued by look-ahead, for the timing meter.</summary>
    public static bool ConsumeSunballMeterRelease(out int number, out int originFrame)
    {
        if (_sunballMeterRelease is { } r)
        {
            number = r.number;
            originFrame = r.originFrame;
            _sunballMeterRelease = null;
            return true;
        }
        number = -1;
        originFrame = -1;
        return false;
    }

    private static readonly bool MoonTrace = TestHarness.TraceEnabled;

    public static void Install(Harmony harmony)
    {
        Patch(harmony, typeof(DeflectMoonrangState), nameof(DeflectMoonrangState.StateEnter), null, nameof(MoonerangEnterPostfix));
        if (MoonTrace)
        {
            Patch(harmony, typeof(DeflectMoonrangState), nameof(DeflectMoonrangState.OnDeflectInput), nameof(MoonerangInputTracePrefix), null);
            Patch(harmony, typeof(DeflectMoonrangState), nameof(DeflectMoonrangState.StateExecute), nameof(MoonerangExecTracePrefix), null);
        }
        Patch(harmony, typeof(DeflectMoonrangState), nameof(DeflectMoonrangState.GetQTEResult), null, nameof(MoonerangResultPostfix));
        Patch(harmony, typeof(MoonrangSpecialMove), nameof(MoonrangSpecialMove.DeflectProjectile), null, nameof(MoonerangDeflectPostfix));
        Patch(harmony, typeof(SunboyShootQTESunballState), nameof(SunboyShootQTESunballState.SpawnSunball), null, nameof(SunballSpawnPostfix));
        Patch(harmony, typeof(SunballProjectile), nameof(SunballProjectile.SetLevel), null, nameof(SunballLevelPostfix));
        Patch(harmony, typeof(SunboyShootQTESunballState), nameof(SunboyShootQTESunballState.UpdateCharging), nameof(SunballUpdateChargingPrefix), null);
        Patch(harmony, typeof(ReshanBasicAttack), nameof(ReshanBasicAttack.LateUpdate), nameof(ReshanLateUpdatePrefix), null);
        Patch(harmony, typeof(PotionKick), nameof(PotionKick.UpdateKicks), nameof(PotionKickUpdatePrefix), null);
        Patch(harmony, typeof(PotionKick), nameof(PotionKick.ProcessOutdatedPotions), nameof(PotionKickOutdatedPrefix), null);
        Patch(harmony, typeof(PotionKick), nameof(PotionKick.KickPotion), nameof(PotionKickKickPrefix), null);

        var solsticeCoroutine = typeof(SuperSolsticeStrike)
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(t => t.Name.StartsWith("_ThrowProjectilesCoroutine_d__", StringComparison.Ordinal));
        if (solsticeCoroutine != null)
            Patch(harmony, solsticeCoroutine, "MoveNext", nameof(SuperSolsticeMoveNextPrefix), null);
        else
            Plugin.Log.LogWarning("[timing] SuperSolsticeStrike throw coroutine type not found");
    }

    private static void Patch(Harmony harmony, Type type, string method, string prefix, string postfix)
    {
        var target = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .FirstOrDefault(m => m.Name == method);
        if (target == null) { Plugin.Log.LogWarning($"[timing] {type.Name}.{method} not found"); return; }
        if (NativeCode.IsFolded(target)) { Plugin.Log.LogWarning($"[timing] {type.Name}.{method} is folded with other methods; not compensated"); return; }
        HarmonyMethod Get(string name) => name == null ? null : new HarmonyMethod(typeof(TimingCompensationMoves).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
        harmony.Patch(target, prefix: Get(prefix), postfix: Get(postfix));
    }

    // ---------------------------------------------------------------- Moonerang & Soonrang

    private static void MoonerangEnterPostfix(DeflectMoonrangState __instance)
    {
        if (!NativeCode.Is<DeflectMoonrangState>(__instance)) return;
        _moonStatePtr = __instance.Pointer;
        _moonSimOrigin = Engine.Running ? Engine.AppliedFrame : -1;
        float t = Engine.Running && _moonSimOrigin >= 0 ? Engine.TimeAt(_moonSimOrigin) : Time.time;
        if (float.IsNaN(t)) t = Time.time;
        for (int i = 0; i < _moonSims.Length; i++) _moonSims[i].Reset(t);
        if (MoonTrace)
            Plugin.Log.LogInfo($"[moontrace] f{UI.TimingMeter.Now} StateEnter t={Time.time:R} dur={__instance.GetDeflectDuration():R} (rawWin={__instance.deflectWindowDuration:R}) cd={__instance.deflectCooldown:R} nextValid={__instance.nextDeflectValidTime:R} coopRed={__instance.coopTimedHitWindowMultiplierReductionPerHit:R} extras={__instance.additionalPlayersDeflection?.Count ?? 0}");
    }

    private static void MoonerangInputTracePrefix(DeflectMoonrangState __instance)
    {
        if (!MoonTrace || !NativeCode.Is<DeflectMoonrangState>(__instance)) return;
        Plugin.Log.LogInfo($"[moontrace] f{UI.TimingMeter.Now} OnDeflectInput t={Time.time:R} dur={__instance.GetDeflectDuration():R} cd={__instance.deflectCooldown:R} prevNextValid={__instance.nextDeflectValidTime:R} deflectCount={__instance.deflectCount}");
    }

    private static void MoonerangExecTracePrefix(DeflectMoonrangState __instance)
    {
        if (!MoonTrace || !NativeCode.Is<DeflectMoonrangState>(__instance)) return;
        if (__instance.deflecting && Time.time >= __instance.deflectEndTime)
            Plugin.Log.LogInfo($"[moontrace] f{UI.TimingMeter.Now} StateExecute expiring t={Time.time:R} >= end={__instance.deflectEndTime:R} (nextValid={__instance.nextDeflectValidTime:R})");
    }

    private static void MoonerangResultPostfix(DeflectMoonrangState __instance, TeamQTEResult __0)
    {
        if (__0 == null || !NativeCode.Is<DeflectMoonrangState>(__instance)) return;
        if (MoonTrace)
            Plugin.Log.LogInfo($"[moontrace] f{UI.TimingMeter.Now} GetQTEResult t={Time.time:R} deflecting={__instance.deflecting} end={__instance.deflectEndTime:R} nextValid={__instance.nextDeflectValidTime:R} gameSuccess={__0.HasSuccess()} count={__instance.deflectCount}");
        HashSet<int> allowed = null;
        try { allowed = TeamTiming.ForAttack(); }
        catch (Exception e) { Plugin.Log.LogError($"[timing] team timing (moonerang) failed: {e}"); }

        if (!Active)
        {
            if (allowed != null) TimingCompensation.Limit(__0, allowed, "moonerang");
            _moonMeterGrades = UI.TimingMeter.Grades(__0, allowed);
            return;
        }

        try
        {
            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;

            var entries = new List<(Player player, int channel, int slot, float cooldown)>();
            var mainPlayer = __instance.combatActor?.Player;
            if (mainPlayer != null)
            {
                int ch = InputOverride.ChannelOf(mainPlayer);
                if (ch >= 0 && ch < _moonSims.Length)
                    entries.Add((mainPlayer, ch, Game.GameBridge.SlotOf(mainPlayer), __instance.deflectCooldown));
            }
            var extras = __instance.additionalPlayersDeflection;
            if (extras != null)
            {
                for (int i = 0; i < extras.Count; i++)
                {
                    var ex = extras[i];
                    var p = ex?.Player;
                    if (p == null) continue;
                    int ch = InputOverride.ChannelOf(p);
                    if (ch >= 0 && ch < _moonSims.Length && !entries.Any(x => x.player.id == p.id))
                        entries.Add((p, ch, Game.GameBridge.SlotOf(p), ex.deflectCooldown));
                }
            }
            if (entries.Count == 0) return;

            int hit = Engine.AppliedFrame;
            // OnProjectileReachedPlayer runs before StateExecute on frame `hit`, so offline (delay 0)
            // the deflect state reflects frames through `hit - 1`.
            int evalFrame = hit - 1;
            if (_moonStatePtr != __instance.Pointer || _moonSimOrigin < 0)
            {
                _moonStatePtr = __instance.Pointer;
                _moonSimOrigin = Math.Max(Engine.StartFrame, hit - 60);
                float tInit = Engine.TimeAt(_moonSimOrigin);
                if (float.IsNaN(tInit)) tInit = Time.time;
                for (int i = 0; i < _moonSims.Length; i++) _moonSims[i].Reset(tInit);
            }

            float duration = __instance.GetDeflectDuration();
            int maxFrame = Engine.MaxPeekFrame;
            int minApplied = Math.Max(Engine.StartFrame, Math.Max(_moonSimOrigin + 1, hit - LockstepEngine.HistoryFrames + 2));

            // Gather all ButtonDown presses in (_moonSimOrigin .. evalFrame] before mutating simulation state,
            // so a broken session (Peek == null on an in-flight frame) bails out cleanly.
            var pressesByChannel = new Dictionary<int, Dictionary<int, int>>(entries.Count);
            foreach (var (_, channel, _, _) in entries)
            {
                var map = new Dictionary<int, int>();
                for (int applied = minApplied; applied <= maxFrame; applied++)
                {
                    var snap = Engine.Peek(applied, channel);
                    if (snap == null)
                    {
                        if (applied > hit) return; // session broke while awaiting in-flight frame
                        continue;
                    }
                    if ((snap.Bits[interact] & ActionBits.ButtonDown) == 0) continue;
                    int orig = Engine.OriginOf(applied);
                    if (orig > _moonSimOrigin && orig <= evalFrame && !map.ContainsKey(orig))
                        map[orig] = applied;
                }
                pressesByChannel[channel] = map;
            }

            int simFrom = _moonSimOrigin + 1;
            foreach (var (player, channel, slot, cooldown) in entries)
            {
                var sim = _moonSims[channel];
                var presses = pressesByChannel[channel];
                for (int orig = simFrom; orig <= evalFrame; orig++)
                {
                    float t = Engine.TimeAt(orig);
                    if (float.IsNaN(t)) continue;
                    if (sim.Deflecting)
                    {
                        if (t >= sim.EndTime) sim.Deflecting = false;
                    }
                    else if (t >= sim.NextValidTime && presses.TryGetValue(orig, out int applied))
                    {
                        sim.Deflecting = true;
                        sim.EndTime = t + duration;
                        sim.NextValidTime = t + duration + cooldown;
                        sim.PressApplied = applied;
                        sim.PressOrigin = orig;
                        sim.UsedForCatch = false;
                    }
                }

                if (allowed != null && !allowed.Contains(slot)) continue;

                bool success = sim.Deflecting && !sim.UsedForCatch;
                if (success)
                {
                    sim.UsedForCatch = true;
                    if (sim.PressApplied > hit)
                    {
                        Engine.Consume(sim.PressApplied, channel, interact);
                        UI.TimingMeter.Press(UI.TimingMeter.NumberOf(player), sim.PressOrigin);
                    }
                }

                var existing = __0.GetResultForPlayer(player);
                bool gameSaid = existing != null && existing.owner != null && existing.IsSuccess();
                if (success == gameSaid) continue;

                var verdict = success ? EQTEResult.SuccessBeforeEvent : EQTEResult.FailDidNoPress;
                TimingCompensation.SetResult(__0, player, verdict);
                if (success) MoonerangUpgrades++;
                Plugin.Log.LogInfo($"[timing] moonerang f{hit} player {player.id}: game={(gameSaid ? "success" : "fail")} → {verdict} (press f{sim.PressApplied}, origin f{sim.PressOrigin})");
            }
            if (evalFrame > _moonSimOrigin) _moonSimOrigin = evalFrame;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] moonerang compensation failed: {e}");
        }
        finally
        {
            if (allowed != null) TimingCompensation.Limit(__0, allowed, "moonerang");
            _moonMeterGrades = UI.TimingMeter.Grades(__0, allowed);
        }
    }

    /// <summary>
    /// Mirrors <c>DeflectMoonrangState.OnDeflectProjectile</c> and <c>MoonrangSpecialMove.ResetDeflectStates</c>
    /// after a successful catch or free hit: resets the main player's cooldown to <c>t(hit)</c> and activates their
    /// brief 0.1 s catch state if they weren't already deflecting (marked used so it doesn't count as a new press).
    /// </summary>
    private static void MoonerangDeflectPostfix(MoonrangSpecialMove __instance)
    {
        if (!Active || !NativeCode.Is<MoonrangSpecialMove>(__instance)) return;
        try
        {
            var deflectState = __instance.moongirl?.stateMachine?.GetState<DeflectMoonrangState>();
            if (deflectState == null || deflectState.Pointer != _moonStatePtr) return;
            var mainPlayer = deflectState.combatActor?.Player;
            if (mainPlayer == null) return;
            int ch = InputOverride.ChannelOf(mainPlayer);
            if (ch < 0 || ch >= _moonSims.Length) return;
            float tHit = Engine.TimeAt(Engine.AppliedFrame);
            if (float.IsNaN(tHit)) return;
            var sim = _moonSims[ch];
            sim.NextValidTime = tHit;
            if (!sim.Deflecting)
            {
                sim.Deflecting = true;
                sim.EndTime = tHit + 0.1f;
                sim.UsedForCatch = true;
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[timing] moonerang deflect sync: {e.Message}"); }
    }

    // ---------------------------------------------------------------- Sunball & Solar Rain

    private static void SunballSpawnPostfix()
    {
        _sunballLevelFrame.Clear();
        _sunballMeterRelease = null;
        if (Engine.Running && Engine.AppliedFrame >= 0)
            _sunballLevelFrame[1] = Engine.AppliedFrame;
    }

    private static void SunballLevelPostfix(SunballProjectile __instance, int __0)
    {
        if (!NativeCode.Is<SunballProjectile>(__instance)) return;
        if (Engine.Running && Engine.AppliedFrame >= 0 && !_sunballLevelFrame.ContainsKey(__0))
            _sunballLevelFrame[__0] = Engine.AppliedFrame;
    }

    private static void SunballUpdateChargingPrefix(SunboyShootQTESunballState __instance)
    {
        if (!Active || !NativeCode.Is<SunboyShootQTESunballState>(__instance)) return;
        try
        {
            if (__instance.shotStarted || __instance.shootOnNextChargeStep) return;
            var ball = __instance.sunballProjectileInstance;
            int maxLevel = __instance.sunballMaxLevel;
            if (ball == null || ball.level != maxLevel) return;
            // Only look ahead on the exact frame the max-level charge window is about to expire and shrink the ball.
            if (__instance.currentChargeStepDuration - Time.deltaTime > 0f) return;

            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;

            var allowed = TeamTiming.ForAttack();
            int now = Engine.AppliedFrame;
            int maxFrame = Engine.MaxPeekFrame;
            int fullFrame = _sunballLevelFrame.TryGetValue(maxLevel, out int ff) ? ff : Math.Max(Engine.StartFrame, now - 63);

            // Main player (Zale / caster).
            var mainPlayer = __instance.sunboy?.Player;
            if (mainPlayer != null && !__instance.playerInputDone && !__instance.playerQTEResult.IsSuccess())
            {
                int slot = Game.GameBridge.SlotOf(mainPlayer);
                int channel = InputOverride.ChannelOf(mainPlayer);
                if (channel >= 0 && (allowed == null || allowed.Contains(slot)))
                {
                    if (FindInFlightRelease(channel, interact, now, maxFrame, fullFrame, out int usedFrame, out int origin))
                    {
                        __instance.playerQTEResult = new QTEResult(mainPlayer, EQTEResult.SuccessPerfect);
                        __instance.playerInputDone = true;
                        _sunballMeterRelease = (UI.TimingMeter.NumberOf(mainPlayer), origin);
                        SunballUpgrades++;
                        Plugin.Log.LogInfo($"[timing] sunball f{now} player {mainPlayer.id}: rescued max-level release (applied f{usedFrame}, origin f{origin}, full f{fullFrame})");
                    }
                }
            }

            // Additional co-op players.
            var extras = __instance.additionalPlayers;
            var states = __instance.additionalPlayersQTEState;
            if (extras != null && states != null)
            {
                int count = Math.Min(extras.Count, states.Count);
                for (int i = 0; i < count; i++)
                {
                    var p = extras[i];
                    if (p == null) continue;
                    var st = states[i];
                    if (st.done || TimingCompensation.IsSuccess(st.result) || !st.buttonPressed) continue;
                    int slot = Game.GameBridge.SlotOf(p);
                    int channel = InputOverride.ChannelOf(p);
                    if (channel < 0 || (allowed != null && !allowed.Contains(slot))) continue;

                    if (FindInFlightRelease(channel, interact, now, maxFrame, fullFrame, out int usedFrame, out int origin))
                    {
                        st.buttonPressed = false;
                        st.buttonReleased = true;
                        st.result = EQTEResult.SuccessPerfect;
                        st.done = true;
                        states[i] = st;
                        SunballUpgrades++;
                        Plugin.Log.LogInfo($"[timing] sunball f{now} extra player {p.id}: rescued max-level release (applied f{usedFrame}, origin f{origin}, full f{fullFrame})");
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] sunball compensation failed: {e}");
        }
    }

    private static bool FindInFlightRelease(int channel, int interact, int now, int maxFrame, int fullFrame, out int usedFrame, out int origin)
    {
        usedFrame = -1;
        origin = -1;
        for (int applied = now; applied <= maxFrame; applied++)
        {
            var snap = Engine.Peek(applied, channel);
            if (snap == null) return false;
            if ((snap.Bits[interact] & ActionBits.Button) != 0) continue;
            int orig = Engine.OriginOf(applied);
            if (orig >= fullFrame && orig <= now)
            {
                usedFrame = applied;
                origin = orig;
                return true;
            }
            return false;
        }
        return false;
    }

    // ---------------------------------------------------------------- Resh'an Basic Attack

    private static void ReshanLateUpdatePrefix(ReshanBasicAttack __instance)
    {
        if (!Active || !NativeCode.Is<ReshanBasicAttack>(__instance)) return;
        try
        {
            // Only look ahead on the exact frame the timed-hit window closes.
            if (__instance.successWindowDone || !__instance.successWindowStarted) return;
            if (__instance.WouldThrowingNowBeATimedHit()) return;

            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;

            var allowed = TeamTiming.ForAttack();
            int now = Engine.AppliedFrame;
            int maxFrame = Engine.MaxPeekFrame;
            float seqDur = __instance.directPotionSequenceDuration;
            float lobHitTime = __instance.lobPotionHitTime;
            float threshold = __instance.timeHitThreshold;

            // Main player (Resh'an).
            var mainPlayer = __instance.reshanActor?.Player ?? __instance.mainActor?.TryCast<PlayerCombatActor>()?.Player;
            if (mainPlayer != null && __instance.canThrowDirectPotion && !__instance.directPotionThrown)
            {
                int slot = Game.GameBridge.SlotOf(mainPlayer);
                int channel = InputOverride.ChannelOf(mainPlayer);
                if (channel >= 0 && (allowed == null || allowed.Contains(slot)))
                {
                    if (FindReshanInFlightPress(channel, interact, now, maxFrame, seqDur, lobHitTime, threshold, out int usedFrame, out int origin))
                    {
                        if (usedFrame > now) Engine.Consume(usedFrame, channel, interact);
                        __instance.playerQTEResult = new QTEResult(mainPlayer, EQTEResult.SuccessPerfect);
                        // Throw now (sets directPotionThrown = true) so LateUpdate doesn't overwrite playerQTEResult with FailTooEarly.
                        __instance.ThrowDirectPotion();
                        ReshanUpgrades++;
                        Plugin.Log.LogInfo($"[timing] reshan f{now} player {mainPlayer.id}: rescued timed hit (press f{usedFrame}, origin f{origin})");
                    }
                }
            }

            // Additional co-op players.
            var extras = __instance.additionalPlayers;
            var states = __instance.additionalPlayersQTEState;
            if (extras != null && states != null)
            {
                int count = Math.Min(extras.Count, states.Count);
                for (int i = 0; i < count; i++)
                {
                    var p = extras[i];
                    if (p == null) continue;
                    var st = states[i];
                    if (st.buttonPressed || TimingCompensation.IsSuccess(st.result)) continue;
                    int slot = Game.GameBridge.SlotOf(p);
                    int channel = InputOverride.ChannelOf(p);
                    if (channel < 0 || (allowed != null && !allowed.Contains(slot))) continue;

                    if (FindReshanInFlightPress(channel, interact, now, maxFrame, seqDur, lobHitTime, threshold, out int usedFrame, out int origin))
                    {
                        if (usedFrame > now) Engine.Consume(usedFrame, channel, interact);
                        st.buttonPressed = true;
                        st.result = EQTEResult.SuccessPerfect;
                        states[i] = st;
                        ReshanUpgrades++;
                        Plugin.Log.LogInfo($"[timing] reshan f{now} extra player {p.id}: rescued timed hit (press f{usedFrame}, origin f{origin})");
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] reshan compensation failed: {e}");
        }
    }

    private static bool FindReshanInFlightPress(int channel, int interact, int now, int maxFrame, float seqDur, float lobHitTime, float threshold, out int usedFrame, out int origin)
    {
        usedFrame = -1;
        origin = -1;
        for (int applied = now; applied <= maxFrame; applied++)
        {
            var snap = Engine.Peek(applied, channel);
            if (snap == null) return false;
            if ((snap.Bits[interact] & ActionBits.ButtonDown) == 0) continue;
            int orig = Engine.OriginOf(applied);
            float tOrigin = Engine.TimeAt(orig);
            if (float.IsNaN(tOrigin)) continue;
            if (Math.Abs((tOrigin + seqDur) - lobHitTime) < threshold)
            {
                usedFrame = applied;
                origin = orig;
                return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------- Potion Kick

    private static void PotionKickUpdatePrefix(PotionKick __instance)
    {
        if (!Active || !NativeCode.Is<PotionKick>(__instance)) return;
        try
        {
            var kickable = __instance.kickablePotions;
            if (kickable == null || kickable.Count == 0)
            {
                if (_potionInRangeFrames.Count > 0) _potionInRangeFrames.Clear();
                return;
            }
            var impactPos = __instance.kickImpactPosition;
            float maxDist = __instance.validKickMaxPotionDistance;
            int now = Engine.AppliedFrame;
            for (int i = 0; i < kickable.Count; i++)
            {
                var p = kickable[i];
                if (p == null) continue;
                if (Vector3.Distance(p.transform.position, impactPos) <= maxDist)
                {
                    if (!_potionInRangeFrames.TryGetValue(p.Pointer, out var list))
                        _potionInRangeFrames[p.Pointer] = list = new List<int>(16);
                    if (list.Count == 0 || list[^1] != now) list.Add(now);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] potion kick tracking failed: {e}");
        }
    }

    private static void PotionKickOutdatedPrefix(PotionKick __instance)
    {
        if (!Active || !NativeCode.Is<PotionKick>(__instance)) return;
        try
        {
            var kickable = __instance.kickablePotions;
            if (kickable == null || kickable.Count == 0) return;

            var impactPos = __instance.kickImpactPosition;
            float maxDist = __instance.validKickMaxPotionDistance;
            var outdated = new List<Projectile>();
            for (int i = 0; i < kickable.Count; i++)
            {
                var p = kickable[i];
                if (p == null) continue;
                var pos = p.transform.position;
                if (Vector3.Distance(pos, impactPos) > maxDist && !__instance.HasAPlayerKickedPotion(p) && pos.y < impactPos.y)
                    outdated.Add(p);
            }
            if (outdated.Count == 0) return;

            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;

            var players = CollectPotionKickPlayers(__instance);
            if (players.Count == 0) return;

            float kickDur = __instance.seraiKickState != null ? __instance.seraiKickState.GetKickDuration() : 0.133f;
            int now = Engine.AppliedFrame;
            int maxFrame = Engine.MaxPeekFrame;
            bool rescuedAny = false;

            foreach (var potion in outdated)
            {
                if (RescuePotionPlayers(__instance, potion, players, interact, kickDur, now, maxFrame, "outdated"))
                    rescuedAny = true;
                _potionInRangeFrames.Remove(potion.Pointer);
            }

            if (rescuedAny)
            {
                __instance.seraiKickState?.PlayKickAnim();
                __instance.ProcessSuccessfulKicks();
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] potion kick compensation failed: {e}");
        }
    }

    /// <summary>
    /// When one player kicks a potion, it launches toward the enemy immediately and leaves kick range before other
    /// co-op players' in-flight presses arrive. Rescue those in-flight presses so co-op players still earn the team bonus.
    /// </summary>
    private static void PotionKickKickPrefix(PotionKick __instance, Projectile __0)
    {
        if (!Active || !NativeCode.Is<PotionKick>(__instance) || __0 == null) return;
        try
        {
            if (__instance.kickedPotions != null && __instance.kickedPotions.Contains(__0)) return;
            if (!_potionInRangeFrames.ContainsKey(__0.Pointer)) return;

            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;
            var players = CollectPotionKickPlayers(__instance);
            if (players.Count <= 1) { _potionInRangeFrames.Remove(__0.Pointer); return; }

            float kickDur = __instance.seraiKickState != null ? __instance.seraiKickState.GetKickDuration() : 0.133f;
            RescuePotionPlayers(__instance, __0, players, interact, kickDur, Engine.AppliedFrame, Engine.MaxPeekFrame, "co-op bonus");
            _potionInRangeFrames.Remove(__0.Pointer);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] potion kick co-op compensation failed: {e}");
        }
    }

    private static List<Player> CollectPotionKickPlayers(PotionKick move)
    {
        var allowed = TeamTiming.ForAttack();
        var players = new List<Player>();
        for (int slot = 0; slot < InputOverride.SlotCount; slot++)
        {
            if (allowed != null ? !allowed.Contains(slot) : !Game.GameBridge.IsPlaying(slot)) continue;
            var p = Game.GameBridge.CoopPlayer(slot)?.Player;
            if (p != null && InputOverride.ChannelOf(p) >= 0 && !players.Any(x => x.id == p.id)) players.Add(p);
        }
        if (players.Count == 0 && move.serai?.Player is { } sp && InputOverride.ChannelOf(sp) >= 0) players.Add(sp);
        return players;
    }

    private static bool RescuePotionPlayers(PotionKick move, Projectile potion, List<Player> players, int interact, float kickDur, int now, int maxFrame, string reason)
    {
        if (!_potionInRangeFrames.TryGetValue(potion.Pointer, out var frames) || frames.Count == 0) return false;
        var qteMap = move.qteResultsByPotion;
        bool rescued = false;

        foreach (var player in players)
        {
            if (move.PlayerHasKickedPotion(potion, player)) continue;
            int channel = InputOverride.ChannelOf(player);
            for (int applied = now; applied <= maxFrame; applied++)
            {
                var snap = Engine.Peek(applied, channel);
                if (snap == null) return rescued;
                if ((snap.Bits[interact] & ActionBits.ButtonDown) == 0) continue;
                int origin = Engine.OriginOf(applied);
                float tOrigin = Engine.TimeAt(origin);
                if (float.IsNaN(tOrigin)) continue;

                bool hitWindow = false;
                for (int k = 0; k < frames.Count; k++)
                {
                    int f = frames[k];
                    if (f < origin) continue;
                    float tf = Engine.TimeAt(f);
                    if (!float.IsNaN(tf) && tf - tOrigin <= kickDur) { hitWindow = true; break; }
                }
                if (!hitWindow) continue;

                if (applied > now) Engine.Consume(applied, channel, interact);
                if (qteMap != null && qteMap.ContainsKey(potion))
                    TimingCompensation.SetResult(qteMap[potion], player, EQTEResult.SuccessPerfect);
                rescued = true;
                PotionKickUpgrades++;
                Plugin.Log.LogInfo($"[timing] potion-kick f{now} player {player.id}: rescued {reason} (press f{applied}, origin f{origin})");
                break;
            }
        }
        return rescued;
    }

    // ---------------------------------------------------------------- Super Solstice Strike

    private static void SuperSolsticeMoveNextPrefix(SuperSolsticeStrike._ThrowProjectilesCoroutine_d__34 __instance)
    {
        if (!Active || !NativeCode.Is<SuperSolsticeStrike._ThrowProjectilesCoroutine_d__34>(__instance)) return;
        try
        {
            var move = __instance.__4__this;
            var jump = move?.moongirlJumpState;
            if (move == null || jump == null) return;

            if (_solsticePtr != __instance.Pointer)
            {
                _solsticePtr = __instance.Pointer;
                _solsticeLastInWindowFrame = -1;
                _solsticeTailHandled = false;
            }

            float progress = jump.jumpProgress;
            int now = Engine.AppliedFrame;
            if (progress > move.beginShootJumpProgress && progress < move.endShootJumpProgress)
            {
                _solsticeLastInWindowFrame = now;
                return;
            }

            // Fire any tail-end presses made before endShootJumpProgress that are still in flight.
            if (_solsticeTailHandled || _solsticeLastInWindowFrame < 0 || progress < move.endShootJumpProgress || progress >= 1f)
                return;
            _solsticeTailHandled = true;

            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;

            var mainPlayer = move.mainActor?.TryCast<PlayerCombatActor>()?.Player;
            if (mainPlayer == null) return;
            var allowed = TeamTiming.ForAttack();
            if (allowed != null && !allowed.Contains(Game.GameBridge.SlotOf(mainPlayer))) return;
            int channel = InputOverride.ChannelOf(mainPlayer);
            if (channel < 0) return;

            float cooldown = move.inputShotCooldown;
            // _nextInputShot_5__5 was stamped at the previous shot's arrival frame (Delay frames after its origin);
            // shift back by the current delay so tail-end presses are checked against the previous press's origin.
            float nextAllowedOriginUnscaled = __instance._nextInputShot_5__5 - Engine.Delay * GameClock.Step;
            float unscaledNow = Time.unscaledTime;
            float step = GameClock.Step;
            int maxFrame = Engine.MaxPeekFrame;

            for (int applied = now; applied <= maxFrame; applied++)
            {
                var snap = Engine.Peek(applied, channel);
                if (snap == null) return;
                if ((snap.Bits[interact] & ActionBits.ButtonDown) == 0) continue;

                int origin = Engine.OriginOf(applied);
                if (origin > _solsticeLastInWindowFrame) continue;
                float originUnscaled = unscaledNow - (now - origin) * step;
                if (originUnscaled < nextAllowedOriginUnscaled) continue;

                if (applied > now) Engine.Consume(applied, channel, interact);
                nextAllowedOriginUnscaled = originUnscaled + cooldown;

                int animId = __instance._nextAnimId_5__3;
                if (animId != 1 && animId != 2) animId = 1;
                Vector3 sunPos = move.sunboy != null ? move.sunboy.transform.position : Vector3.zero;
                Vector3 moonPos = move.moongirl != null ? move.moongirl.transform.position : Vector3.zero;
                if (move.sunboy != null && move.sunboyProjectilePrefab != null)
                    move.ThrowProjectile(move.sunboy, move.sunboyProjectilePrefab, sunPos);
                var moonPrefab = move.GetMoongirlProjectile(animId);
                if (move.moongirl != null && moonPrefab != null)
                    move.ThrowProjectile(move.moongirl, moonPrefab, moonPos);

                __instance._shotDone_5__2 = __instance._shotDone_5__2 + 1;
                __instance._nextAnimId_5__3 = animId == 2 ? 1 : 2;
                __instance._nextInputShot_5__5 = nextAllowedOriginUnscaled + Engine.Delay * step;
                SuperSolsticeShots++;
                Plugin.Log.LogInfo($"[timing] super-solstice f{now} player {mainPlayer.id}: rescued tail volley #{__instance._shotDone_5__2} (press f{applied}, origin f{origin})");
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] super-solstice compensation failed: {e}");
        }
    }
}
