using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// What Home's Continue offers: the world played last, the bonfire rested at when known, how long ago, and a picture
/// (the bonfire's warp-menu picture when the game has one, else the world's key art).
/// </summary>
public sealed record ContinueOffer(Game Game, string? Place, string When, Texture2D? Picture = null);

// "Continue", over the world list: one small card, a picture of where the character is and two quiet lines, unlike the
// big titles of the list under it. Pressing it is an ordinary Travel to the world played last (the game loads the save
// where the character quit), through the play mode chooser and the curtain. On a pad it is up from the first world;
// the prompt bar says A Continue, so the card carries no button chip of its own.
public partial class HomePage
{
    /// <summary>Continue was pressed for this world.</summary>
    public event Action<Game>? ContinueRequested;

    /// <summary>The offer to show, or null to hide the card. Set by LauncherRoot.Continue.</summary>
    public Func<ContinueOffer?> ContinueFor { get; set; } = () => null;

    Control _continue = null!;
    Button _continueButton = null!;
    TextureRect _continuePicture = null!;
    Label _continueCaption = null!, _continuePlace = null!, _continueWhen = null!, _continueChevron = null!;
    Game? _continueGame;

    // The framed plate draws its double hairline 9 and 12 px in from its edge: everything on the card sits inside it.
    const float Inset = 16, PictureW = 104, PictureH = ContinueCardFit.Height - 2 * Inset, Gap = 16;

    Control BuildContinue()
    {
        _continueButton = new Button { CustomMinimumSize = new Vector2(ContinueCardFit.Width, ContinueCardFit.Height), MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All };
        // The games' framed menu plate, lit from within when chosen (MenuStyle).
        var calm = MenuStyle.Panel(0.72f, true, 0);
        var lit = MenuStyle.Lit(0);
        _continueButton.AddThemeStyleboxOverride("normal", calm);
        _continueButton.AddThemeStyleboxOverride("disabled", calm);
        _continueButton.AddThemeStyleboxOverride("hover", lit);
        _continueButton.AddThemeStyleboxOverride("pressed", lit);
        _continueButton.AddThemeStyleboxOverride("hover_pressed", lit);
        _continueButton.AddThemeStyleboxOverride("focus", lit);

        var row = Ui.HBox(16);
        row.MouseFilter = MouseFilterEnum.Ignore;
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.OffsetLeft = row.OffsetTop = Inset;
        row.OffsetRight = row.OffsetBottom = -Inset;
        row.AddThemeConstantOverride("separation", (int)Gap);
        _continueButton.AddChild(row);

        _continuePicture = new TextureRect
        {
            CustomMinimumSize = new Vector2(PictureW, PictureH), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, ClipContents = true, MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
        };
        // The picture is set in like the games' item icons: a dark well with a faint gold hairline round it.
        var well = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        well.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0, 0, 0, 0.6f), new Color(LauncherTheme.Accent, 0.3f), 1, 0, 0));
        well.AddChild(_continuePicture);
        row.AddChild(well);

        var lines = Ui.VBox(-1);
        lines.MouseFilter = MouseFilterEnum.Ignore;
        lines.Alignment = BoxContainer.AlignmentMode.Center;
        lines.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        // The realm rides in the small caption ("CONTINUE  ·  LORDRAN"), so the bonfire gets the whole line under it.
        _continueCaption = Ui.Label("CONTINUE", "Caption");
        _continueCaption.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        lines.AddChild(_continueCaption);
        _continuePlace = Ui.Label("", "BodyLabel");
        _continuePlace.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        // Two lines at most, for a name too long even for the widest card (none of the three tables has one today).
        _continuePlace.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _continuePlace.MaxLinesVisible = 2;
        _continuePlace.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        lines.AddChild(_continuePlace);
        _continueWhen = Ui.Label("", "ItalicLabel");
        _continueWhen.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        lines.AddChild(_continueWhen);
        foreach (var l in lines.GetChildren().OfType<Control>()) l.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(lines);

        var chevron = _continueChevron = Ui.Label("›", "TitleLabel");
        chevron.AddThemeColorOverride("font_color", LauncherTheme.AccentDim);
        chevron.MouseFilter = MouseFilterEnum.Ignore;
        chevron.VerticalAlignment = VerticalAlignment.Center;
        chevron.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        chevron.AddThemeFontSizeOverride("font_size", 34);
        row.AddChild(Ui.Margin(chevron, 0, 0, 4, 4));

        _continueButton.FocusEntered += () => { chevron.AddThemeColorOverride("font_color", LauncherTheme.Accent); if (_continueGame is { } g) Highlight(g); };
        _continueButton.FocusExited += () => chevron.AddThemeColorOverride("font_color", LauncherTheme.AccentDim);
        _continueButton.Pressed += () =>
        {
            if (_continueGame is not { } g) return;
            Highlight(g);
            ContinueRequested?.Invoke(g);
        };

        // Room above "CHOOSE YOUR WORLD" so the card reads as its own thing, not the list's first entry.
        _continue = Ui.Margin(_continueButton, 0, 0, 0, 40);
        _continue.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _continue.Visible = false;
        // Back on Home (from another page or a game): the offer may have moved.
        VisibilityChanged += () => { if (IsVisibleInTree()) RefreshContinue(); };
        return _continue;
    }

    // The world's key art (fetched with the covers, GameArtImporter; or the player's own theme background), or its sky
    // drawn as a gradient until the art is there. ThemeAssets caches the pictures by file.
    static Texture2D ThemePicture(Game game)
    {
        if (ThemeAssets.KeyArt(game) is { } art) return art;
        var style = WorldStyle.For(game);
        return new GradientTexture2D
        {
            Gradient = new Gradient { Colors = [style.SkyTop, style.SkyBottom, new Color(style.Glow, 0.55f)], Offsets = [0f, 0.65f, 1f] },
            FillFrom = new Vector2(0.5f, 0), FillTo = new Vector2(0.5f, 1), Width = (int)PictureW, Height = (int)PictureH,
        };
    }

    /// <summary>Reads the offer again (after a save read or a journey change).</summary>
    public void RefreshContinue()
    {
        if (_continue == null) return;
        var offer = ContinueFor();
        _continueGame = offer?.Game;
        WireFocus(offer != null);
        if (offer == null)
        {
            if (_continueButton.HasFocus()) _worldButtons[_world].GrabFocus();
            _continue.Visible = false;
            return;
        }
        _continue.Visible = true;
        var realm = WorldStyle.For(offer.Game).Realm;
        _continueCaption.Text = offer.Place is { Length: > 0 } ? $"CONTINUE  ·  {realm.ToUpperInvariant()}" : "CONTINUE";
        _continuePlace.Text = offer.Place is { Length: > 0 } place ? place : realm;
        FitContinueCard();
        _continueWhen.Text = $"Last played {offer.When}";
        _continuePicture.Texture = offer.Picture ?? ThemePicture(offer.Game);
        _continueButton.TooltipText = $"Travel to {realm}, back where the character quit";
    }

    IReadOnlyList<Button>? _focusWorlds;

    /// <summary>Called by FocusWorld once the world list's paths exist.</summary>
    void WireContinueFocus(IReadOnlyList<Button> worlds)
    {
        _focusWorlds = worlds;
        RefreshContinue();
    }

    // Shown: up from the first world reaches Continue and the list wraps through it. Hidden: the plain wrap.
    void WireFocus(bool shown)
    {
        if (_focusWorlds is not { Count: > 0 } worlds) return;
        var first = worlds[0];
        _continueButton.FocusNeighborTop = _travel.GetPath();
        _continueButton.FocusNeighborBottom = first.GetPath();
        first.FocusNeighborTop = (shown ? _continueButton : worlds[^1]).GetPath();
    }

    // The card's size for its text (ContinueCardFit): 400 x 96, wider for a long bonfire name, a second line past 520.
    void FitContinueCard()
    {
        static float Measure(Label l, string text) =>
            l.GetThemeFont("font").GetStringSize(text, HorizontalAlignment.Left, -1, l.GetThemeFontSize("font_size")).X;
        float text = Mathf.Max(Measure(_continuePlace, _continuePlace.Text), Measure(_continueCaption, _continueCaption.Text));
        // Inset + picture (and its hairline) + gap, the text, gap + chevron and its margins + inset, and a little slack.
        float around = Inset + PictureW + 2 + Gap + Gap + Measure(_continueChevron, "›") + 8 + Inset + 4;
        float line = _continuePlace.GetThemeFont("font").GetHeight(_continuePlace.GetThemeFontSize("font_size"));
        var fit = ContinueCardFit.For(text, around, line);
        _continueButton.CustomMinimumSize = new Vector2(fit.Width, fit.Height);
        _continueButton.Size = _continueButton.CustomMinimumSize;
    }

    bool ContinueFocused(Control? focus) => focus != null && focus == _continueButton;
}
