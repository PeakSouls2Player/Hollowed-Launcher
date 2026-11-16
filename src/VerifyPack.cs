using Lordran.Tools.Formats;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>verify-ds2-pack --pack DIR: the merged regulation decrypts with a valid tag, parses, and holds GearPort's rows.</summary>
public static class VerifyPack
{
    public static int Run()
    {
        string pack = Program.Paths["pack"];
        byte[] enc = File.ReadAllBytes(Path.Combine(pack, "title", "enc_regulation.bnd.dcx"));
        byte[] plain = Ds2RegulationCipher.Decrypt(enc);
        bool tagOk = Ds2RegulationCipher.StoredTag(enc).SequenceEqual(Ds2RegulationCipher.ComputeTag(enc.AsSpan(0, 16), enc.AsSpan(32)));
        var reg = GameParams.LoadDs2(BND4.Read(plain), Program.Paths["smithbox"]);
        var mine = GameParams.LoadDs2(Path.Combine(Program.Paths["out"], "ds2", "regulation.bnd"), Program.Paths["smithbox"]);
        var vanilla = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        int missing = 0, total = 0;
        foreach (string p in new[] { "ItemParam", "WeaponParam", "ArmorParam", "SpellParam" })
            foreach (var r in mine[p].Rows.Where(r => vanilla[p][r.ID] == null)) { total++; if (reg[p][r.ID] == null) missing++; }
        var names = FMG.Read(Path.Combine(pack, "gamedata", "menu", "text", "english", "itemname.fmg"));
        Console.WriteLine($"tag {(tagOk ? "ok" : "BAD")}, {reg.Params.Count} params, GearPort rows {total - missing}/{total} present, itemname 9001000 = '{names[9001000]}', 31330000 = '{names[31330000]}'");
        // values too, for the spell hand effects (2026-11-04: the pack was patched in place after the cast=DS2ID audit)
        var differ = new List<string>();
        foreach (var r in mine["SpellParam"].Rows.Where(r => vanilla["SpellParam"][r.ID] == null && reg["SpellParam"][r.ID] != null))
            foreach (string f in new[] { "sfx0Id", "sfx1Id", "sfx0AttachDummyPolyIdRight", "sfx0AttachDummyPolyIdLeft" })
                if (Has(r, f) && Get(r, f) != Get(reg["SpellParam"][r.ID]!, f)) differ.Add($"{r.ID}.{f} pack {Get(reg["SpellParam"][r.ID]!, f)} vs out {Get(r, f)}");
        Console.WriteLine($"spell hand effects (sfx0/sfx1 and attach points), pack vs out\\ds2: {(differ.Count == 0 ? "all equal" : $"{differ.Count} differ: " + string.Join(" ", differ.Take(12)))}");
        return tagOk && missing == 0 && differ.Count == 0 ? 0 : 1;
    }
}
