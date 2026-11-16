using System.Globalization;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI.Dev;

/// <summary>
/// Automated runs only: DSC_ITEM_SWEEP=&lt;tsv&gt; puts each listed loadout on a stage of its own, one after another, and
/// saves stage-only PNGs (face on, three-quarter, and close on the item) to DSC_ITEM_SWEEP_OUT, then writes
/// DSC_ITEM_SWEEP_DONE (a summary of each build's notes) and quits. For checking every item of every game in the
/// character preview without a person at the screen. Never writes a save.
/// </summary>
/// <remarks>
/// Lines: tag, item game (ds3|ds2|dsr), body (ds3|ds2|dsr), focus role (RightWeapon, LeftWeapon, Head, Chest, Hands,
/// Legs or empty), then the ids of right hand, left hand, head, chest, hands, legs (empty = none), then the item name.
/// Lines starting with # are skipped.
/// </remarks>
public partial class ItemSweep : CanvasLayer
{
    public static bool Wanted => DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_ITEM_SWEEP") is { Length: > 0 };

    CharacterView _view = null!;

    public override void _Ready()
    {
        Layer = 100;
        var back = new ColorRect { Color = new Color(0.32f, 0.31f, 0.30f) };
        back.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(back);
        _view = new CharacterView { ShowHint = false, Position = Vector2.Zero, Size = new Vector2(560, 760) };
        AddChild(_view);
        _view.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
        _view.Size = new Vector2(560, 760);
        Run();
    }

    static Game GameOf(string s) => s.ToLowerInvariant() switch { "ds2" => Game.Ds2, "dsr" or "ds1" => Game.Dsr, _ => Game.Ds3 };

    async void Run()
    {
        string list = System.Environment.GetEnvironmentVariable("DSC_ITEM_SWEEP")!;
        string outDir = System.Environment.GetEnvironmentVariable("DSC_ITEM_SWEEP_OUT") ?? Path.Combine(Path.GetDirectoryName(list) ?? ".", "sweep-shots");
        string done = System.Environment.GetEnvironmentVariable("DSC_ITEM_SWEEP_DONE") ?? Path.Combine(outDir, "done.tsv");
        Directory.CreateDirectory(outDir);
        var report = new List<string>();
        await CharacterAssets.Assembler;
        _view.ApplyMood(new Color(1f, 0.96f, 0.9f), new Color(0.85f, 0.88f, 1f), new Color(0.55f, 0.53f, 0.5f), 1f, 0.01f);
        await Frames(10);
        foreach (var line in File.ReadLines(list))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var c = line.Split('\t');
            if (c.Length < 10) continue;
            string tag = c[0], focus = c[3];
            var game = GameOf(c[1]);
            var body = GameOf(c[2]);
            int? Id(int i) => int.TryParse(c[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0 ? v : null;
            string name = c.Length > 10 ? c[10] : "";
            var held = new List<InventoryItem>();
            InventoryItem? Item(ItemCategory cat, int? id) => id is int v ? new InventoryItem(cat, v, 1, Name: name.Length > 0 ? name : null) : null;
            foreach (var it in new[] { Item(ItemCategory.Weapon, Id(4)), Item(ItemCategory.Weapon, Id(5)), Item(ItemCategory.Armor, Id(6)),
                         Item(ItemCategory.Armor, Id(7)), Item(ItemCategory.Armor, Id(8)), Item(ItemCategory.Armor, Id(9)) })
                if (it != null) held.Add(it);
            var character = new GameCharacter
            {
                Game = game, Slot = 0, Name = "SWEEP", SoulLevel = 1, Stats = [], Inventory = held,
                Equipped = new Loadout([Id(4), null, null], [Id(5), null, null], Id(6), Id(7), Id(8), Id(9), [null, null, null, null], []),
            };
            string notes;
            try
            {
                var draft = new LoadoutDraft(character, CharacterAssets.Rules);
                var built = await Task.Run(async () =>
                {
                    var b = await CharacterAssets.AssembleAsync(draft, null, body);
                    if (b != null) CharacterAssets.PrepareTextures(b);
                    return b;
                });
                if (built == null) { report.Add($"{tag}\tNOT BUILT\t"); continue; }
                // Empty the stage first and let the old parts go, so the new ones keep their role names.
                _view.ShowMannequin("");
                await Frames(2);
                _view.ShowCharacter(built);
                await Frames(3);
                notes = string.Join(" | ", built.Notes);
                string parts = string.Join(",", built.Parts.Where(p => p.Role is "RightWeapon" or "LeftWeapon" or "Head" or "Chest" or "Hands" or "Legs").Select(p => $"{p.Role}={p.Model.Name}"));
                report.Add($"{tag}\t{notes}\t{parts}");
                // Face on and three-quarter, the whole figure.
                var whole = new System.Numerics.Vector3(0, 1.0f, 0);
                await Shot(Path.Combine(outDir, $"{tag}-a.png"), whole, 3.3f, 0);
                await Shot(Path.Combine(outDir, $"{tag}-b.png"), whole, 3.3f, focus == "LeftWeapon" ? -55 : 55);
                // Close on the item.
                if (focus.Length > 0 && _view.SweepBounds(focus) is { } box)
                {
                    var mid = box.GetCenter();
                    float size = Mathf.Max(box.Size.X, Mathf.Max(box.Size.Y, box.Size.Z));
                    float yaw = focus switch { "RightWeapon" => 35, "LeftWeapon" => -35, _ => 20 };
                    await Shot(Path.Combine(outDir, $"{tag}-c.png"), new(mid.X, mid.Y, mid.Z), Mathf.Clamp(size * 1.9f + 0.4f, 0.7f, 4.5f), yaw);
                    // The left forearm from behind and outside: whether the arm goes through a shield's straps and grip.
                    if (focus == "LeftWeapon")
                        await Shot(Path.Combine(outDir, $"{tag}-d.png"), new(mid.X, mid.Y, mid.Z), Mathf.Clamp(size * 1.6f + 0.3f, 0.6f, 3.5f), -150);
                }
                else if (focus.Length > 0) report[^1] += "\tFOCUS PART NOT SHOWN";
            }
            catch (Exception ex) { report.Add($"{tag}\tERROR {ex.GetType().Name}: {ex.Message.Replace('\t', ' ').Replace('\n', ' ')}\t"); }
        }
        File.WriteAllLines(done, report);
        GetTree().Quit();
    }

    async Task Shot(string path, System.Numerics.Vector3 focus, float distance, float yaw)
    {
        _view.SweepCamera(focus, distance, yaw);
        await Frames(4);
        _view.SaveStage(path);
    }

    async Task Frames(int n)
    {
        for (int i = 0; i < n; i++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    }
}
