using System;
using System.Collections.Generic;
using System.Linq;
using SosOnline.Lockstep;
using Xunit;

namespace SosOnline.Tests;

public class LockstepEngineTests
{
    static LockstepEngineTests()
    {
        // InputSnapshot sizes itself from the action table: two actions, one per kind of input the tests send.
        if (!ActionTable.Ready) ActionTable.Set(new[] { (1, "Player"), (2, "System") });
    }

    /// <summary>
    /// The game as one PC's engine sees it. Each capture is numbered (slot input on action 0, System input on action 1),
    /// so the frames where they end up show what was lost, repeated or moved.
    /// </summary>
    private sealed class FakeGame : ILockstepGame
    {
        private readonly int _pc;
        private short _captured, _capturedSystem;
        public readonly List<short> Captures = new();
        public readonly SortedDictionary<int, short[]> Applied = new(); // frame → each channel's capture number (0: empty)
        public readonly Dictionary<int, int> Seeds = new();
        public readonly List<string> Errors = new();
        private InputSnapshot[] _pending;
        public bool Active;

        public FakeGame(int pc) { _pc = pc; }

        public void Started(InputSnapshot[] first) => Active = true;
        public void Stopped() => Active = false;

        public InputSnapshot CaptureLocal(int slot, InputSnapshot previous)
        {
            var s = new InputSnapshot();
            s.Axis[0] = ++_captured;
            Captures.Add(_captured);
            return s;
        }

        public InputSnapshot CaptureSystem(InputSnapshot previous)
        {
            var s = new InputSnapshot();
            s.Axis[1] = ++_capturedSystem;
            return s;
        }

        public void SetInput(InputSnapshot[] channels) => _pending = channels;

        public void BeginFrame(int frame, int randomSeed)
        {
            Applied[frame] = _pending.Select((c, i) => c == null ? (short)-1 : c.Axis[i == Channels.System ? 1 : 0]).ToArray();
            Seeds[frame] = randomSeed;
        }

        public float Time => 0;
        public float RealTime => 0;
        public void Info(string message) { }
        public void Error(string message) => Errors.Add($"PC{_pc}: {message}");
    }

    /// <summary>Two or three PCs on a perfect network: every input reaches every other PC at once.</summary>
    private sealed class Net
    {
        public readonly LockstepEngine[] Engines;
        public readonly FakeGame[] Games;
        public readonly List<string> Failures = new();
        public readonly List<(int pc, int frame, int from, int to)> DelayChanges = new();

        public Net(int pcs, int delay)
        {
            Games = Enumerable.Range(0, pcs).Select(i => new FakeGame(i)).ToArray();
            Engines = Games.Select(g => new LockstepEngine(g) { StallTimeoutMs = 200 }).ToArray();
            var occupied = Enumerable.Range(0, Channels.Slots).Select(s => s < pcs).ToArray();
            for (int i = 0; i < pcs; i++)
            {
                int me = i;
                var e = Engines[i];
                e.SendInput = (frame, slot, local, system) =>
                {
                    foreach (var other in Engines) if (other != e) other.OnRemoteInput(frame, slot, local, system);
                };
                e.Failed = reason => Failures.Add($"PC{me}: {reason}");
                e.DelayChanged = (frame, from, to) => DelayChanges.Add((me, frame, from, to));
                e.Start(i, i == 0, occupied, delay, seed: 777);
            }
        }

        /// <summary>Every PC runs one frame, host first.</summary>
        public void Step()
        {
            foreach (var e in Engines) e.Tick();
        }

        public void Run(int frames)
        {
            for (int i = 0; i < frames; i++) Step();
        }

        /// <summary>Every PC applied the same input and the same seed on every frame they all ran.</summary>
        public void AssertSame()
        {
            Assert.Empty(Failures);
            Assert.Empty(Games.SelectMany(g => g.Errors));
            var host = Games[0];
            foreach (var g in Games.Skip(1))
                foreach (var (frame, channels) in g.Applied)
                {
                    Assert.True(host.Applied.ContainsKey(frame), $"host never ran f{frame}");
                    Assert.Equal(host.Applied[frame], channels);
                    Assert.Equal(host.Seeds[frame], g.Seeds[frame]);
                }
        }

        /// <summary>Each PC's captures were applied once each, in order, with nothing else in its slot.</summary>
        public void AssertNothingLost(int slot)
        {
            var applied = Games[0].Applied.Values.Select(c => c[slot]).Where(n => n > 0).ToList();
            var sent = Games[slot].Captures.Take(applied.Count).ToList();
            Assert.Equal(sent, applied);
            // Only the last few captures can still be on their way.
            Assert.InRange(Games[slot].Captures.Count - applied.Count, 0, 15);
        }
    }

    [Fact]
    public void EveryPcAppliesTheSameInputOnTheSameFrame()
    {
        var net = new Net(3, delay: 3);
        net.Run(120);
        net.AssertSame();
        for (int s = 0; s < 3; s++) net.AssertNothingLost(s);
        Assert.All(net.Engines, e => Assert.Equal(119, e.AppliedFrame));
    }

    [Fact]
    public void InputCapturedOnAFrameIsAppliedDelayFramesLater()
    {
        var net = new Net(2, delay: 4);
        net.Run(50);
        net.AssertSame();
        // A new run's first 4 frames are empty on every channel; capture 1 (taken on f0) runs on f4.
        for (int f = 0; f < 4; f++) Assert.Equal(new short[] { 0, 0, 0, 0 }, net.Games[0].Applied[f]);
        Assert.Equal(-1, net.Games[0].Applied[4][2]);
        Assert.Equal(1, net.Games[0].Applied[4][1]);
        Assert.Equal(1, net.Games[0].Applied[4][Channels.System]);
        Assert.Equal(4, net.Engines[1].DelayOf(30));
        Assert.Equal(26, net.Engines[1].OriginOf(30));
    }

    [Theory]
    [InlineData(3, 6)]
    [InlineData(6, 2)]
    [InlineData(2, 15)]
    [InlineData(8, 1)]
    public void ADelayChangeOnAFrameKeepsEveryPcTogether(int from, int to)
    {
        var net = new Net(3, delay: from);
        net.Run(40);
        foreach (var e in net.Engines) e.ScheduleDelay(50, to);
        net.Run(80);
        net.AssertSame();
        for (int s = 0; s < 3; s++) net.AssertNothingLost(s);
        Assert.All(net.Engines, e => Assert.Equal(to, e.Delay));
        Assert.Equal(new[] { 0, 1, 2 }, net.DelayChanges.Select(c => c.pc));
        Assert.All(net.DelayChanges, c => Assert.Equal((50, from, to), (c.frame, c.from, c.to)));
        // Input captured from the change on uses the new delay.
        Assert.Equal(to, net.Engines[0].DelayOf(110));
        Assert.Equal(from, net.Engines[0].DelayOf(45));
    }

    [Fact]
    public void ALargerDelayLeavesEmptyFramesAndNoGap()
    {
        var net = new Net(2, delay: 2);
        net.Run(20);
        foreach (var e in net.Engines) e.ScheduleDelay(20, 5);
        net.Run(30);
        net.AssertSame();
        // f22 had its input already; f22..f24 were filled empty (the frames the old delay never captured).
        var host = net.Games[0].Applied;
        Assert.True(host[21][1] > 0);
        for (int f = 22; f < 25; f++) Assert.Equal(0, host[f][1]);
        Assert.True(host[25][1] > 0);
        Assert.Equal(host[21][1] + 1, host[25][1]);
    }

    [Fact]
    public void SeveralChangesUpAndDown()
    {
        var net = new Net(3, delay: 3);
        var plan = new (int frame, int delay)[] { (30, 7), (60, 2), (61, 4), (90, 1), (120, 9), (150, 3) };
        foreach (var e in net.Engines)
            foreach (var (frame, delay) in plan) e.ScheduleDelay(frame, delay);
        Assert.All(net.Engines, e => Assert.Equal(9, e.MaxPendingDelay));
        Assert.All(net.Engines, e => Assert.Equal(4, e.DelayScheduledAt(75)));
        net.Run(200);
        net.AssertSame();
        for (int s = 0; s < 3; s++) net.AssertNothingLost(s);
        Assert.Equal(plan.Length * 3, net.DelayChanges.Count);
    }

    [Fact]
    public void ThePlayersHoldEmptiesEverySlotButNotTheSystemPlayer()
    {
        var net = new Net(2, delay: 3);
        net.Run(10);
        foreach (var e in net.Engines) e.HoldPlayers(after: 20, until: 30);
        net.Run(40);
        net.AssertSame();
        var host = net.Games[0].Applied;
        Assert.True(host[20][0] > 0);
        for (int f = 21; f <= 30; f++)
        {
            Assert.Equal(0, host[f][0]);
            Assert.Equal(0, host[f][1]);
            Assert.True(host[f][Channels.System] > 0);
        }
        Assert.True(host[31][1] > 0);
    }

    [Fact]
    public void APlayerWhoLeavesIsNotWaitedFor()
    {
        var net = new Net(3, delay: 3);
        bool left = false;
        net.Engines[2].LeftSession = () => left = true;
        net.Run(20);
        foreach (var e in net.Engines) e.SetLeaveFrame(2, 40);
        net.Run(60);
        Assert.True(left);
        Assert.False(net.Engines[2].Running);
        Assert.Equal(39, net.Engines[2].AppliedFrame);
        Assert.Equal(79, net.Engines[0].AppliedFrame);
        Assert.Equal(79, net.Engines[1].AppliedFrame);
        Assert.Equal(-1, net.Games[0].Applied[45][2]);
        net.AssertSame();
    }

    /// <summary>
    /// A third player catching up replays an area in which another player left and rejoined (World Map test,
    /// 2026-12-04): the rejoin must not erase that player's earlier stretch, or its Join press near the area entry is
    /// dropped and the characters end up with the wrong players.
    /// </summary>
    [Fact]
    public void AReplayKeepsAPlayersStretchBeforeTheyLeftAndRejoined()
    {
        var game = new FakeGame(2);
        var e = new LockstepEngine(game) { StallTimeoutMs = 200 };
        e.Start(2, false, new[] { true, true, true }, delay: 2, seed: 777);
        e.Observer = true;
        // The host's roster since the entry, as the catch-up applies it: P2 leaves at 40, rejoins at 60.
        e.SetLeaveFrame(1, 40);
        e.AddSlot(1, 60);
        for (int f = 2; f < 80; f++)
        {
            var ch = new InputSnapshot[Channels.Count];
            for (int s = 0; s < Channels.Slots; s++)
            {
                if (s == 1 && f >= 40 && f < 60) continue;
                ch[s] = new InputSnapshot();
                ch[s].Axis[0] = (short)(1000 * (s + 1) + f);
            }
            ch[Channels.System] = new InputSnapshot();
            ch[Channels.System].Axis[1] = (short)f;
            e.OnRemoteFrame(f, ch);
        }
        for (int i = 0; i < 80; i++) e.Tick();
        Assert.Empty(game.Errors);
        Assert.Equal(79, e.AppliedFrame);
        Assert.Equal(2010, game.Applied[10][1]);
        Assert.Equal(2039, game.Applied[39][1]);
        Assert.True(game.Applied[50][1] <= 0);
        Assert.Equal(2070, game.Applied[70][1]);
        Assert.True(e.InSessionAt(1, 10));
        Assert.False(e.InSessionAt(1, 50));
        Assert.True(e.InSessionAt(1, 70));
    }

    [Fact]
    public void MissingInputStallsThenFails()
    {
        var net = new Net(2, delay: 2);
        net.Engines[1].SendInput = (_, _, _, _) => { };
        net.Run(3);
        Assert.Contains(net.Failures, f => f.StartsWith("PC0: no input from peers"));
        Assert.False(net.Engines[0].Running);
        Assert.False(net.Games[0].Active);
    }

    [Fact]
    public void AScheduledActionRunsOnItsFrameAfterTheInputIsSet()
    {
        var net = new Net(2, delay: 2);
        var ran = new List<(int pc, int frame, bool hadInput)>();
        for (int i = 0; i < 2; i++)
        {
            int pc = i;
            var e = net.Engines[i];
            e.Schedule(12, () => ran.Add((pc, e.AppliedFrame, net.Games[pc].Applied.ContainsKey(12))));
        }
        net.Run(20);
        Assert.Equal(new[] { (0, 12, true), (1, 12, true) }, ran);
    }
}
