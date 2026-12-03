using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lordran.Tools.Build.Chr;
using Lordran.Tools.Formats;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;
using static GearPort.Cells;
using static Lordran.Tools.Formats.Morpheme.MorphemeMath;

namespace GearPort.Movesets;

/// <summary>
/// <c>port-ds2-movesets [--weapons DS3ID+DS3ID | --weapons all] [--budget SECONDS --resume 1] [--fresh 1]</c>: DS3 weapons'
/// own attack animations as ADDITIVE DS2 SotFS content (research: /home/user/research/ds2-movesets.md Q1-Q5,
/// ds3-movesets.md; pipeline notes /home/user/research/moveset-pipeline.md). Reads the vanilla c0001.anibnd.dcx and
/// c000100_pl/_snd/_sfx.tae (<see cref="Ds2DataDir"/>), the DS3 c0000 anibnds (<see cref="Ds3ChrDir"/>) and
/// out\ds2\regulation.bnd (port-ds2-params); writes out\ds2\movesets\ (anibnd + TAEs, a report, numbers.tsv, the clip
/// cache) and the params back into out\ds2\regulation.bnd. Rules MV1-MV6, MV8-MV11:
/// <list type="bullet">
/// <item><b>MV1 slots</b>: <see cref="Slots"/> maps DS2 WeaponActionCategoryParam slots to DS3 local animation ids (DS3's
/// behaviour c0000.hkx names the CMSGs: AttackRightLight1/2 = 030000/030010, Heavy1Start/Heavy2Start = 030320/030340,
/// LightDash = 030500, LightStep (rolling) = 030900, Backstep = 030920; Both* = 034xxx). DS2 has two R1 slots, so DS3's
/// third R1 (030020) has no host (research U4). A slot whose DS3 id does not resolve (no TAE entry or no clip in the
/// provided archives) takes its <see cref="SlotDef.Fallback"/> port (backstep → rolling attack: only a23/a26/a36 have a
/// 030920, so DS3's script presumably plays LightStep for the others; INFERRED), else keeps the template's row.</item>
/// <item><b>MV1b dual blades</b> (isDualBlade): DS3's twin attacks are AttackBothLeft1/2/Dash/Step = 033000/033010/033500/
/// 033900 (behaviour CMSG names); DS2 has no L1 twin-attack slot for one weapon, so they host the 2H R1 #1/#2, running and
/// rolling slots (<see cref="DualBladeLocal"/>; INFERRED: two-handing a DS2 weapon is the closest "both blades" stance).</item>
/// <item><b>MV2 numbers</b>: a ported attack plays as attackAnim = CC·10⁶ + HH·10⁴ + NNNN with CC and HH of the template
/// slot's DS2 attack (so the cloned state's AttackID_Category switch picks the same child as vanilla). NNNN ≥
/// <see cref="NumberBase"/> (vanilla tops out at 0335) comes from out\ds2\movesets\numbers.tsv, a table keyed by the
/// shared port (MV8), append-only so numbers stay stable when weapons are added.</item>
/// <item><b>MV3 clip</b>: DS3 clip decoded (<see cref="Ds3AnimSource"/>), bridged and retargeted by bone name onto
/// c0001's rig with root motion (Echoes' Ds1AnimBridge + NpcIdle.Retarget), encoded by NsaEncoder, appended to the file-name
/// table and the anibnd (BND id = clip index, NMB last).</item>
/// <item><b>MV4 network</b>: every vanilla state of SM 1610 entered on AttackID_Number = the template number (R state from hubs
/// 0/1, L state with the mirror node from hubs 2/3) is cloned (NmbNetClone.AddCategoryOn + <see cref="NmbNetClone.AddEntry"/>
/// for the second hub) on the new number. In each clone the leaves that played the template clip play the new clip (both
/// anim sets) with NEW event tracks: the template leaf's tracks time-warped (<see cref="Warp"/>: clip fractions, anchors
/// 0, hit start, hit end, 1), TimeAct = the new TAE id, and the cancel tracks of <see cref="CancelFromDs3"/> ending where
/// DS3's JumpTable window starts. Other leaves of the clone (other weapon classes) stay as cloned: no ported weapon
/// requests them. <b>MV4b</b>: when the template state has no leaf of the template's own class (e.g. CC 33 Homunculus
/// Mace: SM 1610 has no a33 running attack, so the AttackID_Category switch falls to a neighbour whose choice rule is not
/// known), the template leaf is the nearest class's and EVERY class leaf of the clone plays the new clip.</item>
/// <item><b>MV5 TAE</b>: c000100_pl/_snd/_sfx get the template attack's animation (hit 2200, sounds, effects: DS2's own swing
/// sounds), its times warped by the same anchors in seconds and its length = the DS3 clip's. The pl hit window thus equals
/// DS3's event-1 window exactly.</item>
/// <item><b>MV6 params</b>: per weapon and slot a WeaponAttackMotionParam row (copy of the template's, attackAnim = the new id,
/// play speeds 1.0 because DS3 clips are authored at game speed) with PlayerDamageParam copies of the template's damage
/// rows; one WeaponActionCategoryParam row (copy of the template weapon's, ported slots re-pointed: Single + Left for 1H,
/// Single for 2H; Dual / Guard / throws stay); WeaponParam.weaponActionCategoryId → it.</item>
/// <item><b>MV8 shared ports</b>: an attack is keyed by (resolved DS3 TAE, entry, clip, template attackAnim); weapons whose
/// slots resolve to the same key share one clip, one set of cloned states and one TAE animation. Only the WAM / damage /
/// WAC rows are per weapon.</item>
/// <item><b>MV9 weapon arts</b>: the art hosts in atkIdOppositeSingle2HandStrong (two-handed L2, where vanilla DS2 keeps its
/// weapon specials; research Q5), with the 2H R2 #1 attack as template (state, TAE, WAM). The DS3 animation is the first
/// entry (local id ending in 0) of the weapon's swordArtsType block (<see cref="ArtBlock"/>) that has a hit (event 1): a
/// one-shot art is itself, a stance art (036000 Stomp, 036200 Stance/Hold) becomes the stance's first attack (036050,
/// 036230). Arts with no hit in the block (buffs, Quickstep, parries) are skipped and logged: their effect needs
/// SpEffect / Bullet rows DS2 lacks; bullets of ported arts (DS3 event 2) are logged as not ported.</item>
/// <item><b>MV10 clip cache and budget</b>: converted clips are cached in out\ds2\movesets\cache (key: DS3 clip, DS2 rig +
/// channel map CRC, converter version); with --budget the conversion stops when time is up and the command exits 3 (run
/// again with --resume 1). --fresh 1 empties the cache first (give it to the first call only).</item>
/// <item><b>MV11 errors</b>: a slot or weapon that cannot be ported (no template state, no leaf, decode error) is skipped with
/// its reason in the report instead of failing the run; a weapon without any port keeps its template moveset.</item>
/// </list>
/// <see cref="VerifyAll"/> runs after the build without the game: the edited network and TAEs re-read, every vanilla node /
/// bundle / clip / TAE animation is unchanged, new clips decode back, and the param → network → clip → TAE chain resolves.
/// </summary>
public static partial class Ds2MovesetPorter
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const int AttackSm = 1610;
    public const string NumberCp = "AttackID_Number";
    /// <summary>NNNN of new attack numbers starts here (vanilla ≤ 0335). Untested in game (U1): if ported attacks do not
    /// start at all, lower it (e.g. 0400) and delete out\ds2\movesets\numbers.tsv.</summary>
    public const int WamBase = 10_900_000, WacBase = 9000, NumberBase = 1000;
    /// <summary>out\ds2\movesets\weapons.txt: the DS3 ids of the last run (merge-ds2 rebuilds the files for them on the pack).</summary>
    public const string WeaponList = "weapons.txt", NumberTable = "numbers.tsv";
    /// <summary>Bump when the clip conversion (retarget / encoder / bridge) changes: cached clips are then rebuilt.</summary>
    public const int ConverterVersion = 1;
    /// <summary>The spell step (Ds2SpellCastPort.cs) changed SpellParam rows of the out regulation: WriteParams saves SpellParam too.</summary>
    static bool SpellParamsChanged;

    /// <summary>A DS2 WAC slot group fed by one DS3 animation. Slot = index in the weapon's WAM id block.
    /// <paramref name="TemplateSlot"/>: the template WAC field whose WAM is copied (default the first of Ds2Slots).</summary>
    public sealed record SlotDef(int Slot, string Name, int Ds3Local, string[] Ds2Slots, int Fallback = -1, string? TemplateSlot = null, bool Art = false)
    {
        public string TemplateField => TemplateSlot ?? Ds2Slots[0];
    }

    public static readonly SlotDef[] Slots =
    [
        new(0, "1H R1 #1", 30000, ["atkIdSingle1HandNormal1st", "atkIdLeft1HandNormal1st"]),
        new(1, "1H R1 #2", 30010, ["atkIdSingle1HandNormal2nd", "atkIdLeft1HandNormal2nd"]),
        new(2, "1H R2 #1", 30320, ["atkIdSingle1HandStrong1st", "atkIdLeft1HandStrong1st"]),
        new(3, "1H R2 #2", 30340, ["atkIdSingle1HandStrong2nd", "atkIdLeft1HandStrong2nd"]),
        new(4, "1H running", 30500, ["atkIdSingle1HandDash", "atkIdLeft1HandDash"]),
        new(5, "1H rolling", 30900, ["atkIdSingle1HandRolling", "atkIdLeft1HandRolling"]),
        new(6, "1H backstep", 30920, ["atkIdSingle1HandStep", "atkIdLeft1HandStep"], Fallback: 5),
        new(10, "2H R1 #1", 34000, ["atkIdSingle2HandNormal1st"]),
        new(11, "2H R1 #2", 34010, ["atkIdSingle2HandNormal2nd"]),
        new(12, "2H R2 #1", 34320, ["atkIdSingle2HandStrong1st"]),
        new(13, "2H R2 #2", 34340, ["atkIdSingle2HandStrong2nd"]),
        new(14, "2H running", 34500, ["atkIdSingle2HandDash"]),
        new(15, "2H rolling", 34900, ["atkIdSingle2HandRolling"]),
        new(16, "2H backstep", 34920, ["atkIdSingle2HandStep"], Fallback: 15),
        new(20, "weapon art", 0, ["atkIdOppositeSingle2HandStrong"], TemplateSlot: "atkIdSingle2HandStrong1st", Art: true),
    ];

    /// <summary>MV1b: DS3 AttackBothLeft1/2, AttackBothLeftDash, AttackBothLeftStep of a dual-blade weapon → DS2 slot.</summary>
    public static readonly Dictionary<int, int> DualBladeLocal = new() { [10] = 33000, [11] = 33010, [14] = 33500, [15] = 33900 };

    /// <summary>MV9: SwordArtsParam.swordArtsType → first local id of its animation block (research ds3-movesets O8; melee
    /// types only: bows' 036500/037100/037200 and the catalyst prayers 037900 are out of scope).</summary>
    public static readonly Dictionary<int, int> ArtBlock = new()
    {
        [1] = 36800, [2] = 36000, [4] = 36200, [11] = 36400, [12] = 37600, [13] = 36700, [14] = 37700,
        [18] = 38000, [21] = 38300, [22] = 38400, [23] = 38500, [24] = 38700,
    };

    /// <summary>MV9: arts that are not attacks although their TAEs carry short event-1 windows (a033_037700 Perseverance
    /// 0.1-0.2 s, a042_038020 Quickstep 0-0.1 s, a020_038700 Blind Spot, a103_038400 Sharpen): by swordArtsType (parry,
    /// self-buffs, prayers, dodges) or by SwordArtsParam row name (types 22/24 mix attacks and non-attacks). Skipped and logged:
    /// their effect needs SpEffect rows or a movement DS2's slot cannot give.</summary>
    public static readonly Dictionary<int, string> NonAttackArtTypes = new()
    {
        [1] = "parry", [12] = "self-buff (Warcry)", [14] = "self-buff (Perseverance / Galvanize)", [16] = "prayer", [17] = "prayer", [27] = "prayer", [28] = "prayer",
        [18] = "dodge (Quickstep)",
    };
    public static readonly HashSet<string> NonAttackArtNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Parry", "Spell Parry", "Quickstep", "Blind Spot", "Sharpen", "Warcry", "Perseverance", "Galvanize", "Steady Chant",
    };

    /// <summary>MV4 cancel rule (INFERRED, research U3): a DS2 CancelControl track's single event is the window in which
    /// that input does NOT cancel the attack (template a31_01_0010: R1 blocked to 0.457, roll to 0.671, move to 0.714, in
    /// the order DS3's JumpTables open: attack 4 → dodge 26 → move 11); it ends where the DS3 JumpTable window starts.</summary>
    public static readonly Dictionary<string, (int Jt, string Ds3)> CancelFromDs3 = new()
    {
        ["CancelControl_Attack1L"] = (4, "Right Hand Attack Anim Cancel"),
        ["CancelControl_Attack1H"] = (4, "Right Hand Attack Anim Cancel"),
        ["CancelControl_Attack2L"] = (16, "Left Hand Attack Anim Cancel"),
        ["CancelControl_Attack2H"] = (16, "Left Hand Attack Anim Cancel"),
        ["CancelControl_Avoid"] = (26, "Dodge Movement Anim Cancel"),
        ["CancelControl_Move"] = (11, "Anim Cancel by Movement Key Input"),
    };

    /// <summary>k of a DS3 port: weapons 9,000,000+ → 0..~250; shields 19,000,000..19,099,999 (2026-12-03 shield scope) → 300..399,
    /// below the DS1 front-end's 400+.</summary>
    public static int K(int ds2Item) => ds2Item / 1000 is >= 19000 and < 19100 ? 300 + ds2Item / 1000 - 19000 : ds2Item / 1000 - 9000;

    /// <summary>Shield scope (install-prep15, 2026-12-03): a DS3 shield given by id (--weapons; "all" still leaves shields out)
    /// ports only its weapon art's attack, on the two-handed L2 (atkIdOppositeSingle2HandStrong, as the melee arts). Its own
    /// two-handed R1 / running / rolling set (DS3 033xxx) cannot be hosted: a DS2 greatshield's two-handed attacks (number
    /// 340010) have no state in the attack state machine (SM 1610), so the porter finds no template state to clone. Guard,
    /// parry, bash and the left hand keep the DS2 greatshield template.</summary>
    public static readonly HashSet<int> ShieldSlots = [20];
    public static int WamId(int k, int slot) => WamBase + 1000 * k + 10 * slot;
    public static int WacId(int k) => WacBase + k;

    // ------------------------------------------------------------------ data

    /// <summary>One ported attack (MV8: shared by every weapon slot that resolves to the same <see cref="Key"/>).</summary>
    public sealed class Port
    {
        public string Key = "", FirstUse = "";
        public int Ds3Local, TemplateAnim, Cc, Hh, TemplateNumber, NewNumber, NewAnim;
        public Ds3AnimSource.Resolved Ds3 = null!;
        /// <summary>The game the animation comes from (DS3 or DS1).</summary>
        public IMoveSource Src = null!;
        public double Ds3Duration, TemplateDuration;
        public (double S, double E) Ds3Hit, TemplateHit;   // seconds
        public Dictionary<int, double> Ds3Jt = [];          // JumpTable id → first start (s)
        public ClipResult Clip = null!;
        public NsaAnim Back => Clip.Back;
        public string ClipName = "";
        public uint Crc;
        public int ClipIndex, TemplateClip, TemplateLeaf;
        /// <summary>MV4b: the template state has no leaf of the template's class: every class leaf of a clone is re-pointed.</summary>
        public bool AllClassLeaves;
        public uint MapId;
        public long TemplateTae;
        public V3? TemplateRootEnd;
        public List<(int Template, int Clone, List<int> Leaves)> States = [];
        public List<string> TrackLog = [], TaeLog = [], Notes = [];
        /// <summary>Clip-fraction anchors (template → DS3) of <see cref="Warp"/>.</summary>
        public double[] From = [], To = [];
    }

    /// <summary>One converted clip (MV3) and its retarget checks; cached (MV10).</summary>
    public sealed class ClipResult
    {
        public byte[] Nsa = [];
        public NsaAnim Back = null!;
        public double Scale, FaceYawDeg, EncodeMaxDeg, RootEndCm, MaxStepDeg, MaxStepSrcDeg;
        public int Mapped, Ds2Bones;
        public string MaxStepBone = "";
        public List<string> Ds2Unmapped = [];
        public Dictionary<string, double> JointCm = [];
        public bool Cached;
    }

    /// <summary>A weapon slot played by a port, with its own WAM row.</summary>
    public sealed class Use
    {
        public SlotDef Slot = null!;
        public Port P = null!;
        public int TemplateWam, NewWam;
    }

    public sealed class Weapon
    {
        public int Ds3Id, Ds2Item, TemplateItem, K, SpAtk, Motion, TemplateWac, NewWac, ArtsType = -1;
        public bool DualBlade;
        public string Name = "", ArtName = "";
        /// <summary>Source game: "DS3" (Ds3Id = DS3 EquipParamWeapon id) or "DS1" (Ds3Id holds the DS1 id).</summary>
        public string Game = "DS3";
        public IMoveSource? Src;
        public List<Use> Uses = [];
        /// <summary>Catalyst scope (anim survey 2026-12-02): only these <see cref="SlotDef.Slot"/>s are ported, the rest keep the
        /// template (a DS2 staff's R1 / rolling / L2 are its casts; its R2s are melee strikes). Null = every slot.</summary>
        public HashSet<int>? OnlySlots;
        public List<string> Kept = [];
        /// <summary>Unresolved slots that use another slot's port (<see cref="SlotDef.Fallback"/>).</summary>
        public List<(SlotDef Slot, Use U)> Aliases = [];
        public bool Ported => Uses.Count > 0;
    }

    public sealed class Build
    {
        public Dictionary<string, byte[]> Files = [];   // relative path (morpheme4/chr/c0001.anibnd.dcx, timeact/chr/...) → bytes
        public List<Weapon> Weapons = [];
        public List<Port> Ports = [];
        public List<string> Report = [];
        public List<string> Problems = [];
        /// <summary>Clips left for the next run (MV10 budget): nothing was written.</summary>
        public int Pending;
        public int NodesBefore, NodesAfter;
        /// <summary>The spell step's new AttackID_Number values (SM 4620) and TAE ids (VerifyAdditive).</summary>
        public List<int> SpellNumbers = [];
        public List<long> SpellAnims = [];
    }

    static string F(double v, string fmt = "0.###") => v.ToString(fmt, Inv);

    // ------------------------------------------------------------------ command

    public static int Run(string[] args)
    {
        string outDir = Path.Combine(Program.Paths["out"], "ds2");
        string reg = Path.Combine(outDir, "regulation.bnd");
        if (!File.Exists(reg)) { Console.Error.WriteLine($"{reg} missing: run port-ds2-params first"); return 1; }
        string arg = Program.Paths.GetValueOrDefault("weapons", "6250000");
        List<string> scopeLog = [];
        var ids = arg == "all" ? InScope(out scopeLog) : arg == "none" ? [] : arg.Split('+', ',').Select(int.Parse).ToList();
        if (scopeLog.Count > 0) Console.WriteLine(scopeLog[^1]);
        var weapons = LoadWeapons(ids);
        if (weapons == null) return 1;
        if (Program.Paths.GetValueOrDefault("ds1", "0") == "1")
        {
            var d1 = LoadDs1Weapons(reg, scopeLog);
            if (d1 == null) return 1;
            weapons.AddRange(d1);
            Console.WriteLine(scopeLog[^1]);
        }
        // shield-scope ports last (2026-12-03): the earlier ports' clone nodes and clip indices stay where an earlier build put them
        weapons = [.. weapons.Where(w => w.OnlySlots != ShieldSlots), .. weapons.Where(w => w.OnlySlots == ShieldSlots)];
        var build = BuildAll(weapons, reg);
        build.Report.InsertRange(0, scopeLog);
        if (build.Pending > 0)
        {
            foreach (var l in build.Report.Where(l => l.StartsWith("clips:"))) Console.WriteLine(l);
            Console.WriteLine($"{build.Pending} clips left: run again with --resume 1 (exit 3)");
            return 3;
        }
        string mv = Path.Combine(outDir, "movesets");
        Directory.CreateDirectory(mv);
        File.WriteAllLines(Path.Combine(mv, WeaponList), ids.Select(i => i.ToString(Inv)));
        File.WriteAllLines(Path.Combine(mv, "weapons-ds1.txt"), weapons.Where(w => w.Game == "DS1").Select(w => w.Ds3Id.ToString(Inv)));
        foreach (var (rel, bytes) in build.Files)
        {
            string p = Path.Combine(mv, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, bytes);
        }
        if (build.Files.Count > 0)
        {
            var vc = System.Diagnostics.Stopwatch.StartNew();
            var v = VerifyAll(build, reg);
            v.Report.Add($"time (s): verify {vc.Elapsed.TotalSeconds:0.0}");
            build.Report.AddRange(v.Report); build.Problems.AddRange(v.Problems);
        }
        File.WriteAllLines(Path.Combine(mv, "report.txt"), build.Report.Concat(build.Problems.Select(p => "PROBLEM: " + p)));
        File.WriteAllLines(Path.Combine(mv, "movesets.tsv"), Table(build));
        foreach (var l in build.Report.Where(l => !l.StartsWith(' ') && !l.StartsWith("scope:"))) Console.WriteLine(l);   // details: report.txt
        foreach (var p in build.Problems) Console.WriteLine("PROBLEM: " + p);
        var ported = build.Weapons.Where(x => x.Ported).ToList();
        Console.WriteLine($"{ported.Sum(x => x.Uses.Count)} weapon slots of {ported.Count}/{build.Weapons.Count} weapons ({ported.Count(x => x.Uses.Any(u => u.Slot.Art))} arts) played by {build.Ports.Count} ported attacks; network {build.NodesBefore} → {build.NodesAfter} of 65535 nodes → {mv} ({build.Problems.Count} problems)");
        return build.Problems.Count == 0 ? 0 : 2;
    }

    /// <summary>--weapons all: the melee DS3 weapons with own attack clips (TAE aS entries 030000-035999 whose clip is in the
    /// archives) and a GearPort DS2 row (out\ds2\weapon-rows.tsv; "same weapon in DS2" rows of out\ds3-to-ds2-weapons.tsv
    /// are left alone: DS2's own weapon stays untouched). Ranged weapons and shields are logged and left out.</summary>
    public static List<int> InScope(out List<string> log)
    {
        log = [];
        var rows = File.ReadLines(Path.Combine(Program.Paths["out"], "ds3-to-ds2-weapons.tsv")).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length > 9).ToList();
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var src = Ds3AnimSource.Open(Ds3ChrDir());
        var withRow = File.ReadLines(Path.Combine(Program.Paths["out"], "ds2", "weapon-rows.tsv")).Skip(1).Select(l => l.Split('\t')[0]).Where(x => int.TryParse(x, out _)).Select(int.Parse).ToHashSet();
        var ids = new List<int>();
        int same = 0;
        foreach (var c in rows)
        {
            int id = int.Parse(c[0]);
            var r = ds3["EquipParamWeapon"][id];
            if (r == null) continue;
            int sp = I(r, "spAtkCategory");
            var tae = src.Tae(sp);
            if (sp == 0 || tae == null) continue;
            int own = tae.Animations.Count(a => a.ID is >= 30000 and < 36000 && a.MiniHeader is not TAE.Animation.AnimMiniHeader.ImportOtherAnim
                && !(a.MiniHeader is TAE.Animation.AnimMiniHeader.Standard s && s.ImportsHKX) && src.ClipBytes(sp * 1_000_000 + (int)a.ID) != null);
            if (own == 0) continue;
            bool row = withRow.Contains(id);
            if (c[2] != "melee") { log.Add($"scope: {id} {c[1]} ({c[2]}, {own} own clips{(row ? "" : ", no GearPort row")}): out of scope (ranged / shield)"); continue; }
            if (!row) { same++; log.Add($"scope: {id} {c[1]}: \"{c[7]}\": DS2's own weapon and moveset stay untouched"); continue; }
            ids.Add(id);
        }
        log.Add($"scope: {ids.Count} melee weapons with own DS3 attack clips and a GearPort DS2 row; {same} \"same weapon in DS2\" left alone");
        return ids;
    }

    /// <summary>First k of DS1 weapons (WAM 11,300,000+, WAC 9400+): DS3 ports use k = DS2 item / 1000 − 9000 (0–~250).</summary>
    public const int Ds1KBase = 400;
    /// <summary>Catalyst scope: the ported slots (1H R2 #1 #2, 2H R2 #1 #2) and the DS2 staff templates whose R2s are melee
    /// strikes (Sorcerer's Staff WAC 3800: R2 20040700/800, 2H R2 20040900/1000; R1 / rolling / L2 cast).</summary>
    public static readonly HashSet<int> CatalystSlots = [2, 3, 12, 13], Ds2StaffTemplates = [3800000];

    /// <summary>
    /// --ds1 1 (2026-11-09): the DS1 melee weapons of the Collection DS2 pack (out\ds2\ds1-to-ds2-gear.tsv, result ok; built by
    /// Lordran.Tools collection-ds1-gear) get their own DS1 attacks (<see cref="Ds1AsDs2Source"/>). Their WeaponParam rows live
    /// only in the pack (--pack), so absent ones are copied into out\ds2\regulation.bnd first (identical rows; merge-ds2
    /// --add-only --update-fields WeaponParam.weaponActionCategoryId then installs just the new WAC id). k comes from
    /// out\ds2\movesets\ds1-k.tsv (append-only, so ids stay stable). Shields, bows, catalysts keep the template (scope as
    /// DS3 ports), except own-category catalysts on a staff template: their R2s only (<see cref="CatalystSlots"/>).
    /// --ds1-weapons DS1ID+DS1ID narrows the set.
    /// </summary>
    public static List<Weapon>? LoadDs1Weapons(string regPath, List<string> log)
    {
        string gearTsv = Path.Combine(Program.Paths["out"], "ds2", "ds1-to-ds2-gear.tsv");
        if (!File.Exists(gearTsv)) { Console.Error.WriteLine($"{gearTsv} missing"); return null; }
        var head = File.ReadLines(gearTsv).First().Split('\t');
        int C(string n) => Array.IndexOf(head, n);
        var rows = File.ReadLines(gearTsv).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length > C("result") && c[C("result")] == "ok" && c[C("kind")] != "armor" && int.TryParse(c[C("ds2Item")], out _) && int.TryParse(c[C("template")], out _)).ToList();
        var only = Program.Paths.TryGetValue("ds1-weapons", out var ow) ? ow.Split('+', ',').Select(int.Parse).ToHashSet() : null;
        var ds1 = Ds1ToDs3.Ds3From1.LoadDs1();
        // the school-wide DS1 catalyst categories (Sorcerer's Catalyst, Pyromancy Flame, Talisman: 0 / 52): not a catalyst's own
        var ds1ClassCats = new[] { 1300000, 1330000, 1360000 }.Select(i => ds1["EquipParamWeapon"][i]).Where(x => x != null).Select(x => I(x!, "spAtkcategory")).ToHashSet();
        var dsr = MovesetsDs3.Ds1MoveSource.Open(Path.Combine(Ds1ToDs3.Ds3From1.Dsr, "chr"));
        var src = new Ds1AsDs2Source(dsr);

        // stable k
        Directory.CreateDirectory(MovesetDir);
        string kPath = Path.Combine(MovesetDir, "ds1-k.tsv");
        var kOf = File.Exists(kPath) ? File.ReadLines(kPath).Skip(1).Select(l => l.Split('\t')).ToDictionary(c => int.Parse(c[0]), c => int.Parse(c[1])) : [];
        int nextK = kOf.Count == 0 ? Ds1KBase : kOf.Values.Max() + 1;

        var weapons = new List<Weapon>();
        int outOfScope = 0;
        foreach (var c in rows)
        {
            int id = int.Parse(c[C("ds1Id")]);
            if (only != null && !only.Contains(id)) continue;
            var r = ds1["EquipParamWeapon"][id];
            if (r == null) { log.Add($"scope: DS1 {id} {c[C("name")]}: no DSR EquipParamWeapon row"); continue; }
            string kind = Ds1ToDs3.Map.Kind(r);
            // catalyst scope (anim survey 2026-12-02): a DS1 catalyst with its own spAtkcategory (Tin Banishment / Tin
            // Crystallization / Demon's Catalyst a127, Manus Catalyst a136; not the school-wide a52 of talismans and flames)
            // on a DS2 staff template gets its own R2 strikes (1H / 2H R2 #1 #2); R1, rolling and L2 stay the staff's casts.
            HashSet<int>? slotsOnly = null;
            int sp = I(r, "spAtkcategory");
            if (kind == "catalyst" && sp > 0 && !ds1ClassCats.Contains(sp) && Ds2StaffTemplates.Contains(int.Parse(c[C("template")])))
                slotsOnly = CatalystSlots;
            // the Skull Lantern (a121 own R1 set over the a41 catalyst class) sits on a melee template in DS2 (Club): every slot,
            // as a melee weapon (its light stays a can't-carry line)
            else if (kind == "lantern" && sp > 0 && !Ds2StaffTemplates.Contains(int.Parse(c[C("template")])))
                log.Add($"scope: DS1 {id} {c[C("name")]} (lantern, own a{sp}, melee template {c[C("template")]}): ported as a melee weapon");
            else if (kind != "melee") { outOfScope++; log.Add($"scope: DS1 {id} {c[C("name")]} ({kind}): out of scope (template moveset kept)"); continue; }
            if (!kOf.TryGetValue(id, out int k)) kOf[id] = k = nextK++;
            if (slotsOnly != null) log.Add($"scope: DS1 {id} {c[C("name")]} (catalyst, own a{sp}): R2 slots only (1H / 2H R2 #1 #2), the casts keep the staff template");
            weapons.Add(new Weapon
            {
                Game = "DS1", Src = src, Ds3Id = id, Name = c[C("name")], Ds2Item = int.Parse(c[C("ds2Item")]), TemplateItem = int.Parse(c[C("template")]), K = k,
                SpAtk = sp, Motion = I(r, "wepmotionCategory"), OnlySlots = slotsOnly,
            });
        }
        File.WriteAllLines(kPath, new[] { "ds1Id\tk" }.Concat(kOf.OrderBy(kv => kv.Value).Select(kv => $"{kv.Key}\t{kv.Value}")));

        // the k blocks must be free in vanilla DS2
        var vanilla = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        foreach (var w in weapons)
        {
            int lo = WamId(w.K, 0);
            if (vanilla["WeaponAttackMotionParam"].Rows.Any(x => x.ID >= lo && x.ID < lo + 1000) || vanilla["PlayerDamageParam"].Rows.Any(x => x.ID >= lo && x.ID < lo + 1000) || vanilla["WeaponActionCategoryParam"][WacId(w.K)] != null)
            { Console.Error.WriteLine($"DS1 {w.Name}: k {w.K} collides with vanilla WAM/damage/WAC ids"); return null; }
        }

        // the pack's WeaponParam rows into out\ds2\regulation.bnd
        if (weapons.Count > 0)
        {
            if (!Program.Paths.TryGetValue("pack", out var pack)) { Console.Error.WriteLine("--ds1 1 needs --pack DIR (the DS2 pack holding the DS1 weapon rows)"); return null; }
            var packReg = BND4.Read(Ds2RegulationCipher.Decrypt(File.ReadAllBytes(Path.Combine(pack, "title", "enc_regulation.bnd.dcx"))));
            var pk = GameParams.LoadDs2(packReg, Program.Paths["smithbox"]);
            var regBnd = BND4.Read(regPath);
            var ds2 = GameParams.LoadDs2(regBnd, Program.Paths["smithbox"]);
            var wp = ds2["WeaponParam"];
            int added = 0;
            foreach (var w in weapons)
            {
                if (wp[w.Ds2Item] != null) continue;
                var pr = pk["WeaponParam"][w.Ds2Item];
                if (pr == null) { Console.Error.WriteLine($"DS1 {w.Name}: WeaponParam {w.Ds2Item} is not in the pack"); return null; }
                wp.Rows.Add(Clone(wp, pr, w.Ds2Item, pr.Name ?? ""));
                added++;
            }
            if (added > 0)
            {
                wp.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
                foreach (var f in regBnd.Files.Where(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == "WeaponParam")) f.Bytes = wp.Write();
                regBnd.Write(regPath);
            }
            log.Add($"scope: DS1 {weapons.Count} melee weapons ({outOfScope} shields / ranged / catalysts keep their template); {added} WeaponParam rows copied from the pack into {regPath}");
        }
        else log.Add("scope: DS1 no melee weapons selected");
        return weapons;
    }

    /// <summary>The ported DS3 weapons <paramref name="ids"/> (out\ds3-to-ds2-weapons.tsv + DS3 EquipParamWeapon), null on error.</summary>
    public static List<Weapon>? LoadWeapons(IEnumerable<int> ids)
    {
        var map = File.ReadLines(Path.Combine(Program.Paths["out"], "ds3-to-ds2-weapons.tsv")).Skip(1).Select(l => l.Split('\t'))
            .Where(c => c.Length > 9 && int.TryParse(c[8], out _)).ToDictionary(c => int.Parse(c[0]));
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var weapons = new List<Weapon>();
        foreach (int id in ids)
        {
            if (!map.TryGetValue(id, out var c)) { Console.Error.WriteLine($"DS3 weapon {id} is not in out/ds3-to-ds2-weapons.tsv"); return null; }
            var r = ds3["EquipParamWeapon"][id] ?? throw new InvalidDataException($"DS3 EquipParamWeapon {id} missing");
            int arts = I(r, "swordArtsParamId");
            var sa = ds3["SwordArtsParam"][arts];
            bool shield = c[2] == "shield";
            weapons.Add(new Weapon
            {
                Ds3Id = id, Name = c[1], Ds2Item = int.Parse(c[8]), TemplateItem = int.Parse(c[5]), K = K(int.Parse(c[8])),
                SpAtk = I(r, "spAtkCategory"), Motion = I(r, "wepmotionCategory"), DualBlade = I(r, "isDualBlade") != 0,
                ArtsType = sa == null ? -1 : I(sa, "swordArtsType"), ArtName = ds3.RowName("SwordArtsParam", arts),
                OnlySlots = shield ? ShieldSlots : null,
            });
        }
        return weapons;
    }

    static IEnumerable<string> Table(Build b)
    {
        yield return "ds3Id\tname\tslot\tds3Anim\tds3Clip\thow\tds3Dur\tds3Hit\ttemplateWam\ttemplateAnim\ttemplateHit\tnewNumber\tnewAnim\tnewWam\tclip\tstates\tjointMaxCm\tencodeMaxDeg\tsharedWith";
        foreach (var w in b.Weapons)
            foreach (var u in w.Uses)
            {
                var p = u.P;
                yield return string.Join('\t', w.Ds3Id, w.Name, u.Slot.Name, p.Ds3Local, p.Ds3.ClipId, p.Ds3.How, F(p.Ds3Duration), $"{F(p.Ds3Hit.S)}-{F(p.Ds3Hit.E)}",
                    u.TemplateWam, p.TemplateAnim, $"{F(p.TemplateHit.S)}-{F(p.TemplateHit.E)}", p.NewNumber, p.NewAnim, u.NewWam, $"{p.ClipIndex} {p.ClipName}",
                    string.Join(" ", p.States.Select(s => $"{s.Template}→{s.Clone}")), F(p.Clip.JointCm.Values.DefaultIfEmpty(0).Max(), "0.0"), F(p.Clip.EncodeMaxDeg),
                    p.FirstUse == $"{w.Name} {u.Slot.Name}" ? "" : p.FirstUse);
            }
    }

    // ------------------------------------------------------------------ build

    static (BND4 Bnd, DCX.CompressionInfo? Comp, BinderFile Nmb) ReadAnibnd(byte[] raw)
    {
        DCX.CompressionInfo? comp = null;
        if (DCX.Is(raw)) raw = DCX.Decompress(raw, out comp);
        var bnd = BND4.Read(raw);
        return (bnd, comp, bnd.Files.First(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The base file of a gamedata-relative path (morpheme4/chr/c0001.anibnd.dcx, timeact/chr/c000100_pl.tae): by
    /// default under <see cref="Ds2DataDir"/>; <see cref="MergeIntoPack"/> points it at a pack's own files.</summary>
    public static Func<string, string> BaseFile = rel => Path.Combine(Ds2DataDir(), rel.Replace('/', Path.DirectorySeparatorChar));
    public const string AnibndRel = "morpheme4/chr/c0001.anibnd.dcx";
    public static string TaeRel(string kind) => $"timeact/chr/c000100_{kind}.tae";
    public static readonly string[] FileRels = [AnibndRel, TaeRel("pl"), TaeRel("snd"), TaeRel("sfx")];
    public static string AnibndPath => BaseFile(AnibndRel);
    public static string TaePath(string kind) => BaseFile(TaeRel(kind));
    static string MovesetDir => Path.Combine(Program.Paths["out"], "ds2", "movesets");

    /// <summary>MV9: the DS3 local id of a weapon's art: the first entry (local id ending in 0) of its swordArtsType block
    /// that resolves to a clip with a hit (event 1). Null with the reason when there is none.</summary>
    static (int Local, Ds3AnimSource.Resolved? Res, string Note) ArtLocal(IMoveSource src, Weapon w)
    {
        if (NonAttackArtTypes.TryGetValue(w.ArtsType, out string? kind)) return (0, null, $"swordArtsType {w.ArtsType} \"{w.ArtName}\" is a {kind}, not an attack: needs SpEffect rows / movement DS2's slot lacks");
        if (NonAttackArtNames.Contains(w.ArtName)) return (0, null, $"\"{w.ArtName}\" (swordArtsType {w.ArtsType}) is not an attack: needs SpEffect rows / movement DS2's slot lacks");
        if (!ArtBlock.TryGetValue(w.ArtsType, out int block)) return (0, null, $"swordArtsType {w.ArtsType} has no melee art block");
        var locals = new SortedSet<int>();
        foreach (int t in new[] { w.SpAtk, w.Motion })
            if (src.Tae(t) is { } tae) foreach (var a in tae.Animations) if (a.ID >= block && a.ID < block + 100 && a.ID % 10 == 0) locals.Add((int)a.ID);
        var tried = new List<string>();
        foreach (int l in locals)
        {
            Ds3AnimSource.Resolved? r;
            try { r = src.Resolve(w.SpAtk, w.Motion, l); } catch (Exception e) { tried.Add($"{l:D6} ({e.Message})"); continue; }
            if (r == null) continue;
            // a hit = event 1 with attackType 0 (64 = parry, e.g. a161_038400)
            if (r.Entry.Events.Any(e => e.Type == 1 && BitConverter.ToInt32(e.GetParameterBytes(false), 0) == 0)) return (l, r, tried.Count > 0 ? $"first hit of block {block:D6} (skipped {string.Join(", ", tried)})" : $"first hit of block {block:D6}");
            tried.Add($"{l:D6} no hit");
        }
        return (0, null, $"block {block:D6} has no entry with a hit ({(tried.Count > 0 ? string.Join(", ", tried) : "no entries")}): buff / movement / parry art, needs SpEffect or Bullet rows DS2 lacks");
    }

    public static Build BuildAll(List<Weapon> weapons, string regPath)
    {
        var b = new Build { Weapons = weapons };
        var clock = System.Diagnostics.Stopwatch.StartNew(); var times = new List<string>();
        void Lap(string what) { times.Add($"{what} {clock.Elapsed.TotalSeconds:0.0}"); clock.Restart(); }
        foreach (var p in new[] { AnibndPath, TaePath("pl"), TaePath("snd"), TaePath("sfx") })
            if (!File.Exists(p)) throw new FileNotFoundException($"DS2 file missing: {p} (Michael's PC: C:\\Modding\\BonfireCollection\\data\\ds2\\{Path.GetRelativePath(Ds2DataDir(), p)})");
        var regBnd = BND4.Read(regPath);
        var ds2 = GameParams.LoadDs2(regBnd, Program.Paths["smithbox"]);
        IMoveSource? ds3src = weapons.Any(w => w.Src == null) ? Ds3AnimSource.Open(Ds3ChrDir()) : null;
        foreach (var w in weapons) w.Src ??= ds3src;
        var (bnd, comp, nmbFile) = ReadAnibnd(File.ReadAllBytes(AnibndPath));
        var ed = new NmbNetClone(nmbFile.Bytes);
        var nmb = ed.Nmb;
        var rigBundle = nmb.Bundles[nmb.IndexOf(1)];
        var rig = NmbRig.Read(rigBundle.Data);
        var mapBundles = nmb.Bundles.Where(x => x.Type == 2).ToDictionary(x => x.AssetId);
        var maps = mapBundles.ToDictionary(kv => kv.Key, kv => NmbChannelMap.Read(kv.Value.Data));
        var fileNames = NmbFileNamesFull.Read(nmb.Bundles[nmb.IndexOf(13)].Data);
        int vanillaClips = fileNames.Files.Count;
        var nsas = bnd.Files.Where(f => f.Name.EndsWith(".nsa", StringComparison.OrdinalIgnoreCase)).ToList();
        if (nmbFile.ID != vanillaClips) throw new InvalidDataException($"c0001.anibnd: NMB id {nmbFile.ID} != clip count {vanillaClips}");
        var net0 = ed.View();
        b.NodesBefore = net0.NodeCount;
        if (net0.GetNode(AttackSm).Type != 10 || NmbNetEdit.NodeNames(ed.X).Values.All(n => n != "ControlParameters|" + NumberCp))
            throw new InvalidDataException($"c0001: node {AttackSm} is not the attack state machine of DS2 v1.0.3.0 (research E12)");
        var numbers0 = Numbers(ed.X);
        var taes = new[] { "pl", "snd", "sfx" }.ToDictionary(k => k, k => Ds2TaeFile.Read(File.ReadAllBytes(TaePath(k))));
        b.Report.Add($"inputs: {AnibndPath} ({nsas.Count} NSAs, {vanillaClips} file names, network {net0.NodeCount} nodes; SM {AttackSm}: {numbers0.Count} AttackID_Number values); TAEs {string.Join(", ", taes.Select(t => $"_{t.Key} {t.Value.Anims.Count}"))}; {string.Join(", ", weapons.Select(w => w.Src!).Distinct().Select(x => $"{x.Game} skeleton {x.Skeleton.Names.Count} bones"))}; params {regPath}");

        var wam = ds2["WeaponAttackMotionParam"]; var wac = ds2["WeaponActionCategoryParam"]; var wp = ds2["WeaponParam"];
        var ports = new Dictionary<string, Port>();
        var leafRe = new Regex(@"^a(\d\d)_(\d\d)_(\d\d\d\d)_", RegexOptions.IgnoreCase);

        Lap("inputs");
        // ---- MV1 / MV8 / MV9 selection (vanilla network only: nothing is edited yet)
        foreach (var w in weapons)
        {
            var src = w.Src!;
            var row = wp[w.Ds2Item];
            var trow = wp[w.TemplateItem];
            if (row == null || trow == null) { w.Kept.Add($"weapon skipped: WeaponParam {(row == null ? w.Ds2Item : w.TemplateItem)} missing in {regPath}"); continue; }
            w.TemplateWac = I(trow, "weaponActionCategoryId"); w.NewWac = WacId(w.K);
            var tw = wac[w.TemplateWac];
            if (tw == null) { w.Kept.Add($"weapon skipped: template WeaponActionCategoryParam {w.TemplateWac} missing"); continue; }
            b.Report.Add($"== {w.Ds3Id} {w.Name}: DS2 item {w.Ds2Item} (template {w.TemplateItem}, WAC {w.TemplateWac}); DS3 wepmotionCategory {w.Motion}, spAtkCategory {w.SpAtk}, swordArtsType {w.ArtsType} \"{w.ArtName}\"{(w.DualBlade ? ", dual blade" : "")}; k {w.K}");
            foreach (var s in Slots)
            {
                if (w.OnlySlots != null && !w.OnlySlots.Contains(s.Slot)) { w.Kept.Add($"{s.Name}: {(w.OnlySlots == ShieldSlots ? "shield" : "catalyst")} scope → template kept"); continue; }
                int tWam = I(tw, s.TemplateField);
                var tr = tWam > 0 ? wam[tWam] : null;
                if (tr == null) { w.Kept.Add($"{s.Name}: template {s.TemplateField} = WAM {tWam} missing"); continue; }
                Ds3AnimSource.Resolved? res = null;
                int local = s.Ds3Local;
                string how = "";
                try
                {
                    if (s.Art)
                    {
                        (local, res, how) = ArtLocal(src, w);
                        if (res == null) { w.Kept.Add($"{s.Name}: {how} → template {s.Ds2Slots[0]} kept"); continue; }
                    }
                    else
                    {
                        if (w.DualBlade && DualBladeLocal.TryGetValue(s.Slot, out int dl) && src.Resolve(w.SpAtk, w.Motion, dl) is { } dr) { local = dl; res = dr; how = $"dual blade: DS3 {dl:D6} for {s.Ds3Local:D6}"; }
                        else res = src.Resolve(w.SpAtk, w.Motion, local);
                    }
                }
                catch (Exception e) { w.Kept.Add($"{s.Name}: DS3 {local} unresolved ({e.Message}) → template WAM {tWam} kept"); continue; }
                if (res == null) { w.Kept.Add($"{s.Name}: DS3 a{w.SpAtk}/a{w.Motion} have no {local:D6} → template WAM {tWam} kept"); continue; }
                int tAnim = I(tr, "attackAnim");
                string key = $"{res.TaeNumber}:{res.Entry.ID}:{res.ClipId}:{tAnim}";
                if (!ports.TryGetValue(key, out var p))
                {
                    p = new Port
                    {
                        Key = key, FirstUse = $"{w.Name} {s.Name}", Ds3 = res, Src = src, Ds3Local = local, TemplateAnim = tAnim, Cc = tAnim / 1_000_000,
                        TemplateNumber = tAnim % 1_000_000, Hh = tAnim % 1_000_000 / 10_000,
                    };
                    if (how != "") p.Notes.Add(how);
                    if (!numbers0.TryGetValue(p.TemplateNumber, out var routes)) { w.Kept.Add($"{s.Name}: template number {p.TemplateNumber} (WAM {tWam}) has no state in SM {AttackSm} → kept"); continue; }
                    // template leaf: the class's own leaf, else (MV4b) the nearest class's
                    var tState = routes[0].State;
                    var cands = new List<(int Leaf, int Cc, int Clip)>();
                    foreach (int n in ed.Subtree(tState))
                    {
                        var node = net0.GetNode(n);
                        if (node.Type != 104 || NmbNetwork.Find(node, 21) is not { } sa) continue;
                        int ci = net0.ClipIndex(sa);
                        var m = ci < fileNames.Files.Count ? leafRe.Match(fileNames.Files[ci]) : Match.Empty;
                        if (m.Success && int.Parse(m.Groups[2].Value) == p.Hh && int.Parse(m.Groups[3].Value) == p.TemplateNumber % 10_000) cands.Add((n, int.Parse(m.Groups[1].Value), ci));
                    }
                    if (cands.Count == 0) { w.Kept.Add($"{s.Name}: state {tState} (number {p.TemplateNumber}) has no class leaf → kept"); continue; }
                    var pick = cands.OrderBy(c => Math.Abs(c.Cc - p.Cc)).ThenBy(c => c.Cc).First();
                    if (pick.Cc != p.Cc)
                    {
                        p.AllClassLeaves = true;
                        p.Notes.Add($"MV4b: state {tState} has no a{p.Cc:D2} leaf (classes {string.Join(",", cands.Select(c => c.Cc).Distinct())}): template leaf a{pick.Cc:D2}, every class leaf re-pointed");
                    }
                    p.TemplateLeaf = pick.Leaf; p.TemplateClip = pick.Clip;
                    var tsa = NmbNetwork.Find(net0.GetNode(pick.Leaf), 21)!;
                    p.TemplateDuration = net0.ClipDuration(tsa);
                    p.MapId = net0.U32(tsa.Offset + 0x78);
                    try { p.TemplateTae = TimeActOf(ed, pick.Leaf); }
                    catch (Exception e) { w.Kept.Add($"{s.Name}: {e.Message} → kept"); continue; }
                    if (!maps.ContainsKey(p.MapId)) { w.Kept.Add($"{s.Name}: leaf {pick.Leaf} channel map {p.MapId:X8} missing → kept"); continue; }
                    ports[key] = p;
                }
                w.Uses.Add(new Use { Slot = s, P = p, TemplateWam = tWam, NewWam = WamId(w.K, s.Slot) });
            }
            foreach (var s in Slots.Where(s => s.Fallback >= 0 && w.Uses.All(u => u.Slot != s)))
                if (w.Uses.FirstOrDefault(u => u.Slot.Slot == s.Fallback) is { } fu)
                {
                    w.Aliases.Add((s, fu));
                    w.Kept.RemoveAll(k => k.StartsWith(s.Name + ":"));
                    w.Kept.Add($"{s.Name}: no DS3 {s.Ds3Local:D6} → {fu.Slot.Name}'s port (WAM {fu.NewWam})");
                }
            if (!w.Ported) w.Kept.Add("weapon not ported: no slot resolved; WeaponParam keeps its template WAC");
        }
        var all = ports.Values.Where(p => weapons.Any(w => w.Uses.Any(u => u.P == p))).ToList();

        Lap("selection");
        // ---- MV3 clips (MV10: cached, budgeted)
        string cacheDir = Path.Combine(MovesetDir, "cache");
        Directory.CreateDirectory(cacheDir);
        if (Program.Paths.GetValueOrDefault("fresh", "0") == "1")
            foreach (var f in Directory.GetFiles(cacheDir)) File.Delete(f);   // --fresh 1: rebuild every clip (first call only)
        uint rigCrc = NmbNetClone.Crc32Bzip2(rigBundle.Data);
        var clipKeys = all.Select(p => (p.Ds3.ClipId, p.MapId)).Distinct().ToList();
        var clipSrc = all.GroupBy(p => p.Ds3.ClipId).ToDictionary(g => g.Key, g => g.First().Src);
        var results = new Dictionary<(int, uint), ClipResult>();
        var todo = new List<(int Clip, uint Map)>();
        foreach (var ck in clipKeys)
        {
            string stem = Path.Combine(cacheDir, $"a{ck.ClipId / 1_000_000:D3}_{ck.ClipId % 1_000_000:D6}_{ck.MapId:X8}_{rigCrc ^ NmbNetClone.Crc32Bzip2(mapBundles[ck.MapId].Data):X8}_v{ConverterVersion}");
            if (LoadCached(stem) is { } cr) results[ck] = cr;
            else todo.Add(ck);
        }
        var failed = new Dictionary<(int, uint), string>();
        int done = 0, pending = 0;
        var queue = new List<(int Clip, uint Map, Ds1AnimBridge.Ds1Samples S, string Stem)>();
        foreach (var ck in todo)
        {
            if (Program.OutOfTime) { pending++; continue; }
            string stem = Path.Combine(cacheDir, $"a{ck.Clip / 1_000_000:D3}_{ck.Clip % 1_000_000:D6}_{ck.Map:X8}_{rigCrc ^ NmbNetClone.Crc32Bzip2(mapBundles[ck.Map].Data):X8}_v{ConverterVersion}");
            try { queue.Add((ck.Clip, ck.Map, clipSrc[ck.Clip].Samples(ck.Clip), stem)); }
            catch (Exception e) { failed[ck] = e.Message; }
            if (queue.Count >= Math.Max(4, Environment.ProcessorCount) || ck == todo[^1]) Flush();
        }
        Flush();
        void Flush()
        {
            if (queue.Count == 0) return;
            var outR = new ClipResult?[queue.Count]; var errs = new string?[queue.Count];
            Parallel.For(0, queue.Count, i =>
            {
                try { outR[i] = ConvertClip(queue[i].S, rig, maps[queue[i].Map]); }
                catch (Exception e) { errs[i] = e.Message; }
            });
            for (int i = 0; i < queue.Count; i++)
            {
                var ck = (queue[i].Clip, queue[i].Map);
                if (outR[i] is { } r) { results[ck] = r; SaveCached(queue[i].Stem, r); done++; }
                else failed[ck] = errs[i]!;
            }
            queue.Clear();
        }
        b.Report.Add($"clips: {clipKeys.Count} distinct DS3 clips for {all.Count} ports: {clipKeys.Count - todo.Count} from the cache, {done} converted now, {failed.Count} failed, {pending} left for the next run");
        if (pending > 0) { b.Pending = pending; return b; }
        foreach (var (ck, msg) in failed)
            foreach (var p in all.Where(p => (p.Ds3.ClipId, p.MapId) == ck).ToList())
            {
                all.Remove(p);
                foreach (var w in weapons)
                {
                    foreach (var u in w.Uses.Where(u => u.P == p)) w.Kept.Add($"{u.Slot.Name}: DS3 clip {ck.Item1} failed to convert ({msg}) → kept");
                    w.Uses.RemoveAll(u => u.P == p);
                    w.Aliases.RemoveAll(a => a.U.P == p);
                }
            }
        foreach (var w in weapons.Where(w => !w.Ported && !w.Kept.Any(k => k.StartsWith("weapon not ported")))) w.Kept.Add("weapon not ported: no slot left; WeaponParam keeps its template WAC");
        if (all.Count == 0) { b.Problems.Add("nothing to port"); return b; }

        Lap("clips");
        // ---- MV2 numbers (numbers.tsv, append-only)
        string tablePath = Path.Combine(MovesetDir, NumberTable);
        var table = File.Exists(tablePath)
            ? File.ReadLines(tablePath).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length >= 2).ToDictionary(c => c[0], c => int.Parse(c[1]))
            : new Dictionary<string, int>();
        var used = new HashSet<int>(table.Values);
        foreach (var p in all.OrderBy(p => p.Hh).ThenBy(p => p.Ds3.TaeNumber).ThenBy(p => p.Ds3.Entry.ID).ThenBy(p => p.Ds3.ClipId).ThenBy(p => p.TemplateAnim))
        {
            if (!table.TryGetValue(p.Key, out int n) || n / 10_000 != p.Hh || numbers0.ContainsKey(n))
            {
                n = p.Hh * 10_000 + NumberBase;
                while (used.Contains(n) || numbers0.ContainsKey(n)) n++;
                if (n % 10_000 < NumberBase || n / 10_000 != p.Hh) throw new InvalidDataException($"AttackID_Number block {p.Hh:D2}xxxx is full");
                table[p.Key] = n; used.Add(n);
            }
            p.NewNumber = n;
            p.NewAnim = p.Cc * 1_000_000 + n;
        }
        if (all.Select(p => p.NewNumber).Distinct().Count() != all.Count) throw new InvalidDataException("numbers.tsv: two ports share a number");
        File.WriteAllLines(tablePath, new[] { "key (ds3Tae:entry:clip:templateAnim)\tnumber" }.Concat(table.OrderBy(kv => kv.Value).Select(kv => $"{kv.Key}\t{kv.Value}")));
        b.Ports = all;

        foreach (var p in all)
        {
            p.Clip = results[(p.Ds3.ClipId, p.MapId)];
            var tFile = bnd.Files.FirstOrDefault(f => f.ID == p.TemplateClip);
            if (tFile != null) p.TemplateRootEnd = NsaCodec.Decode(NsaFile.Parse(tFile.Bytes)).RootPos[^1];
            p.Ds3Duration = (p.Back.Frames - 1) / p.Back.Fps;
            var evs = p.Ds3.Entry.Events;
            var hits = evs.Where(e => e.Type == 1 || (p.Src.Game == "DS1" && e.Type == 307)).ToList();   // DS1 307: body / left-hand hits
            p.Ds3Hit = hits.Count > 0 ? (hits.Min(e => e.StartTime), hits.Max(e => e.EndTime)) : (double.NaN, double.NaN);
            foreach (var e in evs.Where(e => e.Type == 0).OrderBy(e => e.StartTime))
            {
                int jt = BitConverter.ToInt32(e.GetParameterBytes(false), 0);
                if (!p.Ds3Jt.ContainsKey(jt)) p.Ds3Jt[jt] = e.StartTime;
            }
            if (evs.Any(e => e.Type == 2)) p.Notes.Add($"DS3 bullet events (type 2) not ported: {evs.Count(e => e.Type == 2)} (needs BulletParam rows)");
            p.Crc = NmbNetClone.Crc32Bzip2(p.Clip.Nsa);
            p.ClipName = NmbNetClone.NsaName($"a{p.Cc:D2}_{p.Hh:D2}_{p.NewNumber % 10_000:D4}_{p.Src.ClipTag(p.Ds3.ClipId)}", "untitled", p.Crc);
        }
        int first = ed.AddClips(all.Select(p => (p.ClipName, $"$(RootDir)\\motion_xmd\\c0001_a{p.Cc:D2}_{p.Hh:D2}_{p.NewNumber % 10_000:D4}.xmd", "untitled", p.Crc)).ToList());
        for (int i = 0; i < all.Count; i++) all[i].ClipIndex = first + i;

        Lap("numbers");
        // ---- MV5 TAE (needs the template hit window before the tracks are warped)
        foreach (var p in all)
        {
            var tpl = taes["pl"].Find(p.TemplateTae);
            var th = tpl == null ? [] : Ds2TaeFile.Events(tpl).Where(e => e.Type == 2200).ToList();
            p.TemplateHit = th.Count > 0 ? (th.Min(e => e.Start), th.Max(e => e.End)) : (double.NaN, double.NaN);
            var from = new List<double> { 0 }; var to = new List<double> { 0 };
            if (!double.IsNaN(p.TemplateHit.S) && !double.IsNaN(p.Ds3Hit.S))
            {
                from.Add(p.TemplateHit.S / p.TemplateDuration); to.Add(p.Ds3Hit.S / p.Ds3Duration);
                from.Add(p.TemplateHit.E / p.TemplateDuration); to.Add(p.Ds3Hit.E / p.Ds3Duration);
            }
            // a DS3 hit from frame 0 (e.g. the lances' running attack 0-1.267 s) would give a flat first segment: anchors are
            // nudged 1e-4 of the clip apart (≤ 0.4 ms, inside verify's 1 ms tolerance)
            const double eps = 1e-4;
            for (int i = 1; i < from.Count; i++)
            {
                from[i] = Math.Max(from[i], from[i - 1] + eps); to[i] = Math.Max(to[i], to[i - 1] + eps);
            }
            from.Add(1); to.Add(1);
            bool mono = true;
            for (int i = 1; i < from.Count; i++) mono &= from[i] > from[i - 1] && to[i] > to[i - 1];
            if (!mono) { p.Notes.Add($"anchors not increasing (template hit {p.TemplateHit}, DS3 {p.Ds3Hit}): linear warp"); from = [0, 1]; to = [0, 1]; }
            p.From = [.. from]; p.To = [.. to];
        }
        foreach (var kind in new[] { "pl", "snd", "sfx" })
        {
            var t = taes[kind];
            var byId = t.Anims.ToDictionary(a => a.Id);
            foreach (var p in all)
            {
                if (byId.ContainsKey(p.NewAnim)) throw new InvalidDataException($"c000100_{kind}.tae already has {p.NewAnim}");
                int frames = (int)Math.Round(p.Ds3Duration * 30);
                if (!byId.TryGetValue(p.TemplateTae, out var tpl)) { p.TaeLog.Add($"_{kind}: template {p.TemplateTae} has none → none"); continue; }
                var a = new Ds2TaeFile.Anim { Id = p.NewAnim, Record = (byte[])tpl.Record.Clone(), Blob = (byte[])tpl.Blob.Clone(), BlobStart = tpl.BlobStart, BlobPtrs = [.. tpl.BlobPtrs] };
                long pT = BinaryPrimitives.ReadInt64LittleEndian(a.Record.AsSpan(16));
                int nT = BinaryPrimitives.ReadInt32LittleEndian(a.Record.AsSpan(40));
                float prev = float.NegativeInfinity;
                for (int k = 0; k < nT && pT != 0; k++)
                {
                    int o = (int)(pT - a.BlobStart) + 4 * k;
                    double t0 = BinaryPrimitives.ReadSingleLittleEndian(a.Blob.AsSpan(o));
                    float t1 = (float)(Warp(t0 / p.TemplateDuration, p.From, p.To) * p.Ds3Duration);
                    if (t1 <= prev) throw new InvalidDataException($"_{kind} {p.NewAnim}: warped times not increasing");
                    BinaryPrimitives.WriteSingleLittleEndian(a.Blob.AsSpan(o), t1); prev = t1;
                }
                long inner = BinaryPrimitives.ReadInt64LittleEndian(a.Blob.AsSpan(8));
                if (BinaryPrimitives.ReadInt32LittleEndian(a.Blob) != 0 || inner == 0) throw new InvalidDataException($"c000100_{kind} {p.TemplateTae}: not a standard anim header");
                int lenAt = (int)(inner - a.BlobStart) + 12;
                int len0 = BinaryPrimitives.ReadInt32LittleEndian(a.Blob.AsSpan(lenAt));
                BinaryPrimitives.WriteInt32LittleEndian(a.Blob.AsSpan(lenAt), frames);
                t.Anims.Add(a); byId[a.Id] = a;
                var evs = Ds2TaeFile.Events(a);
                p.TaeLog.Add($"_{kind}: {p.NewAnim} ← {p.TemplateTae} ({evs.Count} events [{string.Join(" ", evs.GroupBy(e => e.Type).Select(g => $"{g.Key}×{g.Count()}"))}], length {len0} → {frames})"
                    + (kind == "pl" ? $"; 2200 {string.Join(" ", evs.Where(e => e.Type == 2200).Select(e => $"{F(e.Start)}-{F(e.End)}"))} s (DS3 event 1 {F(p.Ds3Hit.S)}-{F(p.Ds3Hit.E)})" : ""));
            }
            b.Files[$"timeact/chr/c000100_{kind}.tae"] = t.Write();
        }

        Lap("TAE");
        // ---- MV4 network
        int nextTrackKey = 0;
        var swC = new System.Diagnostics.Stopwatch(); var swT = new System.Diagnostics.Stopwatch(); var swP = new System.Diagnostics.Stopwatch();
        // all clones in one pass (NmbNetClone.CloneBatch; --sequential 1: the per-clone AddCategoryOn + AddEntry it equals)
        var reqs = all.SelectMany(p => numbers0[p.TemplateNumber].GroupBy(x => x.State).Select(g => (P: p, Req: new NmbNetClone.BatchRequest(g.Key, p.NewNumber, g.Select(x => x.Src).ToList(), p.AllClassLeaves ? -1 : p.TemplateClip)))).ToList();
        var clones = new List<NmbNetClone.CloneResult>();
        swC.Start();
        if (Program.Paths.GetValueOrDefault("sequential", "0") == "1")
            foreach (var (_, rq) in reqs)
            {
                var cr = ed.AddCategoryOn(NumberCp, rq.TemplateState, rq.Value, AttackSm);
                // CloneState took the template's first incoming transition (SM record order): the others follow
                var def = ed.Sm(AttackSm);
                int tIdx = def.States.FindIndex(s => s.Node == rq.TemplateState);
                var net1 = ed.View();
                int firstHub = def.States.First(s => net1.GetNode(s.Node).Type is 400 or 402 && s.Dst == tIdx).Src;
                foreach (int h in rq.Hubs.Where(h => h != firstHub)) ed.AddEntry(cr.NewSm, rq.TemplateState, h, rq.Value, NumberCp);
                clones.Add(cr);
            }
        else clones.AddRange(ed.CloneBatch(reqs.Select(r => r.Req).ToList(), NumberCp).Select(r => r.Result));
        swC.Stop();
        var netAll = ed.View();
        int ri = 0;
        foreach (var p in all)
        {
            var trackMap = new Dictionary<uint, uint>();
            for (; ri < reqs.Count && reqs[ri].P == p; ri++)
            {
                int tState = reqs[ri].Req.TemplateState;
                var cr = clones[ri];
                var net = netAll;
                bool Hit(int n)
                {
                    var node = net.GetNode(n);
                    if (node.Type != 104) return false;
                    var sas = node.Attribs.Where(a => a.Type == 21).ToList();
                    if (sas.Any(a => net.ClipIndex(a) == p.TemplateClip)) return true;
                    if (!p.AllClassLeaves) return false;
                    return sas.Any(a => net.ClipIndex(a) < vanillaClips && leafRe.Match(fileNames.Files[net.ClipIndex(a)]) is { Success: true } m
                        && int.Parse(m.Groups[2].Value) == p.Hh && int.Parse(m.Groups[3].Value) == p.TemplateNumber % 10_000);
                }
                var leaves = cr.IdMap.Values.Where(Hit).ToList();
                if (leaves.Count == 0) throw new InvalidDataException($"{p.FirstUse}: clone of {tState} has no leaf on clip {p.TemplateClip}");
                foreach (int leaf in leaves)
                {
                    foreach (var et in net.GetNode(leaf).Attribs.Where(a => a.Type == 23))
                        foreach (var (_, tid, _) in net.Tracks(et))
                        {
                            if (trackMap.ContainsKey(tid)) continue;
                            var tr = ed.Track(tid);
                            var (evs, note) = TrackEvents(tr, p);
                            swT.Start();
                            trackMap[tid] = ed.AddTrack(tid, evs, $"gearport:c0001:moveset:{p.NewAnim}:{tr.Name}:{nextTrackKey++}");
                            swT.Stop();
                            if (p.TrackLog.Count < 16) p.TrackLog.Add($"{tr.Name.Trim()}: {note}");
                        }
                    swP.Start();
                    PointLeaf(ed, leaf, p.ClipIndex, p.Back, trackMap);
                    swP.Stop();
                }
                p.States.Add((tState, cr.NewSm, leaves));
            }
            var uses = weapons.SelectMany(w => w.Uses.Where(u => u.P == p).Select(u => $"{w.Name} {u.Slot.Name}")).ToList();
            b.Report.Add($"  port {p.NewAnim}: DS3 {p.Ds3Local:D6} ({p.Ds3.How}, clip {p.Ds3.ClipId}, {F(p.Ds3Duration)} s, hit {F(p.Ds3Hit.S)}-{F(p.Ds3Hit.E)}) ← template anim {p.TemplateAnim} ({F(p.TemplateDuration)} s, hit {F(p.TemplateHit.S)}-{F(p.TemplateHit.E)}); number {p.TemplateNumber} → {p.NewNumber}; states {string.Join(", ", p.States.Select(s => $"{s.Template}→{s.Clone} (leaves {string.Join("/", s.Leaves)})"))}; clip {p.ClipIndex} {p.ClipName}; used by {string.Join(", ", uses)}");
            var ck = p.Clip;
            b.Report.Add($"    retarget{(ck.Cached ? " (cached)" : "")}: {ck.Mapped}/{ck.Ds2Bones} bones, leg scale {F(ck.Scale)}, facing {F(ck.FaceYawDeg, "0.#")}°, encode max {F(ck.EncodeMaxDeg)}°, max world step {F(ck.MaxStepDeg, "0.#")}° ({ck.MaxStepBone}; DS3 same bone {F(ck.MaxStepSrcDeg, "0.#")}°), root end Δ {F(ck.RootEndCm, "0.#")} cm (end {F(p.Back.RootPos[^1].X, "0.00")},{F(p.Back.RootPos[^1].Y, "0.00")},{F(p.Back.RootPos[^1].Z, "0.00")} m; DS2 template clip {(p.TemplateRootEnd is { } te ? $"{F(te.X, "0.00")},{F(te.Y, "0.00")},{F(te.Z, "0.00")}" : "-")} m); joints (cm) {string.Join(", ", ck.JointCm.Select(kv => $"{kv.Key} {F(kv.Value, "0.#")}"))}; DS2 bones without DS3 namesake: {string.Join(",", ck.Ds2Unmapped)}");
            b.Report.Add($"    tracks: {string.Join("; ", p.TrackLog)}");
            b.Report.Add($"    TAE: {string.Join("; ", p.TaeLog)}");
            foreach (var n in p.Notes) b.Report.Add($"    note: {n}");
        }
        // spell casts (SC1-SC7, Ds2SpellCastPort.cs): after the moveset clones, on the same network / TAEs / params
        SpellStepResult? spells = null;
        if (Program.Paths.GetValueOrDefault("spell-casts", "1") != "0")
        {
            GameParams? packParams = Program.Paths.TryGetValue("pack", out var pk) && File.Exists(Path.Combine(pk, "title", "enc_regulation.bnd.dcx"))
                ? GameParams.LoadDs2(BND4.Read(Ds2RegulationCipher.Decrypt(File.ReadAllBytes(Path.Combine(pk, "title", "enc_regulation.bnd.dcx")))), Program.Paths["smithbox"]) : null;
            spells = SpellCastStep(ed, taes, rig, maps, ds2, packParams, ds3src as Ds3AnimSource ?? Ds3AnimSource.Open(Ds3ChrDir()), false);
            b.Report.AddRange(spells.Report);
            foreach (var kind in new[] { "pl", "snd", "sfx" }) b.Files[$"timeact/chr/c000100_{kind}.tae"] = taes[kind].Write();
            SpellParamsChanged = spells.Fields.Count > 0;
            foreach (var sp in spells.Ports.Where(sp => sp.CastNumber > 0))
            {
                b.SpellNumbers.Add(sp.CastNumber); b.SpellAnims.Add(sp.NewCast);
                if (sp.HasChant) { b.SpellNumbers.Add(sp.ChantNumber); b.SpellAnims.Add(sp.NewChant); }
            }
        }
        // binder: new NSAs take the NMB's id onwards (id = clip index), the NMB moves to the end
        var proto = nsas[0];
        string dir = proto.Name[..(Math.Max(proto.Name.LastIndexOf('\\'), proto.Name.LastIndexOf('/')) + 1)];
        foreach (var p in all) bnd.Files.Insert(bnd.Files.IndexOf(nmbFile), new BinderFile(proto.Flags, p.ClipIndex, dir + p.ClipName, p.Clip.Nsa));
        nmbFile.ID = all[^1].ClipIndex + 1;
        if (spells != null)
            foreach (var c in spells.Clips.OrderBy(c => c.Index))
            {
                bnd.Files.Insert(bnd.Files.IndexOf(nmbFile), new BinderFile(proto.Flags, c.Index, dir + c.Name, c.Nsa));
                nmbFile.ID = Math.Max(nmbFile.ID, c.Index + 1);
            }
        nmbFile.Bytes = ed.Build();
        byte[] outBnd = bnd.Write();
        b.Files["morpheme4/chr/c0001.anibnd.dcx"] = comp != null ? DCX.Compress(outBnd, comp) : outBnd;
        b.NodesAfter = ed.View().NodeCount;
        b.Report.Add($"anibnd: {all.Count} NSAs as ids {first}..{all[^1].ClipIndex}, NMB id {vanillaClips} → {nmbFile.ID}; network {net0.NodeCount} → {b.NodesAfter} nodes (u16 bound 65535: {100.0 * b.NodesAfter / 65535:0.0}%)");
        foreach (var l in ed.Log) b.Report.Add($"  clone: {l}");

        times.Add($"[clones {swC.Elapsed.TotalSeconds:0.0}, tracks {swT.Elapsed.TotalSeconds:0.0}, leaves {swP.Elapsed.TotalSeconds:0.0}]");
        b.Report.Add($"event tracks: {ed.TracksAdded} new bundles, {ed.TracksShared} reused an identical one (GEARPORT_SHARE_TRACKS={(NmbNetClone.ShareTracks ? 1 : 0)})");
        Lap("network + binder");
        // ---- MV6 params
        b.Report.AddRange(WriteParams(weapons, ds2, regBnd, regPath));
        Lap("params");
        b.Report.Add($"time (s): {string.Join(", ", times)}");
        return b;
    }

    /// <summary>MV3 for one DS3 clip: bridge, retarget onto c0001's rig with the leaf's channel map, encode, decode back, checks.</summary>
    static ClipResult ConvertClip(Ds1AnimBridge.Ds1Samples samples, NmbRig rig, NmbChannelMap map2)
    {
        var r = new ClipResult();
        var bridged = Ds1AnimBridge.Bridge(samples);
        var anim = NpcIdle.Retarget(bridged, rig, map2, out var check);
        r.Nsa = NsaEncoder.EncodeFile(anim).Build();
        r.Back = NsaCodec.Decode(NsaFile.Parse(r.Nsa));
        NpcIdle.CompareFor(bridged, r.Back, rig, map2, check);
        double enc = 0;
        for (int c = 0; c < anim.ChannelCount; c++)
            for (int f = 0; f < anim.Frames; f++) enc = Math.Max(enc, AngleDeg(anim.Rot[c][f], r.Back.Rot[c][f]));
        r.EncodeMaxDeg = enc;
        r.Scale = check.Scale; r.FaceYawDeg = check.FaceYawDeg; r.Mapped = check.Mapped; r.Ds2Bones = check.Ds2Bones;
        r.Ds2Unmapped = check.Ds2Unmapped; r.JointCm = check.JointCm;
        WorldSteps(r, bridged, rig, map2);
        var e0 = bridged.Anim.RootPos[^1]; var e1 = r.Back.RootPos[^1];
        r.RootEndCm = 100 * Math.Sqrt(Math.Pow(e0.X - e1.X, 2) + Math.Pow(e0.Y - e1.Y, 2) + Math.Pow(e0.Z - e1.Z, 2));
        return r;
    }

    sealed record CacheMeta(int Version, double Scale, double FaceYawDeg, double EncodeMaxDeg, double RootEndCm, double MaxStepDeg, double MaxStepSrcDeg,
        int Mapped, int Ds2Bones, string MaxStepBone, List<string> Ds2Unmapped, Dictionary<string, double> JointCm, int NsaLength, uint NsaCrc);

    static void SaveCached(string stem, ClipResult r)
    {
        var m = new CacheMeta(ConverterVersion, r.Scale, r.FaceYawDeg, r.EncodeMaxDeg, r.RootEndCm, r.MaxStepDeg, double.IsNaN(r.MaxStepSrcDeg) ? -1 : r.MaxStepSrcDeg,
            r.Mapped, r.Ds2Bones, r.MaxStepBone, r.Ds2Unmapped, r.JointCm, r.Nsa.Length, NmbNetClone.Crc32Bzip2(r.Nsa));
        File.WriteAllBytes(stem + ".nsa", r.Nsa);
        File.WriteAllText(stem + ".json", JsonSerializer.Serialize(m));   // written last: its presence marks a complete entry
    }

    static ClipResult? LoadCached(string stem)
    {
        try
        {
            if (!File.Exists(stem + ".json") || !File.Exists(stem + ".nsa")) return null;
            var m = JsonSerializer.Deserialize<CacheMeta>(File.ReadAllText(stem + ".json"));
            var nsa = File.ReadAllBytes(stem + ".nsa");
            if (m == null || m.Version != ConverterVersion || m.NsaLength != nsa.Length || m.NsaCrc != NmbNetClone.Crc32Bzip2(nsa)) return null;
            return new ClipResult
            {
                Nsa = nsa, Back = NsaCodec.Decode(NsaFile.Parse(nsa)), Scale = m.Scale, FaceYawDeg = m.FaceYawDeg, EncodeMaxDeg = m.EncodeMaxDeg, RootEndCm = m.RootEndCm,
                MaxStepDeg = m.MaxStepDeg, MaxStepSrcDeg = m.MaxStepSrcDeg < 0 ? double.NaN : m.MaxStepSrcDeg, Mapped = m.Mapped, Ds2Bones = m.Ds2Bones,
                MaxStepBone = m.MaxStepBone, Ds2Unmapped = m.Ds2Unmapped, JointCm = m.JointCm, Cached = true,
            };
        }
        catch (Exception) { return null; }
    }

    // ------------------------------------------------------------------ MV6 params

    static List<string> WriteParams(List<Weapon> weapons, GameParams ds2, BND4 regBnd, string regPath)
    {
        var o = new List<string>();
        var wam = ds2["WeaponAttackMotionParam"]; var wac = ds2["WeaponActionCategoryParam"]; var dmg = ds2["PlayerDamageParam"]; var wp = ds2["WeaponParam"];
        foreach (var w in weapons)
        {
            // idempotent: this weapon's id block is ours alone
            int lo = WamId(w.K, 0), hi = WamId(w.K, 0) + 1000;
            wam.Rows.RemoveAll(r => r.ID >= lo && r.ID < hi);
            dmg.Rows.RemoveAll(r => r.ID >= lo && r.ID < hi);
            wac.Rows.RemoveAll(r => r.ID == w.NewWac);
            var item = wp[w.Ds2Item];
            if (!w.Ported)
            {
                // an earlier run may have pointed it at our WAC: back to the template's
                if (item != null && w.TemplateWac > 0 && I(item, "weaponActionCategoryId") == w.NewWac) Set(item, "weaponActionCategoryId", w.TemplateWac);
                o.Add($"  params {w.Name}: not ported ({string.Join("; ", w.Kept)})");
                continue;
            }
            var trow = wac[w.TemplateWac]!;
            var nw = Clone(wac, trow, w.NewWac, $"GearPort {w.Game} {w.Name}");
            var notes = new List<string>();
            foreach (var u in w.Uses)
            {
                var p = u.P;
                var t = wam[u.TemplateWam]!;
                var r = Clone(wam, t, u.NewWam, $"GearPort {w.Game} {w.Name}: {u.Slot.Name}");
                Set(r, "attackAnim", p.NewAnim);
                Set(r, "startPlaySpeed", 1.0); Set(r, "endPlaySpeed", 1.0);
                var dn = new List<string>();
                for (int j = 1; j <= 3; j++)
                {
                    string f = $"damageId{j:D2}";
                    int td = I(t, f);
                    if (td <= 0) continue;
                    var tdr = dmg[td] ?? throw new InvalidDataException($"WAM {u.TemplateWam}.{f} = {td}: no PlayerDamageParam row");
                    int nd = u.NewWam + j - 1;
                    var ndr = Clone(dmg, tdr, nd, $"GearPort {w.Game} {w.Name}: {u.Slot.Name} #{j}");
                    // shield arts (queue 2026-12-03): the ported art's melee hits cost the source's per-use durability (1), not the
                    // DS2 greatshield bash's 13-18 per hit (Havel's 10073600: 16), as the bullet-port greatshields' bash rows
                    // (install-prep16h / 16i). A row that costs nothing (the medium-shield parry 10071100) stays 0.
                    int tdur = I(ndr, "durabilityDamage");
                    if (w.OnlySlots == ShieldSlots && tdur > 1) { Set(ndr, "durabilityDamage", 1); dn.Add($"{nd}.durabilityDamage {tdur} to 1 (source per-use cost)"); }
                    dmg.Rows.Add(ndr);
                    Set(r, f, nd);
                    dn.Add($"{f} {td}→{nd}");
                }
                wam.Rows.Add(r);
                foreach (string slot in u.Slot.Ds2Slots)
                {
                    int before = I(nw, slot);
                    Set(nw, slot, u.NewWam);
                    notes.Add($"{slot} {before}→{u.NewWam}");
                }
                o.Add($"  params {w.Name} {u.Slot.Name}: WAM {u.NewWam} = copy of {u.TemplateWam} (attackAnim {p.TemplateAnim}→{p.NewAnim}, play speed {F(Get(t, "startPlaySpeed"))}/{F(Get(t, "endPlaySpeed"))}→1/1, controlType {I(t, "controlType")}, {string.Join(", ", dn)})");
            }
            foreach (var (s, fu) in w.Aliases)
                foreach (string slot in s.Ds2Slots)
                {
                    int before = I(nw, slot);
                    Set(nw, slot, fu.NewWam);
                    notes.Add($"{slot} {before}→{fu.NewWam} ({fu.Slot.Name})");
                }
            // queue 2026-12-03 (probe pr4, left hand EMPTY): the right weapon's R1 / R2 / running / rolling then read the
            // atkIdDual2Hand* fields, which every vanilla WAC fills with exactly its atkIdSingle1Hand* rows (Longsword 1220:
            // 10031800 ... in both). Ports re-pointed only Single1Hand*, so with an empty left hand they played the template's
            // one-handed moves. Mirror each re-pointed Single1Hand field into Dual2Hand where the template mirrors them too.
            foreach (string s in new[] { "Normal1st", "Normal2nd", "Strong1st", "Strong2nd", "Dash", "Rolling", "Step", "Down", "Fall", "Jump" })
            {
                string one = "atkIdSingle1Hand" + s, dual = "atkIdDual2Hand" + s;
                if (I(trow, dual) != I(trow, one) || I(nw, one) == I(trow, one) || I(nw, dual) == I(nw, one)) continue;
                notes.Add($"{dual} {I(nw, dual)} -> {I(nw, one)} (= {one}, empty left hand)");
                Set(nw, dual, I(nw, one));
            }
            wac.Rows.Add(nw);
            int wac0 = I(item!, "weaponActionCategoryId");
            Set(item!, "weaponActionCategoryId", w.NewWac);
            o.Add($"  params {w.Name}: WAC {w.NewWac} = copy of {w.TemplateWac}, {notes.Count} slots re-pointed ({string.Join("; ", notes)}); WeaponParam {w.Ds2Item}.weaponActionCategoryId {wac0}→{w.NewWac}");
            foreach (var k in w.Kept) o.Add($"  kept: {w.Name} {k}");
        }
        foreach (var p in new[] { wam, wac, dmg }) p.Rows.Sort((a, c) => a.ID.CompareTo(c.ID));
        foreach (var f in regBnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "WeaponParam" or "WeaponActionCategoryParam" or "WeaponAttackMotionParam" or "PlayerDamageParam" || (n == "SpellParam" && SpellParamsChanged)) f.Bytes = ds2[n].Write();
        }
        regBnd.Write(regPath);
        o.Add($"params → {regPath}");
        return o;
    }
}
