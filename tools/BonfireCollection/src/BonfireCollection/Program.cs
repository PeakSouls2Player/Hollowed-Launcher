using BonfireCollection.Commands;

namespace BonfireCollection;

/// <summary>DS1 -> DS3 port tools (Phase 0 onward). Offline only: nothing here launches or patches the game.</summary>
public static class Program
{
    public const string DefaultDs3Root = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS III\Game";
    public const string DataDir = @"C:\Modding\BonfireCollection\data\ds3";
    public const string KeyDir = DataDir + @"\keys";
    // BC_BUILD_DIR: build somewhere else (a scratch rebuild to verify before swapping into the real build).
    public static readonly string BuildDir = Environment.GetEnvironmentVariable("BC_BUILD_DIR") is { Length: > 0 } d ? d : @"C:\Modding\BonfireCollection\data\ds3-build";

    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        // the source Rules folder is the truth: a build folder's copy goes stale when rules change after the build
        // (several build folders are in use while long jobs lock one)
        string srcRules = @"C:\Modding\BonfireCollection\src\BonfireCollection\Rules", binRules = Path.Combine(AppContext.BaseDirectory, "Rules");
        if (Directory.Exists(srcRules) && !string.Equals(Path.GetFullPath(srcRules).TrimEnd('\\'), Path.GetFullPath(binRules).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(binRules);
            foreach (string f in Directory.GetFiles(srcRules))
            {
                string dst = Path.Combine(binRules, Path.GetFileName(f));
                if (!File.Exists(dst) || File.GetLastWriteTimeUtc(f) > File.GetLastWriteTimeUtc(dst)) try { File.Copy(f, dst, true); } catch (IOException) { }
            }
        }
        if (args.Length == 0)
        {
            Console.WriteLine("usage: BonfireCollection <command> [options]");
            Console.WriteLine("  extract-ds3 [--list] [--dlc] [--only /prefix ...] [--out DIR]   read-only extract of DS3's archives");
            Console.WriteLine("  survey-ds3 [--data DIR]   0.1 survey: formats, Havok classes, ID ranges, limits");
            return 1;
        }

        switch (args[0])
        {
            case "extract-ds3":
                return ExtractDs3.Run(args);
            case "hkx-roundtrip":
                return HkxRoundTrip.Run(args);
            case "reg-bisect":
                return RegBisect.Run(args);
            case "reg-finalize":
                return RegFinalize.Run(args);
            case "reg-dcx":
                return RegDcx.Run(args);
            case "reg-check":
                return RegCheck.Run(args);
            case "msg-check":
                return MsgCheck.Run(args);
            case "ds3-travel":
                return Ds3Travel.Run(args);
            case "binder-compare":
                return BinderCompare.Run(args);
            case "msb-strip":
                return MsbStrip.Run(args);
            case "esd-ints":
                return EsdInts.Run(args);
            case "ds2-armor-params":
                return Ds2ArmorParams.Run(args);
            case "ds2-shop":
                return Ds2Shop.Run(args);
            case "ds2-color-grading":
                return Ds2ColorGrading.Run(args);
            case "tex-mips":
                return TexMips.Run(args);
            case "ds2-spawns":
                return Ds2Spawns.Run(args);
            case "ds2-obj-survey":
                return Ds2ObjSurvey.Run(args);
            case "ds2-objects":
                return Ds2Objects.Run(args);
            case "ds2-object-params":
                return Ds2ObjectParams.Run(args);
            case "ds2-treasure":
                return Ds2Treasure.Run(args);
            case "ds2-treasure-params":
                return Ds2TreasureParams.Run(args);
            case "esd-dump":
                return EsdDump.Run(args);
            case "ds2-talk":
                return Ds2Talk.Run(args);
            case "ds2-item-check":
                return Ds2ItemCheck.Run(args);
            case "nav-coll-check":
                return NavCollCheck.Run(args);
            case "atk-dummies":
                return AtkDummies.Run(args);
            case "chr-atk-dummies":
                return ChrAtkDummies.Run(args);
            case "ds2-weapon-dummies":
                return Ds2WeaponDummies.Run(args);
            case "nav-reach":
                return NavReach.Run(args);
            case "ds2-exit-walls":
                return Ds2ExitWalls.Run(args);
            case "ds2-chr-masks":
                return Ds2ChrMasks.Run(args);
            case "ds2-npc-variants":
                return Ds2NpcVariants.Run(args);
            case "ds2-travel":
                return Ds2Travel.Run(args);
            case "ds2-armor":
                return Ds2Armor.Run(args);
            case "ds2-face-hide":   // run 22: which DS2 helms hide the face in DS2 (EquipInterfereParam), for the DS3 port's masks
                return Ds2FaceHide.Run(args);
            case "ds2-armor-restyle":   // run 22: DS2 armour parts on DS3's shipping layout (they drew nothing on the set-1000 one)
                return Ds2Armor.RunRestyle(args);
            case "ds2-weapon-params":
                return Ds2WeaponParams.Run(args);
            case "ds2-weapon-casting":   // 2026-12-02: DS2 hybrids' cast flags on the rows already in the build (--apply)
                return Ds2WeaponParams.RunCasting(args);
            case "ds2-shield-cast-dummies":   // 2026-12-03: casting DS2 shields get catalyst dummies 180 / 181 (--apply)
                return Ds2ShieldCastDummies.Run(args);
            case "ds2-weapon-durability":   // 2026-12-03: durailityMax = durability on the DS2 rows already in the build (--apply)
                return Ds2WeaponParams.RunDurability(args);
            case "ds2-equip-gloss":   // 2026-11-16: DS2 gloss/reflectance into built weapon/shield/armour parts (normal B)
                return Ds2EquipGloss.Run(args);
            case "ds2-weapons":
                return Ds2Weapons.Run(args);
            case "ds2-chr-tae":
                return Ds2ChrTae.Run(args);
            case "ds2-chr-compare":
                return Ds2ChrCompare.Run(args);
            case "ds2-chr-export":
                return Ds2ChrExport.Run(args);
            case "ds2-sound":
                return Ds2Sound.Run(args);
            case "fsb-info":
                return FsbInfo.Run(args);
            case "ds2-lighting":
                return Ds2Lighting.Run(args);
            case "ds2-gi":
                return Ds2Gi.Run(args);
            case "ds2-env":
                return Ds2Env.Run(args);
            case "ds2-floor-patch":
                return Ds2FloorPatch.Run(args);
            case "tex-rebalance":
                return TexRebalance.Run(args);
            case "ds2-goods":
                return Ds2Goods.Run(args);
            case "ds2-events":
                return Ds2Events.Run(args);
            case "ds2-preset-calls":
                return Ds2PresetCalls.Run(args);
            case "flag-probe":
                return FlagProbe.Run(args);
            case "ds2-chr-ids": return Ds2ChrIds.Run(args);
            case "ds2-obj-bodies":
                return Ds2ObjBodies.Run(args);
            case "ds2-anim-objects":
                return Ds2AnimObjects.Run(args);
            case "ds2-static-objects":
                return Ds2StaticObjects.Run(args);
            case "ds2-audit":
                return Ds2Audit.Run(args);
            case "gparam-dump":
                return GparamDump.Run(args);
            case "fmg-find":
                return FmgFind.Run(args);
            case "param-rows":
                return ParamRows.Run(args);
            case "tiling-survey":
                return TilingSurvey.Run(args);
            case "ds2-flver-dump":
                return Ds2FlverDump.Run(args);
            case "ds2-msb":
                return Ds2Msb.Run(args);
            case "ds2-map-pieces":
                return Ds2MapPieces.Run(args);
            case "ds2-map-survey":
                return Ds2MapSurvey.Run(args);
            case "ds2-navmesh":
                return Ds2Navmesh.Run(args);
            case "ds2-msb-info":
                return Ds2MsbInfo.Run(args);
            case "ds2-collision":
                return Ds2Collision.Run(args);
            case "extract-ds2":
                return ExtractDs2.Run(args);
            case "emevd-list":
                return EmevdList.Run(args);
            case "msb-fields":
                return MsbFields.Run(args);
            case "msb-probe":
                return MsbProbe.Run(args);
            case "warp-survey":
                return WarpSurvey.Run(args);
            case "ds3-emevd":
                return Ds3Emevd.Run(args);
            case "emevd-survey":
                return EmevdSurvey.Run(args);
            case "package-check":
                return PackageCheck.Run(args);
            case "package":
                return Package.Run(args);
            case "ds1-objects":
                return Ds1Objects.Run(args);
            case "hktag-dump":
                return HkTagDump.Run(args);
            case "objbnd-survey":
                return ObjbndSurvey.Run(args);
            case "obj-survey":
                return ObjSurvey.Run(args);
            case "ds3-ai":
                return Ds3Ai.Run(args);
            case "lua-info":
                return LuaInfo.Run(args);
            case "ds3-params":
                return Ds3Params.Run(args);
            case "ds3-msb":
                return Ds3Msb.Run(args);
            case "map-pieces":
                return MapPieces.Run(args);
            case "tex-archive-info":
                return TexArchiveInfo.Run(args);
            case "ds3-nva":
                return Ds3Nva.Run(args);
            case "ds1-msb-info":
                return Ds1MsbInfo.Run(args);
            case "nva-probe":
                return NvaProbe.Run(args);
            case "nva-info":
                return NvaInfo.Run(args);
            case "ds1-navmesh":
                return Ds1Navmesh.Run(args);
            case "ds1-collision":
                return Ds1Collision.Run(args);
            case "chr-check":
                return ChrCheck.Run(args);
            case "chrbnd-survey":
                return ChrbndSurvey.Run(args);
            case "bc7-test":
                return Bc7Test.Run(args);
            case "chr-model":
                return ChrModel.Run(args);
            case "tex-channels":
                return TexChannels.Run(args);
            case "tpf-formats":
                return TpfFormats.Run(args);
            case "mtd-list":
                return MtdList.Run(args);
            case "tpf-info":
                return TpfInfo.Run(args);
            case "flver-info":
                return FlverInfo.Run(args);
            case "chr-anims":
                return ChrAnims.Run(args);
            case "bnd-ids":
                return BndIds.Run(args);
            case "anim-census":
                return AnimCensus.Run(args);
            case "chr-tae":
                return ChrTae.Run(args);
            case "tae-probe":
                return TaeProbe.Run(args);
            case "tae-survey":
                return TaeSurvey.Run(args);
            case "chr-havok":
                return ChrHavok.Run(args);
            case "survey-ds3":
                return SurveyDs3.Run(args);
            default:
                Console.Error.WriteLine($"unknown command {args[0]}");
                return 1;
        }
    }
}
