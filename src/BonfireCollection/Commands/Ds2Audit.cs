using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-audit MAP: every check the merged DS2 slot has needed so far, per member area, on the built files, so a class of
/// problem is found in all areas before anyone loads in (Michael 2026-10-28: "a conversion tool that understands how
/// all the areas of DS2 work and bridges them over properly"). Checks:
/// - visibility: pieces no collision shows; collisions showing nothing of their own area; collisions showing another
///   area's pieces (only through an explicit DS2 ConnectCollision); sky/sea shown wherever the area is;
/// - floors: objects and characters with no CollisionName; bonfires registered in event 0, linked, with a flame;
/// - baked lighting: the slot's probes, lightmap table and reflection cubemaps are ours, not the vanilla slot's;
/// - textures: placed pieces using the neutral grey fallback albedo (a warning: DS2 itself names a few textures it never ships);
/// - travel: every bonfire has a BonfireWarpParam row (Rules\travel.tsv);
/// - collision: no DS2 special volume (h99, DS2 hit filter != 100) placed; each exit wall solid only in its own area (its
///   hit bit) and none standing on another area's navmesh.
/// Exit 2 when anything is flagged. Walkability has its own checks (nav-coll-check, nav-reach).
/// </summary>
public static class Ds2Audit
{
    public static int Run(string[] args)
    {
        string map = args[1];
        string target = MapIds.Target("ds2-" + map), area = target[..3];
        var members = Ds2Group.Members(target);
        if (members.Count == 0) members.Add(map);
        var msb = MSB3.Read(Path.Combine(Program.BuildDir, "map", "mapstudio", $"{target}.msb.dcx"));
        var flags = new List<string>();
        static bool Any(uint[] a, uint[] b) { for (int i = 0; i < 8; i++) if ((a[i] & b[i]) != 0) return true; return false; }
        int MemberOf(MSB3.Part p) => MsbNames.Member(p.ModelName);
        bool Sky(MSB3.Part.MapPiece p) => int.Parse(p.ModelName[^4..]) >= 7000;

        var colls = msb.Parts.Collisions.Where(c => !MsbNames.IsExitWall(c)).ToList();
        var pieces = msb.Parts.MapPieces;
        var report = members.Select(_ => new Dictionary<string, int>()).ToList();
        void Count(int k, string what, int n = 1) { k = Math.Clamp(k, 0, report.Count - 1); report[k][what] = report[k].GetValueOrDefault(what) + n; }

        // visibility: DS2's own groups per member (ds2-msb). Every piece and object draws in some bit (else never seen),
        // every collision displays its own bits (else it isn't solid under the player), no collision displays bits of
        // two members whose areas DS2 never loads together, and characters/players carry none (as vanilla)
        bool Meets(uint[] a, uint[] b) { for (int i = 0; i < 8; i++) if ((a[i] & b[i]) != 0) return true; return false; }
        int hidden = msb.Parts.MapPieces.Cast<MSB3.Part>().Concat(msb.Parts.Objects).Count(p => p.DrawGroups.All(x => x == 0));
        Count(0, "pieces/objects in no group (always drawn)", hidden);
        int notSelf = msb.Parts.Collisions.Count(c => c.DrawGroups.Any(x => x != 0) && !Meets(c.DrawGroups, c.DispGroups) && !MsbNames.IsExitWall(c));
        if (notSelf > 0) flags.Add($"{notSelf} collisions don't display their own draw bits (hollow when stood on)");
        int shownNowhere = msb.Parts.MapPieces.Count(p => p.DrawGroups.Any(x => x != 0) && !msb.Parts.Collisions.Any(c => Meets(p.DrawGroups, c.DispGroups)));
        if (shownNowhere > 0) flags.Add($"{shownNowhere} pieces no collision displays (never visible)");
        foreach (var c in colls)
        {
            var shown = Enumerable.Range(0, members.Count).Where(k => msb.Parts.Collisions.Any(o => MemberOf(o) == k && !MsbNames.IsExitWall(o) && o.DrawGroups.Any(x => x != 0) && Meets(o.DrawGroups, c.DispGroups))).ToList();
            Count(MemberOf(c), $"collisions showing {shown.Count} areas");
        }
        foreach (var c in colls) Count(MemberOf(c), "collisions");
        foreach (var p in pieces) Count(MemberOf(p), "pieces");
        Count(0, "sky/sea pieces (m7xxx/m8xxx)", pieces.Count(Sky));
        // floors
        foreach (var o in msb.Parts.Objects) if (o.CollisionName == "") Count(MemberOfPos(o.Position), "objects with no floor collision");
        foreach (var e in msb.Parts.Enemies) if (e.CollisionName == "") Count(MemberOfPos(e.Position), "characters with no floor collision");
        int MemberOfPos(Vector3 pos)
        {
            var near = colls.Where(c => c.Name.Length > 0).Select(c => c.Name).FirstOrDefault();
            // nearest map piece's area
            var p = pieces.OrderBy(x => Vector3.DistanceSquared(x.Position, pos)).FirstOrDefault();
            return p == null ? 0 : MemberOf(p);
        }
        var ev = EMEVD.Read(Path.Combine(Program.BuildDir, "event", $"{target}.emevd.dcx"));
        var registered = ev.Events.First(e => e.ID == 0).Instructions.Where(i => i.Bank == 2009 && i.ID == 3).Select(i => BitConverter.ToInt32(i.ArgData, 4)).ToHashSet();
        var travel = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "travel.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => int.Parse(l.Split('\t')[1])).ToHashSet();
        var triCache = new Dictionary<string, List<BonfireCollection.Model.TriFile.Tri>>();
        bool otherFloorUnder(MSB3.Part.Collision c, Vector3 p)
        {
            string tri = Path.Combine(Ds1Collision.ModelDir, "ds2-" + members[0], "collision", "h", $"{c.ModelName[..3]}_{c.ModelName[3..]}.tri");
            if (!triCache.TryGetValue(tri, out var ts)) triCache[tri] = ts = File.Exists(tri) ? BonfireCollection.Model.TriFile.Read(tri) : new();
            foreach (var t in ts)
            {
                float d = (t.B.Z - t.C.Z) * (t.A.X - t.C.X) + (t.C.X - t.B.X) * (t.A.Z - t.C.Z);
                if (MathF.Abs(d) < 1e-6f) continue;
                float u = ((t.B.Z - t.C.Z) * (p.X - t.C.X) + (t.C.X - t.B.X) * (p.Z - t.C.Z)) / d, v = ((t.C.Z - t.A.Z) * (p.X - t.C.X) + (t.A.X - t.C.X) * (p.Z - t.C.Z)) / d;
                if (u < 0 || v < 0 || u + v > 1) continue;
                float y = u * t.A.Y + v * t.B.Y + (1 - u - v) * t.C.Y;
                if (y < p.Y + 1 && y > p.Y - 15) return true;
            }
            return false;
        }
        foreach (var o in msb.Parts.Objects.Where(o => o.ModelName == "o000100"))
        {
            int k = MemberOfPos(o.Position);
            Count(k, "bonfires");
            if (!registered.Contains(o.EntityID)) flags.Add($"bonfire {o.EntityID}: not registered in event 0");
            if (o.CollisionName == "") flags.Add($"bonfire {o.EntityID}: no floor collision");
            if (!msb.Parts.Enemies.Any(e => e.EntityID == o.EntityID - 1000 && e.CollisionName != "")) flags.Add($"bonfire {o.EntityID}: flame missing or without floor");
            if (!travel.Contains(o.EntityID)) flags.Add($"bonfire {o.EntityID}: no travel row");
            if (!msb.Regions.SpawnPoints.Any(r => r.EntityID == o.EntityID + 1000)) flags.Add($"bonfire {o.EntityID}: no SpawnPoint region at {o.EntityID + 1000} (resting can't register it; relights every time)");
            if (!msb.Parts.Players.Any(p => p.EntityID == o.EntityID - 980)) flags.Add($"bonfire {o.EntityID}: no arrival Player part at {o.EntityID - 980}");
            // the floor named under it must exist and be its own area's (the lighting it picks follows that collision)
            var floor = colls.FirstOrDefault(c => c.Name == o.CollisionName);
            if (floor != null && MemberOf(floor) != MemberOfPos(o.Position)) flags.Add($"bonfire {o.EntityID}: stands on another area's collision {floor.Name}");
        }
        // DS2 special volumes (h99_*, DS2 hit filter != 100) are never placed: DS2's navmesh crosses them (walls across
        // Majula's exits, a plane over the Forest tunnel floor)
        var volumes = Ds2Msb.SpecialVolumes(members, Ds2Collision.DefaultData);
        var placedVolumes = msb.Parts.Collisions.Where(c => volumes.Contains($"{c.ModelName[..3]}_{c.ModelName[3..]}")).ToList();
        if (placedVolumes.Count > 0)
            flags.Add($"{placedVolumes.Count} DS2 special volumes placed as collision (hit filters {string.Join(",", placedVolumes.Select(c => c.HitFilterID).Distinct())}): {string.Join(", ", placedVolumes.Take(6).Select(c => c.Name))}{(placedVolumes.Count > 6 ? ", ..." : "")}");
        // exit walls: each solid only while its member is loaded (draws exactly in that member's hit bit, never all-zero =
        // solid everywhere), and none stands on another member's navmesh (overlapping DS2 maps: the Shaded Woods path's
        // wall stood across Things Betwixt's walkway)
        string modelDir = Path.Combine(Ds1Collision.ModelDir, "ds2-" + members[0]);
        var walls = msb.Parts.Collisions.Where(MsbNames.IsExitWall).ToList();
        Ds2ExitWalls.NavIndex? navIndex = walls.Count > 0 && Directory.Exists(Path.Combine(modelDir, "navmesh")) ? new Ds2ExitWalls.NavIndex(Ds2ExitWalls.ReadNavs(modelDir)) : null;
        foreach (var w in walls)
        {
            int wk = MemberOf(w);
            Count(wk, "exit walls");
            if (w.DrawGroups.All(x => x == 0)) flags.Add($"exit wall {w.Name}: no draw groups (solid in every area)");
            else if (w.DrawGroups.Sum(x => System.Numerics.BitOperations.PopCount(x)) != 1) flags.Add($"exit wall {w.Name}: draws in {w.DrawGroups.Sum(x => System.Numerics.BitOperations.PopCount(x))} bits, not only its area's hit bit");
            if (!msb.Parts.Collisions.Any(c => !MsbNames.IsExitWall(c) && MemberOf(c) == wk && Meets(c.DrawGroups, w.DrawGroups))) flags.Add($"exit wall {w.Name}: its bit is not area {wk}'s hit bit");
            string tf = Path.Combine(modelDir, "collision", "h", $"{w.ModelName[..3]}_{w.ModelName[3..]}.tri");
            if (navIndex == null || !File.Exists(tf)) continue;
            // ds2-exit-walls writes 4 triangles per navmesh edge; the first one's A-B is the edge 0.5 m down: raised back,
            // its midpoint and both ends are tested against the other members' navmeshes (1 m)
            int crossing = 0; Vector3 at = default; var otherMembers = new SortedSet<int>();
            var wt = BonfireCollection.Model.TriFile.Read(tf);
            for (int i = 0; i + 3 < wt.Count; i += 4)
            {
                var up = new Vector3(0, 0.5f, 0);
                Vector3 a = wt[i].A + up, b = wt[i].B + up, mid = (a + b) / 2;
                int om = navIndex.OtherMemberNear(mid, wk, 1f);
                if (om < 0 && navIndex.OtherMemberNear(a, wk, 1f) is int oa && oa >= 0 && navIndex.OtherMemberNear(b, wk, 1f) >= 0) om = oa;
                if (om >= 0) { crossing++; at = mid; otherMembers.Add(om); }
            }
            if (crossing > 0) flags.Add($"exit wall {w.Name} (area {wk}): {crossing} of {wt.Count / 4} segments on the navmesh of area {string.Join(",", otherMembers)} (e.g. {at:0.0})");
        }
        // doors: DS2 doors open from both sides; DS3's one-sided door ObjActs (spQualifiedType 2, "Does not open from this
        // side": 300310, 300300, 300320 ...) shut them from one side
        var oneSided = new HashSet<int> { 300300, 300310, 300320, 310301, 310310, 332100, 340320, 350300, 370301, 370302, 450300, 450320, 510310 };
        foreach (var a in msb.Events.ObjActs.Where(a => oneSided.Contains(a.ObjActParamID))) flags.Add($"door {a.ObjActPartName}: one-sided ObjAct {a.ObjActParamID}");
        // moving / event objects: never also baked into the static-object collision (a closed copy of every gate)
        string animRules = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-anim-objects.tsv");
        if (File.Exists(animRules))
        {
            var animModels = File.ReadLines(animRules).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')[1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var m in Ds2StaticObjects.Models(members, Ds2Collision.DefaultData).Keys.Where(animModels.Contains)) flags.Add($"object {m}: both a DS3 object and static scenery/collision");
        }
        // map textures sized like vanilla: past ~600 MB in one archive DS3 stopped loading them (tex-rebalance)
        foreach (string tb in Directory.GetFiles(Path.Combine(Program.BuildDir, "map", area), $"{area}_*.tpfbdt"))
            if (new FileInfo(tb).Length > 160L * 1048576) flags.Add($"{Path.GetFileName(tb)}: {new FileInfo(tb).Length / 1048576} MB, more than a vanilla texture archive (run tex-rebalance)");
        // every texture's TPF mip count matches its DDS (a mismatch doesn't load: flat cream surfaces)
        int mipBad = 0;
        foreach (string th in Directory.GetFiles(Path.Combine(Program.BuildDir, "map", area), $"{area}_00*.tpfbhd"))
            foreach (var f in BXF4.Read(th, Path.ChangeExtension(th, ".tpfbdt")).Files)
                foreach (var t in TPF.Read(f.Bytes).Textures)
                    if (t.Mipmaps != Math.Max(1, BitConverter.ToInt32(t.Bytes, 28))) mipBad++;
        if (mipBad > 0) flags.Add($"{mipBad} map textures whose TPF mip count differs from the DDS (they won't load)");
        // bonfires: the travel row's flag is the bonfire's own lit flag (a foreign flag = no "rest" prompt)
        var travelFlags = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "travel.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToDictionary(c => int.Parse(c[1]), c => int.Parse(c[2]));
        var regFlags = ev.Events.First(e => e.ID == 0).Instructions.Where(i => i.Bank == 2009 && i.ID == 3).ToDictionary(i => BitConverter.ToInt32(i.ArgData, 4), i => BitConverter.ToInt32(i.ArgData, 0));
        foreach (var (ent, f) in regFlags) if (travelFlags.TryGetValue(ent, out int tf) && tf != f) flags.Add($"bonfire {ent}: travel row flag {tf} is not its lit flag {f}");
        // baked lighting
        foreach (var (file, what) in new[] { ($@"map\{area}_00_00_00\{area}_00_00_00_0000.btpb.dcx", "light probes"), ($@"map\{area}_00_00_00\{area}_00_00_00_0000.btab.dcx", "lightmap table"), ($@"map\{area}\{area}_envmap.tpf.dcx", "reflection cubemaps") })
            if (!File.Exists(Path.Combine(Program.BuildDir, file))) flags.Add($"{what}: the vanilla {area} file is still in force ({file})");
        if (msb.Regions.EnvironmentMapPoints.Count < members.Count) flags.Add($"env points: {msb.Regions.EnvironmentMapPoints.Count} for {members.Count} areas");
        // grey fallback textures on placed pieces
        string greyTex = $"{target[..6]}_ds2_grey";
        var greyModels = new HashSet<string>();
        var dolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // DOL lightmaps the built pieces name (Ds2Gi)
        var lmModels = new Dictionary<string, string>();                         // lightmapped model -> its DOL1 map
        // static DS2 objects (m7NNNNN): the built mesh must be the DS2 object the number stands for (its root node is
        // named after the DS2 model). A shifted numbering once put Majula's dead tree o00_9070 in the Far Fire (2026-10-29)
        var staticOf = Ds2StaticObjects.Models(members, Ds2Collision.DefaultData).ToDictionary(kv => "m" + kv.Value, kv => kv.Key);
        int wrongStatic = 0;
        foreach (var model in pieces.Select(p => p.ModelName).Distinct())
        {
            string path = Path.Combine(Program.BuildDir, "map", target, $"{target}_{model[1..]}.mapbnd.dcx");
            if (!File.Exists(path)) { flags.Add($"model {model}: not built"); continue; }
            var fl = FLVER2.Read(BND4.Read(path).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
            if (fl.Materials.Any(m => m.Textures.Any(t => t.Path.Contains(greyTex, StringComparison.OrdinalIgnoreCase)))) greyModels.Add(model);
            foreach (var t in fl.Materials.SelectMany(m => m.Textures).Where(t => t.ParamName.StartsWith("g_DOLTexture"))) dolNames.Add(Path.GetFileNameWithoutExtension(t.Path));
            foreach (var m in fl.Materials.Where(m => m.MTD.Contains("_l.mtd") || m.MTD.Contains("_l_al.mtd"))) lmModels[model] = m.Textures.First(t => t.ParamName == "g_DOLTexture1").Path;
            if (staticOf.TryGetValue(model, out var ds2) && fl.Nodes.Count > 0 && !fl.Nodes[0].Name.Equals(ds2, StringComparison.OrdinalIgnoreCase))
            { wrongStatic++; if (wrongStatic <= 5) flags.Add($"static object piece {model} should be DS2 {ds2} but its mesh is {fl.Nodes[0].Name}"); }
        }
        if (wrongStatic > 5) flags.Add($"... {wrongStatic} static object pieces carry another object's mesh (rebuild ds2-map-pieces)");
        foreach (var p in pieces.Where(p => greyModels.Contains(p.ModelName))) Count(MemberOf(p), "placed pieces with a grey (missing) albedo");

        // baked GI (Ds2Gi): every DOL map a piece names, and every btab row's atlas, is in our gi_env; multi-placed DS2
        // models whose parts have no atlasinfo row stay unlit (DS2 data gap: listed, not flagged)
        foreach (var p in pieces.Where(p => lmModels.ContainsKey(p.ModelName))) Count(MemberOf(p), "placed pieces lightmapped (DS2 GI)");
        string giEnv = Path.Combine(Program.BuildDir, "map", area, $"gi_env_{area}.tpfbhd");
        if (dolNames.Count > 0 || lmModels.Count > 0)
        {
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(giEnv)) { using var gr = new BXF4Reader(giEnv, Path.ChangeExtension(giEnv, ".tpfbdt")); foreach (var h in gr.Files) have.Add(Path.GetFileName(h.Name).Split('.')[0]); }
            else flags.Add($"lightmapped pieces but no {giEnv} (run ds2-gi)");
            var btabPath = Path.Combine(Program.BuildDir, "map", $"{area}_00_00_00", $"{area}_00_00_00_0000.btab.dcx");
            var atlasNames = File.Exists(btabPath) ? BTAB.Read(btabPath).Entries.Select(e => (Part: e.PartName, Name: pieces.FirstOrDefault(p => p.Name == e.PartName) is { } pp && lmModels.TryGetValue(pp.ModelName, out var d) ? $"{Path.GetFileNameWithoutExtension(d)}_atlas{e.AtlasID:000}" : null)).ToList() : new();
            int badRows = atlasNames.Count(a => a.Name == null);
            if (badRows > 0) flags.Add($"lightmap table: {badRows} rows name a part that isn't a lightmapped piece");
            var wanted = dolNames.Concat(atlasNames.Where(a => a.Name != null).Select(a => a.Name!)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // atlas parts use only the atlases: the model's own map may legitimately be absent then
            var missingDol = wanted.Where(n => !have.Contains(n) && !(n.Contains("_dol_0") && !n.Contains("_atlas") && have.Any(h => h.StartsWith(n + "_atlas", StringComparison.OrdinalIgnoreCase)))).ToList();
            foreach (var n in missingDol.Take(10)) flags.Add($"lightmap {n} named but not in gi_env_{area}");
            if (missingDol.Count > 10) flags.Add($"... {missingDol.Count - 10} more lightmaps missing");
            Console.WriteLine($"  GI: {lmModels.Count} lightmapped models, {wanted.Count} DOL maps named ({atlasNames.Count} btab rows), {missingDol.Count} missing in gi_env");
        }
        foreach (var m in Ds2Gi.Plan(members, Ds2Collision.DefaultData).Values.Where(m => m.Placed > 1 && m.PartsWithoutRow > 0 && !m.Lightmapped).OrderBy(m => m.K).ThenBy(m => m.Ds2))
            Console.WriteLine($"  i GI data gap: {m.Map} {m.Ds2} (m{m.Ds3}) placed {m.Placed}x, {m.PartsWithoutRow} parts without an atlasinfo row: left unlit");

        for (int k = 0; k < members.Count; k++)
            Console.WriteLine($"{members[k]}: {string.Join(", ", report[k].OrderBy(x => x.Key).Select(x => $"{x.Key} {x.Value}"))}");
        foreach (var f in flags.Take(40)) Console.WriteLine("  ! " + f);
        if (flags.Count > 40) Console.WriteLine($"  ... {flags.Count - 40} more");
        bool bad = flags.Count > 0 || report.Any(r => r.Keys.Any(k => k.StartsWith("pieces never") || k.StartsWith("collisions showing none") || k.StartsWith("collisions without")));
        Console.WriteLine($"{target}: audit {(bad ? "FLAGGED" : "clean")}");
        return bad ? 2 : 0;
    }
}
