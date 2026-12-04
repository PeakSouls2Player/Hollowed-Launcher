using DSCollection.Launcher.Model.Inventory;
using Godot;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// DSC_ICON_AUDIT=&lt;tsv path&gt; (automated runs): once every world's inventory and item data are read, asks for the icon
/// of every item the character carries (all worlds, all categories, not only the tiles in view) and writes one line per
/// item: world, category, name, item id, icon id, and where its picture came from (game = the game's own icon,
/// 3d = the rendered fallback, none = a tile that would show only its name). Rewritten every few seconds until all answered.
/// </summary>
public partial class InventoryBrowser
{
    string? _auditPath = DevHooks.Enabled ? System.Environment.GetEnvironmentVariable("DSC_ICON_AUDIT") is { Length: > 0 } p ? p : null : null;
    List<(OwnedItem Item, int IconId)>? _audit;
    readonly Dictionary<int, string> _auditResult = new();
    double _auditWrite;

    public override void _Process(double delta) => PollIconAudit(delta);

    void PollIconAudit(double delta)
    {
        if (_auditPath == null) return;
        if (_audit == null)
        {
            if (_roster.Home == null || _byGame.Count < Worlds.Length || Worlds.Any(InventoryData.Loading)) return;
            _audit = _byGame.Values.SelectMany(g => g.Items).Select(i => (i, InventoryData.ReadyFor(i.HeldIn)?.IconId(i.Item.Category, i.Item.Id) ?? -1)).ToList();
            GD.Print($"DSC_ICON_AUDIT: {_audit.Count} items");
            for (int n = 0; n < _audit.Count; n++)
            {
                int index = n;
                InventoryData.Icon(_audit[n].Item.HeldIn, _audit[n].Item.Item, tex =>
                {
                    string src = tex.ResourceName is { Length: > 0 } r ? r : "?";
                    // A later, better icon replaces a fallback; never the other way round.
                    if (!_auditResult.TryGetValue(index, out var had) || !had.StartsWith("game", StringComparison.Ordinal)) _auditResult[index] = src;
                });
            }
        }
        _auditWrite -= delta;
        if (_auditWrite > 0) return;
        _auditWrite = 3;
        var lines = new List<string> { "world\tcategory\torigin\tname\tid\ticonId\tsource" };
        for (int n = 0; n < _audit.Count; n++)
        {
            var (i, icon) = _audit[n];
            lines.Add($"{i.HeldIn}\t{i.Category}\t{i.Origin}\t{i.Name}\t{i.Item.Id}\t{icon}\t{_auditResult.GetValueOrDefault(n, "none")}");
        }
        try { File.WriteAllLines(_auditPath, lines); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"DSC_ICON_AUDIT: {ex.Message}"); }
    }
}
