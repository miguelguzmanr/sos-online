using System.Collections.Generic;
using System.Linq;
using SosOnline.UI;

namespace SosOnline.Net;

/// <summary>
/// The host's side of joining: <see cref="JoinTracker"/> keeps every friend's join state and the reload they share;
/// Session tells it what happened and carries out the actions it returns (<see cref="Carry(List{JoinAction})"/>).
/// docs/ARCHITECTURE.md, *Drop-in*, *Join states*.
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

    /// <summary>Last tracker state logged per player (each change is logged).</summary>
    private readonly Dictionary<ulong, string> _joinSeen = new();

    // ---------------------------------------------------------------- questions

    /// <summary>Host: the player is joining, not in the live run yet (waiting, catching up, or picked for a reload).</summary>
    private bool Joining(Peer p) => IsHost && Joins.IsJoiningNow(p.Id);
    /// <summary>Host: the player replays their catch-up now (it went out; not merged yet).</summary>
    private bool Replaying(Peer p) => IsHost && Joins.StateOf(p.Id) == JoinState.Replaying;
    /// <summary>Host: the player runs the live frames: in the run, or replaying towards it (gets the host's live messages).</summary>
    private bool RunsFrames(Peer p) => !Joining(p) || Replaying(p);
    /// <summary>Host: the player loaded the last save transfer sent to them.</summary>
    private bool HasFiles(Peer p) => Joins.HasFiles(p.Id);
    private IEnumerable<Peer> PeersOf(IEnumerable<ulong> ids) => ids.Where(_peers.ContainsKey).Select(id => _peers[id]);

    public IEnumerable<string> PendingNames => _peers.Values.Where(Joining).Select(p => p.Name);
    /// <summary>Host: joiners waiting for the host to let them in (<see cref="Settings.RejoinModes.Ask"/>).</summary>
    public IEnumerable<(ulong id, int slot, string name)> AwaitingApproval =>
        PeersOf(IsHost ? Joins.AwaitingApproval : Enumerable.Empty<ulong>()).OrderBy(p => p.Slot).Select(p => (p.Id, p.Slot, p.Name));
    public bool HasPending => IsHost && Joins.AnyJoining;
    /// <summary>Host: a joiner is replaying its catch-up now.</summary>
    public bool JoinerReplaying => _peers.Values.Any(Replaying);

    /// <summary>Host: someone joins by a reload in place or a return to the area start under way (tests).</summary>
    public bool JoinerInReload => IsHost && Joins.InReload.Any();

    // ---------------------------------------------------------------- actions

    /// <summary>
    /// Host: carries out the tracker's actions. StartReload, StartReturn and Merge need their caller's context and are
    /// done there (<see cref="Has"/>).
    /// </summary>
    private void Carry(List<JoinAction> actions)
    {
        foreach (var a in actions) Carry(a);
        LogJoinStates();
    }

    private static bool Has(List<JoinAction> actions, JoinActionKind kind) => actions.Any(a => a.Kind == kind);

    private void Carry(JoinAction a)
    {
        _peers.TryGetValue(a.Id, out var peer);
        switch (a.Kind)
        {
            case JoinActionKind.SendWelcome:
                if (peer != null) SendWelcome(peer);
                break;

            case JoinActionKind.AskAgain:
                if (peer == null) break;
                Toast.Show($"{peer.Name} needs a reload to rejoin. Pause to let them in.");
                Plugin.Log.LogInfo($"[dropin] {peer.Name} rejoins by a reload: waiting for the host");
                break;

            case JoinActionKind.Rejoin:
            {
                if (peer == null) break;
                peer.LastInputFrame = -1;
                var p = Joins.Get(peer.Id);
                // Read after the tracker decided: a rejoin goes by replay when it can (right away, even mid-battle),
                // else by a reload at the next area entry. A cause that reproduces in the replay makes it diverge
                // (CatchUpFailed: reload); one that keeps coming back live is capped by the tracker's re-sync hold.
                bool replay = p != null && Joins.WantsReplay(p);
                string why = !CatchUpEnabled ? "replay off" : NarrowsDlc(peer) ? "it would narrow the session's DLC" : _area.InvalidReason;
                string how = replay ? $"by replay from f{_area.L}" : $"with a reload ({why})";
                Plugin.Log.LogInfo($"[resync] {peer.Name} left the run at f{Engine.AppliedFrame}; rejoins {how}");
                break;
            }

            case JoinActionKind.SendCatchUpFiles:
            {
                if (peer == null) break;
                int files = SendSaveFiles(new[] { peer }, true, _area.SaveFiles);
                Status = $"{peer.Name} is joining…";
                Toast.Show($"{peer.Name} is joining");
                Plugin.Log.LogInfo($"[catchup] {peer.Name}: catching up from the area entry at f{_area.L} ({Engine.AppliedFrame - _area.L} frames ago); sent {files} files");
                break;
            }

            case JoinActionKind.SendCatchUp:
                if (peer != null) SendCatchUp(peer);
                break;

            case JoinActionKind.AbortCatchUp:
            {
                if (peer == null) break;
                Plugin.Log.LogInfo($"[catchup] {peer.Name}: replay stopped; joins by a reload");
                var (w, ms) = Protocol.Begin(Msg.DropInAbort);
                Send(peer.Id, ms, true);
                break;
            }

            case JoinActionKind.Reject:
            {
                if (peer == null) break;
                Plugin.Log.LogInfo($"[session] refusing {peer.Name}: {a.Text}");
                var (w, ms) = Protocol.Begin(Msg.Reject);
                w.Write(a.Text);
                Send(peer.Id, ms, true);
                break;
            }

            case JoinActionKind.Drop:
                if (peer != null) DropPeer(peer.Id, a.Text ?? "left");
                break;
        }
    }

    /// <summary>Host: logs every player's join state when it changes (<c>[jointracker] f… Sam: Replaying (Replay)</c>).</summary>
    private void LogJoinStates()
    {
        if (!IsHost) return;
        foreach (var p in Joins.Players)
        {
            string state = Describe(p);
            if (_joinSeen.TryGetValue(p.Id, out var seen) && seen == state) continue;
            _joinSeen[p.Id] = state;
            string name = _peers.TryGetValue(p.Id, out var peer) ? peer.Name : p.Id.ToString();
            Plugin.Log.LogInfo($"[jointracker] f{Engine.AppliedFrame} {name}: {state}");
        }
        foreach (var id in _joinSeen.Keys.Where(id => Joins.Get(id) == null).ToList()) _joinSeen.Remove(id);
    }

    /// <summary>The state, with the path and hold where they matter (a joiner waiting).</summary>
    private static string Describe(JoinTracker.Player p)
    {
        if (p.State is not (JoinState.WaitingForApproval or JoinState.WaitingToJoin)) return p.State.ToString();
        return $"{p.State} ({(p.Path == JoinPath.Reload ? "reload" : "replay")}{(p.NotBefore > 0 ? $", held until {p.NotBefore:F1}" : "")})";
    }
}
