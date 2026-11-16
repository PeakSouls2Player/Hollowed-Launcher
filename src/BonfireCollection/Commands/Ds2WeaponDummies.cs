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
/// </summary>
public static class Ds2WeaponDummies
{
    public static int Run(string[] args)
    {
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, Ds2Collision.DefaultData);
        string Rules(string f) => Path.Combine(AppContext.BaseDirectory, "Rules", f);
        var models = File.ReadLines(Rules("ds2-weapon-models.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .ToDictionary(c => (c[0], int.Parse(c[1])), c => int.Parse(c[2]));
        var types = File.ReadLines(Rules("ds2-weapon-types.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .Select(c => (From: int.Parse(c[0]), To: int.Parse(c[1]), Template: int.Parse(c[2]))).ToList();
        string vanilla = File.Exists(Path.Combine(Program.DataDir, "Data0.bdt")) ? Path.Combine(Program.DataDir, "Data0.bdt") : Path.Combine(Program.DefaultDs3Root, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(vanilla);
        var ew = PARAM.Read(reg.Files.First(f => f.Name.Contains("EquipParamWeapon")).Bytes);
        ew.ApplyParamdef(PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\EquipParamWeapon.xml"));

        // DS3 model -> template DS3 model (first DS2 weapon using it decides)
        var templateOf = new Dictionary<int, int>();
        foreach (var r in ds2.Params["WeaponParam"].Rows.OrderBy(r => r.ID))
        {
            int model = Convert.ToInt32(r["weaponModelId"]!.Value), type = Convert.ToInt32(r["weaponTypeId"]!.Value);
            string kind = type is >= 410 and <= 469 or >= 580 and <= 589 ? "shield" : "weapon";
            if (!models.TryGetValue((kind, model), out int ds3) || templateOf.ContainsKey(ds3)) continue;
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
        int done = 0, skipped = 0;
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
                // blade lengths along -Y from the grip: template = its farthest dummy, DS2 = trail tip 161 / model end
                float tLen = -t.Dummies.Min(d => d.Position.Y);
                var tip = fl.Dummies.FirstOrDefault(d => d.ReferenceID == 161);
                float dLen = tip != null && tip.Position.Y < -0.05f ? -tip.Position.Y : -fl.Header.BoundingBoxMin.Y;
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
        Console.WriteLine($"DS3 weapon dummies on {done} DS2 weapon models ({skipped} without a template model file)");
        return 0;
    }
}
