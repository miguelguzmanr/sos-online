using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SosOnline.Lockstep;
using SosOnline.Net;

namespace SosOnline.Game;

/// <summary>
/// The game's cutscene videos (<c>PlayVideoNode</c>) end on the video player's own end-of-clip event and fire their
/// timed events from the player's own clock (<c>CurrentVideoTime</c>), both running on each PC's real playback. Brisk's
/// entry video ended one frame apart on two PCs (findings §31), and everything after it (a camera cut, an NPC whose
/// logic wakes up when the camera shows it) followed a frame apart: out of sync 20 s later.
///
/// During lockstep the video's clock is the applied frames since it started (1/60 s each), and it ends on the first
/// frame that clock reaches the clip's length: the same frame on every PC, in a catch-up replay too. The player's own
/// end-of-clip handler is folded with other native code, so the end is held one step later, where the manager hears
/// of it (<c>SoSVideoPlayer_OnVideoEnd</c>): the game's end runs on the session's frame, and a PC whose playback is
/// behind stops its player there. A skip (synced input) still stops it.
/// </summary>
internal static class VideoSync
{
    private const float Step = 1f / 60f;

    private static VideoPlayerManager _manager;
    private static int _start = -1;     // applied frame the video started on (-1: none followed)
    private static int _frame = -1;     // last applied frame seen
    private static bool _ending;        // our own call of the end-of-clip handler
    private static bool _waitLogged;
    private static double _length;     // the clip's length, once the player knows it (it reads 0 again once stopped)
    private static bool _held;          // EndPrefix held this call back (Harmony runs postfixes anyway)
    private static bool _ended;         // ended on the session's frame: a late end from this PC's playback is dropped

    private static bool Following => _start >= 0 && InputOverride.Active;

    private static int Elapsed => Math.Max(0, _frame - _start);

    public static void Install(Harmony harmony)
    {
        Patch(harmony, typeof(VideoPlayerManager), nameof(VideoPlayerManager.PlayVideo), postfix: nameof(Started));
        Patch(harmony, typeof(VideoPlayerManager), nameof(VideoPlayerManager.StopVideo), postfix: nameof(Stopped));
        Patch(harmony, typeof(VideoPlayerManager), nameof(VideoPlayerManager.SoSVideoPlayer_OnVideoEnd), prefix: nameof(EndPrefix), postfix: nameof(EndPostfix));
        Patch(harmony, typeof(VideoPlayerManager), "get_CurrentVideoTime", prefix: nameof(TimePrefix));
        Patch(harmony, typeof(DefaultSoSVideoPlayer), "get_CurrentVideoTime", prefix: nameof(TimePrefix));
    }

    private static void Patch(Harmony harmony, Type type, string method, string prefix = null, string postfix = null)
    {
        var target = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).FirstOrDefault(m => m.Name == method);
        if (target == null) { Plugin.Log.LogWarning($"[video] {type.Name}.{method} not found"); return; }
        if (NativeCode.IsFolded(target)) { Plugin.Log.LogWarning($"[video] {type.Name}.{method} is folded with other methods; not patched"); return; }
        HarmonyMethod Hm(string name) => name == null ? null : new HarmonyMethod(typeof(VideoSync).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
        harmony.Patch(target, prefix: Hm(prefix), postfix: Hm(postfix));
    }

    private static void Started(VideoPlayerManager __instance)
    {
        if (!InputOverride.Active || !NativeCode.Is<VideoPlayerManager>(__instance)) return;
        _manager = __instance;
        _start = Session.Instance.Engine.AppliedFrame;
        _frame = _start;
        _waitLogged = false;
        _ended = false;
        _length = 0;
        Plugin.Log.LogInfo($"[video] f{_start} started; ends by the session's frames");
    }

    private static void Stopped(VideoPlayerManager __instance)
    {
        if (_start < 0 || !NativeCode.Is<VideoPlayerManager>(__instance)) return;
        Plugin.Log.LogInfo($"[video] f{_frame} ended after {Elapsed} frames");
        _start = -1;
        _manager = null;
    }

    private static bool EndPrefix(VideoPlayerManager __instance)
    {
        if (_ending || !NativeCode.Is<VideoPlayerManager>(__instance)) return true;
        if (Following)
        {
            Plugin.Log.LogInfo($"[video] f{_frame} this PC's playback reached the end at {Elapsed} frames; waiting for the session's frame");
            _held = true;
            return false;
        }
        if (_ended && InputOverride.Active)
        {
            _ended = false;
            Plugin.Log.LogInfo($"[video] f{_frame} this PC's playback ended after the session's frame; dropped");
            _held = true;
            return false;
        }
        return true;
    }

    private static void EndPostfix(VideoPlayerManager __instance)
    {
        if (_held) { _held = false; return; }
        Stopped(__instance);
    }

    private static bool TimePrefix(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance, ref double __result)
    {
        if (!Following) return true;
        if (!NativeCode.Is<VideoPlayerManager>(__instance) && !NativeCode.Is<DefaultSoSVideoPlayer>(__instance)) return true;
        __result = Elapsed * (double)Step;
        return false;
    }

    /// <summary>Every applied frame, before the game's own updates of that frame.</summary>
    public static void OnFrame(int frame)
    {
        if (_start < 0) return;
        if (!InputOverride.Active) { _start = -1; _manager = null; return; }
        _frame = frame;
        try
        {
            var player = _manager?.sosVideoPlayer?.TryCast<DefaultSoSVideoPlayer>();
            var video = player?.videoPlayer;
            if (_length <= 0 && video != null && video.length > 0)
            {
                _length = video.length;
                Plugin.Log.LogInfo($"[video] f{frame} clip length {_length:R} s ({video.frameCount} frames at {video.frameRate:R} fps), known after {Elapsed} frames");
            }
            double length = _length;
            if (length <= 0)
            {
                if (!_waitLogged && Elapsed > 60) { _waitLogged = true; Plugin.Log.LogWarning($"[video] f{frame} clip length still unknown after {Elapsed} frames"); }
                return;
            }
            if (Elapsed * (double)Step < length) return;
            Plugin.Log.LogInfo($"[video] f{frame} ends on every PC ({length:F3} s, {Elapsed} frames)");
            var manager = _manager;
            bool playing = video != null && video.isPlaying;
            _ending = true;
            try
            {
                if (playing && player != null) player.StopVideo();
                manager.SoSVideoPlayer_OnVideoEnd();
            }
            finally { _ending = false; }
            if (_start >= 0) Stopped(manager);
            _ended = playing;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[video] f{frame} end failed: {e.Message}");
            _start = -1;
            _manager = null;
        }
    }
}
