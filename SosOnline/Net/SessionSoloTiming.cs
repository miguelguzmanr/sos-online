using System.Collections.Generic;

namespace SosOnline.Net;

/// <summary>
/// Solo Timing, each player's own setting: their character reacts only to their own presses in battle
/// (<see cref="Lockstep.TeamTiming"/>). It changes what the characters do, so every PC must use the same values: a
/// guest sends its choice to the host, and the host schedules everyone's as one timed decision
/// (<see cref="SoloTimingEvent"/>, in the area log and the rules). Battles use it from the next one on.
/// </summary>
internal sealed partial class Session
{
    /// <summary>Guest: the value last sent to the host (null: not sent in this session).</summary>
    private bool? _soloSent;
    /// <summary>Host: each guest's choice.</summary>
    private readonly Dictionary<ulong, bool> _soloWanted = new();

    /// <summary>Host: the mask everyone's choices make now.</summary>
    private byte SoloWanted()
    {
        int mask = 0;
        if (Settings.SoloTiming && LocalSlot >= 0) mask |= 1 << LocalSlot;
        foreach (var p in _peers.Values)
            if (p.Slot >= 0 && _soloWanted.TryGetValue(p.Id, out bool on) && on) mask |= 1 << p.Slot;
        return (byte)mask;
    }

    /// <summary>Every update: a guest sends its choice when it changes; the host schedules a new mask when one does.</summary>
    private void UpdateSoloTiming()
    {
        if (!InSession) { _soloSent = null; return; }
        if (!IsHost)
        {
            if (_guest.State == GuestJoinState.None) return;
            bool on = Settings.SoloTiming;
            if (_soloSent == on) return;
            _soloSent = on;
            var (w, ms) = Protocol.Begin(Msg.SoloTiming);
            w.Write(on);
            Send(HostId, ms, true);
            return;
        }
        if (!Engine.Running || Phase != Phase.Running) return;
        byte want = SoloWanted();
        byte scheduled = _events.ValueAt(new SoloTimingEvent(Lockstep.TeamTiming.SoloMask), Engine.AppliedFrame, int.MaxValue).Mask;
        if (want == scheduled) return;
        int frame = FirstSafeFrame;
        Plugin.Log.LogInfo($"[teamtiming] f{Engine.AppliedFrame} solo timing mask {want} at f{frame}");
        _events.Decide(frame, new SoloTimingEvent(want));
    }

    /// <summary>Host: a guest's Solo Timing.</summary>
    private void OnSoloTiming(Peer peer, bool on)
    {
        if (_soloWanted.TryGetValue(peer.Id, out bool was) && was == on) return;
        _soloWanted[peer.Id] = on;
        Plugin.Log.LogInfo($"[teamtiming] {peer.Name} (P{peer.Slot + 1}) Solo Timing {(on ? "On" : "Off")}");
    }
}
