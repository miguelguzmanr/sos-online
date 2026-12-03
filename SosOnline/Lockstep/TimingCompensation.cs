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
/// Client-side precision for timed inputs (timed hits, timed blocks, timed QTEs).
///
/// Under lockstep every press reaches the game exactly <c>Delay</c> frames after the player made it. The player
/// pressed while looking at frame <c>F - Delay</c> (the press's "origin"). Timing windows in Sea of Stars are about
/// 8 frames, so judging presses when they arrive would make precise timing depend on ping.
///
/// Instead, every timing decision is judged against the moment the player actually pressed:
///  - Timed attacks: the game asks for the result at impact (TimedAttackHandler.GetResult) and collects it
///    asynchronously. That call is deferred by Delay frames, so the game's own logic sees every press
///    exactly as far from the impact as the player made it, before or after it.
///  - Timed blocks: the game asks synchronously when the enemy hit lands (PlayerCombatActor.GetBlockResult).
///    Inputs up to Delay frames ahead are already captured by every peer (they are what players pressed while
///    watching frames up to now), so the verdict is recomputed from press origins with the game's block duration.
///  - Time-to-event QTEs (TimeQTEHandler): windows are evaluated as of Delay frames ago.
/// All of it runs identically on every peer (same inputs, same frame, time deltas only), so the game stays in sync.
/// </summary>
internal static class TimingCompensation
{
    public static bool Enabled = true;

    private static LockstepEngine Engine => Session.Instance.Engine;
    internal static bool Active => Enabled && InputOverride.Active && Engine.Running && Engine.Delay > 0 && Engine.AppliedFrame >= 0;

    [ThreadStatic] private static bool _reentrant;

    public static int DeferredAttacks, BlockChecks, BlockUpgrades, BlockDowngrades, QteUpgrades;
    private static int _interact = -2;
    /// <summary>Origin game-time of each channel's last consumed in-flight block press, so rapid multi-hit enemy attacks inside one block window stay blocked.</summary>
    private static readonly float[] _consumedBlockOrigin = { float.NaN, float.NaN, float.NaN };

    /// <summary>Frame the game last hit an impact (for the test bot): Rewired player id → applied frame.</summary>
    public static readonly Dictionary<int, int> LastImpactFrame = new();

    internal static int InteractIndex()
    {
        if (_interact == -2) _interact = ActionTable.IndexOf("Interact");
        return _interact;
    }

    public static void Reset()
    {
        for (int i = 0; i < _consumedBlockOrigin.Length; i++) _consumedBlockOrigin[i] = float.NaN;
        LastImpactFrame.Clear();
        TimingCompensationMoves.Reset();
        TimingCompensationDlc.Reset();
    }

    public static void Install(Harmony harmony)
    {
        Patch(harmony, typeof(TimedAttackHandler), nameof(TimedAttackHandler.GetResult), nameof(AttackGetResultPrefix), prefix: true);
        Patch(harmony, typeof(PlayerCombatActor), nameof(PlayerCombatActor.GetBlockResult), nameof(BlockResultPostfix), prefix: false);
        // TimeQTEHandler.IsTooEarly / IsOnTime / IsTooLate are inlined into IUpdatableUpdate in IL2CPP; patch
        // IUpdatableUpdate directly for look-ahead before timeout and GetQTEResult for origin-time grading.
        Patch(harmony, typeof(TimeQTEHandler), nameof(TimeQTEHandler.IUpdatableUpdate), nameof(QteUpdatePrefix), prefix: true);
        Patch(harmony, typeof(TimeQTEHandler), nameof(TimeQTEHandler.GetQTEResult), nameof(QteTimePrefix), prefix: true);
        TimingCompensationMoves.Install(harmony);
        TimingCompensationDlc.Install(harmony);
    }

    private static void Patch(Harmony harmony, Type type, string method, string patch, bool prefix)
    {
        var target = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).FirstOrDefault(m => m.Name == method);
        if (target == null) { Plugin.Log.LogWarning($"[timing] {type.Name}.{method} not found"); return; }
        // Never detour native code shared with unrelated methods.
        if (NativeCode.IsFolded(target)) { Plugin.Log.LogWarning($"[timing] {type.Name}.{method} is folded with other methods; not compensated"); return; }
        var hm = new HarmonyMethod(typeof(TimingCompensation).GetMethod(patch, BindingFlags.Static | BindingFlags.NonPublic));
        if (prefix) harmony.Patch(target, prefix: hm); else harmony.Patch(target, postfix: hm);
    }

    // ---------------------------------------------------------------- timed attacks

    private static bool AttackGetResultPrefix(TimedAttackHandler __instance, PlayerCombatMoveDefinition __0, Il2CppSystem.Action<TeamQTEResult> __1)
    {
        if (_reentrant || !NativeCode.Is<TimedAttackHandler>(__instance)) return true;
        try
        {
            var player = __instance.combatActor?.Player;
            if (player != null) LastImpactFrame[player.id] = Engine.AppliedFrame;
        }
        catch { }
        var allowed = TeamTiming.ForAttack();
        if (!Active)
        {
            // No delay to make up for, but Team Timing still limits whose presses count, and the meter shows the result.
            if (allowed == null && !Settings.TimingMeter) return true;
            var cb = __1;
            int impactFrame = UI.TimingMeter.Now;
            float before = __instance.GetBeforeHitWindowDuration(), after = __instance.GetAfterHitWindowDuration();
            _reentrant = true;
            try
            {
                Action<TeamQTEResult> limited = result =>
                {
                    try { if (allowed != null) Limit(result, allowed, "attack"); }
                    catch (Exception e) { Plugin.Log.LogError($"[timing] team timing failed: {e}"); }
                    UI.TimingMeter.Report(UI.TimingMeter.Kind.Hit, impactFrame, before, after, UI.TimingMeter.Grades(result, allowed));
                    cb?.Invoke(result);
                };
                __instance.GetResult(__0, limited);
            }
            finally { _reentrant = false; }
            return false;
        }

        var handler = __instance;
        var move = __0;
        var callback = __1;
        var impact = new Impact
        {
            Frame = Engine.AppliedFrame,
            Time = Time.time,
            BeforeWindow = handler.GetBeforeHitWindowDuration(),
            AfterWindow = handler.GetAfterHitWindowDuration(),
            Owner = handler.combatActor?.Player,
            Allowed = allowed,
        };
        // Judge the impact Delay frames later, when every press made up to the visible impact has arrived. No extra
        // stretch is needed on AfterWindow: waiting AfterWindow from impact + Delay already advances past impact.Time +
        // AfterWindow, so Grade's look-ahead (up to MaxPeekFrame) sees every press made in the after-hit window without
        // doubling the hang on misses.
        _grading = impact;
        Engine.Schedule(impact.Frame + Engine.Delay, () =>
        {
            _reentrant = true;
            try
            {
                Action<TeamQTEResult> graded = result =>
                {
                    try
                    {
                        result = Regrade(result, impact);
                        TeamTiming.NoteLimited(result, impact.Allowed);
                        UI.TimingMeter.Report(UI.TimingMeter.Kind.Hit, impact.Frame, impact.BeforeWindow, impact.AfterWindow, MeterGrades(result, impact.Allowed));
                    }
                    catch (Exception e) { Plugin.Log.LogError($"[timing] attack grading failed: {e}"); }
                    callback?.Invoke(result);
                };
                handler.GetResult(move, graded);
            }
            catch (Exception e) { Plugin.Log.LogError($"[timing] deferred attack result failed: {e}"); }
            finally { _reentrant = false; }
        });
        DeferredAttacks++;
        return false;
    }

    /// <summary>The last timed hit deferred for grading (its panel rows are drawn when it's graded, Delay frames later).</summary>
    private static Impact _grading;

    /// <summary>
    /// The grade of <paramref name="p"/>'s real presses for the hit being graded now (null: none is). The timed-hit
    /// panel shows it for a press Solo Timing hid from the game.
    /// </summary>
    internal static EQTEResult? PanelGrade(Player p)
    {
        if (_grading == null || p == null || Engine.AppliedFrame - _grading.Frame > Engine.Delay + 60) return null;
        int channel = InputOverride.ChannelOf(p);
        if (channel < 0 || channel >= InputOverride.SlotCount) return null;
        try { return Grade(channel, _grading, out _); } catch { return null; }
    }

    private sealed class Impact
    {
        public int Frame;
        public float Time, BeforeWindow, AfterWindow;
        /// <summary>Game time when the deferred judgment ran (the game's post-impact slow-down starts here).</summary>
        public Player Owner;
        /// <summary>Team Timing: the slots whose presses count (null: everyone's, the game's own way).</summary>
        public HashSet<int> Allowed;
    }

    /// <summary>Team Timing: every other player's entry becomes "no press", so only the allowed players' presses count.</summary>
    internal static void Limit(TeamQTEResult result, HashSet<int> allowed, string what)
    {
        var list = result?.results;
        if (list == null || allowed == null) return;
        var entries = new List<(Player owner, EQTEResult verdict)>(list.Count);
        bool changed = false;
        for (int i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            if (entry == null) continue;
            var owner = entry.owner;
            var verdict = entry.result;
            if (owner != null)
            {
                int slot = Game.GameBridge.SlotOf(owner);
                if (slot >= 0 && !allowed.Contains(slot) && verdict != EQTEResult.FailDidNoPress)
                {
                    Plugin.Log.LogInfo($"[timing] {what} f{Engine.AppliedFrame}: P{slot + 1}'s {verdict} doesn't count (Team Timing)");
                    verdict = EQTEResult.FailDidNoPress;
                    changed = true;
                }
            }
            entries.Add((owner, verdict));
        }
        if (changed)
        {
            // Never assign via list[i] = new QTEResult(...): QTEResult is a non-blittable Il2CppSystem.ValueType, so
            // generic List<T>.set_Item passes the boxed object header without unboxing and corrupts the struct entry.
            // TeamQTEResult.AddResult unboxes properly and keeps result.qteId intact.
            list.Clear();
            foreach (var (owner, verdict) in entries)
                result.AddResult(new QTEResult(owner, verdict));
        }
        TeamTiming.NoteLimited(result, allowed);
    }

    /// <summary>Replaces each session player's result with the grade of the presses they actually made.</summary>
    private static TeamQTEResult Regrade(TeamQTEResult result, Impact impact)
    {
        if (result == null) return result;
        var players = new List<Player>();
        if (impact.Owner != null) players.Add(impact.Owner);
        for (int slot = 0; slot < InputOverride.SlotCount; slot++)
        {
            var p = Game.GameBridge.PlayerForSlot(slot);
            if (p == null || players.Any(x => x.id == p.id)) continue;
            var r = result.GetResultForPlayer(p);
            if (r != null && r.owner != null) players.Add(p);
        }

        bool changed = false;
        var grades = new List<(Player p, EQTEResult v)>();
        _lastGrades = grades;
        foreach (var p in players)
        {
            var existing = result.GetResultForPlayer(p);
            EQTEResult game = existing != null && existing.owner != null ? existing.result : EQTEResult.FailDidNoPress;
            int channel = InputOverride.ChannelOf(p);
            int usedFrame = -1;
            EQTEResult mine = channel >= 0 && channel < InputOverride.SlotCount ? Grade(channel, impact, out usedFrame) : game;
            // Never take away a hit the game already counted: it showed the success flash (judged on arrival).
            // A press counts if it was in time when made or when it arrived.
            if (!IsSuccess(mine) && IsSuccess(game)) { mine = game; KeptByGame++; usedFrame = -1; }
            if (impact.Allowed != null && !impact.Allowed.Contains(Game.GameBridge.SlotOf(p))) { mine = EQTEResult.FailDidNoPress; usedFrame = -1; }
            if (IsSuccess(mine) && usedFrame > Engine.AppliedFrame)
            {
                Engine.Consume(usedFrame, channel, InteractIndex());
                UI.TimingMeter.Press(UI.TimingMeter.NumberOf(p), Engine.OriginOf(usedFrame));
            }
            grades.Add((p, mine));
            if (mine != game) changed = true;
            // Always logged (a few lines per battle): comparing both PCs' logs shows whether a battle desync came from timing.
            Plugin.Log.LogInfo($"[timing] attack impact f{impact.Frame} judged f{Engine.AppliedFrame} player {p.id}: game={game} graded={mine}");
        }
        if (!changed) return result;
        foreach (var (p, v) in grades) SetResult(result, p, v);
        AttackRegrades++;
        return result;
    }

    /// <summary>
    /// Sets one player's verdict inside the game's own result. The result keeps its QTE id and every other player's
    /// entry: replacing it with a new pooled result dropped both, and the game crashed reading them in the Mooncradle
    /// training battle (findings §17). Rebuilds <c>results</c> via <c>Clear()</c> + <c>AddResult</c> because generic
    /// <c>List&lt;QTEResult&gt;.set_Item</c> fails to unbox <see cref="QTEResult"/> in Il2CppInterop.
    /// </summary>
    internal static void SetResult(TeamQTEResult result, Player p, EQTEResult verdict)
    {
        var list = result?.results;
        if (list == null) return;
        var entries = new List<(Player owner, EQTEResult verdict)>(list.Count + 1);
        bool replaced = false;
        for (int i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            if (entry == null) continue;
            var owner = entry.owner;
            if (!replaced && owner != null && owner.id == p.id)
            {
                entries.Add((p, verdict));
                replaced = true;
            }
            else
            {
                entries.Add((owner, entry.result));
            }
        }
        if (!replaced)
        {
            result.AddResult(new QTEResult(p, verdict));
            return;
        }
        list.Clear();
        foreach (var (owner, v) in entries)
            result.AddResult(new QTEResult(owner, v));
    }

    public static int AttackRegrades;
    /// <summary>Hits and blocks the mod would have failed but the game had already counted (kept).</summary>
    public static int KeptByGame;

    internal static bool IsSuccess(EQTEResult r) => r is EQTEResult.SuccessBeforeEvent or EQTEResult.SuccessAfterEvent or EQTEResult.SuccessPerfect;

    /// <summary>The grades Regrade made last (the meter's source: the result's rewritten entries don't read back their player).</summary>
    private static List<(Player p, EQTEResult v)> _lastGrades;

    private static List<UI.TimingMeter.Grade> MeterGrades(TeamQTEResult result, HashSet<int> allowed)
    {
        var grades = UI.TimingMeter.Grades(result, allowed);
        foreach (var (p, v) in _lastGrades ?? new())
        {
            int number = UI.TimingMeter.NumberOf(p);
            if (number < 0) continue;
            grades.RemoveAll(g => g.Number == number);
            int slot = Game.GameBridge.SlotOf(p);
            grades.Add(new UI.TimingMeter.Grade(number, v.ToString().StartsWith("Success"),
                allowed == null || allowed.Contains(slot)));
        }
        _lastGrades = null;
        return grades;
    }

    /// <summary>The game's timed-hit rules applied to when the player pressed (measured, see README).</summary>
    private static EQTEResult Grade(int channel, Impact impact, out int usedFrame)
    {
        usedFrame = -1;
        int interact = InteractIndex();
        if (interact < 0) return EQTEResult.FailDidNoPress;
        int minFrame = Math.Max(Engine.StartFrame, impact.Frame - 60);
        int maxFrame = Engine.MaxPeekFrame;
        int latestBeforeApplied = -1, firstAfterApplied = -1;
        float tBefore = 0, afterDelta = 0;
        for (int applied = minFrame; applied <= maxFrame; applied++)
        {
            var snap = Engine.Peek(applied, channel);
            if (snap == null) continue;
            if ((snap.Bits[interact] & ActionBits.ButtonDown) == 0) continue;
            int origin = Engine.OriginOf(applied);
            if (origin <= impact.Frame)
            {
                // Before the impact time runs normally: compare when the player pressed with the visible impact.
                float t = Engine.TimeAt(origin);
                if (!float.IsNaN(t)) { latestBeforeApplied = applied; tBefore = t; }
            }
            else if (firstAfterApplied < 0)
            {
                // The game ends the after-hit window in the first frame whose time is past it, but still takes a
                // press read in that same frame: compare the window with the time of the frame before the press.
                float tPrev = Engine.TimeAt(origin - 1);
                if (float.IsNaN(tPrev)) continue;
                firstAfterApplied = applied;
                afterDelta = tPrev - impact.Time;
            }
        }
        // A press stays valid for BeforeWindow; the impact checks it (measured: 7 frames before the impact succeed, 8 fail).
        if (latestBeforeApplied >= 0 && impact.Time - tBefore <= impact.BeforeWindow)
        {
            usedFrame = latestBeforeApplied;
            return EQTEResult.SuccessBeforeEvent;
        }
        if (firstAfterApplied >= 0 && afterDelta <= impact.AfterWindow)
        {
            usedFrame = firstAfterApplied;
            return EQTEResult.SuccessAfterEvent;
        }
        return EQTEResult.FailDidNoPress;
    }

    // ---------------------------------------------------------------- timed blocks


    /// <summary>--sosonline-noblockpose: a look-ahead block shows no pose, as before (for comparison).</summary>
    private static readonly bool NoBlockPose = TestHarness.TryArg("noblockpose", out _);

    /// <summary>Starts the game's block (pose and flash) for a block counted from a press still in flight; false
    /// when it couldn't, so the meter still says no pose was shown.</summary>
    private static bool PlayBlock(TimedBlockHandler handler, int hit)
    {
        if (handler == null) return true;
        try
        {
            handler.DoBlock();
            Plugin.Log.LogInfo($"[timing] block at f{hit}: block pose played for a press still in flight (blocking={handler.blocking})");
            return false;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[timing] block pose: {e.Message}"); return true; }
    }

    private static void BlockResultPostfix(PlayerCombatActor __instance, ref TeamQTEResult __result)
    {
        if (__result == null || !NativeCode.Is<PlayerCombatActor>(__instance)) return;
        HashSet<int> allowed = null;
        try { allowed = TeamTiming.ForBlock(__instance); }
        catch (Exception e) { Plugin.Log.LogError($"[timing] team timing (block) failed: {e}"); }
        if (!Active)
        {
            TeamTiming.NoteBlockVerdicts(__result);
            if (allowed != null) Limit(__result, allowed, "block");
            try
            {
                var h = __instance.timedBlockHandler;
                UI.TimingMeter.Report(UI.TimingMeter.Kind.Block, UI.TimingMeter.Now, h != null ? h.GetBlockDuration() : 0.133f, 0, UI.TimingMeter.Grades(__result, allowed));
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[timing] meter: {e.Message}"); }
            return;
        }
        bool poseSkipped = false;
        float meterWindow = 0.133f;
        var meterGrades = new List<(Rewired.Player player, bool success)>();
        try
        {
            int interact = InteractIndex();
            if (interact < 0) return;
            // Whose presses count: the game's team block lets every player block (Original); Team Timing may limit
            // it to the blocking character's player. Each of them is judged from their own presses: judging only one
            // (the character's player) left the others' presses to the game, which sees them D frames late.
            var players = new List<Rewired.Player>();
            for (int slot = 0; slot < InputOverride.SlotCount; slot++)
            {
                // With Team Timing, every playing player is judged too: a party-wide attack gives each character its own
                // player's verdict (TeamTiming.ForTarget); this character's result is limited below.
                if (!Game.GameBridge.IsPlaying(slot) && (allowed == null || !allowed.Contains(slot))) continue;
                var p = Game.GameBridge.CoopPlayer(slot)?.Player;
                if (p != null && InputOverride.ChannelOf(p) >= 0) players.Add(p);
            }
            if (players.Count == 0 && __instance.Player != null && InputOverride.ChannelOf(__instance.Player) >= 0) players.Add(__instance.Player);

            var handler = __instance.timedBlockHandler;
            float duration = handler != null ? handler.GetBlockDuration() : 0.133f;
            meterWindow = duration;
            int hit = Engine.AppliedFrame;
            int maxFrame = Engine.MaxPeekFrame;
            int minFrame = Math.Max(Engine.StartFrame, hit - 90);
            // The hit is processed before the block handler ends an expiring block in the same frame, so a block
            // counts if it was still up at the end of the previous frame (measured: presses 0..8 frames before succeed).
            float tHit = Engine.TimeAt(hit);
            float tBeforeHit = Engine.TimeAt(hit - 1);
            if (float.IsNaN(tHit) || float.IsNaN(tBeforeHit)) return;

            var judged = new List<(Rewired.Player player, int channel, bool success, int usedFrame)>();
            foreach (var player in players)
            {
                int channel = InputOverride.ChannelOf(player);
                // Most recent press the player made at or before the hit (as they saw it), looking up to Delay frames ahead.
                bool success = false;
                int usedFrame = -1;
                for (int applied = maxFrame; applied >= minFrame; applied--)
                {
                    var snap = Engine.Peek(applied, channel);
                    if (snap == null)
                    {
                        if (applied > hit) return; // session broke while awaiting in-flight frame; keep game verdict
                        break; // reached the start of buffered history
                    }
                    if ((snap.Bits[interact] & ActionBits.ButtonDown) == 0) continue;
                    int origin = Engine.OriginOf(applied);
                    float tOrigin = Engine.TimeAt(origin);
                    if (float.IsNaN(tOrigin) || tOrigin > tHit) continue; // pressed after the hit
                    success = tBeforeHit - tOrigin <= duration;
                    usedFrame = applied;
                    break;
                }
                // A press we already consumed on an earlier rapid hit stays valid for its full block duration.
                if (!success && channel >= 0 && channel < _consumedBlockOrigin.Length)
                {
                    float prevT = _consumedBlockOrigin[channel];
                    if (!float.IsNaN(prevT) && prevT <= tHit && tBeforeHit - prevT <= duration)
                    {
                        success = true;
                        usedFrame = -1;
                    }
                }
                // Never take away a block the game already counted: it showed the flash and the checkmark (judged
                // on arrival). A press counts if it was in time when made or when it arrived.
                var said = __result.GetResultForPlayer(player);
                if (!success && said != null && said.owner != null && said.IsSuccess()) { success = true; usedFrame = -1; KeptByGame++; }
                judged.Add((player, channel, success, usedFrame));
            }

            bool inFlight = false;
            foreach (var (player, channel, success, usedFrame) in judged)
            {
                meterGrades.Add((player, success));
                var current = __result.GetResultForPlayer(player);
                bool gameSaid = current != null && current.owner != null && current.IsSuccess();
                BlockChecks++;
                if (success && usedFrame > hit)
                {
                    // Don't replay the block late. The meter no longer sees the press in the input, so it's told here.
                    int origin = Engine.OriginOf(usedFrame);
                    float tOrigin = Engine.TimeAt(origin);
                    if (!float.IsNaN(tOrigin) && channel >= 0 && channel < _consumedBlockOrigin.Length)
                        _consumedBlockOrigin[channel] = tOrigin;
                    Engine.Consume(usedFrame, channel, interact);
                    UI.TimingMeter.Press(UI.TimingMeter.NumberOf(player), origin);
                    // Only a press that counts for this character starts its block pose.
                    if (allowed == null || allowed.Contains(Game.GameBridge.SlotOf(player))) inFlight = true;
                }
                if (success == gameSaid)
                {
                    Plugin.Log.LogInfo($"[timing] block at f{hit} by player {player.id}: {(success ? "success" : "fail")} (press at f{usedFrame})");
                    continue;
                }
                var verdict = success ? EQTEResult.SuccessBeforeEvent : EQTEResult.FailDidNoPress;
                SetResult(__result, player, verdict);
                if (success) BlockUpgrades++; else BlockDowngrades++;
                int originLog = usedFrame >= 0 ? Engine.OriginOf(usedFrame) : -1;
                Plugin.Log.LogInfo($"[timing] block at f{hit} by player {player.id}: game={(gameSaid ? "success" : "fail")} → {verdict} (press at f{usedFrame}, origin f{originLog})");
            }
            // The press hasn't reached the game yet, so the character would take the hit with no block pose.
            // Play the game's own block now, on the hit frame (every PC decides this the same way); once, and only
            // when no press already in the game started it.
            bool blockUp = false;
            try { blockUp = handler != null && handler.blocking; } catch { }
            if (inFlight && !blockUp) poseSkipped = NoBlockPose || PlayBlock(handler, hit);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] block compensation failed: {e}");
        }
        finally
        {
            try { TeamTiming.NoteBlockVerdicts(__result); if (allowed != null) Limit(__result, allowed, "block"); }
            catch (Exception e) { Plugin.Log.LogError($"[timing] team timing (block) failed: {e}"); }
            try
            {
                // Each judged player gets the grade made here, whatever the result's entries say.
                var grades = UI.TimingMeter.Grades(__result, allowed);
                foreach (var (player, success) in meterGrades)
                {
                    int number = UI.TimingMeter.NumberOf(player);
                    if (number <= 0) continue;
                    grades.RemoveAll(g => g.Number == number);
                    int slot = Game.GameBridge.SlotOf(player);
                    grades.Add(new UI.TimingMeter.Grade(number, success, TeamTiming.BlockCounts(slot, allowed)));
                }
                UI.TimingMeter.Report(UI.TimingMeter.Kind.Block, Engine.AppliedFrame, meterWindow, 0, grades, poseSkipped);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[timing] meter: {e.Message}"); }
        }
    }

    // ---------------------------------------------------------------- time-to-event QTEs

    private static bool QteUpdatePrefix(TimeQTEHandler __instance)
    {
        if (!Active || !NativeCode.Is<TimeQTEHandler>(__instance)) return true;
        if (__instance.qteDispatched || !__instance.processInputs || __instance.hitTooEarly) return true;
        try
        {
            var qteObj = __instance.qteObject;
            if (qteObj == null) return true;
            float timeToQTE = qteObj.TimeToQTE();
            // Only look ahead on the timeout frame so normal frames incur zero Peek overhead.
            if (!__instance.IsTooLate(timeToQTE)) return true;

            var player = __instance.owner?.Player;
            if (player == null) return true;
            int channel = InputOverride.ChannelOf(player);
            int interact = InteractIndex();
            if (channel < 0 || interact < 0) return true;

            int now = Engine.AppliedFrame;
            int maxFrame = Engine.MaxPeekFrame;
            // Include `now`: the game checks IsTooLate before GetInteractDown, so a press arriving on the timeout frame
            // itself (made Delay frames earlier while the window was still open) would otherwise be dropped.
            for (int applied = now; applied <= maxFrame; applied++)
            {
                var snap = Engine.Peek(applied, channel);
                if (snap == null) return true;
                if ((snap.Bits[interact] & ActionBits.ButtonDown) == 0) continue;
                int origin = Engine.OriginOf(applied);
                float tOrigin = Engine.TimeAt(origin);
                if (float.IsNaN(tOrigin)) continue;
                float originTimeToQTE = timeToQTE + (Time.time - tOrigin);
                if (__instance.IsTooEarly(originTimeToQTE) || __instance.IsTooLate(originTimeToQTE)) continue;

                if (applied > now) Engine.Consume(applied, channel, interact);
                QTEResult res;
                _reentrant = true;
                try { res = __instance.GetQTEResult(originTimeToQTE); }
                finally { _reentrant = false; }
                __instance.onQTE?.Invoke(__instance, res);
                __instance.qteDispatched = true;
                QteUpgrades++;
                Plugin.Log.LogInfo($"[timing] time-qte f{now} player {player.id}: rescued {res.result} (press f{applied}, origin f{origin}, dt={originTimeToQTE:F3})");
                return false;
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[timing] time-qte look-ahead failed: {e}");
        }
        return true;
    }

    private static void QteTimePrefix(TimeQTEHandler __instance, ref float __0)
    {
        if (_reentrant || !Active || !NativeCode.Is<TimeQTEHandler>(__instance)) return;
        float then = Engine.TimeAt(Engine.OriginOf(Engine.AppliedFrame));
        if (float.IsNaN(then)) return;
        // Time to the event as it was when the player pressed (origin of this frame's inputs).
        __0 += Time.time - then;
    }
}
