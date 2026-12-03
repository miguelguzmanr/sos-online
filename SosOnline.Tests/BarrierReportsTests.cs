using System.Linq;
using SosOnline.Net;
using Xunit;

namespace SosOnline.Tests;

public class BarrierReportsTests
{
    private const int Slots = 3;

    private static bool[] InSession(params int[] slots)
    {
        var a = new bool[Slots];
        foreach (int s in slots) a[s] = true;
        return a;
    }

    [Fact]
    public void ReleasesOnceEveryPcInTheSessionGotThere()
    {
        var b = new BarrierReports<int>(inOrder: true);
        var two = InSession(0, 1);
        b.Report(0, 1, 100);
        Assert.Empty(b.TakeReleases(105, 3, Slots, s => two[s]));
        b.Report(1, 1, 104);
        var r = Assert.Single(b.TakeReleases(110, 3, Slots, s => two[s]));
        Assert.Equal(1, r.Key);
        Assert.Equal(110 + 3 + BarrierReports<int>.ReleaseMargin, r.Frame);
        Assert.Equal("P1 f100, P2 f104", r.Arrivals);
        Assert.Equal(0, b.Pending);
        Assert.Empty(b.TakeReleases(111, 3, Slots, s => two[s]));
    }

    [Fact]
    public void APcNotInTheSessionIsNotWaitedFor()
    {
        var b = new BarrierReports<int>(inOrder: true);
        var three = InSession(0, 1, 2);
        b.Report(0, 1, 100);
        b.Report(2, 1, 101);
        Assert.Empty(b.TakeReleases(102, 2, Slots, s => three[s]));
        // P2 leaves: the step no longer waits for it.
        var two = InSession(0, 2);
        Assert.Single(b.TakeReleases(103, 2, Slots, s => two[s]));
    }

    [Fact]
    public void InOrderAStepWaitsForEveryEarlierOne()
    {
        var b = new BarrierReports<int>(inOrder: true);
        var two = InSession(0, 1);
        b.Report(0, 2, 200);
        b.Report(1, 2, 201);
        b.Report(0, 1, 100);
        Assert.Empty(b.TakeReleases(210, 2, Slots, s => two[s]));
        b.Report(1, 1, 101);
        var rs = b.TakeReleases(220, 2, Slots, s => two[s]);
        Assert.Equal(new[] { 1, 2 }, rs.Select(r => r.Key));
        Assert.All(rs, r => Assert.Equal(225, r.Frame));
    }

    [Fact]
    public void OutOfOrderEachStepReleasesOnItsOwn()
    {
        var b = new BarrierReports<string>(inOrder: false);
        var two = InSession(0, 1);
        b.Report(0, "a", 10);
        b.Report(0, "b", 11);
        b.Report(1, "b", 12);
        var r = Assert.Single(b.TakeReleases(20, 2, Slots, s => two[s]));
        Assert.Equal("b", r.Key);
        Assert.Equal(1, b.Pending);
        b.Report(1, "a", 21);
        Assert.Equal("a", Assert.Single(b.TakeReleases(22, 2, Slots, s => two[s])).Key);
    }

    [Fact]
    public void OutOfOrderReleasesInReportOrder()
    {
        var b = new BarrierReports<string>(inOrder: false);
        var one = InSession(0);
        foreach (var k in new[] { "z", "a", "m" }) b.Report(0, k, 1);
        Assert.Equal(new[] { "z", "a", "m" }, b.TakeReleases(5, 2, Slots, s => one[s]).Select(r => r.Key));
    }

    [Fact]
    public void ALaterReportFromTheSamePcReplacesItsFrame()
    {
        var b = new BarrierReports<int>(inOrder: true);
        var one = InSession(0);
        b.Report(0, 1, 100);
        b.Report(0, 1, 107);
        Assert.Equal("P1 f107", Assert.Single(b.TakeReleases(110, 2, Slots, s => one[s])).Arrivals);
    }

    [Fact]
    public void ClearForgetsEveryReport()
    {
        var b = new BarrierReports<int>(inOrder: true);
        var one = InSession(0);
        b.Report(0, 1, 100);
        b.Clear();
        Assert.Equal(0, b.Pending);
        Assert.Empty(b.TakeReleases(110, 2, Slots, s => one[s]));
    }
}
