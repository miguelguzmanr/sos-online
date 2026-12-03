using SosOnline.Net;

namespace SosOnline.UI;

/// <summary>
/// The settings' names, values and help, shared by the title screen's Online pages and the pause screen, so both
/// say the same thing.
/// </summary>
internal static class SettingLabels
{
    public const string OpenOnStart = "Open on Start", Rejoin = "Rejoin", BattleTurns = "Battle Turns",
        TeamTiming = "Team Timing", TeamBonus = "Team Bonus", InputDelay = "Input Delay", StatusBar = "Status Bar",
        TimingMeter = "Timing Meter", SoloTiming = "Solo Timing";

    public static string OnOff(bool on) => on ? "On" : "Off";

    public static string RejoinValue(Settings.RejoinModes mode) => mode switch
    {
        Settings.RejoinModes.Auto => "Auto",
        Settings.RejoinModes.Off => "Off",
        Settings.RejoinModes.CatchUp => "Catch Up (Test)",
        _ => "Approval",
    };

    /// <summary>The host's choices, safest first. Catch Up (tests only) moves on to the first.</summary>
    public static Settings.RejoinModes NextRejoin(Settings.RejoinModes mode, int dir = 1)
    {
        var order = new[] { Settings.RejoinModes.Off, Settings.RejoinModes.Ask, Settings.RejoinModes.Auto };
        int i = System.Array.IndexOf(order, mode);
        return i < 0 ? order[0] : order[(i + dir + order.Length) % order.Length];
    }

    public static string BattleTurnsValue(bool ownTurns) => ownTurns ? "Custom" : "Original";

    public static string TeamTimingValue(Lockstep.TeamTiming.Modes mode) => mode switch
    {
        Lockstep.TeamTiming.Modes.HitsOnly => "Hits Only",
        Lockstep.TeamTiming.Modes.None => "None",
        _ => "Original",
    };

    public static Lockstep.TeamTiming.Modes NextTeamTiming(Lockstep.TeamTiming.Modes mode, int dir = 1) =>
        (Lockstep.TeamTiming.Modes)(((int)mode + dir + 3) % 3);

    /// <summary>Input delay in frames: 0 is Auto (from the ping).</summary>
    private static readonly int[] Delays = { 0, 2, 5, 8 };

    public static string DelayValue(int frames) => frames switch
    {
        0 => "Auto",
        2 => "Low",
        5 => "Medium",
        8 => "High",
        _ => $"{(int)System.Math.Round(frames * 1000 / 60.0)} ms",
    };

    public static int NextDelay(int frames, int dir = 1)
    {
        int i = System.Array.IndexOf(Delays, frames);
        return i < 0 ? Delays[0] : Delays[(i + dir + Delays.Length) % Delays.Length];
    }

    public static Settings.StatusBars NextStatusBar(Settings.StatusBars bar, int dir = 1) =>
        (Settings.StatusBars)(((int)bar + dir + 3) % 3);

    public const string CheckForUpdates = "Check for Updates", SendLogs = "Send Logs to Host", AskForLogs = "Ask for Logs",
        OpenLogs = "Open Logs Folder";

    /// <summary>The help for the setting under the cursor: what each of its values does, one value a line. Null: no help.</summary>
    public static string Help(string key) => key switch
    {
        OpenOnStart => "On: open your game to friends every time it starts.\nOff: open it yourself with Host or the pause menu.",
        Rejoin => "Off: safest. Friends join only at the title screen.\nApproval: safe. You let each friend in.\nAuto: experimental. Friends join without asking.",
        BattleTurns => "Original: a random player takes each turn.\nCustom: you take your own character's turns.",
        TeamTiming => "Original: everyone can time every hit and block.\nHits Only: you time your own blocks.\nNone: you time your own hits and blocks.",
        TeamBonus => "On: with Hits Only or None, one timed hit or block earns the full team bonus.\nOff: the game's own team bonus.",
        InputDelay => "Auto: follows the ping.\nLow: 35ms. Medium: 85ms. High: 135ms.",
        StatusBar => "On: the players at the top left during play.\nOff: hidden during play.\nAdvanced: also shows ping and sync details.",
        TimingMeter => "On: a meter shows how early or late each timed press was.\nIt's only visual: timing doesn't change.\nOff: no meter.",
        SoloTiming => "On: in battle, your character reacts only to your own presses.\nOff: it also reacts to other players' presses, as in the game.\nChanges apply from the next battle.",
        CheckForUpdates => "Look for a newer version of the mod",
        SendLogs => "Send your recent logs to the host,\nto help find a problem",
        AskForLogs => "Ask friends to send you their logs",
        OpenLogs => "Open the folder with this PC's logs",
        _ => null,
    };

    /// <summary>A guest's view of the host's settings (read-only).</summary>
    public static string SetBy(string host) => $"Set by {host}";

    /// <summary>The help for a row without its own on the tabs that change only this PC.</summary>
    public const string ThisPcOnly = "Only changes this PC";

    /// <summary>The pause screen's help for a setting that is fixed while co-op runs.</summary>
    public const string Locked = "Can't change while playing";
}
