using SoulsFormats;

namespace GearPort;

/// <summary>Item text from a game's msgbnd files: FMG id → entry id → text (first non-empty wins across files).</summary>
public sealed class ItemText
{
    readonly Dictionary<int, Dictionary<int, string>> fmgs = new();

    public static ItemText FromBinders(params string[] msgbnds)
    {
        var t = new ItemText();
        foreach (string path in msgbnds)
        {
            IBinder b = BND4.IsRead(path, out BND4 b4) ? b4 : BND3.Read(path);
            foreach (var f in b.Files)
            {
                var fmg = FMG.Read(f.Bytes);
                var d = t.fmgs.TryGetValue(f.ID, out var x) ? x : t.fmgs[f.ID] = new();
                foreach (var e in fmg.Entries) if (!string.IsNullOrWhiteSpace(e.Text)) d.TryAdd(e.ID, e.Text.Trim());
            }
        }
        return t;
    }

    public string Get(int fmg, int id) => fmgs.TryGetValue(fmg, out var d) && d.TryGetValue(id, out var s) ? s : "";

    /// <summary>DS3 base FMG → its Ashes of Ariandel and Ringed City FMGs. OBSERVED in item_dlc2.msgbnd: Frozen Weapon is
    /// 210/214, Projected Heal 250/254; the dlc FMGs skip the weapon and armor descriptions (no 218/219, 258/259).</summary>
    static readonly Dictionary<int, int[]> Ds3Dlc = new()
    {
        [10] = [210, 250], [11] = [211, 251], [12] = [212, 252], [13] = [213, 253], [14] = [214, 254],
        [20] = [217, 257], [23] = [220, 260], [24] = [221, 261], [25] = [222, 262], [26] = [223, 263],
        [27] = [224, 264], [28] = [225, 265], [29] = [226, 266],
    };

    /// <summary>As <see cref="Get"/>, then the DS3 DLC FMGs of the same kind (spells and goods added by the DLCs).</summary>
    public string GetDs3(int fmg, int id)
    {
        string s = Get(fmg, id);
        if (s != "" || !Ds3Dlc.TryGetValue(fmg, out var dlc)) return s;
        foreach (int f in dlc) if ((s = Get(f, id)) != "") return s;
        return "";
    }

    /// <summary>True when the DS3 entry's text is only in a DLC FMG (ports keep those after the base game's, so their ids
    /// do not move the ids already given out).</summary>
    public bool IsDs3Dlc(int fmg, int id) => Get(fmg, id) == "" && GetDs3(fmg, id) != "";
}
