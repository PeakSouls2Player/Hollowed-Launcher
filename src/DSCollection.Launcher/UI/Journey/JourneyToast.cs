using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Journey;

/// <summary>
/// "Achievement earned" card that rises in the bottom-right corner when a read of the saves earns one, holds for a few
/// seconds and fades. Several in a row queue up. Clicking it opens the Journey page.
/// </summary>
public partial class JourneyToast : Control
{
    readonly Queue<(string Title, string Description)> _queue = new();
    bool _showing;

    /// <summary>The player clicked the card.</summary>
    public event Action? Activated;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void Announce(string title, string description)
    {
        _queue.Enqueue((title, description));
        if (!_showing) Next();
    }

    void Next()
    {
        if (!_queue.TryDequeue(out var item)) { _showing = false; return; }
        _showing = true;
        // A first read of a long-played save can earn a dozen at once: one card for the lot, not a minute of cards.
        if (_queue.Count >= 2)
        {
            var rest = new List<string> { item.Title };
            while (_queue.TryDequeue(out var more)) rest.Add(more.Title);
            item = ($"{rest.Count} achievements", string.Join("  ·  ", rest.Take(3)) + (rest.Count > 3 ? $"  ·  and {rest.Count - 3} more" : ""));
        }

        var card = new PanelContainer { ThemeTypeVariation = "CardFelled", CustomMinimumSize = new Vector2(380, 0), MouseDefaultCursorShape = CursorShape.PointingHand };
        var row = Ui.HBox(14);
        card.AddChild(row);
        row.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(18, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        var col = Ui.VBox(2);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        col.AddChild(Ui.Label("ACHIEVEMENT EARNED", "Caption"));
        var title = Ui.Label(item.Title, "HeaderMedium");
        title.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        col.AddChild(title);
        var desc = Ui.Label(item.Description, "DimLabel");
        desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        desc.CustomMinimumSize = new Vector2(300, 0);
        col.AddChild(desc);
        row.AddChild(col);
        card.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) { Activated?.Invoke(); Dismiss(card); }
        };
        AddChild(card);

        // Placed once its size is known: bottom-right, rising 24 px as it fades in.
        card.Modulate = new Color(1, 1, 1, 0);
        Callable.From(() =>
        {
            var size = card.GetCombinedMinimumSize();
            card.Size = size;
            var rest = new Vector2(Size.X - size.X - 32, Size.Y - size.Y - 64);
            card.Position = rest + new Vector2(0, Accessibility.Distance(24));
            var t = card.CreateTween().SetParallel();
            t.TweenProperty(card, "modulate:a", 1f, Accessibility.Seconds(0.45f)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            t.TweenProperty(card, "position:y", rest.Y, Accessibility.Seconds(0.55f)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            GetTree().CreateTimer(5.5).Timeout += () => Dismiss(card);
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
