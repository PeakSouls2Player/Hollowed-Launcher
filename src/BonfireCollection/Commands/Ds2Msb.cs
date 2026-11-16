using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-msb mAA_BB_00_00 [--data DIR]: a DS2 map's layout as the DS3 MSB (MSB3) of its target slot (Rules\map-ids.tsv,
/// key "ds2-mAA_BB_00_00"), first-playable subset, plus the slot's minimal event script:
/// - map pieces (ds2-map-pieces: mNNNN -> m00NNNN) with DS2's position/rotation/scale; collisions (ds3-collision:
///   hAA_BBBB -> hAABBBB, all at the origin in DS2 too);
/// - one draw group for everything: every piece and collision in group 1 and every collision displays group 1 (DS2's
///   group words mean other things: area bits, see EchoesOfLordran notes), so the whole area draws wherever you stand;
/// - the new-game StartPoint region as the map's default player start;
/// - each DS2 bonfire object (o00_0100) as DS3's own bonfire (object o000100 + the c1000 bonfire flame character, part
///   settings cloned from vanilla m30), entity TTU1950+k, the travel arrival point (Player, entity bonfire - 980) 2 m in
///   front of it, and Register Bonfire in event 0 (flag 1TTU5950+k) so it can be rested at;
/// - DS3 part defaults as in vanilla (msb-fields); DS2 objects, characters, regions and events: not yet (listed).
/// Checks: every part's model exists and has its built file, names unique, reads back.
/// </summary>
public static class Ds2Msb
{
    /// <summary>
    /// DS2 collision hit filter: MSB2 Collision UnkT14 (Smithbox DS2 meta: T13 FilterParamID, T14 HitFilterID). All
    /// ordinary DS2 collisions have 100; the special volumes (h99_*, UnkT12 = 99) have 1, 4, 5, 11, 30, 31, 40, 50.
    /// DS2's own navmesh runs straight through those volumes (walls across every Majula exit, a filter-1 plane 0.5-1.2 m
    /// over the Majula -> Forest tunnel floor), so DS2 never treats them as player collision.
    /// </summary>
    public static int Ds2HitFilter(MSB2.Part.Collision c) => c.UnkT14;

    /// <summary>
    /// DS3 HitFilterID a DS2 collision is placed with, or -1 = not placed. 100 -> 8 (all characters). Everything else is
    /// left out: 1 must not become a DS3 death/fall-camera filter (13/14/15) and isn't a wall; 4/5/30/31/40/50 have no
    /// player meaning DS2's navmesh respects; 11 is left out too (its DS2 meaning is unknown: DS3's 11 = NPC-only would
    /// put an unverified wall in front of every enemy, and DS3 enemies already keep to the navmesh).
    /// </summary>
    public static int Ds3HitFilter(int ds2HitFilter) => ds2HitFilter == 100 ? 8 : -1;

    /// <summary>
    /// The group-renamed collision models (tri names hAA_BBBB) that the slot never places: DS2 special volumes. A model
    /// used by any ordinary (filter 100) part counts as placed. Floor searches, seam tests and floor checks skip these.
    /// </summary>
    public static HashSet<string> SpecialVolumes(IList<string> members, string data)
    {
        var volume = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordinary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int k = 0; k < members.Count; k++)
            foreach (var c in MSB2.Read(Path.Combine(data, "map", members[k], members[k] + ".msb")).Parts.Collisions)
                (Ds3HitFilter(Ds2HitFilter(c)) < 0 ? volume : ordinary).Add(Ds2Group.Collision(c.ModelName, k));
        volume.ExceptWith(ordinary);
        return volume;
    }

    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        if (args.Contains("--volumes"))   // --volumes: every DS2 collision part of the group that isn't ordinary (filter 100), with its box
        {
            var ms = Ds2Group.Members(MapIds.Target("ds2-" + map)); if (ms.Count == 0) ms.Add(map);
            var byFilter = new SortedDictionary<string, int>();
            for (int mk = 0; mk < ms.Count; mk++)
                foreach (var c in MSB2.Read(Path.Combine(data, "map", ms[mk], ms[mk] + ".msb")).Parts.Collisions)
                {
                    string key = $"T12={c.UnkT12} T14={c.UnkT14} {(c.ModelName.StartsWith("h99") ? "h99" : "hNN")}";
                    byFilter[key] = byFilter.GetValueOrDefault(key) + 1;
                    if (c.UnkT14 == 100) continue;
                    string n = Ds2Group.Collision(c.ModelName, mk);
                    string tf = Path.Combine(Ds1Collision.ModelDir, "ds2-" + ms[0], "collision", "h", n + ".tri");
                    var pts = File.Exists(tf) ? BonfireCollection.Model.TriFile.Read(tf).SelectMany(t => new[] { t.A, t.B, t.C }).ToList() : new();
                    string box = pts.Count == 0 ? "no tri" : $"{pts.Aggregate(Vector3.Min):0} .. {pts.Aggregate(Vector3.Max):0}";
                    Console.WriteLine($"  member {mk} {c.Name} model {c.ModelName} -> {n}: T12 {c.UnkT12} T13 {c.UnkT13} T14 {c.UnkT14} -> DS3 filter {Ds3HitFilter(c.UnkT14)}; {box}");
                }
            foreach (var (key, nn) in byFilter) Console.WriteLine($"{key}: {nn}");
            return 0;
        }
        string target = MapIds.Target("ds2-" + map);
        int area = int.Parse(target[1..3]), block = int.Parse(target[4..6]);
        // every DS2 map of the slot (Ds2Group), primary first: members are moved into the primary's frame and renamed
        var members = Ds2Group.Members(target);
        if (members.Count == 0) members.Add(map);
        map = members[0];
        var srcs = members.Select(m => MSB2.Read(Path.Combine(data, "map", m, m + ".msb"))).ToList();
        var src = srcs[0];
        var m30 = MSB3.Read(Path.Combine(Program.DataDir, "map", "mapstudio", "m30_00_00_00.msb.dcx"));
        string targetVanilla = Path.Combine(Program.DataDir, "map", "mapstudio", target + ".msb.dcx");
        var vColl = (File.Exists(targetVanilla) ? MSB3.Read(targetVanilla) : m30).Parts.Collisions[0];
        var msb = new MSB3();
        var problems = new List<string>();
        var skipped = new SortedDictionary<string, int>();
        void Skip(string what) => skipped[what] = skipped.GetValueOrDefault(what) + 1;
        static string Suffix(string name, int k) => k == 0 ? name : $"{name}_{k}";
        var memberOf = new Dictionary<MSB3.Part, int>(ReferenceEqualityComparer.Instance);
        // DS2's own draw groups of map pieces and collisions (128 bits per map), remapped below
        var ds2Groups = new Dictionary<MSB3.Part, (uint[] Draw, uint[]? Disp)>(ReferenceEqualityComparer.Instance);
        var ds2CollName = new Dictionary<MSB3.Part, string>(ReferenceEqualityComparer.Instance);
        var collTri = new Dictionary<string, string>();   // collision part -> its baked triangles (world space)
        var volumeTri = new List<string>();                // DS2 special volumes left out (diagnostics only: never floor)
        // DS2 GeneratorLocation yaw psi turns a character to face compass psi (DirectX RollPitchYaw quaternion; Lordran:
        // DS2 yaw = DS1 MSB yaw + 180). DS3 MSB yaw theta on a model facing -Z (vanilla c1100 and our DS2 conversions,
        // ds2-obj-survey --facing) faces theta + 180: theta = psi - 180, else every NPC and enemy faces backwards
        static float GeneratorYaw(float psi) { float a = (psi + 180) % 360; return a > 180 ? a - 360 : a <= -180 ? a + 360 : a; }
        string Sib(string model) => $@"N:\FDP\data\Model\map\{target}\sib\{model}.sib";

        void Defaults(MSB3.Part p)
        {
            p.MapStudioLayer = 0xFFFFFFFF; p.LodParamID = -1; p.UnkE0E = -1;
            if (p.GetType().GetProperty("Gparam")?.GetValue(p) is MSB3.Part.GparamConfig g) { g.FogParamID = -1; g.LightScatteringID = -1; g.EnvMapID = -1; } // as vanilla m53 parts
            for (int i = 0; i < 8; i++) { p.DrawGroups[i] = 0; p.DispGroups[i] = 0; p.BackreadGroups[i] = 0; }
            p.DrawGroups[0] = 1;
        }

        // map pieces
        string outDir = Path.Combine(Program.BuildDir, "map", target);
        for (int gk = 0; gk < srcs.Count; gk++)
        foreach (var s in srcs[gk].Parts.MapPieces)
        {
            string model = "m" + Ds2Group.Model(s.ModelName, gk);
            if (!File.Exists(Path.Combine(outDir, $"{target}_{model[1..]}.mapbnd.dcx"))) { problems.Add($"map piece {s.Name}: {model} not built"); continue; }
            if (!msb.Models.MapPieces.Any(m => m.Name == model)) msb.Models.MapPieces.Add(new MSB3.Model.MapPiece { Name = model, SibPath = Sib(model) });
            var p = new MSB3.Part.MapPiece { Name = Suffix(s.Name, gk), ModelName = model, Position = s.Position + Ds2Group.PartDelta(members[gk], data), Rotation = s.Rotation, Scale = s.Scale, EntityID = -1 };
            Defaults(p); p.ShadowDest = true;
            msb.Parts.MapPieces.Add(p);
            memberOf[p] = gk; ds2Groups[p] = (s.DrawGroups, null);
        }

        // collisions (DS2 parts all at the origin; ds3-collision builds every h/l model of the map)
        var built = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string bhd = Path.Combine(outDir, $"h{target[1..]}.hkxbhd");
        if (File.Exists(bhd)) foreach (var f in BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files) built.Add("h" + Path.GetFileName(f.Name).Split('.')[0].Split('_')[^1]);
        for (int gk = 0; gk < srcs.Count; gk++)
        foreach (var s in srcs[gk].Parts.Collisions)
        {
            string n = Ds2Group.Collision(s.ModelName, gk);                    // h01_0100 (member k: h(01+10k)_0100)
            string model = n.Length == 8 && n[3] == '_' ? $"h{n[1..3]}{n[4..]}" : n;
            // DS2 special volumes (h99_*, hit filter != 100) are not player collision: DS2's navmesh crosses them. Placed
            // as solid filter-8 collision they walled off every Majula exit and floated a plane over the Forest tunnel
            int hitFilter = Ds3HitFilter(Ds2HitFilter(s));
            if (hitFilter < 0) { Skip($"DS2 special collision volume (DS2 hit filter {Ds2HitFilter(s)})"); volumeTri.Add(Path.Combine(Ds1Collision.ModelDir, "ds2-" + map, "collision", "h", n + ".tri")); continue; }
            if (!built.Contains(model)) { problems.Add($"collision {s.Name}: {model} not built"); continue; }
            // placements are baked into the collision models by ds2-collision; the DS3 part stays at the origin
            if (!msb.Models.Collisions.Any(m => m.Name == model)) msb.Models.Collisions.Add(new MSB3.Model.Collision { Name = model, SibPath = Sib(model) });
            var p = new MSB3.Part.Collision
            {
                Name = Suffix(s.Name, gk), ModelName = model, EntityID = -1, HitFilterID = (byte)hitFilter, SoundSpaceType = MSB3.Part.Collision.SoundSpace.NoReverb,
                MapNameID = MapIds.PlaceName(target), DisableBonfireEntityID = -1, PlayRegionID = vColl.PlayRegionID, LockCamID1 = -1, LockCamID2 = -1, UnkHitName = "",
                EnvLightMapSpotIndex = -1, ChameleonParamID = -1,
            };
            Defaults(p); p.DispGroups[0] = 1;
            p.Gparam.LightSetID = vColl.Gparam.LightSetID; vColl.SceneGparam.EventIDs.CopyTo(p.SceneGparam.EventIDs, 0); p.SceneGparam.Unk40 = vColl.SceneGparam.Unk40;
            // a merged neighbour lights and fogs with its own DS2 values (ds2-lighting writes them under this ID)
            if (gk > 0) { p.Gparam.LightSetID = Ds2Lighting.MemberValueId(gk); p.Gparam.FogParamID = Ds2Lighting.MemberValueId(gk); }
            p.ShadowSource = true; p.ShadowDest = true; p.DrawByReflectCam = true;
            msb.Parts.Collisions.Add(p);
            memberOf[p] = gk; ds2Groups[p] = (s.DrawGroups, s.DispGroups); ds2CollName[p] = s.Name;
            collTri[p.Name] = Path.Combine(Ds1Collision.ModelDir, "ds2-" + map, "collision", "h", n + ".tri");
        }

        // exit walls (ds2-exit-walls: invisible collision where a merged map leads to one not ported yet), h98_9kNN of member k
        string wallDir = Path.Combine(Ds1Collision.ModelDir, "ds2-" + map, "collision", "h");
        int exitWalls = 0;
        foreach (string wf in Directory.Exists(wallDir) ? Directory.GetFiles(wallDir, "h98_9*.tri") : Array.Empty<string>())
        {
            string n = Path.GetFileNameWithoutExtension(wf);                   // h98_9000
            string model = $"h{n[1..3]}{n[4..]}";
            if (!built.Contains(model)) { problems.Add($"exit wall {n}: {model} not built"); continue; }
            if (!msb.Models.Collisions.Any(m => m.Name == model)) msb.Models.Collisions.Add(new MSB3.Model.Collision { Name = model, SibPath = Sib(model) });
            var w = new MSB3.Part.Collision
            {
                Name = $"{n}_wall", ModelName = model, EntityID = -1, HitFilterID = 8, SoundSpaceType = MSB3.Part.Collision.SoundSpace.NoReverb,
                MapNameID = MapIds.PlaceName(target), DisableBonfireEntityID = -1, PlayRegionID = vColl.PlayRegionID, LockCamID1 = -1, LockCamID2 = -1, UnkHitName = "",
                EnvLightMapSpotIndex = -1, ChameleonParamID = -1,
            };
            Defaults(w); w.DispGroups[0] = 0;
            w.Gparam.LightSetID = vColl.Gparam.LightSetID;
            msb.Parts.Collisions.Add(w); exitWalls++;
            // the wall's member (h98_9kNN): it is solid only while that member is loaded (its hit bit, set below)
            int wk = MsbNames.Member(model);
            if (wk < members.Count) memberOf[w] = wk; else problems.Add($"exit wall {n}: member {wk} not in the group (old h98_9NNN numbering? rerun ds2-exit-walls)");
        }

        // static DS2 objects' collision and the floor patches (ds2-floor-patch: navmesh faces with no floor), one model
        // each per member: shows its member when stood on
        foreach (var (gk, n) in Enumerable.Range(0, srcs.Count).SelectMany(k => new[] { (k, Ds2StaticObjects.CollisionName(k)), (k, Ds2FloorPatch.Name(k)) }))
        {
            string model = $"h{n[1..3]}{n[4..]}";
            if (!built.Contains(model)) continue;
            if (!msb.Models.Collisions.Any(m => m.Name == model)) msb.Models.Collisions.Add(new MSB3.Model.Collision { Name = model, SibPath = Sib(model) });
            var p = new MSB3.Part.Collision
            {
                Name = Suffix($"{n}_obj", gk), ModelName = model, EntityID = -1, HitFilterID = 8, SoundSpaceType = MSB3.Part.Collision.SoundSpace.NoReverb,
                MapNameID = MapIds.PlaceName(target), DisableBonfireEntityID = -1, PlayRegionID = vColl.PlayRegionID, LockCamID1 = -1, LockCamID2 = -1, UnkHitName = "",
                EnvLightMapSpotIndex = -1, ChameleonParamID = -1,
            };
            Defaults(p);
            p.Gparam.LightSetID = gk > 0 ? Ds2Lighting.MemberValueId(gk) : vColl.Gparam.LightSetID; if (gk > 0) p.Gparam.FogParamID = Ds2Lighting.MemberValueId(gk);
            vColl.SceneGparam.EventIDs.CopyTo(p.SceneGparam.EventIDs, 0); p.SceneGparam.Unk40 = vColl.SceneGparam.Unk40;
            p.ShadowSource = true; p.ShadowDest = true;
            msb.Parts.Collisions.Add(p);
            memberOf[p] = gk;
            collTri[p.Name] = Path.Combine(Ds1Collision.ModelDir, "ds2-" + map, "collision", "h", n + ".tri");
        }

        // players: the new-game start as the default start
        msb.Models.Players.Add(new MSB3.Model.Player { Name = "c0000", SibPath = "" });
        MSB3.Part.Player Player(string name, int entity, Vector3 pos, float yaw)
        {
            var p = new MSB3.Part.Player { Name = name, ModelName = "c0000", EntityID = entity, Position = pos, Rotation = new Vector3(0, yaw, 0), Scale = Vector3.One };
            Defaults(p); p.DrawGroups[0] = 0; p.ShadowSource = true; p.ShadowDest = true; p.DrawByReflectCam = true;
            msb.Parts.Players.Add(p); return p;
        }
        var start = src.Regions.StartPoints.FirstOrDefault();
        Player("c0000_0000", -1, start?.Position ?? Vector3.Zero, start?.Rotation.Y ?? 0);

        // bonfires: DS3's own bonfire object + flame character, travel arrival point, Register Bonfire
        var vObj = m30.Parts.Objects.First(o => o.EntityID == 3001950);
        var vChr = m30.Parts.Enemies.First(e => e.EntityID == 3000950);
        var vSpawn = m30.Regions.SpawnPoints.First(r => r.EntityID == 3002950);
        var register = new List<(int Flag, int Entity)>();
        int k = 0, npcs = 0;
        // converted DS2 objects (ds2-objects: ladders), at their DS2 placement
        var objRule = File.Exists(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-objects.tsv"))
            ? File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-objects.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] == target).ToDictionary(c => c[1], c => c[2])
            : new Dictionary<string, string>();
        int objects = 0, doors = 0, staticPlaced = 0, animPlaced = 0;
        string presetCalls = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-preset-calls.tsv");
        var graves = File.Exists(presetCalls)
            ? File.ReadLines(presetCalls).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).SelectMany(c => c[5].Split(';'))
                .Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0].Contains('墓') && p[0].Contains("インスタンス") && int.TryParse(p[1], out _)).Select(p => int.Parse(p[1])).ToHashSet()
            : new HashSet<int>();
        string animRules = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-anim-objects.tsv");
        var animRule = File.Exists(animRules) ? File.ReadLines(animRules).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] == target).ToDictionary(c => c[1], c => c[2], StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        var staticObjs = Ds2StaticObjects.Models(members, data);
        var doorRule = File.Exists(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-objects.tsv"))
            ? File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-objects.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] == target && c[3] == "door").ToDictionary(c => c[1], c => c)
            : new Dictionary<string, string[]>();
        // DS3 door (High Wall o300310 3001412): its ObjAct event (entity 3003304) and common event 20005611 (flag,
        // ObjAct entity, door entity, ObjActParam) in event 0
        var vDoorAct = m30.Events.ObjActs.First(a => a.ObjActEntityID == 3003304);
        var vDoorObj = m30.Parts.Objects.First(o => o.EntityID == 3001412);
        var doorInits = new List<(int Flag, int Act, int Door, int Param)>();
        for (int gk = 0; gk < srcs.Count; gk++)
        foreach (var s0 in srcs[gk].Parts.Objects)
        {
            if (doorRule.TryGetValue(s0.ModelName, out var dr))
            {
                // DS3 door centred on the DS2 leaf (DS2's origin is the hinge), scaled to the DS2 door's height
                float h = float.Parse(dr[6]), cx = float.Parse(dr[7]);
                var vdl = new MSB3.Model.Object { Name = dr[2], SibPath = "" };
                if (!msb.Models.Objects.Any(m => m.Name == dr[2])) msb.Models.Objects.Add(vdl);
                float scale = Math.Clamp(h / 3.3f, 0.5f, 2.5f);
                var centre = Vector3.Transform(new Vector3(cx, 0, 0), Ds2Collision.Placement(Vector3.Zero, s0.Rotation, Vector3.One));
                // the door's entity from its DS2 instance ID (so ds2-events can find a key door), else the 1500+ range
                int doorEntity = Ds2Group.ObjectEntity(s0.MapObjectInstanceParamID, members) is int de && de > 0 ? de : area * 100000 + block * 10000 + 1500 + doors, actEntity = area * 100000 + block * 10000 + 3500 + doors;
                int flag = (1000 + area * 10 + block) * 10000 + 5300 + doors;
                var dp = new MSB3.Part.Object { Name = $"door_{Suffix(s0.Name, gk)}", ModelName = dr[2], EntityID = doorEntity, Position = s0.Position + Ds2Group.PartDelta(members[gk], data) + centre, Rotation = s0.Rotation, Scale = new Vector3(scale), CollisionName = "" };
                Defaults(dp); dp.DispGroups[0] = 1; dp.ShadowSource = true; dp.ShadowDest = true; dp.DrawByReflectCam = true;
                msb.Parts.Objects.Add(dp);
                memberOf[dp] = gk;
                msb.Events.ObjActs.Add(new MSB3.Event.ObjAct { Name = $"objact_{dp.Name}", EventID = vDoorAct.EventID, ObjActEntityID = actEntity, ObjActPartName = dp.Name, ObjActParamID = int.Parse(dr[4]), ObjActStateType = vDoorAct.ObjActStateType, EventFlagID = flag, PartName = dp.Name, EntityID = -1 });
                doorInits.Add((flag, actEntity, doorEntity, int.Parse(dr[4])));
                doors++;
                continue;
            }
            if (objRule.TryGetValue(s0.ModelName, out string? ds3Obj) && File.Exists(Path.Combine(Program.BuildDir, "obj", ds3Obj + ".objbnd.dcx")))
            {
                if (!msb.Models.Objects.Any(m => m.Name == ds3Obj)) msb.Models.Objects.Add(new MSB3.Model.Object { Name = ds3Obj, SibPath = "" });
                var lo = new MSB3.Part.Object { Name = Suffix(s0.Name, gk), ModelName = ds3Obj, EntityID = -1, Position = s0.Position + Ds2Group.PartDelta(members[gk], data), Rotation = s0.Rotation, Scale = s0.Scale, CollisionName = "" };
                Defaults(lo); lo.DispGroups[0] = 1; lo.ShadowSource = true; lo.ShadowDest = true; lo.DrawByReflectCam = true;
                msb.Parts.Objects.Add(lo); objects++;
                memberOf[lo] = gk;
                continue;
            }
            // an NPC's grave: DS2 shows it only once that NPC has died or moved on (【Lib】NPC：墓配置 presets); always placed,
            // the graves stood where Majula's NPCs stand (Michael 2026-10-28). Left out until the NPC presets are ported
            if (graves.Contains(s0.MapObjectInstanceParamID)) { Skip("NPC grave (shown by NPC events only)"); continue; }
            if (animRule.TryGetValue(s0.ModelName, out string? ao) && File.Exists(Path.Combine(Program.BuildDir, "obj", ao + ".objbnd.dcx")))
            {
                // a moving DS2 object (ds2-anim-objects) as a real DS3 object, entity from its DS2 instance ID so the
                // event presets can drive it
                if (!msb.Models.Objects.Any(m => m.Name == ao)) msb.Models.Objects.Add(new MSB3.Model.Object { Name = ao, SibPath = "" });
                var ap = new MSB3.Part.Object { Name = Suffix(s0.Name, gk), ModelName = ao, EntityID = Ds2Group.ObjectEntity(s0.MapObjectInstanceParamID, members), Position = s0.Position + Ds2Group.PartDelta(members[gk], data), Rotation = s0.Rotation, Scale = s0.Scale, CollisionName = "" };
                Defaults(ap); ap.ShadowSource = true; ap.ShadowDest = true; ap.DrawByReflectCam = true;
                msb.Parts.Objects.Add(ap);
                memberOf[ap] = gk; ds2Groups[ap] = (s0.DrawGroups, null);
                animPlaced++;
                continue;
            }
            if (s0.ModelName != "o00_0100")
            {
                // other DS2 objects: static scenery (Ds2StaticObjects) under their own DS2 draw groups
                if (!staticObjs.TryGetValue(s0.ModelName, out string? sm) || !File.Exists(Path.Combine(outDir, $"{target}_{sm}.mapbnd.dcx"))) { Skip($"object {s0.ModelName}"); continue; }
                string smodel = "m" + sm;
                if (!msb.Models.MapPieces.Any(m => m.Name == smodel)) msb.Models.MapPieces.Add(new MSB3.Model.MapPiece { Name = smodel, SibPath = Sib(smodel) });
                var sp = new MSB3.Part.MapPiece { Name = Suffix($"{s0.Name}_obj", gk), ModelName = smodel, Position = s0.Position + Ds2Group.PartDelta(members[gk], data), Rotation = s0.Rotation, Scale = s0.Scale, EntityID = -1 };
                Defaults(sp); sp.ShadowSource = true; sp.ShadowDest = true;
                msb.Parts.MapPieces.Add(sp);
                memberOf[sp] = gk; ds2Groups[sp] = (s0.DrawGroups, null);
                staticPlaced++;
                continue;
            }
            var s = (Position: s0.Position + Ds2Group.PartDelta(members[gk], data), s0.Rotation);
            int entity = area * 100000 + block * 10000 + 1950 + k;
            if (!msb.Models.Objects.Any(m => m.Name == "o000100")) msb.Models.Objects.Add(new MSB3.Model.Object { Name = "o000100", SibPath = "" });
            if (!msb.Models.Enemies.Any(m => m.Name == "c1000")) msb.Models.Enemies.Add(new MSB3.Model.Enemy { Name = "c1000", SibPath = "" });
            var o = new MSB3.Part.Object { Name = $"o000100_{k:0000}", ModelName = "o000100", EntityID = entity, Position = s.Position, Rotation = s.Rotation, Scale = Vector3.One, CollisionName = "" };
            Defaults(o); o.DrawGroups[0] = 1; o.ShadowDest = true;
            msb.Parts.Objects.Add(o);
            memberOf[o] = gk;
            var c = new MSB3.Part.Enemy
            {
                Name = $"c1000_{k:0000}", ModelName = "c1000", EntityID = entity - 1000, Position = s.Position - new Vector3(0, 0.5f, 0), Rotation = s.Rotation, Scale = Vector3.One,
                ThinkParamID = vChr.ThinkParamID, NPCParamID = vChr.NPCParamID, TalkID = vChr.TalkID, CharaInitID = vChr.CharaInitID, PointMoveType = vChr.PointMoveType,
                PlatoonID = vChr.PlatoonID, BackupEventAnimID = vChr.BackupEventAnimID, CollisionName = "", UnkT78 = vChr.UnkT78, UnkT84 = vChr.UnkT84,
            };
            Defaults(c); c.DrawGroups[0] = 1; c.ShadowSource = true; c.ShadowDest = true; c.DrawByReflectCam = true;
            msb.Parts.Enemies.Add(c);
            memberOf[c] = gk;
            float yaw = s.Rotation.Y * MathF.PI / 180;
            var arrival = Player($"c0000_9{k:000}", entity - 980, s.Position + new Vector3(MathF.Sin(yaw) * 2f, 0.1f, MathF.Cos(yaw) * 2f), s.Rotation.Y + 180);
            // the respawn point: a SpawnPoint region at entity + 1000 (vanilla m30 復帰ポイント 3002950 for bonfire 3001950,
            // at the arrival Player's spot). Resting registers it as the respawn; without one the bonfire never counted
            // as lit and relit on every use (Michael 2026-10-28: "endless loop relighting")
            var spawn = (MSB3.Region.SpawnPoint)vSpawn.DeepCopy();
            spawn.Name = $"spawn_{k:0000}"; spawn.EntityID = entity + 1000; spawn.Position = arrival.Position; spawn.Rotation = arrival.Rotation; spawn.ActivationPartName = ""; spawn.MapStudioLayer = 0xFFFFFFFF;
            msb.Regions.SpawnPoints.Add(spawn);
            register.Add((MapIds.BonfireFlag(area, block, k), entity));   // 1TTU5950+k: arena slots only have the 1TTU5xxx flag block (vanilla m53 uses 15305300; 2026-10-27 lesson). The relight loop (2026-10-28) was the missing SpawnPoint region, not the flag
            k++;
        }
        // DS2 pickups (ds2-treasure): DS3's treasure object o000250 at the DS2 spot + a Treasure event with its lot
        int treasures = 0;
        string treasureRules = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-treasure.tsv");
        var vTreasure = m30.Events.Treasures.First();
        if (File.Exists(treasureRules))
            foreach (var c in File.ReadLines(treasureRules).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] == target))
            {
                if (!msb.Models.Objects.Any(m => m.Name == "o000250")) msb.Models.Objects.Add(new MSB3.Model.Object { Name = "o000250", SibPath = "" });
                var to = new MSB3.Part.Object { Name = $"o000250_{treasures:0000}", ModelName = "o000250", EntityID = -1, Position = new Vector3(float.Parse(c[3]), float.Parse(c[4]), float.Parse(c[5])), Rotation = new Vector3(0, float.Parse(c[6]), 0), Scale = Vector3.One, CollisionName = "" };
                Defaults(to); to.DispGroups[0] = 1; to.ShadowDest = true;
                msb.Parts.Objects.Add(to);
                memberOf[to] = members.IndexOf(c[1]);
                msb.Events.Treasures.Add(new MSB3.Event.Treasure
                {
                    Name = $"treasure_{treasures:0000}", EventID = 100 + treasures, TreasurePartName = to.Name, PartName = to.Name, ItemLot1 = int.Parse(c[7]), ItemLot2 = -1,
                    ActionButtonParamID = vTreasure.ActionButtonParamID, PickupAnimID = vTreasure.PickupAnimID, InChest = false, StartDisabled = false, EntityID = -1,
                });
                treasures++;
            }

        // talk scripts (ds2-talk): NPC chr -> TalkID
        string talkRules = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-talk.tsv");
        var talk = File.Exists(talkRules) ? File.ReadLines(talkRules).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] == target).ToDictionary(c => c[1], c => int.Parse(c[2])) : new();
        // NPCs (Rules\ds2-npcs.tsv): converted DS2 characters at their DS2 spawn points
        foreach (var c in new[] { "ds2-npcs.tsv", "ds2-enemies.tsv" }.SelectMany(f => File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", f))).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => members.Contains(c[0])))
        {
            string chr = c[1];
            if (!File.Exists(Path.Combine(Program.BuildDir, "chr", chr, $"{chr}.chrbnd.dcx"))) { problems.Add($"NPC {c[2]}: {chr} not built"); continue; }
            if (!msb.Models.Enemies.Any(m => m.Name == chr)) msb.Models.Enemies.Add(new MSB3.Model.Enemy { Name = chr, SibPath = "" });
            var e = new MSB3.Part.Enemy
            {
                Name = $"{chr}_{msb.Parts.Enemies.Count(x => x.ModelName == chr):0000}", ModelName = chr, EntityID = -1,
                Position = new Vector3(float.Parse(c[3]), float.Parse(c[4]), float.Parse(c[5])) + Ds2Group.Delta(c[0], data), Rotation = new Vector3(0, GeneratorYaw(float.Parse(c[6])), 0), Scale = Vector3.One,
                NPCParamID = int.Parse(c[7]), ThinkParamID = int.Parse(c[8]), TalkID = talk.TryGetValue(chr, out int tk) ? tk : int.Parse(c[9]), CharaInitID = -1, BackupEventAnimID = -1, CollisionName = "",
                UnkT78 = vChr.UnkT78, UnkT84 = vChr.UnkT84,
            };
            Defaults(e); e.DrawGroups[0] = 1; e.ShadowSource = true; e.ShadowDest = true; e.DrawByReflectCam = true;
            msb.Parts.Enemies.Add(e);
            memberOf[e] = members.IndexOf(c[0]);
            npcs++;
        }

        // sound: one box over the whole map per Rules\sound.tsv row with a region type (ds2-sound put DS2's audio
        // under those template event IDs): DS3 plays a<ID> (Environment) / m<ID> (BGM) while the player is inside
        var soundRows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "sound.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] == target && c.Length > 5 && c[4].Length > 0).ToList();
        if (soundRows.Count > 0)
        {
            // the primary's own pieces only: Majula's music shouldn't follow you into the merged neighbours
            // (its far backdrop pieces, 1.4 km out, are left out: pieces within 350 m of its bonfire or start)
            var centre = src.Parts.Objects.FirstOrDefault(o => o.ModelName == "o00_0100")?.Position ?? start?.Position ?? Vector3.Zero;
            var pts = src.Parts.MapPieces.Select(p => p.Position).Where(p => new Vector2(p.X - centre.X, p.Z - centre.Z).Length() < 350).Append(centre).ToList();
            var lo = pts.Aggregate(Vector3.Min) - new Vector3(50, 50, 50); var hi = pts.Aggregate(Vector3.Max) + new Vector3(50, 50, 50);
            foreach (var c in soundRows)
                msb.Regions.Sounds.Add(new MSB3.Region.Sound
                {
                    Name = $"sound_{c[4]}_{c[5]}", SoundType = Enum.Parse<MSB3.Region.Sound.SndType>(c[4]), SoundID = int.Parse(c[5]),
                    Shape = new MSB.Shape.Box((hi - lo).X, (hi - lo).Z, (hi - lo).Y), Position = new Vector3((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2), MapStudioLayer = 0xFFFFFFFF,
                });
        }
        foreach (var _ in srcs.SelectMany(x => x.Parts.Navmeshes)) Skip("navmesh part (navmesh built separately)");
        foreach (var _ in src.Parts.ConnectCollisions) Skip("connect collision");
        foreach (var r in src.Regions.GetEntries().Where(r => r is not MSB2.Region.StartPoint)) Skip($"region {r.GetType().Name}");
        foreach (var e in src.Events.GetEntries()) Skip($"event {e.GetType().Name}");

        // Visibility, as DS2 does it (verified 2026-10-28 on DS2's own MSBs, ds2-obj-survey --ds2-cc): standing on
        // collision C of map A, DS2 has A loaded plus every map a ConnectCollision on C names, and draws the parts of
        // those loaded maps whose DrawGroups meet C's DispGroups (neighbouring maps share one bit numbering: Majula's
        // tunnel collision [1,2,3,4,36] shows 420 of Things Betwixt's 666 pieces); a ConnectCollision with its own
        // non-empty DispGroups uses those for that neighbour instead. DS2 maps overlap in space (Heide's and Huntsman's
        // Copse share ~128,000 m2 of footprint) and are never loaded together there; drawing every member at once (the
        // "arena convention", all groups 0) stacked three areas on top of each other (Michael 2026-10-28). So each
        // (member, DS2 bit) becomes one DS3 bit (bits drawn by exactly the same parts merged, 256 max), parts draw in
        // their member's bits and a collision displays its own bits for its member and for each member its
        // ConnectCollisions load. DS3 collisions not displayed are not solid either, which keeps overlapping areas apart.
        IEnumerable<int> Bits(uint[] g) => Enumerable.Range(0, g.Length * 32).Where(b => (g[b / 32] & (1u << (b % 32))) != 0);
        var collBox = new Dictionary<MSB3.Part, (Vector3 Lo, Vector3 Hi)>(ReferenceEqualityComparer.Instance);
        foreach (var c in msb.Parts.Collisions)
            if (collTri.TryGetValue(c.Name, out var tf) && File.Exists(tf))
            {
                var pts = BonfireCollection.Model.TriFile.Read(tf).SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
                if (pts.Count > 0) collBox[c] = (pts.Aggregate(Vector3.Min), pts.Aggregate(Vector3.Max));
            }
        float BoxGap((Vector3 Lo, Vector3 Hi) a, (Vector3 Lo, Vector3 Hi) b)
        {
            float dx = MathF.Max(0, MathF.Max(a.Lo.X - b.Hi.X, b.Lo.X - a.Hi.X)), dy = MathF.Max(0, MathF.Max(a.Lo.Y - b.Hi.Y, b.Lo.Y - a.Hi.Y)), dz = MathF.Max(0, MathF.Max(a.Lo.Z - b.Hi.Z, b.Lo.Z - a.Hi.Z));
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        var modelBox = new Dictionary<string, (Vector3 Lo, Vector3 Hi)>(); var modelSky = new Dictionary<string, bool>();
        (Vector3 Lo, Vector3 Hi) PieceBox(MSB3.Part.MapPiece p)
        {
            if (!modelBox.TryGetValue(p.ModelName, out var mb))
            {
                var fl = FLVER2.Read(BND4.Read(Path.Combine(outDir, $"{target}_{p.ModelName[1..]}.mapbnd.dcx")).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
                modelBox[p.ModelName] = mb = (fl.Header.BoundingBoxMin, fl.Header.BoundingBoxMax);
                modelSky[p.ModelName] = fl.Materials.Any(m => m.Name.Contains("sky", StringComparison.OrdinalIgnoreCase) || m.Textures.Any(t => Path.GetFileName(t.Path).StartsWith("sky", StringComparison.OrdinalIgnoreCase)));
            }
            var w = Ds2Collision.Placement(p.Position, p.Rotation, p.Scale);
            var corners = Enumerable.Range(0, 8).Select(i => Vector3.Transform(new Vector3((i & 1) == 0 ? mb.Lo.X : mb.Hi.X, (i & 2) == 0 ? mb.Lo.Y : mb.Hi.Y, (i & 4) == 0 ? mb.Lo.Z : mb.Hi.Z), w)).ToList();
            return (corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
        }
        // one sky dome for the group: the primary's if it has one, else the first member's (Majula has no dome of its own;
        // in DS2 the sky over it is Heide's, loaded as a neighbour). DS2 numbers skies and seas 7000+ in no fixed order
        // (Heide's: 7000 = sea, 8000 = sky): a sky is a piece whose material is "Sky" / textured sky_*. It draws in every bit.
        int skiesDropped = 0; MSB3.Part.MapPiece? dome = null;
        foreach (var p in msb.Parts.MapPieces.ToList().OrderBy(p => memberOf.GetValueOrDefault(p)))
        {
            if (!memberOf.ContainsKey(p) || !ds2Groups.ContainsKey(p) || int.Parse(p.ModelName[^4..]) < 7000) continue;
            PieceBox(p);
            if (modelSky.GetValueOrDefault(p.ModelName)) { if (dome != null) { msb.Parts.MapPieces.Remove(p); skiesDropped++; } else dome = p; }
        }
        var alive = new HashSet<MSB3.Part>(msb.Parts.GetEntries(), ReferenceEqualityComparer.Instance);
        // (member, DS2 bit) -> DS3 bit; keys drawn by exactly the same parts share one
        var drawers = new SortedDictionary<(int K, int B), List<int>>();
        var partId = new Dictionary<MSB3.Part, int>(ReferenceEqualityComparer.Instance);
        foreach (var (part, g) in ds2Groups)
        {
            if (!alive.Contains(part)) continue;
            partId[part] = partId.Count;
            foreach (int b in Bits(g.Draw)) { var key = (memberOf[part], b); if (!drawers.TryGetValue(key, out var l)) drawers[key] = l = new(); l.Add(partId[part]); }
        }
        // which members each DS2 collision loads (its ConnectCollisions), with the bits to show of each
        var ccLoads = new Dictionary<(int K, string Coll), List<(int Target, uint[] Disp)>>();
        for (int mi = 0; mi < srcs.Count; mi++)
            foreach (var cc in srcs[mi].Parts.ConnectCollisions)
            {
                int t = members.IndexOf($"m{cc.MapID[0]:00}_{cc.MapID[1]:00}_{cc.MapID[2]:00}_{cc.MapID[3]:00}");
                if (t < 0 || t == mi) continue;
                if (!ccLoads.TryGetValue((mi, cc.CollisionName), out var l)) ccLoads[(mi, cc.CollisionName)] = l = new();
                l.Add((t, cc.DispGroups));
            }
        // the (member, DS2 bit) keys each DS2 collision shows: its own display bits in its member, plus the neighbours its
        // ConnectCollisions load. (Solidity is separate, see the hit bits below.)
        int crossDisplays = 0;
        var dispKeys = new List<(MSB3.Part.Collision Coll, HashSet<(int K, int B)> Keys)>();
        var loadsOf = new Dictionary<MSB3.Part.Collision, HashSet<int>>(ReferenceEqualityComparer.Instance);
        foreach (var c in msb.Parts.Collisions)
        {
            if (!ds2Groups.TryGetValue(c, out var g) || g.Disp == null) continue;
            int cm = memberOf[c];
            var set = Bits(g.Disp).Select(b => (cm, b)).ToHashSet();
            loadsOf[c] = new HashSet<int> { cm };
            if (ds2CollName.TryGetValue(c, out var dn0) && ccLoads.TryGetValue((cm, dn0), out var loads0)) foreach (var (t, _) in loads0) loadsOf[c].Add(t);
            if (ds2CollName.TryGetValue(c, out var dn) && ccLoads.TryGetValue((cm, dn), out var loads))
                foreach (var (t, ccDisp) in loads)
                    foreach (int b in Bits(ccDisp).Any() ? Bits(ccDisp) : Bits(g.Disp)) if (set.Add((t, b))) crossDisplays++;
            dispKeys.Add((c, set));
        }
        // keys shown by exactly the same collisions are interchangeable (a part's visibility and a collision's solidity
        // only depend on which collisions show their bits): one DS3 bit per distinct set. Keys no DS2 collision shows
        // get one bit per member (shown from our whole-member collisions only).
        var shownBy = drawers.Keys.ToDictionary(k => k, _ => new List<int>());
        for (int ci = 0; ci < dispKeys.Count; ci++) foreach (var key in dispKeys[ci].Keys) if (shownBy.TryGetValue(key, out var l)) l.Add(ci);
        var keyBit = new Dictionary<(int K, int B), int>(); var sigBit = new Dictionary<string, int>();
        foreach (var (key, list) in shownBy)
        {
            string sig = list.Count == 0 ? $"none{key.K}" : string.Join(",", list);
            if (!sigBit.TryGetValue(sig, out int bit)) sigBit[sig] = bit = sigBit.Count;
            keyBit[key] = bit;
        }
        int nBits = sigBit.Count;
        // hit bits: in DS2 every collision of a LOADED map is solid (draw groups only decide what is drawn); a DS3
        // collision is solid only while the collision under the player displays one of its draw bits (seams fell into
        // the void on 2026-10-28 while collisions drew in DS2's visual bits). So member k's collisions all draw in one
        // bit H_k, shown by k's own collisions and by every collision whose ConnectCollisions load k (ds2-obj-survey
        // --seams checks every touching pair). Pieces DS2 draws with no bits draw in H_k too (shown while k is loaded).
        int H(int k) => nBits + k;
        int totalBits = nBits + members.Count;
        if (totalBits > 256) problems.Add($"draw groups: {totalBits} DS3 bits needed ({nBits} visual + {members.Count} hit), 256 available");
        void SetBit(uint[] g, int bit) { if (bit >= 0 && bit < 256) g[bit / 32] |= 1u << (bit % 32); }
        var memberBits = members.Select((_, mi) => keyBit.Where(kv => kv.Key.K == mi).Select(kv => kv.Value).Distinct().ToList()).ToList();
        foreach (var part in msb.Parts.GetEntries()) for (int i = 0; i < 8; i++) { part.DrawGroups[i] = 0; part.DispGroups[i] = 0; part.BackreadGroups[i] = 0; }
        int alwaysOn = 0;
        var collVis = new Dictionary<MSB3.Part, uint[]>(ReferenceEqualityComparer.Instance);   // a collision's DS2 draw bits, for the objects on it
        foreach (var (part, g) in ds2Groups)
        {
            if (!alive.Contains(part)) continue;
            int pm = memberOf[part];
            if (part is MSB3.Part.Collision)
            {
                var vis = new uint[8];
                foreach (int b in Bits(g.Draw)) if (keyBit.TryGetValue((pm, b), out int vb)) SetBit(vis, vb);
                collVis[part] = vis;
                SetBit(part.DrawGroups, H(pm));
                continue;
            }
            if (!Bits(g.Draw).Any()) { alwaysOn++; SetBit(part.DrawGroups, H(pm)); continue; }
            foreach (int b in Bits(g.Draw)) if (keyBit.TryGetValue((pm, b), out int bit)) SetBit(part.DrawGroups, bit);
        }
        foreach (var (c, keys) in dispKeys)
        {
            foreach (var key in keys) if (keyBit.TryGetValue(key, out int bit)) SetBit(c.DispGroups, bit);
            foreach (int k2 in loadsOf[c]) SetBit(c.DispGroups, H(k2));
        }
        // parts with no DS2 groups of their own: the sky dome in every bit; exit walls their member's hit bit; a member's
        // floor-patch and static-object collisions (one model each for the whole member) solid while it is loaded and
        // showing all of it
        if (dome != null) for (int b = 0; b < totalBits; b++) SetBit(dome.DrawGroups, b);
        foreach (var c in msb.Parts.Collisions.Where(c => !ds2Groups.ContainsKey(c)))
        {
            if (!memberOf.TryGetValue(c, out int wm)) continue;
            // an exit wall draws only in its member's hit bit (all-zero groups made it solid everywhere: the Shaded Woods
            // path's wall stood across Things Betwixt, which overlaps it); it displays nothing (never stood on)
            if (MsbNames.IsExitWall(c)) { SetBit(c.DrawGroups, H(wm)); continue; }
            SetBit(c.DrawGroups, H(wm)); SetBit(c.DispGroups, H(wm));
            foreach (int b in memberBits[wm]) SetBit(c.DispGroups, b);
        }
        foreach (var p in msb.Parts.MapPieces.Where(p => !ds2Groups.ContainsKey(p) && memberOf.ContainsKey(p))) SetBit(p.DrawGroups, H(memberOf[p]));
        // seams: a collision whose box touches (<= 1 m) a collision of a NEIGHBOURING member (one DS2 connects to it, either
        // way) keeps that member solid too. DS2's ConnectCollisions sit only on some floors of a passage; the floor
        // patches, the static-object collisions and the next floor tile over had none, and the walk test fell through
        // there (Majula -> Forest, 2026-10-29). Members DS2 never loads together (Heide's / Huntsman's Copse) stay apart.
        var neighbours = new HashSet<(int, int)>();
        foreach (var ((kk, _), list) in ccLoads) foreach (var (t, _) in list) { neighbours.Add((kk, t)); neighbours.Add((t, kk)); }
        int seamBits = 0;
        var collList = msb.Parts.Collisions.Where(c => memberOf.ContainsKey(c) && collBox.ContainsKey(c) && !MsbNames.IsExitWall(c)).ToList();
        foreach (var c in collList)
        {
            int cm = memberOf[c];
            foreach (var o in collList)
            {
                int om = memberOf[o];
                if (om == cm || !neighbours.Contains((cm, om))) continue;
                if (BoxGap(collBox[c], collBox[o]) > 1f) continue;
                int word = H(om) / 32; uint mask = 1u << (H(om) % 32);
                if ((c.DispGroups[word] & mask) == 0) { c.DispGroups[word] |= mask; seamBits++; }
            }
        }
        Console.WriteLine($"  seams: {neighbours.Count / 2} neighbouring area pairs; {seamBits} collisions now also keep a touching neighbour solid");
        var usedModels = msb.Parts.MapPieces.Select(p => p.ModelName).ToHashSet();
        msb.Models.MapPieces.RemoveAll(m => !usedModels.Contains(m.Name));
        Console.WriteLine($"  draw groups (DS2's, per member): {drawers.Count} member bits -> {nBits} visual + {members.Count} hit DS3 bits ({string.Join(", ", members.Select((m, mi) => $"{m} {memberBits[mi].Count}"))}); {alwaysOn} DS2 pieces with no groups (drawn while their area is loaded); {ccLoads.Count} DS2 connect collisions -> {crossDisplays} neighbour bits displayed; other members' sky domes dropped: {skiesDropped}");
        // every object and character names the collision it stands on, as vanilla does (High Wall's bonfire 3001950 on
        // h000200, its flame on h000201). Without it a DS3 bonfire gives no prompt (Michael 2026-10-28, Heide's
        // Tower of Flame): the nearest collision floor under the part (from 1 m above to 4 m below), else none
        var grid = new Dictionary<(int, int), List<(string Coll, BonfireCollection.Model.TriFile.Tri T)>>();
        foreach (var (cname, file) in collTri)
        {
            if (!File.Exists(file)) continue;
            foreach (var t in BonfireCollection.Model.TriFile.Read(file))
            {
                var lo = Vector3.Min(t.A, Vector3.Min(t.B, t.C)); var hi = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
                for (int gx = (int)MathF.Floor(lo.X / 4); gx <= (int)MathF.Floor(hi.X / 4); gx++)
                    for (int gz = (int)MathF.Floor(lo.Z / 4); gz <= (int)MathF.Floor(hi.Z / 4); gz++)
                        (grid.TryGetValue((gx, gz), out var l) ? l : grid[(gx, gz)] = new()).Add((cname, t));
            }
        }
        // DS2 areas overlap in space: a part's floor is looked for among its own area's collisions first
        var collMember = msb.Parts.Collisions.Where(c => memberOf.ContainsKey(c)).ToDictionary(c => c.Name, c => memberOf[c]);
        string? FloorUnder(Vector3 p, int member = -1)
        {
            if (member >= 0 && FloorIn(p, member) is string own) return own;
            return FloorIn(p, -1);
        }
        string? FloorIn(Vector3 p, int member)
        {
            if (!grid.TryGetValue(((int)MathF.Floor(p.X / 4), (int)MathF.Floor(p.Z / 4)), out var cell)) return null;
            string? best = null; float bestY = float.MinValue;
            foreach (var (c, t) in cell)
            {
                if (member >= 0 && collMember.GetValueOrDefault(c, -1) != member) continue;
                // barycentric in XZ
                float d = (t.B.Z - t.C.Z) * (t.A.X - t.C.X) + (t.C.X - t.B.X) * (t.A.Z - t.C.Z);
                if (MathF.Abs(d) < 1e-6f) continue;
                float u = ((t.B.Z - t.C.Z) * (p.X - t.C.X) + (t.C.X - t.B.X) * (p.Z - t.C.Z)) / d;
                float v = ((t.C.Z - t.A.Z) * (p.X - t.C.X) + (t.A.X - t.C.X) * (p.Z - t.C.Z)) / d;
                if (u < 0 || v < 0 || u + v > 1) continue;
                float y = u * t.A.Y + v * t.B.Y + (1 - u - v) * t.C.Y;
                if (y > p.Y + 1 || y < p.Y - 4 || y <= bestY) continue;
                bestY = y; best = c;
            }
            return best;
        }
        int linked = 0, unlinked = 0; var unlinkedAt = new List<(MSB3.Part Part, Vector3 At)>();
        foreach (var part in msb.Parts.Objects.Cast<MSB3.Part>().Concat(msb.Parts.Enemies))
        {
            string? c = FloorUnder(part.Position, memberOf.TryGetValue(part, out int pm) ? pm : -1);
            if (c == null) { unlinked++; unlinkedAt.Add((part, part.Position)); continue; }
            if (part is MSB3.Part.Object o) o.CollisionName = c; else if (part is MSB3.Part.Enemy e) e.CollisionName = c;
            linked++;
        }
        // of those, the ones over a DS2 special volume (which is not floor: e.g. Majula's filter-1 plane)
        var volProbe = new Lordran.Tools.Build.Maps.FloorProbe(volumeTri.Where(File.Exists).SelectMany(f => BonfireCollection.Model.TriFile.Read(f).Select(t => new Lordran.Tools.Build.Maps.FloorProbe.Tri(t.A, t.B, t.C, Path.GetFileNameWithoutExtension(f)))));
        int overVolume = unlinkedAt.Count(u => volProbe.Down(u.At.X, u.At.Z).Any(h => h.Y <= u.At.Y + 1 && h.Y >= u.At.Y - 4));
        Console.WriteLine($"  floor collisions: {linked} objects/characters linked, {unlinked} with none under them ({overVolume} of those over a DS2 special volume only; special volumes are never floor)");
        if (args.Contains("--verbose")) foreach (var (up, at) in unlinkedAt) Console.WriteLine($"    no floor: {up.ModelName} at {at:0.0}");
        // objects draw in their floor collision's bits (vanilla objects carry draw groups; characters and players don't:
        // DS3 keeps a character active by the collision it names); no floor -> their member's bits, else all
        var collByName = msb.Parts.Collisions.ToDictionary(c => c.Name);
        foreach (var o in msb.Parts.Objects)
        {
            for (int i = 0; i < 8; i++) o.DrawGroups[i] = 0;
            if (o.CollisionName != "" && collByName.TryGetValue(o.CollisionName, out var fc)) { if (collVis.TryGetValue(fc, out var vis) && vis.Any(x => x != 0)) { vis.CopyTo(o.DrawGroups, 0); continue; } if (memberOf.TryGetValue(fc, out int fm)) { SetBit(o.DrawGroups, H(fm)); continue; } }
            var bits = memberOf.TryGetValue(o, out int om) ? new List<int> { H(om) } : Enumerable.Range(nBits, members.Count).ToList();
            foreach (int b in bits) SetBit(o.DrawGroups, b);
        }
        foreach (var part in msb.Parts.Enemies.Cast<MSB3.Part>().Concat(msb.Parts.Players)) for (int i = 0; i < 8; i++) { part.DrawGroups[i] = 0; part.DispGroups[i] = 0; }
        foreach (var o in msb.Parts.Objects.Where(o => o.ModelName == "o000100" && o.CollisionName == "")) problems.Add($"bonfire {o.Name}: no collision under it");
        foreach (var m in msb.Models.MapPieces) { m.UnkT02 = false; m.UnkT03 = false; }
        Console.WriteLine($"  part names: {MsbNames.Vanilla(msb, problems)} renamed to the vanilla {{model}}_NNNN form (the engine loads map piece files by part name)");
        var names = msb.Parts.GetEntries().Select(p => p.Name).ToList();
        if (names.Count != names.Distinct().Count()) problems.Add("duplicate part names");
        var models = msb.Models.GetEntries().Select(m => m.Name).ToHashSet();
        foreach (var p in msb.Parts.GetEntries()) if (!models.Contains(p.ModelName)) problems.Add($"part {p.Name}: model {p.ModelName} missing");
        string msbOut = Path.Combine(Program.BuildDir, "map", "mapstudio"); Directory.CreateDirectory(msbOut);
        // region Unk2C = the region's index in the file (vanilla: env points 0.., every region numbered in order)
        int ri = 0;
        foreach (var r in msb.Regions.GetEntries()) r.Unk2C = ri++;
        string outPath = Path.Combine(msbOut, $"{target}.msb.dcx");
        msb.Write(outPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        if (MSB3.Read(outPath).Parts.GetEntries().Count != msb.Parts.GetEntries().Count) problems.Add("MSB doesn't read back");

        // event 0: Register Bonfire for each bonfire (DS3 2009[3]: flag, entity, reaction distance, angle, kindling)
        var d3 = new Emedf("ds3");
        var def = d3.ByKey[(2009, 3)];
        var off = Emedf.Offsets(def);
        var emevd = new EMEVD(EMEVD.Game.DarkSouls3) { Format = EMEVD.Read(Path.Combine(Program.DataDir, "event", "m30_00_00_00.emevd.dcx")).Format };
        var ev0 = new EMEVD.Event(0, EMEVD.Event.RestBehaviorType.Default);
        foreach (var (flag, entity) in register)
        {
            var a = new byte[(off[^1] + 4 + 3) / 4 * 4];
            BitConverter.TryWriteBytes(a.AsSpan(off[0]), flag); BitConverter.TryWriteBytes(a.AsSpan(off[1]), entity);
            BitConverter.TryWriteBytes(a.AsSpan(off[2]), 5f); BitConverter.TryWriteBytes(a.AsSpan(off[3]), 180f); BitConverter.TryWriteBytes(a.AsSpan(off[4]), 0);
            ev0.Instructions.Add(new EMEVD.Instruction(2009, 3, a));
        }
        // doors: InitializeCommonEvent(20005611, flag, ObjAct entity, door entity, ObjActParam), as vanilla High Wall
        var vInit = EMEVD.Read(Path.Combine(Program.DataDir, "event", "m30_00_00_00.emevd.dcx")).Events.First(e => e.ID == 0).Instructions
            .First(i => i.Bank == 2000 && i.ID == 6 && i.ArgData.Length >= 20 && BitConverter.ToInt32(i.ArgData, 0) == 20005611);
        foreach (var (flag, act, doorE, param) in doorInits)
        {
            var a = (byte[])vInit.ArgData.Clone();
            BitConverter.TryWriteBytes(a.AsSpan(4), flag); BitConverter.TryWriteBytes(a.AsSpan(8), act); BitConverter.TryWriteBytes(a.AsSpan(12), doorE); BitConverter.TryWriteBytes(a.AsSpan(16), param);
            ev0.Instructions.Add(new EMEVD.Instruction(2000, 6, a));
        }
        emevd.Events.Add(ev0);
        string evOut = Path.Combine(Program.BuildDir, "event"); Directory.CreateDirectory(evOut);
        emevd.Write(Path.Combine(evOut, $"{target}.emevd.dcx"), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));

        // the bonfire flame (c1000) thinks with battle goal 11000, which the map's luabnd must register: arena slots
        // ship none, so the slot gets vanilla m30's (DS3's own scripts, names moved to the target map)
        var lua = BND4.Read(Path.Combine(Program.DataDir, "script", "m30_00_00_00.luabnd.dcx"));
        foreach (var f in lua.Files) f.Name = f.Name.Replace("m30_00_00_00", target);
        string luaOut = Path.Combine(Program.BuildDir, "script"); Directory.CreateDirectory(luaOut);
        lua.Write(Path.Combine(luaOut, $"{target}.luabnd.dcx"), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));

        Console.WriteLine($"{string.Join(" + ", members)} -> {target}: {msb.Parts.MapPieces.Count} map pieces, {msb.Parts.Collisions.Count} collisions ({exitWalls} exit walls), {objects} objects, {doors} doors, {treasures} pickups, {npcs} NPCs, {k} bonfires (entities {string.Join(",", register.Select(r => r.Entity))}), start {start?.Position}; event 0 registers them -> {outPath}");
        Console.WriteLine("not yet ported: " + string.Join(", ", skipped.Select(s => $"{s.Key} x{s.Value}")));
        foreach (var p in problems.Take(15)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }
}
