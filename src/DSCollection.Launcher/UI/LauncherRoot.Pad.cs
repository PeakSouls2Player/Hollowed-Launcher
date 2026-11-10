using DSCollection.Launcher.UI.Inventory;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Controller first: LB/RB (Q/E) step the sections of the top bar, LT/RT (Z/C) the tabs inside a section, A selects,
/// B backs out (to Home, and from Home over a game back to the game), Menu opens Settings. The prompt bar under the
/// pages names the buttons for the player's device; the focus frame shows where the pad is. See UI/Shell/Pad.
/// </summary>
public partial class LauncherRoot
{
    PadInput _pad = null!;
    PromptBar _prompts = null!;

    /// <summary>Called once from _Ready, after the chrome, the pages, the overlay and the curtain exist.</summary>
    void SetUpPad()
    {
        _pad = new PadInput
        {
            // The Cross / Classic chooser is a page of its own while it is open.
            Scope = () => _quitPrompt.Visible ? _quitPrompt : _chooser.Visible ? _chooser : _page >= 0 ? _pages[_page] : null,
            Blocked = () => _titleShowing || _curtain.Visible,
            // Focus on a page that is not shown any more is lost focus; the Back to game button counts.
            FocusOk = c => _quitPrompt.Visible ? _quitPrompt.IsAncestorOf(c) : _chooser.Visible ? _chooser.IsAncestorOf(c) : !_pageHost.IsAncestorOf(c) || _pages[_page].IsAncestorOf(c),
        };
        _pad.TabStep += dir =>
        {
            if (_chooser.Visible || _quitPrompt.Visible) return;
            // A page whose own tabs come first (Merchants' worlds) keeps the triggers.
            if (_pages[_page] is not IPadOwnTabs { OwnsTabs: true } && _nav.StepInGroup(dir) is int page and >= 0) GoTo(page);
            else if (_pages[_page] is IPadTabs tabs)
            {
                tabs.StepTab(dir);
                _audio.Move();
                if (PadInput.Device != InputDevice.Mouse) Callable.From(() => _pad.FocusDefault()).CallDeferred();
            }
        };
        // Menu: Settings and back (over a game, back to the last page outside Settings, as there is no Home).
        _pad.MenuPressed += () => { if (!_chooser.Visible && !_quitPrompt.Visible) GoToPage(_pages[_page] is SettingsPage ? (_inGame ? _inGameMain : "Home") : "Settings"); };
        AddChild(_pad);

        _prompts = new PromptBar { Source = PadPrompts };
        _chrome.AddChild(_prompts);

        // Over the pages and the nav, under the travel curtain.
        var frame = new FocusFrame();
        AddChild(frame);
        MoveChild(frame, _curtain.GetIndex());

        // DSC_PAD_SCRIPT="rb,down,a,..." presses pad buttons one by one after DSC_PAD_SCRIPT_DELAY seconds (default 4),
        // for automated screenshots of pad navigation. Tokens: a b x y lb rb lt rt up down left right menu view enter page:<Name>.
        if (System.Environment.GetEnvironmentVariable("DSC_PAD_SCRIPT") is { Length: > 0 } script)
        {
            double at = double.TryParse(System.Environment.GetEnvironmentVariable("DSC_PAD_SCRIPT_DELAY"), out var d) ? d : 4;
            foreach (var token in script.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                string t = token;
                GetTree().CreateTimer(at).Timeout += () =>
                {
                    PressScripted(t);
                    GetTree().CreateTimer(0.3).Timeout += () =>
                        GD.Print($"DSC_PAD_SCRIPT {t}: page {Pages[_page]}, focus {GetViewport().GuiGetFocusOwner()?.GetPath().ToString() ?? "none"}");
                };
                at += 0.7;
            }
        }
    }

    void PressScripted(string token)
    {
        void Button(JoyButton b)
        {
            Input.ParseInputEvent(new InputEventJoypadButton { ButtonIndex = b, Pressed = true });
            Input.ParseInputEvent(new InputEventJoypadButton { ButtonIndex = b, Pressed = false });
        }
        void Axis(JoyAxis a, float v)
        {
            Input.ParseInputEvent(new InputEventJoypadMotion { Axis = a, AxisValue = v });
            Callable.From(() => Input.ParseInputEvent(new InputEventJoypadMotion { Axis = a, AxisValue = 0 })).CallDeferred();
        }
        switch (token.ToLowerInvariant())
        {
            case "a": Button(JoyButton.A); break;
            case "b": Button(JoyButton.B); break;
            case "x": Button(JoyButton.X); break;
            case "y": Button(JoyButton.Y); break;
            case "lb": Button(JoyButton.LeftShoulder); break;
            case "rb": Button(JoyButton.RightShoulder); break;
            case "lt": Axis(JoyAxis.TriggerLeft, 1); break;
            case "rt": Axis(JoyAxis.TriggerRight, 1); break;
            case "up": Button(JoyButton.DpadUp); break;
            case "down": Button(JoyButton.DpadDown); break;
            case "left": Button(JoyButton.DpadLeft); break;
            case "right": Button(JoyButton.DpadRight); break;
            case "menu": Button(JoyButton.Start); break;
            case "view": Button(JoyButton.Back); break;
            case "enter":
                Input.ParseInputEvent(new InputEventKey { Keycode = Key.Enter, PhysicalKeycode = Key.Enter, Pressed = true });
                Input.ParseInputEvent(new InputEventKey { Keycode = Key.Enter, PhysicalKeycode = Key.Enter, Pressed = false });
                break;
            // page:<Name> goes there as a mouse click on the top bar would (no key or pad input).
            case var p when p.StartsWith("page:"): GoToPage(token[5..]); break;
            default: GD.PushWarning($"DSC_PAD_SCRIPT: unknown token {token}"); break;
        }
    }

    /// <summary>B with nothing else using it: back to Home; over a game (no Home there), back to the game from any page.</summary>
    bool PadBack(InputEvent e)
    {
        if (!e.IsActionPressed("ui_cancel") || e is InputEventKey { Keycode: Key.Escape } && _inGame) return false;
        if (_inGame) { _audio.Back(); BackToGame(); }
        else if (_pages[_page] != _home) GoTo(0, back: true);
        else return false;
        return true;
    }

    /// <summary>X and Y go to the page (or a control around the focus) that offers them.</summary>
    bool PadAction(InputEvent e)
    {
        PadButton? button = e.IsActionPressed("pad_x") ? PadButton.X : e.IsActionPressed("pad_y") ? PadButton.Y : null;
        if (button is not PadButton b) return false;
        for (Node? n = GetViewport().GuiGetFocusOwner(); n != null && n != this; n = n.GetParent())
            if (n is IPadActions own && own.PadAction(b)) return true;
        return _pages[_page] is IPadActions page && page.PadAction(b);
    }

    void PadPrompts(PadHints hints)
    {
        var focus = GetViewport().GuiGetFocusOwner();
        // Focus left on a page that is no longer shown (a mouse player clicked Home, then a tab) is no focus.
        if (focus != null && (!focus.IsVisibleInTree() || !_pad.FocusOk(focus))) focus = null;
        if (_chooser.Visible || _quitPrompt.Visible)
        {
            hints.Add(PadButton.A, "Select").Add(PadButton.B, "Back");
            return;
        }
        var page = _page >= 0 ? _pages[_page] : null;
        // The page, or anything around the focus, first.
        for (Node? n = focus; n != null && n != this; n = n.GetParent())
            if (n is IPadHints own) own.AddPadHints(hints, focus);
        if (page is IPadHints p && (focus == null || !page.IsAncestorOf(focus))) p.AddPadHints(hints, focus);

        if (focus != null && focus.IsVisibleInTree())
        {
            switch (focus)
            {
                case Slider or SpinBox: hints.Add(PadButton.DPadH, "Adjust"); break;
                case CheckButton or CheckBox: hints.Add(PadButton.A, "Toggle"); break;
                case OptionButton: hints.Add(PadButton.A, "Choose"); break;
                case LineEdit: hints.Add(PadButton.A, "Type"); break;
                case BaseButton or ItemList or ItemTile: hints.Add(PadButton.A, "Select"); break;
            }
        }
        if (_inGame) hints.Add(PadButton.B, "Back to game");
        else if (page != _home) hints.Add(PadButton.B, "Back");
        hints.Add(PadButton.LB, "Sections").Add(PadButton.RB, "Sections");
        if (_nav.StepInGroup(1) >= 0 || page is IPadTabs) hints.Add(PadButton.LT, "Tabs").Add(PadButton.RT, "Tabs");
    }
}
