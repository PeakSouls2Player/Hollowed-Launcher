using DSCollection.Launcher.Model.OneCharacter;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Settings > Characters: every shared character this launcher keeps (<see cref="SavedCharacters"/>), the one in play
/// first, each other with Switch. Switching keeps each character's own slots in the games' saves.
/// </summary>
public partial class SettingsPage
{
    /// <summary>The characters set aside next to the one in play. Set by the root before the page is added (null: no section).</summary>
    public SavedCharacters? Characters { get; set; }

    /// <summary>Switch to the saved character with this id. The root does the switch (it knows whether a game runs) and answers
    /// with <see cref="CharacterSwitched"/>.</summary>
    public event Action<string>? CharacterSwitchRequested;

    VBoxContainer? _charactersList;
    Label? _charactersStatus;

    void CharactersSection(VBoxContainer column)
    {
        if (Characters == null) return;
        var box = Section(column, "Characters");
        var note = Ui.Label("Your shared characters. The one at the top is the one you play; switch to another any time no game is running. Each keeps its own slot in every game's save.", "DimLabel");
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(note);
        _charactersList = Ui.VBox(8);
        box.AddChild(_charactersList);
        _charactersStatus = Ui.Label("", "DimLabel");
        _charactersStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _charactersStatus.Visible = false;
        box.AddChild(_charactersStatus);
        // The list is read each time the page comes into view; a page built hidden (every start) need not read it now
        // too (each saved character's file, ~0.1 s of the launcher's start).
        if (IsVisibleInTree()) RefreshCharacters();
        VisibilityChanged += () => { if (IsVisibleInTree()) RefreshCharacters(); };
    }

    /// <summary>The root's answer to <see cref="CharacterSwitchRequested"/>: the list is read again and the message shown.</summary>
    public void CharacterSwitched(bool ok, string message)
    {
        RefreshCharacters();
        if (_charactersStatus == null) return;
        _charactersStatus.Text = message;
        _charactersStatus.ThemeTypeVariation = ok ? "DimLabel" : "BodyLabel";
        _charactersStatus.Visible = message.Length > 0;
    }

    void RefreshCharacters()
    {
        if (_charactersList == null || Characters == null) return;
        foreach (var c in _charactersList.GetChildren()) { _charactersList.RemoveChild(c); c.QueueFree(); }
        IReadOnlyList<SavedCharacter> list;
        try { list = Characters.List(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { list = []; }
        if (list.Count == 0)
        {
            _charactersList.AddChild(Ui.Label("No character yet.", "DimLabel"));
            return;
        }
        foreach (var c in list)
        {
            var row = Ui.HBox(12);
            var text = Ui.VBox(0);
            text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            text.AddChild(Ui.Label(c.Name, "HeaderSmall"));
            string detail = string.Join(" · ", new[]
            {
                c.ClassName,
                c.Ds3Slot is int s ? $"DS3 slot {s + 1}" : null,
                $"{c.Items:N0} items",
            }.Where(x => x != null));
            text.AddChild(Ui.Label(detail, "DimLabel"));
            row.AddChild(text);
            if (c.Active)
            {
                var playing = Ui.Label("PLAYING", "Caption", HorizontalAlignment.Right);
                playing.SizeFlagsVertical = SizeFlags.ShrinkCenter;
                row.AddChild(playing);
            }
            else
            {
                string id = c.Id;
                var b = new Button { Text = "Switch", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkCenter, Disabled = InGame };
                b.AddThemeFontSizeOverride("font_size", 15);
                b.TooltipText = InGame ? "Close the game first." : $"Play {c.Name}. Your current character is kept here and you can switch back.";
                b.Pressed += () => CharacterSwitchRequested?.Invoke(id);
                row.AddChild(b);
            }
            _charactersList.AddChild(row);
        }
    }
}
