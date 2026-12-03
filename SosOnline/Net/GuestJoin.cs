namespace SosOnline.Net;

/// <summary>Where this PC stands in joining the host's co-op (guest side). docs/ARCHITECTURE.md, *Join states*.</summary>
internal enum GuestJoinState
{
    /// <summary>Not in a session, or still connecting.</summary>
    None,
    /// <summary>In the host's session with no co-op of ours running: the next start takes us.</summary>
    InLobby,
    /// <summary>Asked to join a running co-op; the host lets us in from its pause screen (Join Mode Approval).</summary>
    WaitingForApproval,
    /// <summary>Let in; waits for a catch-up or the next reload in place.</summary>
    WaitingToJoin,
    /// <summary>The host's save files arrived; the game reads them before this PC reports ready.</summary>
    LoadingFiles,
    /// <summary>Replaying the area's input log up to the live run (catch-up).</summary>
    Replaying,
    Playing,
    /// <summary>Went out of sync: plays on until the leave frame the host picks, then joins again.</summary>
    OutOfSync,
    /// <summary>Left the run out of sync; a screen covers the game until it joins again.</summary>
    WaitingToRejoin,
}

/// <summary>
/// Guest: this PC's own join state, the counterpart of the host's <see cref="JoinTracker"/>. Session tells it what
/// happened (welcomed, files arrived and loaded, co-op started, a catch-up started or merged or stopped, out of sync,
/// left the run, co-op stopped, back at the title screen); the state follows. It reads nothing itself, so the test
/// project compiles this file on its own.
/// </summary>
internal sealed class GuestJoin
{
    public GuestJoinState State { get; private set; }

    /// <summary>The join under way follows going out of sync (a rejoin): from out of sync until playing again.</summary>
    public bool Rejoin { get; private set; }

    /// <summary>Where a file transfer came in, to go back to once the files are loaded.</summary>
    private GuestJoinState _beforeFiles;

    /// <summary>
    /// The host's rejoin files arrived while we still played out of sync (before our leave frame): they load once we
    /// leave the run.
    /// </summary>
    private bool _filesWhileOutOfSync;

    private bool InRun => State is GuestJoinState.Playing or GuestJoinState.Replaying or GuestJoinState.OutOfSync;

    /// <summary>
    /// Left the run out of sync and waits to rejoin (its files may be loading): this PC's game is out of step, so a
    /// screen covers it, and it is kept as it is for the rejoin (no return to a solo game).
    /// </summary>
    public bool AwaitingRejoin => Rejoin && State is GuestJoinState.WaitingToRejoin or GuestJoinState.LoadingFiles;

    /// <summary>Replaying the area's log to rejoin after going out of sync.</summary>
    public bool ReplayingRejoin => Rejoin && State == GuestJoinState.Replaying;

    /// <summary>The host welcomed us: <paramref name="asking"/>, it still has to let us in; <paramref name="joining"/>, a co-op is running that we join.</summary>
    public void Welcomed(bool asking, bool joining)
    {
        if (State is not (GuestJoinState.None or GuestJoinState.InLobby or GuestJoinState.WaitingForApproval or GuestJoinState.WaitingToJoin)) return;
        State = asking ? GuestJoinState.WaitingForApproval : joining ? GuestJoinState.WaitingToJoin : GuestJoinState.InLobby;
    }

    /// <summary>A save transfer is complete; the game reads it now.</summary>
    public void FilesArrived()
    {
        if (State == GuestJoinState.OutOfSync) { _filesWhileOutOfSync = true; return; }
        if (InRun || State == GuestJoinState.LoadingFiles) return;
        _beforeFiles = State;
        State = GuestJoinState.LoadingFiles;
    }

    /// <summary>The game read the files and this PC told the host it is ready.</summary>
    public void FilesLoaded()
    {
        if (State == GuestJoinState.LoadingFiles) State = _beforeFiles;
    }

    /// <summary>A co-op run started with us in it: from the title screen, or a reload in place.</summary>
    public void Started()
    {
        State = GuestJoinState.Playing;
        Rejoin = false;
        _filesWhileOutOfSync = false;
    }

    /// <summary>A catch-up started: we replay the area's log, joining or rejoining.</summary>
    public void CatchUpStarted()
    {
        var from = State == GuestJoinState.LoadingFiles ? _beforeFiles : State;
        Rejoin = from is GuestJoinState.OutOfSync or GuestJoinState.WaitingToRejoin;
        State = GuestJoinState.Replaying;
    }

    /// <summary>The replay reached the live run: we are in.</summary>
    public void Merged()
    {
        if (State != GuestJoinState.Replaying) return;
        State = GuestJoinState.Playing;
        Rejoin = false;
    }

    /// <summary>
    /// The join under way stopped before we were in: the replay failed or the host stopped it, or the reload was
    /// postponed. We wait for the next try (out of sync, behind the rejoin screen).
    /// </summary>
    public void JoinStopped()
    {
        if (State is not (GuestJoinState.Replaying or GuestJoinState.Playing)) return;
        State = Rejoin ? GuestJoinState.WaitingToRejoin : GuestJoinState.WaitingToJoin;
    }

    /// <summary>Our game no longer matches the host's: the host picks a frame for us to leave on.</summary>
    public void WentOutOfSync()
    {
        if (State != GuestJoinState.Playing) return;
        State = GuestJoinState.OutOfSync;
        Rejoin = true;
    }

    /// <summary>We reached our leave frame: out of sync, we wait to join again; otherwise we left co-op.</summary>
    public void LeftRun()
    {
        if (!InRun) return;
        Rejoin = State == GuestJoinState.OutOfSync;
        State = Rejoin ? GuestJoinState.WaitingToRejoin : GuestJoinState.InLobby;
        if (Rejoin && _filesWhileOutOfSync) FilesArrived();
        _filesWhileOutOfSync = false;
    }

    /// <summary>The co-op run stopped (ended by the host, failed, lost): whoever was in it or joining it is in the lobby.</summary>
    public void CoopStopped()
    {
        if (!InRun) return;
        State = GuestJoinState.InLobby;
        Rejoin = false;
        _filesWhileOutOfSync = false;
    }

    /// <summary>The host went back to the title screen: we wait there for its next start, whatever we were doing.</summary>
    public void BackAtTitle()
    {
        if (State == GuestJoinState.None) return;
        State = GuestJoinState.InLobby;
        Rejoin = false;
        _filesWhileOutOfSync = false;
    }

    /// <summary>Out of the session (left, lost the host, or a new connection).</summary>
    public void Left()
    {
        State = GuestJoinState.None;
        Rejoin = false;
        _filesWhileOutOfSync = false;
    }

    /// <summary>The state as logged: <c>Replaying (rejoin)</c>.</summary>
    public override string ToString() => State == GuestJoinState.Replaying && Rejoin ? "Replaying (rejoin)" : State.ToString();
}
