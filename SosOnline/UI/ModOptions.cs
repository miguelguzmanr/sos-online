using System.Collections.Generic;
using System.Linq;
using SosOnline.Lockstep;
using SosOnline.Net;

namespace SosOnline.UI;

/// <summary>
/// Every setting of the mod's Options screen (<see cref="ModOptionsScreen"/>), in one place: its tabs and their rows.
/// Adding a setting is one row here; its name, values and help live in <see cref="SettingLabels"/>, and its wording in
/// docs/messages.csv.
///
/// Co-op and Battles are the host's settings: the host changes them (during co-op too, except Battle Turns), a guest
/// sees the host's values read-only (<see cref="Session.HostView"/>). Preferences, Audio and Video change only this PC;
/// Audio and Video show only during play (opened from the pause screen), where the game's own Options can't open.
/// </summary>
internal static class ModOptions
{
    private static Session S => Session.Instance;

    /// <summary>A guest: the host's settings are shown, not changed.</summary>
    private static bool Guest => S.InSession && !S.IsHost;

    private static string HostName => string.IsNullOrEmpty(S.SlotName[0]) ? "the host" : S.SlotName[0];

    /// <summary>Read-only (greyed) for guests; the tab's note says whose settings these are.</summary>
    private static string HostOnly() => Guest ? "" : null;

    private static string HostTabNote() => Guest ? SettingLabels.SetBy(HostName) : null;

    private static Session.HostSettingsView View => S.HostView;

    public static List<OptionsTab> Tabs(bool inGame) => new()
    {
        new OptionsTab
        {
            Name = "Co-op",
            Note = HostTabNote,
            Rows =
            {
                OptionRow.Toggle(SettingLabels.OpenOnStart,
                    () => Guest ? View?.OpenOnStart ?? false : Settings.OpenOnStart, on => Settings.OpenOnStart = on,
                    () => SettingLabels.Help(SettingLabels.OpenOnStart), HostOnly),
                OptionRow.Choice(SettingLabels.Rejoin, () => SettingLabels.RejoinValue(Rejoin),
                    dir => Settings.Rejoin = SettingLabels.NextRejoin(Settings.Rejoin, dir),
                    () => SettingLabels.Help(SettingLabels.Rejoin), HostOnly),
                OptionRow.Choice(SettingLabels.InputDelay, () => SettingLabels.DelayValue(Guest ? View?.Delay ?? 0 : S.ConfiguredDelay),
                    dir => S.SetInputDelay(SettingLabels.NextDelay(S.ConfiguredDelay, dir)),
                    () => SettingLabels.Help(SettingLabels.InputDelay), HostOnly),
            },
        },
        new OptionsTab
        {
            Name = "Battles",
            Note = HostTabNote,
            Rows =
            {
                // Fixed when co-op starts: every PC plays the session with the rule it started with.
                OptionRow.Choice(SettingLabels.BattleTurns, () => SettingLabels.BattleTurnsValue(OwnTurns),
                    _ => Settings.OwnTurns = !Settings.OwnTurns,
                    () => SettingLabels.Help(SettingLabels.BattleTurns),
                    () => HostOnly() ?? (S.Engine.Running ? SettingLabels.Locked : null)),
                OptionRow.Choice(SettingLabels.TeamTiming, () => SettingLabels.TeamTimingValue(Timing),
                    dir => S.SetTeamTiming(SettingLabels.NextTeamTiming(Settings.TeamTiming, dir)),
                    () => SettingLabels.Help(SettingLabels.TeamTiming), HostOnly),
                OptionRow.Toggle(SettingLabels.TeamBonus, () => Guest ? View?.TeamBonus ?? false : Settings.TeamBonus,
                    on => S.SetTeamBonus(on), () => SettingLabels.Help(SettingLabels.TeamBonus), HostOnly),
            },
        },
        new OptionsTab
        {
            Name = "Preferences",
            Hint = () => SettingLabels.ThisPcOnly,
            Rows =
            {
                OptionRow.Choice(SettingLabels.StatusBar, () => Settings.StatusBar.ToString(),
                    dir => Settings.StatusBar = SettingLabels.NextStatusBar(Settings.StatusBar, dir),
                    () => SettingLabels.Help(SettingLabels.StatusBar)),
                OptionRow.Toggle(SettingLabels.TimingMeter, () => Settings.TimingMeter, on => Settings.TimingMeter = on,
                    () => SettingLabels.Help(SettingLabels.TimingMeter)),
                OptionRow.Toggle(SettingLabels.SoloTiming, () => Settings.SoloTiming, on => Settings.SoloTiming = on,
                    () => SettingLabels.Help(SettingLabels.SoloTiming)),
            },
        },
        new OptionsTab
        {
            Name = "Audio",
            Visible = () => inGame && LocalOptions.Available,
            Hint = () => SettingLabels.ThisPcOnly,
            Rows = LocalOptions.Audio.Select(f => Slider(f)).ToList(),
        },
        new OptionsTab
        {
            Name = "Video",
            Visible = () => inGame && LocalOptions.Available,
            Hint = () => SettingLabels.ThisPcOnly,
            // The game's own Video tab: brightness at once, the display settings with Apply Changes.
            Rows =
            {
                Slider(LocalOptions.Field.Brightness),
                Display(LocalOptions.DisplayMode, LocalOptions.ModeValue),
                Display(LocalOptions.WindowScale, LocalOptions.SizeValue, () => LocalOptions.Windowed),
                Display(LocalOptions.Resolution, LocalOptions.SizeValue, () => !LocalOptions.Windowed),
                OptionRow.Choice(LocalOptions.PixelPerfect, () => SettingLabels.OnOff(LocalOptions.PixelPerfectOn),
                    dir => LocalOptions.ChangeDisplay(LocalOptions.PixelPerfect, dir), null,
                    () => LocalOptions.PixelPerfectForced ? "" : null, () => LocalOptions.DisplayAvailable),
                Display(LocalOptions.Vsync, () => SettingLabels.OnOff(LocalOptions.VsyncOn)),
                OptionRow.Button(LocalOptions.ApplyChanges, LocalOptions.ApplyDisplay, null, () => LocalOptions.DisplayAvailable,
                    null, () => LocalOptions.DisplayChanged ? null : ""),
            },
        },
        new OptionsTab
        {
            Name = "Help",
            Rows =
            {
                OptionRow.Button(SettingLabels.CheckForUpdates, SosOnline.Update.AutoUpdate.CheckNow,
                    () => SettingLabels.Help(SettingLabels.CheckForUpdates),
                    // Not during co-op: its answer is a popup, which would open in the game's menus on this PC only.
                    () => SosOnline.Update.AutoUpdate.Downloaded == null && S.Phase != Phase.Running,
                    () => SosOnline.Update.AutoUpdate.CheckLabel),
                OptionRow.Button(SettingLabels.SendLogs, () => S.SendLogsToHost(), () => SettingLabels.Help(SettingLabels.SendLogs),
                    () => Guest),
                OptionRow.Button(SettingLabels.AskForLogs, () => S.AskForLogs(), () => SettingLabels.Help(SettingLabels.AskForLogs),
                    () => S.InSession && S.IsHost && S.Peers.Any()),
                OptionRow.Button(SettingLabels.OpenLogs, SessionLogs.OpenFolder, () => SettingLabels.Help(SettingLabels.OpenLogs)),
            },
        },
    };

    private static Settings.RejoinModes Rejoin => Guest ? View?.Rejoin ?? Settings.RejoinModes.Ask : Settings.Rejoin;
    private static bool OwnTurns => Guest ? View?.OwnTurns ?? false : S.Engine.Running ? BattleTurns.OwnTurns : Settings.OwnTurns;
    private static TeamTiming.Modes Timing => Guest ? View?.TeamTiming ?? TeamTiming.Modes.Original : Settings.TeamTiming;

    private static OptionRow Display(string label, System.Func<string> value, System.Func<bool> visible = null) =>
        OptionRow.Choice(label, value, dir => LocalOptions.ChangeDisplay(label, dir), null, null,
            () => LocalOptions.DisplayAvailable && (visible?.Invoke() ?? true));

    private static OptionRow Slider(LocalOptions.Field f) =>
        OptionRow.Slider(LocalOptions.Label(f), () => int.TryParse(LocalOptions.Value(f), out var v) ? v : 0,
            dir => LocalOptions.Change(f, dir), LocalOptions.Max);
}
