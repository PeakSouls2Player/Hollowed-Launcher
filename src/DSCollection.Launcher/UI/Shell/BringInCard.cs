using DSCollection.Core.Model;
using DSCollection.Launcher.Model.OneCharacter;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// "Bring a character into Cross Mode" (Michael, 2026-11-08): every character on the PC that is not the shared one, grouped by
/// world, each with MERGE (its gear, spells and souls go to the shared character) and MAKE SHARED (it becomes the character
/// of all three worlds; the current one waits in Settings > Characters). Each action asks once more inline, saying exactly what will
/// happen, before <see cref="CrossGameConverter"/> runs. Modal like the choose-character card. Opened from Settings >
/// Cross Mode character and from the choose-character card.
/// </summary>
public partial class BringInCard : Control
{
    /// <summary>A character was made shared or merged: the owner re-reads the roster and settings.</summary>
    public event Action<ConvertCandidate, bool>? Done;
    public event Action? Closed;

    public bool ReduceMotion { get; set; }
    /// <summary>Screenshots and automated runs: the list shows, nothing is ever changed.</summary>
    public bool PreviewOnly { get; set; }

    Func<CrossGameConverter>? _make;
    ConvertList? _list;
    Control _panel = null!;
    VBoxContainer _rows = null!;
    Label _sub = null!, _blocked = null!, _status = null!;
    HBoxContainer _confirmRow = null!;
    Label _confirmText = null!;
    Button _confirm = null!, _cancel = null!, _close = null!;
    (ConvertCandidate C, bool Merge)? _pending;
    bool _busy, _closing;
    int _version;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        AddChild(new Scrim(0.82f));
        var center = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(900, 0) };
        _panel = card;
        center.AddChild(card);
        var col = Ui.VBox(8);
        card.AddChild(Ui.Margin(col, 26, 18, 26, 14));

        col.AddChild(Ui.Label("CROSS MODE  ·  YOUR SHARED CHARACTER", "Caption", HorizontalAlignment.Center));
        var heading = new Label { Text = "BRING A CHARACTER IN", HorizontalAlignment = HorizontalAlignment.Center };
        heading.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        heading.AddThemeFontSizeOverride("font_size", 30);
        heading.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        col.AddChild(heading);
        _sub = Ui.Label("", "ItalicLabel", HorizontalAlignment.Center);
        _sub.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _sub.CustomMinimumSize = new Vector2(820, 0);
        col.AddChild(_sub);
        var rule = new CenterContainer();
        rule.AddChild(Ui.Rule(520, jewel: true));
        col.AddChild(rule);

        _blocked = Ui.Label("", "DimLabel", HorizontalAlignment.Center);
        _blocked.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _blocked.AddThemeColorOverride("font_color", LauncherTheme.Danger);
        _blocked.Visible = false;
        col.AddChild(_blocked);

        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 430), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, FollowFocus = true,
        };
        _rows = Ui.VBox(4);
        _rows.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var inner = Ui.Margin(_rows, 0, 2, 12, 2);
        inner.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(inner);
        col.AddChild(scroll);

        _confirmRow = Ui.HBox(14);
        _confirmText = Ui.Label("", "BodyLabel");
        _confirmText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _confirmText.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _confirmText.CustomMinimumSize = new Vector2(560, 0);
        _confirmRow.AddChild(_confirmText);
        _confirm = new Button { Text = "CONFIRM", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _confirm.Pressed += Run;
        _cancel = new Button { Text = "CANCEL", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _cancel.Pressed += CancelPending;
        _confirmRow.AddChild(_confirm);
        _confirmRow.AddChild(_cancel);
        _confirmRow.Visible = false;
        col.AddChild(Ui.Margin(_confirmRow, 0, 6, 0, 0));

        _status = Ui.Label("", "DimLabel", HorizontalAlignment.Center);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _status.CustomMinimumSize = new Vector2(820, 0);
        _status.Visible = false;
        col.AddChild(_status);

        var foot = Ui.HBox(16);
        foot.Alignment = BoxContainer.AlignmentMode.Center;
        _close = new Button { Text = "CLOSE", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        _close.Pressed += Close;
        foot.AddChild(_close);
        col.AddChild(Ui.Margin(foot, 0, 6, 0, 0));
    }

    /// <summary>Opens the card and reads every save's characters in the background (<paramref name="make"/> builds the converter).</summary>
    public void Open(Func<CrossGameConverter> make)
    {
        _make = make;
        Show(null);
        int version = ++_version;
        Task.Run(() => make().Candidates()).ContinueWith(t => Callable.From(() =>
        {
            if (version != _version || !IsInstanceValid(this) || !Visible) return;
            Fill(t.IsCompletedSuccessfully ? t.Result : new ConvertList([], null, null, t.Exception?.GetBaseException().Message ?? "The saves could not be read."));
        }).CallDeferred());
    }

    /// <summary>Opens the card on a ready list (screenshots: DSC_PREVIEW_BRINGIN); nothing can be changed from it.</summary>
    public void OpenPreview(ConvertList list)
    {
        PreviewOnly = true;
        _make = null;
        Show(null);
        Fill(list);
    }

    void Show(string? _)
    {
        _closing = _busy = false;
        _pending = null;
        _confirmRow.Visible = false;
        _status.Visible = false;
        _blocked.Visible = false;
        _rows.QueueFreeChildren();
        _rows.AddChild(Ui.Label("Reading your saves…", "DimLabel", HorizontalAlignment.Center));
        _sub.Text = "";
        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        var tween = CreateTween().SetParallel();
        tween.TweenProperty(this, "modulate:a", 1f, ReduceMotion ? 0.15f : 0.45f).SetTrans(Tween.TransitionType.Sine);
        if (!ReduceMotion)
        {
            _panel.PivotOffset = _panel.Size / 2;
            _panel.Scale = new Vector2(0.97f, 0.97f);
            tween.TweenProperty(_panel, "scale", Vector2.One, 0.5f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
        _close.CallDeferred(Control.MethodName.GrabFocus);
    }

    void Fill(ConvertList list)
    {
        _list = list;
        _rows.QueueFreeChildren();
        string? shared = list.SharedName;
        _sub.Text = shared == null
            ? "Any of your characters can become the one who travels between Lothric, Drangleic and Lordran. They keep their own world and everything they carry."
            : $"Merge gives {shared} another character's gear, spells and souls; {shared} keeps their own level and look. Make Shared lets that character travel instead, and {shared} waits in Options > Characters to switch back to.";
        _blocked.Text = list.Problem ?? list.Blocked ?? "";
        _blocked.Visible = _blocked.Text.Length > 0;
        if (list.Characters.Count == 0)
        {
            _rows.AddChild(Ui.Label(list.Problem != null ? "" : "No other characters were found in your saves.", "DimLabel", HorizontalAlignment.Center));
            _close.GrabFocus();
            return;
        }
        Button? first = null;
        foreach (var group in list.Characters.GroupBy(c => c.Game))
        {
            _rows.AddChild(Ui.Margin(WorldHeader(group.Key), 0, _rows.GetChildCount() == 0 ? 0 : 12, 0, 2));
            foreach (var c in group)
            {
                var (row, button) = Row(c, shared, list.Blocked != null || list.Problem != null);
                _rows.AddChild(row);
                first ??= button;
            }
        }
        (first ?? _close).CallDeferred(Control.MethodName.GrabFocus);
    }

    static Control WorldHeader(Game game)
    {
        var row = Ui.HBox(10);
        if (GameEmblem.For(game) is { } tex)
            row.AddChild(new TextureRect
            {
                Texture = tex, CustomMinimumSize = new Vector2(24, 24), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, SizeFlagsVertical = SizeFlags.ShrinkCenter,
            });
        var title = Ui.Label(WorldStyle.For(game).Title, "SectionTitle");
        title.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(title);
        return row;
    }

    (Control Row, Button? First) Row(ConvertCandidate c, string? shared, bool blocked)
    {
        var box = new PanelContainer { ThemeTypeVariation = "RaisedPanel", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var row = Ui.HBox(14);
        var pad = Ui.Margin(row, 16, 8, 12, 8);
        pad.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        box.AddChild(pad);
        var text = Ui.VBox(0);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.Alignment = BoxContainer.AlignmentMode.Center;
        var name = Ui.Label(c.Name.Length > 0 ? c.Name : "Unnamed", "HeaderSmall");
        name.SetMeta("keep_caps", true);
        name.AddThemeFontSizeOverride("font_size", 21);
        name.AddThemeColorOverride("font_color", c.Problem == null ? LauncherTheme.Bone : LauncherTheme.TextDim);
        text.AddChild(name);
        var bits = new List<string>();
        if (c.ClassName is { Length: > 0 } cls) bits.Add(cls);
        bits.Add($"Soul Level {c.SoulLevel}");
        if (c.PlaySeconds is int t) bits.Add(Roster.PlayTime(t));
        bits.Add(c.Kind == ConvertSaveKind.Classic ? $"Classic, slot {c.MenuPosition}" : $"slot {c.MenuPosition}");
        var detail = Ui.Label(c.Problem ?? string.Join("  ·  ", bits), "DimLabel");
        detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.AddChild(detail);
        row.AddChild(text);

        Button? first = null;
        if (c.Problem == null)
        {
            if (shared != null)
            {
                var merge = Action("MERGE", $"Give {shared} {c.Name}'s gear, spells and souls", blocked);
                merge.Pressed += () => Ask(c, merge: true);
                row.AddChild(merge);
                first = merge;
            }
            var make = Action("MAKE SHARED", $"{c.Name} travels between all three worlds{(shared != null ? $"; {shared} waits in Options > Characters" : "")}", blocked);
            make.Pressed += () => Ask(c, merge: false);
            row.AddChild(make);
            first ??= make;
        }
        return (box, first);
    }

    static Button Action(string label, string tip, bool disabled) => new()
    {
        Text = label, TooltipText = tip, Disabled = disabled, FocusMode = FocusModeEnum.All,
        MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkCenter, CustomMinimumSize = new Vector2(150, 40),
    };

    /// <summary>What the action will do, in one sentence per fact, shown above CONFIRM.</summary>
    public static string Explain(ConvertCandidate c, bool merge, string? shared)
    {
        if (merge)
            return $"Add {c.Name}'s weapons, armour, rings, spells, items and souls to {shared}? {shared} keeps their own level, stats and look. " +
                $"{c.Name}'s keys and world items stay in their own save, and {c.Name} stays there as they are.";
        string replaced = shared != null ? $" {shared} stops travelling and waits in Options > Characters with their slots, so you can switch back." : "";
        return (c.Game, c.Kind) switch
        {
            (Game.Ds3, ConvertSaveKind.Classic) =>
                $"Make {c.Name} your shared character? They are copied with their whole world into the Cross Mode save; the Classic {c.Name} stays as they are.{replaced}",
            (Game.Ds3, _) => $"Make {c.Name} your shared character? They keep their slot and world in Lothric.{replaced}",
            _ => $"Make {c.Name} your shared character? They keep their slot and world in {DSCollection.Launcher.Model.GameInfo.Of(c.Game).Name}, and get a new Lothric slot with their level, souls and gear, starting at the Cemetery of Ash.{replaced}",
        };
    }

    void Ask(ConvertCandidate c, bool merge)
    {
        if (_busy || _closing) return;
        _pending = (c, merge);
        _confirmText.Text = Explain(c, merge, _list?.SharedName);
        _confirm.Text = merge ? "MERGE" : "MAKE SHARED";
        _confirm.Disabled = PreviewOnly;
        _confirmRow.Visible = true;
        _status.Visible = false;
        _confirm.CallDeferred(Control.MethodName.GrabFocus);
    }

    /// <summary>Screenshots: the confirm line for <paramref name="c"/> (the CONFIRM button stays disabled in a preview).</summary>
    public void PreviewAsk(ConvertCandidate c, bool merge) => Ask(c, merge);

    void CancelPending()
    {
        _pending = null;
        _confirmRow.Visible = false;
        _close.GrabFocus();
    }

    void Run()
    {
        if (_busy || _pending is not { } p || _make is not { } make || PreviewOnly) return;
        _busy = true;
        _confirm.Disabled = _cancel.Disabled = true;
        Say(p.Merge ? $"Merging {p.C.Name}…" : $"Bringing {p.C.Name} into Cross Mode…", null);
        Task.Run(() => p.Merge ? make().Merge(p.C) : make().MakeShared(p.C, replace: _list?.SharedName != null)).ContinueWith(t => Callable.From(() =>
        {
            if (!IsInstanceValid(this)) return;
            _busy = false;
            _confirm.Disabled = _cancel.Disabled = false;
            var r = t.IsCompletedSuccessfully ? t.Result : new ConvertOutcome(false, t.Exception?.GetBaseException().Message ?? "Something went wrong; nothing was changed.");
            _confirmRow.Visible = false;
            _pending = null;
            Say(r.Message, r.Ok ? LauncherTheme.Accent : LauncherTheme.Danger);
            if (!r.Ok) { _close.GrabFocus(); return; }
            Done?.Invoke(p.C, p.Merge);
            // The list changed (a new shared character, or the merge raised the revision): read it again under the result.
            int version = ++_version;
            Task.Run(() => make().Candidates()).ContinueWith(t2 => Callable.From(() =>
            {
                if (version != _version || !IsInstanceValid(this) || !Visible || !t2.IsCompletedSuccessfully) return;
                string said = _status.Text;
                Fill(t2.Result);
                Say(said, LauncherTheme.Accent);
            }).CallDeferred());
        }).CallDeferred());
    }

    void Say(string text, Color? color)
    {
        _status.Text = text;
        if (color is { } c) _status.AddThemeColorOverride("font_color", c); else _status.RemoveThemeColorOverride("font_color");
        _status.Visible = true;
    }

    void Close()
    {
        if (_closing || !Visible || _busy) return;
        _closing = true;
        ++_version;
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 0f, ReduceMotion ? 0.1f : 0.25f);
        t.TweenCallback(Callable.From(() =>
        {
            Visible = false;
            Closed?.Invoke();
        }));
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible || _closing || e is InputEventMouse) return;
        if (e.IsActionPressed("ui_cancel"))
        {
            if (_pending != null) CancelPending(); else Close();
            GetViewport().SetInputAsHandled();
        }
    }
}
