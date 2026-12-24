using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SosOnline.Lockstep;
using UnityEngine;

namespace SosOnline.Game;

/// <summary>
/// Puts a party member back when its position stops being a number. In the playtest of 2026-12-20 Valere's and Zale's
/// positions became NaN while the game's Menu held time: their sprites were invisible until the next area, and Unity
/// logged an error for each of their colliders on every frame (findings §35). The cause isn't known, so the first
/// break of each kind is logged with what the character was doing.
///
/// Runs on every lockstep frame before the state check, from synced state only: every PC repairs the same character
/// on the same frame with the same values.
/// </summary>
internal static class BrokenPositions
{
    /// <summary>The character's own parts down to its sprite. The sprite's stayed broken after the character's position had recovered.</summary>
    private static readonly string[] Parts = { "CharacterOffset", "CharacterOffset/Character", "CharacterOffset/Character/Sprite" };

    /// <summary>Frames between two copies of the parts' poses. Fixed frames, so every PC keeps the same copy.</summary>
    private const int CopyEvery = 30;
    private const int MaxLogged = 20;

    private struct Pose
    {
        public Vector3 Position, Scale;
        public Quaternion Rotation;
        public bool Known;
    }

    private sealed class Body
    {
        public Transform Root;
        public readonly List<Transform> Chain = new(); // the root, then its parts
        public Pose[] Good;
        public Vector3 GoodAt;
        public bool HasGoodAt;
        public int Repairs;
    }

    private static readonly Dictionary<IntPtr, Body> Bodies = new();
    private static int _logged;

    /// <summary>Repairs since lockstep started (session summary).</summary>
    public static int Repairs { get; private set; }

    public static void Reset()
    {
        Bodies.Clear();
        _logged = 0;
        Repairs = 0;
    }

    public static void OnFrame(int frame)
    {
        try
        {
            var party = GameBridge.Party?.LeaderAndFollowers;
            if (party == null || GameBridge.LoadingLevel) { Bodies.Clear(); return; }
            for (int i = 0; i < party.Count; i++)
                if (party[i] != null) Check(party[i], frame);
        }
        catch (Exception e)
        {
            if (_logged++ < MaxLogged) Plugin.Log.LogWarning($"[broken] f{frame} check failed: {e.Message}");
        }
    }

    private static void Check(PlayerPartyCharacter c, int frame)
    {
        if (!Bodies.TryGetValue(c.Pointer, out var body) || body.Root == null)
        {
            body = new Body { Root = c.transform };
            body.Chain.Add(body.Root);
            foreach (var path in Parts)
            {
                var part = body.Root.Find(path);
                if (part != null) body.Chain.Add(part);
            }
            body.Good = new Pose[body.Chain.Count];
            Bodies[c.Pointer] = body;
        }
        var last = body.Chain[^1];
        // The sprite's matrix takes in every part above it: position, rotation and scale.
        if (last != null && Finite(last.localToWorldMatrix) && Finite(body.Root.position))
        {
            body.GoodAt = body.Root.position;
            body.HasGoodAt = true;
            if (frame % CopyEvery == 0 || !body.Good[0].Known) Copy(body);
            return;
        }
        if (last == null) { Bodies.Remove(c.Pointer); return; } // its parts were replaced: read them again
        Repair(c, body, frame);
    }

    private static void Copy(Body body)
    {
        for (int i = 0; i < body.Chain.Count; i++)
        {
            var t = body.Chain[i];
            body.Good[i] = new Pose { Position = t.localPosition, Rotation = t.localRotation, Scale = t.localScale, Known = true };
        }
    }

    private static void Repair(PlayerPartyCharacter c, Body body, int frame)
    {
        body.Repairs++;
        Repairs++;
        // 1, 2, 4, 8…: a character that breaks again on every frame doesn't fill the log.
        bool log = _logged < MaxLogged && (body.Repairs & (body.Repairs - 1)) == 0;
        string before = log ? Describe(c, body) : null;
        var done = new List<string>();
        for (int i = 0; i < body.Chain.Count; i++)
        {
            var t = body.Chain[i];
            if (t == null) continue;
            var good = body.Good[i];
            if (!Finite(t.localPosition))
            {
                if (i == 0 && !body.HasGoodAt) continue; // never seen in a valid place: nowhere to put it
                if (i == 0) t.position = body.GoodAt;
                else t.localPosition = good.Known ? good.Position : Vector3.zero;
                done.Add(t.name + " position");
            }
            if (!Finite(t.localRotation)) { t.localRotation = good.Known ? good.Rotation : Quaternion.identity; done.Add(t.name + " rotation"); }
            if (!Finite(t.localScale)) { t.localScale = good.Known ? good.Scale : Vector3.one; done.Add(t.name + " scale"); }
        }
        // A velocity that isn't a number would break the position again on the next move.
        if (!Finite(c.velocity)) { c.velocity = Vector3.zero; done.Add("velocity"); }
        var pushed = c.externalVelocityHandler;
        if (pushed != null && !Finite(pushed.GetTotalExternalVelocity())) { pushed.Clear(); done.Add("external velocity"); }
        if (!log) return;
        _logged++;
        bool ok = Finite(body.Chain[^1].localToWorldMatrix);
        Plugin.Log.LogWarning($"[broken] f{frame} {body.Root.name} had no valid position; put back at {Text(body.GoodAt)} " +
                              $"(repair {body.Repairs}, {(ok ? "now valid" : "STILL NOT VALID")}): {(done.Count == 0 ? "nothing to put back" : string.Join(", ", done))}. {before}");
    }

    /// <summary>What the character was doing when it broke, to find the cause.</summary>
    private static string Describe(PlayerPartyCharacter c, Body body)
    {
        var sb = new StringBuilder();
        void Add(string name, Func<string> value)
        {
            string v;
            try { v = value(); } catch (Exception e) { v = "!" + e.GetType().Name; }
            sb.Append($" {name}={v}");
        }
        for (int i = 0; i < body.Chain.Count; i++)
        {
            var t = body.Chain[i];
            Add(t.name, () => $"{Text(t.localPosition)}/{t.localRotation.eulerAngles.y.ToString("F0", CultureInfo.InvariantCulture)}/{Text(t.localScale)}");
        }
        Add("velocity", () => Text(c.velocity));
        Add("pushed", () => c.externalVelocityHandler == null ? "none" : Text(c.externalVelocityHandler.GetTotalExternalVelocity()));
        Add("dt", () => $"{Time.deltaTime:R} smooth {Time.smoothDeltaTime:R} scale {Time.timeScale:R}");
        Add("paused", () => (Manager<PauseManager>.instance?.isPaused ?? false).ToString());
        for (int s = 0; s < InputOverride.SlotCount; s++)
        {
            int slot = s;
            if (GameBridge.IsPlaying(slot)) Add($"P{slot + 1}", () => $"[{InputOverride.Current[slot]?.Describe()}]");
        }
        Add("party", () => CoopProbe.States());
        return sb.ToString().TrimStart();
    }

    private static string Text(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"({v.x:F2},{v.y:F2},{v.z:F2})");

    private static bool Finite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    private static bool Finite(Quaternion q) => float.IsFinite(q.x) && float.IsFinite(q.y) && float.IsFinite(q.z) && float.IsFinite(q.w);
    private static bool Finite(Matrix4x4 m) =>
        float.IsFinite(m.m00 + m.m01 + m.m02 + m.m03) && float.IsFinite(m.m10 + m.m11 + m.m12 + m.m13) && float.IsFinite(m.m20 + m.m21 + m.m22 + m.m23);
}
