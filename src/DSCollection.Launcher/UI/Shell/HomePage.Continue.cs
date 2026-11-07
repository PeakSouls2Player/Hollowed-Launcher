using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// What Home's Continue offers: the world played last, the bonfire rested at when known, how long ago, and a picture
/// (the bonfire's warp-menu picture when the game has one, else the world's theme background).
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

    Control BuildContinue()
    {
        _continueButton = new Button { CustomMinimumSize = new Vector2(400, 84), MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All };
        var calm = LauncherTheme.Box(new Color(0.05f, 0.045f, 0.035f, 0.62f), LauncherTheme.Border, 1, 3, 0);
        var lit = LauncherTheme.Box(new Color(0.09f, 0.075f, 0.055f, 0.78f), LauncherTheme.Accent, 1, 3, 0);
        lit.ShadowColor = new Color(LauncherTheme.Accent, 0.18f);
        lit.ShadowSize = 10;
        _continueButton.AddThemeStyleboxOverride("normal", calm);
        _continueButton.AddThemeStyleboxOverride("disabled", calm);
        _continueButton.AddThemeStyleboxOverride("hover", lit);
        _continueButton.AddThemeStyleboxOverride("pressed", lit);
        _continueButton.AddThemeStyleboxOverride("hover_pressed", lit);
        _continueButton.AddThemeStyleboxOverride("focus", lit);

        var row = Ui.HBox(16);
        row.MouseFilter = MouseFilterEnum.Ignore;
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.OffsetLeft = row.OffsetTop = 8;
        row.OffsetRight = row.OffsetBottom = -8;
        _continueButton.AddChild(row);

        _continuePicture = new TextureRect
        {
            CustomMinimumSize = new Vector2(120, 68), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, ClipContents = true, MouseFilter = MouseFilterEnum.Ignore,
        };
        row.AddChild(_continuePicture);

        var lines = Ui.VBox(1);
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
        row.AddChild(chevron);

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

    readonly Dictionary<Game, Texture2D?> _themePictures = new();

    // The world's own theme background, or its sky drawn as a gradient when the themes folder has none.
    Texture2D ThemePicture(Game game)
    {
        if (!_themePictures.TryGetValue(game, out var picture))
            _themePictures[game] = picture = ThemeAssets.Image(game);
        if (picture != null) return picture;
        var style = WorldStyle.For(game);
        return new GradientTexture2D
        {
            Gradient = new Gradient { Colors = [style.SkyTop, style.SkyBottom, new Color(style.Glow, 0.55f)], Offsets = [0f, 0.65f, 1f] },
            FillFrom = new Vector2(0.5f, 0), FillTo = new Vector2(0.5f, 1), Width = 120, Height = 68,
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

    // The card's size for its text (ContinueCardFit): 400 x 84, wider for a long bonfire name, a second line past 520.
    void FitContinueCard()
    {
        static float Measure(Label l, string text) =>
            l.GetThemeFont("font").GetStringSize(text, HorizontalAlignment.Left, -1, l.GetThemeFontSize("font_size")).X;
        float text = Mathf.Max(Measure(_continuePlace, _continuePlace.Text), Measure(_continueCaption, _continueCaption.Text));
        // Padding 8 + picture 120 + gap 16, the text, gap 16 + chevron + padding 8, and a few pixels of slack.
        float around = 8 + 120 + 16 + 16 + Measure(_continueChevron, "›") + 8 + 4;
        float line = _continuePlace.GetThemeFont("font").GetHeight(_continuePlace.GetThemeFontSize("font_size"));
        var fit = ContinueCardFit.For(text, around, line);
        _continueButton.CustomMinimumSize = new Vector2(fit.Width, fit.Height);
        _continueButton.Size = _continueButton.CustomMinimumSize;
    }

    bool ContinueFocused(Control? focus) => focus != null && focus == _continueButton;
}
