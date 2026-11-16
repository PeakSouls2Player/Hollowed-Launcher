using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds3-msb mAA_BB_00_00 [--chr c2500 ...]: the DS3 MSB (MSB3) of a DS1 map, phase 0 subset:
/// - models: map pieces (mXXXXBY -> m{XXXX}0Y), collisions (hXXXXBY -> h{XXXX}0Y), enemies, player;
/// - parts: map pieces, collisions (hit filter, sound space, play region, map name, bonfire lock as in DS1), players
///   (start points), enemies of the DS1 characters already built (--chr; others are listed and skipped);
/// - entity IDs by the ID plan (Ds3Nva.Ds3Entity: DS1 AABxxxx -> DS3 AABBxxxx); draw/display groups: DS1's 4 words
///   into DS3's first 4 (the rest 0);
/// - NpcParam / NpcThinkParam / CharaInit IDs kept (the param port keeps DS1's row IDs);
/// - DS1 regions and events, objects and the other part kinds: not yet (listed).
/// Checks: every part's model exists, every collision/enemy model has its built file, names unique, reads back.
/// </summary>
public static class Ds3Msb
{
    public static int Run(string[] args)
    {
        string map = args[1];
        var chrs = new HashSet<string>();
        for (int i = 2; i < args.Length; i++) if (args[i] == "--chr") while (i + 1 < args.Length && !args[i + 1].StartsWith("--")) chrs.Add(args[++i]);
        int area = int.Parse(map[1..3]), block = int.Parse(map[4..6]);
        string target = MapIds.Target(map);
        int E(int ds1) => MapIds.Entity(ds1, map);
        var src = MSB1.Read(Path.Combine(Ds1Collision.DsrMap, "MapStudio", map + ".msb"));
        var vanilla = MSB3.Read(Path.Combine(Program.DataDir, "map", "mapstudio", "m30_00_00_00.msb.dcx"));
        var msb = new MSB3();
        string targetVanilla = Path.Combine(Program.DataDir, "map", "mapstudio", target + ".msb.dcx");
        var vColl = (File.Exists(targetVanilla) ? MSB3.Read(targetVanilla) : vanilla).Parts.Collisions[0];
        var problems = new List<string>();
        var skipped = new SortedDictionary<string, int>();
        void Skip(string what) => skipped[what] = skipped.GetValueOrDefault(what) + 1;
        string Sib(string kind, string model) => $@"N:\FDP\data\Model\{kind}\{target}\sib\{model}.sib";

        string Num(string ds1Model) => MapPieces.ModelNumber(ds1Model);
        void Common(MSB3.Part p, MSB1.Part s)
        {
            p.Name = s.Name; p.Position = s.Position; p.Rotation = s.Rotation; p.Scale = s.Scale;
            p.EntityID = E(s.EntityID);
            // DS3 part defaults as in every vanilla MSB (msb-fields): SoulsFormats' new-part defaults differ, and
            // MapStudioLayer 0 = "in no layer" made DS3 load no map piece, object or enemy at all (white void, L1)
            p.MapStudioLayer = 0xFFFFFFFF; p.LodParamID = -1; p.UnkE0E = -1;
            for (int i = 0; i < 8; i++) { p.DrawGroups[i] = i < 4 ? s.DrawGroups[i] : 0; p.DispGroups[i] = i < 4 ? s.DispGroups[i] : 0; p.BackreadGroups[i] = 0; }
        }

        // map pieces
        foreach (var s in src.Parts.MapPieces)
        {
            string model = "m" + Num(s.ModelName);
            if (!File.Exists(Path.Combine(Program.BuildDir, "map", target, $"{target}_{model[1..]}.mapbnd.dcx"))) { problems.Add($"map piece {s.Name}: {model} not built"); continue; }
            if (!msb.Models.MapPieces.Any(m => m.Name == model)) msb.Models.MapPieces.Add(new MSB3.Model.MapPiece { Name = model, SibPath = Sib("map", model) });
            var p = new MSB3.Part.MapPiece { ModelName = model };
            Common(p, s);
            msb.Parts.MapPieces.Add(p);
        }

        // collisions
        var built = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in new[] { "h" })
        {
            string bhd = Path.Combine(Program.BuildDir, "map", target, $"{kind}{target[1..]}.hkxbhd");
            if (File.Exists(bhd)) foreach (var f in BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files) built.Add("h" + Path.GetFileName(f.Name).Split('.')[0].Split('_')[^1]);
        }
        // each distinct DS1 placement of a collision model is its own DS3 model with the placement baked in
        // (BonfireHavok ds3-collision --msb, same rule: hXXXX0Y, hXXXX1Y, ... in MSB order)
        var placements = new Dictionary<string, List<Vector3>>();
        foreach (var s in src.Parts.Collisions)
        {
            var l = placements.TryGetValue(s.ModelName, out var x) ? x : placements[s.ModelName] = new();
            if (!l.Any(v => Vector3.Distance(v, s.Position) < 1e-3f)) l.Add(s.Position);
        }
        foreach (var s in src.Parts.Collisions)
        {
            int k = placements[s.ModelName].FindIndex(v => Vector3.Distance(v, s.Position) < 1e-3f);
            string model = "h" + Num(s.ModelName);
            if (k > 0) model = model[..5] + (char)('0' + k) + model[6..];
            if (!built.Contains(model)) { problems.Add($"collision {s.Name}: {model} not built"); continue; }
            if (!msb.Models.Collisions.Any(m => m.Name == model)) msb.Models.Collisions.Add(new MSB3.Model.Collision { Name = model, SibPath = Sib("map", model) });
            var p = new MSB3.Part.Collision
            {
                ModelName = model, HitFilterID = s.HitFilterID, SoundSpaceType = (MSB3.Part.Collision.SoundSpace)s.SoundSpaceType,
                EnvLightMapSpotIndex = s.EnvLightMapSpotIndex, ReflectPlaneHeight = s.ReflectPlaneHeight, MapNameID = MapIds.PlaceName(target),
                DisableStart = s.DisableStart, DisableBonfireEntityID = E(s.DisableBonfireEntityID), PlayRegionID = s.PlayRegionID,
                LockCamID1 = s.LockCamParamID1, LockCamID2 = -1, UnkHitName = "",
            };
            Common(p, s);
            // DS3 collision parts sit at the origin (all vanilla ones do); the DS1 part's placement is baked into the
            // hkx vertices (BonfireHavok ds3-collision --msb). At (0,200,0) the player fell through the Asylum (L1).
            if (s.Rotation.Length() > 1e-3f) problems.Add($"collision {s.Name}: rotated part, translation-only bake is wrong");
            p.Position = Vector3.Zero; p.Rotation = Vector3.Zero;
            // lighting/scene/play-region settings as the target slot's own vanilla collisions (DS1 has none of these)
            p.Gparam.LightSetID = vColl.Gparam.LightSetID; vColl.SceneGparam.EventIDs.CopyTo(p.SceneGparam.EventIDs, 0);p.SceneGparam.Unk40 = vColl.SceneGparam.Unk40;
            p.PlayRegionID = vColl.PlayRegionID; p.EnvLightMapSpotIndex = -1; p.ChameleonParamID = -1;
            p.ShadowSource = true; p.ShadowDest = true; p.DrawByReflectCam = true;
            msb.Parts.Collisions.Add(p);
        }
        var collisionNames = msb.Parts.Collisions.Select(c => c.Name).ToHashSet();

        // players
        foreach (var s in src.Parts.Players)
        {
            if (!msb.Models.Players.Any(m => m.Name == "c0000")) msb.Models.Players.Add(new MSB3.Model.Player { Name = "c0000", SibPath = "" });
            var p = new MSB3.Part.Player { ModelName = "c0000" };
            Common(p, s);
            msb.Parts.Players.Add(p);
        }
        // travel arrival points: DS3 warps to a bonfire (BonfireWarpParam entity AAB1xxx) by placing the player at the
        // Player part with entity bonfire - 980 (vanilla m30: bonfire 3001950 -> c0000 3000970, ~2.5 m from it).
        // Without one, travel hangs on a black screen after the map's MSB/collision/EMEVD load (L1).
        foreach (var c in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "travel.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[5] == map))
        {
            int bonfire = E(int.Parse(c[1]));
            var o = src.Parts.Objects.FirstOrDefault(x => E(x.EntityID) == bonfire);
            if (o == null) { problems.Add($"travel bonfire {bonfire} not in the MSB"); continue; }
            // DS3 bonfires are the object plus the c1000 flame character at entity bonfire - 1000 (vanilla m30 3000950):
            // part settings cloned from vanilla (as ds2-msb does for Majula)
            var vChr = vanilla.Parts.Enemies.First(x => x.EntityID == 3000950);
            if (!msb.Models.Enemies.Any(m => m.Name == "c1000")) msb.Models.Enemies.Add(new MSB3.Model.Enemy { Name = "c1000", SibPath = "" });
            var flame = new MSB3.Part.Enemy
            {
                Name = $"c1000_9{bonfire % 1000:000}", ModelName = "c1000", EntityID = bonfire - 1000, Position = o.Position - new Vector3(0, 0.5f, 0), Rotation = o.Rotation, Scale = Vector3.One,
                ThinkParamID = vChr.ThinkParamID, NPCParamID = vChr.NPCParamID, TalkID = vChr.TalkID, CharaInitID = vChr.CharaInitID, PointMoveType = vChr.PointMoveType,
                PlatoonID = vChr.PlatoonID, BackupEventAnimID = vChr.BackupEventAnimID, CollisionName = "", UnkT78 = vChr.UnkT78, UnkT84 = vChr.UnkT84,
            };
            for (int i = 0; i < 4; i++) flame.DrawGroups[i] = o.DrawGroups[i];
            if (!msb.Parts.Enemies.Any(x => x.EntityID == bonfire - 1000)) msb.Parts.Enemies.Add(flame);
            var p = msb.Parts.Players.FirstOrDefault(x => x.EntityID == bonfire - 980);   // DS1 may already have one (Firelink: c0000_0002 1020980)
            if (p == null)
            {
                if (!msb.Models.Players.Any(m => m.Name == "c0000")) msb.Models.Players.Add(new MSB3.Model.Player { Name = "c0000", SibPath = "" });
                p = new MSB3.Part.Player { ModelName = "c0000", Name = $"c0000_9{bonfire % 1000:000}", EntityID = bonfire - 980, Scale = Vector3.One };
                float yaw = o.Rotation.Y * MathF.PI / 180;
                p.Position = o.Position + new Vector3(MathF.Sin(yaw) * 1.5f, 0.1f, MathF.Cos(yaw) * 1.5f);
                p.Rotation = new Vector3(0, o.Rotation.Y + 180, 0);
                for (int i = 0; i < 4; i++) { p.DrawGroups[i] = o.DrawGroups[i]; p.DispGroups[i] = o.DispGroups[i]; }
                msb.Parts.Players.Add(p);
            }
            // the respawn point (SpawnPoint region at bonfire + 1000, vanilla 3002950): without it resting never registers
            // the bonfire as lit and it relights on every use (found on the DS2 side, 2026-10-28)
            if (!msb.Regions.SpawnPoints.Any(r => r.EntityID == bonfire + 1000))
            {
                var sp = (MSB3.Region.SpawnPoint)vanilla.Regions.SpawnPoints.First(r => r.EntityID == 3002950).DeepCopy();
                sp.Name = $"spawn_{bonfire % 1000:000}"; sp.EntityID = bonfire + 1000; sp.Position = p.Position; sp.Rotation = p.Rotation; sp.ActivationPartName = ""; sp.MapStudioLayer = 0xFFFFFFFF;
                msb.Regions.SpawnPoints.Add(sp);
            }
        }
        { int ri = 0; foreach (var r in msb.Regions.GetEntries()) r.Unk2C = ri++; }   // region Unk2C = index in the file, as vanilla

        // enemies (built characters only)
        foreach (var s in src.Parts.Enemies)
        {
            if (!chrs.Contains(s.ModelName)) { Skip($"enemy {s.ModelName}"); continue; }
            if (!msb.Models.Enemies.Any(m => m.Name == s.ModelName)) msb.Models.Enemies.Add(new MSB3.Model.Enemy { Name = s.ModelName, SibPath = "" });
            var p = new MSB3.Part.Enemy
            {
                ModelName = s.ModelName, ThinkParamID = s.ThinkParamID, NPCParamID = s.NPCParamID, TalkID = s.TalkID, CharaInitID = s.CharaInitID,
                PointMoveType = s.PointMoveType, PlatoonID = (short)s.PlatoonID, BackupEventAnimID = -1,
                CollisionName = collisionNames.Contains(s.CollisionName) ? s.CollisionName : "",
            };
            if (s.CollisionName != "" && p.CollisionName == "") problems.Add($"enemy {s.Name}: collision {s.CollisionName} not in the MSB");
            Common(p, s);
            msb.Parts.Enemies.Add(p);
        }
        // objects (built by ds1-objects: DS1 oNNNN -> o90NNNN)
        // Bonfires (DS1 o0200) become DS3's own bonfire object o000100 (what the c1000 flame and the bonfire menu go
        // with). Other converted DS1 objects only with --objects: Firelink crashed DS3 right after loading them
        // (2026-10-27, DarkSoulsIII+0xd3b4ee), so they stay out until the object conversion is fixed.
        bool withObjects = args.Contains("--objects");
        foreach (var s in src.Parts.Objects)
        {
            string model = s.ModelName == "o0200" ? "o000100" : Ds1Objects.Ds3Name(s.ModelName);
            if (model != "o000100" && !withObjects) { Skip($"object {s.ModelName} (objects off)"); continue; }
            if (model != "o000100" && !File.Exists(Path.Combine(Program.BuildDir, "obj", $"{model}.objbnd.dcx"))) { Skip($"object {s.ModelName}"); continue; }
            if (!msb.Models.Objects.Any(m => m.Name == model)) msb.Models.Objects.Add(new MSB3.Model.Object { Name = model, SibPath = "" });
            var p = new MSB3.Part.Object { ModelName = model, CollisionName = collisionNames.Contains(s.CollisionName) ? s.CollisionName : "" };
            Common(p, s);
            msb.Parts.Objects.Add(p);
        }
        foreach (var _ in src.Parts.DummyObjects) Skip("dummy object");
        foreach (var _ in src.Parts.DummyEnemies) Skip("dummy enemy");
        foreach (var _ in src.Parts.ConnectCollisions) Skip("connect collision");
        // regions: DS1 regions are untyped shapes events refer to by entity ID -> DS3 "Event" regions (same shape,
        // transform, name; entity ID by the plan). Typed DS3 regions (spawn points, messages, sounds) come with the
        // MSB event pass.
        foreach (var s in src.Regions.Regions)
        {
            var r = new MSB3.Region.Event { Name = s.Name, Shape = s.Shape, Position = s.Position, Rotation = s.Rotation, EntityID = E(s.EntityID), MapStudioLayer = 0xFFFFFFFF };
            msb.Regions.Events.Add(r);
        }
        // MSB events, phase 0 subset: ObjActs (doors, levers, chests), event flags kept as DS1's (DS3 uses the same
        // 1AAB_xxxx flag layout; L5 tests that the flags persist). Treasures wait for the item wave.
        var partNames = msb.Parts.GetEntries().Select(p => p.Name).ToHashSet();
        foreach (var s in src.Events.ObjActs)
        {
            if (!partNames.Contains(s.ObjActPartName)) { Skip("objact (part not ported)"); continue; }
            msb.Events.ObjActs.Add(new MSB3.Event.ObjAct
            {
                Name = s.Name, EntityID = E(s.EntityID), ObjActEntityID = E(s.ObjActEntityID), ObjActPartName = s.ObjActPartName,
                ObjActParamID = s.ObjActParamID, ObjActStateType = (MSB3.Event.ObjAct.ObjActState)(int)s.ObjActState, EventFlagID = MapIds.Flag(s.EventFlagID, map),
            });
        }
        foreach (var e in src.Events.GetEntries().Where(e => e is not MSB1.Event.ObjAct)) Skip($"event {e.GetType().Name}");

        // vanilla defaults for parts built outside Common (travel arrival points) and per-kind flags (msb-fields vs m30/m47)
        foreach (var p in msb.Parts.GetEntries())
        {
            p.MapStudioLayer = 0xFFFFFFFF; p.LodParamID = -1; p.UnkE0E = -1;
            for (int i = 4; i < 8; i++) { p.DrawGroups[i] = 0; p.DispGroups[i] = 0; }
            for (int i = 0; i < 8; i++) p.BackreadGroups[i] = 0;
            if (p is MSB3.Part.MapPiece or MSB3.Part.Object or MSB3.Part.Enemy) p.ShadowDest = true;
            if (p is MSB3.Part.Player or MSB3.Part.Enemy) { p.ShadowSource = true; p.ShadowDest = true; p.DrawByReflectCam = true; }
            if (p is MSB3.Part.Enemy en)
            {
                en.PointLightShadowSource = true; en.UnkT78 = 128; en.UnkT84 = 1;
                en.Gparam.LightSetID = -1; en.Gparam.FogParamID = -1; en.Gparam.LightScatteringID = -1; en.Gparam.EnvMapID = -1;
            }
        }
        foreach (var m in msb.Models.MapPieces) { m.UnkT02 = false; m.UnkT03 = false; }

        // checks
        Console.WriteLine($"  part names: {MsbNames.Vanilla(msb, problems)} renamed to the vanilla {{model}}_NNNN form (the engine loads map piece files by part name)");
        var names = msb.Parts.GetEntries().Select(p => p.Name).ToList();
        if (names.Count != names.Distinct().Count()) problems.Add("duplicate part names");
        var models = msb.Models.GetEntries().Select(m => m.Name).ToHashSet();
        foreach (var p in msb.Parts.GetEntries()) if (!models.Contains(p.ModelName)) problems.Add($"part {p.Name}: model {p.ModelName} missing");

        string outDir = Path.Combine(Program.BuildDir, "map", "mapstudio");
        Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, $"{target}.msb.dcx");
        msb.Write(outPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        var back = MSB3.Read(outPath);
        if (back.Parts.GetEntries().Count != msb.Parts.GetEntries().Count) problems.Add("MSB doesn't read back");

        Console.WriteLine($"{map}.msb: {msb.Parts.MapPieces.Count} map pieces, {msb.Parts.Collisions.Count} collisions, {msb.Parts.Players.Count} players, {msb.Parts.Enemies.Count} enemies; models {models.Count} -> {outPath}");
        Console.WriteLine("not yet ported: " + string.Join(", ", skipped.Select(s => $"{s.Key} x{s.Value}")));
        foreach (var p in problems.Take(15)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }
}
