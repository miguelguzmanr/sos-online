using System;
using System.Collections.Generic;
using System.Linq;

namespace SosOnline.Net;

/// <summary>Where a player stands in joining the host's co-op run (host side). docs/ARCHITECTURE.md, *Drop-in*.</summary>
internal enum JoinState
{
    /// <summary>Connected, no co-op running: the next start takes them.</summary>
    InLobby,
    /// <summary>Asked to join a running co-op; the host lets them in from its pause screen (Join Mode Approval).</summary>
    WaitingForApproval,
    /// <summary>Let in; waits for a catch-up to start or for the next reload in place.</summary>
    WaitingToJoin,
    /// <summary>Catch-up: the area entry save is on its way.</summary>
    ReceivingFiles,
    /// <summary>Catch-up: replaying the area's input log up to the live run.</summary>
    Replaying,
    /// <summary>Picked for a reload in place or a return to the area start under way.</summary>
    InReload,
    Playing,
    /// <summary>Leaves the run on its leave frame (Leave Co-op, removed by the host).</summary>
    Leaving,
    /// <summary>Went out of sync: leaves the run on its leave frame and joins again.</summary>
    Rejoining,
}

/// <summary>How a joiner comes in: replaying the area's input log, or a reload in place for everyone.</summary>
internal enum JoinPath { Replay, Reload }

/// <summary>The host's Join Mode, as the tracker needs it (Settings.RejoinModes; Replay is the test-only CatchUp).</summary>
internal enum JoinMode { Off, Approval, Auto, Replay }

internal enum JoinActionKind
{
    /// <summary>Tell the player their slot, whether they still join, and whether the host has to let them in (Msg.Welcome).</summary>
    SendWelcome,
    /// <summary>Their join needs a reload now: the host is asked to let them in again.</summary>
    AskAgain,
    /// <summary>A player who went out of sync reached their leave frame: they join again (by replay when possible).</summary>
    Rejoin,
    /// <summary>Send the area entry save (catch-up).</summary>
    SendCatchUpFiles,
    /// <summary>Send where to start replaying and the input log since the area entry.</summary>
    SendCatchUp,
    /// <summary>Stop a joiner's replay (Msg.DropInAbort).</summary>
    AbortCatchUp,
    /// <summary>A reload in place starts for <see cref="JoinAction.Players"/>.</summary>
    StartReload,
    /// <summary>A return to the area start starts, taking <see cref="JoinAction.Players"/>.</summary>
    StartReturn,
    /// <summary>A replaying joiner caught up: it joins on a frame a little ahead.</summary>
    Merge,
    /// <summary>Refuse the player (rejoin is off) with <see cref="JoinAction.Text"/>.</summary>
    Reject,
    /// <summary>The player is out of the session (<see cref="JoinAction.Text"/> says why).</summary>
    Drop,
}

internal readonly record struct JoinAction(JoinActionKind Kind, ulong Id = 0, IReadOnlyList<ulong> Players = null, string Text = null)
{
    public override string ToString() => Players != null ? $"{Kind} [{string.Join(",", Players)}]" : Id != 0 ? $"{Kind} {Id}" : Kind.ToString();
}

/// <summary>
/// Host: every player's join state, and the reload in place or return to the area start they share. Session tells it
/// what happened (a friend connected, files loaded, caught up, went out of sync, co-op stopped...) and carries out the
/// actions it returns: sending messages, starting the reload, merging. It never reads a clock or the game: time, the
/// frame, the Join Mode and whether a replay is possible come from <see cref="IWorld"/>. The test project compiles this
/// file on its own.
/// </summary>
internal sealed class JoinTracker
{
    /// <summary>What the tracker needs to know of the run (Session supplies it).</summary>
    public interface IWorld
    {
        /// <summary>Seconds, any fixed origin.</summary>
        double Now { get; }
        JoinMode Mode { get; }
        /// <summary>Catch-up by replay is on (--sosonline-nocatchup turns it off).</summary>
        bool ReplayOn { get; }
        /// <summary>The area log can be replayed from its entry.</summary>
        bool AreaValid { get; }
        /// <summary>The area entry frame the log starts at.</summary>
        int AreaL { get; }
        /// <summary>The player lacks DLC the running game uses: a replay would narrow it.</summary>
        bool NarrowsDlc(ulong id);
    }

    public sealed class Player
    {
        public ulong Id;
        public JoinState State;
        public JoinPath Path;
        /// <summary>Don't join before this time (kept going out of sync).</summary>
        public double NotBefore;
        /// <summary>Their game has finished starting: a reload in place can load there right away.</summary>
        public bool Booted;
        /// <summary>The save transfer last sent to them, and whether they loaded it.</summary>
        public int Transfer = -1;
        public bool FilesLoaded;
        /// <summary>When the catch-up started (its timeout counts from here), and the area entry its files are from.</summary>
        public double Since;
        public int CatchUpL = -1;
        public int LeaveFrame = -1;
        internal readonly List<double> OutOfSyncTimes = new();
        public override string ToString() => $"{State}{(IsJoining(State) ? $" ({Path})" : "")}";
    }

    /// <summary>A catch-up not merged after this long (seconds, from the save transfer) falls back to a reload.</summary>
    public const double CatchUpTimeout = 120;
    /// <summary>This many re-syncs within <see cref="OutOfSyncWindow"/> seconds hold the player for <see cref="OutOfSyncHold"/>.</summary>
    public const int OutOfSyncLimit = 3;
    public const double OutOfSyncWindow = 120, OutOfSyncHold = 60;

    private enum Shared { None, Reload, Return }

    private readonly IWorld _world;
    private readonly Dictionary<ulong, Player> _players = new();
    private Shared _shared;

    public JoinTracker(IWorld world) => _world = world;

    public bool Running { get; private set; }
    public IReadOnlyCollection<Player> Players => _players.Values;
    public Player Get(ulong id) => _players.TryGetValue(id, out var p) ? p : null;
    public JoinState? StateOf(ulong id) => Get(id)?.State;
    /// <summary>A reload in place or a return to the area start is under way.</summary>
    public bool ReloadUnderWay => _shared != Shared.None;

    public static bool IsJoining(JoinState s) => s is JoinState.WaitingForApproval or JoinState.WaitingToJoin
        or JoinState.ReceivingFiles or JoinState.Replaying or JoinState.InReload;

    // ---------------------------------------------------------------- questions (pause screen, Online menu)

    public IEnumerable<ulong> AwaitingApproval => _players.Values.Where(p => p.State == JoinState.WaitingForApproval).Select(p => p.Id);
    public bool AnyJoining => _players.Values.Any(p => IsJoining(p.State));
    public bool IsJoiningNow(ulong id) => Get(id) is { } p && IsJoining(p.State);
    /// <summary>The players picked for the reload in place or return to the area start under way.</summary>
    public IEnumerable<ulong> InReload => _players.Values.Where(p => p.State == JoinState.InReload).Select(p => p.Id);
    /// <summary>Someone waits for a reload in place and could come in with one now (<see cref="ReloadChance"/> would start it).</summary>
    public bool WantsReload => Running && _shared == Shared.None && _players.Values.Any(ReadyForReload);
    /// <summary>The player's save transfer is loaded (the last one sent to them).</summary>
    public bool HasFiles(ulong id) => Get(id)?.FilesLoaded == true;
    /// <summary>Someone waits for a reload, and none is under way (the host's area conditions come on top).</summary>
    public bool CanReturn => Running && _shared == Shared.None && _players.Values.Any(p => IsJoining(p.State) && !WantsReplay(p));

    /// <summary>The player comes in by replay: a catch-up is under way, or their path is replay and one is possible now.</summary>
    public bool WantsReplay(Player p) => p.State is JoinState.ReceivingFiles or JoinState.Replaying
        || p.Path == JoinPath.Replay && CanReplay(p);

    private bool CanReplay(Player p) => _world.ReplayOn && _world.AreaValid && !_world.NarrowsDlc(p.Id);

    // ---------------------------------------------------------------- connections

    public List<JoinAction> Connected(ulong id)
    {
        var p = new Player { Id = id };
        _players[id] = p;
        var actions = new List<JoinAction>();
        if (Running) EnterJoinMode(p, actions);
        else
        {
            p.State = JoinState.InLobby;
            actions.Add(new(JoinActionKind.SendWelcome, id));
        }
        return actions;
    }

    public void Disconnected(ulong id) => _players.Remove(id);

    public void GameStarted(ulong id)
    {
        if (Get(id) is { } p) p.Booted = true;
    }

    /// <summary>A friend joining a running co-op: Approval waits for the host, Auto waits for a reload, Replay catches up.</summary>
    private void EnterJoinMode(Player p, List<JoinAction> actions)
    {
        var mode = _world.Mode;
        p.Path = mode == JoinMode.Replay ? JoinPath.Replay : JoinPath.Reload;
        p.State = mode == JoinMode.Approval ? JoinState.WaitingForApproval : JoinState.WaitingToJoin;
        p.Transfer = -1;
        p.FilesLoaded = false;
        actions.Add(new(JoinActionKind.SendWelcome, p.Id));
    }

    /// <summary>The host lets a waiting friend in.</summary>
    public List<JoinAction> Approve(ulong id)
    {
        var actions = new List<JoinAction>();
        if (Get(id) is not { State: JoinState.WaitingForApproval } p) return actions;
        p.State = JoinState.WaitingToJoin;
        actions.Add(new(JoinActionKind.SendWelcome, id));
        return actions;
    }

    // ---------------------------------------------------------------- save transfers

    public void FilesSent(ulong id, int transfer)
    {
        if (Get(id) is not { } p) return;
        p.Transfer = transfer;
        p.FilesLoaded = false;
    }

    /// <summary>The player loaded a save transfer; one for an older transfer doesn't count.</summary>
    public void FilesLoaded(ulong id, int transfer)
    {
        if (Get(id) is { } p && p.Transfer == transfer) p.FilesLoaded = true;
    }

    // ---------------------------------------------------------------- co-op runs

    /// <summary>
    /// Co-op starts. From the title screen everyone connected plays; from the host's own game (<paramref name="fromGameplay"/>)
    /// they join like friends joining a running co-op. A new run starts clean: no holds, no re-sync count.
    /// </summary>
    public List<JoinAction> CoopStarted(bool fromGameplay)
    {
        Running = true;
        _shared = Shared.None;
        var actions = new List<JoinAction>();
        foreach (var p in _players.Values)
        {
            p.NotBefore = 0;
            p.OutOfSyncTimes.Clear();
            p.LeaveFrame = -1;
            if (fromGameplay) EnterJoinMode(p, actions);
            else p.State = JoinState.Playing;
        }
        return actions;
    }

    /// <summary>Co-op stopped (title screen, everyone left, an error): players leaving are gone; everyone else is in the lobby.</summary>
    public List<JoinAction> CoopStopped()
    {
        Running = false;
        _shared = Shared.None;
        var actions = new List<JoinAction>();
        foreach (var p in _players.Values.ToList())
        {
            if (p.State == JoinState.Leaving)
            {
                _players.Remove(p.Id);
                actions.Add(new(JoinActionKind.Drop, p.Id, Text: "left"));
                continue;
            }
            p.State = JoinState.InLobby;
            p.Transfer = -1;
            p.FilesLoaded = false;
            p.LeaveFrame = -1;
            p.CatchUpL = -1;
        }
        return actions;
    }

    // ---------------------------------------------------------------- leaving and going out of sync

    /// <summary>A playing player leaves on <paramref name="frame"/> (Leave Co-op, or removed by the host). False: they weren't playing.</summary>
    public bool Leaves(ulong id, int frame)
    {
        if (Get(id) is not { State: JoinState.Playing } p) return false;
        p.State = JoinState.Leaving;
        p.LeaveFrame = frame;
        return true;
    }

    /// <summary>
    /// A playing player went out of sync: they leave on <paramref name="frame"/> and join again. Someone already leaving
    /// just leaves. Returns true when they now wait a minute before joining (too many re-syncs in a row).
    /// </summary>
    public bool OutOfSync(ulong id, int frame)
    {
        if (Get(id) is not { State: JoinState.Playing } p) return false;
        p.State = JoinState.Rejoining;
        p.LeaveFrame = frame;
        double now = _world.Now;
        p.OutOfSyncTimes.RemoveAll(t => now - t > OutOfSyncWindow);
        p.OutOfSyncTimes.Add(now);
        if (p.OutOfSyncTimes.Count < OutOfSyncLimit) return false;
        p.NotBefore = now + OutOfSyncHold;
        return true;
    }

    // ---------------------------------------------------------------- every frame

    /// <summary>Host, every frame of a running co-op: catch-ups move on, and players reaching their leave frame go.</summary>
    public List<JoinAction> Tick(int frame)
    {
        var actions = new List<JoinAction>();
        if (!Running) return actions;
        double now = _world.Now;
        foreach (var p in _players.Values.ToList())
            switch (p.State)
            {
                case JoinState.WaitingToJoin:
                    if (p.Path != JoinPath.Replay || !CanReplay(p) || _shared != Shared.None || now < p.NotBefore) break;
                    p.State = JoinState.ReceivingFiles;
                    p.CatchUpL = _world.AreaL;
                    p.Since = now;
                    actions.Add(new(JoinActionKind.SendCatchUpFiles, p.Id));
                    break;

                case JoinState.ReceivingFiles:
                    if (!_world.AreaValid || _world.AreaL != p.CatchUpL)
                    {
                        // A new area since the files were sent: start over from that one.
                        p.State = JoinState.WaitingToJoin;
                        break;
                    }
                    if (!p.FilesLoaded)
                    {
                        if (now - p.Since > CatchUpTimeout) FallBack(p, actions, askAgain: true);
                        break;
                    }
                    p.State = JoinState.Replaying;
                    actions.Add(new(JoinActionKind.SendCatchUp, p.Id));
                    break;

                case JoinState.Replaying:
                    if (now - p.Since <= CatchUpTimeout) break;
                    actions.Add(new(JoinActionKind.AbortCatchUp, p.Id));
                    FallBack(p, actions, askAgain: true);
                    break;
            }
        foreach (var p in _players.Values.Where(p => p.State is JoinState.Leaving or JoinState.Rejoining && frame >= p.LeaveFrame).ToList())
        {
            if (p.State == JoinState.Leaving)
            {
                _players.Remove(p.Id);
                actions.Add(new(JoinActionKind.Drop, p.Id, Text: "left the session"));
            }
            else Requeue(p, actions);
        }
        return actions;
    }

    /// <summary>A re-syncing player reached their leave frame: they join again, by replay when possible.</summary>
    private void Requeue(Player p, List<JoinAction> actions)
    {
        p.LeaveFrame = -1;
        p.Transfer = -1;
        p.FilesLoaded = false;
        if (_world.Mode == JoinMode.Off)
        {
            _players.Remove(p.Id);
            actions.Add(new(JoinActionKind.Reject, p.Id, Text: "your game went out of sync. Regroup at the title screen."));
            actions.Add(new(JoinActionKind.Drop, p.Id, Text: "went out of sync"));
            return;
        }
        // A rejoin is a new attempt: the path is decided now, whatever it was the first time.
        p.State = JoinState.WaitingToJoin;
        p.Path = JoinPath.Replay;
        actions.Add(new(JoinActionKind.Rejoin, p.Id));
        if (!WantsReplay(p)) FallBack(p, actions, askAgain: true);
    }

    /// <summary>
    /// The player will join by a reload. One that waits for a future reload is asked about again with Approval (a reload
    /// the host didn't choose could land mid-scene); one going straight into a reload starting now is not.
    /// </summary>
    private void FallBack(Player p, List<JoinAction> actions, bool askAgain)
    {
        p.Path = JoinPath.Reload;
        p.Transfer = -1;
        p.FilesLoaded = false;
        if (p.State == JoinState.WaitingForApproval) return;
        p.State = JoinState.WaitingToJoin;
        if (!askAgain || _world.Mode != JoinMode.Approval) return;
        p.State = JoinState.WaitingForApproval;
        actions.Add(new(JoinActionKind.SendWelcome, p.Id));
        actions.Add(new(JoinActionKind.AskAgain, p.Id));
    }

    // ---------------------------------------------------------------- catch-up replies

    public List<JoinAction> CaughtUp(ulong id)
    {
        var actions = new List<JoinAction>();
        if (Get(id) is not { State: JoinState.Replaying } p) return actions;
        p.State = JoinState.Playing;
        actions.Add(new(JoinActionKind.Merge, id));
        return actions;
    }

    /// <summary>The joiner's replay diverged: it joins by a reload.</summary>
    public List<JoinAction> ReplayFailed(ulong id)
    {
        var actions = new List<JoinAction>();
        if (Get(id) is not { } p || !IsJoining(p.State) || p.State == JoinState.InReload) return actions;
        FallBack(p, actions, askAgain: true);
        return actions;
    }

    // ---------------------------------------------------------------- reload in place, return to the area start

    /// <summary>
    /// A chance for a reload in place (an area entry, or the test trigger): every player waiting for one comes in with
    /// it, and catch-ups under way stop and come in too. Nothing happens when nobody waits for a reload.
    /// </summary>
    public List<JoinAction> ReloadChance()
    {
        var actions = new List<JoinAction>();
        if (!Running || _shared != Shared.None || !_players.Values.Any(ReadyForReload)) return actions;
        foreach (var p in _players.Values.Where(p => p.State is JoinState.ReceivingFiles or JoinState.Replaying))
        {
            if (p.State == JoinState.Replaying) actions.Add(new(JoinActionKind.AbortCatchUp, p.Id));
            FallBack(p, actions, askAgain: false);
        }
        var joining = _players.Values.Where(ReadyForReload).Select(p => p.Id).ToList();
        foreach (var id in joining) _players[id].State = JoinState.InReload;
        _shared = Shared.Reload;
        actions.Add(new(JoinActionKind.StartReload, Players: joining));
        return actions;
    }

    private bool ReadyForReload(Player p) => p.State == JoinState.WaitingToJoin && p.Booted && !WantsReplay(p) && _world.Now >= p.NotBefore;

    /// <summary>
    /// The host chose Return to Area Start: every joiner comes in with it (the ones waiting to be let in are let in: the
    /// drop-in itself tells them), catch-ups under way included; holds are lifted.
    /// </summary>
    public List<JoinAction> ReturnChosen()
    {
        var actions = new List<JoinAction>();
        if (!CanReturn) return actions;
        foreach (var p in _players.Values.Where(p => p.State is JoinState.ReceivingFiles or JoinState.Replaying))
        {
            if (p.State == JoinState.Replaying) actions.Add(new(JoinActionKind.AbortCatchUp, p.Id));
            FallBack(p, actions, askAgain: false);
        }
        var joining = _players.Values.Where(p => IsJoining(p.State)).ToList();
        foreach (var p in joining)
        {
            p.State = JoinState.InReload;
            p.NotBefore = 0;
        }
        _shared = Shared.Return;
        actions.Add(new(JoinActionKind.StartReturn, Players: joining.Select(p => p.Id).ToList()));
        return actions;
    }

    /// <summary>The reload or return stopped before it happened: its joiners wait for the next chance.</summary>
    public void ReloadCancelled()
    {
        _shared = Shared.None;
        foreach (var p in _players.Values.Where(p => p.State == JoinState.InReload)) p.State = JoinState.WaitingToJoin;
    }

    /// <summary>The joiners of the reload or return are in: the reload is scheduled on the join frame.</summary>
    public void Joined()
    {
        _shared = Shared.None;
        foreach (var p in _players.Values.Where(p => p.State == JoinState.InReload)) p.State = JoinState.Playing;
    }

    /// <summary>On the join frame a battle or a level load was running: those players wait for the next reload.</summary>
    public void Postponed(IEnumerable<ulong> ids)
    {
        foreach (var id in ids)
            if (Get(id) is { State: JoinState.Playing } p)
            {
                p.State = JoinState.WaitingToJoin;
                p.Transfer = -1;
                p.FilesLoaded = false;
            }
    }
}
