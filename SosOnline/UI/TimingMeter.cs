using System;
using System.Collections.Generic;
using System.Linq;
using Rewired;
using SosOnline.Game;
using SosOnline.Lockstep;
using SosOnline.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SosOnline.UI;

/// <summary>
/// The timing meter (Mod Settings → Timing Meter, this PC only): after every timed hit and block, how early or late
/// each player pressed, against the moment of the hit as they saw it. A bar shows the window, the hit and one mark per
/// press in the player's colour. Every timed input is also logged (<c>[timingmeter]</c>), with the meter on or off.
///
/// Display only: it reads synced input and the grades <see cref="TimingCompensation"/> already made, and nothing
/// synced reads it. Online, press times are origins (the frame the player saw when pressing, applied frame − delay);
/// solo, the frame the game read the press in. Frames are counted in the session's applied frames online and in
/// <c>Time.frameCount</c> solo.
/// </summary>
internal static class TimingMeter
{
    /// <summary>Moonerang: each catch. Sunball: the release, against the moment the ball reached full size.</summary>
    public enum Kind { Hit, Block, Moonerang, Sunball }

    /// <summary>A player's grade in one timed input.</summary>
    public readonly struct Grade
    {
        public readonly int Number;
        public readonly bool Success, Counts;
        public Grade(int number, bool success, bool counts) { Number = number; Success = success; Counts = counts; }
    }

    private sealed class Event
    {
        public Kind Kind;
        public int Impact, Delay, CloseAt;
        /// <summary>The game's window in seconds: before the hit, and after it (hits only).</summary>
        public float BeforeSeconds, AfterSeconds;
        /// <summary>Hits and blocks have a known window; Moonerang and Sunball show only the moment.</summary>
        public bool HasWindow => Kind is Kind.Hit or Kind.Block;
        public int Before => HasWindow ? BeforeEdge(this) : 0;
        public int After => Kind == Kind.Hit ? AfterEdge(this) : 0;
        /// <summary>Sunball is timed by letting go, not by pressing.</summary>
        public SortedSet<int>[] Inputs => Kind == Kind.Sunball ? Releases : Presses;
        public bool Online, PoseSkipped;
        /// <summary>Sunball: the release (frame offset from the moment) the move itself reported, for that player.</summary>
        public int FixedNumber;
        public int FixedOffset;
        /// <summary>Sunball: nobody let go; the game threw the ball by itself.</summary>
        public bool HeldTooLong;
        public List<Grade> Grades = new();
        public string Shown;
    }

    private const int Range = 30;          // frames on either side of the hit where presses belong to it
    private const int LateFrames = 20;     // frames after the window that late presses still join the event
    private const float ShowSeconds = 3f, FadeSeconds = 0.2f;

    private static LockstepEngine Engine => Session.Instance.Engine;
    private static bool Online => Engine.Running;
    public static int Now => Online ? Engine.AppliedFrame : Time.frameCount;
    /// <summary>Frames between a press and the frame the game reads it (online; 0 solo).</summary>
    public static int Delay => Online ? Engine.Delay : 0;

    /// <summary>Whether that player let go of Interact on the frame the game is running now.</summary>
    public static bool ReleasedAt(int number, int frame)
    {
        if (_interact == -2) _interact = ActionTable.IndexOf("Interact");
        if (Online)
        {
            if (_interact < 0) return false;
            for (int slot = 0; slot < InputOverride.SlotCount; slot++)
            {
                if (GameBridge.PlayerNumber(slot) != number) continue;
                var snap = Engine.PeekApplied(frame, slot);
                return snap != null && (snap.Bits[_interact] & ActionBits.ButtonUp) != 0;
            }
            return false;
        }
        var p = GameBridge.GamePlayer(number - 1);
        return p != null && p.GetButtonUp("Interact");
    }

    /// <summary>Press frames by game player number (1-3).</summary>
    private static readonly SortedSet<int>[] Presses = { new(), new(), new() };
    /// <summary>Release frames by game player number (Sunball).</summary>
    private static readonly SortedSet<int>[] Releases = { new(), new(), new() };
    private static readonly int[] Scanned = { -1, -1, -1 };
    /// <summary>Milliseconds the game stood still on each recent frame (waiting for input).</summary>
    private static readonly Dictionary<int, float> Waits = new();
    /// <summary>Solo: Time.time of each recent frame (online the engine keeps them).</summary>
    private static readonly Dictionary<int, float> SoloTimes = new();
    private static float _lookahead;
    private static int _lastWaitFrame = -1;
    private static int _interact = -2;
    private static bool _wasOnline;
    private static readonly bool _trace = TestHarness.TryArg("trace", out _);

    private static readonly List<Event> Open = new();
    private static Event _shown;
    private static float _until, _alpha;
    private static Canvas _canvas;
    private static RectTransform _root;

    // ---------------------------------------------------------------- input

    /// <summary>A press the grading used that the meter may not see later (a block press consumed by look-ahead).</summary>
    public static void Press(int number, int frame)
    {
        if (number >= 1 && number <= 3) Presses[number - 1].Add(frame);
    }

    public static void Update()
    {
        try
        {
            if (_wasOnline != Online) Reset();
            _wasOnline = Online;
            if (GameBridge.InBattle) Feed();
            CloseFinished();
            Draw();
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[timingmeter] {e.Message}"); }
    }

    private static void Reset()
    {
        foreach (var p in Presses) p.Clear();
        foreach (var p in Releases) p.Clear();
        for (int i = 0; i < Scanned.Length; i++) Scanned[i] = -1;
        Waits.Clear();
        SoloTimes.Clear();
        Open.Clear();
        _lastWaitFrame = -1;
        _lookahead = Online ? Engine.LookaheadWaitMs : 0;
    }

    private static void Feed()
    {
        int now = Now;
        if (Online)
        {
            if (_interact == -2) _interact = ActionTable.IndexOf("Interact");
            if (_interact < 0) return;
            for (int slot = 0; slot < InputOverride.SlotCount; slot++)
            {
                int number = GameBridge.PlayerNumber(slot);
                int from = Math.Max(Scanned[slot] + 1, now - LockstepEngine.HistoryFrames + 2);
                for (int f = from; f <= now; f++)
                {
                    var snap = Engine.PeekApplied(f, slot);
                    if (snap == null) continue;
                    int origin = Engine.OriginOf(f);
                    if ((snap.Bits[_interact] & ActionBits.ButtonDown) != 0) Press(number, origin);
                    if ((snap.Bits[_interact] & ActionBits.ButtonUp) != 0) Releases[number - 1].Add(origin);
                    // --sosonline-trace: every press and release, to line them up with the game's calls.
                    if (_trace && (snap.Bits[_interact] & (ActionBits.ButtonDown | ActionBits.ButtonUp)) != 0)
                        Plugin.Log.LogInfo($"[timingmeter] f{f} P{number} {((snap.Bits[_interact] & ActionBits.ButtonDown) != 0 ? "press" : "release")} (origin f{origin})");
                }
                Scanned[slot] = now;
            }
            // What this frame waited: the lockstep stall plus any look-ahead wait since the last update.
            if (now != _lastWaitFrame)
            {
                float look = Engine.LookaheadWaitMs;
                Waits[now] = Engine.LastStallMs + Math.Max(0, look - _lookahead);
                _lookahead = look;
                _lastWaitFrame = now;
            }
        }
        else
        {
            SoloTimes[now] = Time.time;
            if (SoloTimes.Count > 400) foreach (var k in SoloTimes.Keys.Where(k => k < now - 240).ToList()) SoloTimes.Remove(k);
            for (int i = 0; i < 3; i++)
            {
                var p = GameBridge.GamePlayer(i);
                if (p != null && p.GetButtonDown("Interact")) Press(i + 1, now);
                if (p != null && p.GetButtonUp("Interact")) Releases[i].Add(now);
            }
        }
        foreach (var set in Presses) set.RemoveWhere(f => f < now - 240);
        foreach (var set in Releases) set.RemoveWhere(f => f < now - 240);
        if (Waits.Count > 400) foreach (var k in Waits.Keys.Where(k => k < now - 240).ToList()) Waits.Remove(k);
    }

    // ---------------------------------------------------------------- events

    /// <summary>The game's player number (1-3) of a Rewired player, or -1.</summary>
    public static int NumberOf(Player p)
    {
        if (p == null) return -1;
        if (Online)
        {
            int slot = GameBridge.SlotOf(p);
            return slot >= 0 ? GameBridge.PlayerNumber(slot) : -1;
        }
        for (int i = 0; i < 3; i++) if (GameBridge.GamePlayer(i)?.id == p.id) return i + 1;
        return -1;
    }

    /// <summary>Every player's grade in the game's result (after Team Timing and the mod's own grading).</summary>
    public static List<Grade> Grades(TeamQTEResult result, HashSet<int> allowed)
    {
        var list = new List<Grade>();
        var entries = result?.results;
        for (int i = 0; entries != null && i < entries.Count; i++)
        {
            var e = entries[i];
            if (e == null || e.owner == null) continue;
            int number = NumberOf(e.owner);
            if (number < 0 || list.Any(g => g.Number == number)) continue;
            int slot = Online ? GameBridge.SlotOf(e.owner) : number - 1;
            list.Add(new Grade(number, e.IsSuccess(), allowed == null || allowed.Contains(slot)));
        }
        return list;
    }

    /// <summary>
    /// A timed input was graded. <paramref name="before"/> and <paramref name="after"/> are the game's window in
    /// seconds (a hit's before and after the impact; a block's duration, after unused).
    /// </summary>
    public static void Report(Kind kind, int impact, float before, float after, List<Grade> grades, bool poseSkipped = false,
        int inputNumber = 0, int inputFrame = 0, bool heldTooLong = false)
    {
        try
        {
            var e = new Event
            {
                Kind = kind, Impact = impact, BeforeSeconds = before, AfterSeconds = after, Grades = grades ?? new List<Grade>(),
                Online = Online, Delay = Online ? Engine.Delay : 0, PoseSkipped = poseSkipped,
                FixedNumber = inputNumber, FixedOffset = inputFrame - impact, HeldTooLong = heldTooLong,
            };
            e.CloseAt = impact + Math.Max(e.After, 0) + LateFrames;
            Open.Add(e);
            _shown = e;
            _until = Time.realtimeSinceStartup + ShowSeconds;
        }
        catch (Exception ex) { Plugin.Log.LogWarning($"[timingmeter] report: {ex.Message}"); }
    }

    /// <summary>The press that stands for a player in an event (frame offset from the hit), or null.</summary>
    private static int? PressOf(Event e, int number, bool success)
    {
        if (e.FixedNumber == number) return e.FixedOffset;
        var offsets = e.Inputs[number - 1].GetViewBetween(e.Impact - Range, e.Impact + e.After + LateFrames)
            .Select(f => f - e.Impact).ToList();
        if (offsets.Count == 0) return null;
        if (!e.HasWindow)
        {
            // No known window: a counted press is the latest one at or before the moment (else the first after);
            // otherwise the one closest to it.
            if (success && offsets.Any(o => o <= 0)) return offsets.Where(o => o <= 0).Max();
            return offsets.OrderBy(Math.Abs).ThenBy(o => o).First();
        }
        bool Inside(int o) => o >= -e.Before && o <= e.After;
        if (success)
        {
            // The game's own pick: the latest press before the hit that is still in the window, else the first after.
            var before = offsets.Where(o => o <= 0 && Inside(o)).ToList();
            if (before.Count > 0) return before.Max();
            var after = offsets.Where(o => o > 0 && Inside(o)).ToList();
            if (after.Count > 0) return after.Min();
        }
        // Closest to the window (a miss, or a grade the meter can't place).
        return offsets.OrderBy(o => o < -e.Before ? -e.Before - o : o > e.After ? o - e.After : 0).ThenBy(Math.Abs).First();
    }

    private static float TimeOf(int frame) =>
        Online ? Engine.TimeAt(frame) : SoloTimes.TryGetValue(frame, out var t) ? t : float.NaN;

    /// <summary>
    /// The earliest press (frames before the hit) that still counts, by the rules TimingCompensation grades with, on
    /// the game's own frame times. A hit: the press's time at most the before-window from the impact's (measured -7).
    /// A block: still up at the end of the frame before the hit (measured -8).
    /// </summary>
    private static int BeforeEdge(Event e)
    {
        float reference = TimeOf(e.Kind == Kind.Hit ? e.Impact : e.Impact - 1);
        int estimate = (int)Math.Floor(e.BeforeSeconds * 60 + 1e-3) + (e.Kind == Kind.Hit ? 0 : 1);
        if (float.IsNaN(reference)) return estimate;
        for (int k = 1; k <= Range; k++)
        {
            float t = TimeOf(e.Impact - k);
            if (float.IsNaN(t)) return estimate;
            if (reference - t > e.BeforeSeconds) return k - 1;
        }
        return Range;
    }

    /// <summary>
    /// The latest press after an impact that still counts: the time of the frame before the press at most the
    /// after-window past the impact. The game slows down after an impact, so this uses the frames' real game times.
    /// </summary>
    private static int AfterEdge(Event e)
    {
        float impact = TimeOf(e.Impact);
        int estimate = (int)Math.Floor(e.AfterSeconds * 60 + 1e-3) + 1;
        if (float.IsNaN(impact)) return estimate;
        for (int k = 1; k <= Range; k++)
        {
            float t = TimeOf(e.Impact + k - 1);
            if (float.IsNaN(t)) return Math.Max(k - 1, estimate);
            if (t - impact > e.AfterSeconds) return k - 1;
        }
        return Range;
    }

    private static float WaitOf(Event e)
    {
        if (!e.Online) return 0;
        float sum = 0;
        for (int f = e.Impact - 2; f <= e.Impact + e.Delay + Math.Max(e.After, 0) + 2; f++)
            if (Waits.TryGetValue(f, out var w)) sum += w;
        return sum;
    }

    private static void CloseFinished()
    {
        int now = Now;
        for (int i = 0; i < Open.Count; i++)
        {
            var e = Open[i];
            if (now < e.CloseAt) continue;
            Open.RemoveAt(i--);
            Log(e);
        }
    }

    private static void Log(Event e)
    {
        var parts = new List<string>();
        for (int n = 1; n <= 3; n++)
        {
            var g = e.Grades.FirstOrDefault(x => x.Number == n);
            bool graded = g.Number == n;
            var press = PressOf(e, n, graded && g.Success);
            if (!graded && press == null) continue;
            string verdict = !graded ? "ungraded" : !g.Counts ? "nocount" : g.Success ? "success" : "miss";
            parts.Add($"P{n}={(press is int o ? o.ToString("+0;-0;0") : "none")}:{verdict}");
        }
        Plugin.Log.LogInfo($"[timingmeter] {e.Kind.ToString().ToLowerInvariant()} f{e.Impact} window=-{e.Before}..+{e.After} " +
            $"delay={e.Delay} wait={WaitOf(e):F0}ms poseskipped={(e.PoseSkipped ? 1 : 0)}{(e.HeldTooLong ? " heldtoolong=1" : "")} {string.Join(" ", parts)}");
    }

    // ---------------------------------------------------------------- drawing

    private const float Width = 160, Pad = 6, BarH = 9, RowH = 18, Icon = 15, LineH = 12;
    /// <summary>Where the meter sits: its right edge this far from the screen's, its middle this far above the centre.</summary>
    private const float Right = 7, AboveCentre = 60;

    public static string When(int frames)
    {
        int ms = (int)Math.Round(Math.Abs(frames) * 1000 / 60.0);
        return frames == 0 ? "On time" : frames < 0 ? $"{ms} ms early" : $"{ms} ms late";
    }

    private static List<(int number, string text, bool good)> Rows(Event e)
    {
        var rows = new List<(int, string, bool)>();
        for (int n = 1; n <= 3; n++)
        {
            var g = e.Grades.FirstOrDefault(x => x.Number == n);
            bool graded = g.Number == n;
            var press = PressOf(e, n, graded && g.Success);
            if (press is not int o) continue;
            if (e.HeldTooLong && e.FixedNumber == n) rows.Add((n, "Held too long", graded && g.Success));
            else if (graded && !g.Counts) rows.Add((n, $"Didn't count: {When(o)}", false));
            else if (graded && g.Success) rows.Add((n, When(o), true));
            else rows.Add((n, $"Missed: {When(o)}", false));
        }
        return rows;
    }

    private static List<string> Footer(Event e)
    {
        var lines = new List<string>();
        if (e.PoseSkipped) lines.Add("Blocked in time. No block pose shown.");
        float wait = WaitOf(e);
        if (wait > 30) lines.Add($"Waited {wait:F0} ms for the others");
        if (e.Online) lines.Add($"Input delay: {(int)Math.Round(e.Delay * 1000 / 60.0)} ms");
        return lines;
    }

    private static void Draw()
    {
        bool on = Settings.TimingMeter && _shown != null && Time.realtimeSinceStartup < _until;
        _alpha = Mathf.MoveTowards(_alpha, on ? 1 : 0, Time.unscaledDeltaTime / FadeSeconds);
        if (_alpha <= 0)
        {
            if (_root != null) { Object.Destroy(_root.gameObject); _root = null; }
            if (!on) _shown = null;
            return;
        }
        if (_shown == null || !GameUi.Ready) return;
        if (_canvas == null) _canvas = GameUi.CreateCanvas("SosOnline_TimingMeter", 29001);

        var e = _shown;
        var rows = Rows(e);
        var footer = Footer(e);
        string key = string.Join("|", rows.Select(r => $"{r.number}:{r.text}:{r.good}")) + "#" + string.Join("|", footer);
        if (_root == null || e.Shown != key)
        {
            e.Shown = key;
            Build(e, rows, footer);
        }
        _root.GetComponent<CanvasGroup>().alpha = _alpha;
    }

    private static void Build(Event e, List<(int number, string text, bool good)> rows, List<string> footer)
    {
        if (_root != null) Object.Destroy(_root.gameObject);
        _root = GameUi.NoticePanel(GameUi.Area(_canvas), "TimingMeter");
        _root.anchorMin = _root.anchorMax = new Vector2(1, 0.5f);
        _root.pivot = new Vector2(1, 0.5f);
        var group = _root.gameObject.AddComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;
        group.alpha = _alpha;

        float y = Pad;
        var title = GameUi.NoticeText(_root, "Title");
        title.text = e.Kind switch { Kind.Hit => "Timed Hit", Kind.Block => "Timed Block", Kind.Moonerang => "Moonerang", _ => "Sunball" };
        GameUi.Place(title.rectTransform, Pad, y, Width - 2 * Pad, LineH);
        y += LineH + 2;

        // The bar: frames from −Range to +Range, the window as a band, the hit as a line, one mark per press.
        float barW = Width - 2 * Pad;
        float X(int frame) => Mathf.Clamp((frame + Range) / (2f * Range), 0, 1) * barW;
        var track = GameUi.Image(_root, "Track", null, Image.Type.Simple, GameUi.SeparatorVolume);
        GameUi.Place(track.rectTransform, Pad, y + 2, barW, BarH - 4);
        if (e.HasWindow)
        {
            var band = GameUi.Image(_root, "Window", null, Image.Type.Simple, new Color(GameUi.Highlight.r, GameUi.Highlight.g, GameUi.Highlight.b, 0.45f));
            GameUi.Place(band.rectTransform, Pad + X(-e.Before), y + 1, Math.Max(1, X(e.After) - X(-e.Before) + barW / (2f * Range)), BarH - 2);
        }
        var hit = GameUi.Image(_root, "Hit", null, Image.Type.Simple, Color.white);
        GameUi.Place(hit.rectTransform, Pad + X(0), y - 1, 1, BarH + 2);
        for (int n = 1; n <= 3; n++)
            foreach (int f in e.Inputs[n - 1].GetViewBetween(e.Impact - Range, e.Impact + Range))
            {
                var mark = GameUi.Image(_root, $"P{n}", null, Image.Type.Simple, PlayerBar.PlayerColor(n));
                GameUi.Place(mark.rectTransform, Pad + X(f - e.Impact) - 1, y, 2, BarH);
            }
        y += BarH + 4;

        if (rows.Count == 0)
        {
            var none = GameUi.NoticeText(_root, "NoPress");
            none.text = "No press";
            none.color = GameUi.TextSecondary;
            GameUi.Place(none.rectTransform, Pad, y + 3, Width - 2 * Pad, LineH);
            y += RowH;
        }
        foreach (var (number, text, good) in rows)
        {
            var icon = GameUi.Image(_root, "PlayerIcon", null, Image.Type.Simple, Color.white);
            GameUi.Place(icon.rectTransform, Pad, y, Icon, Icon);
            var fallback = GameUi.Text(icon.transform, "Number", false, TextAlignmentOptions.Center);
            GameUi.Stretch(fallback.rectTransform);
            PlayerBar.PlayerIcon(icon, fallback, number);
            var label = GameUi.NoticeText(_root, "Row");
            label.text = GameUi.Drawable(text, true);
            label.color = good ? GameUi.TextMain : GameUi.TextSecondary;
            GameUi.Place(label.rectTransform, Pad + Icon + 5, y + 3, Width - 2 * Pad - Icon - 5, LineH);
            y += RowH;
        }
        foreach (var line in footer)
        {
            var t = GameUi.NoticeText(_root, "Footer");
            t.enableWordWrapping = true;
            t.text = GameUi.Drawable(line, true);
            t.color = GameUi.TextSecondary;
            float h = Math.Max(LineH, Mathf.Ceil(t.GetPreferredValues(t.text, Width - 2 * Pad, 0).y));
            GameUi.Place(t.rectTransform, Pad, y, Width - 2 * Pad, h);
            y += h;
        }
        _root.sizeDelta = new Vector2(Width, y + Pad - 2);
        _root.anchoredPosition = new Vector2(-Right, AboveCentre);
    }
}
