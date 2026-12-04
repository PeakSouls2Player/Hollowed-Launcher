namespace GearPort;

public static class Program
{
    /// <summary>Inputs, overridable with --key value. On Michael's PC (C:\Modding\GearPort next to BonfireCollection and
    /// EchoesOfLordran) they default to those folders; in the cloud workspace to the staged copies.</summary>
    public static readonly Dictionary<string, string> Paths = Defaults();

    static Dictionary<string, string> Defaults()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GearPort.csproj"))) root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar));
        string? modding = root == null ? null : Path.GetDirectoryName(root);
        if (modding != null && Directory.Exists(Path.Combine(modding, "BonfireCollection", "data", "ds3")))
        {
            string bc = Path.Combine(modding, "BonfireCollection");
            return new()
            {
                ["ds3-reg"] = Path.Combine(bc, "data", "ds3-build", "Data0.before-equipment.bdt"),
                ["ds3-msg"] = Path.Combine(bc, "data", "ds3", "msg", "engus", "item_dlc2.msgbnd.dcx"),
                ["ds2-reg"] = Path.Combine(modding, "EchoesOfLordran", "game-folder-files", "DS2-Game", "lordran", "regulation-loaded.bnd"),
                ["smithbox"] = Path.Combine(bc, "tools", "smithbox", "Assets", "PARAM"),
                ["data"] = Path.Combine(bc, "data"),
                ["out"] = Path.Combine(root!, "out"),
                ["dsr"] = Directory.Exists(Path.Combine(modding, "..", "Program Files (x86)", "Steam", "steamapps", "common", "DARK SOULS REMASTERED"))
                    ? Path.GetFullPath(Path.Combine(modding, "..", "Program Files (x86)", "Steam", "steamapps", "common", "DARK SOULS REMASTERED"))
                    : Path.Combine(bc, "data", "dsr"),
            };
        }
        return new()
        {
            ["ds3-reg"] = "/mnt/user-data/uploads/Modding/BonfireCollection/data/ds3-build/Data0.before-equipment.bdt",
            ["ds3-msg"] = "/mnt/user-data/uploads/Modding/BonfireCollection/data/ds3/msg/engus/item_dlc2.msgbnd.dcx",
            ["ds2-reg"] = "/mnt/user-data/uploads/Modding/EchoesOfLordran/game-folder-files/DS2-Game/lordran/regulation-loaded.bnd",
            ["smithbox"] = "/home/user/ref/paramdefs",
            ["data"] = "/home/user/data",
            ["out"] = "out",
        };
    }

    /// <summary>A file under the data root that the PC keeps one folder deeper (data\ds3\chr\c0000.chrbnd.dcx).</summary>
    public static string Data(params string[] parts)
    {
        string p = Path.Combine([Paths["data"], .. parts]);
        if (File.Exists(p)) return p;
        string alt = Path.Combine([Paths["data"], .. parts[..^1], "chr", parts[^1]]);
        return File.Exists(alt) ? alt : p;
    }

    static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    /// <summary>--budget SECONDS: long steps stop starting new work after this long and exit 3 (run again to continue);
    /// --resume 1: keep model files already written. For shells that cap one call's run time.</summary>
    public static bool OutOfTime => Paths.TryGetValue("budget", out var b) && Clock.Elapsed.TotalSeconds > double.Parse(b);
    /// <summary>--test-shops 1: put ported gear on sale at merchants, for testing only. Off by default: ported gear is
    /// found in its home game and carried over by the player.</summary>
    public static bool TestShops => Paths.GetValueOrDefault("test-shops", Paths.GetValueOrDefault("shop", "0")) == "1";
    public static bool Resume => Paths.ContainsKey("resume") || Paths.ContainsKey("budget");

    /// <summary>The arguments without the "--key value" pairs Main reads into <see cref="Paths"/>.</summary>
    public static string[] WithoutOptions(string[] args)
    {
        var l = new List<string>();
        for (int i = 0; i < args.Length; i++)
            if (i > 0 && args[i].StartsWith("--") && i + 1 < args.Length) i++;
            else l.Add(args[i]);
        return [.. l];
    }

    public static int Main(string[] args)
    {
        if (args.Length == 0) { Console.WriteLine("gearport survey | map [--key path ...]"); return 1; }
        for (int i = 1; i + 1 < args.Length; i++) if (args[i].StartsWith("--") && args[0] is not ("probe" or "port-model-ds2" or "moveset-probe")) Paths[args[i][2..]] = args[++i];
        Directory.CreateDirectory(Paths["out"]);
        // out\dsr is hard-linked into the DSR install during a Collection boot: mark the build so the mount waits
        using var building = args[0] is "all-dsr" or "strip-dsr-shops" or "repair-dsr-msg" || args[0].StartsWith("port-dsr") && args[0] != "port-dsr-model"
            ? new AtomicFile.Building(Path.Combine(Paths["out"], "dsr")) : null;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => ConverterVersions.Report();   // run 19: stale resumed outputs summary
        return args[0] switch
        {
            "survey" => Survey.Run(),
            "debug" => DebugCmd.Run(),
            "spline-selftest" => DebugCmd.SplineSelfTest(),
            "ranges" => Ranges.Run(),
            "map-ds2" => WeaponMap.Run(),
            "map-ds2-armor" => ArmorMap.Run(),
            "probe" => Probe.Run(args[1..]),
            "port-ds2-models" => PortModelsCmd.Run(),
            "port-ds2-armor" => Ds2Armor.Run(),
            "port-ds2-params" => Ds2WeaponParams.Run(),
            "port-model-ds2" => PortModelCmd.Run(args[1..]),
            "row" => RowDump.Run(args),
            "dsr-kit-clones" => DsrKitClones.Run(args),
            "dsr-spell-texts" => DsrKitClones.Texts(args),
            "dsr-spell-names" => DsrKitClones.Names(args),
            "dsr-params-with" => DsrKitClones.ParamsWith(args),
            "row-diff" => RowDiff.Run(args),
            "dsr-diff" => DsrDiff.Run(args),   // install-prep15: two DSR binders / GameParams, file / row / cell differences
            "shield-frame" => ShieldFrame.Run(args),   // model frame facts: node transforms, raw mesh bounds, dummies (read-only)
            "ds3-set" => Ds3Set.Run(args),
            "ds3-cmsg-top" => MovesetsDs3.Ds3CmsgTop.Run(args),   // queue 2026-12-03: fullest DS3 attack selectors (read-only)
            "ds2-set" => Ds2Set.Run(args),
            "icon-check" => IconCheck.Run(),
            "dsr-drb-find" => DsrDrbFind.Run(args),   // queue 2026-12-03: DSR menu.drb dialogs / sprites by name (read-only)   // queue 2026-12-03: every ported item's own inventory icon in DS3 / DS2 / DSR (read-only)   // queue 2026-12-03: test-package cells in a DS2 enc_regulation
            "ds3-regdiff" => Ds3RegDiff.Run(args),
            "ds2-regdiff" => Ds3RegDiff.Run(args),
            "spell-bullet-probe" => SpellBulletProbe.Run(),
            "all-ds2" => AllDs2(),
            "spell-survey" => SpellSurvey.Run(),
            "params" => ParamList.Run(),
            "port-ds2-spells" => Ds2Spells.Run(),
            "merge-ds2" => MergeDs2.Run(),
            "verify-ds2-pack" => VerifyPack.Run(),
            "verify-dsr-spells" => VerifySpells.Dsr(),
            "verify-ds2-spells" => VerifySpells.Ds2(),
            "moveset-probe" => Movesets.MovesetProbe.Run(args),
            "moveset-netdiff" => Movesets.MovesetNetDiff.Run(args),
            "port-ds2-spell-cast" => Movesets.Ds2MovesetPorter.RunSpellCast(args),
            "ds2-apply-spell-casts" => Movesets.Ds2MovesetPorter.ApplySpellCastsCommand(),
            "ds3-clip-triggers" => MovesetsDs3.Ds3ClipTriggers.Run(args),
            "ds3-category-trim" => MovesetsDs3.Ds3CategoryTrim.Run(args),
            "ds3-clone-category" => MovesetsDs3.Ds3CloneCategory.Run(args),   // a vanilla category under a new number (hks casting pass)
            "ds3-register-aliased" => MovesetsDs3.Ds3AliasRegister.Run(args),   // register categories with import clips aliased (binding cap)
            "ds3-keep-entries" => MovesetsDs3.Ds3KeepEntries.Run(args),   // keep only listed TAE entries of a category (entry budget)
            "ds3-effective-diff" => MovesetsDs3.Ds3EffectiveDiff.Run(args),
            "gfx-abc" => GfxAbc.Run(args),
            "gfx-sprites" => GfxAbc.Sprites(args),
            "tpf-list" => IconPng.List(args),
            "ds3-iconid-scan" => Ds3IconScan.Run(args),
            "ds3-icon-diag" => Ds3IconDiag.Run(),
            "ds3-gfx-icon-scale" => Ds3GfxIconScale.Run(),
            "port-ds2-movesets" => Movesets.Ds2MovesetPorter.Run(args),
            "merge-ds2-movesets" => Movesets.Ds2MovesetPorter.MergeCommand(),
            "merge-ds2-moveset-rows" => Movesets.Ds2MovesetPorter.MergeDs1RowsCommand(),   // the DS1 front-end weapons' WAC / WAM / damage rows into a pack regulation copy (--pack --stage [--apply 1])
            "port-ds3-movesets" => MovesetsDs3.Ds3MovesetsFromDs1.Run(args),   // DS1 weapons' own movesets in DS3: src/MovesetsDs3
            "port-ds3-movesets-ds2" => MovesetsDs3.Ds3MovesetsFromDs2.Run(args),   // Bonfire's DS2 weapons' own movesets in DS3 (--build DIR --rows TSV): src/MovesetsDs3
            "nmb-runtime-check" => Lordran.Tools.Commands.NmbRuntimeCheck.Run(args),
            "port-ds2-icons" => Ds2Icons.Run(),
            "port-ds3-icons" => Ds3Icons.Run(),   // run 22: DS2 icons for Bonfire's DS2 gear in DS3 (--data0 Data0.bdt --out DIR)
            "port-dsr-icons" => DsrIcons.Run(),   // run 22: DS3/DS2 icons for GearPort's ports in DSR (new IconGP atlases + EquIcon sprites)
            "merge-dsr-add" => MergeDsrAdd.Run(),
            "ds2-pack-diff" => Ds2PackDiff.Run(),
            "ring-survey" => RingSurvey.Run(args),
            "port-rings" => RingPorts.Run(),
            "port-rings-ds2" => RingPortsDs2.Run(),
            "ds2-ring-events" => RingPortsDs2.Dump(),   // read-only: each pack ring's SpEffectRing instructions (evidence for ring-ports-ds2.tsv)
            "port-goods" => GoodsPorts.Run(),
            "port-ammo" => GoodsPorts.RunAmmo(),
            "port-goods-ds2" => GoodsPortsDs2.Run(),
            "dsr-rows" or "ds2-rows" or "ds3-rows" => DsrProbe.Run(args),
            "dsr-set" => DsrSet.Run(args),
            "dsr-attune-rows" => DsrAttune.Run(args),
            "dsr-attune-check" => DsrAttune.Check(args),
            "icon-png" => IconPng.Run(args),
            "spell-icon-proto" => SpellIconProto.Run(args),
            "spell-look-audit" => SpellLookAudit.Run(args),
            "ds2-pack-icons" => Ds2PackIcons.Run(args),
            "tae-list" => TaeList.Run(args),
            "ds3-gfx-icon-size" => Ds3GfxIconSize.Run(args),
            "bnd-extract" => BndExtract.Run(args),
            "bnd-graft" => BndGraft.Run(args),
            "dsr-param-graft" => ParamGraft.Run(args),   // GameParam A + listed row ranges from GameParam B -> OUT   // binder A + listed file ids from binder B -> OUT (staging part of a build on live)
            "nmb-where" => NmbWhere.Run(args),
            "dsr-text" => DsrTextProbe.Run(args),
            "msg-find" => MsgFind.Run(args),
            "dsr-esd" => DsrEsd.Run(args),               // where DSR's talk scripts offer a menu entry and what gates it (diagnostics)
            "port-dsr-weapons" => DsrWeapons.Run(),
            "port-dsr-model" => DsrModelCmd.Run(args),   // single DSR weapon parts into a staging folder (out\dsr is mounted)
            "port-dsr-armor" => DsrArmor.Run(),
            "all-dsr" => AllDsr(),
            "strip-dsr-shops" => DsrShop.Strip(),
            "repair-dsr-msg" => DsrMsgRepair.Run(),
            "fix-bonfire-armor-ids" => Ds1ToDs3.FixBonfireArmor.Run(),
            "strip-bonfire-shop" => Ds1ToDs3.StripBonfireShop.Run(),
            "ds3-spells" => SpellStandard.RunDs3(),
            "ds3-infusions" => Ds1ToDs3.Infusions.Run(),   // infused rows for the ported weapons in the DS3 build (--build DIR --gear-ports TSV --apply 1)
            "port-ds3-passives" => Ds1ToDs3.Passives.Run(),   // DS1 weapons' passive effects on their DS3 ports (Rules/passive-ports-ds3.tsv)
            "port-ds2-bullets" => BulletPortsDs2.Run(),   // special-attack bullets of the DS2 moveset ports (Rules/bullet-ports-ds2.tsv; --pack PACK --out DIR --apply 1)
            "port-ds3-specials" => Ds3Specials.Run(),   // home-game bullet specials on DS3 ports (Rules/specials-ds3.tsv; --build DIR --apply 1)
            "ds3-casts-table" => CastsTable.Run(args),   // dscboot-casts.tsv + a school column (Magic ezStateBehaviorType), read-only
            "port-dsr-spells" => DsrSpells.Run(),
            "port-dsr-ds2-weapons" => DsrFromDs2.Weapons(),
            "strip-ds2-names" => Lordran.Tools.Formats.Ds2RowNames.Run(args),   // REG|--pack PACK [--to FILE] [--check 1]: DS2 regulation row names off (as vanilla); --check 1 exits 2 if any remain
            "cast-hybrids" => HybridCasting.Run(args),   // melee weapons that cast in their source game cast in DSR / DS2 (--game dsr [--dsr DIR] | --game ds2 --pack PACK --stage DIR; --apply 1)
            "port-dsr-ds2-armor" => DsrFromDs2.Armor(),
            "port-dsr-ds2-spells" => DsrFromDs2.Spells(),
            "port-dsr-movesets" => PortDsrMovesets(args),
            "port-dsr-specials" => MovesetsDsr.DsrSpecials.Specials(),   // weapon specials on the moveset ports (Rules/dsr-specials.tsv; after port-dsr-movesets)
            "port-dsr-burst" => MovesetsDsr.DsrSpecials.Burst(),         // multi-bolt crossbow shots (Rules/dsr-bursts.tsv)
            "port-dsr-tags" => MovesetsDsr.DsrSpecials.Tags(),           // description lines on weapon families (Rules/dsr-tags.tsv)
            "merge-ds2-text" => MergeDs2Text.Run(),                     // an add-only install's own item text entries into the DS2 pack FMG (--from --into --ids [--check 1])
            "port-tags" => CantCarryTags.Run(),                          // can't-carry description lines in DS3 / DS2 (--game ds3|ds2 --file COPY; Rules/ds3-tags.tsv, ds2-tags.tsv)
            "verify-dsr-movesets" => MovesetsDsr.DsrMovesetVerify.Command(),
            "port-ds3-fx-from-dsr" => Fx.DsrToDs3Fx.Run(args),   // DSR effects (FXR1) → DS3 (FXR3), prototype: src/Fx
            "port-ds3-fx-from-ds2" => Fx.Ds2ToDs3Fx.Run(args),   // DS2 effects (FFXDLSE) → DS3 (FXR3) through the DSR converter
            var c when c.Contains("ds3-from-ds1") || c.Contains("ds3-from-ds2") || c == "fit-ds3-armor-masks" || c == "fix-ds3-gloss" => Ds1ToDs3.Ds3From1.Run(args),   // DS1R/DS2 → DS3: src/Ds1ToDs3
            _ => Fail($"unknown command {args[0]}"),
        };
    }

    /// <summary>Every DS3→DS2 step in order (the params steps build on each other's out\ds2\regulation.bnd).</summary>
    static int AllDs2()
    {
        foreach (var (name, step) in new (string, Func<int>)[] { ("map-ds2", WeaponMap.Run), ("port-ds2-params", Ds2WeaponParams.Run), ("port-ds2-models", PortModelsCmd.Run),
                                                                  ("map-ds2-armor", ArmorMap.Run), ("port-ds2-armor", Ds2Armor.Run), ("port-ds2-spells", Ds2Spells.Run), ("port-ds2-icons", Ds2Icons.Run) })
        {
            Console.WriteLine($"== {name}");
            if (step() is int rc and not 0) return Fail($"{name} failed ({rc})");
        }
        return 0;
    }

    /// <summary>Every DS3→DSR step in order (weapons start from the game's params; the rest build on out\dsr).</summary>
    static int AllDsr()
    {
        foreach (var (name, step) in new (string, Func<int>)[] { ("port-dsr-weapons", DsrWeapons.Run), ("port-dsr-armor", DsrArmor.Run), ("port-dsr-spells", DsrSpells.Run), ("port-dsr-ds2-weapons", DsrFromDs2.Weapons), ("cast-hybrids", () => HybridCasting.Dsr(DsrWeapons.OutDsr(), apply: true)), ("port-dsr-ds2-armor", DsrFromDs2.Armor), ("port-dsr-ds2-spells", DsrFromDs2.Spells), ("port-dsr-icons", DsrIcons.Run),
                                                                  ("port-dsr-tags", MovesetsDsr.DsrSpecials.Tags) })   // the text from port-dsr-weapons is fresh: re-tag
        {
            Console.WriteLine($"== {name}");
            if (step() is int rc and not (0 or 2)) return rc;
        }
        // port-dsr-weapons restarted the params from the game's: port-dsr-movesets (which chains port-dsr-specials and
        // port-dsr-burst) has to run again for the moveset ports and their specials
        if (File.Exists(DsrWeapons.OutDsr("movesets", "movesets.tsv"))) Console.WriteLine("next: port-dsr-movesets --weapons all --budget 150 --resume 1 (moveset ports + specials)");
        return 0;
    }

    /// <summary>port-dsr-movesets, then (when it finished: exit 0) the specials that build on its TAEs and params:
    /// port-dsr-specials, port-dsr-burst, port-dsr-tags (--specials 0 leaves them out). The porter rebuilds c0000.anibnd from
    /// the vanilla file, so they must follow every complete porter run.</summary>
    static int PortDsrMovesets(string[] args)
    {
        int rc = MovesetsDsr.DsrMovesetPorter.Run(args);
        if (rc != 0 || Paths.GetValueOrDefault("specials", "1") == "0") return rc;
        return MovesetsDsr.DsrSpecials.AfterMovesets();
    }

    static int Fail(string m) { Console.Error.WriteLine(m); return 1; }
}

