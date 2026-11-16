using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// Unique sortIds for DSR spell ports. 2026-11-05 (DSR kit boots p11-p13, DSCollection docs/research/dsr-attunement.md): the
/// bonfire's Attune Magic list showed only vanilla spells; every hidden spell (all 107 ports, which keep their template's
/// sortId, and exact Soul Arrow copies under new ids) shares its Magic / EquipParamGoods sortId with a vanilla spell, while every
/// listed one has its own. INFERRED: the list is keyed by sortId. A port gets 100000 + (template sortId) × 100 + k (k = its place
/// among the ports of that template, by id): after every vanilla spell (vanilla sortIds are 3001..3307), grouped behind its
/// template (a template sortId of -1, as some vanilla spells have, counts as 0). Vanilla rows are never changed; a port whose sortId is already unique keeps it.
/// </summary>
public static class DsrSortIds
{
    public const int Base = 100000;

    /// <summary>Gives each row in <paramref name="ports"/> (Magic ids) a unique sortId on its Magic and goods row, unless it is
    /// in <paramref name="keep"/>. Returns (id, old, new) for every change.</summary>
    public static List<(int Id, int Old, int New)> Assign(PARAM magic, PARAM goods, IEnumerable<int> ports, ISet<int>? keep = null)
    {
        var portSet = ports.ToHashSet();
        var used = magic.Rows.Concat(goods.Rows).Select(r => I(r, "sortId")).Where(s => s >= 0).ToHashSet();
        // a sortId counts as shared when a row that is not this port (Magic or goods) has it, or it is -1
        int Count(int s) => magic.Rows.Count(r => I(r, "sortId") == s);
        var changes = new List<(int, int, int)>();
        foreach (var g in magic.Rows.Where(r => portSet.Contains(r.ID) && keep?.Contains(r.ID) != true)
                                    .GroupBy(r => I(r, "sortId")).OrderBy(g => g.Key))
        {
            int s = g.Key;
            if (s >= 0 && g.Count() == 1 && Count(s) == 1) continue;   // already unique
            int k = 0;
            foreach (var r in g.OrderBy(r => r.ID))
            {
                int n;
                do { n = Base + Math.Max(s, 0) * 100 + k++; } while (used.Contains(n));
                if (k > 100) throw new InvalidOperationException($"more than 100 ports share template sortId {s}: widen the scheme");
                used.Add(n);
                Set(r, "sortId", n);
                if (goods[r.ID] is { } gr) Set(gr, "sortId", n);
                changes.Add((r.ID, s, n));
            }
        }
        return changes;
    }
}
