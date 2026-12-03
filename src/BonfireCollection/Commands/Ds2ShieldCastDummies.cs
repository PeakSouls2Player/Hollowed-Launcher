using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-shield-cast-dummies [--apply] (2026-12-03, anim-survey queue group 5: DS2 Sanctum Shield casts in DS3 through the
/// c0000.hks SpEffect gate). DS3 casts from the equipped weapon's catalyst dummies: 180 (hand / grip glow) and 181 (where the
/// spell leaves; the talisman wp_a_1330 has exactly these two). DS3 shields carry neither, so a casting DS2 shield played the
/// cast with no spell (as Blue Flame did before install-prep17). For each part listed in Rules\ds2-casting-shields.tsv
/// (DS3 model, the DS3 part dummy that marks the DS2 cast point), both parts (wp_a_NNNN and _l) of the build get:
///   180 at the part's grip (the talisman's offset from the origin, (0,-0.029,0)), 181 on the cast-point dummy (the shield's
///   front: DS2's cast point 200 sits on its 100), both with the talisman's direction vectors and the cast-point dummy's parent.
/// Idempotent (a part that has 181 is left alone); without --apply it only reports.
/// </summary>
public static class Ds2ShieldCastDummies
{
    public static int Run(string[] args)
    {
        bool apply = args.Contains("--apply");
        string rules = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-casting-shields.tsv");
        int changed = 0;
        foreach (var c in File.ReadLines(rules).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
        {
            int model = int.Parse(c[0]), from = int.Parse(c[1]);
            foreach (string suffix in new[] { "", "_l" })
            {
                string path = Path.Combine(Program.BuildDir, "parts", $"wp_a_{model:0000}{suffix}.partsbnd.dcx");
                if (!File.Exists(path)) { Console.WriteLine($"{c[2]}\t{Path.GetFileName(path)}\tmissing"); continue; }
                var bnd = BND4.Read(path);
                var file = bnd.Files.First(x => x.ID == 200);
                var fl = FLVER2.Read(file.Bytes);
                if (fl.Dummies.Any(d => d.ReferenceID == 181)) { Console.WriteLine($"{c[2]}\t{Path.GetFileName(path)}\thas 181: unchanged"); continue; }
                var src = fl.Dummies.FirstOrDefault(d => d.ReferenceID == from)
                    ?? throw new InvalidDataException($"{path}: no dummy {from}");
                FLVER.Dummy Make(short id, Vector3 pos) => new()
                {
                    ReferenceID = id, Position = pos, Forward = new Vector3(-0.282f, 0, 0), Upward = new Vector3(0, -0.139f, 0),
                    UseUpwardVector = src.UseUpwardVector, ParentBoneIndex = src.ParentBoneIndex, AttachBoneIndex = -1,
                    Color = src.Color, Flag1 = src.Flag1, Unk30 = src.Unk30, Unk34 = src.Unk34,
                };
                fl.Dummies.Add(Make(180, new Vector3(0, -0.029f, 0)));
                fl.Dummies.Add(Make(181, src.Position));
                Console.WriteLine($"{c[2]}\t{Path.GetFileName(path)}\t+180 (0,-0.029,0), +181 at dummy {from} {src.Position}");
                changed++;
                if (!apply) continue;
                file.Bytes = fl.Write();
                File.WriteAllBytes(path, bnd.Write());
            }
        }
        Console.WriteLine($"{changed} parts {(apply ? "changed" : "would change")} in {Path.Combine(Program.BuildDir, "parts")}");
        return 0;
    }
}
