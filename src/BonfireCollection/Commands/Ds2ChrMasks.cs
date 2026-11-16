using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-chr-masks cNNNN: a DS2 enemy's variant parts behind DS3 display masks. DS2 keeps every weapon and outfit
/// variant of an enemy in one model and shows a subset per spawn: weapons by culling id (EnemyEquipWeaponParam
/// cullingId00/01; the weapon meshes - material WP*/SD*, skinned to R_Weapon/L_Weapon/Bow bones - are culling ids 20, 21,
/// ... in model order: Hollow Infantry WP1, WP2, knife WP_1010, bow WP_4200, shield "SD cull24" = 20-24), outfit
/// variants by material name (色N colour, 鞄N bag). Converted as they were, every Hollow held every weapon and wore
/// every outfit at once. DS3 hides a mesh whose material name starts "#NN#" unless the character's NpcParam
/// modelDispMaskNN is set: weapon culling id c -> mask c - 10 (10-21), outfit variants -> masks 24-31 (off: the plain
/// outfit shows). Writes Rules\ds2-chr-masks.tsv (chr, culling id, mask) for ds2-spawns.
/// </summary>
public static class Ds2ChrMasks
{
    public static int Run(string[] args)
    {
        string chr = args[1];
        // chr is the DS2 ID (DS2 model, Rules\ds2-chr-masks.tsv rows: ds2-spawns looks them up by DS2 model). The build
        // stages under it (build-ds2-npc.cmd); after ds2-chr-ids the character lives under its DS3 ID (Rules\ds2-chr-ids.tsv).
        string path = Path.Combine(Program.BuildDir, "chr", chr, $"{chr}.chrbnd.dcx");
        if (!File.Exists(path)) { string ds3 = Ds2ChrIds.ToDs3(chr); path = Path.Combine(Program.BuildDir, "chr", ds3, $"{ds3}.chrbnd.dcx"); }
        var src = FLVER2.Read(BND4.Read(Path.Combine(Ds2Collision.DefaultData, "model", "chr", chr + ".bnd")).Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
        // DS2 weapon meshes in model order -> culling ids 20, 21, ...
        bool IsWeapon(FLVER2.Mesh m) =>
            src.Materials[m.MaterialIndex].Name.StartsWith("WP", StringComparison.OrdinalIgnoreCase) || src.Materials[m.MaterialIndex].Name.StartsWith("SD", StringComparison.OrdinalIgnoreCase)
            || m.BoneIndices.Any(b => b < src.Nodes.Count && (src.Nodes[b].Name.Contains("Weapon") || src.Nodes[b].Name.StartsWith("Bow")));
        var weaponMats = src.Meshes.Where(IsWeapon).Select(m => src.Materials[m.MaterialIndex].Name).Distinct().ToList();
        var maskOf = new Dictionary<string, int>();
        var rows = new List<string>();
        for (int i = 0; i < weaponMats.Count && i < 12; i++) { maskOf[weaponMats[i]] = 10 + i; rows.Add($"{chr}\t{20 + i}\t{10 + i}\t{weaponMats[i]}"); }
        int variant = 24;
        foreach (var name in src.Materials.Select(m => m.Name).Distinct())
            if (!maskOf.ContainsKey(name) && (name.Contains('色') || name.Contains('鞄')) && !name.Contains("色1") && variant < 32) maskOf[name] = variant++;

        var bnd = BND4.Read(path);
        var file = bnd.Files.First(f => f.ID == 200);
        var fl = FLVER2.Read(file.Bytes);
        int masked = 0;
        foreach (var m in fl.Materials)
        {
            string bare = m.Name.StartsWith('#') && m.Name.IndexOf('#', 1) > 0 ? m.Name[(m.Name.IndexOf('#', 1) + 1)..] : m.Name;
            if (maskOf.TryGetValue(bare, out int mask)) { m.Name = $"#{mask:00}#{bare}"; masked++; }
        }
        file.Bytes = fl.Write();
        bnd.Write(path);
        string rulePath = @"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-chr-masks.tsv";
        var all = File.Exists(rulePath) ? File.ReadAllLines(rulePath).Where(l => !l.StartsWith(chr + "\t")).ToList() : new List<string> { "# DS2 enemy weapon culling id -> DS3 display mask (ds2-chr-masks)", "# chr\tculling\tmask\tmaterial" };
        all.AddRange(rows);
        File.WriteAllLines(rulePath, all);
        Console.WriteLine($"{chr}: {weaponMats.Count} weapon parts on masks 10+, {maskOf.Count - weaponMats.Count} outfit variants hidden, {masked} materials masked");
        return 0;
    }
}
