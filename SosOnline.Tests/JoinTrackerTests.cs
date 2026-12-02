using System.Collections.Generic;
using System.Linq;
using SosOnline.Net;
using Xunit;

namespace SosOnline.Tests;

public class JoinTrackerTests
{
    private sealed class World : JoinTracker.IWorld
    {
        public double Now { get; set; }
        public JoinMode Mode { get; set; } = JoinMode.Auto;
        public bool ReplayOn { get; set; } = true;
        public bool AreaValid { get; set; } = true;
        public int AreaL { get; set; } = 100;
        public readonly HashSet<ulong> MissingDlc = new();
        public bool NarrowsDlc(ulong id) => MissingDlc.Contains(id);
    }

    private const ulong Sam = 2, Robin = 3;

    private readonly World _world = new();
    private readonly JoinTracker _t;

    public JoinTrackerTests() => _t = new JoinTracker(_world);

    private JoinState State(ulong id) => _t.StateOf(id).Value;
    private static bool Has(List<JoinAction> actions, JoinActionKind kind, ulong id = 0) =>
        actions.Any(a => a.Kind == kind && (id == 0 || a.Id == id || a.Players != null && a.Players.Contains(id)));

    /// <summary>Sam joins a running co-op in <paramref name="mode"/>, his game started.</summary>
    private List<JoinAction> JoinRunning(ulong id, JoinMode mode)
    {
        _world.Mode = mode;
        if (!_t.Running) _t.CoopStarted(false);
        var actions = _t.Connected(id);
        _t.GameStarted(id);
        return actions;
    }

    /// <summary>A catch-up from the files to the merge.</summary>
    private void CatchUp(ulong id, int transfer)
    {
        Assert.True(Has(_t.Tick(0), JoinActionKind.SendCatchUpFiles, id));
        Assert.Equal(JoinState.ReceivingFiles, State(id));
        _t.FilesSent(id, transfer);
        _t.FilesLoaded(id, transfer);
        Assert.True(Has(_t.Tick(0), JoinActionKind.SendCatchUp, id));
        Assert.Equal(JoinState.Replaying, State(id));
        Assert.True(Has(_t.CaughtUp(id), JoinActionKind.Merge, id));
        Assert.Equal(JoinState.Playing, State(id));
    }

    // ---------------------------------------------------------------- the lobby

    [Fact]
    public void AFriendConnectingInTheLobbyIsWelcomed()
    {
        Assert.True(Has(_t.Connected(Sam), JoinActionKind.SendWelcome, Sam));
        Assert.Equal(JoinState.InLobby, State(Sam));
        Assert.False(_t.AnyJoining);
    }

    [Fact]
    public void FilesCountOnlyForTheLastTransfer()
    {
        _t.Connected(Sam);
        _t.FilesSent(Sam, 1);
        _t.FilesSent(Sam, 2);
        _t.FilesLoaded(Sam, 1);
        Assert.False(_t.HasFiles(Sam));
        _t.FilesLoaded(Sam, 2);
        Assert.True(_t.HasFiles(Sam));
    }

    [Fact]
    public void FilesLoadedBeforeJoiningDontCountForTheJoin()
    {
        _t.Connected(Sam);
        _t.FilesSent(Sam, 1);
        _t.FilesLoaded(Sam, 1);
        _t.CoopStarted(fromGameplay: true);
        Assert.False(_t.HasFiles(Sam));
    }

    [Fact]
    public void LobbyStartTakesEveryoneConnected()
    {
        _t.Connected(Sam);
        _t.Connected(Robin);
        Assert.Equal(JoinState.InLobby, State(Sam));
        _t.CoopStarted(false);
        Assert.Equal(JoinState.Playing, State(Sam));
        Assert.Equal(JoinState.Playing, State(Robin));
    }

    [Fact]
    public void CoopFromTheHostsGameMakesFriendsJoinByTheJoinMode()
    {
        _world.Mode = JoinMode.Approval;
        _t.Connected(Sam);
        var actions = _t.CoopStarted(fromGameplay: true);
        Assert.Equal(JoinState.WaitingForApproval, State(Sam));
        Assert.True(Has(actions, JoinActionKind.SendWelcome, Sam));
        Assert.Equal(new[] { Sam }, _t.AwaitingApproval);
    }

    // ---------------------------------------------------------------- Stage 3: catch-up by replay

    [Fact]
    public void ReplayModeCatchesUpAndMerges()
    {
        JoinRunning(Sam, JoinMode.Replay);
        Assert.Equal(JoinState.WaitingToJoin, State(Sam));
        CatchUp(Sam, 7);
    }

    [Fact]
    public void FilesFromAnOlderTransferDontCount()
    {
        JoinRunning(Sam, JoinMode.Replay);
        _t.Tick(0);
        _t.FilesSent(Sam, 8);
        _t.FilesLoaded(Sam, 7);
        _t.Tick(0);
        Assert.Equal(JoinState.ReceivingFiles, State(Sam));
    }

    [Fact]
    public void ANewAreaWhileFilesTravelStartsTheCatchUpOver()
    {
        JoinRunning(Sam, JoinMode.Replay);
        _t.Tick(0);
        _world.AreaL = 500;
        _t.Tick(0);
        Assert.Equal(JoinState.WaitingToJoin, State(Sam));
        Assert.True(Has(_t.Tick(0), JoinActionKind.SendCatchUpFiles, Sam));
        Assert.Equal(500, _t.Get(Sam).CatchUpL);
    }

    [Fact]
    public void NoCatchUpWhenTheAreaLogIsInvalidOrDlcWouldNarrow()
    {
        JoinRunning(Sam, JoinMode.Replay);
        _world.AreaValid = false;
        Assert.Empty(_t.Tick(0));
        _world.AreaValid = true;
        _world.MissingDlc.Add(Sam);
        Assert.Empty(_t.Tick(0));
        Assert.Equal(JoinState.WaitingToJoin, State(Sam));
    }

    [Fact]
    public void ACatchUpThatTakesTooLongFallsBackToAReloadAndAsksAgainWithApproval()
    {
        JoinRunning(Sam, JoinMode.Replay);
        _t.Tick(0);
        _t.FilesSent(Sam, 1);
        _t.FilesLoaded(Sam, 1);
        _t.Tick(0);
        _world.Mode = JoinMode.Approval; // the host changed the Join Mode meanwhile
        _world.Now = JoinTracker.CatchUpTimeout + 1;
        var actions = _t.Tick(0);
        Assert.True(Has(actions, JoinActionKind.AbortCatchUp, Sam));
        Assert.True(Has(actions, JoinActionKind.AskAgain, Sam));
        Assert.Equal(JoinState.WaitingForApproval, State(Sam));
        Assert.Equal(JoinPath.Reload, _t.Get(Sam).Path);
    }

    [Fact]
    public void AFailedReplayJoinsByAReload()
    {
        JoinRunning(Sam, JoinMode.Replay);
        _t.Tick(0);
        _t.FilesSent(Sam, 1);
        _t.FilesLoaded(Sam, 1);
        _t.Tick(0);
        _t.ReplayFailed(Sam);
        Assert.Equal(JoinState.WaitingToJoin, State(Sam));
        Assert.Equal(JoinPath.Reload, _t.Get(Sam).Path);
        Assert.Empty(_t.Tick(0)); // no new catch-up
    }

    // ---------------------------------------------------------------- Stage 2: reload in place

    [Fact]
    public void AutoModeJoinsWithTheNextReload()
    {
        JoinRunning(Sam, JoinMode.Auto);
        Assert.Empty(_t.Tick(0)); // no catch-up
        var actions = _t.ReloadChance();
        Assert.True(Has(actions, JoinActionKind.StartReload, Sam));
        Assert.Equal(JoinState.InReload, State(Sam));
        Assert.True(_t.ReloadUnderWay);
        _t.Joined();
        Assert.Equal(JoinState.Playing, State(Sam));
        Assert.False(_t.ReloadUnderWay);
    }

    [Fact]
    public void ApprovalModeWaitsForTheHost()
    {
        var actions = JoinRunning(Sam, JoinMode.Approval);
        Assert.True(Has(actions, JoinActionKind.SendWelcome, Sam));
        Assert.Empty(_t.ReloadChance());
        _t.Approve(Sam);
        Assert.Equal(JoinState.WaitingToJoin, State(Sam));
        Assert.True(Has(_t.ReloadChance(), JoinActionKind.StartReload, Sam));
    }

    [Fact]
    public void AReloadWaitsForTheJoinersGameToStart()
    {
        _world.Mode = JoinMode.Auto;
        _t.CoopStarted(false);
        _t.Connected(Sam);
        Assert.Empty(_t.ReloadChance());
        _t.GameStarted(Sam);
        Assert.NotEmpty(_t.ReloadChance());
    }

    [Fact]
    public void AReloadTakesJoinersCatchingUpAndDoesntAskAgain()
    {
        JoinRunning(Robin, JoinMode.Auto);
        _world.Mode = JoinMode.Replay;
        _t.Connected(Sam);
        _t.GameStarted(Sam);
        _t.Tick(0);
        _t.FilesSent(Sam, 1);
        _t.FilesLoaded(Sam, 1);
        _t.Tick(0);
        _world.Mode = JoinMode.Approval;
        var actions = _t.ReloadChance();
        Assert.True(Has(actions, JoinActionKind.AbortCatchUp, Sam));
        Assert.False(Has(actions, JoinActionKind.AskAgain));
        Assert.Equal(JoinState.InReload, State(Sam));
        Assert.Equal(JoinState.InReload, State(Robin));
    }

    [Fact]
    public void ACancelledReloadPutsItsJoinersBackInTheQueue()
    {
        JoinRunning(Sam, JoinMode.Auto);
        _t.ReloadChance();
        _t.ReloadCancelled();
        Assert.Equal(JoinState.WaitingToJoin, State(Sam));
        Assert.NotEmpty(_t.ReloadChance());
    }

    [Fact]
    public void APostponedJoinWaitsForTheNextReload()
    {
        JoinRunning(Sam, JoinMode.Auto);
        _t.ReloadChance();
        _t.Joined();
        _t.Postponed(new[] { Sam });
        Assert.Equal(JoinState.WaitingToJoin, State(Sam));
    }

    [Fact]
    public void NoCatchUpStartsDuringAReload()
    {
        JoinRunning(Robin, JoinMode.Auto);
        _t.ReloadChance();
        _world.Mode = JoinMode.Replay;
        _t.Connected(Sam);
        Assert.Empty(_t.Tick(0));
        Assert.Equal(JoinState.WaitingToJoin, State(Sam));
    }

    // ---------------------------------------------------------------- return to the area start

    [Fact]
    public void ReturnToAreaStartLetsEveryoneWaitingInAndTellsThem()
    {
        JoinRunning(Sam, JoinMode.Approval);
        Assert.True(_t.CanReturn);
        var actions = _t.ReturnChosen();
        Assert.True(Has(actions, JoinActionKind.StartReturn, Sam));
        Assert.False(Has(actions, JoinActionKind.SendWelcome, Sam)); // the drop-in tells them
        Assert.Equal(JoinState.InReload, State(Sam));
        Assert.False(_t.CanReturn);
        _t.Joined();
        Assert.Equal(JoinState.Playing, State(Sam));
    }

    [Fact]
    public void SomeoneConnectingDuringAReturnWaitsForTheNextChance()
    {
        JoinRunning(Sam, JoinMode.Auto);
        _t.ReturnChosen();
        _world.Mode = JoinMode.Replay;
        _t.Connected(Robin);
        Assert.Empty(_t.Tick(0));
        _t.Joined();
        Assert.Equal(JoinState.WaitingToJoin, State(Robin));
        Assert.True(Has(_t.Tick(0), JoinActionKind.SendCatchUpFiles, Robin));
    }

    [Fact]
    public void NoReturnWhenEveryoneJoinsByReplay()
    {
        JoinRunning(Sam, JoinMode.Replay);
        Assert.False(_t.CanReturn);
    }

    // ---------------------------------------------------------------- leaving and re-syncing

    [Fact]
    public void LeavingDropsThePlayerOnTheLeaveFrame()
    {
        _t.Connected(Sam);
        _t.CoopStarted(false);
        _t.Leaves(Sam, 50);
        Assert.Equal(JoinState.Leaving, State(Sam));
        Assert.Empty(_t.Tick(49));
        Assert.True(Has(_t.Tick(50), JoinActionKind.Drop, Sam));
        Assert.Null(_t.StateOf(Sam));
    }

    [Fact]
    public void OutOfSyncRejoinsByReplay()
    {
        _world.Mode = JoinMode.Auto;
        _t.Connected(Sam);
        _t.GameStarted(Sam);
        _t.CoopStarted(false);
        _t.OutOfSync(Sam, 50);
        Assert.Equal(JoinState.Rejoining, State(Sam));
        Assert.Empty(_t.Tick(49));
        Assert.True(Has(_t.Tick(50), JoinActionKind.Rejoin, Sam));
        Assert.Equal(JoinState.WaitingToJoin, State(Sam));
        Assert.Equal(JoinPath.Replay, _t.Get(Sam).Path);
        Assert.True(Has(_t.Tick(51), JoinActionKind.SendCatchUpFiles, Sam));
    }

    [Fact]
    public void AFriendWhoJoinedByAReloadRejoinsByReplay()
    {
        JoinRunning(Sam, JoinMode.Auto);
        _t.ReloadChance();
        _t.Joined();
        _t.OutOfSync(Sam, 50);
        _t.Tick(50);
        Assert.Equal(JoinPath.Replay, _t.Get(Sam).Path);
    }

    [Fact]
    public void OutOfSyncWithNoReplayAsksAgainWithApproval()
    {
        _world.Mode = JoinMode.Approval;
        _t.Connected(Sam);
        _t.CoopStarted(false);
        _t.OutOfSync(Sam, 50);
        _world.AreaValid = false;
        var actions = _t.Tick(50);
        Assert.True(Has(actions, JoinActionKind.AskAgain, Sam));
        Assert.Equal(JoinState.WaitingForApproval, State(Sam));
    }

    [Fact]
    public void OutOfSyncWithJoiningOffDropsThePlayer()
    {
        _world.Mode = JoinMode.Off;
        _t.Connected(Sam);
        _t.CoopStarted(false);
        _t.OutOfSync(Sam, 50);
        var actions = _t.Tick(50);
        Assert.True(Has(actions, JoinActionKind.Reject, Sam));
        Assert.True(Has(actions, JoinActionKind.Drop, Sam));
        Assert.False(Has(actions, JoinActionKind.Rejoin, Sam));
        Assert.Null(_t.StateOf(Sam));
    }

    [Fact]
    public void ThreeRejoinsInTwoMinutesHoldThePlayerForAMinute()
    {
        _world.Mode = JoinMode.Replay;
        _t.Connected(Sam);
        _t.GameStarted(Sam);
        _t.CoopStarted(false);
        for (int i = 0; i < JoinTracker.OutOfSyncLimit; i++)
        {
            _world.Now = i * 10;
            bool held = _t.OutOfSync(Sam, 50);
            Assert.Equal(i == JoinTracker.OutOfSyncLimit - 1, held);
            _t.Tick(50);
            if (!held) CatchUp(Sam, i);
        }
        Assert.Empty(_t.Tick(51));
        _world.Now += JoinTracker.OutOfSyncHold;
        Assert.True(Has(_t.Tick(52), JoinActionKind.SendCatchUpFiles, Sam));
    }

    [Fact]
    public void LeavingWinsOverGoingOutOfSync()
    {
        _t.Connected(Sam);
        _t.CoopStarted(false);
        _t.Leaves(Sam, 50);
        _t.OutOfSync(Sam, 52);
        Assert.Equal(JoinState.Leaving, State(Sam));
        Assert.True(Has(_t.Tick(50), JoinActionKind.Drop, Sam));
    }

    // ---------------------------------------------------------------- co-op stopping and starting again

    [Fact]
    public void StoppingDropsThoseLeavingAndPutsEveryoneElseInTheLobby()
    {
        _t.Connected(Sam);
        _t.Connected(Robin);
        _t.CoopStarted(false);
        _t.Leaves(Sam, 500);
        _t.OutOfSync(Robin, 500);
        var actions = _t.CoopStopped();
        Assert.True(Has(actions, JoinActionKind.Drop, Sam));
        Assert.Null(_t.StateOf(Sam));
        Assert.Equal(JoinState.InLobby, State(Robin));
        // The next run: Robin's old leave frame comes round again and nothing happens.
        _t.CoopStarted(false);
        Assert.Empty(_t.Tick(500));
        Assert.Equal(JoinState.Playing, State(Robin));
    }

    [Fact]
    public void WantsReloadOnlyWhenSomeoneCanComeInWithOne()
    {
        JoinRunning(Sam, JoinMode.Auto);
        Assert.True(_t.WantsReload);
        Assert.Equal(new[] { Sam }, _t.ReloadChance().Single(a => a.Kind == JoinActionKind.StartReload).Players);
        Assert.Equal(new[] { Sam }, _t.InReload);
        Assert.False(_t.WantsReload); // one under way
        _t.Joined();
        Assert.False(_t.WantsReload);
        Assert.Empty(_t.InReload);
    }

    [Fact]
    public void ANewRunLiftsHolds()
    {
        _world.Mode = JoinMode.Replay;
        _t.Connected(Sam);
        _t.CoopStarted(false);
        for (int i = 0; i < JoinTracker.OutOfSyncLimit; i++) { _t.OutOfSync(Sam, 50); _t.Tick(50); _t.CoopStopped(); _t.CoopStarted(false); }
        Assert.Equal(0, _t.Get(Sam).NotBefore);
    }

    [Fact]
    public void AJoinerStillJoiningWhenCoopStopsIsInTheLobby()
    {
        JoinRunning(Sam, JoinMode.Replay);
        _t.Tick(0);
        _t.CoopStopped();
        Assert.Equal(JoinState.InLobby, State(Sam));
        Assert.False(_t.AnyJoining);
    }
}
