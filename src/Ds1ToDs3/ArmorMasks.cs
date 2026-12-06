using System.Numerics;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// fit-ds3-armor-masks [--reg Data0.bdt] [--parts DIR;DIR] [--apply 1]: the DS3 display masks and model gender of every
/// ported armour row (GearPort's DS1 pieces 110M-119M, Bonfire's DS2 pieces 120M-129M), from the piece's own mesh.
/// <para>
/// Why (run 22, 2026-11-16, Michael: "Some of the Armor inside Ds3 is invisible and makes the player partly invisble"):
/// EquipParamProtector Mask00-97 = 1 HIDES the #NN# sections of the other worn parts, the face (#0-4, fg parts) and the
/// hair (#60-69) (vanilla: closed helms set 1111, open crowns 0000). A port took all 98 from a template row picked by DS1
/// hiding flags, not by its own shape, so 163 of 194 ported helms hid the face (open hoods and hats showed no face) and
/// ported chests/legs/gauntlets hid sections of vanilla pieces they don't cover (holes when mixed). And 11 of Bonfire's DS2
/// rows said gender 3 (split M/F) with no _F_ part, so a female character drew nothing in that slot.
/// </para>
/// Rules (the piece's male part, bind pose; references are DS3's own parts in data\ds3\parts):
/// <list type="bullet">
/// <item>face #0-3: hidden when the source game hides it under that helm (DS1: invisibleFlag12/13; DS2: its interfere row
/// culls group 28 or 29, see Ds2FaceHidden; a visor's slit lets the rays below through: the Silver Knight Helm and DS2 Drangleic Helm showed a
/// face inside, 2026-11-16 launcher sweep and game boot), or when the helm closes over the face: Rays 18 cm forward (-Z) from the central lower front of
/// the default face (fg_a_0100: |x| &lt; 3.5 cm, below the median height; a hood's brim covers the forehead, a visor covers
/// these): closed when half or more hit the helm. On DS3's own helms 85% agree with FromSoftware's face masks (closed 1111x vs
/// open 00000); each disagreement shows a face under a covering helm or hides one behind it, never hides an open face.
/// Closed = 1,1,1,1,0 (the common closed pattern);</item>
/// <item>helm, hair #60-69: hidden when half or more of that group's reference points are covered (a ray along the point's
/// normal hits the helm within 25 cm);</item>
/// <item>every other group (DS3's naked body #5-19 under the armour, sections of the other slots' parts): hidden when 90% or
/// more is covered, or, where the template already hid it, when the port covers it at least 75% as well as the median DS3
/// piece of that slot that hides it (gauntlets cover only ~35% of #11 forearm+hand by this measure, yet FromSoftware hides it
/// under 70 of 86). A section the piece leaves bare stays drawn, so the body has no holes; where the port does cover it,
/// FromSoftware's hiding is kept, so the naked body does not poke through. The naked body (fc_m_0000) is #3 head, #4-5
/// neck, #6-8 torso and shoulders, #9 upper arms, #10 elbows, #11 forearms and hands, #12-13 hips and thighs, #14-15 legs,
/// #16 feet, #18-19 crotch and waist, #78 back;</item>
/// <item>weapon groups #81 and up (sheaths, quivers): the template's value;</item>
/// <item>gender 3 (split) without an _F_ part: gender 4 (shared: the _M_ part for both), as 352 vanilla rows do.</item>
/// </list>
/// Writes out/ds3/armor-masks.tsv (row, before, after). Without --apply 1 it only reports.
/// </summary>
public static class ArmorMasks
{
    static readonly string[] Prefix = ["hd", "bd", "am", "lg"];
    public static bool Ported(int id) => id is >= 110_000_000 and < 130_000_000;

    /// <summary>DS2 "helms" that are a patch on the face, not a cover: DS2 culls the head under them (28/29) because the piece
    /// is the head, but on DS3's figure the port draws only its patch, so DS3's face stays (Hollow Skin, launcher preview).</summary>
    static readonly HashSet<int> FaceOverlay = [120_124_000];

    public static int Run()
    {
        string reg = Program.Paths.GetValueOrDefault("reg", Ds3From1.RegOut);
        var partDirs = Program.Paths.GetValueOrDefault("parts", WeaponModels.PartsDir).Split(';', StringSplitOptions.RemoveEmptyEntries);
        bool apply = Program.Paths.GetValueOrDefault("apply") == "1";
        bool faceOnly = Program.Paths.GetValueOrDefault("face-only") == "1";
        var onlyRows = Program.Paths.TryGetValue("rows", out var rowList) ? rowList.Split(',').Select(int.Parse).ToHashSet() : null;
        string refDir = Ds3From1.Ds3Parts;

        var refs = Reference(refDir, 1500);
        var face = FacePoints(refDir);
        var front = FacePoints(refDir, lowerOnly: false);
        var diag = new System.Collections.Concurrent.ConcurrentDictionary<int, string>();
        var r3 = new Ds3Regulation(reg);
        var prot = r3["EquipParamProtector"];
        // how much of each section DS3's own pieces cover when FromSoftware hides it (median per slot and group): a port keeps a
        // template's hide when it covers the section about as well (75% of that) as those pieces do
        var vanillaCover = new System.Collections.Concurrent.ConcurrentDictionary<(int Cat, int G), System.Collections.Concurrent.ConcurrentBag<double>>();
        Parallel.ForEach(prot.Rows.Where(r => r.ID is >= 1_000_000 and < 100_000_000 && I(r, "protectorCategory") <= 3 && I(r, "equipModelId") > 0).ToList(), v =>
        {
            int cat = I(v, "protectorCategory");
            string p = Path.Combine(refDir, $"{Prefix[cat]}_m_{I(v, "equipModelId"):D4}.partsbnd.dcx");
            if (!File.Exists(p)) return;
            RayMesh vm;
            try { vm = new RayMesh(FLVER2.Read(BND4.Read(p).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes)); } catch { return; }
            foreach (var (g, pts) in refs)
                if (g is > 4 and < 81 && I(v, $"Mask{g:D2}") != 0) vanillaCover.GetOrAdd((cat, g), _ => new()).Add(Covered(vm, pts));
        });
        var median = vanillaCover.ToDictionary(kv => kv.Key, kv => { var a = kv.Value.Order().ToArray(); return a[a.Length / 2]; });
        var rows = prot.Rows.Where(r => Ported(r.ID) && I(r, "protectorCategory") <= 3).ToList();
        var ds1FaceHidden = Ds1FaceHidden();
        var ds2Visor = new HashSet<int>();
        foreach (var (k, v) in Ds2FaceHidden(ds2Visor)) ds1FaceHidden[k] = v;
        string? Part(int cat, string g, int model)
        {
            foreach (var d in partDirs) { var p = Path.Combine(d, $"{Prefix[cat]}_{g}_{model:D4}.partsbnd.dcx"); if (File.Exists(p)) return p; }
            return null;
        }
        var log = new System.Collections.Concurrent.ConcurrentBag<string>();
        int changed = 0, genders = 0, noPart = 0;
        var plans = new System.Collections.Concurrent.ConcurrentDictionary<int, (int[] Hide, int Gender)>();
        Parallel.ForEach(rows, r =>
        {
            int cat = I(r, "protectorCategory"), model = I(r, "equipModelId"), gender = I(r, "equipModelGender");
            string? m = Part(cat, "m", model);
            if (m == null) { Interlocked.Increment(ref noPart); log.Add($"{r.ID}\t{r.Name}\tno part {Prefix[cat]}_m_{model:D4}: unchanged"); return; }
            int newGender = gender == 3 && Part(cat, "f", model) == null ? 4 : gender;
            var flver = FLVER2.Read(BND4.Read(m).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
            var mesh = new RayMesh(flver);
            // legs: the piece's cloth (its own skin left out), for cover from inside DS3's trouser legs (see Within)
            var cloth = cat == 3 ? new RayMesh(flver, skin: false) : null;
            var hide = new List<int>();
            bool closed = false;
            if (cat == 0)
            {
                // a DS1 helm: DS1's own answer (its face-hiding flags), since a visor's slit lets the rays through and DS1 itself
                // drew no face behind it; a DS2 helm: the helm's geometry
                double lowerHit = HitFront(mesh, face), frontHit = HitFront(mesh, front);
                bool sourceHides = !FaceOverlay.Contains(r.ID) && ds1FaceHidden.TryGetValue(r.ID, out bool ds1Hides) && ds1Hides
                    // DS2 groups 11/14-15: only where the helm stands in front of about half the face (a visor: Drangleic,
                    // Throne Watcher, Sanctum Knight; Leydia Black Hood's veil, 0.48: open, the face showed through its slit in
                    // the launcher sweep of 2026-12-06; Bell Keeper Helmet's grille, 0.45, stays open), see Ds2FaceHidden
                    || ds2Visor.Contains(r.ID) && frontHit >= 0.46;
                closed = sourceHides || (face.Count > 0 && lowerHit >= 0.5);
                diag[r.ID] = $"lower {lowerHit:0.00} front {frontHit:0.00}";
                // #4 is the chin and beard (fg_a_0100 y 1.50-1.53): hidden too where the source game hides the whole face, as 8
                // vanilla closed helms do (11111); a beard showed under the DS2 Drangleic Helm's visor in game (2026-11-16)
                if (closed) hide.AddRange(sourceHides ? [0, 1, 2, 3, 4] : [0, 1, 2, 3]);
            }
            foreach (var (g, pts) in refs)
            {
                if (g is <= 4 or >= 81) continue;
                double cov = Covered(mesh, pts);
                if (cloth != null && g is >= 12 and <= 15) cov = Math.Max(cov, Within(mesh, cloth, pts));
                bool hair = cat == 0 && g is >= 60 and <= 69;
                // hair: half covered; any other section (the naked body #5-19, the other slots' parts): covered 90%, or, where the
                // template already hid it, covered at least 75% as well as DS3's own pieces that hide it (keeps FromSoftware's
                // intent where the port covers the area, drops it where the port leaves it bare)
                double like = 0.75 * median.GetValueOrDefault((cat, g), 0.8);
                // a leg piece over the trouser legs #12-15: covered as well as DS3's own leggings cover them, from outside or just
                // inside, hides them whatever the row said before (every DS3 legging hides them; an earlier fit dropped #13 from the
                // Peasant Trousers, whose cloth lies inside, and a rerun could not bring it back)
                bool trouserLegs = cloth != null && g is >= 12 and <= 15 && cov >= like;
                if (hair ? cov >= 0.5 : cov >= 0.9 || trouserLegs || (I(r, $"Mask{g:D2}") != 0 && cov >= like)) hide.Add(g);
            }
            plans[r.ID] = (hide.Order().ToArray(), newGender);
        });
        foreach (var r in rows)
        {
            if (!plans.TryGetValue(r.ID, out var plan)) continue;
            string before = Hidden(r), gBefore = I(r, "equipModelGender").ToString();
            // --face-only 1: the helms' face groups #0-4 only, every other mask and the gender as the regulation has them
            if (faceOnly && I(r, "protectorCategory") != 0) continue;
            // --rows a,b,c: only these rows
            if (onlyRows != null && !onlyRows.Contains(r.ID)) continue;
            for (int g = 0; g < (faceOnly ? 5 : 81); g++) Set(r, $"Mask{g:D2}", plan.Hide.Contains(g) ? 1 : 0);
            if (!faceOnly && plan.Gender != I(r, "equipModelGender")) { Set(r, "equipModelGender", plan.Gender); genders++; }
            string after = Hidden(r);
            if (after != before || gBefore != plan.Gender.ToString()) changed++;
            log.Add($"{r.ID}\t{r.Name}\tgender {gBefore}->{plan.Gender}\thide [{before}] -> [{after}]{(diag.TryGetValue(r.ID, out var d) ? "\t" + d : "")}");
        }
        Directory.CreateDirectory(Path.Combine(Program.Paths["out"], "ds3"));
        File.WriteAllLines(Path.Combine(Program.Paths["out"], "ds3", "armor-masks.tsv"), new[] { "row\tname\tgender\tmasks" }.Concat(log.OrderBy(l => l)));
        if (apply) r3.Save("EquipParamProtector");
        Console.WriteLine($"fit-ds3-armor-masks: {rows.Count} ported rows, {changed} changed ({genders} gender 3 -> 4), {noPart} without a part{(apply ? $" -> {reg}" : " (report only; --apply 1 writes)")}");
        return 0;
    }

    /// <summary>DS3 row → whether DS1 hides the face under that helm (DS1 EquipParamProtector invisibleFlag12 or 13: set on
    /// the closed and visored helms - Silver Knight, Black Knight, Giant, Havel's, Iron, Dark Mask, Thief Mask ... - and on no
    /// hat, hood or crown). From out/ds3/ds1-to-ds3-armor.tsv (ds1Id → ds3Id) and DS1's GameParam; empty when either is missing.</summary>
    static Dictionary<int, bool> Ds1FaceHidden()
    {
        var map = Path.Combine(Program.Paths["out"], "ds3", "ds1-to-ds3-armor.tsv");
        var result = new Dictionary<int, bool>();
        if (!File.Exists(map)) return result;
        GameParams ds1;
        try { ds1 = Ds3From1.LoadDs1(); } catch { return result; }
        var t = new Ds3From1.Table(map);
        foreach (var c in t.Rows)
        {
            if (c[t["slot"]] != "0" || !int.TryParse(c[t["ds3Id"]], out int id3) || !int.TryParse(c[t["ds1Id"]], out int id1)) continue;
            var d1 = ds1["EquipParamProtector"][id1];
            if (d1 != null) result[id3] = I(d1, "invisibleFlag12") != 0 || I(d1, "invisibleFlag13") != 0;
        }
        return result;
    }

    /// <summary>DS3 row → whether DS2 hides the face under that helm: Bonfire's Rules\ds2-face-hide.tsv (ds2-face-hide: the
    /// helm's EquipInterfereParam cullingGroupNN_0). Groups 28/29 mark the closed helms whose shell sits close round the face
    /// (Loyce, Catarina, Ruin, Smelter Demon: the forward rays miss their narrow face plates). Groups 11 and 14-15 do not mean a
    /// hidden face: DS2 culls them under open hoods, coifs and hats too (Imperious Helm, Cale's Helm, Targray's Helm, Saint's
    /// Hood, Traveling Merchant Hat ...), and DS3 then drew a black hole where the face was (in-game boot, 2026-12-06).
    /// So 11/14/15 only go into <paramref name="visor"/>: they count where the helm also stands in front of half the face
    /// (Drangleic, Throne Watcher, Sanctum Knight; a beard showed under the Drangleic Helm's visor without #4 hidden,
    /// 2026-11-16). Empty when the TSV is missing.</summary>
    static Dictionary<int, bool> Ds2FaceHidden(HashSet<int> visor)
    {
        var result = new Dictionary<int, bool>();
        string tsv = Program.Paths.GetValueOrDefault("ds2-face-hide", @"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-face-hide.tsv");
        if (!File.Exists(tsv)) return result;
        foreach (var l in File.ReadLines(tsv).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            var c = l.Split('\t');
            if (c.Length < 3 || !int.TryParse(c[0], out int row)) continue;
            var groups = c[2].Split(',', StringSplitOptions.RemoveEmptyEntries);
            result[row] = groups.Any(g => g is "28" or "29");
            if (groups.Any(g => g is "11" or "14" or "15")) visor.Add(row);
        }
        return result;
    }

    static string Hidden(PARAM.Row r) => string.Join(",", Enumerable.Range(0, 98).Where(g => I(r, $"Mask{g:D2}") != 0));

    /// <summary>Fraction of a group's reference points whose outward ray (along the vertex normal) hits the piece within 25 cm.</summary>
    static double Covered(RayMesh m, List<(Vector3 P, Vector3 N)> pts) =>
        pts.Count == 0 ? 0 : pts.Count(p => m.Hit(p.P + p.N * 0.003f, p.N, 0.25f)) / (double)pts.Count;

    /// <summary>
    /// Covered, counting also a leg piece's cloth lying just inside the point (an inward ray hits it within 4 cm). DS3's naked
    /// body wears baggy pale trouser legs (#12-15) and a tight DS2 trouser sits inside them: the Peasant Trousers lie up to
    /// 3 cm inside, so the outward rays missed, #13 stayed drawn and showed through the port as pale patches (launcher sweep,
    /// 2026-12-04). The piece's own skin (DS2's BD_body_M) is not cloth: a bare leg inside does not hide the trousers.
    /// </summary>
    static double Within(RayMesh m, RayMesh cloth, List<(Vector3 P, Vector3 N)> pts) =>
        pts.Count == 0 ? 0 : pts.Count(p => m.Hit(p.P + p.N * 0.003f, p.N, 0.25f) || cloth.Hit(p.P - p.N * 0.003f, -p.N, 0.04f)) / (double)pts.Count;

    /// <summary>Central front points of DS3's default face (fg_a_0100; it spans z -0.104..0.001 in front of the head, so the face
    /// looks along -Z).</summary>
    static List<Vector3> FacePoints(string dir, bool lowerOnly = true)
    {
        string p = Path.Combine(dir, "fg_a_0100.partsbnd.dcx");
        if (!File.Exists(p)) return [];
        var fl = FLVER2.Read(BND4.Read(p).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        var front = fl.Meshes.SelectMany(m => m.Vertices)
            .Where(v => new Vector3(v.Normal.X, v.Normal.Y, v.Normal.Z) is var n && n.LengthSquared() > 1e-6f && Vector3.Dot(Vector3.Normalize(n), -Vector3.UnitZ) > 0.5f)
            .Select(v => v.Position).ToList();
        if (front.Count == 0) return [];
        float yMid = front.Select(p => p.Y).Order().ElementAt(front.Count / 2);
        // the lower face (nose, mouth, chin): a hood's brim sits over the forehead, a visor covers these
        return front.Where(p => MathF.Abs(p.X) < 0.035f && (!lowerOnly || p.Y < yMid)).ToList();
    }

    /// <summary>Fraction of face points whose forward ray (-Z) hits the helm within 18 cm.</summary>
    static double HitFront(RayMesh m, List<Vector3> pts) =>
        pts.Count == 0 ? 0 : pts.Count(p => m.Hit(p - Vector3.UnitZ * 0.003f, -Vector3.UnitZ, 0.18f)) / (double)pts.Count;

    /// <summary>Vertices (with normals) of every #NN# mesh of DS3's own male/unisex body parts, per group, subsampled.</summary>
    static Dictionary<int, List<(Vector3 P, Vector3 N)>> Reference(string dir, int maxPerGroup)
    {
        var all = new Dictionary<int, List<(Vector3, Vector3)>>();
        foreach (var fn in Directory.GetFiles(dir, "*.partsbnd.dcx").Order(StringComparer.Ordinal))
        {
            string n = Path.GetFileName(fn);
            if (n.EndsWith("_l.partsbnd.dcx") || n.Contains("_f_") || n.StartsWith("wp")) continue;
            FLVER2 fl;
            try { var f = BND4.Read(fn).Files.FirstOrDefault(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)); if (f == null) continue; fl = FLVER2.Read(f.Bytes); }
            catch { continue; }
            foreach (var me in fl.Meshes)
                foreach (System.Text.RegularExpressions.Match g in System.Text.RegularExpressions.Regex.Matches(fl.Materials[me.MaterialIndex].Name, @"#(\d+)#"))
                {
                    int k = int.Parse(g.Groups[1].Value);
                    if (!all.TryGetValue(k, out var l)) all[k] = l = new();
                    foreach (var v in me.Vertices)
                        if (new Vector3(v.Normal.X, v.Normal.Y, v.Normal.Z) is var nn && nn.LengthSquared() > 1e-6f) l.Add((v.Position, Vector3.Normalize(nn)));
                }
        }
        var rng = new Random(1);
        return all.ToDictionary(kv => kv.Key, kv => kv.Value.Count > maxPerGroup ? kv.Value.OrderBy(_ => rng.Next()).Take(maxPerGroup).ToList() : kv.Value);
    }

    /// <summary>A part's triangles in a uniform grid, for two-sided ray casts.</summary>
    sealed class RayMesh
    {
        const float Cell = 0.06f;
        readonly List<(Vector3 A, Vector3 B, Vector3 C)> tris = new();
        readonly Dictionary<(int, int, int), List<int>> grid = new();
        public RayMesh(FLVER2 fl, bool skin = true)
        {
            foreach (var me in fl.Meshes)
            {
                if (!skin && fl.Materials[me.MaterialIndex].Name.StartsWith("BD_body", StringComparison.OrdinalIgnoreCase)) continue;
                var fs = me.FaceSets.FirstOrDefault();
                if (fs == null) continue;
                var idx = fs.Triangulate(me.Vertices.Count < ushort.MaxValue);
                for (int i = 0; i + 2 < idx.Count; i += 3)
                {
                    var a = me.Vertices[idx[i]].Position; var b = me.Vertices[idx[i + 1]].Position; var c = me.Vertices[idx[i + 2]].Position;
                    int t = tris.Count; tris.Add((a, b, c));
                    var mn = Vector3.Min(a, Vector3.Min(b, c)); var mx = Vector3.Max(a, Vector3.Max(b, c));
                    for (int x = K(mn.X); x <= K(mx.X); x++) for (int y = K(mn.Y); y <= K(mx.Y); y++) for (int z = K(mn.Z); z <= K(mx.Z); z++)
                    { if (!grid.TryGetValue((x, y, z), out var l)) grid[(x, y, z)] = l = new(); l.Add(t); }
                }
            }
        }
        static int K(float v) => (int)MathF.Floor(v / Cell);
        public bool Hit(Vector3 p, Vector3 d, float maxDist)
        {
            var seen = new HashSet<int>();
            for (float s = 0; s <= maxDist + Cell; s += Cell * 0.5f)
            {
                var q = p + d * s;
                if (!grid.TryGetValue((K(q.X), K(q.Y), K(q.Z)), out var l)) continue;
                foreach (int t in l)
                {
                    if (!seen.Add(t)) continue;
                    var (a, b, c) = tris[t];
                    var e1 = b - a; var e2 = c - a; var h = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, h);
                    if (MathF.Abs(det) < 1e-9f) continue;
                    float f = 1 / det; var sv = p - a; float u = f * Vector3.Dot(sv, h);
                    if (u < 0 || u > 1) continue;
                    var qv = Vector3.Cross(sv, e1); float v = f * Vector3.Dot(d, qv);
                    if (v < 0 || u + v > 1) continue;
                    float tt = f * Vector3.Dot(e2, qv);
                    if (tt > 0.002f && tt <= maxDist) return true;
                }
            }
            return false;
        }
    }
}
