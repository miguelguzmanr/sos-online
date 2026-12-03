using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SosOnline.Net;

/// <summary>
/// One host decision that every PC carries out on the same frame: a small typed record with one write and one read.
/// Its kind byte is its key in <see cref="ScheduledEvents"/>' table.
/// </summary>
internal interface IScheduledEvent
{
    byte Kind { get; }
    void Write(BinaryWriter w);
}

/// <summary>The host changed Team Timing (the mode's byte; battles use it from the next one on).</summary>
internal readonly record struct TeamTimingEvent(byte Mode) : IScheduledEvent
{
    public const byte Id = 1;
    public byte Kind => Id;
    public void Write(BinaryWriter w) => w.Write(Mode);
    public static TeamTimingEvent Read(BinaryReader r) => new(r.ReadByte());
    public override string ToString() => $"mode {Mode}";
}

/// <summary>The host changed Team Bonus.</summary>
internal readonly record struct TeamBonusEvent(bool On) : IScheduledEvent
{
    public const byte Id = 2;
    public byte Kind => Id;
    public void Write(BinaryWriter w) => w.Write(On);
    public static TeamBonusEvent Read(BinaryReader r) => new(r.ReadBoolean());
    public override string ToString() => On ? "On" : "Off";
}

/// <summary>The host changed the input delay (frames); every PC switches at the start of the frame.</summary>
internal readonly record struct InputDelayEvent(int Delay) : IScheduledEvent
{
    public const byte Id = 3;
    public byte Kind => Id;
    public void Write(BinaryWriter w) => w.Write((byte)Delay);
    public static InputDelayEvent Read(BinaryReader r) => new(r.ReadByte());
    public override string ToString() => $"{Delay} frames";
}

/// <summary>The host took over or passed the current battle turn.</summary>
internal readonly record struct TurnCommandEvent(byte Command) : IScheduledEvent
{
    public const byte Id = 4;
    public byte Kind => Id;
    public void Write(BinaryWriter w) => w.Write(Command);
    public static TurnCommandEvent Read(BinaryReader r) => new(r.ReadByte());
    public override string ToString() => $"command {Command}";
}

/// <summary>The host gave a player back the character they played before.</summary>
internal readonly record struct AssignCharacterEvent(int Slot, string Character) : IScheduledEvent
{
    public const byte Id = 5;
    public byte Kind => Id;
    public void Write(BinaryWriter w) { w.Write((byte)Slot); w.Write(Character ?? ""); }
    public static AssignCharacterEvent Read(BinaryReader r) => new(r.ReadByte(), r.ReadString());
    public override string ToString() => $"P{Slot + 1} plays {Character}";
}

/// <summary>Which players have Solo Timing on: bit N for slot N (battles use it from the next one on).</summary>
internal readonly record struct SoloTimingEvent(byte Mask) : IScheduledEvent
{
    public const byte Id = 6;
    public byte Kind => Id;
    public void Write(BinaryWriter w) => w.Write(Mask);
    public static SoloTimingEvent Read(BinaryReader r) => new(r.ReadByte());
    public override string ToString() => $"mask {Mask}";
}

/// <summary>
/// The host's timed decisions (scheduled events): every PC applies each on the frame the host picked, and the area log
/// keeps the ones since the area entry, with the values at the entry, so a joiner replaying the area applies them on
/// the same frames.
///
/// The host calls <see cref="Decide"/>: the event is logged, sent to every peer running frames (playing, or replaying
/// a catch-up) and scheduled here. A guest passes the message to <see cref="Receive"/>. The catch-up message carries
/// <see cref="Encode"/>; the joiner reads it with <see cref="Decode"/>.
///
/// It knows nothing of the game: Session supplies, per kind, what applying it does (<see cref="Handle{T}"/>), the
/// scheduler, the peers and how to send. The test project compiles this file on its own.
/// </summary>
internal sealed class ScheduledEvents
{
    /// <summary>Runs actions on frames (the lockstep engine).</summary>
    public interface IScheduler
    {
        bool Running { get; }
        /// <summary>The next frame to be applied: an event for an earlier one comes too late.</summary>
        int NextFrame { get; }
        void Schedule(int frame, Action action);
    }

    /// <summary>A peer as the host sees it: still joining (<paramref name="Pending"/>), and if so whether its catch-up replay runs.</summary>
    public readonly record struct Recipient(ulong Id, bool Pending, bool CatchUpRunning)
    {
        /// <summary>Runs frames of the session, live or in a replay that will reach them: gets every new event.</summary>
        public bool Receives => !Pending || CatchUpRunning;
    }

    public readonly record struct Logged(int Frame, IScheduledEvent Event);

    public enum Received { Scheduled, NotRunning, Late }

    private sealed record KindInfo(string Name, bool HasEntryValue, Func<BinaryReader, IScheduledEvent> Read);

    /// <summary>Every kind, once. A kind with an entry value is a setting: the catch-up carries its value at the area entry.</summary>
    private static readonly Dictionary<byte, KindInfo> Kinds = new()
    {
        [TeamTimingEvent.Id] = new("Team Timing change", true, r => TeamTimingEvent.Read(r)),
        [TeamBonusEvent.Id] = new("Team Bonus change", true, r => TeamBonusEvent.Read(r)),
        [InputDelayEvent.Id] = new("input delay change", true, r => InputDelayEvent.Read(r)),
        [TurnCommandEvent.Id] = new("turn command", false, r => TurnCommandEvent.Read(r)),
        [AssignCharacterEvent.Id] = new("character change", false, r => AssignCharacterEvent.Read(r)),
        [SoloTimingEvent.Id] = new("Solo Timing change", true, r => SoloTimingEvent.Read(r)),
    };

    private sealed class Handler
    {
        public Action<int, IScheduledEvent> Apply;
        public bool SchedulesItself;
        public Func<IScheduledEvent> Current;
        public Action<IScheduledEvent> AtEntry;
    }

    private readonly Dictionary<byte, Handler> _handlers = new();
    private readonly IScheduler _scheduler;
    private readonly Func<IEnumerable<Recipient>> _recipients;
    private readonly Action<ulong, byte[]> _send;
    private readonly Action<string> _info;
    private readonly Action<string> _error;
    private readonly List<Logged> _log = new();
    private readonly Dictionary<byte, IScheduledEvent> _atEntry = new();

    /// <param name="send">Sends a message body (frame, kind, event) to a peer; the caller adds the message type.</param>
    public ScheduledEvents(IScheduler scheduler, Func<IEnumerable<Recipient>> recipients, Action<ulong, byte[]> send,
        Action<string> info, Action<string> error)
    {
        _scheduler = scheduler;
        _recipients = recipients;
        _send = send;
        _info = info ?? (_ => { });
        _error = error ?? (_ => { });
    }

    /// <summary>
    /// What a kind does. <paramref name="apply"/> runs on the event's frame, or at once when
    /// <paramref name="schedulesItself"/> (the input delay, which the engine must know before the frame comes).
    /// A setting also gives its value now (<paramref name="current"/>, read at the area entry) and how a joiner takes
    /// the entry value (<paramref name="atEntry"/>).
    /// </summary>
    public void Handle<T>(Action<int, T> apply, bool schedulesItself = false, Func<T> current = null, Action<T> atEntry = null)
        where T : struct, IScheduledEvent
    {
        byte kind = default(T).Kind;
        _handlers[kind] = new Handler
        {
            Apply = (f, e) => apply(f, (T)e),
            SchedulesItself = schedulesItself,
            Current = current == null ? null : () => current(),
            AtEntry = atEntry == null ? null : e => atEntry((T)e),
        };
    }

    public static string NameOf(byte kind) => Kinds.TryGetValue(kind, out var k) ? k.Name : $"kind {kind}";

    /// <summary>The host's decisions since the area entry (and later ones already decided), in decision order.</summary>
    public IReadOnlyList<Logged> Log => _log;
    public int Count => _log.Count;

    /// <summary>Host: decided now, for <paramref name="frame"/>: log it, send it to every peer running frames, schedule it here.</summary>
    public void Decide(int frame, IScheduledEvent e)
    {
        _log.Add(new Logged(frame, e));
        _info($"[events] f{frame} {NameOf(e.Kind)} logged: {e}");
        byte[] body = EncodeOne(frame, e);
        foreach (var peer in _recipients())
            if (peer.Receives) _send(peer.Id, body);
        Schedule(frame, e);
    }

    /// <summary>Guest: an event from the host. One for a frame this PC has already applied can't be carried out: <see cref="Received.Late"/>.</summary>
    public Received Receive(BinaryReader r)
    {
        int frame = r.ReadInt32();
        var e = ReadEvent(r);
        if (!_scheduler.Running) return Received.NotRunning;
        if (frame < _scheduler.NextFrame)
        {
            _error($"[events] {NameOf(e.Kind)} ({e}) for f{frame} arrived after it, at f{_scheduler.NextFrame}");
            return Received.Late;
        }
        Schedule(frame, e);
        return Received.Scheduled;
    }

    /// <summary>
    /// Host: a level load was released on <paramref name="frame"/>: the settings' values now are those at the entry,
    /// and only events after it stay (one decided earlier for a later frame still applies).
    /// </summary>
    public void OnAreaEntry(int frame)
    {
        _atEntry.Clear();
        foreach (var (kind, h) in _handlers)
            if (h.Current != null && Kinds[kind].HasEntryValue) _atEntry[kind] = h.Current();
        _log.RemoveAll(e => e.Frame <= frame);
    }

    /// <summary>A new lockstep run: its frames count from its own start.</summary>
    public void Clear()
    {
        _log.Clear();
        _atEntry.Clear();
    }

    /// <summary>
    /// The value of setting <typeparamref name="T"/> on <paramref name="frame"/>: <paramref name="current"/> (applied up to
    /// <paramref name="applied"/>), then the logged changes after it up to that frame.
    /// </summary>
    public T ValueAt<T>(T current, int applied, int frame) where T : struct, IScheduledEvent
    {
        T v = current;
        foreach (var e in _log)
            if (e.Event is T t && e.Frame > applied && e.Frame <= frame) v = t;
        return v;
    }

    /// <summary>Host: sends one peer every logged event for a frame after <paramref name="after"/> (a player joining on it).</summary>
    public int SendAfter(ulong id, int after)
    {
        int n = 0;
        foreach (var e in _log.Where(e => e.Frame > after))
        {
            _send(id, EncodeOne(e.Frame, e.Event));
            n++;
        }
        return n;
    }

    /// <summary>The catch-up's part: the entry values, then every logged event with its frame.</summary>
    public void Encode(BinaryWriter w)
    {
        w.Write((byte)_atEntry.Count);
        foreach (var e in _atEntry.Values.OrderBy(e => e.Kind)) { w.Write(e.Kind); e.Write(w); }
        w.Write(_log.Count);
        foreach (var e in _log) { w.Write(e.Frame); w.Write(e.Event.Kind); e.Event.Write(w); }
    }

    /// <summary>Joiner: reads what <see cref="Encode"/> wrote.</summary>
    public Replay Decode(BinaryReader r)
    {
        var entry = new Dictionary<byte, IScheduledEvent>();
        for (int n = r.ReadByte(); n > 0; n--)
        {
            var e = ReadEvent(r);
            entry[e.Kind] = e;
        }
        var events = new List<Logged>();
        for (int n = r.ReadInt32(); n > 0; n--)
        {
            int frame = r.ReadInt32();
            events.Add(new Logged(frame, ReadEvent(r)));
        }
        return new Replay(this, entry, events);
    }

    /// <summary>A catch-up's events, read by the joiner.</summary>
    public sealed class Replay
    {
        private readonly ScheduledEvents _owner;
        public IReadOnlyDictionary<byte, IScheduledEvent> AtEntry { get; }
        public IReadOnlyList<Logged> Events { get; }

        internal Replay(ScheduledEvents owner, Dictionary<byte, IScheduledEvent> atEntry, List<Logged> events)
        {
            _owner = owner;
            AtEntry = atEntry;
            Events = events;
        }

        /// <summary>The value of setting <typeparamref name="T"/> at the area entry, else <paramref name="fallback"/>.</summary>
        public T Entry<T>(T fallback = default) where T : struct, IScheduledEvent
            => AtEntry.TryGetValue(fallback.Kind, out var e) ? (T)e : fallback;

        /// <summary>Before the replay starts: every setting takes its value at the area entry.</summary>
        public void ApplyEntry()
        {
            foreach (var e in AtEntry.Values)
                if (_owner._handlers.TryGetValue(e.Kind, out var h)) h.AtEntry?.Invoke(e);
        }

        /// <summary>Once lockstep runs from the area entry: every logged event on its frame.</summary>
        public void Schedule()
        {
            foreach (var e in Events)
            {
                _owner._info($"[catchup] replaying {NameOf(e.Event.Kind)}: {e.Event} at f{e.Frame}");
                _owner.Schedule(e.Frame, e.Event);
            }
        }
    }

    private void Schedule(int frame, IScheduledEvent e)
    {
        if (!_handlers.TryGetValue(e.Kind, out var h))
        {
            _error($"[events] no handler for {NameOf(e.Kind)}");
            return;
        }
        if (h.SchedulesItself) h.Apply(frame, e);
        else _scheduler.Schedule(frame, () => h.Apply(frame, e));
    }

    private static byte[] EncodeOne(int frame, IScheduledEvent e)
    {
        using var ms = new MemoryStream(16);
        using var w = new BinaryWriter(ms);
        w.Write(frame);
        w.Write(e.Kind);
        e.Write(w);
        w.Flush();
        return ms.ToArray();
    }

    private static IScheduledEvent ReadEvent(BinaryReader r)
    {
        byte kind = r.ReadByte();
        if (!Kinds.TryGetValue(kind, out var k)) throw new InvalidDataException($"unknown scheduled event kind {kind}");
        return k.Read(r);
    }
}
