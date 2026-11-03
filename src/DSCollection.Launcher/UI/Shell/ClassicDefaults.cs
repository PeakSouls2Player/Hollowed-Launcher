using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Saves;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Classic Mode's default character for each game: which character in that game's own save the launcher treats as
/// "the" character there (Home, Equipment, Inventory, Covenants, Journey, the planner and the top bar all follow it).
/// One row per game: its emblem, its name and a picker of the save's characters. Reads the saves off the main thread;
/// writes nothing but the choice (ui.json ClassicSlots, through <see cref="Chosen"/>).
/// </summary>
public partial class ClassicDefaults : VBoxContainer
{
    /// <summary>A game's default changed: the slot of the chosen character.</summary>
    public event Action<Game, int>? Chosen;

    readonly Func<Game, string?> _saveOf;
    readonly Func<Game, int?> _slotOf;
    readonly Dictionary<Game, (OptionButton Picker, Label Note)> _rows = new();
    readonly Dictionary<Game, IReadOnlyList<LoadedCharacter>> _characters = new();
    int _version;

    public ClassicDefaults(Func<Game, string?> saveOf, Func<Game, int?> slotOf)
    {
        _saveOf = saveOf;
        _slotOf = slotOf;
        AddThemeConstantOverride("separation", 10);
        foreach (var style in WorldStyle.All) AddRow(style.Game);
    }

    void AddRow(Game game)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        if (GameEmblem.For(game) is { } tex)
            row.AddChild(new TextureRect
            {
                Texture = tex, CustomMinimumSize = new Vector2(26, 26), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, SizeFlagsVertical = SizeFlags.ShrinkCenter,
            });
        var name = Ui.Label(ModeStyle.Short(game), "BodyLabel");
        name.CustomMinimumSize = new Vector2(44, 0);
        name.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(name);
        var picker = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = $"The {ModeStyle.Short(game)} character every page shows in Classic Mode",
        };
        picker.ItemSelected += i =>
        {
            if (_characters.TryGetValue(game, out var list) && i >= 0 && i < list.Count) Chosen?.Invoke(game, list[(int)i].Character.Slot);
        };
        row.AddChild(picker);
        AddChild(row);
        var note = Ui.Label("", "DimLabel");
        // Wraps, so a long note never widens the Settings column past the screen (large text sizes).
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        note.Visible = false;
        AddChild(Ui.Margin(note, 82, -6, 0, 0));
        _rows[game] = (picker, note);
    }

    /// <summary>Reads the three saves again (in the background) and fills the pickers.</summary>
    public void Refresh()
    {
        int version = ++_version;
        foreach (var (picker, note) in _rows.Values)
        {
            picker.Clear();
            picker.AddItem("Reading the save…");
            picker.Disabled = true;
            note.Visible = false;
        }
        Task.Run(() => WorldStyle.All.Select(s => (s.Game, Read(s.Game))).ToList()).ContinueWith(t => Callable.From(() =>
        {
            if (version != _version || !IsInstanceValid(this) || !t.IsCompletedSuccessfully) return;
            foreach (var (game, (list, problem)) in t.Result) Fill(game, list, problem);
        }).CallDeferred());
    }

    (IReadOnlyList<LoadedCharacter>, string?) Read(Game game)
    {
        try
        {
            if (_saveOf(game) is not { } path) return ([], $"No {ModeStyle.Short(game)} save of its own yet: its first Classic journey makes one.");
            var result = new CharacterLoader().Load(game, path);
            return (result.Characters, result.Characters.Count == 0 ? result.Errors.FirstOrDefault() ?? "No characters in the save." : null);
        }
        catch (Exception ex) { return ([], ex.Message); }
    }

    void Fill(Game game, IReadOnlyList<LoadedCharacter> list, string? problem)
    {
        var (picker, note) = _rows[game];
        _characters[game] = list;
        picker.Clear();
        foreach (var c in list) picker.AddItem($"{c.Character.Name}  ·  Soul Level {c.Character.SoulLevel}  ·  slot {c.MenuPosition}");
        picker.Disabled = list.Count < 2;
        if (list.Count == 0) picker.AddItem("No character");
        else
        {
            int wanted = _slotOf(game) is int slot ? Math.Max(0, list.ToList().FindIndex(c => c.Character.Slot == slot)) : 0;
            picker.Select(wanted);
        }
        note.Text = problem ?? "";
        note.Visible = problem != null;
    }
}
