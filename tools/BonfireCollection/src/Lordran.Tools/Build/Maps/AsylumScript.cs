using System.Numerics;
using SoulsFormats;

namespace Lordran.Tools.Build.Maps;

/// <summary>
/// The Undead Asylum's DS1 event script (m18_01_00_00.emevd: `lr.cmd emevd-dump`) rebuilt with DS2's means (session 7).
///
/// DS1 → DS2 vocabulary (found in vanilla DS2 scripts; `lr.cmd edd-machines`, `esd-usage`, `obj-states`):
///  - event-driven objects (DS1 "Force Animation Playback" on doors/gates) = prefab objects: prefabeditor/MODEL.pfbbin
///    is the object's state machine, MapObjectGDParam.isPrefab = 1; events request states with 131636(instance, state)
///    and test them with f131653(instance, state, 0). Cloned from o10_1001 (FoFG bars: 10 initial → 70 plays anim
///    10001 → 30 → 80 plays anim 10002 → 10) and o10_9240 (FoFG boulder: 10 → 70 plays anim 1 → 20);
///  - examining something = a key-guide object + 140205(group, instance) (Majula's obelisk helper o04_9300: an invisible
///    prefab object showing KeyGuideParam text); 131638(instance, 1) switches its key guide off;
///  - DS1 ObjAct key doors = DS2 doors + an event owned by the door calling 131602(region, item, usedText, lockedText,
///    flag, 0) (FoFG preset 【Lib】アイテム指定扉開錠; region = only openable from inside: 【Lib】領域指定扉開錠);
///  - fog walls ("Light Wall" o8950/8952: an invisible DS1 box + map SFX) = DS2 white doors o00_0501 (5 m; DS1's are
///    4.07 m) with MapObjectWhiteDoorParam rows (category 1 = boss fog, passFlag = boss killed flag; 5 = two-way);
///    shown/hidden with 130702(instance, 1|0);
///  - DS1 event flags 118xxxxx → DS2 per-map flags 1 BB nnnnnn (FoFG 110000081, TB 102000030): the Asylum's are
///    101000nnn with nnn = DS1's last three digits (16 = boss killed → 101000016).
/// Instance ids: AABB0000 + the DS1 entity id's last four digits (o8541 hall door 1811111 → 18011111).
///
/// Session 8: the hand-written groups for the key doors (37310-37313) and the courtyard fog (37320) are gone: DS1's own
/// 11810100 (slots 3-6) and 11810090 translate by rule (Events.EmevdTranslator: ObjAct key doors, white-door crossing).
/// The hall door's ObjAct group (37330) is now generated from DS1's MSB ObjAct + ObjActParam by the ObjAct rule
/// (<see cref="ObjActGroups"/>). Hand-written still: the boulder (37340), see there. Fix pass: DS1's action-button areas
/// (the crow's nest) get key-guide helpers by rule (<see cref="AreaButtons"/>), so DS1's nest event 11810150 translates.
/// </summary>
public static class AsylumScript
{
    public static int Inst(int ds1Entity) => 18010000 + ds1Entity % 10000;

    // ---- objects (DS1 entity → instance)
    public static readonly int HallDoor = Inst(1811111);      // o8541 "church door (large)" between the courtyard and the hall
    public static readonly int Gate = Inst(1811115);          // o8542: the escape gate on the hall's east side
    public static readonly int FarDoor = Inst(1811110);       // o8544 "church door (small)" to the cliff: Big Pilgrim's Key
    public static readonly int Boulder = Inst(1811215);       // o8530: the rolling iron ball
    public static readonly int BossFog = Inst(1811990);       // o8950: the boss fog on the balcony (return trip)
    public static readonly int CourtyardFog = Inst(1811700);  // o8952: the fog before the courtyard
    public static readonly int PitFog = Inst(1811890);        // o8953: the Stray Demon pit's fog (return trip)
    public const int HallDoorGuide = 18011119;                // invisible "Open" helper in front of the hall door
    public const int HallDoorGuide2 = 18011118;               // a second one for DS1 action buttons (11810313); both face like the door (verified: prompts from the courtyard)
    public static readonly int CellDoor = Inst(1811103);

    // ---- event flags: the universal rule (Events.FlagRules; session 9 npcflags: persistent DS1 flags → DS2 global slots,
    // temporary 1181 5nnn → m18_01's map-slot block)
    static int Fl(int ds1) => Lordran.Tools.Build.Events.FlagRules.Map("m18_01", ds1)!.Value;
    public static readonly int FBossDead = Fl(16), FBoulder = Fl(11810211);

    // ---- EventLocation ids: every DS1 region as 3701000 + entity % 1000; rule-made boxes (collision bounds 3702000 + …,
    // white-door crossing boxes 3703000 + …) are added to ExtraRegions by Events.AsylumContext while translating
    public static int RegionId(int ds1Entity) => 3701000 + ds1Entity % 1000;
    public static readonly HashSet<int> RegionIds = [];
    public static readonly List<(int Id, Vector3 Pos, Vector3 Rot, Vector3 Size, bool Point)> ExtraRegions = [];
    public static readonly int RBoulder = RegionId(1812120);

    // ---- regulation rows
    public const int WdBoss = 18011990, WdCourtyard = 18011700, WdPit = 18011890;  // MapObjectWhiteDoorParam
    public const int KgHallDoor = 18011111;                       // KeyGuideParam: "Open" (both doors) at the helper

    /// <summary>DS1 objects ported as prefab objects (placed by <see cref="Placements"/>). The o10_1001 state machine
    /// plays 10001 on 70 and 10002 on 80: DS1's open animation becomes 10001, its close animation 10002.</summary>
    public static ObjPorter.Options[] Objects =>
    [
        new("o8541", "o18_8541", "o10_1001", [("a00_0001", "a00_01_0001"), ("a00_0003", "a00_01_0002")], ObjPorter.Kind.Prefab),
        new("o8542", "o18_8542", "o10_1001", [("a00_0001", "a00_01_0001"), ("a00_0003", "a00_01_0002")], ObjPorter.Kind.Prefab),
        new("o8530", "o18_8530", "o10_9240", [("a00_0000", "a00_00_0001")], ObjPorter.Kind.Prefab),
        // the hall's floor centre: DS1's breakable floor (intact model 200 + collision 300; it collapses into the Stray
        // Demon's pit on the return trip, DS1 11810220 — not ported yet), static until then
        new("o8510", "o18_8510", "o16_1230", [], ObjPorter.Kind.Static),
        .. (JarControl ? RollTestObjects : []),
    ];

    /// <summary>Test build switch (session 8, track potroll): LR_JAR_CONTROL=1 adds the roll-break A/B lanes.</summary>
    public static bool JarControl => Environment.GetEnvironmentVariable("LR_JAR_CONTROL") == "1";

    /// <summary>The A/B's test variants of DS1's church urn o8410 (see <see cref="ObjPorter.TestVariant"/>), each its own
    /// model (MapObject*Param rows copied from the jar o00_2100 like o18_8410's: objType 1906). o18_849x: DS1 has no
    /// o849x objects and DS2 no o18_849x.</summary>
    static ObjPorter.Options[] RollTestObjects =>
    [
        new("o8410", "o18_8491", "o00_2100", [], ObjPorter.Kind.Breakable) { Variant = ObjPorter.TestVariant.LegacyHavok },
        new("o8410", "o18_8492", "o00_2100", [], ObjPorter.Kind.Breakable) { Variant = ObjPorter.TestVariant.Ds2IntactBody },
        new("o8410", "o18_8493", "o00_2100", [], ObjPorter.Kind.Breakable) { Variant = ObjPorter.TestVariant.NoFragmentBase },
    ];

    /// <summary>
    /// Roll-break A/B layout (session 8, track potroll): six parallel lanes in the courtyard below the hall door's
    /// steps, each running +Z from the walk row z = <see cref="RollRowZ"/> past an approach point at z
    /// <see cref="RollApproachZ"/> to its target at z <see cref="RollTargetZ"/> (1.5 m ahead: the roll meets it
    /// mid-roll). Checked with lr.cmd lane-check on the LR_JAR_CONTROL pack (DS1 walkable collision, walls in the body
    /// band, object footprints, radius 0.45): each lane (x, 2.0..7.0) is clear by ≥ 0.67 m with its own target excepted
    /// (the other lanes' targets in place) and blocked only by its own target otherwise; floor 195.86..196.19; the walk
    /// row (-3, 2.2)..(9.5, 2.2) clear by 0.87 m; the steps from test warp 3700150 (3.19, -1.0) down to (3.19, 2.2)
    /// clear by 1.84 m. Lane x -3 has a low obstacle at (-2.75, 7.8): walk into its urn for at most ~0.7 s. The first
    /// layout (hall east passage, x = 11.5) ran through our urn o18_8410_0036 (reviewer, session 8).
    /// Lane x −3: DS1 urn o8403 (DS1 isBreakByPlayerCollide 1 → objType 1150: breaks when walked into); −1: DS2's own
    /// jar o00_2100 (control); 1: our church urn o18_8410 as converted; 5.5 / 7.5 / 9.5: the test variants.
    /// </summary>
    public static (float X, string Model, string Note)[] RollLanes =>
    [
        (-3.0f, "o18_8403", "DS1 urn o8403, objType 1150: walk into it (no roll), it must break"),
        (-1.0f, "o00_2100", "vanilla DS2 jar (control)"),
        (1.0f, "o18_8410", "DS1 church urn o8410 as converted"),
        (5.5f, "o18_8491", "variant LegacyHavok (pre-session-8 collision conventions)"),
        (7.5f, "o18_8492", "variant Ds2IntactBody (DS2 jar's intact body)"),
        (9.5f, "o18_8493", "variant NoFragmentBase (fragment base plate not instantiated)"),
    ];

    public const float RollRowZ = 2.2f, RollApproachZ = 3.5f, RollTargetZ = 5.0f;

    /// <summary>Floor under each lane's target (DS1 walkable collision at z 5.0, lane-check --profile).</summary>
    static float RollLaneFloor(float x) => x switch { -3.0f => 195.93f, -1.0f => 195.99f, 1.0f => 195.99f, 5.5f => 196.01f, 7.5f => 196.04f, _ => 195.93f };

    /// <summary>DS1 cell doors whose ObjAct DS1's map-start event disables (1811100..02: other prisoners' cells):
    /// placed as plain objects that never open.</summary>
    public static HashSet<int> NeverOpen => [1811100, 1811101, 1811102];

    public static List<MapBuilder.Placement> Placements(MSB1 msb1)
    {
        MSB1.Part.Object Part(int entity) => msb1.Parts.Objects.First(p => p.EntityID == entity);
        var list = new List<MapBuilder.Placement>();
        void Add(string model, int entity, int inst, MapBuilder.PlacementKind kind, int ctrl = 0, string note = "", Dictionary<string, object>? fields = null)
        {
            var p = Part(entity);
            list.Add(new MapBuilder.Placement(model, p.Position, p.Rotation, inst, kind, ctrl, $"(DS1 {p.Name}, entity {entity}) {note}") { Fields = fields ?? [] });
        }
        Add("o18_8541", 1811111, HallDoor, MapBuilder.PlacementKind.Generic, note: "hall door (prefab)");
        Add("o18_8542", 1811115, Gate, MapBuilder.PlacementKind.Generic, note: "escape gate (prefab)");
        // the boulder: FoFG's rolling rock instance row deals damage while it rolls (damageId0 210100030)
        Add("o18_8530", 1811215, Boulder, MapBuilder.PlacementKind.Generic, note: "boulder (prefab)", fields: new() { ["damageId0"] = 210100030 });
        Add("o18_8510", 1811200, Inst(1811200), MapBuilder.PlacementKind.Generic, note: "hall floor (intact)");
        foreach (int e in NeverOpen) Add("o18_8540", e, Inst(e), MapBuilder.PlacementKind.Generic, note: "cell door that never opens");
        // the hall door's "Open" key guide: in front of the door on the courtyard side (DS1's door faces 180°: its
        // courtyard side is +Z), facing the courtyard
        var door = Part(1811111);
        list.Add(new MapBuilder.Placement("o18_9300", door.Position + new Vector3(0, 0, 0.9f), door.Rotation, HallDoorGuide, MapBuilder.PlacementKind.Generic, 0, "hall door key guide"));
        list.Add(new MapBuilder.Placement("o18_9300", door.Position + new Vector3(0, 0, 0.9f), door.Rotation, HallDoorGuide2, MapBuilder.PlacementKind.Generic, 0, "hall door key guide (action buttons)"));
        // TEST CONTROL (LR_OBJ_CONTROL=1): vanilla DS2 doors in the courtyard, to tell a model problem from a lighting one
        if (Environment.GetEnvironmentVariable("LR_OBJ_CONTROL") == "1")
        {
            list.Add(new MapBuilder.Placement("o00_0308", door.Position + new Vector3(-3.5f, -0.4f, 5f), Vector3.Zero, 18019001, MapBuilder.PlacementKind.Generic, 0, "TEST vanilla door"));
            list.Add(new MapBuilder.Placement("o00_0471", door.Position + new Vector3(3.5f, -0.4f, 5f), Vector3.Zero, 18019002, MapBuilder.PlacementKind.Generic, 0, "TEST vanilla double door"));
        }
        // TEST CONTROL (LR_JAR_CONTROL=1, session 8, track potroll): the roll-break A/B, see RollLanes
        if (JarControl)
            foreach (var (x, model, note) in RollLanes)
                list.Add(new MapBuilder.Placement(model, new Vector3(x, RollLaneFloor(x), RollTargetZ), Vector3.Zero, 0, MapBuilder.PlacementKind.Generic, 0, $"TEST roll lane x {x}: {note}"));
        // fog walls: DS2 white doors (medium, 5 m) where DS1's light walls stand
        Add("o00_0501", 1811990, BossFog, MapBuilder.PlacementKind.WhiteDoor, WdBoss, "boss fog");
        Add("o00_0501", 1811700, CourtyardFog, MapBuilder.PlacementKind.WhiteDoor, WdCourtyard, "courtyard fog");
        Add("o00_0501", 1811890, PitFog, MapBuilder.PlacementKind.WhiteDoor, WdPit, "Stray Demon pit fog");
        // session 8 fix pass: key-guide helpers for DS1's action-button areas (the area rule, see AreaButtons)
        foreach (var b in AreaButtons())
        {
            var r = msb1.Regions.GetEntries().First(x => x.EntityID == b.Area);
            list.Add(new MapBuilder.Placement(b.Model, r.Position, r.Rotation, b.Helper, MapBuilder.PlacementKind.Generic, 0,
                $"(DS1 region {r.Name}, entity {b.Area}) key guide for DS1 action button {b.Message}"));
        }
        return list;
    }

    /// <summary>A DS1 action button on an area: its prompt (DS1 help message), the k-th prompt of that area, the helper
    /// instance (<see cref="Events.EntityRules.AreaHelper"/>), the helper model (o18_93NN, one per prompt text) and its
    /// KeyGuideParam row (AABB0000 + message % 10000, like KgHallDoor).</summary>
    public sealed record AreaButton(int Area, int Message, int K, int Helper, string Model, int KeyGuide);
    static List<AreaButton>? areaButtons;

    /// <summary>
    /// The area rule (session 8 fix pass): every DS1 action button on an area (3:5 / 3:18 with TargetEntityType 1 and no
    /// light-wall line segment; the Asylum: the crow's nest 1812001, "Curl up like a ball" 10010506 and "Stand up"
    /// 10010507) gets an invisible key-guide helper standing at the area (Majula's obelisk helper o04_9300, as the hall
    /// door's, with its own KeyGuideParam: a sphere around the helper like DS2's torch guide 1110, both sides, 180°, radius
    /// = the area's half diagonal + 1 m; text = DS2's keyguide entry with the same English action, else DS1's text after
    /// DS2's button glyph, "⑲:Curl up like a ball"). The
    /// translator shows its prompt only while the player is inside DS1's area (EmevdTranslator, action buttons).
    /// Fog events (a light wall) use the white-door rule instead; parameterised areas (X-arguments) are fog events here.
    /// </summary>
    public static List<AreaButton> AreaButtons()
    {
        if (areaButtons != null) return areaButtons;
        var defs = Commands.EmevdDump.Defs();
        var emevd = EMEVD.Read(Path.Combine(Program.DefaultDsrRoot, "event", "m18_01_00_00.emevd.dcx"));
        var found = new List<(int Area, int Message)>();
        foreach (var x in emevd.Events.SelectMany(e => e.Instructions).Where(i => i.Bank == 3 && i.ID is 5 or 18))
        {
            var v = Lordran.Tools.Build.Events.EmevdTranslator.Decode(defs, x);
            if (v.Length < 7 || (int)v[1] != 1 || (int)v[2] <= 0) continue; // areas with a fixed entity
            if (x.ID == 18 && v.Length > 9 && (int)v[9] > 0) continue;        // a light wall: the white-door rule
            found.Add(((int)v[2], (int)v[6]));
        }
        var messages = found.Select(f => f.Message).Distinct().ToList();
        areaButtons = found.Distinct().GroupBy(f => f.Area).SelectMany(g => g.Select((f, k) => new AreaButton(f.Area, f.Message, k,
            Lordran.Tools.Build.Events.EntityRules.AreaHelper(f.Area, k), $"o18_93{1 + messages.IndexOf(f.Message):D2}", 18010000 + f.Message % 10000))).ToList();
        return areaButtons;
    }

    /// <summary>Regulation rows: white doors, the key guide, the helper object.</summary>
    public static void Params(Pack pack, Ds1Source ds1)
    {
        var wd = pack.AddRow("MapObjectWhiteDoorParam", pack.Param("MapObjectWhiteDoorParam")[101000]!, WdBoss, "[Lordran] Asylum boss fog");
        wd["frontKeyGuideParamId"].Value = 401u;   // white door M: "Enter the mist"
        wd["backKeyGuideParamId"].Value = 0u;
        wd["passFlagId"].Value = FBossDead;         // gone once the Asylum Demon is dead
        var wd2 = pack.AddRow("MapObjectWhiteDoorParam", pack.Param("MapObjectWhiteDoorParam")[100]!, WdCourtyard, "[Lordran] Asylum courtyard fog");
        wd2["frontKeyGuideParamId"].Value = 401u;
        wd2["backKeyGuideParamId"].Value = 411u;
        wd2["passFlagId"].Value = 0;

        // the hall door's key guide: Majula's obelisk guide (a box in front of dummy 190) with "Open"
        var wd3 = pack.AddRow("MapObjectWhiteDoorParam", pack.Param("MapObjectWhiteDoorParam")[101011]!, WdPit, "[Lordran] Asylum Stray Demon pit fog");
        wd3["passFlagId"].Value = Fl(11810900);     // gone once the Stray Demon is dead

        var kg = pack.AddRow("KeyGuideParam", pack.Param("KeyGuideParam")[10049040]!, KgHallDoor, "[Lordran] Asylum hall door: Open");
        kg["textId"].Value = 200;
        kg["width_radius"].Value = 2.5f;
        ObjPorter.CloneDs2(pack, "o04_9300", "o18_9300", 10049040, KgHallDoor);

        // session 8 fix pass: the action-button areas' helpers (AreaButtons): one model + KeyGuideParam per prompt text
        var msb1 = MSB1.Read(Path.Combine(ds1.Root, "map", "MapStudio", "m18_01_00_00.msb"));
        foreach (var g in AreaButtons().GroupBy(b => b.Message))
        {
            var b0 = g.First();
            float radius = g.Max(b => msb1.Regions.GetEntries().First(r => r.EntityID == b.Area).Shape is MSB.Shape.Box box
                ? MathF.Sqrt(box.Width * box.Width + box.Depth * box.Depth) / 2 + 1f : 2f);
            string text = ds1.Text("Event_text_", b0.Message);
            if (string.IsNullOrEmpty(text)) text = ds1.AnyText(b0.Message) ?? $"[DS1 {b0.Message}]";
            // DS2 key guides read "<button glyph>:<action>" (100 "⑲:Examine", 200 "⑲:Open"); DS1's help message is the action
            var kgFmg = pack.Text("keyguide");
            string glyph = kgFmg.Entries.First(e => e.ID == 100).Text.Split(':')[0] + ":";
            var same = kgFmg.Entries.Where(e => e.Text?.Trim() == glyph + text.Trim()).OrderBy(e => e.ID).FirstOrDefault();
            int textId = same?.ID ?? 18000000 + b0.Message % 1000000;
            if (same == null) pack.SetText("keyguide", textId, glyph + text.Trim());
            var row = pack.AddRow("KeyGuideParam", pack.Param("KeyGuideParam")[1110]!, b0.KeyGuide, $"[Lordran] Asylum action button {b0.Message}: {text}");
            row["textId"].Value = textId;
            row["width_radius"].Value = radius;
            ObjPorter.CloneDs2(pack, "o04_9300", b0.Model, 10049040, (uint)b0.KeyGuide);
            pack.Note($"action-button area rule: DS1 prompt {b0.Message} \"{text}\" → helper {b0.Model} (KeyGuideParam {b0.KeyGuide}, keyguide text {textId}, sphere r {radius:0.##} m) at {string.Join(", ", g.Select(b => $"{b.Area} → instance {b.Helper}"))}");
        }
    }

    /// <summary>
    /// EventLocation rows from DS1's regions (session 8: every shape, with DS1's rotation, so warp targets face as in
    /// DS1): boxes as DS1 gives them (position = bottom centre, the convention the vanilla boss boxes suggest: m10_23's
    /// 800000 sits 1 m below the arena floor), points as points, spheres/cylinders as boxes around them (a sphere: from
    /// r below its centre, 2r + 2 m high, so the floor is inside whichever box convention DS2 uses); plus the rule-made
    /// boxes in <see cref="ExtraRegions"/>.
    /// </summary>
    public static IEnumerable<(int Id, Vector3 Pos, Vector3 Rot, Vector3 Size, bool Point)> Regions(MSB1 msb1)
    {
        foreach (var r in msb1.Regions.GetEntries().Where(r => r.EntityID > 0))
        {
            (Vector3 Pos, Vector3 Size, bool Point)? s = r.Shape switch
            {
                MSB.Shape.Box b => (r.Position, new Vector3(b.Width, b.Height, b.Depth), false),
                MSB.Shape.Point => (r.Position, Vector3.Zero, true),
                MSB.Shape.Sphere sp => (r.Position - new Vector3(0, sp.Radius, 0), new Vector3(2 * sp.Radius, 2 * sp.Radius + 2, 2 * sp.Radius), false),
                MSB.Shape.Cylinder c => (r.Position, new Vector3(2 * c.Radius, c.Height, 2 * c.Radius), false),
                _ => null,
            };
            if (s is not { } v) continue;
            RegionIds.Add(RegionId(r.EntityID));
            yield return (RegionId(r.EntityID), v.Pos, r.Rotation, v.Size, v.Point);
        }
        foreach (var x in ExtraRegions.ToList()) yield return x;
    }

    // ================= events =================
    static readonly byte[] True = [0x41, 0xA1];
    static byte[] Int(int v) => v is >= -64 and < 64 ? [(byte)(0x40 + v), 0xA1] : [0x82, .. BitConverter.GetBytes(v), 0xA1];
    static byte[] Push(int v) => v is >= -64 and < 64 ? [(byte)(0x40 + v)] : [0x82, .. BitConverter.GetBytes(v)];
    /// <summary>f140001(n): group condition n met.</summary>
    static byte[] Group(int n) => [0x82, .. BitConverter.GetBytes(140001), .. Push(n), 0x85, 0xA6, 0xA1];
    /// <summary>f6(flag) != 0 / == 0.</summary>
    static byte[] Flag(int flag, bool on = true) => [0x46, .. Push(flag), 0x85, 0xA6, .. Push(0), on ? (byte)0x96 : (byte)0x95, 0xA1];
    static ESD.CommandCall C(int id, params int[] args) => new(1, id, args.Select(Int).ToArray());
    static ESD.State S(IEnumerable<ESD.CommandCall> entry, params (byte[] If, long Then)[] conds)
    {
        var s = new ESD.State();
        s.EntryCommands.AddRange(entry);
        foreach (var (c, t) in conds) s.Conditions.Add(new ESD.Condition(t, c));
        return s;
    }

    /// <summary>
    /// The ObjAct rule (translation-rules §3 "ObjAct (player acts on an object)", verified on the hall door in session 7)
    /// as data, not hand-written: every DS1 MSB ObjAct without an ObjActParam requirement (spQualifiedType 0) on a placed
    /// prefab object with an ObjAct helper → one group: wait for the helper to be examined (140205) → key guide off,
    /// the object's state for the ObjActParam's objAnimId (8541: anim 1 = open → 70), DS1's ObjAct flag (the ObjAct entity,
    /// 11810111) set; once per map load (DS1's ObjAct re-arms on load). DS1's map-start event switches the helper off
    /// when the ObjAct is disabled (event 0: Set ObjAct State → 131638), so no extra condition is needed.
    /// </summary>
    public static List<(int Id, Dictionary<long, ESD.State> States)> ObjActGroups(MSB1 msb1, Ds1Source ds1, Events.EmevdTranslator.IContext ctx, int firstId)
    {
        var list = new List<(int, Dictionary<long, ESD.State>)>();
        foreach (var a in msb1.Events.ObjActs)
        {
            var part = msb1.Parts.Objects.FirstOrDefault(p => p.Name == a.ObjActPartName);
            if (part == null || ctx.ObjActHelper(part.EntityID) is not int helper || ctx.Object(part.EntityID) is not int obj) continue;
            var row = ds1.Params.Params["ObjActParam"][a.ObjActParamID >= 0 ? a.ObjActParamID : int.Parse(part.ModelName[1..])];
            if (row == null || Convert.ToInt32(row["spQualifiedType"].Value) != 0) continue;
            if (ctx.ObjectAnimState(part.EntityID, Convert.ToInt32(row["objAnimId"].Value)) is not int state || ctx.Flag(a.ObjActEntityID) is not int flag) continue;
            list.Add((firstId + list.Count, new()
            {
                [0] = S([], (True, 1)),
                [1] = S([C(140205, 0, helper)], (Group(0), 2)),
                [2] = S([C(131638, helper, 1), C(131636, obj, state), C(130101, flag, 1)], (True, 3)),
                [3] = S([]),
            }));
        }
        return list;
    }

    /// <summary>Adds the Asylum's groups to its event ESD and EventParam (rows from Things Betwixt: 5010 = ownerless
    /// bootType 1; owner rows get bootType 2 / ownerType 1 / ownerId like FoFG's key doors).</summary>
    /// <param name="generators">DS1 character entity → placed generator (AsylumEnemies.Build), null = none placed.</param>
    /// <returns>The DS1 events that translated (AsylumEvents leaves out its own stand-ins for them, e.g. the crow).</returns>
    /// <param name="sounds">DS1 sound entity → DS2 sound id of the Sound regions the map builder placed (atmos track,
    /// Events.EntityRules.SoundId), null = none: 2010:3 BGM toggles are no-ops.</param>
    public static HashSet<long> Events(Pack pack, Ds1Source ds1, ESD esd, PARAM events, PARAM.Row ownerless,
        IReadOnlyDictionary<int, int>? generators = null, bool firelink = true, bool hitGroups = false, IReadOnlyDictionary<int, int>? sounds = null)
    {
        void AddGroup(int id, Dictionary<long, ESD.State> states, int owner = 0)
        {
            esd.StateGroups[id] = states;
            var row = new PARAM.Row(ownerless) { ID = id };
            row["stateMapId"].Value = Convert.ChangeType(id, row["stateMapId"].Value.GetType());
            if (owner != 0)
            {
                row["bootType"].Value = Convert.ChangeType(2, row["bootType"].Value.GetType());
                row["ownerType"].Value = Convert.ChangeType(1, row["ownerType"].Value.GetType());
                row["ownerId"].Value = Convert.ChangeType(owner, row["ownerId"].Value.GetType());
            }
            events.Rows.Add(row);
        }

        // ---- DS1's own events, translated by rule (Events.EmevdTranslator; the report lists what doesn't translate yet):
        // event 0 (map load), the hall door / gate (11810311 hall entry, 11810312 gate shut, 11810313 "Locked by some
        // contraption", 11810111 door opened), the key doors (11810100 slots: DS2 door locks owned by the doors), the
        // courtyard fog (11810090: white-door crossing), the crow (11810000: map warp), boss-room flags…
        var msb1 = MSB1.Read(Path.Combine(ds1.Root, "map", "MapStudio", "m18_01_00_00.msb"));
        _ = Regions(msb1).ToList(); // region ids known before translating (MapLinks writes the rows afterwards)
        var ctx = new Events.AsylumContext(pack, ds1, generators ?? new Dictionary<int, int>(), firelink, hitGroups, sounds);
        var tr = new Events.EmevdTranslator(EMEVD.Read(Path.Combine(ds1.Root, "event", "m18_01_00_00.emevd.dcx")), ctx, Commands.EmevdDump.Defs());
        int nextGroup = 38000;
        tr.TranslateMap((id, slot) => nextGroup++);
        foreach (var r in tr.Results.Where(r => r.States != null))
            AddGroup(r.GroupId, r.States!, r.Owner);
        pack.Note("m18_01_00_00 DS1 events translated:" + Environment.NewLine + tr.Report());

        // ---- DS1 ObjActs without a key (the hall door), by the ObjAct rule
        var objActs = ObjActGroups(msb1, ds1, ctx, 37330);
        foreach (var (id, states) in objActs) AddGroup(id, states);

        // ---- the boulder (DS1 11810211): rolls when the player reaches the stair landing below it, once.
        // Hand-written (session 7; kept in session 8): DS1 swaps the rolled boulder for an end-state copy (o8530_0001, anim
        // 0 = resting at the bottom) + rubble (o8531) standing at the same spot; DS2's prefab has its own end state (o10_9240:
        // 10 → 70 plays the roll → 20), so DS1's hide/show/reproduce sequence has no instruction-level rule yet (the
        // translator reports "object 1811216/1811217": the swap-copy objects). Its damaging-object part (2005:9) is the
        // instance row's damageId0.
        AddGroup(37340, new()
        {
            [0] = S([], (True, 1)),
            [1] = S([], (Flag(FBoulder), 4), (True, 2)),
            [2] = S([C(140132, 0, RBoulder, RBoulder, 1)], (Group(0), 3)),
            [3] = S([C(130101, FBoulder, 1), C(131636, Boulder, 70)], (True, 5)),
            // already rolled (earlier visit; session 9 npcflags: FBoulder now persists): DS1's own branch by rule, 2005:3
            // (De)activate Object(1811215, 0) → 130702(instance, 0); its 2005:7 on the end-state copy 1811216 has no object
            // (absent: swap-copy). Not 131636(…, 70): state 70 IS the roll (damageId0), it would roll + hurt at every load;
            // no vanilla script requests 20 of this prefab family directly (obj-states: 51 three-state prefabs, only 70).
            [4] = S([C(130702, Boulder, 0)], (True, 5)),
            [5] = S([]),
        });
        pack.Note($"m18_01_00_00 script: {tr.Results.Count(r => r.States != null)} translated DS1 event instances (38000+), ObjAct rule groups {string.Join(", ", objActs.Select(o => o.Id))}, boulder 37340 (hand-written)");
        return tr.Results.Where(r => r.States != null).Select(r => r.EventId).ToHashSet();
    }
}
