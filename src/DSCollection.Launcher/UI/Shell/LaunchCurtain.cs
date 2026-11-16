using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.UI.Inventory;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The journey between the launcher and a game, laid out like the games' own loading screens: black, "Travelling to
/// Firelink Shrine" at the top, one of the character's items in the middle with its icon and lore (a new one every few
/// seconds), and a small bonfire in the bottom-left corner signed "Dark Souls · Hollowed Collection". The status line
/// follows the launch (save sync, starting) and the boot DLL's stages (menus skipped, loading, in the world), so the
/// wait always says what is happening. On success the bonfire flares and the screen lifts once the game has the
/// screen; on failure it says what stopped the launch and offers a way back.
/// </summary>
public partial class LaunchCurtain : Control
{
    const double ItemSeconds = 9;

    static readonly Shader FlameShader = new() { Code = FlameCode };
    static readonly NoiseTexture2D FlameNoise = new()
    {
        Width = 256, Height = 256, Seamless = true, GenerateMipmaps = true,
        Noise = new FastNoiseLite
        {
            NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth, Frequency = 0.02f,
            FractalType = FastNoiseLite.FractalTypeEnum.Fbm, FractalOctaves = 5, FractalGain = 0.5f,
        },
    };

    ColorRect _black = null!;
    TextureRect _backdrop = null!;
    Control _content = null!, _card = null!, _failBox = null!;
    ColorRect _flame = null!;
    // DS3's own loading-screen bonfire (menu\04_nowloading.tpf: MENU_LoadingIcon, 8 x 4 frames of 128 px), read from the
    // player's install; the shader flame stands in when it is not there.
    TextureRect _sprite = null!;
    AtlasTexture? _frames;
    double _frameClock;
    const int FrameCount = 32, FrameColumns = 8, FrameSize = 128;
    const double FrameRate = 20;
    static IReadOnlyList<string> _ds3Dirs = [];
    static Task<Image?>? _loadingIcon;

    /// <summary>Where DS3's unpacked menu files are (for the loading-screen bonfire).</summary>
    public static void Configure(IReadOnlyList<string> ds3DataDirs)
    {
        _ds3Dirs = ds3DataDirs;
        _loadingIcon = Task.Run(LoadIcon);
    }

    static Image? LoadIcon()
    {
        try
        {
            var path = _ds3Dirs.Select(d => Path.Combine(d, "menu", "04_nowloading.tpf.dcx")).FirstOrDefault(File.Exists);
            if (path == null) return null;
            var dds = SoulsFormats.TPF.Read(path).Textures.FirstOrDefault(t => t.Name == "MENU_LoadingIcon")?.Bytes;
            var image = new Image();
            if (dds == null || image.LoadDdsFromBuffer(dds) != Error.Ok) return null;
            if (image.IsCompressed()) image.Decompress();
            return image.GetWidth() >= FrameColumns * FrameSize && image.GetHeight() >= FrameCount / FrameColumns * FrameSize ? image : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }
    TextureRect _placeEmblem = null!;
    Label _caption = null!, _place = null!, _placeDetail = null!, _status = null!, _itemName = null!, _itemKind = null!, _itemLore = null!, _failTitle = null!, _failText = null!;
    TextureRect _icon = null!;
    /// <summary>
    /// The item picture's box: the 3D-rendered fallback's own size (ItemIcons.Size), so neither it nor the games' icons
    /// are blown up past their pixels. A picture smaller than this sits whole at its own size in the middle.
    /// </summary>
    const int IconSide = ItemIcons.Size;
    Texture2D? _iconSizedFor;
    PanelContainer _iconFrame = null!;
    readonly ColorRect[] _embers = new ColorRect[4];
    Button _back = null!;

    readonly List<CurtainItem> _items = new();
    int _itemIndex;
    double _itemClock;
    string _placeName = "";
    bool _halted;
    // The curtain's own fade (in, lift, cover): a new one stops the last, so a quick fail-and-return never fights it.
    Tween? _fade;
    // The item each world's last loading screen opened with: the next trip there opens with another.
    static readonly Dictionary<Game, string> LastFirst = new();

    /// <summary>
    /// How long the curtain takes to come up: as long as the music's fade-out (AudioDirector.SetGameActive(true, 2)),
    /// black first (1.1 s, so it is up before the launch's 1.2 s mark), then the words.
    /// </summary>
    public const float BlackSeconds = 1.1f, ContentSeconds = 0.9f;

    /// <summary>The words of the way back come up this fast over the black.</summary>
    public const float ReturnWordsSeconds = 0.45f;

    /// <summary>The longest lore the card shows whole at the smallest window (1600 x 900): about eleven lines.</summary>
    const int MaxLore = 640;

    /// <summary>
    /// Nothing under the curtain keeps the focus: Enter or A on a button behind it (Home's Travel) does nothing.
    /// The launcher gives the page its focus back when the curtain is gone.
    /// </summary>
    void TakeFocus() => GetViewport()?.GuiReleaseFocus();

    public event Action? Closed;
    /// <summary>The trip stopped and the curtain shows why (the launcher may bring its music back).</summary>
    public event Action? Halted;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        _black = new ColorRect { Color = new Color(0.008f, 0.007f, 0.006f, 0), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_black);

        _content = new Control { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_content);

        // The destination's own warp-menu picture, faint and sunk into the black at the edges.
        _backdrop = new TextureRect
        {
            AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            Material = new ShaderMaterial { Shader = new Shader { Code = BackdropCode } },
        };
        _content.AddChild(_backdrop);

        // Top: where the character is going.
        var top = Ui.VBox(4);
        top.AnchorLeft = 0.07f; top.AnchorTop = 0.08f; top.AnchorRight = 0.93f;
        _content.AddChild(top);
        _caption = Ui.Label("TRAVELLING TO", "Caption");
        _caption.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        top.AddChild(_caption);
        _place = new Label();
        _place.AddThemeFontOverride("font", LauncherTheme.Display);
        _place.AddThemeFontSizeOverride("font_size", 38);
        _place.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        // The destination's emblem before its name.
        var placeRow = Ui.HBox(14);
        _placeEmblem = GameEmblem.Rect(Game.Ds3, 44);
        placeRow.AddChild(_placeEmblem);
        placeRow.AddChild(_place);
        top.AddChild(placeRow);
        // The area the bonfire is in and the realm ("Undead Parish  ·  Lordran"), or where the way back comes from.
        _placeDetail = new Label();
        _placeDetail.AddThemeFontOverride("font", LauncherTheme.SerifItalic);
        _placeDetail.AddThemeFontSizeOverride("font_size", 19);
        _placeDetail.AddThemeColorOverride("font_color", LauncherTheme.AccentDim);
        top.AddChild(_placeDetail);
        top.AddChild(Ui.Rule(300));

        // Middle: an item and its lore, as the games' loading screens show one.
        var middle = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, OffsetTop = 40, MouseFilter = MouseFilterEnum.Ignore };
        _content.AddChild(middle);
        var card = Ui.HBox(48);
        card.Alignment = BoxContainer.AlignmentMode.Center;
        middle.AddChild(card);
        _card = card;
        var iconFrame = _iconFrame = new PanelContainer { CustomMinimumSize = new Vector2(IconSide + 16, IconSide + 16), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        iconFrame.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.045f, 0.04f, 0.9f), BorderColor = LauncherTheme.Border,
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
            ShadowColor = new Color(0, 0, 0, 0.6f), ShadowSize = 18,
        });
        _icon = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            CustomMinimumSize = new Vector2(IconSide, IconSide),
        };
        iconFrame.AddChild(_icon);
        // An item whose picture is not there shows its words alone, not an empty frame.
        _icon.VisibilityChanged += () => _iconFrame.Visible = _icon.Visible;
        card.AddChild(iconFrame);
        var words = Ui.VBox(8);
        words.CustomMinimumSize = new Vector2(620, 0);
        words.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        card.AddChild(words);
        _itemName = new Label();
        _itemName.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        _itemName.AddThemeFontSizeOverride("font_size", 26);
        _itemName.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        words.AddChild(_itemName);
        _itemKind = Ui.Label("", "Caption");
        _itemKind.AddThemeColorOverride("font_color", LauncherTheme.AccentDim);
        words.AddChild(_itemKind);
        words.AddChild(Ui.Rule(620));
        _itemLore = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(620, 0) };
        _itemLore.AddThemeFontOverride("font", LauncherTheme.SerifItalic);
        _itemLore.AddThemeFontSizeOverride("font_size", 20);
        _itemLore.AddThemeColorOverride("font_color", LauncherTheme.Text with { A = 0.86f });
        _itemLore.AddThemeConstantOverride("line_spacing", 4);
        // Never past the card: the rare longer text ends in an ellipsis.
        _itemLore.MaxLinesVisible = 12;
        _itemLore.TextOverrunBehavior = TextServer.OverrunBehavior.TrimWordEllipsis;
        words.AddChild(_itemLore);

        // Failure: replaces the item with what went wrong and a way back.
        var failCenter = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        _content.AddChild(failCenter);
        var fail = Ui.VBox(14);
        fail.Visible = false;
        failCenter.AddChild(fail);
        _failBox = fail;
        _failTitle = new Label { Text = "THE JOURNEY WAS HALTED", HorizontalAlignment = HorizontalAlignment.Center };
        _failTitle.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        _failTitle.AddThemeFontSizeOverride("font_size", 26);
        _failTitle.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        fail.AddChild(_failTitle);
        var rule = new CenterContainer();
        rule.AddChild(Ui.Rule(360, jewel: true));
        fail.AddChild(rule);
        _failText = Ui.Label("", "ItalicLabel", HorizontalAlignment.Center);
        _failText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _failText.CustomMinimumSize = new Vector2(720, 60);
        fail.AddChild(_failText);
        _back = new Button { Text = "RETURN TO THE BONFIRE", ThemeTypeVariation = "PrimaryButton", SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        _back.Pressed += Lift;
        fail.AddChild(_back);

        // Bottom-left: the bonfire and the Collection's name.
        var sign = Ui.HBox(14);
        sign.AnchorTop = 1; sign.AnchorBottom = 1; sign.OffsetLeft = 44; sign.OffsetTop = -118; sign.OffsetBottom = -36;
        sign.GrowVertical = GrowDirection.Begin;
        _content.AddChild(sign);
        _flame = new ColorRect
        {
            CustomMinimumSize = new Vector2(60, 82),
            Material = new ShaderMaterial { Shader = FlameShader },
        };
        ((ShaderMaterial)_flame.Material).SetShaderParameter("noise_tex", FlameNoise);
        sign.AddChild(_flame);
        _sprite = new TextureRect
        {
            CustomMinimumSize = new Vector2(104, 104), Visible = false, SizeFlagsVertical = SizeFlags.ShrinkEnd,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        };
        sign.AddChild(_sprite);
        _ = UseGameBonfire();
        var name = Ui.VBox(0);
        name.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        sign.AddChild(name);
        var ds = new Label { Text = "DARK SOULS" };
        ds.AddThemeFontOverride("font", LauncherTheme.WordmarkWide);
        ds.SetMeta("keep_caps", true);
        ds.AddThemeFontSizeOverride("font_size", 13);
        ds.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        name.AddChild(ds);
        var hc = new Label { Text = "HOLLOWED COLLECTION" };
        hc.AddThemeFontOverride("font", LauncherTheme.Wordmark);
        hc.SetMeta("keep_caps", true);
        hc.AddThemeFontSizeOverride("font_size", 19);
        hc.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        name.AddChild(hc);

        // Bottom-right: what is happening now, and four embers that light as the boot moves on.
        var state = Ui.VBox(8);
        state.AnchorLeft = 1; state.AnchorRight = 1; state.AnchorTop = 1; state.AnchorBottom = 1;
        state.OffsetLeft = -520; state.OffsetRight = -48; state.OffsetTop = -84; state.OffsetBottom = -40;
        state.GrowHorizontal = GrowDirection.Begin; state.GrowVertical = GrowDirection.Begin;
        state.Alignment = BoxContainer.AlignmentMode.End;
        _content.AddChild(state);
        _status = Ui.Label("", "ItalicLabel", HorizontalAlignment.Right);
        _status.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        // A launch warning can be a sentence or two: it wraps within the box, which grows upward.
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        state.AddChild(_status);
        var embers = Ui.HBox(10);
        embers.Alignment = BoxContainer.AlignmentMode.End;
        state.AddChild(embers);
        for (int i = 0; i < _embers.Length; i++)
        {
            _embers[i] = new ColorRect { CustomMinimumSize = new Vector2(28, 2), Color = LauncherTheme.AccentDim with { A = 0.35f } };
            embers.AddChild(_embers[i]);
        }

        Visible = false;
    }

    /// <summary>One item shown while the game loads: its name, kind, lore and a way to fetch its picture.</summary>
    public sealed record CurtainItem(string Name, string Kind, string Lore, Action<TextureRect> LoadIcon);

    /// <summary>The DS3 character's own items with their lore, as loading-screen cards.</summary>
    public static IEnumerable<CurtainItem> Ds3Items(IEnumerable<InventoryItem>? items)
    {
        if (InventoryData.Ready is not { } catalog || items == null) yield break;
        foreach (var item in items)
            if (item.Category is ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring or ItemCategory.Goods or ItemCategory.Spell
                && item.Name != null && catalog.Details(item) is { Lore: { Length: > 40 } lore } d)
                yield return new CurtainItem(item.Name, d.Kind, lore.Trim(), target => InventoryData.Icon(Game.Ds3, item, tex => target.Texture = tex));
    }

    /// <summary>
    /// Starts the journey to <paramref name="game"/>: <paramref name="place"/> names where (a bonfire or the realm),
    /// <paramref name="items"/> are that world's items shown while it loads.
    /// </summary>
    public void Begin(Game game, string? place = null, IEnumerable<CurtainItem>? items = null, Texture2D? picture = null, string? detail = null)
    {
        _fade?.Kill();
        _lifting = false;
        TakeFocus();
        _caption.Text = "TRAVELLING TO";
        _backdrop.Texture = picture;
        var style = WorldStyle.For(game);
        var mat = (ShaderMaterial)_flame.Material;
        mat.SetShaderParameter("tint", style.Glow);
        mat.SetShaderParameter("flare", 0f);
        _placeName = string.IsNullOrWhiteSpace(place) ? style.Realm : place;
        _place.Text = _placeName;
        _placeEmblem.Texture = GameEmblem.For(game);
        _placeEmblem.Visible = true;
        _placeDetail.Text = detail ?? "";
        _placeDetail.Visible = !string.IsNullOrEmpty(detail);
        _halted = false;
        _failBox.Visible = false;
        SetStatus("Preparing your character", 0);

        _items.Clear();
        if (items != null) _items.AddRange(items);
        // Lore that would run past the card at 900 px high (the smallest launcher) only when nothing shorter is there.
        if (_items.Any(i => i.Lore.Length <= MaxLore)) _items.RemoveAll(i => i.Lore.Length > MaxLore);
        // A different item each journey, like the games' loading screens.
        var rng = new Random();
        for (int i = _items.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (_items[i], _items[j]) = (_items[j], _items[i]); }
        // Not the one the last trip there opened with.
        if (_items.Count > 1 && LastFirst.TryGetValue(game, out var last) && _items[0].Name == last)
            (_items[0], _items[^1]) = (_items[^1], _items[0]);
        if (_items.Count > 0) LastFirst[game] = _items[0].Name;
        _itemIndex = 0;
        _itemClock = 0;
        _card.Visible = _items.Count > 0;
        _card.Modulate = Colors.White;
        if (_items.Count > 0) ShowItem(_items[0]);

        // Already black (a trip on over the way back still showing): only the words come up, no flash of clear.
        bool black = Visible && _black.Color.A > 0.99f;
        Visible = true;
        _content.Modulate = new Color(1, 1, 1, 0);
        _fade = CreateTween();
        if (!black) _fade.TweenProperty(_black, "color:a", 1f, Accessibility.Seconds(BlackSeconds)).SetTrans(Tween.TransitionType.Sine);
        _fade.TweenProperty(_content, "modulate:a", 1f, Accessibility.Seconds(ContentSeconds)).SetTrans(Tween.TransitionType.Sine);
    }

    /// <summary>A launch log line (save sync, starting the game). Shown in words a player reads, not the raw line.</summary>
    public void Progress(string line)
    {
        if (_halted) return;
        if (line.StartsWith("Starting ", StringComparison.Ordinal)) SetStatus("Kindling the flame", 1);
        else if (line.StartsWith("Boot:", StringComparison.Ordinal) || line.StartsWith("Started normally", StringComparison.Ordinal)) { }
        else if (line.Contains(':')) SetStatus($"Preparing your character · {line[..line.IndexOf(':')]}", 0);
    }

    /// <summary>A stage from the boot DLL: boot, menus, loading, world.</summary>
    public void Stage(string stage)
    {
        if (_halted) return;
        switch (stage)
        {
            case "boot": SetStatus("The flame takes hold", 1); break;
            case "menus": SetStatus("Passing the gates", 2); break;
            case "loading": SetStatus($"Crossing to {_placeName}", 3); break;
            case "world": SetStatus("You have arrived", 4); break;
        }
    }

    public void Finish(LaunchOutcome outcome)
    {
        var mat = (ShaderMaterial)_flame.Material;
        if (outcome.Started)
        {
            // Started, but not as planned (not found after the boot, or Steam started it): say so instead, and longer.
            SetStatus(outcome.Warning ?? "You have arrived", 4);
            var t = CreateTween();
            t.TweenMethod(Callable.From<float>(v => mat.SetShaderParameter("flare", v)), 0f, 1f, 0.6f);
            t.TweenInterval(outcome.Warning != null ? 8.0 : 3.0);
            t.TweenCallback(Callable.From(Lift));
        }
        else Halt(outcome.Refusal ?? string.Join("\n", outcome.Log.TakeLast(4)));
    }

    public void Fail(string message) => Halt(message);

    /// <summary>
    /// The game closed: plain black at once, in the very frame the launcher draws again (no stale or half-drawn frame),
    /// lifted by <see cref="Uncover"/>. Over a curtain that is already up (a trip under way) it does nothing.
    /// </summary>
    public void Cover(Game? from = null)
    {
        if (Visible) return;
        _fade?.Kill();
        TakeFocus();
        _halted = true;
        _card.Visible = false;
        _failBox.Visible = false;
        // The way back reads like the way there: "Returning to the Hub", from the world just left, the bonfire still lit.
        _caption.Text = "RETURNING TO";
        _place.Text = "THE HUB";
        _placeEmblem.Visible = false;
        _placeDetail.Text = from is Game g ? $"from {WorldStyle.For(g).Realm}" : "";
        _placeDetail.Visible = from != null;
        _backdrop.Texture = null;
        ((ShaderMaterial)_flame.Material).SetShaderParameter("flare", 0f);
        SetStatus("", 0);
        _content.Modulate = new Color(1, 1, 1, 0);
        _black.Color = new Color(_black.Color, 1f);
        Visible = true;
        _fade = CreateTween();
        _fade.TweenProperty(_content, "modulate:a", 1f, Accessibility.Seconds(ReturnWordsSeconds)).SetTrans(Tween.TransitionType.Sine);
    }

    /// <summary>Fades a <see cref="Cover"/> away (the words, then the black); <see cref="Closed"/> follows.</summary>
    public void Uncover()
    {
        if (!Visible || _failBox.Visible || _lifting) return;
        _lifting = true;
        _fade?.Kill();
        _fade = CreateTween();
        _fade.TweenProperty(_content, "modulate:a", 0f, Accessibility.Seconds(0.4f));
        _fade.TweenProperty(_black, "color:a", 0f, Accessibility.Seconds(0.9f)).SetTrans(Tween.TransitionType.Sine);
        _fade.TweenCallback(Callable.From(() => { _lifting = false; Visible = false; Closed?.Invoke(); }));
    }

    void Halt(string message)
    {
        _halted = true;
        _card.Visible = false;
        _failBox.Visible = true;
        _failText.Text = message;
        SetStatus("", 0);
        // A halt before the curtain finished coming up: the reason shows at once, over full black.
        if (_content.Modulate.A < 1f || _black.Color.A < 1f)
        {
            _fade?.Kill();
            _fade = CreateTween().SetParallel();
            _fade.TweenProperty(_black, "color:a", 1f, Accessibility.Seconds(0.3f));
            _fade.TweenProperty(_content, "modulate:a", 1f, Accessibility.Seconds(0.3f));
        }
        _back.GrabFocus();
        Halted?.Invoke();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        // B / Esc on a halted journey: the same as Return to the bonfire (A presses the focused button).
        if (Visible && _failBox.Visible && e.IsActionPressed("ui_cancel"))
        {
            AcceptEvent();
            Lift();
        }
    }

    void SetStatus(string text, int lit)
    {
        _status.Text = text.Length == 0 ? "" : text + "…";
        for (int i = 0; i < _embers.Length; i++)
        {
            var target = i < lit ? LauncherTheme.Accent : LauncherTheme.AccentDim with { A = 0.35f };
            if (_embers[i].Color != target) CreateTween().TweenProperty(_embers[i], "color", target, Accessibility.Seconds(0.5f));
        }
    }

    void ShowItem(CurtainItem entry)
    {
        _itemName.Text = entry.Name;
        _itemKind.Text = entry.Kind;
        _itemLore.Text = entry.Lore;
        _icon.Texture = null;
        _icon.Visible = true;
        entry.LoadIcon(_icon);
    }

    async Task UseGameBonfire()
    {
        if (_loadingIcon == null || await _loadingIcon is not { } image || !IsInstanceValid(this)) return;
        _frames = new AtlasTexture { Atlas = ImageTexture.CreateFromImage(image), Region = new Rect2(0, 0, FrameSize, FrameSize) };
        _sprite.Texture = _frames;
        _sprite.Visible = true;
        _flame.Visible = false;
    }

    public override void _Process(double delta)
    {
        // The picture arrives later (a file read or a render): only shrink-to-fit, never stretch a small one up.
        if (_icon.Texture != _iconSizedFor)
        {
            _iconSizedFor = _icon.Texture;
            var size = _iconSizedFor?.GetSize() ?? Vector2.Zero;
            _icon.StretchMode = size.X < IconSide && size.Y < IconSide && size != Vector2.Zero
                ? TextureRect.StretchModeEnum.KeepCentered : TextureRect.StretchModeEnum.KeepAspectCentered;
        }
        if (Visible && _frames != null)
        {
            _frameClock += delta;
            int frame = (int)(_frameClock * FrameRate) % FrameCount;
            _frames.Region = new Rect2(frame % FrameColumns * FrameSize, frame / FrameColumns * FrameSize, FrameSize, FrameSize);
        }
        if (!Visible || _halted || _items.Count < 2) return;
        _itemClock += delta;
        if (_itemClock < ItemSeconds) return;
        _itemClock = 0;
        var t = CreateTween();
        t.TweenProperty(_card, "modulate:a", 0f, Accessibility.Seconds(0.6f));
        t.TweenCallback(Callable.From(() =>
        {
            _itemIndex = (_itemIndex + 1) % _items.Count;
            ShowItem(_items[_itemIndex]);
        }));
        t.TweenProperty(_card, "modulate:a", 1f, Accessibility.Seconds(0.8f));
    }

    bool _lifting;

    void Lift()
    {
        // Twice (a click and B, or a double press): one lift, one Closed.
        if (_lifting) return;
        _lifting = true;
        _fade?.Kill();
        _back.ReleaseFocus();
        _fade = CreateTween();
        _fade.TweenProperty(_content, "modulate:a", 0f, Accessibility.Seconds(0.4f));
        _fade.TweenProperty(_black, "color:a", 0f, Accessibility.Seconds(0.9f)).SetTrans(Tween.TransitionType.Sine);
        _fade.TweenCallback(Callable.From(() => { _lifting = false; _failBox.Visible = false; Visible = false; Closed?.Invoke(); }));
    }

    const string BackdropCode = """
shader_type canvas_item;
void fragment() {
    vec4 c = texture(TEXTURE, UV);
    vec2 d = (UV - vec2(0.5, 0.42)) * vec2(1.1, 1.5);
    float v = smoothstep(0.75, 0.15, length(d));
    float grey = dot(c.rgb, vec3(0.3, 0.55, 0.15));
    COLOR = vec4(mix(vec3(grey), c.rgb, 0.55) * 0.9, 0.26 * v);
}
""";

    // A small bonfire: flame tongues from scrolling noise over a bed of embers, with the coiled sword standing in it.
    const string FlameCode = """
shader_type canvas_item;
uniform vec4 tint : source_color = vec4(1.0, 0.55, 0.22, 1.0);
uniform float flare = 0.0;
uniform sampler2D noise_tex : filter_linear_mipmap, repeat_enable;

void fragment() {
    vec2 uv = UV;
    float y = 1.0 - uv.y;
    float x = (uv.x - 0.5) * 2.0;
    float n1 = texture(noise_tex, vec2(uv.x * 0.9, uv.y * 0.7 + TIME * 0.55)).r;
    float n2 = texture(noise_tex, vec2(uv.x * 1.7 + 0.37, uv.y * 1.3 + TIME * 0.95)).r;
    float n = n1 * 0.65 + n2 * 0.35;
    float h = y / (0.82 + flare * 0.15);
    float width = mix(0.78, 0.04, pow(clamp(h, 0.0, 1.0), 0.8)) * (0.7 + 0.6 * n);
    float sway = (n - 0.5) * 0.55 * h;
    float body = smoothstep(width, width * 0.2, abs(x + sway));
    body *= smoothstep(1.0, 0.3, h + (n - 0.5) * 0.5);
    body *= smoothstep(0.02, 0.12, y);
    vec3 hot = mix(tint.rgb * 0.9, vec3(1.0, 0.93, 0.78), smoothstep(0.4, 1.0, body) * (1.0 - h * 0.7));
    float bed = exp(-pow(x * 1.6, 2.0) - pow((y - 0.07) * 14.0, 2.0)) * (0.6 + 0.4 * n2);
    float glow = exp(-length(vec2(x * 0.9, (y - 0.15) * 1.8)) * 3.0) * (0.3 + 0.25 * flare);
    float blade = step(abs(x + 0.02), 0.03) * step(y, 0.66) * step(0.05, y);
    float hilt = step(abs(x + 0.02), 0.09) * step(abs(y - 0.6), 0.012);
    vec3 col = hot * body * 1.5 + tint.rgb * (glow + bed * 1.2);
    float steel = max(blade, hilt);
    col = mix(col, vec3(0.06, 0.05, 0.04) + tint.rgb * 0.08, steel * 0.9);
    float a = clamp(body + glow + bed + steel * 0.9, 0.0, 1.0);
    COLOR = vec4(col, a);
}
""";
}
