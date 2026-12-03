using System;
using System.Collections.Generic;
using System.Linq;

namespace SosOnline.Net;

/// <summary>
/// The host's side of a barrier: every PC reports the frame it got to a held step (a level load's end, a level-up's
/// start, a step of a level loaded during play), and once every PC in the session has, the host picks one frame, a
/// little ahead, on which every PC runs it. The three barriers differ only in what they send and run on that frame;
/// this module keeps the reports and decides when and on which frame. It uses no game types (unit tests:
/// <c>SosOnline.Tests/BarrierReportsTests.cs</c>).
/// </summary>
internal sealed class BarrierReports<TKey>
{
    /// <summary>
    /// Frames between the host's applied frame and a release. Guests run at most Delay + 1 frames ahead of the host's
    /// applied frame (they need its system input), and they receive the release before any input that would take them
    /// past it.
    /// </summary>
    public const int ReleaseMargin = 3;

    /// <summary>A step every PC in the session got to: who got there when, and the frame it runs on everywhere.</summary>
    public readonly struct Release
    {
        public readonly TKey Key;
        public readonly int Frame;
        public readonly IReadOnlyDictionary<int, int> FrameBySlot;

        public Release(TKey key, int frame, IReadOnlyDictionary<int, int> frameBySlot)
        {
            Key = key;
            Frame = frame;
            FrameBySlot = frameBySlot;
        }

        /// <summary>"P1 f120, P2 f123", for the log.</summary>
        public string Arrivals => string.Join(", ", FrameBySlot.OrderBy(kv => kv.Key).Select(kv => $"P{kv.Key + 1} f{kv.Value}"));
    }

    private readonly bool _inOrder;
    // Keys in the order they were first reported (or sorted, in order); slot → frame for each.
    private readonly List<TKey> _keys = new();
    private readonly Dictionary<TKey, Dictionary<int, int>> _reports = new();

    /// <param name="inOrder">
    /// Steps release in key order: a step waits for every earlier one (level loads and level-ups, numbered in the order
    /// they happen). Otherwise each step releases as soon as every PC got to it (steps of levels loaded during play,
    /// named by the frame of their request).
    /// </param>
    public BarrierReports(bool inOrder)
    {
        _inOrder = inOrder;
    }

    /// <summary>Steps reported by some PC and not released yet.</summary>
    public int Pending => _keys.Count;

    /// <summary>The PC in <paramref name="slot"/> got to step <paramref name="key"/> on <paramref name="frame"/>.</summary>
    public void Report(int slot, TKey key, int frame)
    {
        if (!_reports.TryGetValue(key, out var bySlot))
        {
            _reports[key] = bySlot = new Dictionary<int, int>();
            _keys.Add(key);
            if (_inOrder) _keys.Sort();
        }
        bySlot[slot] = frame;
    }

    /// <summary>
    /// The steps every PC in the session (<paramref name="inSession"/> for each of <paramref name="slotCount"/> slots)
    /// got to, each released on <paramref name="now"/> + <paramref name="delay"/> + <see cref="ReleaseMargin"/> and
    /// forgotten here. The caller sends and schedules them.
    /// </summary>
    public List<Release> TakeReleases(int now, int delay, int slotCount, Func<int, bool> inSession)
    {
        var released = new List<Release>();
        foreach (var key in _keys.ToList())
        {
            var bySlot = _reports[key];
            bool all = true;
            for (int s = 0; s < slotCount; s++)
                if (inSession(s) && !bySlot.ContainsKey(s)) { all = false; break; }
            if (!all)
            {
                if (_inOrder) break;
                continue;
            }
            _keys.Remove(key);
            _reports.Remove(key);
            released.Add(new Release(key, now + delay + ReleaseMargin, bySlot));
        }
        return released;
    }

    /// <summary>A new run, or lockstep stopped: forget every report.</summary>
    public void Clear()
    {
        _keys.Clear();
        _reports.Clear();
    }
}
