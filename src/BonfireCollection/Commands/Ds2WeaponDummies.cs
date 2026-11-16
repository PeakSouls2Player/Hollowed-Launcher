using System.Numerics;
using Lordran.Tools.Formats;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-weapon-dummies: DS3's weapon dummy points on every converted DS2 weapon part. DS3 player attacks place their hit
/// spheres on the weapon model's dummies (dagger wp_a_0200: 100 tip, 130 / 110 along the blade, 120 grip, 122 pommel,
/// 300/301 trail base/tip; bigger classes have more), and the moveset comes from the DS3 template weapon of the same
/// class (Rules\ds2-weapon-types.tsv), so each DS2 part gets that template model's dummies, stretched along the grip
/// axis (-Y) from the template's blade length to the DS2 blade's (DS2 trail tip 161, else the model's far end):
/// the hits land along the DS2 blade. The template's node list (root, dummy, Dummy_SFX parents) replaces DS2's.
/// Run after ds2-weapons; reads the vanilla regulation for template models.
/// <para>Orientation (run 22, 2026-11-16, Michael: "the upside down staffs is unique to ds2 staffs in ds3"): DS2 models some
/// weapons head-up (+Y: its staves and some chimes, cast point 200 at +0.48..+1.04) where DS3's template of the class points
/// its tip dummy 100 along -Y, so those were held upside down. A rigid model whose DS2 business end (cast point 200, else
/// trail tip 161, read from the DS2 source) lies on the other side of the grip from the template's tip 100 is turned 180
/// degrees about X (y, z -> -y, -z: a rotation, so winding and handedness stay) before its dummies are placed. Skinned
/// models (whips) keep their bones and are not turned. Rerunnable: the part's far ends are compared with the source's.</para>
/// </summary>
public static class Ds2WeaponDummies
{
    public static int Run(string[] args)
    {
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, Ds2Collision.DefaultData);
        string Rules(string f) => Path.Combine(AppContext.BaseDirectory, "Rules", f);
        var models = File.ReadLines(Rules("ds2-weapon-models.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .ToDictionary(c => (c[0], int.Parse(c[1])), c => int.Parse(c[2]));
        // DS3 model -> its DS2 source binder (for the business-end dummy of the orientation rule)
        var sourceOf = models.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);
        string Ds2Source((string Kind, int Id) k) => Path.Combine(Ds2Collision.DefaultData, "model", "parts", k.Kind, (k.Kind == "weapon" ? "wp_" : "sd_") + k.Id.ToString("0000") + "_m.bnd");
        var types = File.ReadLines(Rules("ds2-weapon-types.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .Select(c => (From: int.Parse(c[0]), To: int.Parse(c[1]), Template: int.Parse(c[2]))).ToList();
        string vanilla = File.Exists(Path.Combine(Program.DataDir, "Data0.bdt")) ? Path.Combine(Program.DataDir, "Data0.bdt") : Path.Combine(Program.DefaultDs3Root, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(vanilla);
        var ew = PARAM.Read(reg.Files.First(f => f.Name.Contains("EquipParamWeapon")).Bytes);
        ew.ApplyParamdef(PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\EquipParamWeapon.xml"));

        // DS3 model -> template DS3 model (first DS2 weapon using it decides)
        var templateOf = new Dictionary<int, int>();
        var typeOf = new Dictionary<int, int>();
        foreach (var r in ds2.Params["WeaponParam"].Rows.OrderBy(r => r.ID))
        {
            int model = Convert.ToInt32(r["weaponModelId"]!.Value), type = Convert.ToInt32(r["weaponTypeId"]!.Value);
            string kind = type is >= 410 and <= 469 or >= 580 and <= 589 ? "shield" : "weapon";
            if (!models.TryGetValue((kind, model), out int ds3) || templateOf.ContainsKey(ds3)) continue;
            typeOf[ds3] = type;
            var t = types.FirstOrDefault(x => type >= x.From && type <= x.To);
            var row = t.Template == 0 ? null : ew.Rows.FirstOrDefault(x => x.ID == t.Template);
            if (row != null) templateOf[ds3] = Convert.ToInt32(row["equipModelId"]!.Value);
        }

        var cache = new Dictionary<int, FLVER2?>();
        FLVER2? Template(int m)
        {
            if (cache.TryGetValue(m, out var f)) return f;
            string p = Path.Combine(Program.DataDir, "parts", $"wp_a_{m:0000}.partsbnd.dcx");
            return cache[m] = File.Exists(p) ? FLVER2.Read(BND4.Read(p).Files.First(x => x.ID == 200).Bytes) : null;
        }
        int done = 0, skipped = 0, turned = 0;
        foreach (var (ds3, tm) in templateOf)
        {
            var t = Template(tm);
            if (t == null) { skipped++; continue; }
            foreach (string suffix in new[] { "", "_l" })
            {
                string path = Path.Combine(Program.BuildDir, "parts", $"wp_a_{ds3:0000}{suffix}.partsbnd.dcx");
                if (!File.Exists(path)) continue;
                var bnd = BND4.Read(path);
                var file = bnd.Files.First(x => x.ID == 200);
                var fl = FLVER2.Read(file.Bytes);
                string? srcPath = sourceOf.TryGetValue(ds3, out var src) ? Ds2Source(src) : null;
                // whips (DS2 types 70-79) are left as they are: their chain is not a rigid head-and-handle (checked in game first)
                bool whip = typeOf.TryGetValue(ds3, out int wt) && wt is >= 70 and <= 79;
                if (!whip && fl.Meshes.All(m => m.Dynamic == 0) && NeedsTurn(t, fl, srcPath))
                {
                    Turn(fl);
                    if (suffix == "") turned++;
                }
                // blade lengths along -Y from the grip: template = its farthest dummy, DS2 = trail tip 161 / model end. The first
                // run reads 161 off the part (ds2-weapons keeps DS2's dummies); a rerun, after the template's dummies replaced it,
                // reads it from the DS2 source (turned with the part), so a rerun places the dummies as the first run did.
                float tLen = -t.Dummies.Min(d => d.Position.Y);
                float? tipY = fl.Dummies.FirstOrDefault(d => d.ReferenceID == 161)?.Position.Y;
                if (tipY == null && Tip161(srcPath) is float s161) tipY = IsTurned(fl, srcPath) ? -s161 : s161;
                float dLen = tipY is float ty && ty < -0.05f ? -ty : -fl.Header.BoundingBoxMin.Y;
                if (dLen < 0.05f) dLen = fl.Header.BoundingBoxMax.Y;   // modelled pointing +Y
                float k = tLen > 0.05f && dLen > 0.05f ? dLen / tLen : 1;
                // skinned DS2 weapons (whips, flails) keep their own bones: the dummies then hang off the root
                bool skinned = fl.Meshes.Any(m => m.Dynamic != 0);
                if (!skinned)
                {
                    var root = fl.Nodes[0];
                    fl.Nodes = t.Nodes.Select(n => new FLVER.Node(n)).ToList();
                    fl.Nodes[0].Name = root.Name;
                }
                fl.Dummies = t.Dummies.Select(d => new FLVER.Dummy
                {
                    ReferenceID = d.ReferenceID, Position = d.Position.Y < 0 ? new Vector3(d.Position.X, d.Position.Y * k, d.Position.Z) : d.Position,
                    Forward = d.Forward, Upward = d.Upward, UseUpwardVector = d.UseUpwardVector, Color = d.Color,
                    ParentBoneIndex = skinned ? (short)0 : d.ParentBoneIndex, AttachBoneIndex = skinned ? (short)-1 : d.AttachBoneIndex, Flag1 = d.Flag1, Unk30 = d.Unk30, Unk34 = d.Unk34,
                }).ToList();
                if (!skinned) foreach (var m in fl.Meshes) m.NodeIndex = 0;
                file.Bytes = fl.Write();
                bnd.Write(path);
            }
            done++;
        }
        Console.WriteLine($"DS3 weapon dummies on {done} DS2 weapon models ({skipped} without a template model file), {turned} turned to the template's tip");
        return 0;
    }

    /// <summary>The DS2 business end's Y (cast point 200, else trail tip 161, 5 cm or more off the grip) and the source
    /// model's vertex Y range, or null.</summary>
    static (float End, float MinY, float MaxY)? Source(string? ds2Source)
    {
        if (ds2Source == null || !File.Exists(ds2Source)) return null;
        var f = BND4.Read(ds2Source).Files.FirstOrDefault(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));
        if (f == null) return null;
        var fl = FLVER2.Read(f.Bytes);
        var end = fl.Dummies.FirstOrDefault(x => x.ReferenceID == 200 && MathF.Abs(x.Position.Y) > 0.05f)
                  ?? fl.Dummies.FirstOrDefault(x => x.ReferenceID == 161 && MathF.Abs(x.Position.Y) > 0.05f);
        var ys = fl.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position.Y).ToList();
        return end == null || ys.Count == 0 ? null : (end.Position.Y, ys.Min(), ys.Max());
    }

    /// <summary>The DS2 source's trail tip 161 Y, or null.</summary>
    static float? Tip161(string? ds2Source)
    {
        if (ds2Source == null || !File.Exists(ds2Source)) return null;
        var f = BND4.Read(ds2Source).Files.FirstOrDefault(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));
        return f == null ? null : FLVER2.Read(f.Bytes).Dummies.FirstOrDefault(x => x.ReferenceID == 161)?.Position.Y;
    }

    /// <summary>True when the part's vertex Y range matches the DS2 source's turned 180 degrees rather than as it is.</summary>
    static bool IsTurned(FLVER2 part, string? ds2Source)
    {
        if (ds2Source == null || !File.Exists(ds2Source)) return false;
        var f = BND4.Read(ds2Source).Files.FirstOrDefault(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));
        if (f == null) return false;
        var sys = FLVER2.Read(f.Bytes).Meshes.SelectMany(m => m.Vertices).Select(v => v.Position.Y).ToList();
        var ys = part.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position.Y).ToList();
        if (sys.Count == 0 || ys.Count == 0) return false;
        float asSource = MathF.Abs(ys.Min() - sys.Min()) + MathF.Abs(ys.Max() - sys.Max()), asTurned = MathF.Abs(ys.Min() + sys.Max()) + MathF.Abs(ys.Max() + sys.Min());
        return asTurned < asSource;
    }

    /// <summary>True when the part points its DS2 business end away from the template's tip 100 and is not turned yet
    /// (its Y range still matches the source's rather than the source's turned).</summary>
    static bool NeedsTurn(FLVER2 template, FLVER2 part, string? ds2Source)
    {
        var tip = template.Dummies.FirstOrDefault(d => d.ReferenceID == 100);
        if (tip == null || MathF.Abs(tip.Position.Y) < 0.05f || Source(ds2Source) is not { } s || MathF.Sign(s.End) == MathF.Sign(tip.Position.Y))
            return false;
        float sMin = s.MinY, sMax = s.MaxY;
        var ys = part.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position.Y).ToList();
        if (ys.Count == 0) return false;
        float pMin = ys.Min(), pMax = ys.Max();
        float asSource = MathF.Abs(pMin - sMin) + MathF.Abs(pMax - sMax), asTurned = MathF.Abs(pMin + sMax) + MathF.Abs(pMax + sMin);
        return asSource <= asTurned;
    }

    /// <summary>180 degrees about X: (x, y, z) -> (x, -y, -z) for positions, normals, tangents, bitangents and dummies.</summary>
    static void Turn(FLVER2 fl)
    {
        static Vector3 R3(Vector3 v) => new(v.X, -v.Y, -v.Z);
        static Vector4 R4(Vector4 v) => new(v.X, -v.Y, -v.Z, v.W);
        foreach (var m in fl.Meshes)
            foreach (var v in m.Vertices)
            {
                v.Position = R3(v.Position);
                v.Normal = R3(v.Normal);
                for (int i = 0; i < v.Tangents.Count; i++) v.Tangents[i] = R4(v.Tangents[i]);
                v.Bitangent = R4(v.Bitangent);
            }
        foreach (var d in fl.Dummies) { d.Position = R3(d.Position); d.Forward = R3(d.Forward); d.Upward = R3(d.Upward); }
        var all = fl.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position).ToList();
        if (all.Count > 0) { fl.Header.BoundingBoxMin = all.Aggregate(Vector3.Min); fl.Header.BoundingBoxMax = all.Aggregate(Vector3.Max); }
        foreach (var m in fl.Meshes)
            if (m.BoundingBox != null && m.Vertices.Count > 0)
            {
                m.BoundingBox.Min = m.Vertices.Select(v => v.Position).Aggregate(Vector3.Min);
                m.BoundingBox.Max = m.Vertices.Select(v => v.Position).Aggregate(Vector3.Max);
            }
    }
}
