using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SosOnline.Lockstep;

namespace SosOnline.UI;

/// <summary>
/// The timing meter for moves the game times on its own, outside TimedAttackHandler and GetBlockResult (traced
/// 2026-11-29 with --sosonline-callprobe while playing):
///  - Moonerang (<c>MoonrangSpecialMove</c>): each time the moonerang reaches a player
///    (<c>OnProjectileReachedPlayer</c>) the game either deflects it (<c>DeflectProjectile</c>, inside that call) or
///    ends the move (<c>OnDeflectFailed</c>). The catches while <c>hitCount</c> (read before the call) is below
///    <c>freeHits</c> (3), the first two, are caught with no press, even with one 26 frames early; the meter skips
///    them unless they end the move. From the third on: presses 2 to 17 frames before the catch counted; 18, 24,
///    31 and 37 frames before, and 0, 1 and 10 frames after, didn't.
///  - Sunball (<c>SunboyShootQTESunballState</c>): Interact held charges the ball; it starts at level 1 and grows a
///    level every 42 frames (<c>SunballProjectile.SetLevel</c>) up to <c>sunballMaxLevel</c> (4); letting go throws it
///    (<c>ThrowSunball</c>). Held on, the game throws it by itself 63 frames after full size. The release (or that
///    throw) is compared with the frame the ball reached full size. The verdict is the state's
///    <c>playerQTEResult</c>: SuccessPerfect for releases 8 and 14 frames after full size, FailDidNoPress for
///    one before it and ones 35 and 40 frames after.
/// Display only: reads the game's own decisions, changes nothing. Delay compensation for these moves runs in
/// <see cref="TimingCompensationMoves"/>.
/// </summary>
internal static class TimingMeterMoves
{
    private static readonly bool Trace = TestHarness.TryArg("trace", out _);

    public static void Install(Harmony harmony)
    {
        Patch(harmony, typeof(MoonrangSpecialMove), nameof(MoonrangSpecialMove.OnProjectileReachedPlayer), nameof(ReachedPrefix), nameof(ReachedPostfix));
        Patch(harmony, typeof(MoonrangSpecialMove), nameof(MoonrangSpecialMove.DeflectProjectile), null, nameof(DeflectPostfix));
        Patch(harmony, typeof(SunboyShootQTESunballState), nameof(SunboyShootQTESunballState.SpawnSunball), null, nameof(SpawnPostfix));
        Patch(harmony, typeof(SunballProjectile), nameof(SunballProjectile.SetLevel), null, nameof(LevelPostfix));
        Patch(harmony, typeof(SunboyShootQTESunballState), nameof(SunboyShootQTESunballState.ThrowSunball), null, nameof(ThrowPostfix));
    }

    private static void Patch(Harmony harmony, Type type, string method, string prefix, string postfix)
    {
        var target = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).FirstOrDefault(m => m.Name == method);
        if (target == null) { Plugin.Log.LogWarning($"[timingmeter] {type.Name}.{method} not found"); return; }
        if (NativeCode.IsFolded(target)) { Plugin.Log.LogWarning($"[timingmeter] {type.Name}.{method} is folded with other methods; not shown"); return; }
        HarmonyMethod Get(string name) => name == null ? null : new HarmonyMethod(typeof(TimingMeterMoves).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
        harmony.Patch(target, prefix: Get(prefix), postfix: Get(postfix));
    }

    // ---------------------------------------------------------------- Moonerang

    private static bool _deflected;
    private static int _hitsBefore;

    private static void ReachedPrefix(MoonrangSpecialMove __instance, MoonrangProjectile __0)
    {
        _deflected = false;
        try { _hitsBefore = NativeCode.Is<MoonrangSpecialMove>(__instance) ? __instance.hitCount : 0; } catch { _hitsBefore = 0; }
        if (!Trace || !NativeCode.Is<MoonrangSpecialMove>(__instance)) return;
        try
        {
            bool? blocking = null;
            try { blocking = __instance.moongirl?.timedBlockHandler?.blocking; } catch { }
            Plugin.Log.LogInfo($"[timingmeter] f{TimingMeter.Now} moonerang reached a player: bounce {__0?.BounceCount} speed {(__0 != null ? __0.currentTravelSpeed : 0f):F2} hits {__instance.hitCount} free {__instance.freeHits} blocking={blocking}");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[timingmeter] moonerang: {e.Message}"); }
    }

    private static void DeflectPostfix() => _deflected = true;

    private static void ReachedPostfix(MoonrangSpecialMove __instance, MoonrangProjectile __0)
    {
        if (!NativeCode.Is<MoonrangSpecialMove>(__instance)) return;
        try
        {
            var grades = TimingCompensationMoves.ConsumeMoonerangMeterGrades();
            // The catches before freeHits (the first two) are caught with no press; show them only when they ended the move.
            if (_hitsBefore < __instance.freeHits && _deflected) return;
            if (grades == null || grades.Count == 0)
            {
                var actor = __0?.currentPlayerTarget?.TryCast<PlayerCombatActor>() ?? __instance.moongirl?.TryCast<PlayerCombatActor>();
                int number = TimingMeter.NumberOf(actor?.Player);
                grades = new List<TimingMeter.Grade>();
                if (number > 0) grades.Add(new TimingMeter.Grade(number, _deflected, true));
            }
            TimingMeter.Report(TimingMeter.Kind.Moonerang, TimingMeter.Now, float.NaN, float.NaN, grades);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[timingmeter] moonerang: {e.Message}"); }
    }

    // ---------------------------------------------------------------- Sunball

    /// <summary>Frame each level was reached since the ball appeared (index = level).</summary>
    private static readonly Dictionary<int, int> LevelFrames = new();
    private static int _spawnFrame;

    private static void SpawnPostfix()
    {
        LevelFrames.Clear();
        _spawnFrame = TimingMeter.Now;
        LevelFrames[1] = _spawnFrame;
    }

    private static void LevelPostfix(SunballProjectile __instance, int __0)
    {
        if (!NativeCode.Is<SunballProjectile>(__instance)) return;
        if (!LevelFrames.ContainsKey(__0)) LevelFrames[__0] = TimingMeter.Now;
    }

    private static void ThrowPostfix(SunboyShootQTESunballState __instance)
    {
        if (!NativeCode.Is<SunboyShootQTESunballState>(__instance)) return;
        try
        {
            int now = TimingMeter.Now;
            int max = __instance.sunballMaxLevel;
            int level = LevelFrames.Count == 0 ? 1 : LevelFrames.Keys.Max();
            // Steps as measured (42 frames), or from the levels seen so far.
            int step = LevelFrames.Count >= 2 ? (LevelFrames[level] - LevelFrames.Where(kv => kv.Key < level).Max(kv => kv.Value)) : 42;
            int full = LevelFrames.TryGetValue(max, out var f) ? f
                : (LevelFrames.Count > 0 ? LevelFrames[level] : _spawnFrame) + step * Math.Max(1, max - level);
            var result = __instance.playerQTEResult;
            // The game's verdict: SuccessPerfect for a release soon after full size (+8, +14 frames),
            // FailDidNoPress for an early one (-19) and a late one (+35, +40).
            bool success = result.IsSuccess();
            // Let go on this frame, rescued from an in-flight release, or held on and thrown by the game.
            int number = TimingMeter.NumberOf(__instance.sunboy?.Player);
            bool released;
            int inputFrame;
            if (TimingCompensationMoves.ConsumeSunballMeterRelease(out int rescuedNum, out int rescuedOrigin) && (rescuedNum == number || number <= 0))
            {
                if (number <= 0) number = rescuedNum;
                released = true;
                inputFrame = rescuedOrigin;
            }
            else
            {
                released = number > 0 && TimingMeter.ReleasedAt(number, now);
                inputFrame = released
                    ? (Net.Session.Instance.Engine.Running ? Net.Session.Instance.Engine.OriginOf(now) : now)
                    : now;
            }
            if (Trace)
                Plugin.Log.LogInfo($"[timingmeter] f{now} sunball thrown: levels {string.Join(",", LevelFrames.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}@f{kv.Value}"))} " +
                    $"max {max} full f{full} result={result.result} charge={__instance.sunballCharge:F3} step={__instance.currentChargeStepDuration:F3}/{__instance.chargeStepDuration:F3}/{__instance.qteFullChargeStepDuration:F3} " +
                    $"shootOnNext={__instance.shootOnNextChargeStep} chargeDuration={__instance.sunballChargeDuration:F3}");
            var grades = new List<TimingMeter.Grade>();
            if (number > 0) grades.Add(new TimingMeter.Grade(number, success, true));
            TimingMeter.Report(TimingMeter.Kind.Sunball, full, float.NaN, float.NaN, grades, inputNumber: number, inputFrame: inputFrame, heldTooLong: !released);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[timingmeter] sunball: {e.Message}"); }
    }
}
