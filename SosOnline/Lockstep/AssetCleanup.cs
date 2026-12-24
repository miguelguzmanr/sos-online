using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SosOnline.Lockstep;

/// <summary>
/// The game frees unused memory (<c>Resources.UnloadUnusedAssets</c>) in the middle of a few sequences and waits for
/// it: when the party returns from a level up, twice in the golem's throw, at the World Map teleporter. Unity does it in
/// the background, so it took one frame on one PC and two on another, and the rest of the sequence ran a frame apart:
/// after a level up a follower started walking a frame late (findings §38).
///
/// Nothing reads the result, so during lockstep these sequences go on at the next frame on every PC, which is when a
/// clean-up usually ends, and Unity finishes it meanwhile. Only the wait for the clean-up is skipped: the same
/// coroutines also wait for scenes. Level loads wait for it too, but have their own barrier (<see cref="LoadBarrier"/>).
/// </summary>
internal static class AssetCleanup
{
    private static IntPtr _cleanup;
    /// <summary>--sosonline-nocleanup: the game waits as usual, here and after a level up's unload (to reproduce the split).</summary>
    public static bool Off => TestHarness.TryArg("nocleanup", out _);
    // --sosonline-slowcleanup=N: N more clean-ups before each of the game's and before a level up's unload, so this
    // PC's take longer (Unity does its background work in order).
    private static int _slow;
    private static bool _slowing;

    public static void Install(Harmony harmony)
    {
        var start = typeof(Resources).GetMethod(nameof(Resources.UnloadUnusedAssets), BindingFlags.Static | BindingFlags.Public);
        if (!Patch(harmony, start, nameof(Started))) return;
        if (TestHarness.TryArg("slowcleanup", out var slow) && int.TryParse(slow, out _slow))
            harmony.Patch(start, prefix: new HarmonyMethod(typeof(AssetCleanup).GetMethod(nameof(SlowDown))));
        foreach (var sequence in new[]
                 {
                     typeof(LevelUpSequence._MoveCameraDownCoroutine_d__20),
                     typeof(CircusLevelUpSequence._MoveCameraDownCoroutine_d__23),
                     typeof(YeetTransitionCharacterViewSetupState._CompleteSetup_d__10),
                     typeof(YeetTransitionCharacterViewEndingState._CompleteEnding_d__11),
                     typeof(WorldMapInLevelTeleporter._WaitForSceneToLoad_d__26),
                 })
            Patch(harmony, sequence.GetMethod("MoveNext"), nameof(Stepped));
    }

    private static bool Patch(Harmony harmony, MethodInfo target, string postfix)
    {
        if (target == null || NativeCode.IsFolded(target))
        {
            Plugin.Log.LogWarning($"[cleanup] {target?.DeclaringType?.Name ?? "a method"} can't be patched: it waits for the memory clean-up on each PC's own time");
            return false;
        }
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(AssetCleanup).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic)));
        return true;
    }

    /// <summary>Tests: puts more work ahead of what this PC unloads next.</summary>
    public static void SlowDown()
    {
        if (_slow == 0 || _slowing || !InputOverride.Active) return;
        _slowing = true;
        try { for (int i = 0; i < _slow; i++) Resources.UnloadUnusedAssets(); }
        finally { _slowing = false; }
    }

    private static void Started(AsyncOperation __result) => _cleanup = __result?.Pointer ?? IntPtr.Zero;

    /// <summary>A step of one of the sequences ended: if it now waits for the clean-up, it waits for the next frame instead.</summary>
    private static void Stepped(object __instance)
    {
        if (_cleanup == IntPtr.Zero) return;
        var cleanup = _cleanup;
        _cleanup = IntPtr.Zero;
        if (!InputOverride.Active || Off) return;
        try
        {
            switch (__instance)
            {
                case LevelUpSequence._MoveCameraDownCoroutine_d__20 s when s.__2__current?.Pointer == cleanup: s.__2__current = null; break;
                case CircusLevelUpSequence._MoveCameraDownCoroutine_d__23 s when s.__2__current?.Pointer == cleanup: s.__2__current = null; break;
                case YeetTransitionCharacterViewSetupState._CompleteSetup_d__10 s when s.__2__current?.Pointer == cleanup: s.__2__current = null; break;
                case YeetTransitionCharacterViewEndingState._CompleteEnding_d__11 s when s.__2__current?.Pointer == cleanup: s.__2__current = null; break;
                case WorldMapInLevelTeleporter._WaitForSceneToLoad_d__26 s when s.__2__current?.Pointer == cleanup: s.__2__current = null; break;
                default: return;
            }
            Plugin.Log.LogInfo($"[cleanup] f{Net.Session.Instance.Engine.AppliedFrame} {__instance.GetType().DeclaringType?.Name}: goes on without waiting for Unity's memory clean-up");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[cleanup] {e.Message}"); }
    }
}
