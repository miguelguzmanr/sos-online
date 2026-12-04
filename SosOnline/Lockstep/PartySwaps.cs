using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SosOnline.Game;
using SosOnline.Net;

namespace SosOnline.Lockstep;

/// <summary>
/// Party swaps end on a frame every PC agrees on (findings §32). The game swaps the party's characters (the World Map
/// figures for the party when Hortence's intro ends, the golem's throw, character variants) through
/// <c>PlayerPartyLoader</c>: game logic starts it (<c>LoadParty</c>, <c>UpdateVariant</c>), then it loads each
/// character asynchronously and calls back when all are in (<c>PlayerPartyManager.OnPartyLoadingDone</c>,
/// <c>OnVariantUpdated</c>), which shows the new party. That callback came on each PC's own frame: f1410 live, f1419
/// in a fast catch-up replay, after f1440 in one, where the rejoin by replay failed.
///
/// During lockstep, outside level loads (their own barrier covers them), the callback is held by key in
/// <see cref="AdditiveBarrier"/>: the host picks a release frame once every PC has it, a replaying joiner takes the
/// frame from the area log and waits there for its own load. The key counts the swaps since the last level load: their
/// start isn't always on the same frame (a replay started the golem's throw swap on f1069, the session on f1059), their
/// order is. Until the callback runs, state checks skip the frame (<see cref="Swapping"/>): the characters
/// are swapped in, unseen, on each PC's own frames.
/// </summary>
internal static class PartySwaps
{
    /// <summary>A swap's end counts as lost this many frames after its start: state checks go on, nothing is held.</summary>
    private const int LostAfterFrames = 600;

    // Swaps started and not ended, oldest first: (key, start frame). The callback gets another loader object than the
    // one the swap started with, so each end goes to the oldest swap whose end isn't held yet.
    private static readonly List<(string key, int frame)> _swaps = new();
    private static readonly HashSet<string> _endHeld = new();
    // A held end running on its release frame: the game's callback passes through untouched.
    private static bool _running;
    // Swaps started since level load _area ended (the session's count of loads; a replaying joiner counts the same).
    private static int _area = -1, _startCount;

    private static LockstepEngine Engine => Session.Instance.Engine;
    private static bool Active => InputOverride.Active && Engine.Running;
    // --sosonline-nopartyhold: no hold (to reproduce the split).
    private static bool Off => TestHarness.TryArg("nopartyhold", out _);

    /// <summary>A party swap is under way (started, its callback not run yet): state checks skip these frames.</summary>
    public static bool Swapping => _swaps.Count > 0 && Engine.AppliedFrame - _swaps[0].frame < LostAfterFrames;

    /// <summary>Lockstep started or stopped (<see cref="AdditiveBarrier.Reset"/> has run any held callback).</summary>
    public static void Reset()
    {
        _swaps.Clear();
        _endHeld.Clear();
        _area = -1;
        _startCount = 0;
    }

    public static void Install(Harmony harmony)
    {
        // The callbacks first: a swap that nothing would end must never count as under way.
        bool done = Patch(harmony, typeof(PlayerPartyManager), nameof(PlayerPartyManager.OnPartyLoadingDone), nameof(DonePrefix));
        bool variant = Patch(harmony, typeof(PlayerPartyManager), nameof(PlayerPartyManager.OnVariantUpdated), nameof(VariantPrefix));
        if (done) Patch(harmony, typeof(PlayerPartyManager.PlayerPartyLoader), nameof(PlayerPartyManager.PlayerPartyLoader.LoadParty), nameof(StartPrefix));
        if (variant) Patch(harmony, typeof(PlayerPartyManager.PlayerPartyLoader), nameof(PlayerPartyManager.PlayerPartyLoader.UpdateVariant), nameof(StartPrefix));
    }

    private static bool Patch(Harmony harmony, Type type, string method, string patch)
    {
        var target = type.GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        if (target == null) { Plugin.Log.LogWarning($"[party] {type.Name}.{method} not found"); return false; }
        if (NativeCode.IsFolded(target)) { Plugin.Log.LogWarning($"[party] {type.Name}.{method} is folded with other methods; not patched"); return false; }
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(PartySwaps).GetMethod(patch, BindingFlags.Static | BindingFlags.NonPublic)));
        return true;
    }

    /// <summary>A swap starts (synced game logic: the same frame on every PC).</summary>
    private static void StartPrefix(PlayerPartyManager.PlayerPartyLoader __instance, MethodBase __originalMethod)
    {
        try
        {
            if (!Active || GameBridge.LoadingLevel || Off || !NativeCode.Is<PlayerPartyManager.PlayerPartyLoader>(__instance)) return;
            int frame = Engine.AppliedFrame;
            int area = Session.Instance.LoadSeq;
            if (area != _area) { _area = area; _startCount = 0; }
            string key = $"party@load{area}#{++_startCount}/done";
            DropLost(frame);
            _swaps.Add((key, frame));
            Plugin.Log.LogInfo($"[party] f{frame} swap started ({__originalMethod.Name}); it ends on a frame every PC agrees on ({key})");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[party] swap start: {e.Message}"); }
    }

    private static bool DonePrefix(PlayerPartyManager __instance, PlayerPartyManager.PlayerPartyLoader __0, PlayerParty __1) =>
        Gate(__instance, __0, __1, variant: false);

    private static bool VariantPrefix(PlayerPartyManager __instance, PlayerPartyManager.PlayerPartyLoader __0, PlayerParty __1) =>
        Gate(__instance, __0, __1, variant: true);

    /// <summary>Returns false while the callback is held; it runs again on the release frame.</summary>
    private static bool Gate(PlayerPartyManager manager, PlayerPartyManager.PlayerPartyLoader loader, PlayerParty party, bool variant)
    {
        try
        {
            if (_running || !Active || !NativeCode.Is<PlayerPartyManager>(manager)) return true;
            DropLost(Engine.AppliedFrame);
            int i = _swaps.FindIndex(x => !_endHeld.Contains(x.key));
            if (i < 0) return true;
            string key = _swaps[i].key;
            bool held = AdditiveBarrier.Hold(key, IntPtr.Zero, () =>
            {
                End(key);
                _running = true;
                try
                {
                    if (variant) manager.OnVariantUpdated(loader, party);
                    else manager.OnPartyLoadingDone(loader, party);
                }
                finally { _running = false; }
            });
            if (held) _endHeld.Add(key);
            else End(key);
            return !held;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[party] swap end: {e.Message}"); return true; }
    }

    private static void End(string key)
    {
        _swaps.RemoveAll(x => x.key == key);
        _endHeld.Remove(key);
        if (Active) Plugin.Log.LogInfo($"[party] f{Engine.AppliedFrame} {key}: party shown");
    }

    /// <summary>Swaps whose end never came (not one of ours after all): forgotten, so state checks go on.</summary>
    private static void DropLost(int frame)
    {
        foreach (var (key, at) in _swaps.ToList())
        {
            if (frame - at < LostAfterFrames || _endHeld.Contains(key)) continue;
            _swaps.RemoveAll(x => x.key == key);
            Plugin.Log.LogWarning($"[party] {key}: no end within {LostAfterFrames} frames; forgotten");
        }
    }
}
