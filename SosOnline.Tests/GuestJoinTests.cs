using SosOnline.Net;
using Xunit;
using S = SosOnline.Net.GuestJoinState;

namespace SosOnline.Tests;

public class GuestJoinTests
{
    private readonly GuestJoin _g = new();

    [Fact]
    public void StartsOutsideAnySession() => Assert.Equal(S.None, _g.State);

    [Fact]
    public void ATitleScreenStartLoadsTheHostsFilesThenPlays()
    {
        _g.Welcomed(asking: false, joining: false);
        Assert.Equal(S.InLobby, _g.State);
        _g.FilesArrived();
        Assert.Equal(S.LoadingFiles, _g.State);
        _g.FilesLoaded();
        Assert.Equal(S.InLobby, _g.State);
        _g.Started();
        Assert.Equal(S.Playing, _g.State);
    }

    [Fact]
    public void JoiningByCatchUp()
    {
        _g.Welcomed(false, joining: true);
        Assert.Equal(S.WaitingToJoin, _g.State);
        _g.FilesArrived();
        _g.FilesLoaded();
        Assert.Equal(S.WaitingToJoin, _g.State);
        _g.CatchUpStarted();
        Assert.Equal(S.Replaying, _g.State);
        Assert.False(_g.Rejoin);
        _g.Merged();
        Assert.Equal(S.Playing, _g.State);
    }

    [Fact]
    public void JoiningByAReloadInPlace()
    {
        _g.Welcomed(false, true);
        _g.FilesArrived();
        _g.FilesLoaded();
        _g.Started();
        Assert.Equal(S.Playing, _g.State);
    }

    [Fact]
    public void ApprovalWaitsUntilTheHostLetsUsIn()
    {
        _g.Welcomed(asking: true, joining: true);
        Assert.Equal(S.WaitingForApproval, _g.State);
        _g.Welcomed(asking: false, joining: true);
        Assert.Equal(S.WaitingToJoin, _g.State);
    }

    [Fact]
    public void AFailedReplayWaitsForTheReload()
    {
        _g.Welcomed(false, true);
        _g.CatchUpStarted();
        _g.JoinStopped();
        Assert.Equal(S.WaitingToJoin, _g.State);
        _g.CoopStopped(); // the stop that follows doesn't undo the wait
        Assert.Equal(S.WaitingToJoin, _g.State);
    }

    [Fact]
    public void APostponedReloadWaitsForTheNextTry()
    {
        _g.Welcomed(false, true);
        _g.Started();
        _g.JoinStopped();
        Assert.Equal(S.WaitingToJoin, _g.State);
    }

    [Fact]
    public void OutOfSyncRejoinsByReplay()
    {
        _g.Welcomed(false, false);
        _g.Started();
        _g.WentOutOfSync();
        Assert.Equal(S.OutOfSync, _g.State);
        _g.LeftRun();
        Assert.Equal(S.WaitingToRejoin, _g.State);
        _g.FilesArrived();
        _g.FilesLoaded();
        Assert.Equal(S.WaitingToRejoin, _g.State);
        _g.CatchUpStarted();
        Assert.Equal(S.Replaying, _g.State);
        Assert.True(_g.Rejoin);
        Assert.Equal("Replaying (rejoin)", _g.ToString());
        _g.Merged();
        Assert.Equal(S.Playing, _g.State);
        Assert.False(_g.Rejoin);
    }

    [Fact]
    public void RejoinFilesThatArriveBeforeTheLeaveFrameLoadOnceWeLeave()
    {
        _g.Started();
        _g.WentOutOfSync();
        _g.FilesArrived(); // the host sent them; our run hasn't reached the leave frame yet
        Assert.Equal(S.OutOfSync, _g.State);
        _g.LeftRun();
        Assert.Equal(S.LoadingFiles, _g.State);
        Assert.True(_g.AwaitingRejoin);
        _g.FilesLoaded();
        Assert.Equal(S.WaitingToRejoin, _g.State);
        _g.CatchUpStarted();
        Assert.True(_g.ReplayingRejoin);
    }

    [Fact]
    public void ARejoinWhoseReplayFailsWaitsBehindTheRejoinScreen()
    {
        _g.Started();
        _g.WentOutOfSync();
        _g.LeftRun();
        _g.CatchUpStarted();
        _g.JoinStopped();
        Assert.Equal(S.WaitingToRejoin, _g.State);
        _g.Started(); // the reload in place
        Assert.Equal(S.Playing, _g.State);
        Assert.False(_g.Rejoin);
    }

    [Fact]
    public void LeavingCoopWhilePlayingIsTheLobby()
    {
        _g.Started();
        _g.LeftRun();
        Assert.Equal(S.InLobby, _g.State);
        Assert.False(_g.Rejoin);
    }

    [Fact]
    public void TheHostStoppingCoopMidReplayIsTheLobby()
    {
        _g.Welcomed(false, true);
        _g.CatchUpStarted();
        _g.CoopStopped();
        Assert.Equal(S.InLobby, _g.State);
    }

    [Fact]
    public void TheHostStoppingCoopWhileWeAreOutOfSyncIsTheLobby()
    {
        _g.Started();
        _g.WentOutOfSync();
        _g.CoopStopped();
        Assert.Equal(S.InLobby, _g.State);
        Assert.False(_g.Rejoin);
    }

    [Fact]
    public void BackAtTheTitleScreenFromAnyWait()
    {
        _g.Welcomed(asking: true, joining: true);
        _g.BackAtTitle();
        Assert.Equal(S.InLobby, _g.State);
        _g.Started();
        _g.WentOutOfSync();
        _g.LeftRun();
        _g.BackAtTitle();
        Assert.Equal(S.InLobby, _g.State);
        Assert.False(_g.Rejoin);
    }

    [Fact]
    public void AWelcomeDuringTheRunChangesNothing()
    {
        _g.Started();
        _g.Welcomed(false, true);
        Assert.Equal(S.Playing, _g.State);
        _g.WentOutOfSync();
        _g.LeftRun();
        _g.Welcomed(true, true);
        Assert.Equal(S.WaitingToRejoin, _g.State);
    }

    [Fact]
    public void TheRejoinScreenCoversFromTheLeaveFrameToTheReplay()
    {
        _g.Started();
        _g.WentOutOfSync();
        Assert.False(_g.AwaitingRejoin); // still playing until the leave frame
        _g.LeftRun();
        Assert.True(_g.AwaitingRejoin);
        _g.FilesArrived();
        Assert.True(_g.AwaitingRejoin);
        _g.FilesLoaded();
        Assert.True(_g.AwaitingRejoin);
        _g.CatchUpStarted();
        Assert.False(_g.AwaitingRejoin);
        Assert.True(_g.ReplayingRejoin);
        _g.JoinStopped();
        Assert.True(_g.AwaitingRejoin);
        Assert.False(_g.ReplayingRejoin);
        _g.Started();
        Assert.False(_g.AwaitingRejoin);
    }

    [Fact]
    public void AFirstJoinIsNeverARejoin()
    {
        _g.Welcomed(false, true);
        _g.FilesArrived();
        Assert.False(_g.AwaitingRejoin);
        _g.FilesLoaded();
        _g.CatchUpStarted();
        Assert.False(_g.ReplayingRejoin);
        _g.JoinStopped();
        Assert.False(_g.AwaitingRejoin);
    }

    [Fact]
    public void CoopStoppingWhileOutOfSyncAwaitsNoRejoin()
    {
        _g.Started();
        _g.WentOutOfSync();
        _g.CoopStopped();
        Assert.False(_g.AwaitingRejoin);
    }

    [Fact]
    public void LeavingTheSessionResetsEverything()
    {
        _g.Started();
        _g.WentOutOfSync();
        _g.Left();
        Assert.Equal(S.None, _g.State);
        Assert.False(_g.Rejoin);
    }
}
