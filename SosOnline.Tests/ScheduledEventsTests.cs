using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SosOnline.Net;
using Xunit;

namespace SosOnline.Tests;

public class ScheduledEventsTests
{
    /// <summary>A lockstep engine reduced to what the module uses: actions on frames, and delay changes at a frame's start.</summary>
    private sealed class FakeScheduler : ScheduledEvents.IScheduler
    {
        private readonly SortedDictionary<int, List<Action>> _actions = new();
        public readonly SortedDictionary<int, int> Delays = new();
        public bool Running { get; set; } = true;
        public int NextFrame { get; set; }

        public void Schedule(int frame, Action action)
        {
            if (!_actions.TryGetValue(frame, out var list)) _actions[frame] = list = new List<Action>();
            list.Add(action);
        }

        public void RunFrame(int frame, Action<int> onDelay)
        {
            if (Delays.Remove(frame, out int d)) onDelay(d);
            if (_actions.Remove(frame, out var list)) foreach (var a in list) a();
            NextFrame = frame + 1;
        }
    }

    /// <summary>One PC: its settings and what the decisions did, frame by frame.</summary>
    private sealed class Pc
    {
        public readonly FakeScheduler Scheduler = new();
        public readonly ScheduledEvents Events;
        public readonly List<string> Errors = new();
        public byte Mode;
        public bool Bonus;
        public int Delay = 2;
        public readonly List<string> Done = new();
        public readonly Dictionary<int, string> Trace = new();

        public Pc(Func<IEnumerable<ScheduledEvents.Recipient>> recipients = null, Action<ulong, byte[]> send = null)
        {
            Events = new ScheduledEvents(Scheduler, recipients ?? (() => Array.Empty<ScheduledEvents.Recipient>()),
                send ?? ((_, _) => { }), null, Errors.Add);
            Events.Handle<TeamTimingEvent>((f, e) => Mode = e.Mode, current: () => new TeamTimingEvent(Mode), atEntry: e => Mode = e.Mode);
            Events.Handle<TeamBonusEvent>((f, e) => Bonus = e.On, current: () => new TeamBonusEvent(Bonus), atEntry: e => Bonus = e.On);
            Events.Handle<InputDelayEvent>((f, e) => Scheduler.Delays[f] = e.Delay, schedulesItself: true,
                current: () => new InputDelayEvent(Delay), atEntry: e => Delay = e.Delay);
            Events.Handle<TurnCommandEvent>((f, e) => Done.Add($"f{f} turn {e.Command}"));
            Events.Handle<AssignCharacterEvent>((f, e) => Done.Add($"f{f} P{e.Slot + 1} {e.Character}"));
        }

        public void RunTo(int last)
        {
            for (int f = Scheduler.NextFrame; f <= last; f++)
            {
                Scheduler.RunFrame(f, d => Delay = d);
                Trace[f] = $"mode {Mode} bonus {Bonus} delay {Delay} done [{string.Join(", ", Done)}]";
            }
        }
    }

    private static BinaryReader Reader(byte[] body) => new(new MemoryStream(body));

    private static byte[] Encoded(ScheduledEvents events)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        events.Encode(w);
        w.Flush();
        return ms.ToArray();
    }

    [Fact]
    public void ReplayGivesTheSameScheduleAsLivePlay()
    {
        const ulong joinerId = 7;
        const int L = 20;
        var sent = new List<(ulong id, byte[] body)>();
        bool joinerReplaying = false;
        var host = new Pc(() => joinerReplaying ? new[] { new ScheduledEvents.Recipient(joinerId, true, true) } : Array.Empty<ScheduledEvents.Recipient>(),
            (id, body) => sent.Add((id, body)));

        host.RunTo(9);
        host.Events.Decide(12, new TeamTimingEvent(1));
        host.Events.Decide(14, new InputDelayEvent(4));
        host.RunTo(17);
        host.Events.Decide(25, new TurnCommandEvent(3)); // decided before the entry, for a frame after it
        host.RunTo(L);
        host.Events.OnAreaEntry(L);
        host.RunTo(29);
        host.Events.Decide(32, new TeamBonusEvent(true));
        host.Events.Decide(33, new AssignCharacterEvent(1, "Valere"));
        host.RunTo(39);
        host.Events.Decide(42, new InputDelayEvent(6));
        host.Events.Decide(42, new TeamTimingEvent(2));
        host.RunTo(59);

        // The joiner gets the catch-up now; decisions from here on reach it live while it replays.
        byte[] catchUp = Encoded(host.Events);
        joinerReplaying = true;
        host.Events.Decide(63, new TurnCommandEvent(1));
        host.Events.Decide(64, new InputDelayEvent(3));
        host.RunTo(99);

        var joiner = new Pc();
        var replay = joiner.Events.Decode(Reader(catchUp));
        replay.ApplyEntry();
        Assert.Equal(new InputDelayEvent(4), replay.Entry<InputDelayEvent>());
        joiner.Scheduler.NextFrame = L + 1;
        replay.Schedule();
        Assert.Equal(2, sent.Count);
        Assert.All(sent, s => Assert.Equal(joinerId, s.id));
        foreach (var (_, body) in sent) Assert.Equal(ScheduledEvents.Received.Scheduled, joiner.Events.Receive(Reader(body)));
        joiner.RunTo(99);

        Assert.Empty(joiner.Errors);
        for (int f = L + 1; f <= 99; f++) Assert.Equal(host.Trace[f], joiner.Trace[f]);
        Assert.Equal("mode 2 bonus True delay 3 done [f25 turn 3, f33 P2 Valere, f63 turn 1]", joiner.Trace[99]);
    }

    [Fact]
    public void EncodeDecodeRoundTrips()
    {
        var host = new Pc();
        host.Mode = 1;
        host.Bonus = true;
        host.Delay = 7;
        host.Events.OnAreaEntry(0);
        var logged = new (int, IScheduledEvent)[]
        {
            (5, new TeamTimingEvent(2)), (6, new TeamBonusEvent(false)), (7, new InputDelayEvent(15)),
            (8, new TurnCommandEvent(200)), (9, new AssignCharacterEvent(2, "Serai")), (9, new AssignCharacterEvent(1, "")),
        };
        foreach (var (f, e) in logged) host.Events.Decide(f, e);

        var replay = new Pc().Events.Decode(Reader(Encoded(host.Events)));

        Assert.Equal(new TeamTimingEvent(1), replay.Entry<TeamTimingEvent>());
        Assert.Equal(new TeamBonusEvent(true), replay.Entry<TeamBonusEvent>());
        Assert.Equal(new InputDelayEvent(7), replay.Entry<InputDelayEvent>());
        Assert.Equal(3, replay.AtEntry.Count);
        Assert.Equal(logged.Select(l => new ScheduledEvents.Logged(l.Item1, l.Item2)), replay.Events);
    }

    [Fact]
    public void LiveMessageRoundTripsAndUnknownKindsAreRejected()
    {
        byte[] body = null;
        var host = new Pc(() => new[] { new ScheduledEvents.Recipient(1, false, false) }, (_, b) => body = b);
        host.Events.Decide(40, new AssignCharacterEvent(2, "Zale"));
        var guest = new Pc();
        Assert.Equal(ScheduledEvents.Received.Scheduled, guest.Events.Receive(Reader(body)));
        guest.RunTo(40);
        Assert.Equal(new[] { "f40 P3 Zale" }, guest.Done);

        body[4] = 99; // the kind byte, after the frame
        Assert.Throws<InvalidDataException>(() => guest.Events.Receive(Reader(body)));
    }

    [Fact]
    public void AreaEntryKeepsOnlyLaterEventsAndTakesTheValuesThen()
    {
        var host = new Pc();
        host.Events.Decide(5, new TeamTimingEvent(1));
        host.Events.Decide(10, new TurnCommandEvent(1));
        host.Events.Decide(25, new TeamBonusEvent(true));
        host.RunTo(10);
        host.Events.OnAreaEntry(10);

        Assert.Equal(new[] { new ScheduledEvents.Logged(25, new TeamBonusEvent(true)) }, host.Events.Log);
        var replay = new Pc().Events.Decode(Reader(Encoded(host.Events)));
        Assert.Equal(new TeamTimingEvent(1), replay.Entry<TeamTimingEvent>());
        Assert.Equal(new TeamBonusEvent(false), replay.Entry<TeamBonusEvent>()); // its change comes after the entry

        host.Events.Clear();
        Assert.Empty(host.Events.Log);
        Assert.Empty(new Pc().Events.Decode(Reader(Encoded(host.Events))).AtEntry);
    }

    [Fact]
    public void EveryPeerRunningFramesReceivesIncludingAJoinerReplaying()
    {
        var peers = new[]
        {
            new ScheduledEvents.Recipient(1, Pending: false, CatchUpRunning: false), // playing
            new ScheduledEvents.Recipient(2, Pending: true, CatchUpRunning: false),  // waiting, or getting the save
            new ScheduledEvents.Recipient(3, Pending: true, CatchUpRunning: true),   // replaying the area
        };
        var got = new List<ulong>();
        var host = new Pc(() => peers, (id, _) => got.Add(id));
        host.Events.Decide(50, new TeamTimingEvent(2));
        Assert.Equal(new ulong[] { 1, 3 }, got);
        // The host itself applies it too.
        host.RunTo(50);
        Assert.Equal(2, host.Mode);
    }

    [Fact]
    public void AnEventForAFrameAlreadyAppliedIsLate()
    {
        byte[] body = null;
        var host = new Pc(() => new[] { new ScheduledEvents.Recipient(1, false, false) }, (_, b) => body = b);
        var guest = new Pc();
        guest.RunTo(49);

        host.Events.Decide(49, new TurnCommandEvent(1));
        Assert.Equal(ScheduledEvents.Received.Late, guest.Events.Receive(Reader(body)));
        Assert.Single(guest.Errors);

        host.Events.Decide(50, new TurnCommandEvent(2));
        Assert.Equal(ScheduledEvents.Received.Scheduled, guest.Events.Receive(Reader(body)));
        guest.RunTo(50);
        Assert.Equal(new[] { "f50 turn 2" }, guest.Done);

        guest.Scheduler.Running = false;
        Assert.Equal(ScheduledEvents.Received.NotRunning, guest.Events.Receive(Reader(body)));
    }

    [Fact]
    public void ADropInGetsTheValueOnItsFrameAndTheLaterEvents()
    {
        var sent = new List<(ulong, byte[])>();
        var host = new Pc(send: (id, b) => sent.Add((id, b)));
        host.RunTo(30);
        host.Events.Decide(33, new TeamTimingEvent(1));
        host.Events.Decide(35, new TeamTimingEvent(2));
        host.Events.Decide(36, new TurnCommandEvent(1));
        host.Events.Decide(40, new InputDelayEvent(5));

        Assert.Equal(new TeamTimingEvent(0), host.Events.ValueAt(new TeamTimingEvent(host.Mode), 30, 32));
        Assert.Equal(new TeamTimingEvent(2), host.Events.ValueAt(new TeamTimingEvent(host.Mode), 30, 35));
        Assert.Equal(new InputDelayEvent(5), host.Events.ValueAt(new InputDelayEvent(2), 30, 40));

        Assert.Equal(2, host.Events.SendAfter(9, 35));
        var joiner = new Pc();
        joiner.Scheduler.NextFrame = 35;
        foreach (var (_, b) in sent) Assert.Equal(ScheduledEvents.Received.Scheduled, joiner.Events.Receive(Reader(b)));
        joiner.RunTo(40);
        Assert.Equal(new[] { "f36 turn 1" }, joiner.Done);
        Assert.Equal(5, joiner.Delay);
    }
}
