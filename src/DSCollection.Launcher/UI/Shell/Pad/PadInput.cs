using Godot;

namespace DSCollection.Launcher.UI.Shell.Pad;

/// <summary>What the player last used: the prompts, the focus frame and the cursor follow it.</summary>
public enum InputDevice { Mouse, Keyboard, Pad }

/// <summary>Which face-button art the prompts draw.</summary>
public enum PadStyle { Xbox, PlayStation, Nintendo }

/// <summary>
/// The launcher's controller layer, controller first: the actions (A/B, X/Y, bumpers for sections, triggers for a
/// section's tabs, Menu), which device the player is using (the mouse cursor hides while the pad drives), held
/// d-pad/stick repeat, the right stick scrolling what has focus, and focus that is never lost: when the pad is used and
/// nothing on the page has focus, the page's first control gets it. Buttons built mouse-only (FocusMode None) are made
/// focusable as they enter the tree, except the top bar's (the bumpers drive it) and any with meta "pad_skip".
/// </summary>
public partial class PadInput : Node
{
    public static InputDevice Device { get; private set; } = InputDevice.Mouse;
    public static PadStyle Style { get; private set; } = PadStyle.Xbox;
    public static event Action? DeviceChanged;
    static PromptStyle _styleOverride;
    static int _lastPad = -1;

    /// <summary>The control the pad works in: the current page.</summary>
    public Func<Control?> Scope = () => null;
    /// <summary>True while nothing should react (title screen, travel curtain).</summary>
    public Func<bool> Blocked = () => false;
    /// <summary>False for focus left behind somewhere the player can no longer see (another page).</summary>
    public Func<Control, bool> FocusOk = _ => true;
    /// <summary>LT/RT (Z/C): step the current section's tabs.</summary>
    public event Action<int>? TabStep;
    /// <summary>The pad's Menu/Start button (F10).</summary>
    public event Action? MenuPressed;

    static readonly string[] Directions = ["ui_up", "ui_down", "ui_left", "ui_right"];
    const float RepeatDelay = 0.38f, RepeatEvery = 0.075f, StickScroll = 1500f;
    readonly Dictionary<string, float> _held = new();
    bool _scopeHasModel;
    Control? _modelScope;

    public static void RegisterActions()
    {
        void Add(string action, Key key, InputEvent pad)
        {
            if (!InputMap.HasAction(action)) InputMap.AddAction(action, 0.5f);
            InputMap.ActionAddEvent(action, new InputEventKey { Keycode = key });
            InputMap.ActionAddEvent(action, pad);
        }
        Add("nav_sub_prev", Key.Z, new InputEventJoypadMotion { Axis = JoyAxis.TriggerLeft, AxisValue = 1 });
        Add("nav_sub_next", Key.C, new InputEventJoypadMotion { Axis = JoyAxis.TriggerRight, AxisValue = 1 });
        Add("pad_x", Key.X, new InputEventJoypadButton { ButtonIndex = JoyButton.X });
        Add("pad_y", Key.Y, new InputEventJoypadButton { ButtonIndex = JoyButton.Y });
        Add("pad_menu", Key.F10, new InputEventJoypadButton { ButtonIndex = JoyButton.Start });

        // A confirms and B backs out everywhere (Godot's ui_accept / ui_cancel have no pad buttons by default).
        (string Action, JoyButton Button)[] buttons =
            [("ui_accept", JoyButton.A), ("ui_cancel", JoyButton.B), ("ui_up", JoyButton.DpadUp), ("ui_down", JoyButton.DpadDown),
             ("ui_left", JoyButton.DpadLeft), ("ui_right", JoyButton.DpadRight)];
        foreach (var (action, button) in buttons)
            if (!InputMap.ActionGetEvents(action).Any(e => e is InputEventJoypadButton j && j.ButtonIndex == button))
                InputMap.ActionAddEvent(action, new InputEventJoypadButton { ButtonIndex = button });

        // The left stick moves focus like the d-pad (Godot's defaults have it, older project files may not).
        (string Action, JoyAxis Axis, float Value)[] sticks =
            [("ui_left", JoyAxis.LeftX, -1), ("ui_right", JoyAxis.LeftX, 1), ("ui_up", JoyAxis.LeftY, -1), ("ui_down", JoyAxis.LeftY, 1)];
        foreach (var (action, axis, value) in sticks)
            if (!InputMap.ActionGetEvents(action).Any(e => e is InputEventJoypadMotion))
                InputMap.ActionAddEvent(action, new InputEventJoypadMotion { Axis = axis, AxisValue = value });
        foreach (var action in Directions) InputMap.ActionSetDeadzone(action, 0.5f);
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        GetTree().NodeAdded += Adopt;
        Input.JoyConnectionChanged += (_, _) => ReadStyle(_lastPad);
        ReadStyle(_lastPad);
        // A pad plugged in at start: the launcher opens in pad mode.
        if (Input.GetConnectedJoypads().Count > 0) SetDevice(InputDevice.Pad);
    }

    public override void _ExitTree() => GetTree().NodeAdded -= Adopt;

    /// <summary>The prompts follow the pad that was last pressed, unless Settings picked a style (Controls, Button prompts).</summary>
    static void ReadStyle(int device)
    {
        Style = _styleOverride switch
        {
            PromptStyle.Xbox => PadStyle.Xbox,
            PromptStyle.PlayStation => PadStyle.PlayStation,
            PromptStyle.Nintendo => PadStyle.Nintendo,
            _ => StyleOf(device),
        };
        DeviceChanged?.Invoke();
    }

    static PadStyle StyleOf(int device)
    {
        var pads = Input.GetConnectedJoypads();
        if (!pads.Contains(device)) device = pads.Count > 0 ? pads[0] : -1;
        string name = device >= 0 ? Input.GetJoyName(device).ToLowerInvariant() : "";
        if (name.Contains("ps4") || name.Contains("ps5") || name.Contains("dualsense") || name.Contains("dualshock")
            || name.Contains("playstation") || name.Contains("sony") || name == "wireless controller") return PadStyle.PlayStation;
        if (name.Contains("nintendo") || name.Contains("switch") || name.Contains("joy-con") || name.Contains("pro controller")) return PadStyle.Nintendo;
        return PadStyle.Xbox;
    }

    public static void SetStyleOverride(PromptStyle style)
    {
        _styleOverride = style;
        ReadStyle(_lastPad);
    }

    /// <summary>Bindings or the prompt style changed: every prompt redraws.</summary>
    public static void NotifyChanged() => DeviceChanged?.Invoke();

    static void SetDevice(InputDevice device)
    {
        if (device == Device) return;
        Device = device;
        // Console feel: no cursor while the pad drives; it comes back the moment the mouse moves.
        if (DisplayServer.GetName() != "headless")
            Input.MouseMode = device == InputDevice.Pad ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
        DeviceChanged?.Invoke();
    }

    /// <summary>
    /// A screenshot run with no scripted input (LauncherRoot): real controllers are ignored. Godot reads them whatever window
    /// has focus, so a pad driving a game beside the run (a DS3 test boot) steered the off-screen launcher back to Home.
    /// </summary>
    public static bool IgnoreRealPads { get; set; }

    public override void _Input(InputEvent e)
    {
        if (IgnoreRealPads && e is InputEventJoypadButton or InputEventJoypadMotion || PadGate.Drops(e)) return;
        switch (e)
        {
            case InputEventJoypadButton { Pressed: true }:
            case InputEventJoypadMotion m when Mathf.Abs(m.AxisValue) > 0.5f:
                // Two pads plugged in: the prompts draw the one in the player's hands.
                if (e.Device != _lastPad)
                {
                    _lastPad = e.Device;
                    if (_styleOverride == PromptStyle.Auto && StyleOf(e.Device) != Style) ReadStyle(e.Device);
                }
                SetDevice(InputDevice.Pad);
                break;
            case InputEventKey { Pressed: true }:
                SetDevice(InputDevice.Keyboard);
                break;
            case InputEventMouseButton { Pressed: true }:
            case InputEventMouseMotion mm when mm.Relative.LengthSquared() > 9:
                SetDevice(InputDevice.Mouse);
                return;
            default:
                return;
        }
        if (Blocked() || PadBindings.Capturing) return;
        // The first press with nothing focused only shows where focus is.
        if (IsNavigation(e) && !HasUsableFocus())
        {
            if (FocusDefault()) GetViewport().SetInputAsHandled();
            // A page with nothing to focus (the Journey's overview is all reading) still answers the d-pad: it scrolls.
            else if (Scope() is { } scope && (e.IsActionPressed("ui_down", true) || e.IsActionPressed("ui_up", true))
                && ScrollFirst(scope, e.IsActionPressed("ui_down", true) ? 140 : -140)) GetViewport().SetInputAsHandled();
        }
    }

    static bool IsNavigation(InputEvent e) =>
        e.IsActionPressed("ui_up") || e.IsActionPressed("ui_down") || e.IsActionPressed("ui_left") || e.IsActionPressed("ui_right")
        || e.IsActionPressed("ui_accept");

    bool HasUsableFocus()
    {
        var focus = GetViewport().GuiGetFocusOwner();
        if (focus == null || !focus.IsVisibleInTree()) return false;
        return FocusOk(focus);
    }

    /// <summary>Gives focus to the page's chosen control (<see cref="IPadPage.PadFocus"/>) or its first focusable one.</summary>
    public bool FocusDefault()
    {
        if (Scope() is not { } scope || !scope.IsVisibleInTree()) return false;
        // A text box only when there is nothing else: on a pad it would just sit there waiting for typing.
        var target = (scope as IPadPage)?.PadFocus is { } chosen && chosen.IsVisibleInTree() ? chosen
            : FirstFocusable(scope, scope.GetGlobalRect(), text: false) ?? FirstFocusable(scope, scope.GetGlobalRect(), text: true);
        if (target == null) return false;
        target.GrabFocus();
        return true;
    }

    /// <summary>The first control a pad would land on inside <paramref name="root"/> (text boxes last).</summary>
    public static Control? FirstIn(Control root) =>
        root.IsVisibleInTree() ? FirstFocusable(root, root.GetGlobalRect(), text: false) ?? FirstFocusable(root, root.GetGlobalRect(), text: true) : null;

    static Control? FirstFocusable(Node node, Rect2 within, bool text)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is not Control c || !c.Visible) continue;
            if (c.FocusMode == Control.FocusModeEnum.All && c is not ScrollBar && (text || c is not (LineEdit or TextEdit))
                && within.Intersects(c.GetGlobalRect())) return c;
            if (FirstFocusable(c, within, text) is { } found) return found;
        }
        return null;
    }

    /// <summary>Called when a page comes up: pad and keyboard players land on a control at once.</summary>
    public void PageShown()
    {
        _modelScope = null;
        // A mouse player's focus stays on the page they left; let it go so nothing there reacts to keys or prompts.
        if (Device == InputDevice.Mouse)
            Callable.From(() =>
            {
                if (GetViewport().GuiGetFocusOwner() is { } stale && !FocusOk(stale)) stale.ReleaseFocus();
            }).CallDeferred();
        if (Device != InputDevice.Mouse) Callable.From(() => { if (!HasUsableFocus()) FocusDefault(); }).CallDeferred();
    }

    public override void _Process(double delta)
    {
        if (IgnoreRealPads || Blocked() || PadBindings.Capturing) { _held.Clear(); return; }
        float dt = (float)delta;

        // Held d-pad or stick: keep stepping, as the games' menus do (keys repeat by themselves).
        if (Device == InputDevice.Pad)
            foreach (var action in Directions)
            {
                if (!Input.IsActionPressed(action)) { _held.Remove(action); continue; }
                float t = _held.GetValueOrDefault(action) + dt;
                if (t >= RepeatDelay)
                {
                    t -= RepeatEvery;
                    Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = true });
                }
                _held[action] = t;
            }

        var focus = GetViewport().GuiGetFocusOwner();
        bool typing = focus is LineEdit or TextEdit && Device != InputDevice.Pad;
        if (!typing)
        {
            // Flying through a level, the triggers rise and sink (ExploreView) instead of stepping tabs.
            if (focus is ExploreView) { }
            else if (Input.IsActionJustPressed("nav_sub_prev")) TabStep?.Invoke(-1);
            else if (Input.IsActionJustPressed("nav_sub_next")) TabStep?.Invoke(1);
            if (Input.IsActionJustPressed("pad_menu")) MenuPressed?.Invoke();
        }

        ScrollWithRightStick(focus, dt);
    }

    /// <summary>The right stick scrolls the list or text around the focus (pages with a 3D character turn it instead).</summary>
    void ScrollWithRightStick(Control? focus, float dt)
    {
        var pads = Input.GetConnectedJoypads();
        if (pads.Count == 0) return;
        var right = new Vector2(PadGate.Axis(pads[0], JoyAxis.RightX), PadGate.Axis(pads[0], JoyAxis.RightY));
        if (right.Length() < 0.2f) return;
        for (Node? n = focus; n != null; n = n.GetParent())
            if (n is IPadStick stick)
            {
                stick.PadStick(right, dt);
                return;
            }
        float ry = right.Y;
        if (Mathf.Abs(ry) < 0.2f) return;
        var scope = Scope();
        if (scope == null) return;
        if (_modelScope != scope)
        {
            _modelScope = scope;
            _scopeHasModel = Contains<CharacterView>(scope);
        }
        if (_scopeHasModel) return;

        float step = Mathf.Sign(ry) * (Mathf.Abs(ry) - 0.2f) / 0.8f * StickScroll * dt;
        for (Node? n = focus; n != null && n != scope.GetParent(); n = n.GetParent())
            if (TryScroll(n, step)) return;
        // Nothing around the focus scrolls: the page's first visible scroller.
        ScrollFirst(scope, step);
    }

    static bool ScrollFirst(Node node, float step)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is CanvasItem { Visible: false }) continue;
            if (TryScroll(child, step) || ScrollFirst(child, step)) return true;
        }
        return false;
    }

    static bool TryScroll(Node n, float step)
    {
        ScrollBar? bar = n switch
        {
            ScrollContainer sc when sc.IsVisibleInTree() => sc.GetVScrollBar(),
            RichTextLabel { ScrollActive: true } r when r.IsVisibleInTree() => r.GetVScrollBar(),
            ItemList list when list.IsVisibleInTree() => list.GetVScrollBar(),
            TextEdit te when te.IsVisibleInTree() => te.GetVScrollBar(),
            _ => null,
        };
        if (bar == null || bar.MaxValue - bar.Page <= bar.MinValue + 1) return false;
        bar.Value = Mathf.Clamp(bar.Value + step, bar.MinValue, bar.MaxValue - bar.Page);
        return true;
    }

    static bool Contains<T>(Node node) where T : Node
    {
        foreach (var child in node.GetChildren())
            if (child is T || Contains<T>(child)) return true;
        return false;
    }

    /// <summary>Every button, slider and list is reachable by pad; scroll boxes follow the focus.</summary>
    static void Adopt(Node node)
    {
        if (node is ScrollContainer scroll) scroll.FollowFocus = true;
        if (node is not Control c || c.FocusMode != Control.FocusModeEnum.None || c.HasMeta("pad_skip")) return;
        if (c is not (BaseButton or Slider or SpinBox or ItemList or Tree)) return;
        for (Node? p = c.GetParent(); p != null; p = p.GetParent())
            if (p is NavBar || p.HasMeta("pad_skip")) return;
        c.FocusMode = Control.FocusModeEnum.All;
    }
}

/// <summary>A page that knows where pad focus should land when it opens or when focus is lost.</summary>
public interface IPadPage
{
    Control? PadFocus { get; }
}

/// <summary>
/// A page (or any control around the focus) that adds its own button prompts, such as X "Unequip". Asked again whenever
/// focus moves; prompts it adds first win over the shell's defaults for the same button.
/// </summary>
public interface IPadHints
{
    void AddPadHints(PadHints hints, Control? focus);
}

/// <summary>A page with its own tabs (Codex: Wiki, Lore, NPC quests); LT/RT step them when its section has no other pages.</summary>
public interface IPadTabs
{
    void StepTab(int dir);

    /// <summary>What LT / RT step, as the prompt bar names it: the worlds on most pages, a page's own views elsewhere.</summary>
    string TabsLabel => "World";
}

/// <summary>A page whose own tabs LT/RT step before the section's other pages (Merchants: the three worlds), while <see cref="OwnsTabs"/>.</summary>
public interface IPadOwnTabs : IPadTabs
{
    bool OwnsTabs { get; }
}

/// <summary>A control that uses the right stick itself while it has focus (the map zooms), instead of scrolling.</summary>
public interface IPadStick
{
    void PadStick(Vector2 stick, float delta);
}

/// <summary>A page that does something with X or Y (named in its <see cref="IPadHints"/>). True when it used the press.</summary>
public interface IPadActions
{
    bool PadAction(PadButton button);
}

public sealed class PadHints
{
    readonly List<(PadButton Button, string Label)> _items = [];

    public IReadOnlyList<(PadButton Button, string Label)> Items => _items;

    /// <summary>Adds a prompt unless that button already has one.</summary>
    public PadHints Add(PadButton button, string label)
    {
        if (!_items.Any(i => i.Button == button)) _items.Add((button, label));
        return this;
    }

    public bool Has(PadButton button) => _items.Any(i => i.Button == button);

    /// <summary>Console order, most used first: A, X, Y, B, then sticks, shoulders and the small buttons.</summary>
    public void Sort()
    {
        PadButton[] order = [PadButton.A, PadButton.X, PadButton.Y, PadButton.B, PadButton.DPad, PadButton.DPadH, PadButton.DPadV,
            PadButton.LStick, PadButton.RStick, PadButton.LB, PadButton.RB, PadButton.LT, PadButton.RT, PadButton.View, PadButton.Menu];
        var sorted = _items.OrderBy(i => Array.IndexOf(order, i.Button)).ToList();
        _items.Clear();
        _items.AddRange(sorted);
    }
}
