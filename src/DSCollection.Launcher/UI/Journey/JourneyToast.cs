using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Journey;

/// <summary>
/// "Achievement" line that drops in at the top centre when a read of the saves earns one, holds for a few
/// seconds and fades. Several in a row queue up. Clicking it opens the Journey page. Other notices (an update found)
/// use the same line with their own caption and click.
/// </summary>
public partial class JourneyToast : Control
{
    readonly Queue<(string Title, string Description, string Caption, Action? Open)> _queue = new();
    bool _showing;

    /// <summary>The player clicked the card.</summary>
    public event Action? Activated;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void Announce(string title, string description) => Announce(title, description, "ACHIEVEMENT", null);

    /// <summary>A notice of another kind: its caption, and what a click opens (null: the Journey page).</summary>
    public void Announce(string title, string description, string caption, Action? open)
    {
        _queue.Enqueue((title, description, caption, open));
        if (!_showing) Next();
    }

    void Next()
    {
        if (!_queue.TryDequeue(out var item)) { _showing = false; return; }
        _showing = true;
        // A first read of a long-played save can earn a dozen at once: one card for the lot, not a minute of cards.
        if (item.Open == null && _queue.Count(q => q.Open == null) >= 2)
        {
            var rest = new List<string> { item.Title };
            var others = new List<(string, string, string, Action?)>();
            while (_queue.TryDequeue(out var more))
                if (more.Open == null) rest.Add(more.Title); else others.Add(more);
            foreach (var o in others) _queue.Enqueue(o);
            item = ($"{rest.Count} achievements", string.Join("  ·  ", rest.Take(3)) + (rest.Count > 3 ? $"  ·  and {rest.Count - 3} more" : ""), item.Caption, null);
        }

        // One slim line, top centre under the top bar: the strip pages leave free, so no button is ever covered.
        var card = new PanelContainer { ThemeTypeVariation = "CardFelled", MouseDefaultCursorShape = CursorShape.PointingHand };
        var row = Ui.HBox(12);
        card.AddChild(row);
        row.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(14, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        var caption = Ui.Label(item.Caption, "Caption");
        caption.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(caption);
        var title = Ui.Label(item.Title, "HeaderMedium");
        title.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        row.AddChild(title);
        if (item.Description.Length > 0)
        {
            string text = item.Description.Length > 64 ? item.Description[..61].TrimEnd() + "…" : item.Description;
            var desc = Ui.Label(text, "DimLabel");
            desc.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            row.AddChild(desc);
        }
        card.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) { if (item.Open != null) item.Open(); else Activated?.Invoke(); Dismiss(card); }
        };
        AddChild(card);

        // Placed once its size is known: centred, dropping 16 px into place as it fades in.
        card.Modulate = new Color(1, 1, 1, 0);
        Callable.From(() =>
        {
            var size = card.GetCombinedMinimumSize();
            card.Size = size;
            var rest = new Vector2((Size.X - size.X) / 2, 112);
            card.Position = rest - new Vector2(0, Accessibility.Distance(16));
            var t = card.CreateTween().SetParallel();
            t.TweenProperty(card, "modulate:a", 1f, Accessibility.Seconds(0.4f)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            t.TweenProperty(card, "position:y", rest.Y, Accessibility.Seconds(0.5f)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            GetTree().CreateTimer(5.0).Timeout += () => Dismiss(card);
        }).CallDeferred();
    }

    void Dismiss(PanelContainer card)
    {
        if (!IsInstanceValid(card) || card.IsQueuedForDeletion() || card.HasMeta("leaving")) return;
        card.SetMeta("leaving", true);
        var t = card.CreateTween();
        t.TweenProperty(card, "modulate:a", 0f, Accessibility.Seconds(0.35f));
        t.TweenCallback(Callable.From(() => { card.QueueFree(); Next(); }));
    }
}
