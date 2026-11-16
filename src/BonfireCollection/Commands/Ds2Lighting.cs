using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-lighting mAA_BB_00_00 [--data DIR] [--value N]: a DS2 map's lighting (filter\filter_MAP.fltparam, GPARAM "filt";
/// value N = the zone, 0 = the map's main zone: Majula's sunset) written into its slot's DS3 lighting file
/// (param\drawparam\TT_UU_0000.gparam.dcx, built from the Rules\gparam.tsv donor so every DS3-only group stays valid).
/// Every value ID of the edited DS3 params gets the DS2 value, so whichever LightSet the collisions pick, DS2's light
/// applies. Field mapping (DS2 group 平行ライト / フォグ -> DS3 LightSet / Fog), first pass, to be tuned against
/// side-by-side screenshots:
/// - sun: DiffColor 0 / SpecColor 0 rgb as is; intensity W (DS2 stores N/256, EchoesOfLordran rule A2) x SunScale;
///   angle (x, y) -> (-x, y - pi) (DS3 vanilla sunsets sit at negative x);
/// - ambient: DS3 Hemi Color Up/Down = DS2 HemiColor + AddHemiColor x its alpha (DS2 adds them; DS3 has one term);
/// - fog: colour = DS2 色/255, DS3 Dist = DS2 距離 x FogScale, Alpha = DS2 α.
/// </summary>
public static class Ds2Lighting
{
    const float SunScale = 1.66f;     // DS3 m30_01 sunset 1.3 / DS2 Majula sunset 0.782
    const float FogScale = 0.1f;      // DS2 fog distance 2000 (Majula) vs DS3 outdoor 200-300

    /// <summary>The LightSet/Fog value ID of group member k (k > 0); its collisions select it (ds2-msb).</summary>
    public static int MemberValueId(int k) => 900 + k;

    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        int value = 0;
        for (int i = 2; i < args.Length; i++) { if (args[i] == "--data") data = args[++i]; else if (args[i] == "--value") value = int.Parse(args[++i]); }
        string target = MapIds.Target("ds2-" + map);
        string slot = $"{target[..6]}_0000";
        var donorRule = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "gparam.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).FirstOrDefault(c => c[0] == slot);
        string donor = donorRule?[1] ?? "m30_01_0000";
        var ds3 = GPARAM.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(Program.DataDir, "param", "drawparam", $"{donor}.gparam.dcx"))).ToArray());
        // group members (Ds2Group: neighbours merged into this slot) each get their own LightSet/Fog value ID,
        // MemberValueId(k), which ds2-msb gives their collisions; the primary's light goes into every donor value
        var members = Ds2Group.Members(target);
        if (members.Count == 0) members.Add(map);
        GPARAM ds2 = null!;
        Func<int, bool> only = _ => true;   // which DS3 value IDs the edits touch
        int set = 0;
        foreach (var (gmap, gk) in members.Select((m, i) => (m, i)))
        {
        ds2 = GPARAM.Read(File.ReadAllBytes(Path.Combine(data, "filter", $"filter_{gmap}.fltparam")));
        if (gk > 0)
        {
            int id = MemberValueId(gk);
            foreach (var g in ds3.Groups.Where(g => g.Name1.StartsWith("LightSet") || g.Name1.StartsWith("FogParamEditor")))
            {
                foreach (var p in g.Params)
                {
                    if (p.ValueIDs.Contains(id)) continue;
                    int from = Math.Max(0, p.ValueIDs.IndexOf(0));
                    p.Values.Add(p.Values[from]); p.ValueIDs.Add(id);
                    if (p.TimeOfDay != null && p.TimeOfDay.Count > from) p.TimeOfDay.Add(p.TimeOfDay[from]);
                }
                var u3 = ds3.Unk3s.FirstOrDefault(u => u.GroupIndex == ds3.Groups.IndexOf(g));
                if (u3 != null && !u3.ValueIDs.Contains(id)) u3.ValueIDs.Add(id);
            }
            only = v => v == id;
        }
        else
        {
            var existing = ds3.Groups.SelectMany(g => g.Params).SelectMany(p => p.ValueIDs).ToHashSet();
            only = v => existing.Contains(v);
        }

        object Get(string group, string param)
        {
            var p = ds2.Groups.First(g => g.Name1 == group).Params.First(x => x.Name1 == param);
            int k = p.ValueIDs.IndexOf(value);
            return p.Values[k < 0 ? 0 : k];
        }
        // DS2 Byte4 colours are stored B,G,R,A: read as RGB, Majula's warm golden haze came out blue (0.25,0.33,0.50)
        Vector4 V4(object o) => o is Vector4 v ? v : o is byte[] b ? new Vector4(b[2] / 255f, b[1] / 255f, b[0] / 255f, b[3] / 255f) : Vector4.One;
        // DS2 colour, the donor's intensity (w) per value
        void Tint(string group, string param, Vector4 c)
        {
            var p = ds3.Groups.First(g => g.Name1.StartsWith(group)).Params.First(x => x.Name1 == param);
            for (int i = 0; i < p.Values.Count; i++) { if (!only(p.ValueIDs[i])) continue; var v = (Vector4)p.Values[i]; p.Values[i] = new Vector4(c.X, c.Y, c.Z, v.W); }
            set++;
        }
        // DS2 hue scaled to the donor colour's brightness
        void TintKeepBrightness(string group, string param, Vector4 c)
        {
            var p = ds3.Groups.First(g => g.Name1.StartsWith(group)).Params.First(x => x.Name1 == param);
            float cb = (c.X + c.Y + c.Z) / 3;
            for (int i = 0; i < p.Values.Count; i++) { if (!only(p.ValueIDs[i])) continue; var v = (Vector4)p.Values[i]; float vb = (v.X + v.Y + v.Z) / 3; float k = cb > 0 ? vb / cb : 1; p.Values[i] = new Vector4(c.X * k, c.Y * k, c.Z * k, v.W); }
            set++;
        }
        void Set(string group, string param, object v)
        {
            var p = ds3.Groups.First(g => g.Name1.StartsWith(group)).Params.FirstOrDefault(x => x.Name1 == param);
            if (p == null) { Console.WriteLine($"  DS3 param {group}.{param} not found"); return; }
            for (int i = 0; i < p.Values.Count; i++) if (only(p.ValueIDs[i])) p.Values[i] = v;
            set++;
        }

        var diff = V4(Get("平行ライト", "DiffColor 0")); var spec = V4(Get("平行ライト", "SpecColor 0"));
        var angle = (Vector2)Get("平行ライト", "Angle 0");
        // second pass (Michael 2026-10-28: "still off and dark"): the converted sun angle and fog density darkened the
        // scene, while the plain donor (Lothric Castle sunset) read as brighter. Keep the donor's sun angle, intensity and
        // fog density; take DS2's colours (sun tint, ambient tint at the donor's brightness, fog tint).
        Tint("LightSet", "Directional Light DiffColor0", diff);
        Tint("LightSet", "Directional Light SpecColor0", spec);
        Vector4 Hemi(string a, string b) { var h = V4(Get("平行ライト", a)); var add = V4(Get("平行ライト", b)); return new Vector4(h.X + add.X * add.W, h.Y + add.Y * add.W, h.Z + add.Z * add.W, 1); }
        TintKeepBrightness("LightSet", "Directional Light Hemi Color Up", Hemi("HemiColorUp 0", "AddHemiColorUp 0"));
        TintKeepBrightness("LightSet", "Directional Light Hemi Color Down", Hemi("HemiColorDown 0", "AddHemiColorDown 0"));
        var fog = V4(Get("フォグ", "色"));
        float fogAlpha = Convert.ToSingle(Get("フォグ", "α")), fogDist = Convert.ToSingle(Get("フォグ", "距離"));
        Tint("FogParamEditor", "Fog-Color", fog);
        // third pass (Michael 2026-10-28 "really work on the lighting, colour, ambience"): the donor's fog (Lothric
        // Castle: 50 m, alpha 1, from 10 m) laid a thick brown veil over Majula, whose DS2 fog is a light far haze
        // (2000 units, alpha 0.5). Distance = DS2 x FogScale, alpha = DS2's; the height fog takes DS2's hue too.
        // x0.1 fits Majula (2000 -> 200 m) but the Forest (30) and Things Betwixt (20) would fog at 2-3 m: 30..300 m
        Set("FogParamEditor", "Fog-Dist", Math.Clamp(fogDist * FogScale, 30f, 300f));
        Set("FogParamEditor", "Fog-fogAlpha", fogAlpha);
        TintKeepBrightness("FogParamEditor", "Fog-heightColor", fog);
        Console.WriteLine($"  {gmap}{(gk > 0 ? $" (value ID {MemberValueId(gk)})" : "")}: sun {diff}, fog {fog} dist {fogDist} alpha {fogAlpha}");
        if (gk > 0) continue;
        // tone: DS2's ToneMap Scaler (1.1) on DS3's exposure; DS2 has no vignette (ケラレ colour alpha 0); DS2's colour
        // comes from its grading palette (ds2-color-grading writes it as the area's DS3 LUT), so DS3's own
        // desaturation (ColorS 0.8 in the donor) would wash it out: 1.
        var scaler = (Vector4)Get("ToneMap", "Scaler");
        var exposure = ds3.Groups.First(g => g.Name1.StartsWith("Tone Map")).Params.First(x => x.Name1 == "Yebis-ToneMapExposure");
        Set("Tone Map", "Yebis-ToneMapExposure", (float)exposure.Values[0] * (scaler.X + scaler.Y + scaler.Z) / 3);
        Set("Tone Map", "Yebis-ColorS", 1f);
        if (V4(Get("ケラレ", "色")).W == 0) Set("Tone Map", "Yebis-Vignette Power", 0f);
        }

        string outDir = Path.Combine(Program.BuildDir, "param", "drawparam"); Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, $"{slot}.gparam.dcx");
        ds3.Write(outPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_24_9));
        var back = GPARAM.Read(DCX.Decompress(File.ReadAllBytes(outPath)).ToArray());
        Console.WriteLine($"{string.Join(" + ", members)} lighting (DS2 zone {value}) -> {outPath}: {set} DS3 params set; reads back {back.Groups.Count} groups");
        return 0;
    }
}
