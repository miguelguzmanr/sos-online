using System;
using System.Collections.Generic;
using System.Linq;

namespace SosOnline.UI;

/// <summary>
/// The model of an options screen: tabs of rows, each row a setting or an action. Knows nothing about how it is drawn
/// (<see cref="ModOptionsScreen"/>) or which settings exist (<see cref="ModOptions"/>). Everything is read through
/// delegates every time it is drawn, so a row always shows the setting's current value.
/// </summary>
internal sealed class OptionsTab
{
    public string Name;
    public Func<bool> Visible;
    /// <summary>The help shown for a row that has none of its own.</summary>
    public Func<string> Hint;
    /// <summary>A line above the rows about the whole tab (whose settings these are), or null.</summary>
    public Func<string> Note;
    public List<OptionRow> Rows = new();

    public bool IsVisible => Visible?.Invoke() ?? true;
    public List<OptionRow> VisibleRows() => Rows.Where(r => r.IsVisible).ToList();
}

internal enum OptionKind { Choice, Slider, Button }

internal sealed class OptionRow
{
    public OptionKind Kind;
    public string Label;
    /// <summary>The label to show instead of <see cref="Label"/> (a button's progress: "Checking for Updates…").</summary>
    public Func<string> Text;
    /// <summary>A choice's value as shown in its box.</summary>
    public Func<string> Value;
    /// <summary>A slider's level, 0 to <see cref="Max"/>.</summary>
    public Func<int> Level;
    public int Max = 10;
    /// <summary>One step left (-1) or right (+1).</summary>
    public Action<int> Change;
    /// <summary>A button's action.</summary>
    public Action Press;
    public Func<string> Help;
    /// <summary>Not null: the row can't change now (greyed), and this says why (shown in the help box, above the
    /// help; an empty one says nothing, as for the game's own greyed rows).</summary>
    public Func<string> Locked;
    public Func<bool> Visible;

    public bool IsVisible => Visible?.Invoke() ?? true;
    public string ShownLabel => Text?.Invoke() ?? Label;
    public string LockedNote => Locked?.Invoke();

    public static OptionRow Choice(string label, Func<string> value, Action<int> change, Func<string> help = null,
        Func<string> locked = null, Func<bool> visible = null) =>
        new() { Kind = OptionKind.Choice, Label = label, Value = value, Change = change, Help = help, Locked = locked, Visible = visible };

    /// <summary>An On/Off choice.</summary>
    public static OptionRow Toggle(string label, Func<bool> get, Action<bool> set, Func<string> help = null,
        Func<string> locked = null, Func<bool> visible = null) =>
        Choice(label, () => SettingLabels.OnOff(get()), _ => set(!get()), help, locked, visible);

    public static OptionRow Slider(string label, Func<int> level, Action<int> change, int max = 10, Func<string> help = null,
        Func<bool> visible = null) =>
        new() { Kind = OptionKind.Slider, Label = label, Level = level, Change = change, Max = max, Help = help, Visible = visible };

    public static OptionRow Button(string label, Action press, Func<string> help = null, Func<bool> visible = null,
        Func<string> text = null, Func<string> locked = null) =>
        new() { Kind = OptionKind.Button, Label = label, Press = press, Help = help, Visible = visible, Text = text, Locked = locked };
}
