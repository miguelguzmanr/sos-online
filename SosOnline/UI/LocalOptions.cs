using System;
using System.Collections.Generic;
using Sabotage.Localization;
using SosOnline.Game;
using UnityEngine;

namespace SosOnline.UI;

/// <summary>
/// The per-PC settings the mod's Options screen changes during play (its Audio and Video tabs): the game's volumes and
/// its whole Video tab. They change only how this PC sounds and looks, never the simulation, so they stay out of the
/// synced game. Volumes and brightness apply at once with the game's own setters on its live options
/// (<c>SaveManager.SaveData.optionsSaveData</c>) and are written to this PC's own options file (never the session's
/// mirrored copy, see <see cref="SaveMirror"/>). Display mode, resolution, Pixel Perfect and VSync are staged and
/// applied by **Apply Changes** through the game's <see cref="ScreenResolutionManager"/>, as its own Video tab does.
///
/// Left out: language and "Timed Hit HUD feedback" (they may change what the shared game shows or does), and the
/// control mappings (the game's controls pages need its own Options screen).
/// </summary>
internal static class LocalOptions
{
    public enum Field { Master, Music, Sfx, Ambience, Ui, Dialog, Brightness }

    /// <summary>The volumes, in the order of the game's Audio tab.</summary>
    public static readonly Field[] Audio = { Field.Master, Field.Music, Field.Sfx, Field.Ambience, Field.Ui, Field.Dialog };

    /// <summary>The game's own labels, from its Options screen.</summary>
    public static string Label(Field f) => f switch
    {
        Field.Master => "Master Volume",
        Field.Music => "Music Volume",
        Field.Sfx => "SFX Volume",
        Field.Ambience => "Ambience Volume",
        Field.Ui => "UI Volume",
        Field.Dialog => "Dialog Bloops Volume",
        _ => "Brightness",
    };

    /// <summary>The game's sliders have this many steps above 0 (its UIIntSlider levels).</summary>
    public const int Max = 10;

    private static bool _dirty, _logged;

    private static OptionsSaveData Data
    {
        get { try { return GameBridge.Saves?.SaveData?.optionsSaveData; } catch { return null; } }
    }

    public static bool Available => Data != null;

    public static string Value(Field f)
    {
        var d = Data;
        if (d == null) return "";
        try
        {
            if (!_logged)
            {
                _logged = true;
                var a0 = d.audio;
                Plugin.Log.LogInfo($"[localpause] options: master {a0.masterVolume}, music {a0.musicVolume}, sfx {a0.sfxVolume}, ambience {a0.ambienceVolume}, ui {a0.uiVolume}, dialog {a0.dialogVolume}, brightness {d.video.brightness}, display {d.video.DisplayMode}");
            }
            var a = d.audio;
            return f switch
            {
                Field.Master => a.masterVolume.ToString(),
                Field.Music => a.musicVolume.ToString(),
                Field.Sfx => a.sfxVolume.ToString(),
                Field.Ambience => a.ambienceVolume.ToString(),
                Field.Ui => a.uiVolume.ToString(),
                Field.Dialog => a.dialogVolume.ToString(),
                Field.Brightness => d.video.brightness.ToString(),
                _ => "",
            };
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[localpause] options: {e.Message}"); return "?"; }
    }

    /// <summary>One step left (-1) or right (+1).</summary>
    public static void Change(Field f, int dir)
    {
        var d = Data;
        if (d == null || dir == 0) return;
        try
        {
            if (f == Field.Brightness)
            {
                var v = d.video;
                v.brightness = Mathf.Clamp(v.brightness + dir, 0, Max);
                d.video = v;
                d.ApplyVideo();
            }
            else
            {
                var a = d.audio;
                switch (f)
                {
                    case Field.Master: a.masterVolume = Mathf.Clamp(a.masterVolume + dir, 0, Max); break;
                    case Field.Music: a.musicVolume = Mathf.Clamp(a.musicVolume + dir, 0, Max); break;
                    case Field.Sfx: a.sfxVolume = Mathf.Clamp(a.sfxVolume + dir, 0, Max); break;
                    case Field.Ambience:
                        a.ambienceVolume = Mathf.Clamp(a.ambienceVolume + dir, 0, Max);
                        a.environmentalVolume = Mathf.Clamp(a.environmentalVolume + dir, 0, Max);
                        break;
                    case Field.Ui: a.uiVolume = Mathf.Clamp(a.uiVolume + dir, 0, Max); break;
                    case Field.Dialog: a.dialogVolume = Mathf.Clamp(a.dialogVolume + dir, 0, Max); break;
                }
                d.audio = a;
                d.ApplyAudio();
            }
            _dirty = true;
            Plugin.Log.LogInfo($"[localpause] option {f} = {Value(f)}");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[localpause] option {f}: {e.Message}"); }
    }

    // ------------------------------------------------------------------ the Video tab's display settings

    // The game's Video tab labels (its loc ids), with their English text when the game has no text for them.
    public const string DisplayMode = "Display Mode", WindowScale = "Window Scale", Resolution = "Screen Resolution",
        PixelPerfect = "Pixel Perfect", Vsync = "VSync", ApplyChanges = "Apply Changes";

    private static ScreenResolutionManager Screens
    {
        get { try { return Manager<ScreenResolutionManager>.instance; } catch { return null; } }
    }

    public static bool DisplayAvailable => Screens != null;

    private static ScreenResolutionManager.VideoSettings _temp;
    private static bool _tempSet;

    /// <summary>The settings the rows show: the applied ones until a row changes them (Apply Changes applies them).</summary>
    private static ScreenResolutionManager.VideoSettings Temp
    {
        get
        {
            if (!_tempSet && Screens is { } m) { _temp = m.videoSettings; _tempSet = true; }
            return _temp;
        }
    }

    /// <summary>The screen opened: the rows start from what is applied now, as the game's Video tab does.</summary>
    public static void ResetDisplay() => _tempSet = false;

    private static string GameText(string id, string english)
    {
        try
        {
            var t = Manager<LocalizationManager>.instance?.GetText("UI", id, null, null);
            if (!string.IsNullOrEmpty(t) && !t.Contains(id)) return t;
        }
        catch { }
        return english;
    }

    private static List<OptionsSaveData.DisplayMode> Modes()
    {
        var list = new List<OptionsSaveData.DisplayMode> { OptionsSaveData.DisplayMode.Windowed, OptionsSaveData.DisplayMode.FullScreen };
        try { if (Screens?.ExclusiveFullscreenIsAvailable == true) list.Add(OptionsSaveData.DisplayMode.ExclusiveFullscreen); } catch { }
        return list;
    }

    public static string ModeValue() => Temp.displayMode switch
    {
        OptionsSaveData.DisplayMode.FullScreen => GameText("OPTION_VIDEO_DISPLAY_FULLSCREEN", "Fullscreen"),
        OptionsSaveData.DisplayMode.ExclusiveFullscreen => GameText("OPTION_VIDEO_DISPLAY_EXCLUSIVE_FS", "Exclusive Fullscreen"),
        _ => GameText("OPTION_VIDEO_DISPLAY_WINDOWED", "Windowed"),
    };

    public static bool Windowed => Temp.displayMode == OptionsSaveData.DisplayMode.Windowed;

    /// <summary>The values of the size row for the staged mode: window scales, or the screen resolutions.</summary>
    private static List<string> Sizes()
    {
        var list = new List<string>();
        try
        {
            var m = Screens;
            var labels = m == null ? null : Temp.displayMode switch
            {
                OptionsSaveData.DisplayMode.FullScreen => m.GetFullscreenResolutionsLabels(),
                OptionsSaveData.DisplayMode.ExclusiveFullscreen => m.GetExclusiveResolutionsLabels(),
                _ => m.GetWindowedResolutionsLabels(),
            };
            if (labels != null) foreach (var l in labels) list.Add(l);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[options] resolutions: {e.Message}"); }
        return list;
    }

    private static int SizeIndex => Temp.displayMode switch
    {
        OptionsSaveData.DisplayMode.FullScreen => Temp.fullscreenIdx,
        OptionsSaveData.DisplayMode.ExclusiveFullscreen => Temp.exclusiveIdx,
        _ => Temp.windowedIdx,
    };

    public static string SizeValue()
    {
        var sizes = Sizes();
        int i = SizeIndex;
        return i >= 0 && i < sizes.Count ? sizes[i] : "";
    }

    public static bool PixelPerfectForced
    {
        get { try { var t = Temp; return Screens?.IsPixelPerfectForced(ref t) == true; } catch { return false; } }
    }

    public static bool PixelPerfectOn => PixelPerfectForced || Temp.pixelPerfect;
    public static bool VsyncOn => Temp.vsync;

    /// <summary>A row of the display settings: one step left (-1) or right (+1), the game's toggles stop at their ends.</summary>
    public static void ChangeDisplay(string row, int dir)
    {
        var t = Temp;
        switch (row)
        {
            case DisplayMode:
            {
                var modes = Modes();
                int i = Mathf.Clamp(modes.IndexOf(t.displayMode) + dir, 0, modes.Count - 1);
                t.displayMode = modes[i];
                break;
            }
            case WindowScale:
            case Resolution:
            {
                int n = Sizes().Count;
                if (n == 0) return;
                int i = Mathf.Clamp(SizeIndex + dir, 0, n - 1);
                if (t.displayMode == OptionsSaveData.DisplayMode.FullScreen) t.fullscreenIdx = i;
                else if (t.displayMode == OptionsSaveData.DisplayMode.ExclusiveFullscreen) t.exclusiveIdx = i;
                else t.windowedIdx = i;
                break;
            }
            case PixelPerfect: t.pixelPerfect = !t.pixelPerfect; break;
            case Vsync: t.vsync = !t.vsync; break;
        }
        _temp = t;
        _tempSet = true;
    }

    /// <summary>The staged display settings differ from the applied ones (Apply Changes can be chosen).</summary>
    public static bool DisplayChanged
    {
        get
        {
            var m = Screens;
            if (m == null || !_tempSet) return false;
            var a = m.videoSettings;
            var t = _temp;
            return a.displayMode != t.displayMode || a.windowedIdx != t.windowedIdx || a.fullscreenIdx != t.fullscreenIdx ||
                   a.exclusiveIdx != t.exclusiveIdx || a.pixelPerfect != t.pixelPerfect || a.vsync != t.vsync;
        }
    }

    /// <summary>Apply Changes: the game's own apply (its manager changes the screen and remembers it).</summary>
    public static void ApplyDisplay()
    {
        var m = Screens;
        if (m == null || !DisplayChanged) return;
        try
        {
            Plugin.Log.LogInfo($"[options] display: {m.videoSettings.ToString()} -> {_temp.ToString()}");
            m.EnqueueApplyVideoSettings(_temp);
            _dirty = true;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[options] display: {e.Message}"); }
    }

    /// <summary>Test harness: what the display rows and the game show now.</summary>
    internal static string DescribeDisplay()
    {
        try
        {
            var m = Screens;
            return $"applied={m?.videoSettings.ToString()} staged={_temp.ToString()} screen={Screen.width}x{Screen.height} {Screen.fullScreenMode}";
        }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>Writes this PC's options file if anything changed (leaving the page or closing the screen).</summary>
    public static void SaveIfChanged()
    {
        if (!_dirty) return;
        _dirty = false;
        try
        {
            GameBridge.Saves?.SaveOptions();
            Plugin.Log.LogInfo("[localpause] options saved");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[localpause] saving options: {e.Message}"); }
    }
}
