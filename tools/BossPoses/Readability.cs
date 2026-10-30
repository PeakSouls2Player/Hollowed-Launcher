using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using SoulsFormats;

/// <summary>
/// How well a pose shows what the boss looks like from the Bosses page's camera (Michael: a pose must not hide the
/// face; the Smelter Demon's sword arm covered his). Vertices are skinned by their main bone and seen as the stage sees
/// them: mirrored on X, turned 180 degrees, then turned by view_yaw, camera on +Z. Three measures, 0..1: how much of the
/// head's disc something nearer the camera covers (arms, weapon, shield, the body leaning over it), how squarely the
/// head faces the camera, and how open the silhouette is (the chest not covered by arms and weapon). Frames are chosen
/// among the most active upright ones for a head in view; a 3/4 view_yaw is suggested where it shows the face better.
/// </summary>
static class Readability
{
    public readonly record struct Sample(Vector3 Position, int Bone);

    public readonly record struct Score(float HeadCovered, float Facing, float Open, float Yaw)
    {
        public float Total => 0.55f * (1 - HeadCovered) + 0.3f * Facing + 0.15f * Open;

        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"head covered {HeadCovered:0%}, facing {Facing:0.00}, open {Open:0.00}, score {Total:0.00}, view_yaw {Yaw:0}");
    }

    /// <summary>"game\tchr" of the chr being posed, for the report.</summary>
    public static string Current = "";
    public static Score? Last;
    public static (int Frame, Score Score)? MostActive;
    public static readonly List<string> Report = [];

    /// <summary>Up to <paramref name="max"/> vertices in bind pose (FromSoftware space) with their main bone.</summary>
    public static List<Sample> Samples(FLVER2 flver, int max = 15000)
    {
        int count = flver.Nodes.Count;
        var world = Enumerable.Range(0, count).Select(i => Bind(flver, i)).ToArray();
        int total = flver.Meshes.Sum(m => m.Vertices.Count);
        int step = Math.Max(1, total / max);
        var list = new List<Sample>();
        int n = 0;
        foreach (var mesh in flver.Meshes)
            foreach (var v in mesh.Vertices)
            {
                if (n++ % step != 0) continue;
                int k = 0;
                for (int i = 1; i < 4; i++) if (v.BoneWeights[i] > v.BoneWeights[k]) k = i;
                int b = v.BoneIndices[k];
                if (mesh.BoneIndices.Count > 0 && b >= 0 && b < mesh.BoneIndices.Count) b = mesh.BoneIndices[b];
                else if (mesh.BoneIndices.Count == 0 && !mesh.UseBoneWeights) b = mesh.NodeIndex;
                if (b < 0 || b >= count) continue;
                // Rigid meshes hold their positions in their bone's space.
                list.Add(new Sample(mesh.UseBoneWeights ? v.Position : Vector3.Transform(v.Position, world[b]), b));
            }
        return list;
    }

    static Matrix4x4 Bind(FLVER2 flver, int node)
    {
        var m = Matrix4x4.Identity;
        for (int j = node, d = 0; j >= 0 && j < flver.Nodes.Count && d < 256; j = flver.Nodes[j].ParentIndex, d++) m *= flver.Nodes[j].ComputeLocalTransform();
        return m;
    }

    static int Find(FLVER2 flver, params string[] names)
    {
        foreach (var name in names)
            for (int i = 0; i < flver.Nodes.Count; i++)
                if (flver.Nodes[i].Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    static bool Under(FLVER2 flver, int node, int root)
    {
        for (int j = node, d = 0; j >= 0 && j < flver.Nodes.Count && d < 256; j = flver.Nodes[j].ParentIndex, d++) if (j == root) return true;
        return false;
    }

    /// <summary>The stage's view of a FromSoftware-space point: mirrored X, turned 180 degrees, then the turntable's yaw.</summary>
    static Vector3 View(Vector3 p, float yaw)
    {
        float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
        float x = p.X, z = -p.Z;
        return new Vector3(x * c + z * s, p.Y, -x * s + z * c);
    }

    public static Score Measure(FLVER2 flver, List<Sample> samples, List<(string Name, Matrix4x4 M)> pose, float yawDeg)
    {
        float yaw = yawDeg * MathF.PI / 180;
        var byName = new Dictionary<string, Matrix4x4>();
        foreach (var (name, m) in pose) byName.TryAdd(name, m);
        var mats = flver.Nodes.Select(nd => byName.TryGetValue(nd.Name.Trim(), out var m) ? m : Matrix4x4.Identity).ToArray();
        int head = Find(flver, "Head", "King_Head");
        if (head < 0) return new Score(0, 1, 1, yawDeg);
        int neck = flver.Nodes[head].ParentIndex;
        var headPts = samples.Where(s => Under(flver, s.Bone, head)).Select(s => View(Vector3.Transform(s.Position, mats[s.Bone]), yaw)).ToList();
        var others = samples.Where(s => !Under(flver, s.Bone, head) && s.Bone != neck)
            .Select(s => (P: View(Vector3.Transform(s.Position, mats[s.Bone]), yaw), s.Bone)).ToList();
        // The head's middle and size from its own vertices (the bone sits at the neck), its front toward the camera.
        Vector3 h;
        float r;
        if (headPts.Count >= 8)
        {
            h = headPts.Aggregate(Vector3.Zero, (a, p) => a + p) / headPts.Count;
            var hc = h;
            r = Math.Max(0.02f, headPts.Select(p => new Vector2(p.X - hc.X, p.Y - hc.Y).Length()).OrderBy(x => x).ElementAt(headPts.Count * 3 / 4));
            // Depth from the head's middle: an arm across the face sits level with its front, not ahead of it.
        }
        else
        {
            var bind = Bind(flver, head).Translation;
            h = View(Vector3.Transform(bind, mats[head]), yaw);
            r = neck >= 0 ? Math.Max(0.03f, (bind - Bind(flver, neck).Translation).Length() * 0.8f) : 0.1f;
        }
        // Cover: arms, hands, weapons and shields (a hunched body round a sunken head is how the boss looks, not a hidden face).
        float headCovered = Covered(h, r, others.Where(o => LimbRegex.IsMatch(flver.Nodes[o.Bone].Name)).Select(o => o.P), 0);

        // Facing: the head's bind forward (-Z, the way the model faces) as the pose turns it, against the way to the camera.
        var f = View(Vector3.TransformNormal(new Vector3(0, 0, -1), mats[head]), yaw);
        float facing = f.LengthSquared() > 1e-8f ? (Vector3.Normalize(f).Z + 1) / 2 : 0.5f;

        // Open: the chest's disc, covered by arms, hands and weapons in front of it.
        int chest = Find(flver, "Spine2", "Spine1", "Spine", "King_Spine2");
        float open = 1;
        if (chest >= 0)
        {
            var c = View(Vector3.Transform(Bind(flver, chest).Translation, mats[chest]), yaw);
            var limbs = others.Where(o => LimbRegex.IsMatch(flver.Nodes[o.Bone].Name)).Select(o => o.P);
            open = 1 - Covered(c, r * 2, limbs, r * 0.4f);
        }
        return new Score(headCovered, facing, open, yawDeg);
    }

    static readonly Regex LimbRegex = new("arm|hand|finger|weapon|wep|shield", RegexOptions.IgnoreCase);

    /// <summary>The share of a disc (the centre's Z is its front) covered by points nearer the camera by more than <paramref name="ahead"/>.</summary>
    static float Covered(Vector3 centre, float radius, IEnumerable<Vector3> points, float ahead)
    {
        float cell = radius / 3;
        var near = new HashSet<(int, int)>();
        foreach (var p in points)
        {
            if (p.Z < centre.Z + ahead) continue;
            float dx = p.X - centre.X, dy = p.Y - centre.Y;
            if (dx * dx + dy * dy > radius * radius * 2) continue;
            near.Add(((int)MathF.Floor(dx / cell), (int)MathF.Floor(dy / cell)));
        }
        int inside = 0, hit = 0;
        for (int gx = -3; gx < 3; gx++)
            for (int gy = -3; gy < 3; gy++)
            {
                float cx = (gx + 0.5f) * cell, cy = (gy + 0.5f) * cell;
                if (cx * cx + cy * cy > radius * radius) continue;
                inside++;
                if (near.Contains((gx, gy))) hit++;
            }
        return inside == 0 ? 0 : (float)hit / inside;
    }

    /// <summary>
    /// Of the upright candidate frames (every other one, with how much each moves), the most active one whose head shows (covered at
    /// most 25%, facing at least 0.55); when none does, the most readable one.
    /// </summary>
    public static int Choose(List<(int Frame, double Change)> candidates, Func<int, List<(string, Matrix4x4)>> at, FLVER2 flver, List<Sample> samples)
    {
        var scored = candidates.Where((_, i) => i % 2 == 0)
            .Select(c => (c.Frame, c.Change, Score: Measure(flver, samples, at(c.Frame), 0))).ToList();
        if (Environment.GetEnvironmentVariable("BOSSPOSE_READ") == "1")
            foreach (var s in scored) Console.WriteLine($"  frame {s.Frame}: change {s.Change:0.00}, {s.Score}");
        // The frame the tool chose before readability (the most active), for the report.
        var active = candidates.OrderByDescending(c => c.Change).First();
        MostActive = (active.Frame, Measure(flver, samples, at(active.Frame), 0));
        var clear = scored.Where(s => s.Score.HeadCovered <= 0.25f && s.Score.Facing >= 0.55f).ToList();
        return clear.Count > 0 ? clear.OrderByDescending(s => s.Change).First().Frame : scored.OrderByDescending(s => s.Score.Total).First().Frame;
    }

    /// <summary>Scores the chosen pose straight on and at 3/4 turns, keeping a turn only when it reads clearly better.</summary>
    public static void Note(string clip, float frame, FLVER2 flver, List<Sample> samples, List<(string, Matrix4x4)> pose)
    {
        var front = Measure(flver, samples, pose, 0);
        var best = new[] { 25f, -25f, 40f, -40f }.Select(y => Measure(flver, samples, pose, y)).OrderByDescending(s => s.Total).First();
        Last = best.Total > front.Total + 0.1f ? best : front;
        var l = Last.Value;
        string active = MostActive is { } a ? string.Create(CultureInfo.InvariantCulture, $"\t{a.Frame}\t{a.Score.HeadCovered:0.00}\t{a.Score.Total:0.00}") : "\t\t\t";
        Report.Add(string.Create(CultureInfo.InvariantCulture,
            $"{Current}\t{clip}\t{frame:0.#}\t{l.HeadCovered:0.00}\t{l.Facing:0.00}\t{l.Open:0.00}\t{l.Total:0.00}\t{l.Yaw:0}\t{front.HeadCovered:0.00}\t{front.Total:0.00}") + active);
        MostActive = null;
    }
}
