using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-chr-tae cNNNN: the inputs chr-anims expects, for a DS2 character: data\ds3-build\chr\cNNNN\hkx\ (the DS3 Havok
/// animations from BonfireHavok ds2-chr-havok, data\model\ds2-chr\cNNNN\hkx) and cNNNN.tae, a DS3 TAE (header from
/// vanilla c1100 as chr-tae) with one entry per animation, idle-type clips (id % 1000000 &lt; 10000, category 0) looping.
/// DS2's own TimeAct events are not carried yet (its .tae files are a different layout); NPCs only stand and talk.
/// </summary>
public static class Ds2ChrTae
{
    public static int Run(string[] args)
    {
        string chr = args[1];
        string src = Path.Combine(Ds1Collision.ModelDir, "ds2-chr", chr, "hkx"), dir = Path.Combine(Program.BuildDir, "chr", chr), hkxOut = Path.Combine(dir, "hkx");
        Directory.CreateDirectory(hkxOut);
        foreach (string f in Directory.GetFiles(src, "*.hkx")) File.Copy(f, Path.Combine(hkxOut, Path.GetFileName(f)), true);
        // signature pose (Rules\ds2-npcs.tsv startUp): DS2's StartUp clip a75_01_{7100 + (startUp-2)*10} becomes the idle loop
        var npc = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-npcs.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).FirstOrDefault(c => c[1] == Ds2ChrIds.ToDs3(chr) && c.Length > 10);
        if (npc != null && int.TryParse(npc[10], out int startUp) && startUp >= 2)
        {
            string pose = Path.Combine(hkxOut, $"a075_{10000 + 7100 + (startUp - 2) * 10:000000}.hkx");
            if (File.Exists(pose)) { File.Copy(pose, Path.Combine(hkxOut, "a000_000000.hkx"), true); File.Copy(pose, Path.Combine(src, "a000_000000.hkx"), true); Console.WriteLine($"  idle = DS2 start-up pose {Path.GetFileName(pose)} (startUp {startUp})"); }
            else Console.WriteLine($"  start-up pose {Path.GetFileName(pose)} not found; plain idle kept");
        }
        var donor = TAE.Read(BND4.Read(Path.Combine(Program.DataDir, "chr", "c1100.anibnd.dcx")).Files.First(f => f.Name.EndsWith(".tae")).Bytes);
        var tae = new TAE
        {
            Format = TAE.TAEFormat.DS3, BigEndian = false, Flags = donor.Flags.ToArray(), EventBank = donor.EventBank,
            ID = 200000 + int.Parse(chr[1..]), SkeletonName = "skeleton.hkt", SibName = $"{chr}.sib", Animations = new(),
        };
        foreach (string f in Directory.GetFiles(src, "a*.hkx").Order())
        {
            string name = Path.GetFileNameWithoutExtension(f);                    // a000_000000
            long id = long.Parse(name[1..4]) * 1000000 + long.Parse(name[5..]);
            var mh = new TAE.Animation.AnimMiniHeader.Standard { IsLoopByDefault = id % 1000000 < 10000 };
            tae.Animations.Add(new TAE.Animation(id, mh, name + ".hkt") { Events = new(), EventGroups = new() });
        }
        File.WriteAllBytes(Path.Combine(dir, $"{chr}.tae"), tae.Write());
        Console.WriteLine($"{chr}: {tae.Animations.Count} animations -> {dir}\\{chr}.tae and hkx\\");
        return 0;
    }
}
