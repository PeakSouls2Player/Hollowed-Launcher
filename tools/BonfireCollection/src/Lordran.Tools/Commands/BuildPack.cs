using Lordran.Tools.Build.Chr;
using Lordran.Tools.Build;
using Lordran.Tools.Build.Maps;
using Lordran.Tools.Formats;

namespace Lordran.Tools.Commands;

/// <summary>
/// build-pack [--weapons id+id+...|all] [--ammo all] [--test-shop] [--test-shop-items id+id+...] [--no-title] [--out DIR]
///            [--map asylum [--entry item|fireplace|tree] [--no-asylum-enemies]] (tests: --event-test, --enemy-test [GEN+...],
///            --chr-test, --no-navmesh) [--tb-atmos] [--no-ds1-sound] [--cutscenes [--no-cutscene-npcs]] [--no-ds1-sky]
///            [--no-ds1-palette] [--exposure-bias X] [--atmos-template MAP=AREA[:FILTER]]
/// Builds the Lordran content pack from vanilla DS2 + the player's DSR install.
/// Session 8 (atmosphere): the DS1 maps get DS1's lighting, fog, post-processing, player light and map effects
/// (Atmosphere; --tb-atmos = Things Betwixt's greyed values as before); DS1's FMOD projects, banks and sound regions
/// (BGM, ambient loops, event SEs and one-shot SFX: rules SND1-SND5, Build.Events.MapSounds) are on by default since
/// session 10 (track asy-sound; --no-ds1-sound = Things Betwixt's map bank and no sound regions, as before; --ds1-sound
/// is still accepted).
/// Session 8 (cutscene track): with --map asylum and Firelink, --cutscenes makes DS1's crow cutscenes (scn180125/100225
/// cliff, 180126/100226 nest) DS2 demos played by the map warps (Build.Cutscenes). Opt-in until the main session's cliff
/// and nest runs pass in game (fix pass: the cliff/nest warps are the only way to Firelink, and a demo that fails to
/// load would hang them; the plain warps are verified, s5-37); without it (or with --no-cutscenes) the warps are plain
/// as before. --no-cutscene-npcs leaves DS1's human NPCs out of the demos (they join only when the map registers them).
/// Session 8 (track skylight): DS1 skies as DS2 sky domes with DS1's baked look and DS1's colour grading as DS2 palettes
/// (Sky, Palette); --no-ds1-sky / --no-ds1-palette = the earlier NoLit[D] skies / the identity palette, for A/B tests.
/// Skylight fix pass: --exposure-bias X multiplies the translated ToneMap AvgLuminance (rule A8c; DS2's exposure is
/// 1/(AvgLuminance × LuminanceBalance), FUN_140b93800: X &gt; 1 darker); --atmos-template m19_02_00_00=m10_10_00_00:0 pins
/// the DS2 area a DS1 map's fallback fields come from (rule A3 A/B).
/// --weapons all ports every DS1-only weapon, shield, bow and catalyst in the item map (not Fists, DS1's "unarmed"
/// placeholder, and not ammunition, which has its own param chain). A weapon that fails is reported and skipped.
/// --ammo all ports every DS1-only arrow and bolt (AmmoPorter).
/// The title screen gets "ECHOES OF LORDRAN" under "SCHOLAR OF THE FIRST SIN" (TitleScreen) unless --no-title.
/// --test-shop adds every ported item to Maughlin the Armourer and Sweet Shalquoir (Majula) for 1 soul (testing only).
/// --test-shop-items adds existing DS2 items (ItemParam ids, e.g. 50870000 Lenigrast's Key) to that shop as well.
/// --map-preview overlays every DS1 Undead Asylum map piece on Majula, the Asylum courtyard bonfire on The Far Fire
/// (MapPreview; visual test of the map-piece converter, session 3).
/// --map asylum builds the Undead Asylum as its own map m18_01_00_00 (MapBuilder) and the entry to it: by default the
/// "Echo of Lordran" item (EntryItem: an infinite Homeward Bone that warps to the cell; the loader gives it), or with
/// --entry fireplace / --entry tree the older Things Betwixt entries (they edit Things Betwixt's event files).
/// With --map, the Travel menu texts for the loader's Lordran / Drangleic pages (TravelPages: the LB/RB key guide and the
/// page names; session 8) with --travel-pages (opt-in until the loader with travel.c is built and verified).
/// Vanilla bonfire rows are never changed: the game rebuilds every save's bonfire table from MapObjectBonfireParam on
/// load and drops (with its lit level) any bonfire whose map isn't registered, so repointing a DS2 bonfire damages saves
/// (session 4: the removed --asylum-travel-test hook cost the user's MP The Far Fire). The build fails if one differs.
/// With --map, DS1's NPCs present at the start (session 8, track npc: Oscar in the Asylum; the Crestfallen Warrior,
/// Petrus, Anastacia and the Undead Merchant at Firelink) stand at their DS1 spots as DS2 human NPCs in their DS1 outfits
/// (NpcPorter; DS1-only armour converted by ArmorPorter); --no-npcs leaves them out.
/// Session 8 (track npc, step 2): their DS1 talk scripts translated into each map's talk ESD (TalkBuilder /
/// TalkTranslator: talk rows, talk FMG, NPC windows with DS1's shops, DS1's gifts); --no-talk leaves the NPCs mute;
/// DS1's speech projects are added by default (session 9, run s9-12: verified; --no-ds1-voices leaves them out)  with the voice events renamed to DS2's names (TalkVoices).
/// --out must be a pack folder (default data\lordran\pack; sandboxes data\sandbox\NAME\pack): Pack.OutputFolderProblem
/// refuses anything else before the build starts, because the output folder is emptied (session 8).
/// </summary>
public static class BuildPack
{
    const int FistsId = 900000;
    const int TestLotBase = 66990000; // ItemLotParam2_Other test lots (--test-shop)

    public static int Run(string[] args)
    {
        string outDir = Pack.DefaultOut;
        var weapons = new List<int>();
        var shopItems = new List<int>();
        bool testShop = false, allWeapons = false, allAmmo = false, title = true, mapPreview = false, asylum = false, eventTest = false, noNavmesh = false, chrTest = false, asylumEnemies = true, firelink = true, asylumScript = true, ds1Atmosphere = true, ds1Sound = true, travelPages = false, hitGroups = false, cutscenes = false, cutsceneNpcs = true, ds1Sky = true, ds1Palette = true, npcs = true, talk = true, ds1Voices = true;
        var atmosTemplates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // DS2 map id → "mAA_BB_CC_DD[:filter]"
        List<int> enemyTest = [];
        int chrTestOnly = 0;
        string entry = "item";
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--weapons" when args[i + 1] == "all": i++; allWeapons = true; break;
                case "--weapons": weapons.AddRange(args[++i].Split('+').Select(int.Parse)); break;
                case "--test-shop": testShop = true; break;
                case "--no-title": title = false; break;
                case "--ammo" when args[i + 1] == "all": i++; allAmmo = true; break;
                case "--test-shop-items": shopItems.AddRange(args[++i].Split('+').Select(int.Parse)); break;
                case "--out": outDir = args[++i]; break;
                case "--map-preview": mapPreview = true; break;
                case "--giant-tree": entry = "tree"; break;
                case "--event-test": eventTest = true; break;
                case "--no-navmesh": noNavmesh = true; break; // control test: empty navmesh
                case "--no-asylum-script": asylumScript = false; break; // without the Asylum's doors/gate/fogs/boulder script (session 7)
                case "--chr-test": chrTest = true; break;     // test: DS1 Asylum Hollow variants on a DS2 body, in the courtyard
                case "--chr-test-only": chrTest = true; chrTestOnly = int.Parse(args[++i]); break; // test: only this EnemyParam id
                case "--no-firelink": firelink = false; break;
                case "--no-firelink-script": FirelinkScript.Enabled = false; break; // session 9 (track firelink, fix pass): Firelink without its translated DS1 events (crash A/B)
                // session 8 (cutscene track): DS1's crow cutscenes as DS2 demos, opt-in until verified in game (fix pass)
                case "--cutscenes": cutscenes = true; break;
                case "--no-cutscenes": cutscenes = false; break;
                case "--no-cutscene-npcs": cutsceneNpcs = false; break; // the demos without DS1's human NPCs (bisecting)
                case "--tb-atmos": ds1Atmosphere = false; break; // session 8: Things Betwixt's greyed light/fog/filter/env as before
                case "--ds1-sound": ds1Sound = true; break;      // session 8 opt-in; default since session 10 (asy-sound, G6)
                case "--no-ds1-sound": ds1Sound = false; break;  // session 10: TB's map bank, no DS1 sound regions (A/B)
                case "--no-ds1-sky": ds1Sky = false; break;      // session 8 (skylight): skies as NoLit[D] map pieces, as before
                case "--no-ds1-palette": ds1Palette = false; break; // session 8 (skylight): identity palette instead of DS1's ToneCorrect
                case "--exposure-bias": Build.Maps.Atmosphere.ExposureBias = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break; // session 8 (skylight fix pass): multiplies the translated ToneMap AvgLuminance on every DS1 zone id (>1 darker), the in-game calibration knob of rule A8c
                case "--atmos-template": { var kv = args[++i].Split('=', 2); atmosTemplates[kv[0]] = kv[1]; break; } // skylight fix pass: pin the fallback DS2 area of a DS1 map (rule A3 A/B), e.g. m19_02_00_00=m10_10_00_00:0
                case "--map-sfx": // session 9 (mist track): placement of DS1's area map effects: b1d (default, rule B1d) | b1c | b1b | b1c-up | dense | ds1 (rule B2b: DS1's own effect converted; B1d where it can't be) | ds2=ID (A/B)
                    if (!Build.Maps.MapEffects.ParseMode(args[++i])) { Console.Error.WriteLine($"--map-sfx {args[i]}: b1d | b1c | b1b | b1c-up | dense | ds1 | ds2=ID"); return 1; }
                    break;
                case "--sfx-tex-max": Build.Maps.FfxPorter.TexMax = int.Parse(args[++i]); break; // session 9 (mist track): largest side of a converted DS1 effect texture (default 512)
                case "--sfx-control": Build.Maps.MapEffects.ControlEffect = int.Parse(args[++i]); break; // mist fix pass (A/B only): DS2 effect (3020) 1 m above each DS1 area-effect point = positive control for map SFX spawning
                case "--sfx-dsr-alpha": // mist fix pass (A/B): on (default) | off = rule B2b without DSR's colour-multiplier alpha (fix pass 3: folded into 71's p12)
                    {
                        string v = args[++i].ToLowerInvariant();
                        if (v is not ("on" or "off")) { Console.Error.WriteLine($"--sfx-dsr-alpha {args[i]}: on | off"); return 1; }
                        Build.Maps.FfxPorter.DsrAlpha = v == "on";
                        break;
                    }
                case "--sfx-noend": // mist fix pass 3 (A/B for later): ds1 (default: DS1's own never-ending lifetime) | sentinel (DS2's t2(-1/30,-1/30))
                    {
                        string v = args[++i].ToLowerInvariant();
                        if (v is not ("ds1" or "sentinel")) { Console.Error.WriteLine($"--sfx-noend {args[i]}: ds1 | sentinel"); return 1; }
                        Build.Maps.FfxPorter.NoEndSentinel = v == "sentinel";
                        break;
                    }
                case "--travel-pages": travelPages = true; break; // opt-in until the loader with travel.c is built (session 8: Smart App Control blocked the compiler)
                case "--no-asylum-enemies": asylumEnemies = false; break; // default: DS1's first-visit Asylum Hollows at their MSB positions
                case "--no-npcs": npcs = false; break; // session 8 (track npc): default places DS1's start NPCs (Oscar; Firelink's Crestfallen Warrior, Petrus, Anastacia, Undead Merchant)
                case "--no-talk": talk = false; break;      // session 8 (track npc, step 2): the NPCs without their translated DS1 talk
                case "--no-npc-idle": Build.Chr.NpcIdle.Enabled = false; break; // session 9 (track npcidle): NPCs keep animId 100 + DS2's stand-in startup state (A/B)
                case "--npc-ds2-layers": Build.Chr.NpcIdle.Ds1Layers = false; break; // session 9 (track npcpose): keep DS2's head look + uneven-terrain IK on the DS1 idle slots (A/B of rules I6b/I9)
                case "--npc-foot-ik-off": Build.Chr.NpcIdle.FootIkOffShared = true; break; // npcpose pass 3 (A/B): rule I9 also on the human route (shared IK node: player + vanilla NPC startup states lose foot IK)
                case "--npc-idle-human": Build.Chr.NpcIdle.Route = Build.Chr.NpcIdle.IdleRoute.Human; break; // track npcpose2 (A/B of rule I1d): rule I1c, ships the global c0001.anibnd + c000100 TAEs (collateral: Saulden, Maughlin's 4th state)
                case "--npc-template-ai": // track npcpose2 (A/B of rule AI-N1): vanilla = the template's own logic pair (no AI files)
                    if (i + 1 >= args.Length || args[i + 1] != "vanilla") { Console.Error.WriteLine("--npc-template-ai vanilla"); return 1; }
                    Build.Chr.NpcAi.VanillaTemplateAi = true; i++; break;
                case "--npc-idle-own-network": Build.Chr.NpcIdle.Route = Build.Chr.NpcIdle.IdleRoute.Own; break; // track npcpose pass 2 (A/B of rule I1c): the old c8001 route (animId 800100: DS2 spawns a generic NPC)
                case "--npc-idle-probe": Build.Chr.NpcIdle.Route = Build.Chr.NpcIdle.IdleRoute.Own; Build.Chr.NpcIdle.ProbeIdle = args[++i]; break; // A/B: + c8001's BasicMove idles = this c0001 clip (e.g. a00_16_0750)
                case "--ds1-voices": ds1Voices = true; break; // session 8 (track npc, step 2): DS1 speech banks, voice events renamed
                case "--no-ds1-voices": ds1Voices = false; break; // session 9: voices are the default (run s9-12: without a speech bank DS2 skips or stalls voiced talk rows)
                // session 8: DS1's event-toggled collisions (the gate panel h0550B1) in hit groups, switched by the translated
                // events with 132153. Opt-in (fix pass) until an in-game run shows 132153 removes the panel at load; the
                // default leaves them out as before (verified s8-2: the open gate is passable)
                case "--hit-groups": hitGroups = true; break;
                case "--no-hit-groups": hitGroups = false; break;
                case "--ds1-rig": ChrPorter.UseDs1Rig = true; break; // session 8: the 1:1 unarmed Hollow (DS1 body/skeleton/animations); on by default since run s8-7
                case "--no-ds1-rig": ChrPorter.UseDs1Rig = false; break;
                case "--enemy-test":
                    enemyTest = [3000];
                    if (i + 1 < args.Length && args[i + 1].Split('+').All(s => int.TryParse(s, out _))) enemyTest = args[++i].Split('+').Select(int.Parse).ToList();
                    break;
                case "--entry" when args[i + 1] is "item" or "fireplace" or "tree": entry = args[++i]; break;
                case "--map" when args[i + 1] == "asylum": i++; asylum = true; break;
                case "--asylum-travel-test":
                    Console.Error.WriteLine("--asylum-travel-test was removed: repointing a DS2 bonfire damages saves (see HANDOFF, session 4)");
                    return 1;
                default: Console.Error.WriteLine($"unknown option {args[i]}"); return 1;
            }
        }
        // session 8: Pack.Write empties the output folder, so a wrong --out (a sandbox root, data\sandbox, a source folder) is
        // refused here, before the build, as well as in Write itself
        if (Pack.OutputFolderProblem(outDir) is string outProblem)
        {
            Console.Error.WriteLine($"refusing --out {Path.GetFullPath(outDir)}: {outProblem}");
            return 1;
        }

        var ds1 = new Ds1Source(Program.DefaultDsrRoot);
        var ds2 = ParamStore.LoadDs2(Program.DefaultDs2Root, ExtractDs2.DefaultOut);
        var pack = new Pack(Program.DefaultDs2Root, ExtractDs2.DefaultOut);
        var porter = new WeaponPorter(ds1, ds2, pack, ItemMap.DefaultOut, Path.Combine(AppContext.BaseDirectory, "Mappings", "weapon-templates.tsv"));

        if (allWeapons)
            weapons.AddRange(File.ReadLines(ItemMap.DefaultOut).Skip(1).Select(l => l.Split('\t'))
                .Where(c => c[0] == "EquipParamWeapon" && c[4] == "new").Select(c => int.Parse(c[1]))
                .Where(id => id != FistsId && ds1.Params.Params["EquipParamWeapon"][id] is { } w && Convert.ToInt32(w["weaponCategory"].Value) is not (13 or 14)));
        var ported = new List<WeaponPorter.Result>();
        var failed = new List<string>();
        foreach (int id in weapons.Distinct())
        {
            try
            {
                var r = porter.Port(id);
                ported.Add(r);
                Console.WriteLine($"{r.Ds1Id} {r.Name} → item {r.ItemId}, model {r.ModelId}; {r.Notes}");
            }
            catch (Exception e)
            {
                failed.Add($"{id} {ds1.Text("Weapon_name_", id)}: {e.GetType().Name}: {e.Message}");
                pack.Note($"FAILED weapon {id}: {e}");
            }
        }
        var ammo = new List<AmmoPorter.Result>();
        if (allAmmo)
        {
            var ammoPorter = new AmmoPorter(ds1, ds2, pack, ItemMap.DefaultOut);
            foreach (int id in File.ReadLines(ItemMap.DefaultOut).Skip(1).Select(l => l.Split('\t'))
                         .Where(c => c[0] == "EquipParamWeapon" && c[4] == "new").Select(c => int.Parse(c[1]))
                         .Where(id => AmmoPorter.IsAmmo(ds1.Params.Params["EquipParamWeapon"][id])))
            {
                try
                {
                    var r = ammoPorter.Port(id);
                    ammo.Add(r);
                    Console.WriteLine($"{r.Ds1Id} {r.Name} → item {r.ItemId}; {r.Notes}");
                }
                catch (Exception e)
                {
                    failed.Add($"{id} {ds1.Text("Weapon_name_", id)}: {e.GetType().Name}: {e.Message}");
                    pack.Note($"FAILED ammo {id}: {e}");
                }
            }
        }
        Console.WriteLine($"weapons: {ported.Count} ported, ammo: {ammo.Count} ported, {failed.Count} failed");
        foreach (string f in failed)
            Console.WriteLine("  FAILED " + f);

        int entryItem = 0;
        if (asylum)
        {
            // session 8 (cutscene track): DS1's crow cutscenes as DS2 demos (--cutscenes, with Firelink; default: none);
            // planned first: the maps place the demo objects, the event translator passes the demo ids to 132125
            Build.Cutscenes.Cutscenes.Planned.Clear();
            Build.Cutscenes.Cutscenes.NpcActors = cutsceneNpcs;
            if (cutscenes && firelink) Build.Cutscenes.Cutscenes.Plan();
            else if (cutscenes) Console.WriteLine("  --cutscenes: needs Firelink (the crow scenes end there); built without cutscenes");
            var o = MapBuilder.Asylum with { NoNavmesh = noNavmesh, Ds1Atmosphere = ds1Atmosphere, Ds1Sound = ds1Sound, HitGroups = hitGroups,
                Ds1Sky = ds1Sky, Ds1Palette = ds1Palette, AtmosTemplate = atmosTemplates.GetValueOrDefault(MapBuilder.Asylum.Ds2Map),
                DemoActors = Build.Cutscenes.Cutscenes.DemoActors(Program.DefaultDsrRoot, MapBuilder.Asylum.Ds2Map) };
            if (!asylumScript) o = o with { Objects = o.Objects.Where(x => x.Kind is not (ObjPorter.Kind.Prefab or ObjPorter.Kind.Static)).ToArray(), Placements = null, ScriptedDoors = [], HitGroups = false };
            if (!asylumScript) o = o with { Scenery = false }; // track nests: no script → no event-shown scenery (the cliff nest)
            MapBuilder.Build(pack, Program.DefaultDsrRoot, o);
            var firelinkMap = firelink ? MapBuilder.Firelink with { Ds1Atmosphere = ds1Atmosphere, Ds1Sound = ds1Sound,
                Ds1Sky = ds1Sky, Ds1Palette = ds1Palette, AtmosTemplate = atmosTemplates.GetValueOrDefault(MapBuilder.Firelink.Ds2Map),
                DemoActors = Build.Cutscenes.Cutscenes.DemoActors(Program.DefaultDsrRoot, MapBuilder.Firelink.Ds2Map) } : null; // default: Firelink Shrine too, reached by the crow (--no-firelink: none)
            Dictionary<int, int>? generators = null; // DS1 character entity → generator (session 8: the event translator's character rule)
            if (enemyTest.Count > 0) asylumEnemies = false; // the TB enemy tests write their own generator params
            // session 8 (track npc): DS1's NPCs on DS2's human-NPC body (c0001 + converted DS1 armour parts, PlayerRig/
            // ArmorPorter/NpcPorter); their generators go into the same generator params as the map's enemies
            var rig = npcs ? new PlayerRig(Program.DefaultDsrRoot, ExtractDs2.DefaultOut) : null;
            var armour = rig != null ? new ArmorPorter(ds1, ds2, pack, rig) : null;
            List<NpcPorter.Placed>? asylumNpcs = null;
            if (rig != null && armour != null && enemyTest.Count == 0 && !chrTest)
                asylumNpcs = NpcPorter.Build(pack, ds1, ds2, armour, rig, o, NpcPorter.Asylum, talk);
            if (chrTest || asylumEnemies)
            {
                // DS1's Asylum enemies on DS2 bodies (ChrPorter), one EnemyParam per DS1 variant
                ChrPorter.Options[] chrs = [ChrPorter.AsylumHollow, ChrPorter.UndeadSoldier];
                foreach (var c in chrs) ChrPorter.Build(pack, Program.DefaultDsrRoot, c, ds1);
                if (chrTestOnly != 0) // test: the single enemy dies to one hit (the test character's weapon is broken), to check death + drops
                {
                    var testEnemy = pack.Param("EnemyParam")[chrTestOnly];
                    foreach (var cell in testEnemy.Cells.Where(x => x.Def.InternalName.StartsWith("hitPoint")))
                        cell.Value = Convert.ChangeType(1, cell.Value.GetType());
                    // and its first DS1 drop always falls (Ds1Drops writes DS1's items first), so the pickup can be seen
                    var lot = pack.Param("ItemLotParam2_Chr")[Convert.ToInt32(testEnemy["itemLotId"].Value)];
                    if (lot != null) lot["itemWeight1"].Value = 100f;
                }
                if (!chrTest) // default: DS1's own first-visit enemies at their MSB positions (--no-asylum-enemies: none)
                    generators = AsylumEnemies.Build(pack, Program.DefaultDsrRoot, o, chrs, npcs: asylumNpcs);
                else // --chr-test: one row per character, 5 and 2.5 m in front of the bonfire, 2.5 m apart (test only)
                {
                    var nav = SoulsFormats.NGP.Read(pack.GetFile("gamedata", $"map/{o.Ds2Map}/{o.Ds2Map}.ngp"));
                    EnemyTest.Build(pack, o, [], chrs.SelectMany((c, row) => c.Variants.DistinctBy(v => v.TemplateEnemyParam).Select((v, k) =>
                    {
                        float x = o.BonfirePos.X + 1.5f + (k - 1) * 2.5f, z = o.BonfirePos.Z - 5 + row * 2.5f;
                        float y = EnemyTest.NavHeight(nav, x, z, o.BonfirePos.Y) ?? o.BonfirePos.Y;
                        return new EnemyTest.Custom(1600, 9000 + row * 10 + k, /* test ids: not the default placements' (a save remembers kills per generator) */ v.EnemyParamId, v.HighLogic, v.LowLogic, new System.Numerics.Vector3(x, y + 0.1f, z), 0);
                    })).Where(c => chrTestOnly == 0 || c.EnemyId == chrTestOnly).ToList());
                }
            }
            else if (enemyTest.Count > 0) // --enemy-test [GEN+GEN...]: Things Betwixt enemies in the courtyard, in a row 5 m in front of the bonfire, 3 m apart (test only)
            {
                var nav = SoulsFormats.NGP.Read(pack.GetFile("gamedata", $"map/{o.Ds2Map}/{o.Ds2Map}.ngp"));
                var placements = enemyTest.Select((gen, k) =>
                {
                    float x = o.BonfirePos.X + (k - (enemyTest.Count - 1) / 2f) * 3, z = o.BonfirePos.Z - 5;
                    float y = EnemyTest.NavHeight(nav, x, z, o.BonfirePos.Y)
                        ?? (nav.Meshes.Count == 0 ? o.BonfirePos.Y : throw new InvalidOperationException($"enemy test spot ({x}, {z}) is off the navmesh"));
                    return (gen, new System.Numerics.Vector3(x, y + 0.1f, z), 0f);
                }).ToList();
                EnemyTest.Build(pack, o, placements);
            }
            else if (asylumNpcs is { Count: > 0 }) // --no-asylum-enemies: the NPCs alone
            {
                EnemyTest.Build(pack, o, [], asylumNpcs.Select(n => n.Custom).ToList());
                generators = asylumNpcs.ToDictionary(n => n.Entity, n => n.Custom.NewGenerator);
            }
            // the event script after the enemies (session 8): translated DS1 events address characters by their generators
            // DS1 BGM switches (2010:3), event SEs (2010:2) and one-shot SFX (2006:3) need the regions the atmosphere placed
            // (DS1 sound on and DS1 atmosphere: the regions are placed with it); same plan both sides (MapSounds)
            IReadOnlyDictionary<int, int>? sounds = ds1Sound && ds1Atmosphere
                ? Build.Events.EntityRules.SoundId(SoulsFormats.MSB1.Read(Path.Combine(Program.DefaultDsrRoot, "map", "MapStudio", o.Ds1Map + ".msb")),
                    SoulsFormats.EMEVD.Read(Path.Combine(Program.DefaultDsrRoot, "event", o.Ds1Map + ".emevd.dcx")), o.Ds1Map)
                : null;
            var asylumTranslated = AsylumEvents.Build(pack, o, eventTest, firelinkMap, asylumScript ? ds1 : null, generators, sounds); // --event-test: a message window on arrival (test only)
            // session 8 (track npc, step 2): the NPCs' DS1 talk, after the event script (its EventParam file gets the talk rows)
            if (talk && asylumNpcs is { Count: > 0 })
                foreach (string line in Build.Talk.TalkBuilder.Build(pack, ds1, o, asylumNpcs, asylumTranslated, ds1Voices)) Console.WriteLine("  " + line);
            // The entry warps to DS1's own start point (the cell). Default (user's choice, session 5): the "Echo of Lordran"
            // item, an infinite Homeward Bone whose effect warps to the cell (EntryItem; no Things Betwixt edits).
            // --entry fireplace: "Peer into the fire?" in the old women's house (edits Things Betwixt's event files);
            // --entry tree / --giant-tree: the Giant's Tree (on hold: Things Betwixt reloaded every 32 s with it).
            var start = SoulsFormats.MSB1.Read(Path.Combine(Program.DefaultDsrRoot, "map", "MapStudio", o.Ds1Map + ".msb")).Parts.Players[0];
            switch (entry)
            {
                case "tree": GiantTree.Build(pack, o, start.Position, start.Rotation); break;
                case "fireplace": FireplaceEntry.Build(pack, o, start.Position, start.Rotation); break;
                default: EntryItem.Build(pack, ds1, o, start.Position, start.Rotation); entryItem = EntryItem.ItemId; break;
            }
            if (firelinkMap != null)
            {
                MapBuilder.Build(pack, Program.DefaultDsrRoot, firelinkMap);
                AsylumEvents.Build(pack, firelinkMap, false); // its bonfire's flag-reset event
                var firelinkNpcs = rig != null && armour != null ? NpcPorter.Build(pack, ds1, ds2, armour, rig, firelinkMap, NpcPorter.Firelink, talk) : null;
                if (asylumEnemies) // Firelink's DS1 enemies: the graveyard skeletons, the Undead Soldier
                {
                    ChrPorter.Build(pack, Program.DefaultDsrRoot, ChrPorter.Skeleton, ds1);
                    ChrPorter.Build(pack, Program.DefaultDsrRoot, ChrPorter.HollowWarrior, ds1);
                    AsylumEnemies.Build(pack, Program.DefaultDsrRoot, firelinkMap, [ChrPorter.Skeleton, ChrPorter.UndeadSoldier, ChrPorter.HollowWarrior], onlyGroup: null, npcs: firelinkNpcs);
                }
                else if (firelinkNpcs is { Count: > 0 })
                    EnemyTest.Build(pack, firelinkMap, [], firelinkNpcs.Select(n => n.Custom).ToList());
                // Firelink's DS1 events aren't translated yet (AsylumEvents wrote only its bonfire event): every DS1 event
                // counts as not running for the gift-chain rule
                if (talk && firelinkNpcs is { Count: > 0 })
                    foreach (string line in Build.Talk.TalkBuilder.Build(pack, ds1, firelinkMap, firelinkNpcs, null, ds1Voices)) Console.WriteLine("  " + line);
                MapLinks.Build(pack, o, firelinkMap);          // after EntryItem: adds to the Asylum's EventLocation
                FirelinkScript.Build(pack, ds1, firelinkMap);  // session 9 (track firelink): DS1's Firelink events, translated (after its characters and MapLinks)
            }
            armour?.Flush(); // the NPCs' converted DS1 armour parts (one ACB per set, written once every part is known)
            if (Build.Cutscenes.Cutscenes.Planned.Count > 0)
                Build.Cutscenes.Cutscenes.Build(pack, Program.DefaultDsrRoot); // the crow model, scnbnds, DemoParam rows (after the maps' NPCs: R3b reads their GeneratorRegistParam rows)
            // the Travel menu's Lordran / Drangleic pages (loader travel.c): LB/RB in the key guide, page names for the title
            if (travelPages)
                Console.WriteLine(TravelPages.Build(pack, ds2.Params["MapObjectBonfireParam"]));
        }

        // session 9 (mist track): DS1 map effects converted 1:1 (rule B2b, --map-sfx ds1) go into DS2's global effect bank
        // (title:/sfx/sfx9999_Append.ffxbnd.dcx + res_Append); nothing is written when none was converted
        {
            var fxLog = new List<string>();
            if (Build.Maps.FfxPorter.WriteBanks(pack, Program.DefaultDsrRoot, fxLog) > 0)
                foreach (var l in fxLog) { Console.WriteLine("  " + l); pack.Note(l); }
        }

        if (testShop || shopItems.Count > 0)
        {
            // Majula merchants available on a fresh save. An NPC's rows are one contiguous block (Maughlin 76100000..76100266,
            // Shalquoir 77700200..77700607 in vanilla); test rows go right after the block's last row, copied from a row
            // that needs no event flag, and are made always-available and unlimited.
            var shops = new (string Npc, int Template)[] { ("Maughlin the Armourer", 76100000), ("Sweet Shalquoir", 77700400) };
            var shop = pack.Param("ShopLineupParam");
            var missing = shopItems.Where(id => ds2.Params["ItemParam"][id] == null).ToList();
            if (missing.Count > 0) { Console.Error.WriteLine($"not in DS2's ItemParam: {string.Join(", ", missing)}"); return 1; }
            var stock = (testShop ? ported.Select(p => (p.ItemId, p.Name)).Concat(ammo.Select(a => (a.ItemId, a.Name))) : [])
                .Concat(shopItems.Select(id => (ItemId: id, Name: ds2.RowName("ItemParam", id) is { Length: > 0 } n ? n : $"item {id}")))
                .ToList();
            if (testShop && entryItem != 0) stock.Add((entryItem, EntryItem.Name)); // fallback if the loader can't give it
            // Test lots (autopilot "givelot 66990000+i"): one per test-shop item, to hand items over without a shop trip.
            var lots = pack.Param("ItemLotParam2_Other");
            for (int i = 0; i < stock.Count; i++)
                if (lots[TestLotBase + i] == null)
                {
                    var lot = pack.AddRow("ItemLotParam2_Other", lots[60007200]!, TestLotBase + i, $"[Lordran test] {stock[i].Name}");
                    lot["itemId1"].Value = (uint)stock[i].ItemId;
                    lot["itemNum1"].Value = (byte)1;
                }
            Console.WriteLine($"test lots: {TestLotBase}..{TestLotBase + stock.Count - 1} (autopilot givelot)");
            foreach (var (npc, templateId) in shops)
            {
                int block = templateId / 100000 * 100000;
                int next = shop.Rows.Where(r => r.ID >= block && r.ID < block + 100000).Max(r => r.ID) + 1;
                for (int i = 0; i < stock.Count; i++)
                {
                    var row = pack.AddRow("ShopLineupParam", shop[templateId], next + i, $"[Lordran test] {stock[i].Name}");
                    row["saleItem"].Value = stock[i].ItemId;
                    // The game charges ItemParam.price × priceRate; ShopLineupParam.price is not the price (vanilla rows
                    // hold 10 there). 1.2 instead of 1.0 so the product lands on 1 whether the game truncates or rounds.
                    int itemPrice = Convert.ToInt32(pack.Param("ItemParam")[stock[i].ItemId]["price"].Value);
                    row["priceRate"].Value = itemPrice > 1 ? 1.2f / itemPrice : 1f;
                    row["saleFlag"].Value = -1;
                    row["saleEndFlag"].Value = -1;
                    row["unitSales"].Value = (sbyte)-1;
                    Console.WriteLine($"test shop: {stock[i].Name} ({stock[i].ItemId}) at {npc} (Majula) for 1 soul, row {next + i}");
                }
            }
        }

        // Loading screens (user request, session 4): DS2 picks the item it shows (icon, name, description) from
        // LoadingDisplayItemParam (row id = ItemParam id, globalFlagId 0 = always; 205 vanilla rows use 0, the rest use
        // progress flags 100100/100804). Every ported DS1 item joins the rotation.
        var loading = pack.Param("LoadingDisplayItemParam");
        var loadingTemplate = loading.Rows.First(r => Convert.ToUInt32(r["globalFlagId"].Value) == 0);
        int loadingAdded = 0;
        foreach (int itemId in ported.Select(p => p.ItemId).Concat(ammo.Select(a => a.ItemId)).Distinct())
            if (loading[itemId] == null) { pack.AddRow("LoadingDisplayItemParam", loadingTemplate, itemId, "DS1 item"); loadingAdded++; }
        if (loadingAdded > 0) Console.WriteLine($"loading screens: {loadingAdded} DS1 items added to LoadingDisplayItemParam ({loading.Rows.Count} rows)");
        // TEST (LR_STEP_UP=height): enable DS2's unused player step-up (ChrMoveParam 100 stepUpFeasible* are 0 in vanilla:
        // DS2 stairs are collision ramps; DS1's 0.24 m stair risers block the player, session 7). Not in the default pack.
        if (float.TryParse(Environment.GetEnvironmentVariable("LR_STEP_UP"), System.Globalization.CultureInfo.InvariantCulture, out float stepUp))
        {
            var mv = pack.Param("ChrMoveParam")[100]!;
            mv["stepUpFeasibleHeightMax"].Value = stepUp;
            mv["stepUpFeasibleHeightMin"].Value = 0.05f;
            mv["stepUpFeasibleAngleMax"].Value = Convert.ChangeType(60, mv["stepUpFeasibleAngleMax"].Value.GetType());
            mv["stepUpLightAnimSpeedScale"].Value = 1f;
            mv["stepUpHeavyAnimSpeedScale"].Value = 1f;
            pack.Note($"TEST: player step-up enabled up to {stepUp} m (ChrMoveParam 100)");
            Console.WriteLine($"TEST: player step-up {stepUp} m");
        }

        if (title)
            Console.WriteLine(TitleScreen.AddSubtitleLine(pack, "ECHOES OF LORDRAN"));
        if (mapPreview)
            MapPreview.Build(pack, Program.DefaultDsrRoot, MapPreview.AsylumOnMajula);
        // Guard: every vanilla bonfire row must be byte-identical to DS2's (see the summary).
        var vanillaBonfires = ds2.Params["MapObjectBonfireParam"];
        var packBonfires = pack.Param("MapObjectBonfireParam");
        foreach (var v in vanillaBonfires.Rows)
        {
            var p = packBonfires[v.ID];
            if (p == null || !v.Cells.Select(c => c.Value).SequenceEqual(p.Cells.Select(c => c.Value)))
            {
                Console.Error.WriteLine($"refusing to write the pack: vanilla bonfire row {v.ID} was changed or removed");
                return 1;
            }
        }

        // Guard I1d-G (track npcpose2): with the default NPC route (rule I1d, own networks) the pack must not ship the player's
        // network or TAEs: they are global (the player, every animId-100 human NPC, every Seamless peer loads them).
        if (Build.Chr.NpcIdle.Route == Build.Chr.NpcIdle.IdleRoute.Template)
        {
            var shared = new[] { "morpheme4/chr/c0001.anibnd.dcx", "timeact/chr/c000100_pl.tae", "timeact/chr/c000100_sfx.tae", "timeact/chr/c000100_snd.tae" }
                .Where(p => pack.TryGetFile("gamedata", p) != null).ToList();
            if (shared.Count > 0)
            {
                Console.Error.WriteLine($"refusing to write the pack (guard I1d-G): the default NPC route ships no shared human file, but the pack holds {string.Join(", ", shared)}");
                return 1;
            }
            pack.Note("guard I1d-G: no c0001.anibnd / c000100 TAEs in the pack (rule I1d)");
        }

        // A running DS2 serves files from the pack (and a test run may have a test save swapped in): never rewrite it then.
        // An agent sandbox pack (data\sandbox\NAME\...pack, Pack.IsSandboxPack; session 8) is never read by the game, so it
        // may be built meanwhile.
        if (!Pack.IsSandboxPack(outDir) && System.Diagnostics.Process.GetProcessesByName("DarkSoulsII").Length > 0)
        {
            Console.Error.WriteLine("refusing to write the pack while DarkSoulsII is running (end the test run with its stop file first)");
            return 1;
        }
        pack.Write(outDir);
        return 0;
    }
}
