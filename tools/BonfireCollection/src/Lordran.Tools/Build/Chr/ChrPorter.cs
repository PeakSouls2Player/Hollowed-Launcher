using System.Numerics;
using System.Text;
using Lordran.Tools.Commands;
using Lordran.Tools.Textures;
using SoulsFormats;

namespace Lordran.Tools.Build.Chr;

/// <summary>
/// A DS1 character's look on a DS2 character's body (first step towards DS1 enemies; session 5). The DS1 mesh is
/// re-bound onto a DS2 template skeleton (same bone names: DS1 "L Clavicle" = DS2 "L_Clavicle"), so the template's
/// Morpheme animations, TimeAct, AI, hit dummies and ragdoll drive it unchanged — DS1 content, DS2 rules. Real DS1
/// animations need an NSA encoder + Morpheme network (PLAN.md), which this does not attempt.
/// <para>Re-binding: DS1 binds in a T-pose, DS2 in an A-pose. Each DS1 bone b maps to a DS2 bone m(b); a vertex
/// skinned to b moves as p' = P2[m(b)] + R_b (p − P1[b]) (P = bind-pose joint positions, R_b = the rotation turning
/// DS1's bone direction (joint → child joint) into DS2's; bones without a direction child take their parent's R),
/// blended by the vertex weights. Twist around a bone isn't matched (shortest-arc rotation).</para>
/// <para>Output (model id <c>NewModel</c>, e.g. 2500 → c2500): model/chr/cNNNN.bnd (template bnd: converted .flv and
/// _s.flv, ACB/physics/ragdoll with the id patched), cNNNN.texbnd (template texture names, DS1 pixels), and EnemyParam
/// row <c>EnemyParamId</c> = the template variant's row with modelId = NewModel (animId — which also picks the
/// animations, TimeAct and sounds — AI and stats stay DS2's). Verified in game (run s5-26): spawns, idles, attacks.</para>
/// </summary>
public static class ChrPorter
{
    /// <summary>
    /// One DS1 NPC variant → a new EnemyParam row (copy of a template variant: its animId picks the moveset, and the
    /// variant shows the weapon meshes on its GX list) and the generator logic ids to use with it.
    /// </summary>
    public sealed record Variant(int Ds1Npc, int TemplateEnemyParam, int EnemyParamId, int HighLogic, int LowLogic, string Note);

    /// <param name="WeaponMaterials">DS1 weapon/shield mesh material ("#00#"…) → the template material it takes over
    /// (and whose GX list decides which variants show it); DS1 weapon meshes not listed are dropped.</param>
    public sealed record Options(string Ds1Chr, string Ds1TexChr, string TemplateChr, int NewModel,
        string BodyMaterial, string EdgeMaterial, Dictionary<string, string> WeaponMaterials, string[] KeepTemplateMeshes, Variant[] Variants)
    {
        /// <summary>Colour grade of the body diffuse (<see cref="Ds2Tex.ColorGraded"/>); 1/1 = DS1's texture unchanged.</summary>
        public float BodySaturation { get; init; } = 1f;
        public float BodyBrightness { get; init; } = 1f;
        /// <summary>The 1:1 port (session 8): these variants use DS1's own skeleton, clips and ragdoll (<see cref="Ds1RigChr"/>)
        /// instead of the template's body and animations. Null = interim template port only.</summary>
        public OneToOne? Rig { get; init; }
    }

    /// <summary>
    /// 1:1 port of some variants (session 8, track chr step 2): model id <c>Model</c> (DS1 body on DS1 bones), animId
    /// <c>AnimId</c> (default Model·100: anibnd cMMMM, timeact cMMMM00) built from the template network/TAE of EnemyParam
    /// animId <c>TemplateAnimId</c>; the listed EnemyParam rows are pointed at it. Roles: the clip-slot role table.
    /// </summary>
    public sealed record OneToOne(int Model, int[] EnemyParams, Ds1RigAnims.Role[] Roles, int TemplateAnimId)
    {
        public int AnimId { get; init; } = Model * 100;
    }

    /// <summary>build-pack --no-ds1-rig: build every variant with the interim template port (fallback / A-B tests).</summary>
    public static bool UseDs1Rig { get; set; } = true; // on again: the s8-6 spawn crash was HkTagToPack dropping C-array pointers (ragdoll constraint entities); fixed, verified run s8-7

    /// <summary>DS2 params with a row keyed by c1030's model id (find-row ds2 1030, session 8; map/debug params left out).</summary>
    static readonly string[] ConfigByModel = ["ChrPointWindParam", "DamageDeadMotionWeightParam", "DamageEffectSeParam", "DamageMotionLadderWeightParam",
        "DamageMotionRopeWeightParam", "DamageMotionWeightParam", "DeadDamageMotionWeightParam", "EnemyAttackMoveParam", "EnemyColorParam", "EnemyCullingParam",
        "LockOnParam", "SoundFootParam"];
    /// <summary>DS2 params with a row keyed by the template variant's animId (find-row ds2 103000; EnemyParam's own
    /// commonId/moveId references and coincidental ids left out).</summary>
    static readonly string[] ConfigByAnim = ["ChrFullBodySfxParam", "EnemyBehaviorParam", "EnemyBehaviorSecondParam", "EnemyBehaviorThirdParam",
        "EnemyComboBehaviorParam", "EnemyDefaultLogicParam"];

    /// <summary>
    /// DS1's Undead Asylum Hollow (c2500, textures c2509) on DS2's Hollow Infantry (c1030). DS1 NPC 250020 (no weapon)
    /// → 103000 Unarmed; 250022 (modelDispMask0: broken straight sword) → 103010 Bandit's Knife, the DS1 sword on the
    /// knife's material/GX list (WP_1010_M) so only that variant shows it; 250021 (mask2: bow) → 103040 Bow with DS2's
    /// own bow mesh (WP_4200_M; DS1's bow string bones don't map onto DS2's bow rig yet). Logic ids from No-man's
    /// Wharf's Hollow Infantry generators (archers there use high logic 900010).
    /// </summary>
    /// Body grade (session 6, user: "too pink"): DS1's c2509 skin averages R98 G70 B67 and read pink-red under DS2's
    /// light; saturation 0.45 × brightness 0.85 gives ≈ R74 G63 B62 (DS2's Hollow Infantry: R71 G59 B50).
    /// Session 8: the unarmed variant (EnemyParam 250000) is 1:1 — DS1's body on DS1's skeleton with DS1's clips, model
    /// c2501 / animId 250100 (<see cref="Ds1RigChr"/>, roles <see cref="Ds1RigAnims.HollowUnarmed"/>, template network and
    /// TAE of c1030 / 103000 Unarmed). The sword and bow variants stay on the interim template port (c2500 on c1030's body
    /// and animations) until their attacks are mapped.
    public static Options AsylumHollow => new("c2500", "c2509", "c1030", 2500,
        BodyMaterial: "BD_LG", EdgeMaterial: "BD_LG_1bit_2side", WeaponMaterials: new() { ["#00#"] = "WP_1010_M" }, KeepTemplateMeshes: ["WP_4200_M"],
        Variants:
        [
            new(250020, 103000, 250000, 103010, 103000, "unarmed"),
            new(250022, 103010, 250010, 103010, 103000, "broken straight sword"),
            new(250021, 103040, 250040, 900010, 103000, "bow"),
        ]) { BodySaturation = 0.45f, BodyBrightness = 0.85f, Rig = new OneToOne(2501, [250000], Ds1RigAnims.HollowUnarmed, 103000) };

    /// <summary>
    /// DS1's Undead Soldier (c2550: the armoured Asylum/Burg "Hollow Soldier", textures in its chrtpfbdt) on DS2's Hollow
    /// Soldier (c1020). DS1 255030/255031 (masks 1+2: shield + sword WP_A_0201) → 102030 Estoc & Shield (sword on the
    /// Estoc's WP_1400_M, shield on SD_c1020); 255032 (masks 0+1: lance WP_A_0700 + shield) → 102000 Spear & Shield
    /// (lance on the spear's WP_3220_M). DS1's bow (#03#) isn't used in the Asylum.
    /// </summary>
    public static Options UndeadSoldier => new("c2550", "c2550", "c1020", 2550,
        BodyMaterial: "BD_LG", EdgeMaterial: "BD_LG 1bitA 2side",
        WeaponMaterials: new() { ["#00#"] = "WP_3220_M", ["#01#"] = "SD_c1020", ["#02#"] = "WP_1400_M" }, KeepTemplateMeshes: [],
        Variants:
        [
            new(255030, 102030, 255030, 102010, 102000, "sword & shield"),
            new(255031, 102030, 255031, 102010, 102000, "sword & shield"),
            new(255032, 102000, 255032, 102010, 102000, "lance & shield"),
            new(255010, 102030, 255010, 102010, 102000, "sword & shield (Firelink)"),
        ]);

    /// <summary>
    /// DS1's Hollow Warrior (c2540, textures in its chrtpfbdt: Firelink's stair hollows, also the Burg) on DS2's Hollow
    /// Infantry (c1030). DS1 materials #00# shortsword and #01# battle axe (both on R_Weapon), #02# cracked round shield.
    /// 254000 (masks 0+2: sword + shield) → 103020 Sword & Shield (sword on its WP1_c1030, shield on "SD cull24");
    /// 254001 (mask 1: axe) → 103030 Axe (WP2_c1030); 254002 (mask 0: sword; DS1's firebomb thrower) → 103020 as well
    /// (the template variant also shows its shield; firebomb throwing not ported yet). Logic as the Asylum Hollow.
    /// </summary>
    public static Options HollowWarrior => new("c2540", "c2540", "c1030", 2540,
        BodyMaterial: "BD_LG", EdgeMaterial: "BD_LG_1bit_2side",
        WeaponMaterials: new() { ["#00#"] = "WP1_c1030", ["#01#"] = "WP2_c1030", ["#02#"] = "SD cull24" }, KeepTemplateMeshes: [],
        Variants:
        [
            new(254000, 103020, 254000, 103010, 103000, "sword & shield"),
            new(254001, 103030, 254001, 103010, 103000, "axe"),
            new(254002, 103020, 254002, 103010, 103000, "sword (firebomb thrower)"),
        ]);

    /// <summary>
    /// DS1's Skeleton (c2900, textures c2909) on DS2's Skeleton (c1320), which is DS1's skeleton rig (same bones, same
    /// bind pose; DS2 even kept the material name c2900_body). DS1 290000 (masks 0+1: sword WP_A_0400 + shield) →
    /// 132025 Estoc & Shield (sword on the Estoc's WP_1400_M, shield on SD1_c1030); 290002 (mask 3: greatsword
    /// WP_A_0401) → 132005 Falchions (greatsword on the right falchion's WP_A_0401@R_Weapon). Logic 132010/132000
    /// (Majula basement skeletons).
    /// </summary>
    public static Options Skeleton => new("c2900", "c2909", "c1320", 2900,
        BodyMaterial: "c2900_body", EdgeMaterial: "c2900_body_Towside",
        WeaponMaterials: new() { ["#00#　剣"] = "WP_1400_M", ["#01#　盾"] = "SD1_c1030", ["#03#　大剣"] = "WP_A_0401@R_Weapon" }, KeepTemplateMeshes: [],
        Variants:
        [
            new(290000, 132025, 290000, 132010, 132000, "sword & shield"),
            new(290002, 132005, 290002, 132010, 132000, "greatsword"),
        ]);

    /// <summary>DS1 bone → the DS1 bone its direction is measured to (joint → that joint), for the re-binding rotation.</summary>
    static readonly (string Bone, string Child)[] Directions =
    [
        ("Spine", "Spine1"), ("Spine1", "Neck"), ("Neck", "Head"),
        ("L Clavicle", "L UpperArm"), ("L UpperArm", "L Forearm"), ("L Forearm", "L Hand"), ("L ForeTwist", "L Hand"), ("L Hand", "L Finger1"),
        ("L Finger0", "L Finger01"), ("L Finger1", "L Finger11"), ("L Finger2", "L Finger21"),
        ("R Clavicle", "R UpperArm"), ("R UpperArm", "R Forearm"), ("R Forearm", "R Hand"), ("R ForeTwist", "R Hand"), ("R Hand", "R Finger1"),
        ("R Finger0", "R Finger01"), ("R Finger1", "R Finger11"), ("R Finger2", "R Finger21"),
        ("L Thigh", "L Calf"), ("L Calf", "L Foot"), ("LCalfTwist", "L Foot"), ("L Foot", "L Toe0"),
        ("R Thigh", "R Calf"), ("R Calf", "R Foot"), ("RCalfTwist", "R Foot"), ("R Foot", "R Toe0"),
    ];

    /// <summary>
    /// Weapon/shield bones: their meshes move rigidly with the bone (p' = p · W1⁻¹ · W2), then are turned to lie like
    /// the template's own weapon on that bone (AlignLike: DS1 binds swords pointing forward, DS2 pointing down).
    /// </summary>
    static readonly HashSet<string> RigidBones = new(StringComparer.OrdinalIgnoreCase) { "sword", "seeld", "r_weapon", "r_weapon2", "r_weapon3", "l_weapon", "l_shield" }; // ChrCompare.Norm names

    /// <summary>DS1 bones whose DS2 counterpart has another name.</summary>
    static readonly Dictionary<string, string> Renames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LCalfTwist"] = "L_Calf", ["RCalfTwist"] = "R_Calf", ["sword"] = "R_Weapon", ["seeld"] = "L_shield",
        ["R_weapon2"] = "R_Weapon", ["R_weapon3"] = "R_Weapon",
    };

    /// <summary>
    /// DS1 → DS2 enemy calibration (provisional, session 5; like the weapons' per-class ratios, but from one pair): the
    /// first enemies of each game, DS1's Asylum Hollow (HP 44, 20 souls) and DS2's Things Betwixt Undead Traveler (HP
    /// 160, 30 souls). DS2's HP are ~3-5× DS1's because DS2 weapons hit harder; souls follow DS2's level costs.
    /// </summary>
    public const double HpScale = 160.0 / 44, SoulScale = 30.0 / 20;

    public static void Build(Pack pack, string dsrRoot, Options o, Ds1Source? ds1 = null)
    {
        string data = pack.Ds2Data, t = o.TemplateChr, n = $"c{o.NewModel:D4}";
        string tId = t[1..], nId = n[1..];
        if (tId.Length != nId.Length) throw new InvalidOperationException("model ids must have the same digit count");

        // ---- DS1 sources
        var ds1Bnd = BND3.Read(Path.Combine(dsrRoot, "chr", o.Ds1Chr + ".chrbnd.dcx"));
        var src = FLVER2.Read(ds1Bnd.Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        var ds1Tex = LoadDs1Textures(dsrRoot, o);

        // ---- template model archive
        var bnd = BND4.Read(Path.Combine(data, "model", "chr", t + ".bnd"));
        var flvFile = bnd.Files.First(f => f.Name.EndsWith($"{t}.flv", StringComparison.OrdinalIgnoreCase));
        var dst = Convert(src, FLVER2.Read(flvFile.Bytes), o, t, n, out string report, out var texUse, out var keepTex);
        var missing = texUse.Values.Where(x => !ds1Tex.ContainsKey(x)).Distinct().ToList();
        if (missing.Count > 0) throw new InvalidDataException($"{o.Ds1Chr}: DS1 textures not found: {string.Join(", ", missing)} (have {ds1Tex.Count})");
        // Every texture gets a name of its own (cNNNN_ prefix unless it already holds the model id). DS2 caches loaded
        // textures by name: template names (BD_LG_c1030_*, WP_1400_M_*, …) are also used by vanilla characters and the
        // player's weapon parts, and two of our characters used WP_1400_M_* with different pixels, so whichever owner
        // unloaded first released the shared texture under the others. Session 6: that was the bonfire-menu crash (DS2's
        // fatal "Invalid Unref()" on the render thread after Travel between the Asylum and Firelink).
        foreach (var m in dst.Materials)
            foreach (var x in m.Textures.Where(x => !string.IsNullOrEmpty(x.Path)))
                x.Path = UniqueTexPath(x.Path, n);
        byte[] flvBytes = dst.Write();
        // The template's cloth simulation (c1020_Cloth.hkx/.clm, ACB asset model_hkt/…_Cloth.hkt) is bound to cloth
        // meshes our model doesn't have: drop it (run s5-30: with it, the Undead Soldier rendered black and DS2 crashed).
        int cloth = bnd.Files.RemoveAll(f => Path.GetFileName(f.Name).Contains("_Cloth", StringComparison.OrdinalIgnoreCase));
        foreach (var f in bnd.Files)
        {
            string name = Path.GetFileName(f.Name);
            if (name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)) f.Bytes = flvBytes; // main and _s (low) model
            else if (name.EndsWith(".acb", StringComparison.OrdinalIgnoreCase)) f.Bytes = RewriteAcb(f.Bytes, t, n, cloth > 0);
            else f.Bytes = ReplaceAscii(f.Bytes, t, n);
            f.Name = f.Name.Replace(t, n);
        }
        if (cloth > 0) report += $"; dropped the template's cloth ({cloth} files)";
        pack.AddFile("gamedata", $"model/chr/{n}.bnd", bnd.Write());

        // ---- textures: the template's names (the ACB lists them) with DS1 pixels where our materials use them
        pack.AddFile("gamedata", $"model/chr/{n}.texbnd", WriteTexbnd(data, t, n, o, texUse, keepTex, ds1Tex));

        // Animations (morpheme4 anibnd, c0001 extanibnd), TimeAct and the sound bank are loaded by the EnemyParam's
        // animId (run s5-26: model c2500 + animId 103010 opened c1030's), so the template's are used as they are.

        // ---- EnemyParam: each template variant with our model, DS1's HP and souls (calibrated, see HpScale)
        var enemy = pack.Param("EnemyParam");
        var npc = ds1?.Params.Params["NpcParam"];
        foreach (var v in o.Variants)
        {
            var row = pack.AddRow("EnemyParam", enemy[v.TemplateEnemyParam], v.EnemyParamId, $"[Lordran] {o.Ds1Chr} ({v.Note}) on {t}");
            row["modelId"].Value = o.NewModel;
            if (npc?[v.Ds1Npc] is { } d1)
            {
                int hp = (int)Math.Round(System.Convert.ToDouble(d1["hp"].Value) * HpScale), souls = (int)Math.Round(System.Convert.ToDouble(d1["getSoul"].Value) * SoulScale);
                // NG+ cycles (hitPoint02..08) keep the template's growth over its base HP
                double baseHp = System.Convert.ToDouble(row["hitPoint"].Value);
                foreach (var cell in row.Cells.Where(c => c.Def.InternalName.StartsWith("hitPoint")))
                    cell.Value = System.Convert.ChangeType(Math.Round(hp * System.Convert.ToDouble(cell.Value) / baseHp), cell.Value.GetType());
                row["dropSoulValue"].Value = System.Convert.ChangeType(souls, row["dropSoulValue"].Value.GetType());
                pack.Note($"EnemyParam {v.EnemyParamId}: HP {hp} (DS1 {d1["hp"].Value}), souls {souls} (DS1 {d1["getSoul"].Value})");
                // drops: DS1's item lots (through the item map) + DS2's Lifegem chance, in a lot of its own
                var notes = new List<string>();
                var drops = Ds1Drops.Resolve(ds1!, d1, pack, notes);
                var lots = pack.Param("ItemLotParam2_Chr");
                int tLot = System.Convert.ToInt32(row["itemLotId"].Value);
                var tLotRow = lots[tLot] ?? lots[1105000];
                int lotId = v.EnemyParamId * 100;
                int count = Ds1Drops.Write(pack, tLotRow, lotId, $"[Lordran] {o.Ds1Chr} drops (DS1 {v.Ds1Npc})", drops);
                row["itemLotId"].Value = System.Convert.ChangeType(lotId, row["itemLotId"].Value.GetType());
                pack.Note($"EnemyParam {v.EnemyParamId}: drops lot {lotId} ({count} items): " + string.Join("; ", drops.Select(x => $"{x.ItemId} {x.Percent:0.#}% {x.Note}")) + (notes.Count > 0 ? " | " + string.Join("; ", notes) : ""));
            }
        }

        pack.Note($"chr {o.Ds1Chr} → {n} on {t}: {report}; EnemyParam " + string.Join(", ", o.Variants.Select(v => $"{v.EnemyParamId} ← DS1 {v.Ds1Npc} via {v.TemplateEnemyParam}")));
        Console.WriteLine($"  chr {o.Ds1Chr} → {n} on {t}: {report}");

        // ---- 1:1 variants (session 8): DS1 body + skeleton + clips + ragdoll; the rows above keep DS1's HP/souls/drops
        if (o.Rig is { } rig && UseDs1Rig)
        {
            var r = Ds1RigChr.Build(dsrRoot, data, o, rig);
            foreach (var (path, bytes) in r.Files) pack.AddFile("gamedata", path, bytes);
            foreach (int id in rig.EnemyParams)
            {
                var row = enemy[id] ?? throw new InvalidDataException($"EnemyParam {id} (1:1 variant) was not built");
                row["modelId"].Value = System.Convert.ChangeType(rig.Model, row["modelId"].Value.GetType());
                row["animId"].Value = System.Convert.ChangeType(rig.AnimId, row["animId"].Value.GetType());
            }
            // Params keyed by the template's ids (find-row ds2 1030 / 103000, session 8): the DS2 engine's per-character-type
            // setup. The skeleton c1320 has almost none of them, so they are optional, but the 1:1 port changes BOTH the model
            // id and the animId (the interim port kept the template's animId), so the template's rows are cloned to the new
            // ids rather than leaving the engine on defaults (DS2 rules). EnemyCommonParam/EnemyMoveParam are referenced by
            // EnemyParam fields (commonId/moveId, kept), coincidental ids (PlayerLight, map params) are left out.
            int tModel = int.Parse(t[1..]);
            int clones = 0;
            foreach (var (param, from, to) in ConfigByModel.Select(p => (p, tModel, rig.Model)).Concat(ConfigByAnim.Select(p => (p, rig.TemplateAnimId, rig.AnimId))))
            {
                if (!pack.HasParam(param)) continue;
                var cfg = pack.Param(param)[from];
                if (cfg == null || pack.Param(param)[to] != null) continue;
                pack.AddRow(param, cfg, to, $"[Lordran] {o.Ds1Chr} 1:1: {param} of {t} / {rig.TemplateAnimId}");
                clones++;
            }
            pack.Note($"chr {o.Ds1Chr} 1:1 → c{rig.Model:D4}: {clones} template config rows cloned ({tModel} → {rig.Model}, {rig.TemplateAnimId} → {rig.AnimId})");
            foreach (var l in r.Report) pack.Note($"chr {o.Ds1Chr} 1:1 → c{rig.Model:D4}: {l}");
            pack.Note($"chr {o.Ds1Chr} 1:1 → c{rig.Model:D4} (anim c{rig.AnimId:D6}): EnemyParam {string.Join(", ", rig.EnemyParams)}; {r.Files.Count} files");
            Console.WriteLine($"  chr {o.Ds1Chr} 1:1 → c{rig.Model:D4} / animId {rig.AnimId}: {r.Files.Count} files, {r.Anims.Clips.Count} clip slots, EnemyParam {string.Join(", ", rig.EnemyParams)}");
        }
    }

    /// <summary>
    /// DS1 meshes into the template FLVER (keeps its header, nodes, dummies, GX lists, buffer layouts): body meshes on
    /// the template's body material, the chosen DS1 weapon meshes on its weapon material, all on the template body
    /// mesh's display node. Each material keeps its template GX list, which decides per variant whether it shows (the
    /// body's: always; a weapon's: only in the variants holding that weapon). <c>KeepTemplateMeshes</c> are carried
    /// over unchanged with their material. <paramref name="texUse"/>: template texture name → DS1 texture name;
    /// <paramref name="keepTex"/>: template textures the kept meshes use (left as they are).
    /// </summary>
    static FLVER2 Convert(FLVER2 src, FLVER2 dst, Options o, string t, string n, out string report, out Dictionary<string, string> texUse, out HashSet<string> keepTex)
    {
        var w1 = ChrCompare.World(src); var w2 = ChrCompare.World(dst);
        var byName2 = dst.Nodes.Select((x, i) => (Name: ChrCompare.Norm(x.Name), i)).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().i);
        var byName1 = src.Nodes.Select((x, i) => (x.Name, i)).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().i);

        // DS1 bone → DS2 bone (by name, else the nearest mapped DS1 ancestor's)
        var map = new int[src.Nodes.Count];
        int Map(int b)
        {
            for (int x = b; x >= 0; x = src.Nodes[x].ParentIndex)
            {
                string name = Renames.TryGetValue(src.Nodes[x].Name, out var r) ? r : src.Nodes[x].Name;
                if (byName2.TryGetValue(ChrCompare.Norm(name), out int m)) return m;
            }
            return byName2[ChrCompare.Norm("Pelvis")];
        }
        for (int b = 0; b < src.Nodes.Count; b++) map[b] = Map(b);

        // re-binding rotation per DS1 bone
        var dirs = Directions.Where(d => byName1.ContainsKey(d.Bone) && byName1.ContainsKey(d.Child)).ToDictionary(d => byName1[d.Bone], d => byName1[d.Child]);
        var rot = new Quaternion?[src.Nodes.Count];
        Quaternion Rot(int b)
        {
            if (rot[b] is { } q) return q;
            Quaternion r;
            if (dirs.TryGetValue(b, out int c))
            {
                var d1 = Vector3.Normalize(w1[c].Translation - w1[b].Translation);
                var d2 = Vector3.Normalize(w2[map[c]].Translation - w2[map[b]].Translation);
                r = Arc(d1, d2);
            }
            else r = src.Nodes[b].ParentIndex >= 0 ? Rot(src.Nodes[b].ParentIndex) : Quaternion.Identity;
            rot[b] = r;
            return r;
        }

        // materials: copies of the template's
        texUse = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tUse = texUse;
        var mats = new List<FLVER2.Material>();
        int AddMaterial(string templateName, FLVER2.Material ds1)
        {
            var tm = dst.Materials[TemplateMaterial(dst, templateName, t)];
            var m = new FLVER2.Material(tm.Name.Replace(t, n), tm.MTD, 0) { GXIndex = tm.GXIndex, Index = tm.Index };
            foreach (var x in tm.Textures)
                m.Textures.Add(new FLVER2.Texture(x.ParamName, x.Path.Replace(t, n), x.TilingScale, x.TilingTypeU, x.TilingTypeV, x.Unk14, x.Unk18, x.Unk1C));
            foreach (var tex in m.Textures)
            {
                string slot = tex.ParamName switch { "g_DiffuseTexture" => "g_Diffuse", "g_SpecularTexture" => "g_Specular", "g_BumpmapTexture" => "g_Bumpmap", _ => "" };
                var s = ds1.Textures.FirstOrDefault(x => x.ParamName == slot && !string.IsNullOrEmpty(x.Path));
                if (s != null) tUse[Path.GetFileNameWithoutExtension(tex.Path)] = Path.GetFileNameWithoutExtension(s.Path);
            }
            mats.Add(m);
            return mats.Count - 1;
        }

        var tBody = dst.Meshes.First(m => dst.Materials[m.MaterialIndex].Name == o.BodyMaterial);
        int normalW = tBody.Vertices.Count > 0 ? tBody.Vertices[0].NormalW : 127;
        int layout = tBody.VertexBuffers[0].LayoutIndex;
        var meshes = new List<FLVER2.Mesh>();
        var matIndex = new Dictionary<(string, int), int>();
        int kept = 0, verts = 0;
        foreach (var sm in src.Meshes)
        {
            var sMat = src.Materials[sm.MaterialIndex];
            bool weapon = sMat.Name.StartsWith('#');
            if (weapon && !o.WeaponMaterials.ContainsKey(sMat.Name)) continue;
            string tMat = weapon ? o.WeaponMaterials[sMat.Name] : sMat.MTD.Contains("_Edge", StringComparison.OrdinalIgnoreCase) || sMat.MTD.Contains("Alp", StringComparison.OrdinalIgnoreCase) ? o.EdgeMaterial : o.BodyMaterial;
            if (!matIndex.TryGetValue((tMat, sm.MaterialIndex), out int mi)) matIndex[(tMat, sm.MaterialIndex)] = mi = AddMaterial(tMat, sMat);

            var palette = new List<int>();
            int Slot(int node) { int i = palette.IndexOf(node); if (i < 0) { palette.Add(node); i = palette.Count - 1; } return i; }
            var newVerts = new List<FLVER.Vertex>();
            foreach (var v in sm.Vertices)
            {
                var infl = new List<(int Bone, float W)>();
                for (int k = 0; k < 4; k++)
                {
                    float w = v.BoneWeights[k];
                    if (w <= 0) continue;
                    infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[v.BoneIndices[k]] : v.BoneIndices[k], w));
                }
                if (infl.Count == 0) infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[v.BoneIndices[0]] : sm.NodeIndex, 1f));
                float sum = infl.Sum(x => x.W);
                Vector3 pos = Vector3.Zero, nrm = Vector3.Zero, tan = Vector3.Zero;
                var dst4 = new Dictionary<int, float>();
                foreach (var (b, w0) in infl)
                {
                    float w = w0 / sum;
                    Quaternion r;
                    if (RigidBones.Contains(ChrCompare.Norm(src.Nodes[b].Name)) && Matrix4x4.Invert(w1[b], out var inv1))
                    {
                        var frame = inv1 * w2[map[b]];
                        Matrix4x4.Decompose(frame, out _, out r, out _);
                        pos += w * Vector3.Transform(v.Position, frame);
                    }
                    else
                    {
                        r = Rot(b);
                        pos += w * (w2[map[b]].Translation + Vector3.Transform(v.Position - w1[b].Translation, r));
                    }
                    nrm += w * Vector3.Transform(v.Normal, r);
                    if (v.Tangents.Count > 0) tan += w * Vector3.Transform(new Vector3(v.Tangents[0].X, v.Tangents[0].Y, v.Tangents[0].Z), r);
                    dst4[map[b]] = dst4.GetValueOrDefault(map[b]) + w;
                }
                var nv = new FLVER.Vertex(v) { Position = pos, Normal = Vector3.Normalize(nrm), NormalW = normalW };
                nv.Tangents.Clear();
                var t3 = tan.LengthSquared() > 1e-8f ? Vector3.Normalize(tan) : new Vector3(1, 0, 0);
                nv.Tangents.Add(new Vector4(t3, v.Tangents.Count > 0 ? v.Tangents[0].W : 1));
                while (nv.Colors.Count < 2) nv.Colors.Add(new FLVER.VertexColor(1f, 1f, 1f, 1f));
                var top = dst4.OrderByDescending(x => x.Value).Take(4).ToList();
                float ts = top.Sum(x => x.Value);
                nv.BoneIndices = new FLVER.VertexBoneIndices();
                nv.BoneWeights = new FLVER.VertexBoneWeights();
                for (int k = 0; k < top.Count; k++) { nv.BoneIndices[k] = Slot(top[k].Key); nv.BoneWeights[k] = top[k].Value / ts; }
                newVerts.Add(nv);
            }
            if (weapon && palette.Count == 1)
            {
                // lie like the template's own weapon on the same bone (blade down, edge forward; shield face out)
                int tmi = TemplateMaterial(dst, tMat, t);
                var reference = dst.Meshes.FirstOrDefault(m => m.MaterialIndex == tmi && m.BoneIndices.Count == 1 && m.BoneIndices[0] == palette[0]);
                if (reference != null) AlignLike(newVerts, reference.Vertices, w2[palette[0]].Translation);
            }
            var fs = sm.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? sm.FaceSets[0];
            var mesh = new FLVER2.Mesh
            {
                MaterialIndex = mi,
                NodeIndex = tBody.NodeIndex,
                BoneIndices = palette,
                Dynamic = 1,
                UseBoneWeights = tBody.UseBoneWeights,
                VertexBuffers = [new FLVER2.VertexBuffer(layout)],
                FaceSets = [new FLVER2.FaceSet(FLVER2.FaceSet.FSFlags.None, fs.TriangleStrip, fs.CullBackfaces, fs.Unk06, new List<int>(fs.Indices))],
                Vertices = newVerts,
            };
            if (tBody.BoundingBox != null)
                mesh.BoundingBox = new FLVER2.Mesh.BoundingBoxes { Min = Min(newVerts), Max = Max(newVerts), Unk = tBody.BoundingBox.Unk };
            meshes.Add(mesh);
            kept++; verts += newVerts.Count;
        }

        // template meshes kept as they are (e.g. DS2's bow for the bow variant), with their own material
        keepTex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tm in dst.Meshes.Where(m => o.KeepTemplateMeshes.Contains(dst.Materials[m.MaterialIndex].Name)))
        {
            var tMatl = dst.Materials[tm.MaterialIndex];
            foreach (var tex in tMatl.Textures) keepTex.Add(Path.GetFileNameWithoutExtension(tex.Path).Replace(t, n));
            mats.Add(tMatl);
            tm.MaterialIndex = mats.Count - 1;
            meshes.Add(tm);
        }
        dst.Materials = mats;
        dst.Meshes = meshes;
        var all = meshes.SelectMany(m => m.Vertices).ToList();
        dst.Header.BoundingBoxMin = Min(all);
        dst.Header.BoundingBoxMax = Max(all);
        report = $"{kept} meshes, {verts} vertices, {mats.Count} materials, textures " + string.Join(", ", texUse.Select(kv => $"{kv.Key}←{kv.Value}"));
        // (Build checks every DS1 texture named here was found; a missing one would silently become a dark placeholder)
        return dst;
    }

    /// <summary>
    /// A template material by name, or "NAME@BONE" when several share the name (c1320: "WP_A_0401" on L_shield and on
    /// R_Weapon): the one whose mesh is skinned to that bone.
    /// </summary>
    internal static int TemplateMaterial(FLVER2 dst, string spec, string t)
    {
        string name = spec, bone = "";
        int at = spec.IndexOf('@');
        if (at >= 0) { name = spec[..at]; bone = ChrCompare.Norm(spec[(at + 1)..]); }
        for (int i = 0; i < dst.Materials.Count; i++)
        {
            if (dst.Materials[i].Name != name) continue;
            if (bone.Length == 0 || dst.Meshes.Any(m => m.MaterialIndex == i && m.BoneIndices.Any(b => ChrCompare.Norm(dst.Nodes[b].Name) == bone)))
                return i;
        }
        throw new InvalidDataException($"{t} has no material '{spec}'");
    }

    /// <summary>
    /// Turns a rigid weapon mesh about the grip so its principal axes (longest, middle, shortest extent) lie along the
    /// reference mesh's, each axis signed towards its farther end (a blade points away from the grip, not the pommel).
    /// </summary>
    static void AlignLike(List<FLVER.Vertex> verts, IList<FLVER.Vertex> reference, Vector3 grip)
    {
        var a = Axes(verts.Select(v => v.Position - grip).ToList());
        var r = Axes(reference.Select(v => v.Position - grip).ToList());
        // row-vector convention: v · Aᵀ = coordinates along a's axes, · R = the same coordinates along r's axes
        var am = new Matrix4x4(a[0].X, a[1].X, a[2].X, 0, a[0].Y, a[1].Y, a[2].Y, 0, a[0].Z, a[1].Z, a[2].Z, 0, 0, 0, 0, 1);
        var rm = new Matrix4x4(r[0].X, r[0].Y, r[0].Z, 0, r[1].X, r[1].Y, r[1].Z, 0, r[2].X, r[2].Y, r[2].Z, 0, 0, 0, 0, 1);
        var rot = am * rm;
        foreach (var v in verts)
        {
            v.Position = grip + Vector3.TransformNormal(v.Position - grip, rot);
            v.Normal = Vector3.Normalize(Vector3.TransformNormal(v.Normal, rot));
            if (v.Tangents.Count > 0)
            {
                var t = Vector3.Normalize(Vector3.TransformNormal(new Vector3(v.Tangents[0].X, v.Tangents[0].Y, v.Tangents[0].Z), rot));
                v.Tangents[0] = new Vector4(t, v.Tangents[0].W);
            }
        }
    }

    /// <summary>Principal axes of points (Jacobi eigen-decomposition of the covariance), longest first, each pointing
    /// towards its farther extreme; the third is the cross product of the first two (a rotation, never a mirror).</summary>
    static Vector3[] Axes(List<Vector3> pts)
    {
        var c = new double[3, 3];
        foreach (var p in pts)
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    c[i, j] += (double)p[i] * p[j];
        var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 50; sweep++)
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (Math.Abs(c[p, q]) < 1e-12) continue;
                    double theta = (c[q, q] - c[p, p]) / (2 * c[p, q]);
                    double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    if (theta == 0) t = 1;
                    double cs = 1 / Math.Sqrt(t * t + 1), sn = t * cs;
                    for (int k = 0; k < 3; k++)
                    {
                        double ckp = c[k, p], ckq = c[k, q];
                        c[k, p] = cs * ckp - sn * ckq; c[k, q] = sn * ckp + cs * ckq;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double cpk = c[p, k], cqk = c[q, k];
                        c[p, k] = cs * cpk - sn * cqk; c[q, k] = sn * cpk + cs * cqk;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = cs * vkp - sn * vkq; v[k, q] = sn * vkp + cs * vkq;
                    }
                }
        var order = Enumerable.Range(0, 3).OrderByDescending(i => c[i, i]).ToArray();
        var axes = order.Select(i => new Vector3((float)v[0, i], (float)v[1, i], (float)v[2, i])).ToArray();
        for (int k = 0; k < 2; k++)
        {
            float max = pts.Max(p => Vector3.Dot(p, axes[k])), min = pts.Min(p => Vector3.Dot(p, axes[k]));
            if (-min > max) axes[k] = -axes[k];
        }
        axes[2] = Vector3.Normalize(Vector3.Cross(axes[0], axes[1]));
        return axes;
    }

    /// <summary>Shortest-arc rotation turning direction a into b.</summary>
    static Quaternion Arc(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d > 0.99999f) return Quaternion.Identity;
        if (d < -0.99999f)
        {
            var axis = Vector3.Cross(a, Vector3.UnitX);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(a, Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var c = Vector3.Cross(a, b);
        return Quaternion.Normalize(new Quaternion(c, 1 + d));
    }

    static Vector3 Min(IEnumerable<FLVER.Vertex> vs) => vs.Aggregate(new Vector3(float.MaxValue), (a, v) => Vector3.Min(a, v.Position));
    static Vector3 Max(IEnumerable<FLVER.Vertex> vs) => vs.Aggregate(new Vector3(float.MinValue), (a, v) => Vector3.Max(a, v.Position));

    /// <summary>Every texture of the DS1 character (its chrbnd TPFs, the texture chrbnd <c>Ds1TexChr</c>, and split
    /// chrtpfbhd/bdt archives of bigger characters) by name. Shared by the interim port and the 1:1 port (session 8).</summary>
    internal static Dictionary<string, TPF.Texture> LoadDs1Textures(string dsrRoot, Options o)
    {
        var ds1Tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (string chr in new[] { o.Ds1Chr, o.Ds1TexChr })
        {
            string path = Path.Combine(dsrRoot, "chr", chr + ".chrbnd.dcx");
            if (!File.Exists(path)) continue;
            var chrbnd = BND3.Read(path);
            foreach (var f in chrbnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var tex in TPF.Read(f.Bytes).Textures) ds1Tex[tex.Name] = tex;
            // bigger characters keep their textures in a split archive: chrtpfbhd inside the chrbnd, .chrtpfbdt beside it
            var bhd = chrbnd.Files.FirstOrDefault(f => f.Name.EndsWith(".chrtpfbhd", StringComparison.OrdinalIgnoreCase));
            string bdt = Path.Combine(dsrRoot, "chr", chr + ".chrtpfbdt");
            if (bhd != null && File.Exists(bdt))
                foreach (var f in BXF3.Read(bhd.Bytes, File.ReadAllBytes(bdt)).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".tpf.dcx", StringComparison.OrdinalIgnoreCase)))
                    foreach (var tex in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) ds1Tex[tex.Name] = tex;
        }
        return ds1Tex;
    }

    /// <summary>The template's texbnd with every texture renamed for model n (<see cref="UniqueTexName"/>) and DS1 pixels
    /// where our materials use them (texUse: template texture name → DS1 texture name); kept template meshes' textures stay.</summary>
    internal static byte[] WriteTexbnd(string data, string t, string n, Options o, Dictionary<string, string> texUse, HashSet<string> keepTex, Dictionary<string, TPF.Texture> ds1Tex)
    {
        var texbnd = BND4.Read(Path.Combine(data, "model", "chr", t + ".texbnd"));
        foreach (var f in texbnd.Files)
        {
            var tpf = TPF.Read(f.Bytes);
            foreach (var tex in tpf.Textures)
            {
                string newName = tex.Name.Replace(t, n);
                string kind = newName[^2..].ToLowerInvariant(); // _d _n _s
                if (keepTex.Contains(newName)) { tex.Name = UniqueTexName(newName, n); continue; } // a kept template mesh's texture
                (byte[] Bytes, byte Format) px;
                if (texUse.TryGetValue(newName, out string? ds1Name) && ds1Tex.TryGetValue(ds1Name, out var s))
                    px = kind switch
                    {
                        "_n" => (Ds2Tex.Normal(s.Bytes), Ds2Tex.FormatNormal),
                        "_s" => (Ds2Tex.Specular(s.Bytes), Ds2Tex.FormatDxt1),
                        _ when newName.StartsWith(o.BodyMaterial, StringComparison.OrdinalIgnoreCase) && (o.BodySaturation != 1f || o.BodyBrightness != 1f)
                            => Ds2Tex.ColorGraded(s.Bytes, o.BodySaturation, o.BodyBrightness),
                        _ => Ds2Tex.Color(s.Bytes),
                    };
                else
                    px = kind switch { "_n" => (Ds2Tex.FlatNormal(), Ds2Tex.FormatNormal), "_s" => (Ds2Tex.Solid(0, 32, 126), Ds2Tex.FormatDxt1), _ => (Ds2Tex.Solid(60, 55, 50), Ds2Tex.FormatDxt1) };
                tex.Name = UniqueTexName(newName, n);
                tex.Bytes = px.Bytes;
                tex.Format = px.Format;
                tex.Mipmaps = (byte)Ds2Tex.MipCount(px.Bytes);
            }
            f.Bytes = tpf.Write();
            f.Name = UniqueTexPath(f.Name.Replace(t, n), n);
        }
        return texbnd.Write();
    }

    /// <summary>The template's ACB for model n: ids replaced, texture assets renamed (<see cref="UniqueTexPath"/>), the
    /// cloth asset dropped when the cloth files are.</summary>
    internal static byte[] RewriteAcb(byte[] bytes, string t, string n, bool dropCloth)
    {
        var acb = ACB.Read(ReplaceAscii(bytes, t, n));
        if (dropCloth) acb.Assets.RemoveAll(a => a is ACB.Asset.General g && g.AbsolutePath.Contains("_Cloth", StringComparison.OrdinalIgnoreCase));
        foreach (var a in acb.Assets.OfType<ACB.Asset.Texture>())
        {
            a.AbsolutePath = UniqueTexPath(a.AbsolutePath, n);
            if (!string.IsNullOrEmpty(a.RelativePath)) a.RelativePath = UniqueTexPath(a.RelativePath, n);
        }
        return acb.Write();
    }

    /// <summary>A copy of the template's material <paramref name="templateName"/> for model n, recording in
    /// <paramref name="texUse"/> which DS1 texture each of its diffuse/specular/normal slots takes from <paramref name="ds1"/>.</summary>
    internal static FLVER2.Material MaterialFromTemplate(FLVER2 template, string templateName, FLVER2.Material ds1, string t, string n, Dictionary<string, string> texUse)
    {
        var tm = template.Materials[TemplateMaterial(template, templateName, t)];
        var m = new FLVER2.Material(tm.Name.Replace(t, n), tm.MTD, 0) { GXIndex = tm.GXIndex, Index = tm.Index };
        foreach (var x in tm.Textures)
            m.Textures.Add(new FLVER2.Texture(x.ParamName, x.Path.Replace(t, n), x.TilingScale, x.TilingTypeU, x.TilingTypeV, x.Unk14, x.Unk18, x.Unk1C));
        foreach (var tex in m.Textures)
        {
            string slot = tex.ParamName switch { "g_DiffuseTexture" => "g_Diffuse", "g_SpecularTexture" => "g_Specular", "g_BumpmapTexture" => "g_Bumpmap", _ => "" };
            var s = ds1.Textures.FirstOrDefault(x => x.ParamName == slot && !string.IsNullOrEmpty(x.Path));
            if (s != null) texUse[Path.GetFileNameWithoutExtension(tex.Path)] = Path.GetFileNameWithoutExtension(s.Path);
        }
        return m;
    }

    /// <summary>A texture name owned by model n alone: "c2550_WP_1400_M_d" (names already holding "c2550" stay).</summary>
    internal static string UniqueTexName(string name, string n) => name.Contains(n, StringComparison.OrdinalIgnoreCase) ? name : $"{n}_{name}";

    /// <summary>UniqueTexName on the file name of a path (FLVER material path, ACB asset path, texbnd entry name).</summary>
    internal static string UniqueTexPath(string path, string n)
    {
        int cut = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/')) + 1;
        string file = path[cut..];
        int dot = file.IndexOf('.');
        string stem = dot < 0 ? file : file[..dot], ext = dot < 0 ? "" : file[dot..];
        return path[..cut] + UniqueTexName(stem, n) + ext;
    }

    /// <summary>Same-length ASCII and UTF-16 replacement inside a binary file (model ids in ACB/physics/ragdoll files).</summary>
    internal static byte[] ReplaceAscii(byte[] bytes, string from, string to)
    {
        var result = (byte[])bytes.Clone();
        foreach (var enc in new Encoding[] { Encoding.ASCII, Encoding.Unicode })
        {
            byte[] a = enc.GetBytes(from), b = enc.GetBytes(to);
            for (int i = 0; i + a.Length <= result.Length; i++)
                if (result.AsSpan(i, a.Length).SequenceEqual(a)) { b.CopyTo(result, i); i += a.Length - 1; }
        }
        return result;
    }
}
