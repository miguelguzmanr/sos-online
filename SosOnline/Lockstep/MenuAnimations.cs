using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SosOnline.Lockstep;

/// <summary>
/// The game's menus open and close with an animation in unscaled time (time is stopped while they are open), and the
/// game waits for its end: the Menu's closing animation, then the game goes on. Unity runs those animators on each
/// PC's real frame times, which <see cref="GameClock"/>'s getters don't reach: with a slow frame on one PC the pause
/// ended two frames apart, and that PC was out of sync (findings §36).
///
/// During lockstep these animators stand still (speed 0) and are moved here instead, one step per lockstep frame. A
/// PC waiting for the network doesn't move them, and a catch-up replay moves them as the live game did. While a joiner's
/// replay holds its first frame for the area to load, the game runs without lockstep frames: Unity moves them then, or
/// the loading screen's fade would never end and the load with it.
/// </summary>
internal static class MenuAnimations
{
    private sealed class Screen
    {
        public View View;
        public Animator Animator;
        /// <summary>The speed the game gave the animator, while we hold it at 0.</summary>
        public float Speed;
        public bool Held;
        /// <summary>The animation playing after our last step.</summary>
        public int Playing;
    }

    private static readonly Dictionary<IntPtr, Screen> Screens = new();
    private static readonly List<(IntPtr key, Screen screen)> Walk = new();
    private static bool _failed, _stepped;

    public static void Install(Harmony harmony)
    {
        // Where every screen, new or used again, gets its animation's update mode.
        var setup = typeof(UIManager).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .FirstOrDefault(m => m.Name == nameof(UIManager.SetupScreen));
        if (setup == null || NativeCode.IsFolded(setup)) { Plugin.Log.LogWarning("[menuanim] UIManager.SetupScreen can't be patched: menus animate on each PC's own time"); return; }
        harmony.Patch(setup, postfix: new HarmonyMethod(typeof(MenuAnimations).GetMethod(nameof(Added), BindingFlags.Static | BindingFlags.NonPublic)));
    }

    private static void Added(View __0)
    {
        try
        {
            if (__0 == null || __0.animator == null) return;
            if (!Screens.TryGetValue(__0.Pointer, out var s) || s.Animator == null) Screens[__0.Pointer] = s = new Screen { View = __0, Animator = __0.animator };
            // Before Unity moves it for the first time, at the end of this frame.
            if (InputOverride.Active) Hold(s);
        }
        catch (Exception e) { Failed(e); }
    }

    /// <summary>Once per lockstep frame, before the game's own code.</summary>
    public static void OnFrame()
    {
        _stepped = true;
        if (_failed) return;
        try
        {
            // A copy: an animation's event can open another screen.
            Walk.Clear();
            foreach (var (key, s) in Screens) Walk.Add((key, s));
            foreach (var (key, s) in Walk)
            {
                if (s.View == null || s.Animator == null) { Screens.Remove(key); continue; }
                Hold(s);
                if (!s.Held || !s.Animator.isActiveAndEnabled) continue;
                s.Animator.speed = s.Speed;
                // One the game started during the last frame shows its first pose for a frame before it moves, as Unity
                // plays it (and as v1.29.0 does: its menus close on the same frame).
                bool started = s.Animator.GetCurrentAnimatorStateInfo(0).fullPathHash != s.Playing;
                s.Animator.Update(started ? 0 : GameClock.Step);
                if (s.Animator == null) continue; // an animation event closed it for good
                s.Playing = s.Animator.GetCurrentAnimatorStateInfo(0).fullPathHash;
                s.Speed = s.Animator.speed;
                s.Animator.speed = 0;
            }
        }
        catch (Exception e) { Failed(e); }
    }

    /// <summary>Once per Unity frame, after the lockstep engine: gives the menus back to Unity on a frame it held.</summary>
    public static void AfterEngine()
    {
        if (!_stepped) Release();
        _stepped = false;
    }

    /// <summary>Lockstep stopped: Unity moves the menus again.</summary>
    public static void Release()
    {
        foreach (var s in Screens.Values) Free(s);
    }

    /// <summary>Stops Unity from moving the animator in real time; one in game time is left to Unity, which steps it the same on every PC.</summary>
    private static void Hold(Screen s)
    {
        if (s.Animator.updateMode != AnimatorUpdateMode.UnscaledTime) { Free(s); return; }
        float speed = s.Animator.speed;
        if (!s.Held) { s.Speed = speed; s.Held = true; }
        else if (speed != 0) s.Speed = speed; // the game changed it since
        if (speed != 0) s.Animator.speed = 0;
    }

    private static void Free(Screen s)
    {
        if (!s.Held) return;
        s.Held = false;
        try { if (s.Animator != null) s.Animator.speed = s.Speed; } catch { }
    }

    private static void Failed(Exception e)
    {
        if (_failed) return;
        _failed = true;
        Plugin.Log.LogError($"[menuanim] stopped, menus animate on each PC's own time: {e}");
        Release();
    }
}
