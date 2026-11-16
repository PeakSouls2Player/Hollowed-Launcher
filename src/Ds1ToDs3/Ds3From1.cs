using SoulsFormats;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// DS1R → DS3 (the opposite of Bonfire Collection's DS2 → DS3 equipment, the same DS3-side rules). Commands (all write
/// under out/ds3; research notes in /home/user/research/ds1-to-ds3.md):
/// <list type="bullet">
/// <item>map-ds3-from-ds1: every DS1 weapon/shield, armour piece and spell → DS3's own item of the same English name
/// ("shared") or a new DS3 id and template (out/ds3/ds1-to-ds3-{weapons,armor,spells}.tsv).</item>
/// <item>port-ds3-from-ds1-params: weapon and shield EquipParamWeapon rows (starts a fresh out/ds3/Data0.bdt).</item>
/// <item>port-ds3-from-ds1-models: weapon and shield parts (out/ds3/parts/wp_a_NNNN.partsbnd.dcx + _l).</item>
/// <item>port-ds3-from-ds1-armor: armour parts and EquipParamProtector rows.</item>
/// <item>port-ds3-from-ds1-spells: Magic + EquipParamGoods rows cloned from the closest DS3 spell (Rules/ds1-ds3-spell-templates.tsv).</item>
/// <item>port-ds3-from-ds1-shop: everything ported on sale at the Shrine Handmaid; then the item names/descriptions
/// into out/ds3/msg/engus/item_dlc2.msgbnd.dcx.</item>
/// <item>verify-ds3-from-ds1: re-reads every written file (regulation, msg, parts) and checks ids, bounds and rigs.</item>
/// <item>all-ds3-from-ds1: the steps above in order. probe-ds3-from-ds1: diagnostics.</item>
/// </list>
/// </summary>
public static class Ds3From1
{
    public static int Run(string[] args) => args[0] switch
    {
        "probe-ds3-from-ds1" => Probe.Run(args),
        "map-ds3-from-ds1" => Map.Run(),
        "port-ds3-from-ds1-params" => WeaponParams.Run(),
        "port-ds3-from-ds1-models" => WeaponModels.Run(),
        "port-ds3-from-ds1-armor" => Armor.Run(),
        "fit-ds3-armor-masks" => ArmorMasks.Run(),   // run 22: display masks + gender of ported armour from its own mesh (src/Ds1ToDs3/ArmorMasks.cs)
        "fix-ds3-gloss" => Gloss.Run(),   // 2026-11-16: DS1 ports' normal-map B (DS3's shininess) = vanilla's 80 in built parts (src/Ds1ToDs3/Gloss.cs)
        "port-ds3-from-ds1-spells" => Spells.Run(),
        "port-ds3-from-ds2-spells" => SpellsFromDs2.Run(),
        "port-ds3-from-ds1-shop" => Shop.Run(),
        "verify-ds3-from-ds1" => Verify.Run(),
        "merge-ds3-from-ds1-add" => MergeAdd.Run(),
        "all-ds3-from-ds1" => All(),
        _ => Fail($"unknown command {args[0]}"),
    };

    static int All()
    {
        foreach (var (name, step) in new (string, Func<int>)[] { ("map-ds3-from-ds1", Map.Run), ("port-ds3-from-ds1-params", WeaponParams.Run), ("port-ds3-from-ds1-models", WeaponModels.Run),
                                                                  ("port-ds3-from-ds1-armor", Armor.Run), ("fit-ds3-armor-masks", ArmorMasks.Run), ("port-ds3-from-ds1-spells", Spells.Run), ("port-ds3-from-ds2-spells", SpellsFromDs2.Run), ("port-ds3-from-ds1-shop", Shop.Run),
                                                                  ("verify-ds3-from-ds1", Verify.Run) })
        {
            Console.WriteLine($"== {name}");
            int rc = step();
            if (rc == 3) return Fail($"{name}: out of time, run again to continue");
            if (rc != 0) Console.WriteLine($"   {name} returned {rc} (see its log); continuing");
        }
        return 0;
    }

    static int Fail(string m) { Console.Error.WriteLine(m); return 1; }

    // ---- inputs ----------------------------------------------------------------------------------------------------

    /// <summary>DSR install root (param, msg, parts, chr): --dsr DIR, default DATA/dsr.</summary>
    public static string Dsr => Program.Paths.GetValueOrDefault("dsr", Path.Combine(Program.Paths["data"], "dsr"));
    public static string Ds3Parts => Path.Combine(Program.Paths["data"], "ds3", "parts");
    public static string OutDir { get { string d = Path.Combine(Program.Paths["out"], "ds3"); Directory.CreateDirectory(d); return d; } }
    public static string RegOut => Path.Combine(OutDir, "Data0.bdt");
    public static string Rules => Path.Combine(AppContext.BaseDirectory, "Rules");

    public static GameParams LoadDs1()
    {
        string p = Path.Combine(Dsr, "param", "GameParam", "GameParam.parambnd.dcx");
        return GameParams.LoadDsr(File.Exists(p) ? p : Path.Combine(Dsr, "param", "GameParam.parambnd.dcx"), Program.Paths["smithbox"]);
    }

    /// <summary>The input DS3 regulation (Bonfire's before-equipment build or vanilla): never written.</summary>
    public static GameParams LoadDs3() => GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);

    /// <summary>DS1 English item text (item.msgbnd FMG ids: see <see cref="Ds1Fmg"/>).</summary>
    public static ItemText Ds1Text() => ItemText.FromBinders(File.Exists(Path.Combine(Dsr, "msg", "ENGLISH", "item.msgbnd.dcx")) ? Path.Combine(Dsr, "msg", "ENGLISH", "item.msgbnd.dcx") : Path.Combine(Dsr, "msg", "item.msgbnd.dcx"));
    public static ItemText Ds3Text() => ItemText.FromBinders(Program.Paths["ds3-msg"]);

    public static List<string[]> Tsv(string path) => File.ReadLines(path).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();

    /// <summary>A TSV with a header line: rows plus a column lookup by name.</summary>
    public sealed class Table
    {
        public string[] Head { get; }
        public List<string[]> Rows { get; }
        public Table(string path) { var all = Tsv(path); Head = all[0]; Rows = all.Skip(1).ToList(); }
        public int this[string col] => Array.IndexOf(Head, col) is int i and >= 0 ? i : throw new KeyNotFoundException(col);
    }

    public static PARAM.Row AddRow(PARAM p, PARAM.Row template, int id, string name)
    {
        p.Rows.RemoveAll(r => r.ID == id);
        var row = Cells.Clone(p, template, id, name);
        int at = p.Rows.FindIndex(r => r.ID > id);
        p.Rows.Insert(at < 0 ? p.Rows.Count : at, row);
        return row;
    }

    public static double Median(IEnumerable<double> xs, double fallback = 1)
    {
        var a = xs.Where(x => double.IsFinite(x) && x > 0).Order().ToArray();
        if (a.Length == 0) return fallback;
        return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
    }
}

/// <summary>
/// The DS3 regulation this port writes: out/ds3/Data0.bdt (encrypted like Bonfire's, SoulsFormats'
/// RegulationDecryptor), started from the input regulation by the first rows step and built on by the later ones.
/// Each step first removes its own id ranges (<see cref="Ids"/>), so every step can be rerun.
/// </summary>
public sealed class Ds3Regulation
{
    public BND4 Bnd { get; }
    public GameParams Params { get; }
    readonly string path;

    /// <summary>A regulation read from and written back to <paramref name="path"/>.</summary>
    public Ds3Regulation(string path)
    {
        this.path = path;
        Bnd = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(path);
        Params = GameParams.LoadDs3(path, Program.Paths["smithbox"]);
        Source = path;
    }

    Ds3Regulation(string path, bool fresh)
    {
        string src = fresh || !File.Exists(Ds3From1.RegOut) ? Program.Paths["ds3-reg"] : Ds3From1.RegOut;
        this.path = path;
        Bnd = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(src);
        Params = GameParams.LoadDs3(src, Program.Paths["smithbox"]);
        Source = src;
    }

    public string Source { get; }

    /// <summary>fresh: start from the input regulation (the first rows step), else continue out/ds3/Data0.bdt.</summary>
    public static Ds3Regulation Open(bool fresh = false) => new(Ds3From1.RegOut, fresh);

    public PARAM this[string name] => Params[name];

    /// <summary>Writes the named params back into the binder and encrypts it to out/ds3/Data0.bdt.</summary>
    public void Save(params string[] changed)
    {
        foreach (var f in Bnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (changed.Contains(n, StringComparer.OrdinalIgnoreCase)) f.Bytes = Params[n].Write();
        }
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(path, Bnd);
    }
}
