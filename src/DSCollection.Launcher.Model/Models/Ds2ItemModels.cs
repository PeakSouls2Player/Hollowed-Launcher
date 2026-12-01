using DSCollection.Core.Games.Ds2;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// A DS2 item's own part model (the Codex's and the Inventory's 3D views): read from the regulations the game loads
/// (the Collection's live DS2 pack first: ItemParam -> WeaponParam.weaponModelId / ArmorParam.modelId), then
/// data/codex/ds2-item-models.tsv (vanilla DS2 only, a dump of SotFS's params) for anything they lack.
/// <para>2026-11-18: the table alone listed vanilla items, so the ported ones (DS1 gear: Eastern Leggings 24028103, Dragon
/// Greatsword 7354000, Greatshield of Artorias 18507000; DS3 gear from GearPort: Storyteller's Staff 9145000) fell back to
/// a DS3 name match and never showed their own DS2 models.</para>
/// </summary>
public sealed class Ds2ItemModels
{
    readonly Dictionary<int, Ds2ItemModel> _models = new();

    /// <summary>The tables in order (the first that has an id wins), then the tsv's rows.</summary>
    public Ds2ItemModels(IEnumerable<IReadOnlyDictionary<int, Ds2ItemModel>> tables, string? tsv)
    {
        foreach (var table in tables)
            foreach (var (id, m) in table)
                if (m.Model > 0) _models.TryAdd(id, m);
        FromParams = _models.Count;
        if (tsv == null || !File.Exists(tsv)) return;
        // category, item_id, model, slot, name; comments (#) and the header skipped.
        foreach (var line in File.ReadLines(tsv))
        {
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("category")) continue;
            var f = line.Split('\t');
            if (f.Length >= 4 && int.TryParse(f[1], out int id) && int.TryParse(f[2], out int model) && model > 0)
                _models.TryAdd(id, new Ds2ItemModel(model, f[3]));
        }
    }

    /// <summary>
    /// The tables of the given regulations (each read with data/ref/paramdefs/DS2S; ones that do not read are skipped),
    /// then the tsv.
    /// </summary>
    public static Ds2ItemModels Read(IEnumerable<string> regulations, string? paramdefDir, string? tsv) =>
        new(regulations.Select(r => Ds2ParamTables.Load(r, paramdefDir)?.Models).OfType<IReadOnlyDictionary<int, Ds2ItemModel>>(), tsv);

    /// <summary>How many items came from the regulations (the rest from the tsv).</summary>
    public int FromParams { get; }

    public int Count => _models.Count;

    /// <summary>The item's own part, or null when neither the regulations nor the tsv give it one.</summary>
    public Ds2ItemModel? Of(int itemId) => _models.TryGetValue(itemId, out var m) ? m : null;
}
