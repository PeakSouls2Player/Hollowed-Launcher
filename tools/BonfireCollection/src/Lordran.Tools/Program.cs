using Lordran.Tools.Commands;
using Lordran.Tools.Survey;

namespace Lordran.Tools;

public static class Program
{
    public const string DefaultDsrRoot = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED";
    public const string DefaultDs2Root = @"C:\Program Files (x86)\Steam\steamapps\common\Dark Souls II Scholar of the First Sin\Game";

    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8; // Japanese MSB/EDD names (UTF-8 console)
        if (args.Length == 0)
        {
            Console.WriteLine("usage: Lordran.Tools <command> [options]");
            Console.WriteLine("  survey-dsr [dsrRoot]   report format versions of DSR's game files");
            Console.WriteLine("  extract-ds2 [--list] [--lq] [--only /prefix ...] [--out DIR]   read-only extract of DS2's archives");
            Console.WriteLine("  nsa-dump SRC [CLIP] | nsa-roundtrip SRC [--ref DIR] | nsa-compare A B | nmb-rig-dump SRC | nmb-roundtrip PATH... | nmb-rig-replace T SKEL OUT | ds1-anim-to-nsa SKEL ANIM... OUT   Morpheme (DS2 animation) pipeline");
            Console.WriteLine("  chr-inspect FILE [--rig NMB] | clip-survey SRC | ds1rig-build OUT | ds1rig-check OUT [--pack DIR] | pose-view MODEL ANIBND CLIP PNG   1:1 DS1 characters (session 8)");
            return 1;
        }

        switch (args[0])
        {
            case "survey-dsr":
                DsrSurvey.Run(args.Length > 1 ? args[1] : DefaultDsrRoot);
                return 0;
            case "extract-ds2":
                return ExtractDs2.Run(args);
            case "dump-param":
                return DumpParam.Run(args);
            case "atmos-survey":
                return AtmosSurvey.Run(args);
            case "sky-survey":
                return SkySurvey.Run(args);
            case "mist-survey": // session 9 (mist track): DS2/DS1 effect banks, SFX regions, FFX conversion checks
                return MistSurvey.Run(args);
            case "shader-disasm":
                return ShaderDisasm.Run(args);
            case "sky-check":
                return SkyCheck.Run(args);
            case "item-map":
                return ItemMap.Run(args);
            case "inspect":
                return Inspect.Run(args);
            case "probe-smithbox":
                return ProbeSmithbox.Run();
            case "verify-regulation":
                return VerifyRegulation.Run();
            case "table":
                return Table.Run(args);
            case "probe-drb":
                return ProbeDrb.Run(args);
            case "tex":
                return Tex.Run(args);
            case "build-pack":
                return BuildPack.Run(args);
            case "probe-regulation-header":
                return ProbeRegulationHeader.Run(args);
            case "param-roundtrip":
                return ParamRoundTrip.Run(args);
            case "weapon-survey":
                return WeaponSurvey.Run(args);
            case "regulation-file":
                return RegulationFile.Run(args);
            case "probe-speffect":
                return ProbeSpEffect.Run(args);
            case "find-row":
                return FindRow.Run(args);
            case "regulation-dump":
                return RegulationDump.Run(args);
            case "make-regulation":
                return MakeRegulation.Run(args);
            case "unbind":
                return Unbind.Run(args);
            case "hkx-dump":
                return HkxDump.Run(args);
            case "obj-col-survey": // obj-col-survey [--breakable] [--model oAA_BBBB] [BND...]
                return ObjColSurvey.Run(args);
            case "lane-check": // lane-check DS1MAP PACK_DIR [--y Y] [--radius R] X1,Z1,X2,Z2 ... | --scan XMIN,ZMIN,XMAX,ZMAX --len L --dir +z
                return LaneCheck.Run(args);
            case "mtd-dump":
                return MtdDump.Run(args);
            case "acb-dump":
                return AcbDump.Run(args);
            case "convert-collision":
                return ConvertCollision.Run(args);
            case "msb2-dump":
                return Msb2Dump.Run(args);
            case "esd-dump":
                return EsdDump.Run(args);
            case "esd-check": // session 8: offline checks of a built pack's event script (esd-check PACKDIR [MAP])
                return EsdCheck.Run(args);
            case "esd-info":
                return EsdInfo.Run(args);
            case "event-sim": // session 9 (track nestfix): offline event ESD simulator + group-condition gate lint (rule G1)
                return EventSimCommand.Run(args);
            case "edd-dump":
                return EddDump.Run(args);
            case "survey-map":
                return MapSurvey.Run(args);
            case "bnd-ls":
                return BndLs.Run(args);
            case "roundtrip":
                return RoundTrip.Run(args);
            case "rewrite":
                return Rewrite.Run(args);
            case "regulation-ls":
                return RegulationLs.Run(args);
            case "map-param":
                return MapParamDump.Run(args);
            case "navpath":
                return NavPath.Run(args);
            case "msb1-dump":
                return Msb1Dump.Run(args);
            case "piece-near":
                return PieceNear.Run(args);
            case "floor-map": // session 8 (track nests): DS1 floor collision vs a model's surface around a point
                return FloorMap.Run(args);
            case "obj-nocol-survey": // session 8 (track nests): vanilla DS2 objects without collision
                return ObjNoColSurvey.Run(args);
            case "pack-model": // session 8 (track nests): a converted map-piece model in a built pack (meshes, textures, parts)
                return PackModel.Run(args);
            case "mesh-compare":
                return MeshCompare.Run(args);
            case "cull-survey":
                return CullSurvey.Run(args);
            case "winding-check":
                return WindingCheck.Run(args);
            case "plane-faces":
                return PlaneFaces.Run(args);
            case "render-view":
                return RenderView.Run(args);
            case "bad-verts":
                return BadVerts.Run(args);
            case "ds1-tex":
                return Ds1TexDump.Run(args);
            case "hkx-convert": // hkx-convert DS1_TAGFILE DS2_TEMPLATE OUT
                File.WriteAllBytes(args[3], Formats.Havok.HkTagToPack.Convert(File.ReadAllBytes(args[1]), new Formats.Havok.HkPackfile(File.ReadAllBytes(args[2]))));
                return 0;
            case "param-grep":
                return ParamGrep.Run(args);
            case "node-survey":
                return NodeSurvey.Run(args);
            case "emevd-grep":
                return EmevdGrep.Run(args);
            case "sound-check": // session 10 (asy-sound): plan + translator + pack checks of the map sound rules SND1-SND5
                return SoundCheck.Run(args);
            case "sound-survey": // session 10 (asy-sound): DS1 MSB sound events / 2010:2 SE / DS2 sound regions, rules SND1-SND4
                return SoundSurvey.Run(args);
            case "esd-usage":
                return EsdUsage.Run(args);
            case "obj-states":
                return ObjStates.Run(args);
            case "tae-dump":
                return TaeDump.Run(args);
            case "edd-machines":
                return EddMachines.Run(args);
            case "ds1-text":
                return Ds1Text.Run(args);
            case "ds1-talk": // session 8: DS1 talk ESD extractor (script\talk\*.talkesdbnd.dcx)
                return Ds1Talk.Run(args);
            case "fmg-get":
                return FmgGet.Run(args);
            case "talk-translate": // session 8 (track npc, step 2): DS1 talk ESD → DS2 talk group report (talk-translate TALKID|MAP|--all)
                return TalkTranslate.Run(args);
            case "talk-sim": // session 9 (track npctalk): frame simulator for a built pack's talk groups (DS2 ESD semantics)
                return TalkSimCommand.Run(args);
            case "flag-survey": // session 9 (track npcflags): DS1 / vanilla DS2 flag censuses (flag-survey ds1|vanilla [--list FILE])
                return FlagSurvey.Run(args);
            case "flag-check": // session 9 (track npcflags): every flag a pack references has DS2 storage (flag-check PACKDIR)
                return FlagSurvey.Check(args);
            case "npc-survey": // session 8 (track npc): how DS2 builds human NPCs (generators, talk groups, NPCGenerateParam)
                return NpcSurvey.Run(args);
            case "parts-check": // session 8 (track npc): converted human parts: DS2 skeleton bone names, weights, rig frames
                return PartsCheck.Run(args);
            case "armor-test": // session 8 (track npc): port DS1 armour pieces into a throwaway pack, write + check their parts
                return PartsCheck.ArmorTest(args);
            case "parts-view": // session 8 (track npc): several part binders merged and rendered (front/side PNGs)
                return PartsCheck.View(args);
            case "flver-bones":
                return FlverBones.Run(args);
            case "hkx-anim":
                return HkxAnim.Run(args);
            case "demo-obj-check": // session 9 (crow track): a demo object vs DS2's demo bird, skeleton/track pairing
                return DemoObjCheck.Run(args);
            case "scn-dump": // session 8 (cutscene track): DS2 demo scnbnd / MQB dump + round trip
                return ScnDump.Run(args);
            case "remo-dump": // session 8 (cutscene track): DS1 remo cutscene dump (parts, camera, TAE)
                return RemoDump.Run(args);
            case "ds2-has": // session 8 (cutscene track): does a DS2 archive hold PATH (by name hash)
                return Ds2Has.Run(args);
            case "remo-convert": // session 8 (cutscene track): DS1 remo → DS2 demo scnbnd + offline checks
                return RemoConvert.Run(args);
            case "emevd-stats":
                return EmevdDump.Stats(args);
            case "emevd-translate":
                return EmevdDump.Translate(args);
            case "emevd-dump":
                return EmevdDump.Run(args);
            case "col-survey-ds2":
                return ColSurveyDs2.Run(args);
            case "col-survey":
                return ColSurvey.Run(args);
            case "ramp-survey":
                return RampSurvey.Run(args);
            case "place-survey": // session 9 (track npcplace): facing/height evidence (skel FILE… | ds1 MAP ENTITY… | ds2 MAP GEN…)
                return PlaceSurvey.Run(args);
            case "spot-check": // session 9 (track npcplace): test warps + generators vs the pack's collision (spot-check MAP|all [--pack DIR])
                return SpotCheck.Run(args);
            case "tex-collide":
                return TexCollide.Run(args);
            case "tex-stats":
                return TexStats.Run(args);
            case "save-unpack":
                return SaveUnpack.Run(args);
            case "save-bonfire":
                return SaveBonfire.Run(args);
            case "flver-view":
                return FlverView.Run(args);
            case "chr-compare":
                return ChrCompare.Run(args);
            case "ngp-dump":
                return NgpDump.Run(args);
            // Morpheme (DS2 animation) pipeline, session 8 (track chr): see Commands/MorphemeTools.cs
            case "nsa-dump":
                return MorphemeTools.NsaDump(args);
            case "nsa-roundtrip":
                return MorphemeTools.NsaRoundtrip(args);
            case "nsa-compare":
                return MorphemeTools.NsaCompare(args);
            case "nmb-rig-dump":
                return MorphemeTools.NmbRigDump(args);
            case "nmb-roundtrip":
                return MorphemeTools.NmbRoundtrip(args);
            case "nmb-rig-replace":
                return MorphemeTools.NmbRigReplaceCmd(args);
            case "ds1-anim-to-nsa":
                return MorphemeTools.Ds1AnimToNsa(args);
            case "anibnd-reencode":
                return MorphemeTools.AnibndReencode(args);
            // 1:1 DS1 characters (session 8, track chr step 2): see Commands/ChrInspect.cs, Commands/Ds1ChrTools.cs
            case "chr-inspect":
                return ChrInspect.Run(args);
            case "param-row":
                return Ds1ChrTools.ParamRow(args);
            case "clip-vs-bind":
                return Ds1ChrTools.ClipVsBind(args);
            case "tae-roundtrip":
                return Ds1ChrTools.TaeRoundtrip(args);
            case "ds1rig-build":
                return Ds1ChrTools.Ds1RigBuild(args);
            case "ds1rig-check":
                return Ds1ChrTools.Ds1RigCheck(args);
            case "steps-calib":
                return Ds1ChrTools.StepsCalib(args);
            case "pose-scene": // session 9 (track npcpose): seated DS1 NPC in its map, DS1 vs ours (pose-scene oscar|cw OUT.png)
                return PoseScene.Run(args);
            case "pose-view":
                return Ds1ChrTools.PoseView(args);
            case "clip-survey":
                return Ds1ChrTools.ClipSurvey(args);
            case "npc-idle": // session 9 (track npcidle): DS1 idle clips on the c0001-based NPCs (NPC network c8001; npc-idle OUTDIR [--png])
                return NpcIdleCmd.Run(args);
            case "npc-ai-check": // session 9 (track npcpose2): rule AI-N1 checks of the NPC AI copies in a pack (npc-ai-check PACKDIR)
                return NpcIdleCmd.AiCheck(args);
            case "nmb-ids": // session 9 (track npcidle): Morpheme asset-id sharing check over vanilla + pack anibnds (nmb-ids PACKDIR)
                return NmbIdsCmd.Run(args);
            case "survey-ds2":
                Ds2Survey.Run(args.Length > 1 ? args[1] : ExtractDs2.DefaultOut, DefaultDs2Root);
                return 0;
            default:
                Console.Error.WriteLine($"unknown command: {args[0]}");
                return 1;
        }
    }
}

