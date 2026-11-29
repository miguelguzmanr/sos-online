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
/// Input-delay compensation for Throes of the Watchmaker (DLC) combat moves that time discrete inputs outside
/// <see cref="TimedAttackHandler"/>, <see cref="PlayerCombatActor.GetBlockResult"/>, and <see cref="TimeQTEHandler"/>:
///  - Artificer Big Bim &amp; Terrific Troupe (<c>ArtificerBigBimState._SetupGameplayCoroutine_d__33.MoveNext</c>)
///  - Valere Pole Vault Drop &amp; Terrific Troupe (<c>MoongirlPoleVaultState._QTECoroutine_d__25.MoveNext</c>)
///  - Jugglecore (<c>Jugglecore.UpdateDeflects</c> / <c>OnProjectileReachedMoongirl</c> / <c>DeflectProjectile</c>)
///  - Moongirl Limbo (<c>LimboBar.IsValidTarget</c>, <c>PlayerLimboState.UpdateLeaning</c>, <c>MoongirlLimbo.Get*BarQTEResult</c>)
///  - Item Roulette (<c>ItemRouletteCarousel.OnHit</c> / <c>GetNearestUsedItem</c>)
///  - Artificer Jump Clock (<c>ArtificerJumpClock.OnHandHitTarget</c> / <c>PlayerJumpClockState.UpdateJumping</c>)
///
/// Every hook peeks ahead only on discrete collision/expiry/decision frames (zero per-frame <see cref="LockstepEngine.Peek"/>
/// overhead) and runs identically on every peer from synced state only.
/// </summary>
internal static class TimingCompensationDlc
{
    private static LockstepEngine Engine => Session.Instance.Engine;
    private static bool Active => TimingCompensation.Active;

    public static int BigBimUpgrades, PoleVaultUpgrades, JugglecoreUpgrades, LimboUpgrades, RouletteAdjusts, JumpClockRescues;

    // Artificer Big Bim: frames the current crystal was within successTolerance of centerPoint.
    private static IntPtr _bimCrystalPtr;
    private static readonly HashSet<int> _bimInZoneFrames = new();
    private static readonly List<Player> _bimPendingBefore = new();

    // Valere Pole Vault Drop: coroutine tracking for release-window start frame.
    private static IntPtr _poleVaultPtr;
    private static int _poleVaultStartFrame = -1;

    // Jugglecore: applied frames each deflectable projectile was within validDeflectMaxProjectileDistance.
    private static readonly Dictionary<IntPtr, List<int>> _juggleInRangeFrames = new();

    // Moongirl Limbo: keep rescued lean active until the in-flight Interact hold arrives.
    private static IntPtr _limboGracePtr;
    private static int _limboGraceUntilFrame = -1;

    // Item Roulette: true only while ItemRouletteCarousel.OnHit is selecting the struck item.
    [ThreadStatic] private static bool _inRouletteOnHit;

    // Artificer Jump Clock: keep rescued jump from cutting velocity before the in-flight Interact hold arrives.
    private static IntPtr _jumpClockGracePtr;
    private static int _jumpClockGraceUntilFrame = -1;

    public static void Reset()
    {
        _bimCrystalPtr = IntPtr.Zero;
        _bimInZoneFrames.Clear();
        _bimPendingBefore.Clear();
        _poleVaultPtr = IntPtr.Zero;
        _poleVaultStartFrame = -1;
        _juggleInRangeFrames.Clear();
        _limboGracePtr = IntPtr.Zero;
        _limboGraceUntilFrame = -1;
        _inRouletteOnHit = false;
        _jumpClockGracePtr = IntPtr.Zero;
        _jumpClockGraceUntilFrame = -1;
    }

    public static void Install(Harmony harmony)
    {
        var bigBimCoroutine = typeof(ArtificerBigBimState)
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(t => t.Name.StartsWith("_SetupGameplayCoroutine_d__", StringComparison.Ordinal));
        if (bigBimCoroutine != null)
            Patch(harmony, bigBimCoroutine, "MoveNext", nameof(BigBimMoveNextPrefix), nameof(BigBimMoveNextPostfix));
        else
            Plugin.Log.LogWarning("[timing] ArtificerBigBimState gameplay coroutine type not found");

        var poleVaultCoroutine = typeof(MoongirlPoleVaultState)
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(t => t.Name.StartsWith("_QTECoroutine_d__", StringComparison.Ordinal));
        if (poleVaultCoroutine != null)
            Patch(harmony, poleVaultCoroutine, "MoveNext", nameof(PoleVaultMoveNextPrefix), null);
        else
            Plugin.Log.LogWarning("[timing] MoongirlPoleVaultState QTE coroutine type not found");
        Patch(harmony, typeof(MoongirlPoleVaultState), nameof(MoongirlPoleVaultState.OnQTEResult), nameof(PoleVaultOnResultPrefix), null);

        Patch(harmony, typeof(Jugglecore), nameof(Jugglecore.UpdateDeflects), nameof(JugglecoreUpdatePrefix), null);
        Patch(harmony, typeof(Jugglecore), nameof(Jugglecore.OnProjectileReachedMoongirl), nameof(JugglecoreReachedPrefix), null);
        Patch(harmony, typeof(Jugglecore), nameof(Jugglecore.DeflectProjectile), nameof(JugglecoreDeflectPrefix), null);

        Patch(harmony, typeof(LimboBar), nameof(LimboBar.IsValidTarget), nameof(LimboIsValidTargetPrefix), null);
        Patch(harmony, typeof(PlayerLimboState), nameof(PlayerLimboState.UpdateLeaning), nameof(LimboUpdateLeaningPrefix), null);
        Patch(harmony, typeof(MoongirlLimbo), nameof(MoongirlLimbo.GetDamageBarQTEResult), null, nameof(LimboDamageQtePostfix));
        Patch(harmony, typeof(MoongirlLimbo), nameof(MoongirlLimbo.GetHealBarQTEResult), null, nameof(LimboHealQtePostfix));

        Patch(harmony, typeof(ItemRouletteCarousel), nameof(ItemRouletteCarousel.OnHit), nameof(RouletteOnHitPrefix), nameof(RouletteOnHitPostfix));
        Patch(harmony, typeof(ItemRouletteCarousel), nameof(ItemRouletteCarousel.GetNearestUsedItem), nameof(RouletteNearestPrefix), null);

        Patch(harmony, typeof(ArtificerJumpClock), nameof(ArtificerJumpClock.OnHandHitTarget), nameof(JumpClockHitPrefix), null);
        Patch(harmony, typeof(PlayerJumpClockState), nameof(PlayerJumpClockState.UpdateJumping), nameof(JumpClockUpdateJumpingPrefix), nameof(JumpClockUpdateJumpingPostfix));
    }

    private static void Patch(Harmony harmony, Type type, string method, string prefix, string postfix)
    {
        var target = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .FirstOrDefault(m => m.Name == method);
        if (target == null) { Plugin.Log.LogWarning($"[timing] {type.Name}.{method} not found"); return; }
        if (NativeCode.IsFolded(target)) { Plugin.Log.LogWarning($"[timing] {type.Name}.{method} is folded with other methods; not compensated"); return; }
        HarmonyMethod Get(string name) => name == null ? null : new HarmonyMethod(typeof(TimingCompensationDlc).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
        harmony.Patch(target, prefix: Get(prefix), postfix: Get(postfix));
    }

    private static List<Player> CollectAllowedPlayers(Player fallback)
    {
        var allowed = TeamTiming.ForAttack();
        var players = new List<Player>();
        for (int slot = 0; slot < InputOverride.SlotCount; slot++)
        {
            if (allowed != null ? !allowed.Contains(slot) : !Game.GameBridge.IsPlaying(slot)) continue;
            var p = Game.GameBridge.CoopPlayer(slot)?.Player;
            if (p != null && InputOverride.ChannelOf(p) >= 0 && !players.Any(x => x.id == p.id)) players.Add(p);
        }
        if (players.Count == 0 && fallback != null && InputOverride.ChannelOf(fallback) >= 0) players.Add(fallback);
        return players;
    }

    // ---------------------------------------------------------------- Artificer Big Bim & Terrific Troupe

    private static void BigBimMoveNextPrefix(ArtificerBigBimState._SetupGameplayCoroutine_d__33 __instance)
    {
        _bimPendingBefore.Clear();
        if (!NativeCode.Is<ArtificerBigBimState._SetupGameplayCoroutine_d__33>(__instance)) return;
        if (__instance.__1__state != 2) return;
        try
        {
            var move = __instance.__4__this;
            var crystal = __instance._crystal_5__5;
            var toInput = __instance._playersToInput_5__10;
            var qteResult = __instance._qteResult_5__9;
            if (move == null || crystal == null) return;

            if (Active)
            {
                int now = Engine.AppliedFrame;
                if (_bimCrystalPtr != crystal.Pointer)
                {
                    _bimCrystalPtr = crystal.Pointer;
                    _bimInZoneFrames.Clear();
                }
                if (Vector3.Distance(crystal.transform.position, crystal.centerPoint) <= move.successTolerance)
                    _bimInZoneFrames.Add(now);

                if (toInput != null)
                {
                    for (int i = 0; i < toInput.Count; i++)
                    {
                        var p = toInput[i]?.Player;
                        if (p != null) _bimPendingBefore.Add(p);
                    }
                }

                // Grace-window expiry: rescue any remaining allowed co-op players whose press is still in flight.
                if (toInput != null && toInput.Count > 0 && qteResult != null && Time.time >= __instance._inputEndTime_5__8)
                {
                    int interact = TimingCompensation.InteractIndex();
                    if (interact >= 0)
                    {
                        var allowed = TeamTiming.ForAttack();
                        float endTime = __instance._inputEndTime_5__8;
                        int maxFrame = Engine.MaxPeekFrame;
                        for (int i = toInput.Count - 1; i >= 0; i--)
                        {
                            var player = toInput[i]?.Player;
                            if (player == null) continue;
                            int slot = Game.GameBridge.SlotOf(player);
                            if (allowed != null && !allowed.Contains(slot)) continue;
                            int channel = InputOverride.ChannelOf(player);
                            if (channel < 0) continue;

                            for (int applied = now; applied <= maxFrame; applied++)
                            {
                                var snap = Engine.Peek(applied, channel);
                                if (snap == null) return;
                                if ((snap.Bits[interact] & ActionBits.ButtonDown) == 0) continue;
                                int origin = Engine.OriginOf(applied);
                                float tOrigin = Engine.TimeAt(origin);
                                if (float.IsNaN(tOrigin) || tOrigin >= endTime || !_bimInZoneFrames.Contains(origin)) continue;

                                if (applied > now) Engine.Consume(applied, channel, interact);
                                TimingCompensation.SetResult(qteResult, player, EQTEResult.SuccessPerfect);
                                toInput.RemoveAt(i);
                                if (!__instance._firstSuccessDone_5__7)
                                {
                                    __instance._firstSuccessDone_5__7 = true;
                                    crystal.OnConfirm(true);
                                }
                                BigBimUpgrades++;
                                Plugin.Log.LogInfo($"[timing] big-bim f{now} player {player.id}: rescued grace-window press (press f{applied}, origin f{origin})");
                                break;
                            }
                        }
                    }
                }
            }

            // Right before the crystal finalizes, enforce Team Timing on the result.
            if (qteResult != null && (toInput == null || toInput.Count == 0 || Time.time >= __instance._inputEndTime_5__8))
            {
                var allowed = TeamTiming.ForAttack();
                if (allowed != null) TimingCompensation.Limit(qteResult, allowed, "big-bim");
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] big-bim prefix failed: {e}");
        }
    }

    private static void BigBimMoveNextPostfix(ArtificerBigBimState._SetupGameplayCoroutine_d__33 __instance)
    {
        if (_bimPendingBefore.Count == 0) return;
        try
        {
            if (!Active || !NativeCode.Is<ArtificerBigBimState._SetupGameplayCoroutine_d__33>(__instance)) return;
            var move = __instance.__4__this;
            var crystal = __instance._crystal_5__5;
            var toInput = __instance._playersToInput_5__10;
            var qteResult = __instance._qteResult_5__9;
            if (move == null || crystal == null || qteResult == null || crystal.Pointer != _bimCrystalPtr) return;

            int now = Engine.AppliedFrame;
            int origin = Engine.OriginOf(now);
            if (!_bimInZoneFrames.Contains(origin)) return;

            var allowed = TeamTiming.ForAttack();
            foreach (var player in _bimPendingBefore)
            {
                bool stillPending = false;
                if (toInput != null)
                {
                    for (int i = 0; i < toInput.Count; i++)
                    {
                        if (toInput[i]?.Player?.id == player.id) { stillPending = true; break; }
                    }
                }
                if (stillPending) continue;
                int slot = Game.GameBridge.SlotOf(player);
                if (allowed != null && !allowed.Contains(slot)) continue;

                var existing = qteResult.GetResultForPlayer(player);
                if (existing == null || existing.owner == null || existing.IsSuccess()) continue;

                TimingCompensation.SetResult(qteResult, player, EQTEResult.SuccessPerfect);
                if (!__instance._firstSuccessDone_5__7)
                {
                    __instance._firstSuccessDone_5__7 = true;
                    crystal.OnConfirm(true);
                }
                BigBimUpgrades++;
                Plugin.Log.LogInfo($"[timing] big-bim f{now} player {player.id}: upgraded {existing.result} → SuccessPerfect (origin f{origin} in zone)");
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] big-bim postfix failed: {e}");
        }
        finally
        {
            _bimPendingBefore.Clear();
        }
    }

    // ---------------------------------------------------------------- Valere Pole Vault Drop & Terrific Troupe

    private static void PoleVaultMoveNextPrefix(MoongirlPoleVaultState._QTECoroutine_d__25 __instance)
    {
        if (!Active || !NativeCode.Is<MoongirlPoleVaultState._QTECoroutine_d__25>(__instance)) return;
        try
        {
            var move = __instance.__4__this;
            if (move == null) return;

            if (_poleVaultPtr != __instance.Pointer)
            {
                _poleVaultPtr = __instance.Pointer;
                _poleVaultStartFrame = -1;
            }
            if (__instance.__1__state != 2) return;
            int now = Engine.AppliedFrame;
            if (_poleVaultStartFrame < 0) _poleVaultStartFrame = now;

            // Only peek on the exact expiry frame of the release window.
            float endTime = __instance._qteWindowEndTime_5__2;
            if (Time.time < endTime) return;

            var qteResult = move.qteResult;
            if (qteResult == null) return;
            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;

            var players = CollectAllowedPlayers(move.moongirl?.Player);
            int maxFrame = Engine.MaxPeekFrame;
            foreach (var player in players)
            {
                if (qteResult.HasResultForPlayer(player)) continue;
                int channel = InputOverride.ChannelOf(player);
                if (channel < 0) continue;

                for (int applied = now; applied <= maxFrame; applied++)
                {
                    var snap = Engine.Peek(applied, channel);
                    if (snap == null) return;
                    if ((snap.Bits[interact] & ActionBits.Button) != 0) continue;
                    int origin = Engine.OriginOf(applied);
                    float tOrigin = Engine.TimeAt(origin);
                    if (origin >= _poleVaultStartFrame && !float.IsNaN(tOrigin) && tOrigin < endTime)
                    {
                        TimingCompensation.SetResult(qteResult, player, EQTEResult.SuccessPerfect);
                        if (move.moongirl?.Player?.id == player.id) move.inputReleased = true;
                        PoleVaultUpgrades++;
                        Plugin.Log.LogInfo($"[timing] pole-vault f{now} player {player.id}: rescued release (applied f{applied}, origin f{origin})");
                    }
                    break;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] pole-vault compensation failed: {e}");
        }
    }

    private static void PoleVaultOnResultPrefix(MoongirlPoleVaultState __instance)
    {
        if (!NativeCode.Is<MoongirlPoleVaultState>(__instance)) return;
        try
        {
            var allowed = TeamTiming.ForAttack();
            if (allowed != null && __instance.qteResult != null)
                TimingCompensation.Limit(__instance.qteResult, allowed, "pole-vault");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] pole-vault team timing failed: {e}");
        }
    }

    // ---------------------------------------------------------------- Jugglecore

    private static void JugglecoreUpdatePrefix(Jugglecore __instance)
    {
        if (!Active || !NativeCode.Is<Jugglecore>(__instance)) return;
        try
        {
            var deflectable = __instance.deflectableProjectiles;
            if (deflectable == null || deflectable.Count == 0)
            {
                if (_juggleInRangeFrames.Count > 0) _juggleInRangeFrames.Clear();
                return;
            }
            var impactPos = __instance.projectileMoongirlImpactPosition;
            float maxDist = __instance.validDeflectMaxProjectileDistance;
            int now = Engine.AppliedFrame;
            for (int i = 0; i < deflectable.Count; i++)
            {
                var p = deflectable[i];
                if (p == null) continue;
                if (Vector3.Distance(p.transform.position, impactPos) <= maxDist)
                {
                    if (!_juggleInRangeFrames.TryGetValue(p.Pointer, out var list))
                        _juggleInRangeFrames[p.Pointer] = list = new List<int>(16);
                    if (list.Count == 0 || list[^1] != now) list.Add(now);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] jugglecore tracking failed: {e}");
        }
    }

    private static bool JugglecoreReachedPrefix(Jugglecore __instance, JugglenautProjectile __0)
    {
        if (!Active || !NativeCode.Is<Jugglecore>(__instance) || __0 == null) return true;
        try
        {
            if ((__instance.deflectedProjectiles != null && __instance.deflectedProjectiles.Contains(__0)) ||
                (__instance.crashedProjectiles != null && __instance.crashedProjectiles.Contains(__0)))
                return true;
            if (!_juggleInRangeFrames.ContainsKey(__0.Pointer)) return true;

            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return true;
            var players = CollectAllowedPlayers(__instance.moongirl?.Player);
            if (players.Count == 0) return true;

            float deflectDur = __instance.moongirlDeflectState != null ? __instance.moongirlDeflectState.GetDeflectDuration() : 0.133f;
            bool rescued = RescueJugglePlayers(__instance, __0, players, interact, deflectDur, Engine.AppliedFrame, Engine.MaxPeekFrame, "crash");
            _juggleInRangeFrames.Remove(__0.Pointer);
            if (rescued)
            {
                __instance.moongirlDeflectState?.PlayDeflectAnim();
                __instance.ProcessSuccessfulDeflects();
                return false;
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] jugglecore crash rescue failed: {e}");
        }
        return true;
    }

    private static void JugglecoreDeflectPrefix(Jugglecore __instance, Projectile __0)
    {
        if (!Active || !NativeCode.Is<Jugglecore>(__instance) || __0 == null) return;
        try
        {
            if (__instance.deflectedProjectiles != null && __instance.deflectedProjectiles.Contains(__0)) return;
            if (!_juggleInRangeFrames.ContainsKey(__0.Pointer)) return;

            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;
            var players = CollectAllowedPlayers(__instance.moongirl?.Player);
            if (players.Count <= 1) { _juggleInRangeFrames.Remove(__0.Pointer); return; }

            float deflectDur = __instance.moongirlDeflectState != null ? __instance.moongirlDeflectState.GetDeflectDuration() : 0.133f;
            RescueJugglePlayers(__instance, __0, players, interact, deflectDur, Engine.AppliedFrame, Engine.MaxPeekFrame, "co-op bonus");
            _juggleInRangeFrames.Remove(__0.Pointer);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] jugglecore co-op compensation failed: {e}");
        }
    }

    private static bool RescueJugglePlayers(Jugglecore move, Projectile projectile, List<Player> players, int interact, float deflectDur, int now, int maxFrame, string reason)
    {
        if (!_juggleInRangeFrames.TryGetValue(projectile.Pointer, out var frames) || frames.Count == 0) return false;
        var qteMap = move.qteResultByProjectile;
        bool rescued = false;

        foreach (var player in players)
        {
            if (move.HasPlayerDeflectedProjectile(projectile, player)) continue;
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
                    if (!float.IsNaN(tf) && tf - tOrigin <= deflectDur) { hitWindow = true; break; }
                }
                if (!hitWindow) continue;

                if (applied > now) Engine.Consume(applied, channel, interact);
                if (qteMap != null && qteMap.ContainsKey(projectile))
                    TimingCompensation.SetResult(qteMap[projectile], player, EQTEResult.SuccessPerfect);
                rescued = true;
                JugglecoreUpgrades++;
                Plugin.Log.LogInfo($"[timing] jugglecore f{now} player {player.id}: rescued {reason} (press f{applied}, origin f{origin})");
                break;
            }
        }
        return rescued;
    }

    // ---------------------------------------------------------------- Moongirl Limbo

    private static void LimboIsValidTargetPrefix(LimboBar __instance, CombatTarget __0)
    {
        if (!Active || !NativeCode.Is<LimboBar>(__instance) || __0 == null) return;
        try
        {
            var move = __instance.limboMove;
            var moongirl = move?.moongirl;
            var limboState = move?.moongirlLimboState;
            if (moongirl == null || limboState == null) return;
            if (__0.owner == null || __0.owner.Pointer != moongirl.Pointer) return;
            if ((__instance.targetsHit != null && __instance.targetsHit.Contains(__0)) ||
                (__instance.targetsDodged != null && __instance.targetsDodged.Contains(__0)))
                return;

            bool isDamageBar = __instance.TryCast<DamageLimboBar>() != null;
            bool isHealBar = !isDamageBar && __instance.TryCast<HealLimboBar>() != null;
            if (!isDamageBar && !isHealBar) return;

            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;
            var players = CollectAllowedPlayers(moongirl.Player);
            if (players.Count == 0) return;

            int now = Engine.AppliedFrame;
            int maxFrame = Engine.MaxPeekFrame;

            if (isDamageBar && !limboState.leaning && limboState.staminaLeft > 0f)
            {
                // Player pressed/held Interact to limbo under the damage bar, but the hold is still in flight.
                foreach (var player in players)
                {
                    int channel = InputOverride.ChannelOf(player);
                    if (channel < 0) continue;
                    for (int applied = now + 1; applied <= maxFrame; applied++)
                    {
                        var snap = Engine.Peek(applied, channel);
                        if (snap == null) return;
                        if (Engine.OriginOf(applied) > now) break;
                        if ((snap.Bits[interact] & ActionBits.Button) == 0) continue;

                        limboState.leaning = true;
                        if (limboState.minStamina > limboState.staminaLeft) limboState.staminaLeft = limboState.minStamina;
                        limboState.playerController?.animator?.Play(MoongirlCircusAnims.LimboDodgeIn, -1, 0f);
                        _limboGracePtr = limboState.Pointer;
                        _limboGraceUntilFrame = applied;
                        LimboUpgrades++;
                        Plugin.Log.LogInfo($"[timing] limbo f{now} player {player.id}: rescued damage-bar lean (hold arriving f{applied}, origin f{Engine.OriginOf(applied)})");
                        return;
                    }
                }
            }
            else if (isHealBar && limboState.leaning)
            {
                // Player released Interact to stand up for the heal bar, but the release is still in flight.
                bool anyHeldAtOrigin = false;
                foreach (var player in players)
                {
                    int channel = InputOverride.ChannelOf(player);
                    if (channel < 0) continue;
                    var snap = PeekOrigin(channel, now, maxFrame);
                    if (snap == null) return;
                    if ((snap.Bits[interact] & ActionBits.Button) != 0) { anyHeldAtOrigin = true; break; }
                }
                if (!anyHeldAtOrigin)
                {
                    limboState.leaning = false;
                    limboState.playerController?.animator?.Play(MoongirlCircusAnims.LimboUp, -1, 0f);
                    _limboGracePtr = IntPtr.Zero;
                    _limboGraceUntilFrame = -1;
                    LimboUpgrades++;
                    Plugin.Log.LogInfo($"[timing] limbo f{now}: rescued heal-bar stand-up (release in flight)");
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] limbo collision rescue failed: {e}");
        }
    }

    private static bool LimboUpdateLeaningPrefix(PlayerLimboState __instance)
    {
        if (!Active || !NativeCode.Is<PlayerLimboState>(__instance)) return true;
        if (_limboGracePtr != __instance.Pointer || Engine.AppliedFrame >= _limboGraceUntilFrame) return true;
        try
        {
            // Keep the rescued lean up (still draining stamina) until the in-flight Interact hold arrives.
            __instance.staminaLeft -= Time.deltaTime;
            __instance.UpdateAnimatorParams();
            if (__instance.staminaLeft <= 0f) __instance.onStaminaDepleted?.Invoke();
            return false;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] limbo lean grace failed: {e}");
            return true;
        }
    }

    private static void LimboDamageQtePostfix(MoongirlLimbo __instance, TeamQTEResult __result)
        => GradeLimboQte(__instance, __result, expectHeld: true, "limbo-damage");

    private static void LimboHealQtePostfix(MoongirlLimbo __instance, TeamQTEResult __result)
        => GradeLimboQte(__instance, __result, expectHeld: false, "limbo-heal");

    private static void GradeLimboQte(MoongirlLimbo move, TeamQTEResult result, bool expectHeld, string label)
    {
        if (result == null || !NativeCode.Is<MoongirlLimbo>(move)) return;
        HashSet<int> allowed = null;
        try { allowed = TeamTiming.ForAttack(); }
        catch (Exception e) { Plugin.Log.LogError($"[timing] team timing ({label}) failed: {e}"); }

        if (!Active)
        {
            if (allowed != null) TimingCompensation.Limit(result, allowed, label);
            return;
        }

        try
        {
            int interact = TimingCompensation.InteractIndex();
            if (interact < 0) return;
            var players = CollectAllowedPlayers(move.moongirl?.Player);
            int now = Engine.AppliedFrame;
            int maxFrame = Engine.MaxPeekFrame;

            foreach (var player in players)
            {
                var existing = result.GetResultForPlayer(player);
                if (existing != null && existing.owner != null && existing.IsSuccess()) continue; // KeptByGame
                int channel = InputOverride.ChannelOf(player);
                if (channel < 0) continue;
                var snap = PeekOrigin(channel, now, maxFrame);
                if (snap == null) return;
                bool held = (snap.Bits[interact] & ActionBits.Button) != 0;
                if (held != expectHeld) continue;

                TimingCompensation.SetResult(result, player, EQTEResult.SuccessPerfect);
                LimboUpgrades++;
                Plugin.Log.LogInfo($"[timing] {label} f{now} player {player.id}: upgraded → SuccessPerfect (origin held={held})");
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] {label} compensation failed: {e}");
        }
        finally
        {
            if (allowed != null) TimingCompensation.Limit(result, allowed, label);
        }
    }

    /// <summary>Returns the input snapshot captured while the player was looking at <paramref name="originFrame"/>.</summary>
    private static InputSnapshot PeekOrigin(int channel, int originFrame, int maxFrame)
    {
        InputSnapshot fallback = null;
        for (int applied = originFrame; applied <= maxFrame; applied++)
        {
            var snap = Engine.Peek(applied, channel);
            if (snap == null) return null;
            int orig = Engine.OriginOf(applied);
            if (orig == originFrame) return snap;
            if (orig < originFrame) fallback = snap;
            else break;
        }
        return fallback;
    }

    // ---------------------------------------------------------------- Item Roulette

    private static void RouletteOnHitPrefix(ItemRouletteCarousel __instance)
    {
        if (NativeCode.Is<ItemRouletteCarousel>(__instance)) _inRouletteOnHit = true;
    }

    private static void RouletteOnHitPostfix() => _inRouletteOnHit = false;

    private static void RouletteNearestPrefix(ItemRouletteCarousel __instance, ref Vector3 __0)
    {
        if (!_inRouletteOnHit || !Active || !NativeCode.Is<ItemRouletteCarousel>(__instance)) return;
        try
        {
            // Carousel items move downward (-Y) at spinSpeed. Garl's press arrived Delay frames late, so the item
            // that was at hitPosition when the player pressed has moved down by spinSpeed * delaySec.
            float shift = __instance.spinSpeed * Engine.Delay * GameClock.Step;
            if (shift <= 0f) return;
            __0.y -= shift;
            RouletteAdjusts++;
            Plugin.Log.LogInfo($"[timing] roulette f{Engine.AppliedFrame}: shifted selection by -{shift:F3}y (delay={Engine.Delay}, speed={__instance.spinSpeed:F2})");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] roulette compensation failed: {e}");
        }
    }

    // ---------------------------------------------------------------- Artificer Jump Clock

    private static bool JumpClockHitPrefix(ArtificerJumpClock __instance, ArtificerClockHand __0, CombatTarget __1)
    {
        if (!Active || !NativeCode.Is<ArtificerJumpClock>(__instance) || __instance.finalHitDone) return true;
        try
        {
            if (__0 == null || __1 == null || __instance.mainActor == null || __instance.clockInstance == null) return true;
            if (__1.owner == null || __1.owner.Pointer != __instance.mainActor.Pointer) return true;
            if (__instance.clockInstance.smallHand != null && __0.Pointer == __instance.clockInstance.smallHand.Pointer) return true;
            if (Time.time - __instance.lastPassengerHitAttemptTime < __instance.passengersHitMinDelay) return true;

            var jumpState = __instance.mainActor.stateMachine?.currentState?.TryCast<PlayerJumpClockState>();
            if (jumpState == null || !jumpState.CanGetHit() || jumpState.jumping) return true;

            var player = __instance.mainActor.TryCast<PlayerCombatActor>()?.Player;
            if (player == null) return true;
            var allowed = TeamTiming.ForAttack();
            if (allowed != null && !allowed.Contains(Game.GameBridge.SlotOf(player))) return true;
            int channel = InputOverride.ChannelOf(player);
            int interact = TimingCompensation.InteractIndex();
            if (channel < 0 || interact < 0) return true;

            int now = Engine.AppliedFrame;
            int maxFrame = Engine.MaxPeekFrame;
            for (int applied = now; applied <= maxFrame; applied++)
            {
                var snap = Engine.Peek(applied, channel);
                if (snap == null) return true;
                if ((snap.Bits[interact] & ActionBits.ButtonDown) == 0) continue;
                int origin = Engine.OriginOf(applied);
                if (origin > now) break;

                if (applied > now) Engine.Consume(applied, channel, interact);
                _jumpClockGracePtr = jumpState.Pointer;
                _jumpClockGraceUntilFrame = applied;

                jumpState.jumpInputReleased = false;
                jumpState.jumping = true;
                var pc = jumpState.playerController;
                if (pc?.jumpValues != null) jumpState.jumpVelocity = pc.jumpValues.jumpVelocity;
                pc?.animator?.Play(PlayerAnims.JumpUp, -1, 0f);
                jumpState.UpdateJumping();

                JumpClockRescues++;
                Plugin.Log.LogInfo($"[timing] jump-clock f{now} player {player.id}: rescued jump (press f{applied}, origin f{origin})");
                return false;
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] jump-clock compensation failed: {e}");
        }
        return true;
    }

    private static void JumpClockUpdateJumpingPrefix(PlayerJumpClockState __instance, out bool __state)
    {
        __state = false;
        if (!Active || !NativeCode.Is<PlayerJumpClockState>(__instance)) return;
        if (_jumpClockGracePtr != __instance.Pointer || Engine.AppliedFrame >= _jumpClockGraceUntilFrame) return;
        if (!__instance.jumpInputReleased)
        {
            // Prevent premature half-velocity short-hop cut while the rescued Interact hold is still in flight.
            __instance.jumpInputReleased = true;
            __state = true;
        }
    }

    private static void JumpClockUpdateJumpingPostfix(PlayerJumpClockState __instance, bool __state)
    {
        if (__state && NativeCode.Is<PlayerJumpClockState>(__instance))
            __instance.jumpInputReleased = false;
    }
}
