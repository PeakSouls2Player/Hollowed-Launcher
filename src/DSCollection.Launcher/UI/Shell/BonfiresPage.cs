using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Placeholder for the bonfire browser: every bonfire the character has lit across the three worlds, filtered by
/// difficulty tier against the character's own tier, and travel straight to one. The tier data comes from the
/// difficulty-balancing work; the warp needs the boot DLL to set the spawn bonfire. Until then this page says so.
/// </summary>
public partial class BonfiresPage : Control
{
    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(10);
        var margin = Ui.Margin(col, 96, 36, 96, 36);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);
        col.AddChild(Ui.Label("TRAVEL BY BONFIRE", "Caption"));
        col.AddChild(Ui.Label("Bonfires", "TitleLabel"));
        var note = Ui.Label("Every bonfire you have lit in Lordran, Drangleic and Lothric, sorted by how dangerous the area is for your character, with travel straight to it. Arrives with the difficulty tiers.", "ItalicLabel");
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        note.CustomMinimumSize = new Vector2(760, 0);
        col.AddChild(note);
        col.AddChild(Ui.Margin(Ui.Rule(600), 0, 10, 0, 10));
        var row = Ui.HBox(16);
        foreach (var style in WorldStyle.All)
        {
            var card = new PanelContainer { ThemeTypeVariation = "CardDim", CustomMinimumSize = new Vector2(320, 140) };
            var box = Ui.VBox(4);
            card.AddChild(box);
            box.AddChild(Ui.Label(style.Realm.ToUpperInvariant(), "Caption"));
            box.AddChild(Ui.Label(style.Title, "HeaderMedium"));
            box.AddChild(Ui.Label("Bonfires appear here once the tiers are in.", "DimLabel"));
            row.AddChild(card);
        }
        col.AddChild(row);
    }
}
