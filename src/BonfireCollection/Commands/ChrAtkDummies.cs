using System.Numerics;
using Lordran.Tools.Commands;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// chr-atk-dummies cNNNN [--donor c1100]: the dummy points DS3 attacks and effects are placed on, added to a converted
/// character's FLVER. An attack's hit spheres sit on dummy-poly IDs (AtkParam DmyPoly, `atk-dummies`): c1100's
/// behaviour variation 11000 uses 1, 10, 11, 14, 15, 30, 51, 310/311, 330/331 (weapon blade points, fists, feet); DS2
/// models carry their own numbering (1-9, 100+, 220, 249, 255), so the DS2 enemies swung through the player. Every donor
/// dummy whose ID the character lacks is copied onto the bone of the same name (DS3-only bones -> their nearest:
/// R_Weapon -> R_Hand ...), at the same offset from that bone as on the donor (bind-pose translation).
/// </summary>
public static class ChrAtkDummies
{
    static readonly Dictionary<string, string> Nearest = new(StringComparer.OrdinalIgnoreCase)
    {
        ["R_Weapon"] = "R_Hand", ["L_Weapon"] = "L_Hand", ["RootPos"] = "Pelvis", ["RootRotY"] = "Pelvis", ["RootRotXZ"] = "Pelvis",
        ["Spine2"] = "Spine1", ["Master"] = "Pelvis",
    };

    public static int Run(string[] args)
    {
        string chr = args[1], donor = "c1100";
        for (int i = 2; i < args.Length; i++) if (args[i] == "--donor") donor = args[++i];
        string path = Path.Combine(Program.BuildDir, "chr", chr, $"{chr}.chrbnd.dcx");
        var bnd = BND4.Read(path);
        var file = bnd.Files.First(f => f.ID == 200);
        var fl = FLVER2.Read(file.Bytes);
        var d = FLVER2.Read(BND4.Read(Path.Combine(Program.DataDir, "chr", $"{donor}.chrbnd.dcx")).Files.First(f => f.ID == 200).Bytes);
        var wOurs = ChrCompare.World(fl); var wDonor = ChrCompare.World(d);
        var byName = fl.Nodes.Select((n, i) => (n.Name, i)).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase);
        int Ours(int donorBone)
        {
            if (donorBone < 0 || donorBone >= d.Nodes.Count) return -1;
            string n = d.Nodes[donorBone].Name;
            if (byName.TryGetValue(n, out int i)) return i;
            if (Nearest.TryGetValue(n, out var near) && byName.TryGetValue(near, out i)) return i;
            for (int p = d.Nodes[donorBone].ParentIndex; p >= 0; p = d.Nodes[p].ParentIndex) if (byName.TryGetValue(d.Nodes[p].Name, out i)) return i;
            return 0;
        }
        var have = fl.Dummies.Select(x => x.ReferenceID).ToHashSet();
        int added = 0;
        foreach (var dd in d.Dummies.Where(x => !have.Contains(x.ReferenceID)))
        {
            int attach = Ours(dd.AttachBoneIndex), parent = Ours(dd.ParentBoneIndex);
            int dBone = dd.AttachBoneIndex >= 0 ? dd.AttachBoneIndex : Math.Max(0, (int)dd.ParentBoneIndex);
            int oBone = attach >= 0 ? attach : Math.Max(0, parent);
            var offset = dd.Position - wDonor[dBone].Translation;
            fl.Dummies.Add(new FLVER.Dummy
            {
                ReferenceID = dd.ReferenceID, Position = wOurs[oBone].Translation + offset, Forward = dd.Forward, Upward = dd.Upward,
                UseUpwardVector = dd.UseUpwardVector, Color = dd.Color, ParentBoneIndex = (short)Math.Max(-1, (int)parent), AttachBoneIndex = (short)attach,
                Flag1 = dd.Flag1, Unk30 = dd.Unk30, Unk34 = dd.Unk34,
            });
            added++;
        }
        file.Bytes = fl.Write();
        bnd.Write(path);
        Console.WriteLine($"{chr}: {added} dummy points from {donor} added (attack hit points, effect points) -> {path}");
        return 0;
    }
}
