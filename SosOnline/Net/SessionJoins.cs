using System.Collections.Generic;
using System.Linq;

namespace SosOnline.Net;

/// <summary>
/// The join tracker (<see cref="JoinTracker"/>) beside the host's join flags on <see cref="Peer"/>. For now Session
/// still acts on the flags and tells the tracker the same events; in test runs every frame compares the two and logs
/// <c>[jointracker] mismatch</c> on any difference. Once a sweep shows none (apart from the known gaps the tracker
/// closes), Session acts on the tracker's actions and the flags go.
/// </summary>
internal sealed partial class Session
{
    private sealed class JoinWorld : JoinTracker.IWorld
    {
        private readonly Session _s;
        public JoinWorld(Session s) => _s = s;
        public double Now => _s.Now;
        public JoinMode Mode => Settings.Rejoin switch
        {
            Settings.RejoinModes.Off => JoinMode.Off,
            Settings.RejoinModes.Ask => JoinMode.Approval,
            Settings.RejoinModes.CatchUp => JoinMode.Replay,
            _ => JoinMode.Auto,
        };
        public bool ReplayOn => _s.CatchUpEnabled;
        public bool AreaValid => _s._area.Valid;
        public int AreaL => _s._area.L;
        public bool NarrowsDlc(ulong id) => _s._peers.TryGetValue(id, out var p) && Session.NarrowsDlc(p);
    }

    private JoinTracker _joins;
    private JoinTracker Joins => _joins ??= new JoinTracker(new JoinWorld(this));

    /// <summary>Last mismatch logged per player (logged again only when it changes).</summary>
    private readonly Dictionary<ulong, string> _joinMismatch = new();
    /// <summary>Last tracker state logged per player (test runs: each change is logged).</summary>
    private readonly Dictionary<ulong, string> _joinSeen = new();

    /// <summary>The state the host's flags say a player is in.</summary>
    private JoinState FlagState(Peer p)
    {
        if (Phase != Phase.Running) return JoinState.InLobby;
        if (p.LeavingAt >= 0) return p.Resyncing ? JoinState.Rejoining : JoinState.Leaving;
        if (!p.Pending) return JoinState.Playing;
        if (!p.Approved) return JoinState.WaitingForApproval;
        if (p.CatchUp == CatchUpStep.Files) return JoinState.ReceivingFiles;
        if (p.CatchUp == CatchUpStep.Running) return JoinState.Replaying;
        if (_joiners.Contains(p.Id)) return JoinState.InReload;
        return JoinState.WaitingToJoin;
    }

    /// <summary>Test runs, host, every update: the flags and the tracker agree on every player.</summary>
    private void CompareJoins()
    {
        if (!IsHost || !TestHarness.HasArgs) return;
        var ids = _peers.Keys.Union(Joins.Players.Select(p => p.Id)).ToList();
        foreach (var id in ids)
        {
            _peers.TryGetValue(id, out var peer);
            var tracked = Joins.Get(id);
            string flags = peer == null ? "gone" : Describe(FlagState(peer), peer.ForceStage2, peer.HoldUntil);
            string tracker = tracked == null ? "gone" : Describe(tracked.State, tracked.Path == JoinPath.Reload, tracked.NotBefore);
            _joinSeen.TryGetValue(id, out var seen);
            if (tracker != seen)
            {
                Plugin.Log.LogInfo($"[jointracker] f{Engine.AppliedFrame} {peer?.Name ?? id.ToString()}: {tracker}");
                _joinSeen[id] = tracker;
            }
            string diff = flags == tracker ? null : $"flags say {flags}, tracker says {tracker}";
            _joinMismatch.TryGetValue(id, out var last);
            if (diff == last) continue;
            string name = peer?.Name ?? id.ToString();
            if (diff != null) Plugin.Log.LogWarning($"[jointracker] mismatch f{Engine.AppliedFrame} {name}: {diff}");
            else Plugin.Log.LogInfo($"[jointracker] f{Engine.AppliedFrame} {name}: agree again ({flags})");
            if (diff == null) _joinMismatch.Remove(id);
            else _joinMismatch[id] = diff;
        }
        foreach (var id in _joinMismatch.Keys.Except(ids).ToList()) _joinMismatch.Remove(id);
        foreach (var id in _joinSeen.Keys.Except(ids).ToList()) _joinSeen.Remove(id);
    }

    /// <summary>The state, with the path and hold where they matter (a joiner waiting).</summary>
    private static string Describe(JoinState state, bool reload, double holdUntil)
    {
        if (state is not (JoinState.WaitingForApproval or JoinState.WaitingToJoin)) return state.ToString();
        return $"{state} ({(reload ? "reload" : "replay")}{(holdUntil > 0 ? $", held until {holdUntil:F1}" : "")})";
    }
}
