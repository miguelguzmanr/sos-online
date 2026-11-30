using System;
using System.Collections.Generic;
using System.Linq;
using Rewired;
using SosOnline.Lockstep;
using SosOnline.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SosOnline.UI;

/// <summary>
/// The mod's Options screen: any list of <see cref="OptionsTab"/>s (<see cref="ModOptions"/>) drawn in the look of the
/// game's own Options screen (its panels, tab bar, rows, value pills, level pins and hand cursor, measured with
/// <c>--sosonline-titleoptions=tree</c>), with one navigation for every place it opens from.
///
/// It is this PC's own screen, on the mod's canvas: the game's view stack and the shared simulation never see it.
/// On the title screen it reads Rewired itself (<see cref="PollLocal"/>); during co-op the pause screen hands it this
/// PC's captured input (<see cref="Handle(InputSnapshot)"/>), which then goes to the game as neutral input.
/// </summary>
internal static class ModOptionsScreen
{
    public static bool IsOpen { get; private set; }

    private static List<OptionsTab> _tabs;
    private static int _tab, _row;
    private static Action _onClosed;
    private static bool _inGame;

    // ------------------------------------------------------------------ open, close

    /// <param name="inGame">Opened from the pause screen: Audio and Video show.</param>
    /// <param name="onClosed">The screen closed (Back, or <see cref="Close"/>).</param>
    public static void Open(bool inGame, Action onClosed)
    {
        if (IsOpen) return;
        _tabs = ModOptions.Tabs(inGame);
        _inGame = inGame;
        _tab = 0;
        _row = 0;
        _onClosed = onClosed;
        IsOpen = true;
        _ignoreUntil = Time.frameCount + 1;
        // The press that opened it is not also a press here: everything counts as held until it is let go.
        _held = new Held { Up = true, Down = true, Left = true, Right = true, Confirm = true, Back = true, Prev = true, Next = true };
        LocalOptions.ResetDisplay();
        _shown = null;
        Plugin.Log.LogInfo($"[options] opened ({(inGame ? "pause screen" : "title screen")}): {string.Join(" | ", VisibleTabs().Select(t => t.Name))}");
    }

    /// <summary>Closes the screen: settings that change a file are saved, and the opener gets its page back.</summary>
    public static void Close(string why = "back")
    {
        if (!IsOpen) return;
        IsOpen = false;
        LocalOptions.SaveIfChanged();
        Plugin.Log.LogInfo($"[options] closed: {why}");
        var closed = _onClosed;
        _onClosed = null;
        try { closed?.Invoke(); } catch (Exception e) { Plugin.Log.LogError($"[options] {e}"); }
    }

    // ------------------------------------------------------------------ navigation

    private struct Nav
    {
        public bool Up, Down, Left, Right, Confirm, Back, Prev, Next;
        public bool Any => Up || Down || Left || Right || Confirm || Back || Prev || Next;
    }

    private static int _ignoreUntil;
    private static int _start = -2, _confirm, _back, _vertical, _horizontal, _prev, _next;

    /// <summary>What is held this frame, from any of this PC's controllers.</summary>
    private struct Held { public bool Up, Down, Left, Right, Confirm, Back, Prev, Next; }

    private static Held _held;
    private static int _lastPoll = -1;
    private static double _repeatAt;
    private static float _repeatDelay = -1, _repeatRate;

    /// <summary>During co-op: this PC's captured input for the frame (from the pause screen).</summary>
    public static void Handle(InputSnapshot raw)
    {
        if (!IsOpen || raw == null || !ActionTable.Ready) return;
        if (_start == -2)
        {
            _start = ActionTable.IndexOf("UI_Start");
            _confirm = ActionTable.IndexOf("UI_Confirm");
            _back = ActionTable.IndexOf("UI_Back");
            _vertical = ActionTable.IndexOf("UIMoveVertical");
            _horizontal = ActionTable.IndexOf("UIMoveHorizontal");
            _prev = ActionTable.IndexOf("UI_PrevPage");
            _next = ActionTable.IndexOf("UI_NextPage");
        }
        bool Bit(int a, ActionBits bit) => a >= 0 && (raw.Bits[a] & bit) != 0;
        Step(new Held
        {
            Up = Bit(_vertical, ActionBits.Button), Down = Bit(_vertical, ActionBits.NegButton),
            Right = Bit(_horizontal, ActionBits.Button), Left = Bit(_horizontal, ActionBits.NegButton),
            Confirm = Bit(_confirm, ActionBits.Button), Back = Bit(_back, ActionBits.Button) || Bit(_start, ActionBits.Button),
            Prev = Bit(_prev, ActionBits.Button), Next = Bit(_next, ActionBits.Button),
        });
    }

    /// <summary>On the title screen (no co-op runs): every player's input, read from Rewired.</summary>
    public static void PollLocal()
    {
        if (!IsOpen) return;
        var h = new Held();
        try
        {
            if (!ReInput.isReady) return;
            InputOverride.Bypass = true;
            int vertical = ReInput.mapping.GetActionId("UIMoveVertical"), horizontal = ReInput.mapping.GetActionId("UIMoveHorizontal");
            foreach (var p in ReInput.players.Players.ToList())
            {
                if (p == null) continue;
                h.Up |= p.GetButton(vertical);
                h.Down |= p.GetNegativeButton(vertical);
                h.Right |= p.GetButton(horizontal);
                h.Left |= p.GetNegativeButton(horizontal);
                h.Confirm |= p.GetButton("UI_Confirm");
                h.Back |= p.GetButton("UI_Back") || p.GetButton("UI_Start");
                h.Prev |= p.GetButton("UI_PrevPage");
                h.Next |= p.GetButton("UI_NextPage");
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[options] input: {e.Message}"); }
        finally { InputOverride.Bypass = false; }
        Step(h);
    }

    /// <summary>
    /// One frame of input: a button acts when pressed; a direction moves when pressed and, held, again after the
    /// game's repeat delay at its repeat rate. Read once per frame from what is held, so a key that several Rewired
    /// players share (the keyboard) or a frame read twice never moves the cursor twice.
    /// </summary>
    private static void Step(Held h)
    {
        if (Time.frameCount == _lastPoll) return;
        _lastPoll = Time.frameCount;
        if (_testKeys != null) h = TestHeld(_testKeys);
        int row = _row, tab = _tab;
        var was = _held;
        _held = h;
        double now = Time.realtimeSinceStartupAsDouble;
        RepeatTimes();
        var nav = new Nav
        {
            Confirm = h.Confirm && !was.Confirm, Back = h.Back && !was.Back,
            Prev = h.Prev && !was.Prev, Next = h.Next && !was.Next,
        };
        bool pressed = (h.Up && !was.Up) || (h.Down && !was.Down) || (h.Left && !was.Left) || (h.Right && !was.Right);
        bool held = h.Up || h.Down || h.Left || h.Right;
        bool move = pressed;
        if (pressed) _repeatAt = now + _repeatDelay;
        else if (held && now >= _repeatAt) { move = true; _repeatAt = Math.Max(_repeatAt + _repeatRate, now); }
        if (move)
        {
            // The newest direction wins; one held alone repeats.
            nav.Up = h.Up && (!was.Up || !pressed);
            nav.Down = h.Down && (!was.Down || !pressed) && !nav.Up;
            nav.Left = h.Left && (!was.Left || !pressed) && !nav.Up && !nav.Down;
            nav.Right = h.Right && (!was.Right || !pressed) && !nav.Up && !nav.Down && !nav.Left;
        }
        Handle(nav);
        if (_testKeys != null && (row != _row || tab != _tab)) Plugin.Log.LogInfo($"[test] options f{Time.frameCount} keys '{_testKeys}': tab {_tab} row {_row}");
    }

    /// <summary>Test harness (--sosonline-optionsnav): what is held instead of this PC's controllers ("D" down,
    /// "U" up, "L", "R", "C" confirm, "B" back, "P" prev, "N" next); null gives the controllers back.</summary>
    internal static string _testKeys;

    private static Held TestHeld(string k) => new()
    {
        Up = k.Contains('U'), Down = k.Contains('D'), Left = k.Contains('L'), Right = k.Contains('R'),
        Confirm = k.Contains('C'), Back = k.Contains('B'), Prev = k.Contains('P'), Next = k.Contains('N'),
    };

    /// <summary>
    /// The repeat of the game's own menus for a held direction: its UI input module's (the first move at once, the
    /// next after its repeat delay, then its actions per second), read once. Rewired's own repeat for the UI
    /// directions has no delay (30 a second): a short tap moved the cursor twice.
    /// </summary>
    private static void RepeatTimes()
    {
        if (_repeatDelay >= 0) return;
        _repeatDelay = 0.5f;
        _repeatRate = 0.1f;
        try
        {
            var module = UnityEngine.EventSystems.EventSystem.current?.currentInputModule?.TryCast<UnityEngine.EventSystems.CustomUIInputModule>();
            if (module != null && module.inputActionsPerSecond > 0)
            {
                _repeatDelay = module.repeatDelay;
                _repeatRate = 1f / module.inputActionsPerSecond;
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[options] repeat: {e.Message}"); }
        Plugin.Log.LogInfo($"[options] repeat: first after {_repeatDelay:F2} s, then every {_repeatRate:F2} s");
    }

    private static void Handle(Nav nav)
    {
        // A popup (the update check's answer) has the input; the screen hides meanwhile.
        if (!nav.Any || Time.frameCount <= _ignoreUntil || NativeMenus.PopupBusy) return;
        var tabs = VisibleTabs();
        if (tabs.Count == 0) { Close("no tabs"); return; }
        _tab = Mathf.Clamp(_tab, 0, tabs.Count - 1);
        var rows = tabs[_tab].VisibleRows();
        _row = rows.Count == 0 ? 0 : Mathf.Clamp(_row, 0, rows.Count - 1);

        if (nav.Back) { Sound(u => u.PlayCancelSFX()); Close(); return; }
        if (nav.Prev || nav.Next)
        {
            _tab = (_tab + (nav.Next ? 1 : tabs.Count - 1)) % tabs.Count;
            _row = 0;
            // The game's tab switch: its first row is selected (select) and the tab changes (confirm).
            Sound(u => u.PlaySelectSFX());
            Sound(u => u.PlayConfirmSFX());
            return;
        }
        if (rows.Count == 0) return;
        // As the game's lists: past the last row is the first, and before the first the last.
        if (nav.Up || nav.Down)
        {
            if (rows.Count > 1) { _row = (_row + (nav.Down ? 1 : rows.Count - 1)) % rows.Count; Sound(u => u.PlaySelectSFX()); }
            return;
        }

        var row = rows[_row];
        bool locked = row.LockedNote != null;
        int dir = nav.Right ? 1 : nav.Left ? -1 : 0;
        if (row.Kind == OptionKind.Button)
        {
            if (!nav.Confirm) return;
            if (locked) { Sound(u => u.PlayDisabledSFX()); return; }
            Plugin.Log.LogInfo($"[options] {row.Label}");
            Sound(u => u.PlayConfirmSFX());
            try { row.Press?.Invoke(); } catch (Exception e) { Plugin.Log.LogError($"[options] {row.Label}: {e}"); }
            return;
        }
        // A choice also moves on with Confirm, as on the title screen; a slider only with left and right.
        if (dir == 0 && nav.Confirm && row.Kind == OptionKind.Choice) dir = 1;
        if (dir == 0) return;
        if (locked || row.Change == null) { Sound(u => u.PlayDisabledSFX()); return; }
        string before = Shown(row);
        try { row.Change(dir); } catch (Exception e) { Plugin.Log.LogError($"[options] {row.Label}: {e}"); }
        string after = Shown(row);
        if (after != before)
        {
            Sound(u => u.PlaySelectSFX());
            Plugin.Log.LogInfo($"[options] {row.Label}: {before} -> {after}");
        }
    }

    private static string Shown(OptionRow row) =>
        row.Kind == OptionKind.Slider ? row.Level?.Invoke().ToString() : row.Value?.Invoke();

    private static List<OptionsTab> VisibleTabs() => _tabs?.Where(t => t.IsVisible).ToList() ?? new List<OptionsTab>();

    private static void Sound(Action<UIManager> play)
    {
        try { var ui = Manager<UIManager>.instance; if (ui != null) play(ui); }
        catch (Exception e) { Plugin.Log.LogWarning($"[options] sound: {e.Message}"); }
    }

    // ------------------------------------------------------------------ test harness

    internal static string DescribeForTest()
    {
        var tabs = VisibleTabs();
        if (!IsOpen || tabs.Count == 0) return "closed";
        var t = tabs[Mathf.Clamp(_tab, 0, tabs.Count - 1)];
        return $"{t.Name}: " + (t.Note?.Invoke() is { } note ? $"[{note}] " : "") + string.Join(" | ", t.VisibleRows().Select(r =>
            r.ShownLabel + (r.Kind == OptionKind.Button ? "" : $"={Shown(r)}") + (r.LockedNote is { } n ? $" ({(n.Length > 0 ? n : "greyed")})" : "")));
    }

    internal static bool ShowTabForTest(string name)
    {
        int i = VisibleTabs().FindIndex(t => t.Name == name);
        if (i < 0) return false;
        _tab = i;
        _row = 0;
        return true;
    }

    /// <summary>Test harness: the open tab and the row under the cursor.</summary>
    internal static string CursorForTest
    {
        get
        {
            var tabs = VisibleTabs();
            if (!IsOpen || tabs.Count == 0) return null;
            var t = tabs[Mathf.Clamp(_tab, 0, tabs.Count - 1)];
            var rows = t.VisibleRows();
            return $"{t.Name}/{(rows.Count == 0 ? "-" : rows[Mathf.Clamp(_row, 0, rows.Count - 1)].ShownLabel + (rows[Mathf.Clamp(_row, 0, rows.Count - 1)].Kind == OptionKind.Button ? "" : "=" + Shown(rows[Mathf.Clamp(_row, 0, rows.Count - 1)])))}";
        }
    }

    internal static List<string> TabNamesForTest() => VisibleTabs().Select(t => t.Name).ToList();

    /// <summary>Test harness: a Confirm on the row with this label on the open tab.</summary>
    internal static bool PressForTest(string label)
    {
        if (!SelectForTest(label)) return false;
        _ignoreUntil = 0;
        Handle(new Nav { Confirm = true });
        return true;
    }

    /// <summary>Test harness: left (-1) or right (+1) on the row with this label on the open tab.</summary>
    internal static bool ChangeForTest(string label, int dir)
    {
        if (!SelectForTest(label)) return false;
        _ignoreUntil = 0;
        Handle(new Nav { Left = dir < 0, Right = dir > 0 });
        return true;
    }

    internal static void BackForTest() { _ignoreUntil = 0; Handle(new Nav { Back = true }); }

    /// <summary>Test harness: the row with this label, on the open tab or else the first tab that has it.</summary>
    internal static bool SelectForTest(string label)
    {
        var tabs = VisibleTabs();
        if (tabs.Count == 0) return false;
        int open = Mathf.Clamp(_tab, 0, tabs.Count - 1);
        foreach (int t in new[] { open }.Concat(Enumerable.Range(0, tabs.Count)))
        {
            int i = tabs[t].VisibleRows().FindIndex(r => r.Label == label);
            if (i < 0) continue;
            _tab = t;
            _row = i;
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ drawing

    // The game's Options screen, in reference pixels from the top left of the 640x360 picture.
    private const float PanelX = 40, PanelW = 560, PanelY = 59, PanelH = 268;
    private const float TabsY = 13, TabsH = 40, TabsMid = 33, TabSpacing = 20, PromptSize = 15;
    private const float RowsX = 170, RowsW = 300, RowsY = 87, RowH = 28, ButtonH = 27;
    private const float HelpY = 262;

    private static readonly Color Overlay = new(0f, 0f, 0f, 0.431f);
    private static readonly Color Ornament = new(0.220f, 0.282f, 0.353f, 1f);
    private static readonly Color TabOn = new(0.125f, 0.749f, 1f, 1f), TabOff = new(0.651f, 0.698f, 0.753f, 1f);
    private static readonly Color ButtonBg = new(0.094f, 0.114f, 0.173f, 1f);
    private static readonly Color SelectedBg = new(0.344f, 0.786f, 0.972f, 1f);
    private static readonly Color DisabledBg = new(0.027f, 0.153f, 0.275f, 1f), DisabledOutline = new(0.043f, 0.275f, 0.420f, 1f);
    private static readonly Color Pill = new(0.035f, 0.071f, 0.118f, 1f);
    private static readonly Color RowSeparator = new(0.165f, 0.212f, 0.263f, 1f);
    private static readonly Color LabelOff = new(0.698f, 0.749f, 0.8f, 1f);
    private static readonly Color LockedOn = new(0.471f, 0.529f, 0.6f, 1f), LockedOff = new(0.392f, 0.435f, 0.486f, 1f);
    private static readonly Color PinOn = new(0.122f, 0.702f, 0.929f, 1f), PinOff = new(0.196f, 0.196f, 0.196f, 1f);

    private sealed class RowView
    {
        public RectTransform Root;
        public Image Selected, Disabled, Outline, DisabledLine;
        public TextMeshProUGUI Label, Value;
        public RectTransform Box, Slider, Separator;
        public Image Left, Right;
        public readonly List<Image> Pins = new();
    }

    private static Canvas _canvas;
    private static RectTransform _area, _tabBar, _content;
    private static readonly List<TextMeshProUGUI> _tabTexts = new();
    private static TextMeshProUGUI _prevPrompt, _nextPrompt, _help, _backPrompt, _tabNote;
    private static RectTransform _helpLine;
    private static Image _hand;
    private static readonly List<RowView> _rows = new();
    private static string _shown;
    private static float _nextPromptCheck;
    private static string _prevTag, _nextTag, _backTag;

    /// <summary>Every frame (Overlay): shows the screen while it is open, redrawn when anything on it changes.</summary>
    public static void Update()
    {
        bool show = IsOpen && GameUi.Ready && !NativeMenus.PopupBusy;
        if (show && _canvas == null) Build();
        if (_canvas != null && _canvas.gameObject.activeSelf != show) _canvas.gameObject.SetActive(show);
        if (!show) { _shown = null; return; }

        var tabs = VisibleTabs();
        if (tabs.Count == 0) return;
        _tab = Mathf.Clamp(_tab, 0, tabs.Count - 1);
        var rows = tabs[_tab].VisibleRows();
        _row = rows.Count == 0 ? 0 : Mathf.Clamp(_row, 0, rows.Count - 1);
        UpdatePrompts();

        string key = $"{_tab}|{_row}|{string.Join(",", tabs.Select(t => t.Name))}|{_prevTag}|{_nextTag}|{_backTag}|{tabs[_tab].Note?.Invoke()}|" +
                     string.Join("|", rows.Select(r => $"{r.ShownLabel}={Shown(r)}:{r.LockedNote}"));
        if (key != _shown)
        {
            _shown = key;
            try { Draw(tabs, rows); }
            catch (Exception e) { Plugin.Log.LogError($"[options] draw: {e}"); }
        }
        TestShot();
    }

    /// <summary>Test harness (--sosonline-optionsshots): the screenshot of a tab, once it is drawn.</summary>
    private static void TestShot()
    {
        var name = TestHarness._optionsShot;
        if (name == null || Time.frameCount <= _ignoreUntil) return;
        TestHarness._optionsShot = null;
        TestHarness.ShotForTest(name);
    }

    /// <summary>The button glyphs of the tab bar and Back, for this PC's controller (it may change while open).</summary>
    private static void UpdatePrompts()
    {
        if (Time.unscaledTime < _nextPromptCheck && _prevTag != null) return;
        _nextPromptCheck = Time.unscaledTime + 0.5f;
        try
        {
            var im = Manager<global::InputManager>.instance;
            var player = im?.FirstPlayer;
            _prevTag = im?.GetTextButtonImageTag(null, "UI_PrevPage", player) ?? "";
            _nextTag = im?.GetTextButtonImageTag(null, "UI_NextPage", player) ?? "";
            _backTag = im?.GetTextButtonImageTag(null, "UI_Back", player) ?? "";
        }
        catch { _prevTag ??= ""; _nextTag ??= ""; _backTag ??= ""; }
    }

    private static void Draw(List<OptionsTab> tabs, List<OptionRow> rows)
    {
        // Tab bar: [prev] Tab Tab Tab [next], centred, 20 apart.
        while (_tabTexts.Count < tabs.Count)
        {
            var t = GameUi.Text(_tabBar, "Tab" + _tabTexts.Count, false, TextAlignmentOptions.Center);
            t.enableWordWrapping = false;
            _tabTexts.Add(t);
        }
        _prevPrompt.text = _prevTag;
        _nextPrompt.text = _nextTag;
        var widths = new List<float> { PromptSize };
        for (int i = 0; i < _tabTexts.Count; i++)
        {
            bool on = i < tabs.Count;
            _tabTexts[i].gameObject.SetActive(on);
            if (!on) continue;
            _tabTexts[i].text = GameUi.Drawable(tabs[i].Name);
            _tabTexts[i].color = i == _tab ? TabOn : TabOff;
            widths.Add(Mathf.Ceil(_tabTexts[i].GetPreferredValues(_tabTexts[i].text).x));
        }
        widths.Add(PromptSize);
        float total = widths.Sum() + TabSpacing * (widths.Count - 1);
        float x = (PanelW - total) / 2;
        float mid = TabsMid - TabsY;
        GameUi.Place(_prevPrompt.rectTransform, x, mid - PromptSize / 2, PromptSize, PromptSize);
        x += PromptSize + TabSpacing;
        for (int i = 0; i < tabs.Count; i++)
        {
            GameUi.Place(_tabTexts[i].rectTransform, x, mid - 7, widths[i + 1], 14);
            x += widths[i + 1] + TabSpacing;
        }
        GameUi.Place(_nextPrompt.rectTransform, x, mid - PromptSize / 2, PromptSize, PromptSize);

        // The tab's note, above its rows.
        var tabNote = tabs[_tab].Note?.Invoke();
        _tabNote.text = string.IsNullOrEmpty(tabNote) ? "" : GameUi.Drawable(tabNote);

        // Rows.
        while (_rows.Count < rows.Count) _rows.Add(BuildRow(_rows.Count));
        for (int i = 0; i < _rows.Count; i++)
        {
            var v = _rows[i];
            bool on = i < rows.Count;
            v.Root.gameObject.SetActive(on);
            if (!on) continue;
            DrawRow(v, rows[i], i == _row, i < rows.Count - 1);
        }
        bool hand = rows.Count > 0;
        _hand.gameObject.SetActive(hand);
        _hand.transform.SetAsLastSibling(); // over rows built since
        if (hand)
        {
            float tx = RowsX + 8, ty = RowsY + _row * RowH + ButtonH / 2 + 1;
            GameUi.Place(_hand.rectTransform, tx - 22, ty - 5, 20, 17);
        }

        // Help: why the row can't change, then what it does (else the tab's hint).
        string help = null, note = null;
        if (rows.Count > 0)
        {
            note = rows[_row].LockedNote;
            help = rows[_row].Help?.Invoke();
        }
        help ??= tabs[_tab].Hint?.Invoke();
        string text = "";
        if (!string.IsNullOrEmpty(note)) text = $"<color=#{ColorUtility.ToHtmlStringRGB(GameUi.Highlight)}>{GameUi.Drawable(note)}</color>";
        if (!string.IsNullOrEmpty(help)) text += (text.Length > 0 ? "\n" : "") + GameUi.Drawable(help);
        _help.text = text;
        _helpLine.gameObject.SetActive(text.Length > 0);

        _backPrompt.text = $"{_backTag} Back";
    }

    private static void DrawRow(RowView v, OptionRow row, bool selected, bool separator)
    {
        bool locked = row.LockedNote != null;
        v.Selected.gameObject.SetActive(selected && !locked);
        // As the game's: a greyed row keeps the normal background (only its text greys); the dark fill and its
        // outline show only under the cursor.
        v.Disabled.gameObject.SetActive(locked && selected);
        v.DisabledLine.gameObject.SetActive(locked && selected);
        v.Label.text = GameUi.Drawable(row.ShownLabel);
        v.Label.color = locked ? (selected ? LockedOn : LockedOff) : selected ? GameUi.TextMain : LabelOff;
        v.Separator.gameObject.SetActive(separator);

        bool box = row.Kind != OptionKind.Button;
        v.Box.gameObject.SetActive(box);
        if (!box) return;
        bool arrows = selected && !locked;
        v.Left.gameObject.SetActive(arrows);
        v.Right.gameObject.SetActive(arrows);
        bool slider = row.Kind == OptionKind.Slider;
        v.Slider.gameObject.SetActive(slider);
        v.Value.gameObject.SetActive(!slider);
        if (slider)
        {
            int level = row.Level?.Invoke() ?? 0;
            int max = Math.Max(1, row.Max);
            for (int i = 0; i < v.Pins.Count; i++)
                v.Pins[i].color = (i + 1) * max <= level * v.Pins.Count ? PinOn : PinOff;
        }
        else
        {
            v.Value.text = GameUi.Drawable(row.Value?.Invoke() ?? "");
            v.Value.color = locked ? (selected ? LockedOn : LockedOff) : GameUi.TextMain;
        }
    }

    private static RowView BuildRow(int i)
    {
        var v = new RowView();
        v.Root = GameUi.Rect(_content, "Row" + i);
        GameUi.Place(v.Root, RowsX, RowsY + i * RowH, RowsW, RowH);

        var button = GameUi.Image(v.Root, "Button", "ui-white-square", Image.Type.Simple, ButtonBg).rectTransform;
        GameUi.Place(button, 0, 0, RowsW, ButtonH);
        v.Selected = GameUi.Image(button, "SelectedBackground", "type-e-background", Image.Type.Tiled, SelectedBg);
        GameUi.Stretch(v.Selected.rectTransform, -1);
        v.Outline = GameUi.Image(v.Selected.transform, "Outline", "panel-rounded-outline-1px", Image.Type.Sliced, GameUi.Highlight);
        GameUi.Stretch(v.Outline.rectTransform, 1);
        v.Disabled = GameUi.Image(button, "DisabledBackground", "ui-white-square", Image.Type.Simple, DisabledBg);
        GameUi.Stretch(v.Disabled.rectTransform);
        v.DisabledLine = GameUi.Image(v.Disabled.transform, "Outline", "panel-rounded-outline-1px", Image.Type.Sliced, DisabledOutline);
        // On the row's own edge, as the game's (and as the selected row's outline): drawn 1 pixel outside, it was a
        // pixel wider on each side and the separator below covered its bottom line.
        GameUi.Stretch(v.DisabledLine.rectTransform);

        v.Label = GameUi.Text(button, "Label", false, TextAlignmentOptions.Left);
        v.Label.enableWordWrapping = false;
        GameUi.Place(v.Label.rectTransform, 9 + 20, 6, RowsW - 9 - 20 - 124, 13);

        v.Box = GameUi.Image(button, "ValueContent", "button-qty-pill", Image.Type.Sliced, Pill).rectTransform;
        GameUi.Place(v.Box, RowsW - 122, 2, 120, 23);
        v.Value = GameUi.Text(v.Box, "ItemLabel", false, TextAlignmentOptions.Top);
        v.Value.enableWordWrapping = false;
        GameUi.Place(v.Value.rectTransform, 13, 3, 94, 16);
        v.Left = GameUi.Image(v.Box, "LeftArrow", "general-arrow-simple", Image.Type.Simple, GameUi.TextMain);
        GameUi.Place(v.Left.rectTransform, 11, 7, 6, 9);
        v.Left.rectTransform.localScale = new Vector3(-1, 1, 1); // drawn from x 5 to 11, pointing left
        v.Right = GameUi.Image(v.Box, "RightArrow", "general-arrow-simple", Image.Type.Simple, GameUi.TextMain);
        GameUi.Place(v.Right.rectTransform, 120 - 11, 7, 6, 9);

        v.Slider = GameUi.Image(v.Box, "LevelPins", "ui-white-square", Image.Type.Simple, Color.black).rectTransform;
        GameUi.Place(v.Slider, (120 - 72) / 2, 3, 72, 17);
        for (int p = 0; p < LocalOptions.Max; p++)
        {
            var pin = GameUi.Image(v.Slider, "Pin" + p, "ui-white-square", Image.Type.Simple, PinOff);
            GameUi.Place(pin.rectTransform, 2 + p * 7, 2, 5, 13);
            v.Pins.Add(pin);
        }

        v.Separator = GameUi.Image(v.Root, "Separator", "ui-white-square", Image.Type.Simple, RowSeparator).rectTransform;
        GameUi.Place(v.Separator, 0, ButtonH, RowsW, 1);
        return v;
    }

    /// <summary>The game's Options panel: tiled background inset 5, its ornament frame, shadow and rounded outline.</summary>
    private static RectTransform OptionsPanel(Transform parent, string name, float x, float y, float w, float h)
    {
        var root = GameUi.Place(GameUi.Rect(parent, name), x, y, w, h);
        var bg = GameUi.Image(root, "BackgroundVisual", "panel-background-t1", Image.Type.Tiled, GameUi.PanelBackground);
        GameUi.Stretch(bg.rectTransform, -5);
        GameUi.Stretch(GameUi.Image(bg.transform, "Ornaments", "panel-ornament-1-full-t1", Image.Type.Sliced, Ornament).rectTransform, -1);
        var shadow = GameUi.Image(bg.transform, "Shadow", "Shadow-rounded", Image.Type.Sliced, GameUi.PanelShadow).rectTransform;
        GameUi.Stretch(shadow);
        shadow.offsetMin = new Vector2(2, -4);
        shadow.offsetMax = new Vector2(4, -2);
        // Behind the background, as the game draws it.
        shadow.SetParent(root, true);
        shadow.SetAsFirstSibling();
        GameUi.Stretch(GameUi.Image(bg.transform, "Outline", "panel-border-rounded", Image.Type.Sliced, GameUi.PanelOutline).rectTransform, 5);
        return root;
    }

    private static void Build()
    {
        // Above the pause screen (29500) and the game's menus.
        _canvas = GameUi.CreateCanvas("SosOnline_Options", 29600);
        GameUi.Stretch(GameUi.Image(_canvas.transform, "Overlay", "ui-white-square", Image.Type.Simple, Overlay).rectTransform);
        _area = GameUi.Area(_canvas);
        _area.SetAsLastSibling();

        _tabBar = OptionsPanel(_area, "TabBar", PanelX, TabsY, PanelW, TabsH);
        _prevPrompt = GameUi.Text(_tabBar, "PrevPrompt", false, TextAlignmentOptions.Center);
        _nextPrompt = GameUi.Text(_tabBar, "NextPrompt", false, TextAlignmentOptions.Center);
        _prevPrompt.enableWordWrapping = _nextPrompt.enableWordWrapping = false;
        _tabTexts.Clear();

        OptionsPanel(_area, "Panel", PanelX, PanelY, PanelW, PanelH);
        _content = GameUi.Rect(_area, "Content");
        GameUi.Stretch(_content);
        _rows.Clear();

        _helpLine = GameUi.Image(_content, "HelpSeparator", "ui-white-square", Image.Type.Simple, RowSeparator).rectTransform;
        GameUi.Place(_helpLine, RowsX, HelpY, RowsW, 1);
        _help = GameUi.Text(_content, "Help", false, TextAlignmentOptions.Top);
        _help.color = GameUi.TextSecondary;
        _help.enableWordWrapping = true;
        // Under the rows, centred on them across the panel's whole width: each value's line wraps inside it.
        GameUi.Place(_help.rectTransform, PanelX + 16, HelpY + 7, PanelW - 32, PanelY + PanelH - 6 - (HelpY + 7));

        _tabNote = GameUi.Text(_content, "TabNote", false, TextAlignmentOptions.Left);
        _tabNote.enableWordWrapping = false;
        _tabNote.color = GameUi.Highlight;
        GameUi.Place(_tabNote.rectTransform, RowsX + 9, PanelY + 10, RowsW - 9, 13);

        _hand = GameUi.Image(_content, "HandCursor", "HandCursor", Image.Type.Simple, Color.white);
        _hand.transform.SetAsLastSibling();

        var _back = _backPrompt = GameUi.Text(_area, "Back", true, TextAlignmentOptions.Right);
        _back.enableWordWrapping = false;
        _back.fontStyle = FontStyles.UpperCase;
        _back.color = GameUi.TextMain;
        GameUi.Place(_back.rectTransform, 440, 334, 157, 13);
        _shown = null;
    }
}
