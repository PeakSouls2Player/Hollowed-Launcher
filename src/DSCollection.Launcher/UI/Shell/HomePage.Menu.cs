using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

// The bonfire's one menu (the overhaul of 2026-11-16): the wordmark, then a single list in the manner of the games'
// title and bonfire menus: Continue (when there is somewhere to continue), Travel, and the launcher's sections. Travel
// opens the world choice in place (the three worlds, the Travel button, the play mode, the character's card, a way to
// the bonfire list); every other entry opens its section's window. B or Esc on the world choice comes back here.
public partial class HomePage
{
    /// <summary>A modal of Home (the mode guide) came up or went away.</summary>
    public event Action<bool>? ModalChanged;

    /// <summary>A section was chosen in the menu.</summary>
    public event Action<Section>? SectionRequested;

    /// <summary>Exit was chosen: the shell asks "Quit to desktop?".</summary>
    public event Action? ExitRequested;

    /// <summary>"Warp to a bonfire" on the world choice: the shell opens World, Warp.</summary>
    public event Action? BonfiresRequested;

    /// <summary>The menu's cursor moved (the shell plays its sound).</summary>
    public event Action? MenuMoved;

    Control _main = null!, _travelView = null!;
    readonly List<Button> _menuRows = [];
    Button _continueRow = null!, _travelRow = null!, _exitRow = null!;
    Label _menuNote = null!, _edition = null!, _wordmark = null!;
    string _continueNote = "";
    Button? _menuFocus;
    bool _travelOpen;

    /// <summary>The world choice is up (Travel was opened), not the menu.</summary>
    public bool TravelOpen => _travelOpen;

    Control BuildMain()
    {
        var col = Ui.VBox(0);
        col.Alignment = BoxContainer.AlignmentMode.Center;
        col.CustomMinimumSize = new Vector2(460, 0);
        col.MouseFilter = MouseFilterEnum.Ignore;

        // The wordmark: the one place the launcher still sets its name in wide capitals, as the games' own logotypes.
        // Under it the edition being played, in the mode's colour: click to change it ("How will you play?").
        var mark = new Button { Flat = true, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ShrinkBegin, TooltipText = "The version of the trilogy you are playing. Hollowed Collection (Cross Mode): one character across all three games. Classic Trilogy: each game with its own characters. Click to change it." };
        mark.SetMeta("pad_skip", true);
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
            mark.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        var words = Ui.VBox(-8);
        words.MouseFilter = MouseFilterEnum.Ignore;
        // The wordmark names the game the character played last ("DARK SOULS III"), plain "DARK SOULS" before any play.
        var dark = _wordmark = new Label { Text = Wordmark(null), MouseFilter = MouseFilterEnum.Ignore };
        dark.AddThemeFontOverride("font", LauncherTheme.Wordmark);
        dark.SetMeta("keep_caps", true);
        dark.AddThemeFontSizeOverride("font_size", 44);
        dark.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        dark.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.7f));
        dark.AddThemeConstantOverride("shadow_offset_y", 2);
        dark.AddThemeConstantOverride("shadow_outline_size", 10);
        words.AddChild(dark);
        _edition = new Label { MouseFilter = MouseFilterEnum.Ignore };
        // Mixed-case Garamond italic in the mode's gold, like the lines under the games' own titles: the tracked small
        // capitals read faint beside the menu.
        _edition.AddThemeFontOverride("font", LauncherTheme.SerifItalic);
        _edition.AddThemeFontSizeOverride("font_size", 24);
        _edition.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.75f));
        _edition.AddThemeConstantOverride("shadow_offset_y", 1);
        _edition.AddThemeConstantOverride("shadow_outline_size", 6);
        words.AddChild(_edition);
        mark.AddChild(words);
        words.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        void Fit() => mark.CustomMinimumSize = words.GetCombinedMinimumSize();
        words.MinimumSizeChanged += Fit;
        Fit();
        mark.Pressed += () => PlayModeChooserRequested?.Invoke();
        mark.MouseEntered += () => mark.Modulate = new Color(1.15f, 1.15f, 1.15f);
        mark.MouseExited += () => mark.Modulate = Colors.White;
        col.AddChild(mark);
        col.AddChild(Ui.Margin(Ui.Rule(340), 0, 10, 0, 6));
        col.AddChild(BuildOnline());

        _continueRow = MenuRow("Continue", () => { if (_continueGame is { } g) { Highlight(g); ContinueRequested?.Invoke(g); } });
        _continueRow.FocusEntered += () => { if (_continueGame is { } g) Highlight(g); };
        _continueRow.Visible = false;
        col.AddChild(_continueRow);
        _travelRow = MenuRow("Travel", () => OpenTravel());
        col.AddChild(_travelRow);
        foreach (var section in Sections.All)
        {
            var s = section;
            col.AddChild(MenuRow(s.Name, () => SectionRequested?.Invoke(s)));
        }
        // Exit last, as in the games' own title menus: the launcher and any game it started close.
        _exitRow = MenuRow("Exit", () => ExitRequested?.Invoke());
        col.AddChild(_exitRow);

        // One quiet line under the list says what the lit entry is, as the games' menus explain the cursor's entry.
        _menuNote = Ui.Label("", "ItalicLabel");
        _menuNote.MouseFilter = MouseFilterEnum.Ignore;
        _menuNote.CustomMinimumSize = new Vector2(0, 26);
        col.AddChild(Ui.Margin(_menuNote, 16, 14, 0, 0));

        var holder = Ui.Margin(col, 110, 20, 40, 60);
        holder.SetAnchorsAndOffsetsPreset(LayoutPreset.LeftWide);
        holder.MouseFilter = MouseFilterEnum.Ignore;
        return holder;
    }

    Button MenuRow(string text, Action pressed)
    {
        var b = new Button { Text = text, Alignment = HorizontalAlignment.Left, MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All, CustomMinimumSize = new Vector2(360, 0), SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        var empty = new StyleBoxEmpty { ContentMarginLeft = 16, ContentMarginRight = 16, ContentMarginTop = 3, ContentMarginBottom = 5 };
        StyleBox Glow(float strength)
        {
            var sb = MenuStyle.RowGlow(strength);
            sb.ContentMarginLeft = sb.ContentMarginRight = 16;
            sb.ContentMarginTop = 3;
            sb.ContentMarginBottom = 5;
            return sb;
        }
        b.AddThemeStyleboxOverride("normal", empty);
        b.AddThemeStyleboxOverride("disabled", empty);
        b.AddThemeStyleboxOverride("hover", Glow(0.45f));
        b.AddThemeStyleboxOverride("focus", Glow(1f));
        b.AddThemeStyleboxOverride("pressed", Glow(1f));
        b.AddThemeStyleboxOverride("hover_pressed", Glow(1f));
        b.AddThemeFontOverride("font", LauncherTheme.Serif);
        b.AddThemeFontSizeOverride("font_size", 30);
        b.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.72f));
        b.AddThemeColorOverride("font_hover_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_focus_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_pressed_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_hover_pressed_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.6f));
        b.AddThemeConstantOverride("shadow_offset_y", 1);
        b.AddThemeConstantOverride("shadow_outline_size", 6);
        // The glow is the cursor here, as in the games' title menus: no corner marks round the entry.
        b.SetMeta("own_focus", true);
        b.Pressed += pressed;
        b.FocusEntered += () =>
        {
            if (_menuFocus != b && _menuFocus != null) MenuMoved?.Invoke();
            _menuFocus = b;
            _menuNote.Text = NoteFor(b);
        };
        // The cursor follows the pointer, as in the games' menus: one lit entry, whichever device moved it.
        b.MouseEntered += () => { if (b.IsVisibleInTree() && !b.HasFocus()) b.GrabFocus(); };
        _menuRows.Add(b);
        return b;
    }

    string NoteFor(Button row)
    {
        if (row == _continueRow) return _continueNote;
        if (row == _travelRow) return "Choose a world: Lothric, Drangleic or Lordran";
        if (row == _exitRow) return "Close the launcher and any game it started";
        return Sections.Named(row.Text)?.Blurb ?? "";
    }

    /// <summary>The wordmark's text: the game played last with its numeral, or the bare name before any play.</summary>
    public static string Wordmark(Game? lastPlayed) => lastPlayed switch
    {
        Game.Dsr => "DARK SOULS I",
        Game.Ds2 => "DARK SOULS II",
        Game.Ds3 => "DARK SOULS III",
        _ => "DARK SOULS",
    };

    /// <summary>The Continue entry follows the offer (HomePage.Continue.cs), and the wordmark its game.</summary>
    void ShowContinueRow(ContinueOffer? offer)
    {
        if (_continueRow == null) return;
        if (_wordmark != null) _wordmark.Text = Wordmark(offer?.Game);
        bool had = _continueRow.Visible;
        _continueRow.Visible = offer != null;
        if (offer != null)
        {
            string realm = WorldStyle.For(offer.Game).Realm;
            _continueNote = (offer.Place is { Length: > 0 } place ? $"{place}, {realm}" : realm) + $"  ·  last played {offer.When}";
            if (_menuFocus == _continueRow) _menuNote.Text = _continueNote;
        }
        else if (_continueRow.HasFocus()) _travelRow.GrabFocus();
        if (had != _continueRow.Visible) WireMenuFocus();
    }

    // Up from the first entry wraps to the last and back, as the games' lists do.
    void WireMenuFocus()
    {
        if (!IsInsideTree()) return;
        var rows = _menuRows.Where(r => r.Visible).ToList();
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].FocusNeighborTop = rows[(i + rows.Count - 1) % rows.Count].GetPath();
            rows[i].FocusNeighborBottom = rows[(i + 1) % rows.Count].GetPath();
            rows[i].FocusNeighborLeft = rows[i].GetPath();
            rows[i].FocusNeighborRight = rows[i].GetPath();
        }
    }

    /// <summary>The entry the menu's cursor rests on: where it last was, else Continue when offered, else Travel.</summary>
    Button MenuDefault() =>
        _menuFocus is { } last && last.Visible ? last : _continueRow.Visible ? _continueRow : _travelRow;

    /// <summary>Opens the world choice in place of the menu.</summary>
    public void OpenTravel(bool instant = false)
    {
        if (_travelOpen) return;
        _travelOpen = true;
        Swap(_main, _travelView, instant);
        Callable.From(() => { if (_travelOpen && IsVisibleInTree()) _worldButtons[_world].GrabFocus(); }).CallDeferred();
    }

    /// <summary>Back from the world choice to the menu.</summary>
    public void CloseTravel(bool instant = false)
    {
        if (!_travelOpen) return;
        _travelOpen = false;
        Swap(_travelView, _main, instant);
        Callable.From(() => { if (!_travelOpen && IsVisibleInTree()) MenuDefault().GrabFocus(); }).CallDeferred();
    }

    static void Swap(Control from, Control to, bool instant)
    {
        from.Visible = false;
        to.Visible = true;
        if (instant) { to.Modulate = Colors.White; return; }
        to.Modulate = new Color(1, 1, 1, 0);
        to.CreateTween().TweenProperty(to, "modulate:a", 1f, Accessibility.Seconds(0.25f)).SetTrans(Tween.TransitionType.Sine);
    }

    /// <summary>The wordmark's second line: the edition, in the mode's colour.</summary>
    void ShowEdition()
    {
        if (_edition == null) return;
        _edition.Text = ModeStyle.Edition(_mode);
        // As on the title screen: full gold (steel in Classic), not a faint caption.
        _edition.AddThemeColorOverride("font_color", ModeStyle.Of(_mode).Lightened(0.12f));
    }
}
