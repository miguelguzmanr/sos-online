using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SosOnline.Game;
using SosOnline.Net;
using SosOnline.UI;

namespace SosOnline.Lockstep;

/// <summary>
/// Team Timing (a host setting, changeable during co-op from the next battle on): whose presses count for a timed hit
/// or block.
///
/// The game's own way (Original): every timed hit and block collects one result per player (<c>TeamQTEResult</c>),
/// and the best one counts, so anyone's press can land anyone's hit ("team Timed Hit or Block" in the game's Feats).
/// Hits Only keeps that for hits; a block counts only from the player who controls the blocking character. None also
/// limits hits: the player who has the turn times its attacks; a combo is timed by the players of its characters, and
/// by a player who got a turn passed to them that round. Characters nobody plays stay team-timed in every mode.
///
/// Two layers, both on synced state only, so every PC decides the same on the same frame:
///  - The verdict: other players' entries in the game's result become "no press" (<see cref="TimingCompensation"/>).
///  - What the players see: while a limited timed input runs, Interact reads as not pressed for the other players
///    (<see cref="Hides"/>), so their presses show no block pose, star or sound. During an attack that covers the
///    whole move (every QTE of a skill or combo); during an enemy's turn it applies inside each character's block
///    handler, so one press blocks only for the presser's own character.
/// </summary>
internal static class TeamTiming
{
    public enum Modes : byte { Original = 0, HitsOnly = 1, None = 2 }

    /// <summary>The session's rule (the host's setting; Original outside a session).</summary>
    public static Modes Mode { get; private set; } = Modes.Original;
    /// <summary>The rule of the battle running now: <see cref="Mode"/> as it was when the battle started.</summary>
    public static Modes Battle { get; private set; } = Modes.Original;

    /// <summary>Host setting: when Team Timing limits who presses, one counted success earns the full team bonus.</summary>
    public static bool Bonus { get; private set; }
    /// <summary>The Team Bonus rule of the battle running now: <see cref="Bonus"/> as it was when the battle started.</summary>
    public static bool BonusBattle { get; private set; }

    /// <summary>Which players have Solo Timing on (bit N for slot N): their characters react only to their own presses.</summary>
    public static byte SoloMask { get; private set; }
    /// <summary>The Solo Timing of the battle running now: <see cref="SoloMask"/> as it was when the battle started.</summary>
    public static byte SoloBattle { get; private set; }

    private static Session S => Session.Instance;
    private static bool Running => S.Engine.Running;
    private static int Frame => Running ? S.Engine.AppliedFrame : -1;

    /// <summary>Slots a turn was passed to (<see cref="BattleTurns.CmdPass"/>), with the round it happened in.</summary>
    private static readonly Dictionary<int, int> PassedIn = new();
    /// <summary>Slots that may time the attack running now (null: everyone).</summary>
    private static HashSet<int> _attack;
    /// <summary>Slots that may press inside the timed input running now (null: no limit). Set around one handler.</summary>
    [ThreadStatic] private static HashSet<int> _context;
    private static int _interact = -2;
    /// <summary>QTE ids limited by Team Timing whose single counted success should earn the full team bonus: qteId → (extra, playing).</summary>
    private static readonly Dictionary<int, (int extra, int playing)> _boostedQte = new();
    private static readonly HashSet<int> _loggedBoost = new();

    public static void SetRule(Modes mode)
    {
        if (Mode != mode) Plugin.Log.LogInfo($"[teamtiming] rule {mode}");
        Mode = mode;
        if (!GameBridge.InBattle) Battle = mode;
    }

    public static void SetBonus(bool on)
    {
        if (Bonus != on) Plugin.Log.LogInfo($"[teamtiming] bonus {(on ? "On" : "Off")}");
        Bonus = on;
        if (!GameBridge.InBattle) BonusBattle = on;
    }

    public static void SetSolo(byte mask)
    {
        if (SoloMask != mask) Plugin.Log.LogInfo($"[teamtiming] solo timing {SoloText(mask)}");
        SoloMask = mask;
        if (!GameBridge.InBattle) SoloBattle = mask;
    }

    private static string SoloText(byte mask) => mask == 0 ? "nobody" : string.Join(",", Enumerable.Range(0, 8).Where(s => (mask >> s & 1) != 0).Select(s => $"P{s + 1}"));

    /// <summary>On the scheduled frame on every PC (a scheduled event, <c>SoloTimingEvent</c>): a player changed Solo Timing.</summary>
    public static void ApplySolo(byte mask, int frame)
    {
        SetSolo(mask);
        Plugin.Log.LogInfo($"[teamtiming] f{frame} solo timing now {SoloText(mask)}{(GameBridge.InBattle ? " (from the next battle)" : "")}");
    }

    public static void Reset()
    {
        PassedIn.Clear();
        _attack = null;
        _context = null;
        _boostedQte.Clear();
        _loggedBoost.Clear();
        Battle = Mode;
        BonusBattle = Bonus;
        SoloBattle = SoloMask;
    }

    /// <summary>On the scheduled frame on every PC (a scheduled event, <c>TeamTimingEvent</c>): the host changed the setting during co-op.</summary>
    public static void Apply(Modes mode, int frame)
    {
        bool changed = mode != Mode;
        SetRule(mode);
        Plugin.Log.LogInfo($"[teamtiming] f{frame} the host set {mode}{(GameBridge.InBattle ? " (from the next battle)" : "")}");
        if (changed && !S.CatchingUp) Toast.Show($"{SettingLabels.TeamTiming}: {SettingLabels.TeamTimingValue(mode)} from the next battle");
    }

    /// <summary>On the scheduled frame on every PC (a scheduled event, <c>TeamBonusEvent</c>): the host changed Team Bonus during co-op.</summary>
    public static void ApplyBonus(bool on, int frame)
    {
        bool changed = on != Bonus;
        SetBonus(on);
        Plugin.Log.LogInfo($"[teamtiming] f{frame} the host set bonus {(on ? "On" : "Off")}{(GameBridge.InBattle ? " (from the next battle)" : "")}");
        if (changed && !S.CatchingUp) Toast.Show($"{SettingLabels.TeamBonus}: {SettingLabels.OnOff(on)} from the next battle");
    }

    public static void Install(Harmony harmony)
    {
        // Every player move starts here (AwardMPOnPlayerCombatMoveConfirmation missed 2 of 5 in a test battle).
        Patch(harmony, typeof(EncounterController), nameof(EncounterController.DoCombatMove), nameof(MoveStartedPrefix), true);
        Patch(harmony, typeof(EncounterController), nameof(EncounterController.OnPlayerCharacterTurnDone), nameof(AttackDonePrefix), true);
        Patch(harmony, typeof(EncounterController), nameof(EncounterController.OnEnemiesTurn), nameof(AttackDonePrefix), true);
        Patch(harmony, typeof(TimedBlockHandler), nameof(TimedBlockHandler.IUpdatableUpdate), nameof(BlockUpdatePrefix), true);
        Patch(harmony, typeof(TimedBlockHandler), nameof(TimedBlockHandler.IUpdatableUpdate), nameof(BlockUpdatePostfix), false);
        Patch(harmony, typeof(SinglePlayerPlusBlock), nameof(SinglePlayerPlusBlock.IUpdatableUpdate), nameof(SppBlockUpdatePrefix), true);
        Patch(harmony, typeof(SinglePlayerPlusBlock), nameof(SinglePlayerPlusBlock.IUpdatableUpdate), nameof(BlockUpdatePostfix), false);
        Patch(harmony, typeof(TimedHitPlayerUI), nameof(TimedHitPlayerUI.AddResult), nameof(PanelRowPrefix), true);
        Patch(harmony, typeof(TimedHitPlayerUI), nameof(TimedHitPlayerUI.AddResult), nameof(PanelRowPostfix), false);
        Patch(harmony, typeof(TimedHitUI), nameof(TimedHitUI.ClearUIs), nameof(PanelClearPostfix), false);
        Patch(harmony, typeof(TeamQTEResult), nameof(TeamQTEResult.GetSuccessCount), nameof(SuccessCountPostfix), false);
        Patch(harmony, typeof(AbstractTimedAttackHandler), nameof(AbstractTimedAttackHandler.IUpdatableUpdate), nameof(AttackUpdatePrefix), true);
        Patch(harmony, typeof(AbstractTimedAttackHandler), nameof(AbstractTimedAttackHandler.IUpdatableUpdate), nameof(BlockUpdatePostfix), false);
        Patch(harmony, typeof(SinglePlayerPlusBlock), nameof(SinglePlayerPlusBlock.DoBlock), nameof(DoBlockPrefix), true);
        Patch(harmony, typeof(SinglePlayerPlusBlock), nameof(SinglePlayerPlusBlock.DoBlock), nameof(DoBlockPostfix), false);
        // Each character hit by a block gets its own result: the game passes one result to every target's HitData.
        Patch(harmony, typeof(HitData), nameof(HitData.SetQTEResult), nameof(SetQteResultPrefix), true);
        Patch(harmony, typeof(CombatDamage), nameof(CombatDamage.PrepareData), nameof(HitDataPrefix), true);
        Patch(harmony, typeof(PlayerCombatTarget), nameof(PlayerCombatTarget.ApplyHitImpact), nameof(HitDataPrefix), true);
        Patch(harmony, typeof(PlayerCombatTarget), nameof(PlayerCombatTarget.HitHP), nameof(HitDataPrefix), true);
    }

    private static void Patch(Harmony harmony, Type type, string method, string patch, bool prefix)
    {
        var target = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).FirstOrDefault(m => m.Name == method);
        if (target == null) { Plugin.Log.LogWarning($"[teamtiming] {type.Name}.{method} not found"); return; }
        if (NativeCode.IsFolded(target)) { Plugin.Log.LogWarning($"[teamtiming] {type.Name}.{method} is folded with other methods; not patched"); return; }
        var hm = new HarmonyMethod(typeof(TeamTiming).GetMethod(patch, BindingFlags.Static | BindingFlags.NonPublic));
        if (prefix) harmony.Patch(target, prefix: hm); else harmony.Patch(target, postfix: hm);
    }

    /// <summary>Every applied frame: a battle takes the rule it starts with.</summary>
    public static void OnFrame(int frame)
    {
        if (GameBridge.InBattle) return;
        if (Battle != Mode) Plugin.Log.LogInfo($"[teamtiming] f{frame} battles now use {Mode}");
        if (BonusBattle != Bonus) Plugin.Log.LogInfo($"[teamtiming] f{frame} battles now use bonus {(Bonus ? "On" : "Off")}");
        if (SoloBattle != SoloMask) Plugin.Log.LogInfo($"[teamtiming] f{frame} battles now use solo timing {SoloText(SoloMask)}");
        Battle = Mode;
        BonusBattle = Bonus;
        SoloBattle = SoloMask;
        PassedIn.Clear();
        _attack = null;
        _moveOwner = -1;
        _boostedQte.Clear();
        _loggedBoost.Clear();
        _verdicts = null;
        _perTarget.Clear();
        _teamCopies.Clear();
    }

    private static bool Limited => Running && S.Engine.Occupied.Count(o => o) > 1;

    // ---------------------------------------------------------------- who may press

    /// <summary>Slots whose presses count for this block (null: everyone).</summary>
    public static HashSet<int> ForBlock(PlayerCombatActor actor)
    {
        if (!Limited || Battle == Modes.Original) return null;
        int owner = BattleTurns.OwnerSlot(IdOf(actor));
        return owner < 0 ? null : new HashSet<int> { owner };
    }

    /// <summary>Slots whose presses count for the attack running now (null: everyone).</summary>
    public static HashSet<int> ForAttack() => Limited && Battle == Modes.None ? _attack : null;

    /// <summary>A player move starts (the player who has the turn chose it, BattleTurns).</summary>
    private static void MoveStartedPrefix(EncounterController __instance)
    {
        if (!Running || !NativeCode.Is<EncounterController>(__instance)) return;
        _attack = null;
        _moveOwner = -1;
        try
        {
            var m = __instance.SelectedCombatMove;
            var a = m?.mainActor?.TryCast<PlayerCombatActor>();
            if (a != null && !(m.comboPointCost > 0 || m.isUlt)) _moveOwner = BattleTurns.OwnerSlot(IdOf(a));
        }
        catch { _moveOwner = -1; }
        if (!Limited || Battle != Modes.None) return;
        try
        {
            var move = __instance.SelectedCombatMove;
            var actor = move?.mainActor?.TryCast<PlayerCombatActor>();
            if (actor == null) return; // not a party member's move
            string actorId = IdOf(actor);
            // Party AI stays team-timed: a character nobody plays, unless the host gave its turn to someone.
            int slot = BattleTurns.CurrentSlot;
            if (slot < 0 || (BattleTurns.OwnerSlot(actorId) < 0 && !BattleTurns.Given)) return;
            var allowed = new HashSet<int> { slot };
            bool combo = move != null && (move.comboPointCost > 0 || move.isUlt);
            if (combo)
            {
                foreach (string id in ComboCharacters(move, actorId))
                {
                    int owner = BattleTurns.OwnerSlot(id);
                    if (owner >= 0) allowed.Add(owner);
                }
                int round = Round(__instance);
                foreach (var (s, r) in PassedIn) if (r == round) allowed.Add(s);
            }
            _attack = allowed;
            Plugin.Log.LogInfo($"[teamtiming] f{Frame} {(combo ? "combo" : "move")} by {actorId}: timed by {string.Join(", ", allowed.OrderBy(s => s).Select(s => $"P{s + 1}"))}");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] move confirmed: {e.Message}"); _attack = null; }
    }

    private static void AttackDonePrefix(EncounterController __instance)
    {
        if (Running && NativeCode.Is<EncounterController>(__instance)) { _attack = null; _moveOwner = -1; }
    }

    /// <summary>The player who owns the character of the single-character move running now (-1: none, or a combo).</summary>
    private static int _moveOwner = -1;

    /// <summary>
    /// Solo Timing on timed hits: the co-op attack handler (SinglePlayerPlusAttack) turns every player's press into the
    /// character's timed-hit move. When the acting character's player has Solo Timing on, the other players' Interact
    /// reads as not pressed inside it, so only their own press moves it. The others' presses still count: the hit is
    /// graded from every player's real presses (TimingCompensation.Regrade). Combos stay as the game has them.
    /// </summary>
    private static void AttackUpdatePrefix(AbstractTimedAttackHandler __instance)
    {
        if (!Running || _moveOwner < 0 || _context != null || !SoloTimingOf(_moveOwner)) return;
        if (Limited && Battle == Modes.None) return; // ForAttack already limits who presses
        if (!NativeCode.Is<SinglePlayerPlusAttack>(__instance)) return;
        _context = new HashSet<int> { _moveOwner };
    }

    /// <summary>BattleTurns gave the current turn to <paramref name="slot"/> by a pass (synced: on the command's frame).</summary>
    public static void OnPassed(int slot)
    {
        try { PassedIn[slot] = Round(GameBridge.Combat?.currentEncounter?.controller); } catch { PassedIn[slot] = -1; }
    }

    private static int Round(EncounterController ctrl)
    {
        try { return ctrl?.roundElapsed ?? -1; } catch { return -1; }
    }

    /// <summary>
    /// The characters a combo needs, from the game's move definition (the one whose prefab the selected move runs);
    /// every party member when the definition isn't found. Read from game data, the same on every PC.
    /// </summary>
    private static IEnumerable<string> ComboCharacters(SelectedCombatMove move, string actorId)
    {
        var ids = new List<string> { actorId };
        bool found = false;
        try
        {
            var prefab = move.combatMovePrefab;
            if (prefab != null)
                foreach (var def in UnityEngine.Resources.FindObjectsOfTypeAll<PlayerCombatMoveDefinition>())
                {
                    if (def == null || def.combatMovePrefab == null || def.combatMovePrefab.Pointer != prefab.Pointer) continue;
                    var req = def.requiredCharacters;
                    if (req != null) for (int i = 0; i < req.Count; i++) if (req[i] != null) ids.Add(req[i].characterId);
                    found = true;
                    break;
                }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] combo characters: {e.Message}"); }
        if (!found)
        {
            try
            {
                var actors = GameBridge.Combat?.currentEncounter?.playerActors;
                if (actors != null) for (int i = 0; i < actors.Count; i++) ids.Add(IdOf(actors[i]));
            }
            catch { }
        }
        return ids.Where(id => !string.IsNullOrEmpty(id)).Distinct();
    }

    public static string IdOf(CombatActor actor)
    {
        try { return actor?.TryCast<PlayerCombatActor>()?.characterDefinitionId?.characterId ?? ""; }
        catch { return ""; }
    }

    // ---------------------------------------------------------------- what the players see

    private static void BlockUpdatePrefix(TimedBlockHandler __instance)
    {
        if (!Limited || Battle == Modes.Original || !NativeCode.Is<TimedBlockHandler>(__instance)) return;
        try { _context = ForBlock(__instance.combatActor); } catch { _context = null; }
    }

    /// <summary>
    /// In co-op (isMultiplayerBlockActive), TimedBlockHandler.IUpdatableUpdate returns immediately and every player's
    /// block press is read by SinglePlayerPlusBlock.IUpdatableUpdate instead. Restrict it to the owners of the current
    /// block targets so non-allowed players' presses don't trigger block poses or flashes on Hits Only / None.
    /// </summary>
    private static void SppBlockUpdatePrefix(SinglePlayerPlusBlock __instance)
    {
        if (!Limited || Battle == Modes.Original || !NativeCode.Is<SinglePlayerPlusBlock>(__instance)) return;
        try
        {
            var targets = __instance.blockTargets;
            if (targets == null || targets.Count == 0) return;
            var allowed = new HashSet<int>();
            _blockFrame = Frame;
            for (int i = 0; i < targets.Count; i++)
            {
                var who = ForBlock(targets[i]);
                if (who == null) { _context = null; _blockOwners = null; return; } // at least one unowned character: anyone may block
                foreach (int s in who) allowed.Add(s);
            }
            _context = allowed;
            _blockOwners = allowed;
        }
        catch { _context = null; }
    }

    private static void BlockUpdatePostfix() => _context = null;

    // ---------------------------------------------------------------- whose press moves which character

    /// <summary>Solo Timing (a player's own setting, synced to every PC): their character reacts only to their own presses.</summary>
    public static bool SoloTimingOf(int slot) => Running && slot >= 0 && slot < 8 && (SoloBattle >> slot & 1) != 0;

    /// <summary>Whether <paramref name="target"/>'s character blocks (pose and flash) for a press by <paramref name="slot"/>.</summary>
    private static bool ReactsTo(CombatActor target, int slot)
    {
        int owner = BattleTurns.OwnerSlot(IdOf(target));
        if (owner < 0 || owner == slot) return true; // nobody plays it: anyone's press moves it
        if (Limited && Battle != Modes.Original) return false; // Team Timing: only its player's block counts
        return !SoloTimingOf(owner);
    }

    /// <summary>Targets taken out of the co-op block for this DoBlock, with the full list to put back.</summary>
    private static List<PlayerCombatActor> _allTargets;

    /// <summary>
    /// SinglePlayerPlusBlock.DoBlock starts one block pose for every character the attack hits, whoever pressed: one
    /// player's press braced all three (probe 2026-12-03). The characters that don't react to this frame's pressers
    /// are left out of the call and put back after it. Synced input only, so every PC leaves out the same ones.
    /// </summary>
    private static void DoBlockPrefix(SinglePlayerPlusBlock __instance)
    {
        _allTargets = null;
        if (!Running || !NativeCode.Is<SinglePlayerPlusBlock>(__instance)) return;
        if (!(Limited && Battle != Modes.Original) && !Enumerable.Range(0, InputOverride.SlotCount).Any(SoloTimingOf)) return;
        try
        {
            var targets = __instance.blockTargets;
            if (targets == null || targets.Count < 1) return;
            int interact = ActionTable.IndexOf("Interact");
            var pressers = new List<int>();
            for (int slot = 0; slot < InputOverride.SlotCount && interact >= 0; slot++)
            {
                if (!GameBridge.IsPlaying(slot)) continue;
                int channel = InputOverride.ChannelOf(GameBridge.CoopPlayer(slot)?.Player);
                var snap = channel >= 0 ? InputOverride.Current[channel] : null;
                if (snap != null && (snap.Bits[interact] & ActionBits.ButtonDown) != 0) pressers.Add(slot);
            }
            if (pressers.Count == 0) return; // not started by a press this frame: leave the game's call alone
            var all = new List<PlayerCombatActor>();
            var keep = new List<PlayerCombatActor>();
            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                all.Add(t);
                if (t != null && pressers.Any(slot => ReactsTo(t, slot))) keep.Add(t);
            }
            if (keep.Count == all.Count) return;
            Plugin.Log.LogInfo($"[teamtiming] f{Frame} block pose by P{string.Join(",P", pressers.Select(s => s + 1))}: only {string.Join(", ", keep.Select(IdOf))}");
            targets.Clear();
            foreach (var t in keep) targets.Add(t);
            _allTargets = all;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] block pose: {e.Message}"); }
    }

    private static void DoBlockPostfix(SinglePlayerPlusBlock __instance)
    {
        if (_allTargets == null) return;
        try
        {
            var targets = __instance.blockTargets;
            targets.Clear();
            foreach (var t in _allTargets) targets.Add(t);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] block pose: {e.Message}"); }
        _allTargets = null;
    }

    // ---------------------------------------------------------------- one block result per character

    /// <summary>The players who own the characters of the co-op block running now (null: anyone, an unowned one is hit), and its frame.</summary>
    private static HashSet<int> _blockOwners;
    private static int _blockFrame = -10;

    /// <summary>Whether <paramref name="slot"/>'s block press counts for one of the characters being hit (the meter's "counted").</summary>
    public static bool BlockCounts(int slot, HashSet<int> allowed)
    {
        if (Frame - _blockFrame <= 2) return _blockOwners == null || _blockOwners.Contains(slot);
        return allowed == null || allowed.Contains(slot);
    }

    /// <summary>Every player's verdict for the block graded last (before it was limited to its character), and its QTE.</summary>
    private static List<(Rewired.Player owner, EQTEResult verdict)> _verdicts;
    private static int _verdictQte = -1;
    /// <summary>Each character's own copy of that result, by character.</summary>
    private static readonly Dictionary<IntPtr, TeamQTEResult> _perTarget = new();
    /// <summary>
    /// QTE ids of the copies for characters nobody plays: team-timed, so Team Bonus doesn't add to them. An id, not
    /// the object: the game copies a result by value into each damage calculation (probe 2026-12-03).
    /// </summary>
    private static readonly HashSet<int> _teamCopies = new();
    private const int TeamQteOffset = 1_000_000;

    /// <summary>
    /// The game asked one character for the block result (PlayerCombatActor.GetBlockResult) and judged every player's
    /// press into it: kept here before it is limited to that character's player, for the other characters it hits.
    /// </summary>
    public static void NoteBlockVerdicts(TeamQTEResult result)
    {
        if (result == null || !Limited || Battle == Modes.Original) return;
        try
        {
            var list = result.results;
            var verdicts = new List<(Rewired.Player, EQTEResult)>();
            for (int i = 0; list != null && i < list.Count; i++)
            {
                var e = list[i];
                if (e != null && e.owner != null) verdicts.Add((e.owner, e.result));
            }
            _verdicts = verdicts;
            _verdictQte = result.QteId;
            _perTarget.Clear();
            _teamCopies.Clear();
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] block verdicts: {e.Message}"); }
    }

    /// <summary>
    /// The result <paramref name="target"/>'s character gets for the block graded last: its own player's verdict
    /// (Team Bonus counts it as the whole team's), or every player's for a character nobody plays. A party-wide
    /// attack hands every character the same result, so one player's block protected everyone (playtest 2026-12-02).
    /// </summary>
    public static TeamQTEResult ForTarget(TeamQTEResult result, CombatTarget target)
    {
        if (result == null || _verdicts == null || target == null || !Limited || Battle == Modes.Original) return result;
        try
        {
            if (result.QteId != _verdictQte || _perTarget.ContainsValue(result)) return result;
            var actor = target.TryCast<PlayerCombatTarget>()?.GetOwner();
            if (actor == null) return result;
            if (_perTarget.TryGetValue(actor.Pointer, out var mine) && (mine.QteId == _verdictQte || mine.QteId == _verdictQte + TeamQteOffset)) return mine;
            var copy = result.GetPooledCopy();
            var allowed = ForBlock(actor);
            if (allowed == null)
            {
                copy.qteId = _verdictQte + TeamQteOffset;
                _teamCopies.Add(copy.qteId);
            }
            foreach (var (owner, verdict) in _verdicts) TimingCompensation.SetResult(copy, owner, verdict);
            if (allowed != null) TimingCompensation.Limit(copy, allowed, "block");
            _perTarget[actor.Pointer] = copy;
            Plugin.Log.LogInfo($"[teamtiming] f{Frame} block for {IdOf(actor)}: counts as {copy.GetSuccessCount()} success(es), from {(allowed == null ? "everyone (nobody plays it)" : "P" + (allowed.First() + 1))}");
            return copy;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] block for a character: {e.Message}"); return result; }
    }

    private static void SetQteResultPrefix(HitData __instance, ref TeamQTEResult __0)
    {
        if (_verdicts == null || __0 == null || !NativeCode.Is<HitData>(__instance)) return;
        try { __0 = ForTarget(__0, __instance.target); } catch { }
    }

    private static void HitDataPrefix(HitData __0)
    {
        if (_verdicts == null || __0 == null) return;
        try
        {
            var q = __0.qteResult;
            var mine = ForTarget(q, __0.target);
            if (mine != null && q != null && mine.Pointer != q.Pointer) __0.qteResult = mine;
        }
        catch { }
    }

    // ---------------------------------------------------------------- the timed-hit panel

    /// <summary>The players whose presses counted for the hit or block graded last, and its frame.</summary>
    private static (HashSet<int> allowed, int frame) _lastNoted;

    private static int PlayingCount()
    {
        int n = 0;
        for (int slot = 0; slot < InputOverride.SlotCount; slot++)
            if (GameBridge.IsPlaying(slot)) n++;
        return n;
    }

    /// <summary>TimingCompensation limited a result to <paramref name="allowed"/> (the panel hides the others).</summary>
    public static void NoteLimited(TeamQTEResult result, HashSet<int> allowed)
    {
        if (result == null || allowed == null) return;
        _lastNoted = (allowed, Frame);
        if (!BonusBattle) return;
        int playing = PlayingCount();
        if (playing > allowed.Count)
        {
            if (_boostedQte.Count > 64) _boostedQte.Clear();
            _boostedQte[result.QteId] = (playing - allowed.Count, playing);
        }
    }

    /// <summary>
    /// Team Bonus: when Team Timing limits who presses and <see cref="BonusBattle"/> is on, one counted success
    /// earns the same <c>GetSuccessCount</c> as if all playing players had succeeded (extra-player hit/skill/heal
    /// bonuses, double-block bonus, and triple-block cancel).
    /// </summary>
    private static void SuccessCountPostfix(TeamQTEResult __instance, ref int __result)
    {
        if (!Running || !Limited || !BonusBattle || Battle == Modes.Original || __result <= 0 || !NativeCode.Is<TeamQTEResult>(__instance)) return;
        if (_teamCopies.Count > 0 && _teamCopies.Contains(__instance.QteId)) return; // a character nobody plays: team-timed, no bonus
        try
        {
            int orig = __result;
            int boosted = orig;
            if (_boostedQte.TryGetValue(__instance.QteId, out var info))
            {
                boosted = Math.Min(info.playing, orig + info.extra);
            }
            else
            {
                // Fallback for limited attacks whose move evaluates without calling TimingCompensation.Limit.
                var allowed = ForAttack();
                if (allowed != null)
                {
                    int playing = PlayingCount();
                    if (playing > allowed.Count)
                        boosted = Math.Min(playing, orig + (playing - allowed.Count));
                }
            }
            if (boosted > orig)
            {
                __result = boosted;
                if (_loggedBoost.Add(__instance.QteId))
                    Plugin.Log.LogInfo($"[teamtiming] f{Frame} team bonus: successes {orig} -> {boosted}");
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] team bonus: {e.Message}"); }
    }

    /// <summary>Panel rows hidden because their player's press didn't count; shown again when it counts or the panel clears.</summary>
    private static readonly HashSet<IntPtr> HiddenRows = new();

    [ThreadStatic] private static bool _panelInner, _panelSkip;

    /// <summary>
    /// Solo Timing hid another player's press from the game during a timed hit (no move for it), but the press still
    /// counts: the panel shows the grade of their real press instead of the game's "no press".
    /// </summary>
    private static bool PanelRowPrefix(TimedHitPlayerUI __instance, QTEResult __0)
    {
        if (_panelInner || __0 == null || __0.owner == null || __0.result != EQTEResult.FailDidNoPress) return true;
        if (_moveOwner < 0 || !SoloTimingOf(_moveOwner) || (Limited && Battle == Modes.None)) return true;
        if (!NativeCode.Is<TimedHitPlayerUI>(__instance)) return true;
        try
        {
            int slot = GameBridge.SlotOf(__0.owner);
            if (slot < 0 || slot == _moveOwner) return true;
            var graded = TimingCompensation.PanelGrade(__0.owner);
            if (graded == null || !TimingCompensation.IsSuccess(graded.Value)) return true;
            _panelInner = true;
            try { __instance.AddResult(new QTEResult(__0.owner, graded.Value)); }
            finally { _panelInner = false; }
            _panelSkip = true;
            Plugin.Log.LogInfo($"[teamtiming] f{Frame} panel: P{slot + 1}'s press counted ({graded.Value}; Solo Timing kept it from moving P{_moveOwner + 1}'s character)");
            return false;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] panel: {e.Message}"); return true; }
    }

    /// <summary>
    /// The game's timed-hit panel (right side, a row per player) showed a cross for a player whose press didn't count,
    /// which reads as a miss. Their row is hidden instead, and comes back with the first result that is theirs to
    /// time. Only drawn: nothing synced reads the panel.
    /// </summary>
    private static void PanelRowPostfix(TimedHitPlayerUI __instance, QTEResult __0)
    {
        if (_panelSkip && !_panelInner) { _panelSkip = false; return; } // the prefix drew this row itself
        if (__0 == null || __0.owner == null || !NativeCode.Is<TimedHitPlayerUI>(__instance)) return;
        try
        {
            var go = __instance.gameObject;
            bool hide = false;
            if (Limited && Battle != Modes.Original && __0.result == EQTEResult.FailDidNoPress)
            {
                var allowed = _lastNoted.allowed != null && Frame - _lastNoted.frame <= 30 ? _lastNoted.allowed : _context ?? ForAttack();
                int slot = GameBridge.SlotOf(__0.owner);
                hide = allowed != null && slot >= 0 && !allowed.Contains(slot);
                if (hide && go.activeSelf) Plugin.Log.LogInfo($"[teamtiming] f{Frame} panel: P{slot + 1}'s row hidden (their press didn't count)");
            }
            if (hide) { if (go.activeSelf) { go.SetActive(false); HiddenRows.Add(go.Pointer); } }
            else if (HiddenRows.Remove(go.Pointer)) go.SetActive(true);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] panel: {e.Message}"); }
    }

    /// <summary>The panel clears (a new battle or input): every row the mod hid comes back.</summary>
    private static void PanelClearPostfix(TimedHitUI __instance)
    {
        if (HiddenRows.Count == 0 || !NativeCode.Is<TimedHitUI>(__instance)) return;
        try
        {
            var rows = __instance.playersUIs;
            for (int i = 0; rows != null && i < rows.Count; i++)
                if (rows[i] != null && HiddenRows.Remove(rows[i].gameObject.Pointer)) rows[i].gameObject.SetActive(true);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[teamtiming] panel: {e.Message}"); }
    }

    /// <summary>
    /// Synced input getters ask this first: Interact reads as not pressed for a player whose press wouldn't count, so
    /// the game shows nothing for it.
    /// </summary>
    public static bool Hides(Rewired.Player p, int actionIndex)
    {
        var allowed = _context ?? ForAttack();
        if (allowed == null) return false;
        if (_interact == -2) _interact = ActionTable.IndexOf("Interact");
        if (actionIndex != _interact || actionIndex < 0) return false;
        int slot = GameBridge.SlotOf(p);
        return slot >= 0 && !allowed.Contains(slot);
    }
}
