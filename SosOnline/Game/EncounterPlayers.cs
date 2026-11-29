using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SosOnline.Game;

/// <summary>
/// The game's <c>EncounterPlayersManager</c>: the order in which co-op players take battle turns and whose turn comes
/// first (findings §25). Battle start makes every party actor answer to its current player. It is a persistent
/// singleton, so it survives a reload in place, and it isn't in the save: a PC that reloads an area entry keeps the
/// order it had before, while the others have theirs. Catch-up replays start from the host's (captured at the area
/// entry); a reload in place for a drop-in starts every PC from the game's fresh state.
/// </summary>
internal sealed class EncounterPlayers
{
    /// <summary>Session slots in the game's order (-1: a player that isn't a session slot).</summary>
    public List<int> All = new();
    public int Index, Consumed;
    public int Current = -1;

    private static EncounterPlayersManager Manager => Manager<EncounterPlayersManager>.Instance;

    public static EncounterPlayers Capture()
    {
        var e = new EncounterPlayers();
        try
        {
            var m = Manager;
            if (m == null) return e;
            var all = m.allPlayers;
            if (all != null) for (int i = 0; i < all.Count; i++) e.All.Add(GameBridge.SlotOf(all[i]?.Player));
            e.Index = m.currentPlayerIndex;
            e.Consumed = m.playersConsumed;
            e.Current = GameBridge.SlotOf(m.currentPlayer?.Player);
        }
        catch (Exception ex) { Plugin.Log.LogWarning($"[encounter] capture failed: {ex.Message}"); }
        return e;
    }

    /// <summary>Puts the game's manager in this state (players that aren't playing here are left out).</summary>
    public void Apply(int frame, string why)
    {
        try
        {
            var m = Manager;
            if (m == null) return;
            string before = Capture().ToString();
            m.allPlayers.Clear();
            foreach (int s in All)
            {
                var p = s < 0 ? null : GameBridge.CoopPlayer(s);
                if (p != null) m.allPlayers.Add(p);
            }
            m.currentPlayerIndex = Index;
            m.playersConsumed = Consumed;
            m.currentPlayer = Current < 0 ? null : GameBridge.CoopPlayer(Current);
            Plugin.Log.LogInfo($"[encounter] f{frame} {why}: battle players {before} -> {Capture()}");
        }
        catch (Exception ex) { Plugin.Log.LogWarning($"[encounter] f{frame} {why}: restore failed: {ex.Message}"); }
    }

    public static EncounterPlayers Fresh => new();

    public void Write(BinaryWriter w)
    {
        w.Write(All.Count);
        foreach (int s in All) w.Write(s);
        w.Write(Index);
        w.Write(Consumed);
        w.Write(Current);
    }

    public static EncounterPlayers Read(BinaryReader r)
    {
        var e = new EncounterPlayers();
        for (int n = r.ReadInt32(); n > 0; n--) e.All.Add(r.ReadInt32());
        e.Index = r.ReadInt32();
        e.Consumed = r.ReadInt32();
        e.Current = r.ReadInt32();
        return e;
    }

    public override string ToString() =>
        $"[{string.Join(",", All.Select(s => s < 0 ? "?" : $"P{s + 1}"))}] index {Index} consumed {Consumed} current {(Current < 0 ? "none" : $"P{Current + 1}")}";
}
