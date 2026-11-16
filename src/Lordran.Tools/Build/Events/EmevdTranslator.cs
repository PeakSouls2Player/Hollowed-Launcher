using SoulsFormats;

namespace Lordran.Tools.Build.Events;

/// <summary>
/// DS1 EMEVD → DS2 event ESD, by rule (docs/translation-rules.md §4). Each DS1 event, once per Initialize Event slot
/// with its arguments substituted, becomes one ESD state group: DS1's sequential instructions become a chain of states
/// (state 0 → 1 first: DS2 never runs state 0's entry commands); DS1 condition registrations (IF … into AND/OR groups)
/// are collected and compiled where DS1 waits (IF … into MAIN) or tests (SKIP/END IF condition group state) into one DS2
/// expression over direct functions (f6 flag, f3 state time) and group conditions (entry command 140xxx(slot, …) read
/// by f140001(slot)); SKIP/END become branches, Restart goes back to state 1, End sets the event's own flag (DS1: an
/// event id is also its flag) and stops. Arguments are decoded with DS1's instruction definitions (DarkScript3 EMEDF:
/// DSR stores even byte-sized arguments in 4-byte slots, so offsets come from the types, never hard-coded).
///
/// An event that uses any instruction without a rule is not translated at all; <see cref="Report"/> lists it with the
/// missing rules, so a half-working script never ships. Map-specific knowledge (entities, regions, texts, object
/// animation → prefab state, generators, boss rows, item lots, hit groups) comes from <see cref="IContext"/>.
///
/// Session 8 rules (evidence in the vanilla DS2 scripts, `lr.cmd esd-usage` / `edd-machines`; EDD preset parameter names
/// in brackets):
///  - characters by generator (<see cref="EntityRules.Generator"/>): 2004:5 enable → 131731(gen, 0|1) 「指定の敵の一時停止」
///    (m10_15 hides enemies behind a door with it); 2004:4 force death → 131721(gen, 1) 「敵の強制削除」(ジェネレータID,
///    死亡扱いにするか); 2004:41 short warp → 131704(gen, point) 「初期開始位置上書き（生成済みの場合はワープ）」, the player →
///    132121(point); 4:0 dead → 140111(slot, gen) 「キャラ死亡判定」 (alive: == 0); 4:2 HP ratio → 140121(slot, gen,
///    percent, cmp) 「HP割合比較」 (m10_16 「ボスのHPが7割以下になったか？」 = (gen, 70, 5): DS2's comparison codes are DS1's,
///    5 = &lt;=; DS1's ratio 0..1 → percent);
///  - absent characters (no generator placed yet: the 1:1 pipeline hasn't ported them): commands on them are no-ops and
///    conditions on them never pass; an event that warps, tests or fights a BOSS (DS1 GameAreaParam row) needs the boss
///    and is not translated while it is absent (no softlocking lock-ins, no kill flags without a kill);
///  - bosses: 2003:11 HP bar on/off → 132201/132204(BossBattleParam) 「ボス戦開始」/「ボス戦キャンセル」 (m10_14's
///    prelude fight shows and hides the bar with exactly these); 2003:12 Handle Boss Defeat → 132202 「ボス戦終了」; the
///    row comes from DS1's GameAreaParam / NpcParam (<see cref="IContext.BossBattle"/>); 2004:1 AI state on a boss → no-op
///    (DS2 stops boss generators outside a boss battle: GeneratorParam.bossBattleStopDisable);
///  - items: 2003:36 / 2003:4 award → 131402(lot, 1) 「アイテム追加」(アイテム抽選ID) with our ItemLotParam2_Other row;
///  - objects: 5:0 destroyed → 140202(slot, inst, 1) 「OBJ破壊状態判定」; 2005:1 destruction → 131613(inst, inst, 0)
///    「OBJを破壊する（インスタンスID指定）」; 2005:2 restoration → 131652(inst) 「OBJのステートを初期化」; 2005:4 treasure
///    state → 131411(inst, 0|1) 「OBJのアイテム有効化」; 2005:9 damaging object → the object's own instance row
///    (damageId0, FoFG's rolling rock) when the context says so;
///  - collision: 2011:1 → 132153(hit group, 0|1) 「マップヒットの当たり有効化」 when the map builder gave the collision its
///    own hit group;
///  - ObjAct key doors: 5:2 on an ObjAct with a key/SpEffect requirement → the event is owned by the DS2 door and waits on
///    131602(region, item, 1005, fail text, state flag, 0) (FoFG 【Lib】アイテム指定扉開錠 / 領域指定扉開錠); DS1's own "Used
///    %s" dialog after it is dropped (DS2's door shows mapevent 1005 itself);
///  - fog walls: an action button whose line segment is a Light Wall with a DS2 white door = traversing that white door;
///    DS2 has no "traversed" condition, so the wait is a crossing detector (player in the box on the button's side, then
///    in the box on the far side); the player's warp onto the button area, the rotation and the walk-through anim 7410
///    are dropped (the white door plays its own traversal);
///  - 2002:4 cutscene + warp to another map → 130613(1) + 132125(0, 0, map, point, 0) (FoFG's memory warps; the cutscene
///    itself is dropped until a remo converter exists); same-map cutscene warps stay dropped (DS2 arrives at the start);
///  - 3:2 outside → 140132(slot, loc, loc, 0) (vanilla m10_04/m10_10 use the 4th argument 0 for "outside");
///    4:3 player character type Alive/Hollow → true (the host rule, like 3:6); 3:8 player in map → constant (own map);
///  - "(Compiled)" group tests (1000:7/8) read the groups of the last MAIN wait (DS1 clears groups there but keeps their
///    results); "(Uncompiled)" (1000:1/2) the current ones;
///  - Force Animation Playback with "wait for completion" on a prefab object → a wait for its end state (f131653) or 10 s.
/// Session 8 fix: arguments were decoded through float (C# switch typing), so every id above 2^24 was off by up to a few
/// units (DS1 61810105 → 61810104: event 0 and 11810313 tested the F2 West door's flag instead of the inner door's).
///
/// Session 8 fix pass (review findings):
///  - settle time: a state that registers group conditions (140xxx) reads their slots only after
///    <see cref="Settle"/> s of state time (f3), and its fallback (SKIP/END tests) waits as long. Vanilla never reads a
///    slot negated or in a test with a fallback (all 28 event ESDs: f140001 is only a positive wait; complementary
///    outcomes are two positive registrations, e.g. Things Betwixt g2147483645 s5 140201 state 10 / state 20), so
///    whether a just-registered slot already holds its value in the first frame is unknown; the crossing detector's
///    "left both boxes" abort waits <see cref="AbortSettle"/> s;
///  - bosses (vanilla boss routine 【条件】ボス戦_終了判定 'ボスを倒したか？' = 140522(slot, BossBattleParam, 0, 1), 49 uses;
///    Belfry Gargoyles 【条件】順次起動するガーゴイル像 '合算HPが○○以下？' = 140523(slot, BossBattleParam, 0, percent, cmp)):
///    4:0 dead on a boss → 140522, 4:2 on a boss → 140523; 2003:11 on → 132201 only while no battle runs (f132201
///    「ボス戦中判定」 == 0), off → 132204 「ボス戦キャンセル」 only while one runs: DS2's own prelude fight (m10_14
///    【実行】前哨戦_ボスHPゲージ表示 → 132201, 【条件】…_終了判定 [撤退フラグ] → 【実行】…_終了 → 132204) is exactly DS1's
///    "bar while the player is in the arena, hidden when he escapes" (11815394/95), and after Handle Boss Defeat (132202)
///    the battle is over, so the bar-off of a dead boss is a no-op;
///  - session 10 (asy-sound): 2010:2 Play SE → 131203(key) on the point Sound region placed for it, 2006:3 one-shot SFX
///    → 131503(key) on its keyed SFX region (rules SND4/SND5, <see cref="MapSounds"/>); a switched sound that is ON at
///    map start is started by event 0 (SND1);
///  - 2010:3 Set Map Sound State → 131201 / 131202 「ポイント指定でサウンド再生/停止」(sound id) with the DS2 sound id of the
///    MSB2 Sound region the map builder placed for that DS1 sound event (<see cref="EntityRules.SoundId"/>; Skeleton
///    Lords: 131201(101) at the fight's start, 131202(101) after 132202); no region placed → no-op;
///  - DS1 animations of the player (2003:18 / 2004:9 on 10000: fog walk 7410, the nest's curl-up 7815-7817) → dropped:
///    the player is DS2's character with DS2's animations (the white door plays its own traversal);
///  - action buttons on an area (3:5 type 1 without a light wall) → the area's key-guide helper
///    (<see cref="IContext.ActionHelper"/>), its prompt on only while the player is inside DS1's area (two-stage wait;
///    leaving the area switches it off again);
///  - a cross-map warp (2002:4 to another map) is the event's last act in its run: the flag sets, waits, saves and
///    dropped commands DS1 runs after it (DS1 finishes them during the cutscene; DS2 unloads the map at 132125) move
///    in front of it (<see cref="HoistCrossMapWarps"/>), so 11810000's "left the Asylum" flag is set before the warp;
///  - routes translate together (<see cref="TranslateMap"/>): an event with a cross-map warp whose flag another
///    event's cross-map warp to the same map depends on (the cliff 11810000 and the nest 11810150) is kept back unless
///    that event translates too, so a one-way route never closes without its revisit route.
/// Track nests fix pass: departure flags (<see cref="DepartureFlags"/>): a same-map wait on a flag DS1 sets only after
///  the player has left, whose continuation only changes per-load display state, is tested once and then parks
///  (<see cref="ParksAtDeparture"/>), so the hoisted flag set can't show the cliff nest before or during the crow warp.
/// Track nestfix (session 9), rule G1, the group-condition gate (decompile, V from code; EventSim models it): DS2 runs an
///  event's machine in a frame only if the current state registered no group condition or one of them holds
///  (FUN_140196b80 → FUN_140183cb0), while f140001 evaluates a slot on demand (FUN_140183c30), so it is current in the
///  state's entry iteration. Hence (a) SKIP/END IF condition group tests resolve in their entry iteration, without the
///  settle (vanilla's test idiom `if f140001(n) → A; if 1 → B`, m20_11 g2147483557 s1): with it, a failing test waited for
///  a slot that never held and the event froze (Firelink 11020020 after "Stand up": no prompt, no warp, run s9-3);
///  (b) a negated region read in a wait (the area button's "left the area", the crossing detector's "left both boxes") is
///  a positive registration of the complement (140132 … 0), so leaving opens the gate (vanilla never reads a slot negated);
///  (c) a wait's flag terms that could pass while no slot holds become 140301 registrations (see the post-pass).
/// Track nestfix fix pass, rule G2, one visit per run (decompile, V from code): at every state change DS2 records how a
///  registering state was left (FUN_14046e780 → FUN_140183d40: path = state index, the event's run number, the slot mask;
///  the first record per path and run is kept) and f140001 returns the recorded bit on a later visit in the same run
///  (FUN_1401836a0); FUN_140183620 even steps it once without a holding slot. A state re-entered in one run replays its
///  first exit (vanilla: 0 of 3103 registering states can be re-entered without 130002). So DS1's Restart (END type 1,
///  2003:8 → R9) is DS2's re-execute 130002 (the run number goes up, FUN_140196850), and the area button's "left the
///  area" / the crossing detector's "left both boxes" re-execute too when DS1's instructions before that wait can rerun
///  unchanged (<see cref="ReplaySafe"/>); otherwise they are dropped (the prompt is spatial: KeyGuideParam radius).
/// </summary>
public sealed class EmevdTranslator
{
    public interface IContext
    {
        /// <summary>The DS1 map this script belongs to (e.g. m18_01_00_00).</summary>
        string Ds1Map { get; }
        /// <summary>Session 9 (track firelink), rule T1: the map's script resets DS1's temporary flags (1AAB5000..1AAB5999)
        /// at every load (see <see cref="TranslateMap"/>). Opt-in per map until each map's in-game tests cover it.</summary>
        bool ResetsTemporaryFlags => false;
        /// <summary>DS1 event flag (incl. event ids) → DS2 flag, or null if no rule.</summary>
        int? Flag(int ds1Flag);
        /// <summary>DS1 object entity → DS2 object instance, or null.</summary>
        int? Object(int ds1Entity);
        /// <summary>A DS1 object the map doesn't place (not ported yet; not a swap-in copy of a placed object): commands
        /// on it are no-ops, conditions on it never pass.</summary>
        bool ObjectAbsent(int ds1Entity);
        /// <summary>The placed object carries DS1's damaging-object behaviour on its own instance row (2005:9 → no-op).</summary>
        bool ObjectDamages(int ds1Entity);
        /// <summary>DS1 region (area) entity → DS2 EventLocation box, or null.</summary>
        int? Region(int ds1Entity);
        /// <summary>DS1 region entity → DS2 EventLocation for warps (position + facing), or null.</summary>
        int? Point(int ds1Entity);
        /// <summary>DS1 collision (hit) entity → DS2 EventLocation box over its bounds, or null.</summary>
        int? HitRegion(int ds1Entity);
        /// <summary>DS1 collision entity → its own DS2 hit group (2011:1 toggles), or null if the builder left it out.</summary>
        int? HitGroup(int ds1Entity);
        /// <summary>DS1 object entity + DS1 animation id → DS2 prefab state that plays it, or null.</summary>
        int? ObjectAnimState(int ds1Entity, int anim);
        /// <summary>The prefab state the object rests in once that animation has played (DS1's "wait for completion").</summary>
        int? ObjectAnimEndState(int ds1Entity, int anim);
        /// <summary>The key-guide helper standing for a DS1 action button (object or area entity, with DS1's help message:
        /// an area gets one helper per prompt text), or null.</summary>
        int? ActionHelper(int ds1Entity, int helpMessage);
        /// <summary>DS1 map sound entity (MSB1 Sound event) → the DS2 sound id of the MSB2 Sound region the map builder
        /// placed for it (the id 131201/131202 take), or null when the map has no such region (2010:3 → no-op).</summary>
        int? Sound(int ds1SoundEntity);
        /// <summary>Session 10 (asy-sound, rule SND4): the key of the point Sound region the map builder placed for a DS1
        /// 2010:2 Play SE (131203 plays it), or null (not ported: the SE is dropped and reported).</summary>
        int? SoundEffect(int ds1Entity, int type, int id) => null;
        /// <summary>Session 10 (asy-sound, rule SND5): the key (MSB2 SFX UnkT04) of the SFX region placed for a DS1 2006:3
        /// one-shot SFX (131503 plays it), or null.</summary>
        int? OneShotSfx(int ds1Entity, int sfx) => null;
        /// <summary>Session 10 (asy-sound, rule SND1): switched DS1 sounds that are ON at map start (DS2 never autoplays a
        /// keyed region) whose start this DS1 event's group carries, before its own instructions (fix pass: the load-time
        /// event that decides the sound, <see cref="MapSounds.StartIn"/>; event 0 as the fallback).</summary>
        IEnumerable<int> SoundsStartedIn(long ds1Event) => [];
        /// <summary>The key-guide helper standing for a DS1 ObjAct (Set ObjAct State switches its key guide), or null.</summary>
        int? ObjActHelper(int ds1Entity);
        /// <summary>DS1 map SFX entity → the DS2 object that stands for it (a fog's white door), or null.</summary>
        int? SfxObject(int ds1SfxEntity);
        /// <summary>DS1 event message id → DS2 mapevent text id (DS2's own entry when the English text is the same,
        /// else DS1's text added), or null.</summary>
        int? Message(int ds1MessageId);
        /// <summary>DS1 ObjAct event flag (ObjAct entity) → DS2 flag the translated door/helper sets, or null.</summary>
        int? ObjActFlag(int ds1ObjActFlag);
        /// <summary>DS1 ObjAct with a key item or SpEffect requirement on a ported DS2 door → its lock, or null.</summary>
        ObjActLock? Lock(int ds1ObjActFlag);
        /// <summary>An ObjAct on a part DS2 has no interaction for (doors that never open): its flag never comes.</summary>
        bool ObjActAbsent(int ds1ObjActFlag);
        /// <summary>DS1 SpEffect that only gates an ObjAct (now the door's region): granting it is dropped.</summary>
        bool SpEffectGatesObjAct(int spEffect);
        /// <summary>DS1 character entity → placed DS2 generator, or null (absent).</summary>
        int? Generator(int ds1Entity);
        /// <summary>The character is a DS1 boss (has a DS1 GameAreaParam row).</summary>
        bool IsBoss(int ds1Entity);
        /// <summary>DS1 boss entity (+ HP bar name id, 0 if unknown) → BossBattleParam row (built on first use), or null.</summary>
        int? BossBattle(int ds1Entity, int nameId);
        /// <summary>DS1 ItemLotParam id → our ItemLotParam2_Other row (built on first use), or null if none of its
        /// items exist in DS2 yet.</summary>
        int? ItemLot(int ds1Lot);
        /// <summary>A light wall + the action button's area → the crossing boxes (button side, far side), or null when
        /// the entity isn't a fog with a DS2 white door.</summary>
        (int From, int To)? FogCrossing(int ds1FogObject, int ds1Area);
        /// <summary>A DS1 blood message (MSB entity) the map doesn't have yet: showing/hiding it is a no-op.</summary>
        bool MessageAbsent(int ds1MessageEntity);
        /// <summary>DS1 point in another map (area, block) → (DS2 map id decimal AABBCCDD, EventLocation), or null.</summary>
        (int Map, int Point)? MapPoint(int area, int block, int point);
        /// <summary>Session 8 (cutscene track): DS1 cutscene id → the DS2 demo the build converted it to (DemoParam row,
        /// model/scn/scnNNNNNN.scnbnd), or null when it isn't converted (the warp then plays no demo: 0).</summary>
        int? Demo(int ds1Scene) => null;
    }

    /// <summary>A DS2 door lock (131602) standing for a DS1 ObjAct requirement; the event must belong to the door.</summary>
    public sealed record ObjActLock(int Owner, int Region, int Item, int UsedText, int FailText, int Flag);

    /// <param name="Owner">object instance the EventParam row must belong to (ownerType 1), 0 = ownerless</param>
    /// <param name="Absent">targets the map doesn't have yet whose commands became no-ops (reported)</param>
    public sealed record Result(long EventId, int Slot, int GroupId, Dictionary<long, ESD.State>? States, List<string> Missing,
        int Owner, List<string> Absent);

    public const int Player = 10000;
    readonly EMEVD emevd;
    readonly IContext ctx;
    readonly Dictionary<(int, int), (string Name, int[] Types)> defs;
    /// <summary>Per cross-map warp of the event being translated: (pre-warp demo, post-warp demo) for 132125.</summary>
    readonly Dictionary<EMEVD.Instruction, (int Before, int After)> warpDemos = new(ReferenceEqualityComparer.Instance);
    /// <summary>Session 9 (track firelink): (event, slot) pairs another event of this map restarts (2003:8 Restart).</summary>
    readonly HashSet<(long Event, int Slot)> restartTargets = [];
    /// <summary>Session 9 (track firelink): a restart request's flag was the event's own DS2 flag + this. Superseded (track
    /// npcflags): DS2 has no storage there; the request flag is <see cref="FlagRules.Restart"/> (rule F3). Unused.</summary>
    public const int RestartFlagOffset = 800_000;
    /// <summary>Session 9 (fix pass): entry commands per state at most (vanilla's maximum: event_m50_37 group 2147483436
    /// state 1 issues 64; the 28 vanilla event ESDs never more).</summary>
    public const int MaxEntryCommands = 64;
    /// <summary>Session 9 (rule T1): the DS2 ids of the DS1 temporary flags this map's events use (empty unless
    /// <see cref="IContext.ResetsTemporaryFlags"/>) and its restart request flags; event 0's group clears each at load
    /// (session 9, npcflags: one 130101 per flag).</summary>
    public SortedSet<int> TemporaryFlags { get; } = [];
    /// <summary>Session 9 (rule T1): event 0's group got the load reset (false: no temporary flags, or event 0 untranslated).</summary>
    public bool TemporaryFlagsReset { get; private set; }
    public List<Result> Results { get; } = [];

    /// <param name="defs">instruction (bank, id) → name and argument types (EMEDF: 0 u8, 1 u16, 2 u32, 3 s8, 4 s16, 5 s32, 6 f32)</param>
    public EmevdTranslator(EMEVD emevd, IContext ctx, Dictionary<(int, int), (string Name, int[] Types)> defs)
    {
        this.emevd = emevd; this.ctx = ctx; this.defs = defs;
    }

    public string Report() => string.Join("\n", Results.Select(r => r.States != null
        ? $"  OK   event {r.EventId} slot {r.Slot} → group {r.GroupId} ({r.States.Count} states{(r.Owner != 0 ? $", owner {r.Owner}" : "")}{(r.Absent.Count > 0 ? "; absent: " + string.Join(", ", r.Absent.Distinct()) : "")})"
        : $"  SKIP event {r.EventId} slot {r.Slot}: {string.Join("; ", r.Missing.Distinct())}"));

    /// <summary>
    /// Translates event 0 and 50 and every event they initialise (one result per event and slot). Then the route rule:
    /// a translated event with a cross-map warp whose own flag (event id + slot) gates another event's cross-map warp to
    /// the same map (DS1 11810000 "carried off the cliff" → 11810150 "curl up in the nest" waits for it) is kept back
    /// when that event doesn't translate: its flag would close the route for good with no way back (the map then keeps
    /// its own stand-in, e.g. the crow group 37200).
    /// </summary>
    public void TranslateMap(Func<long, int, int> groupId)
    {
        var byId = emevd.Events.ToDictionary(e => e.ID);
        var calls = new List<(long Id, int Slot, byte[] Args)>();
        foreach (var root in new long[] { 0, 50 })
        {
            if (!byId.TryGetValue(root, out var ev)) continue;
            calls.Add((root, 0, []));
            foreach (var ins in ev.Instructions.Where(i => i.Bank == 2000 && i.ID == 0))
                calls.Add((BitConverter.ToUInt32(ins.ArgData, 4), BitConverter.ToInt32(ins.ArgData, 0), ins.ArgData[8..]));
        }
        ScanCalls(calls.DistinctBy(c => (c.Id, c.Slot)).Where(c => byId.ContainsKey(c.Id)).ToList(), byId); // session 9 (track firelink): R9, T1
        calls = calls.DistinctBy(c => (c.Id, c.Slot)).Where(c => byId.ContainsKey(c.Id)).ToList();
        departureFlags = DepartureFlags(calls.Select(c => (byId[c.Id], c.Slot, c.Args)).ToList()); // track nests
        foreach (var (id, slot, args) in calls)
            Results.Add(Translate(byId[id], slot, args, groupId(id, slot)));

        // routes translate together
        List<EMEVD.Instruction> Ins((long Id, int Slot, byte[] Args) c) => byId[c.Id].Instructions.Select((x, i) => Substitute(byId[c.Id], i, x, c.Args)).ToList();
        HashSet<(int, int)> Warps((long Id, int Slot, byte[] Args) c) => Ins(c).Where(IsCrossMapWarp).Select(x => V(x)).Select(v => ((int)v[3], (int)v[4])).ToHashSet();
        bool Tests((long Id, int Slot, byte[] Args) c, int flag) => Ins(c).Any(x => (x.Bank, x.ID) is (3, 0) or (1003, 1) or (1003, 2) && V(x) is var v && (int)v[2] == 0 && (int)v[3] == flag);
        for (int k = 0; k < Results.Count; k++)
        {
            var r = Results[k];
            if (r.States == null) continue;
            var a = calls[k];
            var to = Warps(a);
            if (to.Count == 0) continue;
            int flag = (int)a.Id + a.Slot;
            var needs = calls.Select((c, j) => (c, j)).Where(t => t.j != k && Tests(t.c, flag) && Warps(t.c).Overlaps(to)).ToList();
            var missing = needs.Where(t => Results[t.j].States == null).Select(t => t.c.Id).ToList();
            if (missing.Count > 0)
                Results[k] = r with { States = null, Missing = [$"route: its flag closes the warp for good, but the revisit route (event {string.Join(", ", missing)}) doesn't translate"] };
        }
    }

    /// <summary>
    /// The cutscene rule for cross-map warps (session 8, cutscene track): DS1 plays a map change as cutscenes around
    /// 2002:4 "Play Cutscene and Warp Player": the cutscene of the map being left and the cutscene of the arrival map,
    /// one of them the warp's own and the other a 2002:3 "Play Cutscene to Player" right before or after it (11810000:
    /// 2002:3 180125 (m18_01) + 2002:4 100225 (m10_02) → Firelink; 11810150: 2002:4 180126 (m18_01) + 2002:3 100226
    /// (m10_02)). A scene id names its map (AABBNN → mAA_BB). DS2's map warp takes exactly that pair:
    /// 132125(pre-warp demo, post-warp demo, map, point, 0) (vanilla 【Lib】ポリ劇後マップ間ワープ, FoFG's bird: 101010 +
    /// 101620 → the Lost Bastille). Scenes of the current map → the pre-warp demo, of the target map → the post-warp one,
    /// each through <see cref="IContext.Demo"/> (0 when not converted). The paired 2002:3s are dropped (they already are:
    /// 2002:3 is a provisional drop).
    /// </summary>
    void PairWarpDemos(List<EMEVD.Instruction> ins)
    {
        warpDemos.Clear();
        static int SceneArea(int scene) => scene / 10000;
        static int SceneBlock(int scene) => scene / 100 % 100;
        int curArea = int.Parse(ctx.Ds1Map[1..3]), curBlock = int.Parse(ctx.Ds1Map[4..6]);
        for (int w = 0; w < ins.Count; w++)
        {
            if (!IsCrossMapWarp(ins[w])) continue;
            var v = V(ins[w]);
            int toArea = (int)v[3], toBlock = (int)v[4];
            var scenes = new List<int> { (int)v[0] };
            foreach (int k in new[] { w - 1, w + 1 })
                if (k >= 0 && k < ins.Count && ins[k].Bank == 2002 && ins[k].ID == 3) scenes.Add((int)V(ins[k])[0]);
            int before = 0, after = 0;
            foreach (int sc in scenes)
            {
                if (SceneArea(sc) == curArea && SceneBlock(sc) == curBlock && before == 0) before = ctx.Demo(sc) ?? 0;
                else if (SceneArea(sc) == toArea && SceneBlock(sc) == toBlock && after == 0) after = ctx.Demo(sc) ?? 0;
            }
            warpDemos[ins[w]] = (before, after);
        }
    }

    /// <summary>Session 9 (rule B1): the DS1 bonfire objects of this map (the entities its 2009:3 Register Bonfire names).</summary>
    HashSet<int> Bonfires => bonfires ??= emevd.Events.SelectMany(e => e.Instructions).Where(i => i.Bank == 2009 && i.ID == 3)
        .Select(V).Where(v => v.Length > 1).Select(v => (int)v[1]).ToHashSet();
    HashSet<int>? bonfires;

    /// <summary>
    /// Session 9 (track firelink), rule T1: DS1 resets a map's temporary flags 1AAB5000..1AAB5999 (the 5nnn sub-range of its
    /// flag block; ids of the events that rerun every load) whenever the map loads. Evidence in DS1's own scripts: Firelink's
    /// 11020800 instances set 11025300 at load and 11020899 reads it one frame later to decide the relief chest's reroll
    /// (meaningful only if it starts OFF at every load); the nest's 11025060 ("curled up") is set ON on a press and its
    /// event restarts at load without clearing it; the Asylum's 11815394 waits for 11815396 OFF before showing the bar
    /// again (boss track). DS2 (no per-load block; FlagRules F2 puts them in the host map's map-slot block, which DS2 keeps
    /// in the save): the map's translated event 0 clears each one its events use with 130101(flag, 0) in its
    /// first state (session 9 npcflags fix: the first version used 130131(first, last, 0), which sets EventFlagListParam
    /// rows, not a flag range, so it did nothing),
    /// and every other group that reads or writes one of them starts after <see cref="Settle"/> s (event 0's reset is in
    /// by then whatever order DS2 steps the groups in). This returns the DS2 id of a temporary flag of this map, or null.
    /// </summary>
    int? TemporaryFlag(int ds1Flag)
    {
        int first = 10_000_000 + int.Parse(ctx.Ds1Map[1..3]) * 100_000 + int.Parse(ctx.Ds1Map[4..6]) % 10 * 10_000 + 5000;
        return ds1Flag >= first && ds1Flag < first + 1000 ? ctx.Flag(ds1Flag) : null;
    }

    /// <summary>Session 9 (rule T1): the event flags a DS1 instruction reads or writes (flag tests, sets, batches).</summary>
    IEnumerable<int> FlagArgs(EMEVD.Instruction x)
    {
        var v = V(x);
        static IEnumerable<int> Span(double a, double b) => b >= a && b - a < 1000 ? Enumerable.Range((int)a, (int)(b - a) + 1) : [];
        return (x.Bank, x.ID) switch
        {
            (3, 0) or (1003, 1) or (1003, 2) when v.Length > 3 && (int)v[2] == 0 => [(int)v[3]],
            (3, 1) or (1003, 3) or (1003, 4) when v.Length > 4 => Span(v[3], v[4]),
            (2003, 2) when v.Length > 0 => [(int)v[0]],
            (2003, 22) or (2003, 17) when v.Length > 1 => Span(v[0], v[1]),
            _ => [],
        };
    }

    /// <summary>
    /// Session 9 (track firelink): what the map's events need known before any is translated: the events another event
    /// restarts (2003:8 Set Event State, Restart: the target gets the restart test in its states, rule R9) and the DS1
    /// temporary flags the events use, own flags of 1AAB5nnn events included (rule T1: event 0 clears their span).
    /// </summary>
    void ScanCalls(List<(long Id, int Slot, byte[] Args)> calls, Dictionary<long, EMEVD.Event> byId)
    {
        foreach (var c in calls)
        {
            if (ctx.ResetsTemporaryFlags && TemporaryFlag((int)c.Id + c.Slot) is int own) TemporaryFlags.Add(own);
            foreach (var x in byId[c.Id].Instructions.Select((x, i) => Substitute(byId[c.Id], i, x, c.Args)))
            {
                if (x.Bank == 2003 && x.ID == 8 && V(x) is { Length: >= 3 } v && (int)v[2] == 1)
                {
                    restartTargets.Add(((long)v[0], (int)v[1]));
                    // session 9 (track npcflags): the request flag is temporary too (FlagRules F3): cleared at load with them
                    if (ctx.ResetsTemporaryFlags && FlagRules.Restart(ctx.Ds1Map, (int)v[0] + (int)v[1]) is int rq) TemporaryFlags.Add(rq);
                }
                if (ctx.ResetsTemporaryFlags)
                    foreach (int f in FlagArgs(x))
                        if (TemporaryFlag(f) is int t) TemporaryFlags.Add(t);
            }
        }
        // session 9 (track npcflags): the whole temporary list of the map (FlagRules F2/F3), also the ones only its talk
        // scripts use (the Firelink merchant's per-visit 11025022), so event 0 clears every one at load
        if (ctx.ResetsTemporaryFlags)
            foreach (int id in FlagRules.TemporaryIds(ctx.Ds1Map)) TemporaryFlags.Add(id);
    }

    /// <summary>Session 9 (rule T1): a state reads (f6) or sets (130101) one of the flags.</summary>
    static bool TouchesFlags(ESD.State st, IReadOnlySet<int> flags)
    {
        bool At(byte[] b, int i) => i + 4 < b.Length && b[i] == 0x82 && flags.Contains(BitConverter.ToInt32(b, i + 1));
        foreach (var c in st.EntryCommands.Concat(st.Conditions.SelectMany(k => k.PassCommands)))
            if (c.CommandID is 130101 && c.Arguments.Count > 0 && At(c.Arguments[0], 0)) return true;
        foreach (var k in st.Conditions)
            for (int i = 0; i + 1 < k.Evaluator.Length; i++)
                if (k.Evaluator[i] == 0x46 && At(k.Evaluator, i + 1)) return true;
        return false;
    }

    /// <summary>2002:4 Play Cutscene and Warp Player to another map.</summary>
    bool IsCrossMapWarp(EMEVD.Instruction x) => x.Bank == 2002 && x.ID == 4 && V(x) is var v && v.Length >= 5
        && !((int)v[3] == int.Parse(ctx.Ds1Map[1..3]) && (int)v[4] == int.Parse(ctx.Ds1Map[4..6]));

    /// <summary>
    /// The cross-map warp rule: DS1 keeps running an event during "Play Cutscene and Warp Player" (the cutscene plays,
    /// then the warp; the instructions after it run meanwhile: 11810000 sets 11810000, the respawn point and saves after
    /// its warp), but DS2 leaves the map when 132125 runs. So the run of side-effect instructions right after a cross-map
    /// warp (flag sets, waits, flag SKIPs, saves, achievements, backread, cutscenes) moves in front of it, up to the
    /// next other instruction (11810150: the Restart). Not when a SKIP would land beyond the run or a SKIP before the warp
    /// lands inside it (the order would change what runs).
    /// </summary>
    List<EMEVD.Instruction> HoistCrossMapWarps(List<EMEVD.Instruction> ins)
    {
        static bool Movable(EMEVD.Instruction x) => (x.Bank, x.ID) is (1001, 0) or (1001, 1) or (1003, 1) or (1000, 3) or (2003, 2) or (2003, 22)
            or (2003, 23) or (2000, 5) or (2003, 28) or (2004, 29) or (2000, 2) or (2002, 3) or (2009, 4) or (2009, 6);
        int? SkipCount(EMEVD.Instruction x) => (x.Bank, x.ID) is (1000, 1) or (1000, 3) or (1000, 5) or (1000, 7) or (1003, 1) or (1003, 5) or (1003, 7) ? (int)V(x)[0] : null;
        var list = ins.ToList();
        for (int w = 0; w < list.Count; w++)
        {
            if (!IsCrossMapWarp(list[w])) continue;
            int r = w + 1;
            while (r < list.Count && Movable(list[r])) r++;
            if (r == w + 1) continue;
            bool ok = true;
            for (int i = 0; i < r && ok; i++)
                if (i != w && SkipCount(list[i]) is int n)
                    ok = i < w ? !(i + 1 + n > w && i + 1 + n < r) : i + 1 + n <= r;
            if (!ok) continue;
            var warp = list[w];
            list.RemoveAt(w);
            list.Insert(r - 1, warp);
            w = r - 1;
        }
        return list;
    }

    /// <summary>Track nests: the DS1 flags the map's events set only as they leave the map (see <see cref="DepartureFlags"/>).</summary>
    HashSet<int> departureFlags = [];

    /// <summary>
    /// Track nests (fix pass): the departure flags of a map. DS1 sets them only after a cross-map warp (11810000 sets
    /// 11810000 after 2002:3 180125 and 2002:4 100225), i.e. once the player has left; the hoist above sets them before
    /// DS2's 132125, so a same-map wait on one would pass while the player is still there (and its pre-warp demo plays).
    /// A flag is a departure flag when every ON/toggle set of it in the map's initialised events is an instruction the
    /// hoist moved in front of a cross-map warp, or the End of an event that warps away (no End-type exit before the warp
    /// other than "END IF its own flag ON"). Only this map's script is scanned.
    /// </summary>
    HashSet<int> DepartureFlags(List<(EMEVD.Event Ev, int Slot, byte[] Args)> runs)
    {
        var departure = new HashSet<int>();
        var other = new HashSet<int>();
        foreach (var (ev, slot, args) in runs)
        {
            var ins = ev.Instructions.Select((x, i) => Substitute(ev, i, x, args)).ToList();
            var hoisted = HoistCrossMapWarps(ins);
            var moved = new HashSet<EMEVD.Instruction>(ReferenceEqualityComparer.Instance);
            int firstWarp = ins.Count;
            for (int w = 0; w < ins.Count; w++)
            {
                if (!IsCrossMapWarp(ins[w])) continue;
                firstWarp = Math.Min(firstWarp, w);
                int to = hoisted.FindIndex(h => ReferenceEquals(h, ins[w]));
                for (int k = w + 1; k <= to; k++) moved.Add(ins[k]);
            }
            int Flag(double type, double id) => (int)type switch { 1 => (int)ev.ID, 2 => (int)ev.ID + slot, _ => (int)id };
            foreach (var x in ins.Where(x => x.Bank == 2003))
            {
                var v = V(x);
                if (x.ID == 2 && v.Length >= 2 && (int)v[1] != 0) (moved.Contains(x) && (int)v[1] == 1 ? departure : other).Add((int)v[0]);
                else if (x.ID == 22 && v.Length >= 3 && (int)v[2] != 0)
                    for (long f = (long)v[0]; f <= (long)v[1] && f - (long)v[0] < 100000; f++) other.Add((int)f);
            }
            int own = (int)ev.ID + slot;
            bool endsBefore = firstWarp == ins.Count || ins.Take(firstWarp).Any(x => (x.Bank, x.ID) switch
            {
                (1000, 2) or (1000, 4) or (1000, 6) or (1000, 8) or (1003, 6) => (int)V(x)[0] == 0,
                (1003, 2) => V(x) is var v && (int)v[0] == 0 && !(v[1] != 0 && Flag(v[2], v[3]) == own),
                _ => false,
            });
            (endsBefore ? other : departure).Add(own);
        }
        departure.ExceptWith(other);
        return departure;
    }

    /// <summary>
    /// Track nests (fix pass), the departure-flag wait rule: DS1 releases a MAIN wait "IF Event Flag ON" on a departure
    /// flag only after the player has left the map, so what it does next there is never seen. When that continuation, up
    /// to the next MAIN wait on the player (an action button, the player in an area: he is gone), only changes per-load
    /// display state (2005:3 (De)activate Object, 2004:5 character enable: DS1's events set them again at every load), the
    /// wait is tested once (flag already on → pass) and otherwise parks until the next load; the map's next load reads the
    /// flag as DS1 does. The Asylum's cliff nest (11810150: hide; IF 11810000; show; IF action button 1812001) stays
    /// hidden while 11810000's hoisted flag set runs before the crow warp (pre-warp demo 180125 and the warp fade), as in
    /// DS1. A continuation with a persistent effect (11810350 resets the boulder flag 11810211) keeps the live wait.
    /// </summary>
    bool ParksAtDeparture(List<EMEVD.Instruction> ins, int i, int ds1Flag)
    {
        if (!departureFlags.Contains(ds1Flag)) return false;
        for (int k = i + 1; k < ins.Count; k++)
        {
            var y = ins[k];
            if ((y.Bank, y.ID) is (2005, 3) or (2004, 5)) continue;
            var w = V(y);
            return w.Length >= 3 && (int)w[0] == 0 && ((y.Bank, y.ID) is (3, 5) or (3, 18) || (y.Bank, y.ID) is (3, 2) && (int)w[2] == Player);
        }
        return false; // the event's End sets its own flag (persistent)
    }

    /// <summary>
    /// Rule G2 (track nestfix fix pass): DS1's instructions before a wait (ins[0..upTo)) can rerun without changing anything,
    /// so "back to that wait" may be a re-execute (130002): only SKIP/END/flag tests (1000, 1003), conditions registered
    /// into groups, MAIN waits on flags, per-load display state (2005:3 objects, 2006:1/2 SFX, 2004:5 characters: as
    /// <see cref="ParksAtDeparture"/>) and network sync. Firelink 11020020 (nothing before its button), the Asylum's
    /// 11810150 (flag test, show the nest) and the courtyard fog 11810090 (flag test) qualify.
    /// </summary>
    bool ReplaySafe(List<EMEVD.Instruction> ins, int upTo)
    {
        for (int k = 0; k < upTo && k < ins.Count; k++)
        {
            var x = ins[k];
            if (x.Bank is 1000 or 1003 || (x.Bank, x.ID) is (2005, 3) or (2006, 1) or (2006, 2) or (2004, 5) or (2000, 2)) continue;
            if (x.Bank is 0 or 1 or 3 or 4 or 5 or 11 && V(x) is { Length: > 0 } v && ((int)v[0] != 0 || (x.Bank, x.ID) is (3, 0) or (3, 1))) continue;
            return false;
        }
        return true;
    }

    double[] V(EMEVD.Instruction x) => Decode(defs, x);

    /// <summary>The instruction's arguments, decoded by type with natural alignment (floats as their value).</summary>
    public static double[] Decode(Dictionary<(int, int), (string Name, int[] Types)> defs, EMEVD.Instruction x)
    {
        if (!defs.TryGetValue((x.Bank, x.ID), out var d)) return [];
        var a = x.ArgData;
        var v = new double[d.Types.Length];
        int off = 0;
        for (int i = 0; i < d.Types.Length; i++)
        {
            int t = d.Types[i], size = t is 0 or 3 ? 1 : t is 1 or 4 ? 2 : 4;
            off = (off + size - 1) / size * size;
            if (off + size > a.Length) break;
            // every arm as double: with a float arm the switch's common type was float, which rounded every integer above
            // 2^24 (session 8 fix: DS1 61810105 read as 61810104, so 11810313 tested the F2 West door's flag)
            v[i] = t switch
            {
                0 => (double)a[off], 1 => BitConverter.ToUInt16(a, off), 2 => BitConverter.ToUInt32(a, off), 3 => (sbyte)a[off],
                4 => BitConverter.ToInt16(a, off), 5 => BitConverter.ToInt32(a, off), 6 => (double)BitConverter.ToSingle(a, off), _ => 0d,
            };
            off += size;
        }
        return v;
    }

    // ---------------------------------------------------------------- one event
    /// <summary>A white-door traversal: the player first in the box on the button's side, then in the far box.</summary>
    sealed record FogBranch(int From, int To, Cond? Others);

    sealed class Cond
    {
        public byte[] Expr = [];                 // DS2 expression bytecode without the final A1
        public List<ESD.CommandCall> Setup = []; // group-condition commands it needs (slots assigned when registered)
        public List<ESD.CommandCall> Pass = [];  // commands run when the wait/test passes (action buttons: prompt off again)
        public bool IsAction;                    // an action button (its prompt is switched on only while waited for)
        public Cond? Pre;                        // AND group with action buttons: the other terms, waited for first
        public List<FogBranch>? Fog;             // white-door traversals (a wait on them becomes a crossing detector)
        public List<Cond>? Direct;               // OR group with fog branches: the other terms (exit straight away)
        public Cond? Leave;                      // two-stage wait: back to stage 1 when this holds (area buttons: left the area)
        public int OutsideOf;                    // rule G1 (track nestfix): this Leave is "outside region N", registered positively
    }

    /// <summary>State time (s) before a state reads the group-condition slots it registers, or takes its fallback.</summary>
    public const float Settle = 0.1f;
    /// <summary>State time (s) before the crossing detector concludes the player left both boxes.</summary>
    public const float AbortSettle = 0.5f;
    /// <summary>(f3() > s) != 0: the state has run for s seconds.</summary>
    static byte[] StateTime(float s) => [0x43, 0x84, 0xA6, 0x80, .. BitConverter.GetBytes(s), 0x94, 0x40, 0x96];

    Result Translate(EMEVD.Event ev, int slot, byte[] args, int gid)
    {
        var missing = new List<string>();
        var absent = new List<string>();
        int owner = 0;
        bool fogEvent = false, keyDoorWait = false;
        var helpers = new HashSet<int>();
        var timed = new HashSet<ESD.Condition>(); // conditions with their own state-time guard (the settle pass leaves them)
        var substituted = ev.Instructions.Select((x, i) => Substitute(ev, i, x, args)).ToList();
        // session 10 (asy-sound, rule SND1): a switched sound that starts ON is a keyed region DS2 never autoplays, so the
        // group of the load-time event deciding it starts it first (as a DS1 2010:3 (entity, 1), translated like every
        // other), then runs DS1's own logic (fix pass: was event 0 for all, racing the deciding group); event 0's slot 0,
        // or the instance of the deciding event that switches this entity
        var soundStarts = ctx.SoundsStartedIn(ev.ID).Where(e => ctx.Sound(e) != null
            && (ev.ID == 0 ? slot == 0 : substituted.Any(x => x.Bank == 2010 && x.ID == 3 && x.ArgData.Length >= 4 && BitConverter.ToInt32(x.ArgData, 0) == e))).ToList();
        substituted.InsertRange(0, soundStarts.Select(e => new EMEVD.Instruction(2010, 3, [.. BitConverter.GetBytes(e), 1, 0, 0, 0])));
        PairWarpDemos(substituted);
        var ins = HoistCrossMapWarps(substituted);
        const long End = 9000; // state 1 + i for instruction i; End = 9000 (sets the event flag), 9001 terminal
        const long Init = 8999; // helpers' prompts off before the first instruction (state 0 can't have entry commands)
        var states = new Dictionary<long, ESD.State>();
        long St(int i) => i >= ins.Count ? EndState() : 1 + i;
        var groups = new Dictionary<int, List<Cond>>();
        // DS1 clears its condition groups when a MAIN wait passes but keeps their results for the "(Compiled)" tests
        // (1000:7/8); DS2 re-evaluates the same expressions there (the terms are flags/regions that don't change between)
        var compiled = new Dictionary<int, List<Cond>>();
        int slotCounter = 0;
        long extraState = 6000;

        // a boss this event warps, tests or fights: without its generator the event is not translated (see summary)
        foreach (var x in ins)
        {
            var v = V(x);
            int? boss = (x.Bank, x.ID) switch
            {
                (4, 0) or (4, 2) => (int)v[1],
                (2004, 41) or (2003, 12) => (int)v[0],
                (2003, 11) => (int)v[1],
                _ => null,
            };
            if (boss is int b && b != Player && ctx.IsBoss(b) && ctx.Generator(b) == null) missing.Add($"boss {b} absent (no generator yet)");
        }
        // session 9 (track firelink), rule B1: DS2 owns bonfires (rulebook principle 1: its bonfire object, menu, rest,
        // healing; no kindling, no Fire Keeper absence). A DS1 event that waits for an action button on a bonfire object is
        // dropped (Firelink 11020106 "Light bonfire" → "Fire Keeper is absent"); Register Bonfire (2009:3) is a plain
        // instruction drop in every event (fix pass: 11020105 keeps its Fire Keeper part, flag 102 and the Fire Keeper
        // Soul treasure, and drops only its kindling-30 line). Bonfire objects = the entities this map's 2009:3 registers.
        foreach (var x in ins)
        {
            var v = V(x);
            if (x.Bank == 3 && x.ID is 5 or 18 && v.Length > 2 && (int)v[1] == 0 && Bonfires.Contains((int)v[2]))
                missing.Add($"dropped by rule B1 (DS2 owns bonfires): action button on bonfire {(int)v[2]}");
        }

        long EndState()
        {
            if (!states.ContainsKey(End))
            {
                // DS1: an event that ends sets its own flag (event id, + slot for slotted events)
                var f = ctx.Flag((int)ev.ID + slot);
                states[End] = f is int fv ? S([C(130101, fv, 1)], (True, End + 1)) : S([], (True, End + 1));
                states[End + 1] = S([]);
            }
            return End;
        }
        long Finish(double endType) => (int)endType == 1 ? ReExecute() : EndState(); // END type 1 = Restart
        // rule G2 (track nestfix): a restart re-executes the event (130002, vanilla Majula g12000 state 1: no conditions)
        long ReExecute()
        {
            const long Rerun = 8995;
            if (!states.ContainsKey(Rerun)) states[Rerun] = S([C(130002)]);
            return Rerun;
        }

        // a group-condition command gets its slot when registered; its value is f140001(slot)
        Cond Grp(int cmd, params int[] rest)
        {
            int sl = slotCounter++ % 8;
            return new Cond { Setup = [C(cmd, [sl, .. rest])], Expr = [0x82, .. BitConverter.GetBytes(140001), (byte)(0x40 + sl), 0x85, 0xA6] };
        }
        Cond Never(string what) { absent.Add(what); return new Cond { Expr = [0x40] }; }
        // session 9 (track firelink): a batch flag test (3:1 / 1003:3 / 1003:4, DS1 "Logical Operation Type" 0 all ON, 1 all
        // OFF, 2 not all OFF, 3 not all ON) over event flags first..last (at most 32) → the single flag tests joined with
        // && (0, 1) or || (2, 3); Firelink's event 50 (Griggs: 1112..1114 not all OFF), 11020501 / 11020560 (Thorolund)
        byte[]? BatchExpr(double op, double type, double first, double last)
        {
            if ((int)type != 0 || last < first || last - first >= 32 || (int)op is < 0 or > 3) { missing.Add($"batch flags {first}..{last} (op {op}, type {type})"); return null; }
            byte[]? e = null;
            for (int f = (int)first; f <= (int)last; f++)
            {
                if (F(f) is not int d) return null;
                var t = FlagExpr(d, (int)op is 0 or 2);
                e = e == null ? t : [.. e, .. t, (int)op is 0 or 1 ? (byte)0x98 : (byte)0x99];
            }
            return e;
        }
        int? F(int ds1) { var r = ctx.Flag(ds1); if (r == null) missing.Add($"flag {ds1}"); return r; }
        int EventFlag(double type, double id) => (int)type switch { 1 => (int)ev.ID, 2 => (int)ev.ID + slot, _ => (int)id };

        Cond? Condition(EMEVD.Instruction x, double[] v)
        {
            switch (x.Bank, x.ID)
            {
                case (3, 0): // IF Event Flag(group, state, type, id)
                {
                    var f = F(EventFlag(v[2], v[3]));
                    return f == null ? null : new Cond { Expr = FlagExpr(f.Value, v[1] != 0) };
                }
                case (3, 1): // IF Batch Event Flags(group, op, type, first, last): session 9, see BatchExpr
                {
                    var e = BatchExpr(v[1], v[2], v[3], v[4]);
                    return e == null ? null : new Cond { Expr = e };
                }
                case (3, 2): // IF In/Outside Area(group, state, target, area): 140132(slot, loc, loc, 1 inside | 0 outside)
                {
                    if ((int)v[2] != Player) { missing.Add($"3:2 target {(int)v[2]}"); return null; }
                    var r = ctx.Region((int)v[3]);
                    if (r == null) { missing.Add($"region {(int)v[3]}"); return null; }
                    return Grp(140132, r.Value, r.Value, v[1] != 0 ? 1 : 0);
                }
                case (11, 2): // IF Player Standing On Hit(group, hit)
                {
                    var r = ctx.HitRegion((int)v[1]);
                    if (r == null) { missing.Add($"hit {(int)v[1]}"); return null; }
                    return Grp(140132, r.Value, r.Value, 1);
                }
                case (3, 5) or (3, 18): // IF Action Button(group, entity type, entity, …[, line segment entity])
                {
                    if (x.ID == 18 && (int)v[9] > 0 && ctx.FogCrossing((int)v[9], (int)v[2]) is var (from, to))
                    {
                        // traversing a DS2 white door: re-evaluated later as "the player is on the far side"
                        fogEvent = true;
                        var far = Grp(140132, to, to, 1);
                        far.Fog = [new FogBranch(from, to, null)];
                        return far;
                    }
                    var h = ctx.ActionHelper((int)v[2], (int)v[6]);
                    if (h == null) { missing.Add($"action button {(int)v[2]}"); return null; }
                    // the helper's prompt shows only while DS1 waits for this button
                    var c = Grp(140205, h.Value);
                    c.Setup.Insert(0, C(131638, h.Value, 0));
                    c.Pass.Add(C(131638, h.Value, 1));
                    c.IsAction = true;
                    helpers.Add(h.Value);
                    if ((int)v[1] == 1)
                    {
                        // an area (DS1: the prompt shows while the player is inside it): stage 1 waits for the player in
                        // DS1's area, stage 2 shows the helper's prompt and waits for it (still inside); leaving → stage 1
                        var r = ctx.Region((int)v[2]);
                        if (r == null) { missing.Add($"region {(int)v[2]} (action button area)"); return null; }
                        var inArea = Grp(140132, r.Value, r.Value, 1);
                        return new Cond
                        {
                            Setup = [.. inArea.Setup, .. c.Setup], Expr = [.. inArea.Expr, .. c.Expr, 0x98], Pass = c.Pass, IsAction = true,
                            Pre = inArea, Leave = new Cond { Expr = [.. inArea.Expr, 0x40, 0x95], Pass = [C(131638, h.Value, 1)], OutsideOf = r.Value },
                        };
                    }
                    return c;
                }
                case (5, 2): // IF ObjAct Event Flag(group, flag)
                {
                    int a = (int)v[1];
                    if (ctx.Lock(a) is { } lk)
                    {
                        // the DS2 door's lock: unlocked (DS2 sets the ObjAct's state flag) = DS1's ObjAct used
                        if (owner != 0 && owner != lk.Owner) { missing.Add($"objact {a}: two doors in one event"); return null; }
                        owner = lk.Owner;
                        keyDoorWait = true;
                        return new Cond { Setup = [C(131602, lk.Region, lk.Item, lk.UsedText, lk.FailText, lk.Flag, 0)], Expr = FlagExpr(lk.Flag, true) };
                    }
                    if (ctx.ObjActAbsent(a)) { keyDoorWait = true; return Never($"objact {a}"); } // never comes: its dialog is unreachable
                    var f = ctx.ObjActFlag(a);
                    if (f == null) { missing.Add($"objact {a}"); return null; }
                    return new Cond { Expr = FlagExpr(f.Value, true) };
                }
                case (4, 0): // IF Character Dead/Alive(group, entity, state 1 dead | 0 alive)
                {
                    int e = (int)v[1];
                    if (ctx.Generator(e) is not int g) return Never($"chr {e}");
                    // a boss's death: DS2's boss-defeated condition (【条件】ボス戦_終了判定 'ボスを倒したか？')
                    if (v[2] != 0 && ctx.IsBoss(e) && ctx.BossBattle(e, 0) is int bb) return Grp(140522, bb, 0, 1);
                    var c = Grp(140111, g);
                    if (v[2] == 0) c.Expr = [.. c.Expr, 0x40, 0x95];
                    return c;
                }
                case (4, 7): // IF Character Backread Status(group, entity, state): no DS2 rule for a present character yet
                {
                    int e = (int)v[1];
                    if (ctx.Generator(e) == null) return Never($"chr {e}");
                    missing.Add($"4:7 backread status of chr {e}");
                    return null;
                }
                case (4, 2): // IF HP Ratio(group, entity, comparison, ratio): DS2 compares percent with DS1's comparison codes
                {
                    int e = (int)v[1];
                    if (ctx.Generator(e) is not int g) return Never($"chr {e}");
                    // a boss: the boss battle's HP (Belfry Gargoyles 140523(slot, battle, 0, percent, 5); 0 = the battle's
                    // combined gauge)
                    if (ctx.IsBoss(e) && ctx.BossBattle(e, 0) is int bb) return Grp(140523, bb, 0, (int)Math.Round(v[3] * 100), (int)v[2]);
                    return Grp(140121, g, (int)Math.Round(v[3] * 100), (int)v[2]);
                }
                case (5, 0): // IF Object Destroyed(group, state 1 destroyed | 0 intact, entity)
                {
                    int e = (int)v[2];
                    if (ctx.Object(e) is int o) return Grp(140202, o, v[1] != 0 ? 1 : 0);
                    if (ctx.ObjectAbsent(e)) return Never($"object {e}");
                    missing.Add($"object {e}");
                    return null;
                }
                case (1, 0): // IF Elapsed Seconds(group, s)
                    return new Cond { Expr = [0x43, 0x84, 0xA6, 0x80, .. BitConverter.GetBytes((float)v[1]), 0x94, 0x40, 0x96] };
                case (3, 6): // IF Multiplayer State(group, state): single player = Host
                    return new Cond { Expr = [(byte)(0x40 + ((int)v[1] == 0 ? 1 : 0))] };
                case (4, 3): // IF Character Type(group, entity, type) on the player: the world's own player is Alive (0) or
                             // Hollow (8), never a phantom (1 white, 2 black, …) — the host rule as for 3:6
                    if ((int)v[1] != Player) { missing.Add($"4:3 character type of {(int)v[1]}"); return null; }
                    return new Cond { Expr = [(byte)(0x40 + ((int)v[2] is 0 or 8 ? 1 : 0))] };
                case (3, 8): // IF Player In/Out Map(group, inside, area, block): the event runs in its own map
                {
                    bool here = (int)v[2] == int.Parse(ctx.Ds1Map[1..3]) && (int)v[3] == int.Parse(ctx.Ds1Map[4..6]);
                    return new Cond { Expr = [(byte)(0x40 + (here == (v[1] != 0) ? 1 : 0))] };
                }
                case (0, 0): // IF Condition Group(result, state, target)
                    return GroupExpr((int)v[2], v[1] != 0);
                default:
                    missing.Add($"{x.Bank}:{x.ID} {Name(x)}");
                    return null;
            }
        }

        Cond? GroupExpr(int g, bool pass, bool fromCompiled = false)
        {
            if (!(fromCompiled ? compiled : groups).TryGetValue(g, out var list) || list.Count == 0) { missing.Add($"empty condition group {g}"); return null; }
            var e = new Cond();
            byte op = g > 0 ? (byte)0x98 : (byte)0x99; // AND groups positive, OR groups negative
            for (int k = 0; k < list.Count; k++)
            {
                e.Setup.AddRange(list[k].Setup);
                e.Pass.AddRange(list[k].Pass);
                e.Expr = k == 0 ? list[k].Expr : [.. e.Expr, .. list[k].Expr, op];
            }
            if (!pass) e.Expr = [.. e.Expr, 0x40, 0x95]; // == 0
            // white-door traversals: AND = one traversal + other terms; OR = several traversals (+ direct terms)
            var fogs = list.Where(c => c.Fog != null).ToList();
            if (fogs.Count > 0 && pass)
            {
                if (g > 0)
                {
                    if (fogs.Count > 1 || fogs[0].Fog!.Count > 1) { missing.Add("two white-door traversals in one AND group"); return e; }
                    var others = list.Where(c => c.Fog == null).ToList();
                    var b = fogs[0].Fog![0];
                    e.Fog = [b with { Others = others.Count == 0 ? b.Others : Join(others.Append(b.Others).Where(c => c != null).Cast<Cond>().ToList()) }];
                }
                else
                {
                    e.Fog = fogs.SelectMany(c => c.Fog!).ToList();
                    e.Direct = list.Where(c => c.Fog == null).ToList();
                }
                return e;
            }
            // AND group mixing action buttons with other terms: wait for the others first (prompt shows only then)
            var nonAction = list.Where(c => !c.IsAction).ToList();
            if (g > 0 && pass && nonAction.Count > 0 && nonAction.Count < list.Count)
                e.Pre = Join(nonAction);
            return e;
        }
        static Cond Join(List<Cond> terms)
        {
            var c = new Cond();
            for (int k = 0; k < terms.Count; k++)
            {
                c.Setup.AddRange(terms[k].Setup);
                c.Expr = k == 0 ? terms[k].Expr : [.. c.Expr, .. terms[k].Expr, 0x98];
            }
            return c;
        }
        static (List<ESD.CommandCall> Setup, byte[] Expr) Compile(Cond c) => (c.Setup, c.Expr.Length == 0 ? True : [.. c.Expr, 0xA1]);
        // a wait/test state: the condition's pass commands run when it fires
        static ESD.State W(Cond c, long then, params (byte[] If, long Then)[] more)
        {
            var (setup, expr) = Compile(c);
            var st = S(setup, more);
            var cond = new ESD.Condition(then, expr);
            cond.PassCommands.AddRange(c.Pass);
            st.Conditions.Insert(0, cond);
            return st;
        }
        // "in box" as a fresh group condition (own slot) for the crossing detector's states
        Cond InBox(int loc) => Grp(140132, loc, loc, 1);
        // a MAIN wait: plain, two-stage (action buttons after the other terms) or a white-door crossing detector
        void Wait(long at, Cond c, long next)
        {
            if (c.Fog is { } fog)
            {
                // wait state: the player near the door on a branch's button side → that branch's state
                var waitSt = S([]);
                var branchStates = new List<long>();
                foreach (var b in fog)
                {
                    long bs = extraState++;
                    branchStates.Add(bs);
                    var near = InBox(b.From);
                    var nearCond = b.Others is { } o ? Join([near, o]) : near;
                    waitSt.EntryCommands.AddRange(nearCond.Setup);
                    waitSt.Conditions.Add(new ESD.Condition(bs, [.. nearCond.Expr, 0xA1]));
                    // branch state: through to the far side → passed; left both boxes → back to waiting
                    var farIn = InBox(b.To);
                    var nearAgain = InBox(b.From);
                    var passCond = b.Others is { } o2 ? Join([farIn, o2]) : farIn;
                    var st = S([.. passCond.Setup, .. nearAgain.Setup]);
                    st.Conditions.Add(new ESD.Condition(next, [.. passCond.Expr, 0xA1]));
                    // the abort reads the slots negated: only after AbortSettle s in this state (review, session 8: if a
                    // just-registered slot read 0 in its first frame, an unguarded abort would bounce wait ↔ branch every
                    // frame and never see the far box); a white door's traversal takes longer than that anyway
                    // rule G1 (track nestfix): "left both boxes" as two positive registrations (outside each box,
                    // 140132 … 0): a negated read is never stepped, since DS2 runs this state only while a slot holds
                    // rule G2 (fix pass): back to waiting = a re-execute (or no abort: the branch stays armed)
                    if (ReplaySafe(ins, (int)at - 1))
                    {
                    var farOut = Grp(140132, b.To, b.To, 0);
                    var nearOut = Grp(140132, b.From, b.From, 0);
                    st.EntryCommands.AddRange([.. farOut.Setup, .. nearOut.Setup]);
                    var abort = new ESD.Condition(ReExecute(), [.. farOut.Expr, .. nearOut.Expr, 0x98, .. StateTime(AbortSettle), 0x98, 0xA1]);
                    timed.Add(abort);
                    st.Conditions.Add(abort);
                    }
                    else absent.Add("rule G2: no crossing abort (the instructions before the wait can't rerun)");
                    states[bs] = st;
                }
                foreach (var d in c.Direct ?? [])
                {
                    waitSt.EntryCommands.AddRange(d.Setup);
                    var dc = new ESD.Condition(next, [.. d.Expr, 0xA1]);
                    dc.PassCommands.AddRange(d.Pass);
                    waitSt.Conditions.Add(dc);
                }
                states[at] = waitSt;
                return;
            }
            if (c.Pre is { } pre)
            {
                // two stages: the other conditions, then the prompt and all conditions together
                long stage2 = extraState++;
                states[at] = W(pre, stage2);
                var st2 = W(c, next);
                if (c.Leave != null && !ReplaySafe(ins, (int)at - 1)) absent.Add("rule G2: the button stays armed off its area (the instructions before it can't rerun)");
                if (c.Leave is { } lv && ReplaySafe(ins, (int)at - 1)) // rule G2 (fix pass): leaving re-executes, or stays
                {
                    // rule G1 (track nestfix): DS2 steps a state that registered group conditions only in frames where
                    // one of them holds, so "left the area" can't be a negated slot read: it is its own positive
                    // registration, outside the region (140132 … 0), which opens the gate when the player leaves
                    if (lv.OutsideOf != 0)
                    {
                        var outside = Grp(140132, lv.OutsideOf, lv.OutsideOf, 0);
                        st2.EntryCommands.AddRange(outside.Setup);
                        lv = new Cond { Expr = outside.Expr, Pass = lv.Pass };
                    }
                    var back = new ESD.Condition(ReExecute(), [.. lv.Expr, 0xA1]);
                    back.PassCommands.AddRange(lv.Pass);
                    st2.Conditions.Add(back);
                }
                states[stage2] = st2;
                return;
            }
            states[at] = W(c, next);
        }

        for (int i = 0; i < ins.Count; i++)
        {
            var x = ins[i];
            var v = V(x);
            long next = St(i + 1);
            ESD.State Cmd(params ESD.CommandCall[] cmds) => S(cmds, (True, next));
            long Skip(double n) => St(i + 1 + (int)n);
            switch (x.Bank)
            {
                case 0 or 1 or 3 or 4 or 5 or 11:
                {
                    int group = v.Length > 0 ? (int)v[0] : 0;
                    var cond = Condition(x, v);
                    if (cond == null) { states[St(i)] = Cmd(); break; }
                    if (group != 0)
                    {
                        if (!groups.TryGetValue(group, out var l)) groups[group] = l = [];
                        l.Add(cond);
                        states[St(i)] = Cmd();
                    }
                    else
                    {
                        if (x.Bank == 3 && x.ID == 0 && v[1] != 0 && ParksAtDeparture(ins, i, EventFlag(v[2], v[3])))
                        {
                            // track nests: a departure flag's wait is tested once, then parks until the next load
                            long park = extraState++;
                            var (setup, expr) = Compile(cond);
                            states[St(i)] = S(setup, (expr, next), (True, park));
                            states[park] = S([]);
                            absent.Add($"flag {EventFlag(v[2], v[3])} is set only on leaving the map (wait parks)");
                        }
                        else // (the base line below kept as is for the 3-way merge)
                        Wait(St(i), cond, next);
                        compiled = groups;
                        groups = new Dictionary<int, List<Cond>>();
                    }
                    break;
                }
                case 1000:
                    switch (x.ID)
                    {
                        case 3: states[St(i)] = S([], (True, Skip(v[0]))); break;                    // SKIP n
                        case 4: states[St(i)] = S([], (True, Finish(v[0]))); break;                  // END / RESTART
                        case 1 or 7: // SKIP IF condition group state(n, state, group): 1 uncompiled (current), 7 compiled (last MAIN wait's)
                        {
                            var c = GroupExpr((int)v[2], v[1] != 0, x.ID == 7);
                            if (c == null) { states[St(i)] = Cmd(); break; }
                            states[St(i)] = W(c, Skip(v[0]), (True, next));
                            timed.UnionWith(states[St(i)].Conditions); // rule G1: a test resolves in its entry iteration
                            break;
                        }
                        case 2 or 8: // END IF condition group state(end type, state, group): 2 uncompiled, 8 compiled
                        {
                            var c = GroupExpr((int)v[2], v[1] != 0, x.ID == 8);
                            if (c == null) { states[St(i)] = Cmd(); break; }
                            states[St(i)] = W(c, Finish(v[0]), (True, next));
                            timed.UnionWith(states[St(i)].Conditions); // rule G1: a test resolves in its entry iteration
                            break;
                        }
                        case 5 or 6: // SKIP / END IF comparison(n | end type, comparison, left, right): constants after substitution
                        {
                            double l = v[2], r = v[3];
                            bool t = (int)v[1] switch { 0 => l == r, 1 => l != r, 2 => l > r, 3 => l < r, 4 => l >= r, 5 => l <= r, _ => false };
                            states[St(i)] = S([], (True, t ? (x.ID == 5 ? Skip(v[0]) : Finish(v[0])) : next));
                            break;
                        }
                        default: missing.Add($"1000:{x.ID} {Name(x)}"); states[St(i)] = Cmd(); break;
                    }
                    break;
                case 1001: // WAIT seconds / frames
                {
                    float s = x.ID == 0 ? (float)v[0] : x.ID == 1 ? (float)(v[0] / 30) : -1;
                    if (s < 0) { missing.Add($"1001:{x.ID} {Name(x)}"); states[St(i)] = Cmd(); break; }
                    states[St(i)] = S([], ([0x43, 0x84, 0xA6, 0x80, .. BitConverter.GetBytes(s), 0x94, 0x40, 0x96, 0xA1], next));
                    break;
                }
                case 1003:
                    switch (x.ID)
                    {
                        case 1 or 2: // SKIP / END IF Event Flag(n | end type, state, type, id)
                        {
                            var f = F(EventFlag(v[2], v[3]));
                            if (f == null) { states[St(i)] = Cmd(); break; }
                            states[St(i)] = S([], ([.. FlagExpr(f.Value, v[1] != 0), 0xA1], x.ID == 1 ? Skip(v[0]) : Finish(v[0])), (True, next));
                            break;
                        }
                        case 5 or 6: // SKIP / END IF Multiplayer State(n | end type, state): single player = Host (0)
                            states[St(i)] = S([], (True, (int)v[1] == 0 ? (x.ID == 5 ? Skip(v[0]) : Finish(v[0])) : next));
                            break;
                        case 7: // SKIP IF Player In/Out Map(n, inside, area, block): the event runs in its own map (session 9:
                                // compared with the map, as 3:8; Firelink's 11020001 tests "inside m18_01")
                            states[St(i)] = S([], (True, (v[1] != 0) == ((int)v[2] == int.Parse(ctx.Ds1Map[1..3]) && (int)v[3] == int.Parse(ctx.Ds1Map[4..6])) ? Skip(v[0]) : next));
                            break;
                        case 3 or 4: // SKIP / END IF Batch Event Flags(n | end type, op, type, first, last): session 9, BatchExpr
                        {
                            var e = BatchExpr(v[1], v[2], v[3], v[4]);
                            if (e == null) { states[St(i)] = Cmd(); break; }
                            states[St(i)] = S([], ([.. e, 0xA1], x.ID == 3 ? Skip(v[0]) : Finish(v[0])), (True, next));
                            break;
                        }
                        default: missing.Add($"1003:{x.ID} {Name(x)}"); states[St(i)] = Cmd(); break;
                    }
                    break;
                default:
                {
                    // Display Boss Health Bar(state, entity, slot, name) on a present boss: on → 132201 unless a battle runs
                    // (f132201 「ボス戦中判定」), off → 132204 only while it runs (DS2's prelude-fight pattern; after
                    // 132202 the battle is over and DS1's bar-off of the dead boss is a no-op)
                    if (x.Bank == 2003 && x.ID == 11 && ctx.IsBoss((int)v[1]) && ctx.Generator((int)v[1]) != null && ctx.BossBattle((int)v[1], (int)v[3]) is int bb)
                    {
                        long act = extraState++;
                        bool on = v[0] != 0;
                        states[St(i)] = S([], ([0x82, .. BitConverter.GetBytes(132201), .. Push(bb), 0x85, 0xA6, 0x40, on ? (byte)0x95 : (byte)0x96, 0xA1], act), (True, next));
                        states[act] = S([C(on ? 132201 : 132204, bb)], (True, next));
                        break;
                    }
                    var cmds = Command(x, v, missing, absent, fogEvent, keyDoorWait);
                    // Force Animation Playback with ShouldWaitForCompletion on an object: wait for the prefab's end state
                    // (f131653), at most 10 s so a wrong state table can't hang the event
                    if (cmds is { Count: > 0 } && x.Bank == 2003 && x.ID == 18 && v[3] != 0 && ctx.Object((int)v[0]) is int obj
                        && ctx.ObjectAnimEndState((int)v[0], (int)v[1]) is int end)
                    {
                        long waitSt = extraState++;
                        states[St(i)] = S(cmds, (True, waitSt));
                        states[waitSt] = S([], ([0x82, .. BitConverter.GetBytes(131653), .. Push(obj), .. Push(end), 0x40, 0x87, 0xA6,
                            0x43, 0x84, 0xA6, 0x80, .. BitConverter.GetBytes(10f), 0x94, 0x99, 0xA1], next));
                        break;
                    }
                    // a cross-map warp waits until the warp is done (f132101() != 0), as vanilla's 【Lib】ポリ劇後マップ間ワープ
                    // and MapLinks' crow group do. Session 8: the translated nest event (11810150) moved on at once,
                    // looped back and re-armed during the load: the arrival demo 190226 never started and the screen
                    // stayed black (run s8-8)
                    if (cmds is { Count: > 0 } && cmds.Any(c => c.CommandID == 132125))
                    {
                        states[St(i)] = S(cmds, (Convert.FromHexString("820504020084A64096A1"), next));
                        break;
                    }
                    states[St(i)] = cmds == null ? Cmd() : Cmd([.. cmds]);
                    break;
                }
            }
        }
        if (ins.Count == 0) states[1] = S([], (True, EndState()));
        EndState();
        // state 0 → (helpers' prompts off) → 1
        if (helpers.Count > 0)
        {
            states[0] = S([], (True, Init));
            states[Init] = S(helpers.OrderBy(h => h).Select(h => C(131638, h, 1)), (True, 1));
        }
        else states[0] = S([], (True, 1));
        // session 9 (track firelink): an event another event restarts (2003:8 Set Event State, Restart: Firelink's
        // 11020020 "Stand up" restarts 11020021, cancelling its 20 s wait) leaves any waiting state for its start when its
        // restart-request flag is set (the flag cleared on the way, the helpers' prompts off as at load); ended events
        // (terminal states) stay ended (P: whether DS1 revives an ended event is unknown).
        // Fix pass: nothing restarts an event past its cross-map warp. Once DS1's 2002:4 has started, the cutscene plays
        // and the map's events unload; the instructions DS1 runs after it were hoisted in front of the warp, so every
        // state from the warp's DS1 position on (and what follows it) keeps no restart test: the warp state only waits
        // for f132101 (the session 8 warp-wait fix: leaving that wait re-armed the event during the load, run s8-8/s8-9)
        if (restartTargets.Contains((ev.ID, slot)) && ctx.Flag((int)ev.ID + slot) is int && FlagRules.Restart(ctx.Ds1Map, (int)ev.ID + slot) is int rf)
        {
            const long Restart = 8998;
            // session 9 (track npcflags): the request flag is FlagRules F3 (the map's temporary list; was own + 800000,
            // an id DS2 has no storage for)
            var past = new HashSet<long>();
            int w0 = substituted.FindIndex(IsCrossMapWarp);
            var todo = new Stack<long>(w0 < 0 ? [] : Enumerable.Range(w0, ins.Count - w0).Select(i => 1L + i));
            while (todo.Count > 0)
                if (todo.Pop() is long s && s > w0 && s < End && s != Init && states.TryGetValue(s, out var st0) && past.Add(s))
                    foreach (var c in st0.Conditions) if (c.TargetState is long t) todo.Push(t);
            var waiting = states.Where(s => s.Key != 0 && s.Key < End && !past.Contains(s.Key) && s.Value.Conditions.Count > 0).Select(s => s.Value).ToList();
            states[Restart] = S([C(130101, rf, 0), C(130002)]); // rule G2 (track nestfix): a restart is a re-execute
            foreach (var st in waiting) st.Conditions.Insert(0, new ESD.Condition(Restart, [.. FlagExpr(rf, true), 0xA1]));
        }
        // session 9, rule T1 (see TemporaryFlag): event 0 clears the map's temporary flags first; every other group that
        // reads or writes one waits Settle s at its start (state 0 → load state → its first state)
        if (TemporaryFlags.Count > 0 && states[0].Conditions[0].TargetState is long start)
        {
            if (ev.ID == 0 && slot == 0)
            {
                const long LoadReset = 8997;
                // session 9 (track npcflags): one 130101(flag, 0) per flag. 130131(first, last, v) is not a flag range in
                // DS2: it sets the flags of the EventFlagListParam ROWS first..last (FUN_140474af0), none here, so the old
                // reset did nothing. The entry-command cap below splits a long list.
                states[LoadReset] = S(TemporaryFlags.Select(f => C(130101, f, 0)), (True, start));
                states[0] = S([], (True, LoadReset));
                TemporaryFlagsReset = missing.Count == 0;
            }
            else if (states.Values.Any(st => TouchesFlags(st, TemporaryFlags)))
            {
                const long LoadSettle = 8996;
                states[LoadSettle] = S([], ([.. StateTime(Settle), 0xA1], start));
                states[0] = S([], (True, LoadSettle));
            }
        }
        // session 9 (fix pass): a command state carries at most MaxEntryCommands entry commands (vanilla's maximum, 64 in
        // event_m50_37); a longer list (Firelink's event 50: 2003:22 over 71 lot flags) continues in follow-up states
        foreach (var (sid, st) in states.ToList())
        {
            var cur = st;
            while (cur.EntryCommands.Count > MaxEntryCommands && cur.Conditions.Count == 1 && cur.Conditions[0].Evaluator.SequenceEqual(True)
                && cur.Conditions[0].PassCommands.Count == 0)
            {
                long more = extraState++;
                var rest = cur.EntryCommands.Skip(MaxEntryCommands).ToList();
                cur.EntryCommands.RemoveRange(MaxEntryCommands, rest.Count);
                states[more] = S(rest, (True, cur.Conditions[0].TargetState ?? End));
                cur.Conditions[0].TargetState = more;
                cur = states[more];
            }
        }
        // rule G1 (track nestfix), c: in a state that registers group conditions and waits (a test ends in `if 1` and
        // resolves in its entry iteration), a transition that could pass while no slot holds never runs (a flag term
        // outside every slot read: 11815392's "|| flag 11815393", Firelink's NPC waits "flags && alive"), so its flag
        // terms become group conditions too: 140301(slot, flag, 1 on | 0 off) on free slots (vanilla's flag condition,
        // 1622 uses; m10_04 sets 104020099 off and then waits on 140301(0, 104020099, 0)). What still can't pass (a
        // state-time fallback, a lone negated character condition) stays as it is: esd-check warns (EventSim.Lint)
        foreach (var st in states.Values)
        {
            var regs = st.EntryCommands.Where(c => c.CommandID is >= 140000 and < 150000).ToList();
            if (regs.Count == 0 || st.Conditions.Count == 0 || st.Conditions[^1].Evaluator.SequenceEqual(True)) continue;
            var free = new Queue<int>(Enumerable.Range(0, 8).Except(regs.Select(c => (int)EventSim.Evaluate(c.Arguments[0], (_, _) => 0))));
            foreach (var cond in st.Conditions)
                if (EventSim.Gated(cond.Evaluator) is { Gated: true } && GateFlags(cond.Evaluator, free, st.EntryCommands) is { } gated)
                    cond.Evaluator = gated;
        }
        // settle time: in a state that registers group conditions, the conditions that read slots and the unconditional
        // fallback (SKIP/END tests) wait Settle s of state time, so no slot is read before the engine has evaluated it
        // (vanilla gives no evidence that a slot holds its value in the frame it is registered; see the summary)
        foreach (var st in states.Values.Where(s => s.EntryCommands.Any(c => c.CommandID is >= 140000 and < 150000)))
            foreach (var cond in st.Conditions.Where(c => !timed.Contains(c)))
                if (cond.Evaluator.SequenceEqual(True)) cond.Evaluator = [.. StateTime(Settle), 0xA1];
                else if (ReadsGroup(cond.Evaluator)) cond.Evaluator = [.. cond.Evaluator[..^1], .. StateTime(Settle), 0x98, 0xA1];
        // every state registers each group-condition slot once
        foreach (var (sid, st) in states)
        {
            var slots = st.EntryCommands.Where(c => c.CommandID is >= 140000 and < 150000).Select(c => c.Arguments[0]).Select(Convert.ToHexString).ToList();
            if (slots.Count != slots.Distinct().Count()) missing.Add($"state {sid}: a condition slot registered twice");
        }
        return new Result(ev.ID, slot, gid, missing.Count == 0 ? states : null, missing, owner, absent);
    }

    List<ESD.CommandCall>? Command(EMEVD.Instruction x, double[] v, List<string> missing, List<string> absent, bool fogEvent, bool keyDoorWait)
    {
        int I(int k) => (int)v[k];
        // a command on a character: its generator, or a no-op while it is absent
        int? Chr(int e) { var g = ctx.Generator(e); if (g == null) absent.Add($"chr {e}"); return g; }
        switch (x.Bank, x.ID)
        {
            case (2003, 2): // Set Event Flag(flag, state)
            {
                var f = ctx.Flag(I(0));
                if (f == null) { missing.Add($"flag {I(0)}"); return null; }
                return [C(130101, f.Value, I(1) == 1 ? 1 : 0)];
            }
            case (2003, 22): // Batch Set Event Flags(start, end, state)
            {
                var l = new List<ESD.CommandCall>();
                for (int f = I(0); f <= I(1); f++)
                {
                    var m = ctx.Flag(f);
                    if (m == null) { missing.Add($"flag {f}"); return null; }
                    l.Add(C(130101, m.Value, I(2) == 1 ? 1 : 0));
                }
                return l;
            }
            case (2005, 3): // (De)activate Object(entity, state)
            {
                if (ctx.Object(I(0)) is int o) return [C(130702, o, I(1) != 0 ? 1 : 0)];
                if (ctx.ObjectAbsent(I(0))) { absent.Add($"object {I(0)}"); return []; }
                missing.Add($"object {I(0)}");
                return null;
            }
            case (2003, 18) or (2005, 7): // Force Animation Playback(entity, anim, …) / Reproduce Object Animation(entity, anim)
            {
                int e = I(0), anim = I(1);
                if (e == Player)
                {
                    // DS1's event animations of the player (the walk through the fog 7410: the white door plays its own;
                    // the nest's curl-up 7815/7817): DS2's player has DS2's animations, so they are dropped
                    absent.Add($"player anim {anim}");
                    return [];
                }
                if (ctx.Object(e) is int o)
                {
                    var st = ctx.ObjectAnimState(e, anim);
                    if (st == null) { missing.Add($"object {e} anim {anim}"); return null; }
                    return [C(131636, o, st.Value)];
                }
                if (ctx.ObjectAbsent(e)) { absent.Add($"object {e}"); return []; }
                if (x.Bank == 2003 && IsCharacter(e)) { if (Chr(e) == null) return []; missing.Add($"chr {e} anim {anim}"); return null; }
                missing.Add($"animated entity {e} (not an object)");
                return null;
            }
            case (2006, 1) or (2006, 2): // Delete / Spawn Map SFX(entity, …): fog walls are white doors
            {
                var o = ctx.SfxObject(I(0));
                if (o == null) { missing.Add($"sfx {I(0)}"); return null; }
                return [C(130702, o.Value, x.ID == 2 ? 1 : 0)];
            }
            case (2005, 6) or (2005, 14): // Set ObjAct State(entity, param, state) / (De)activate ObjAct (Assign Index)(entity, param, index, state)
            {
                var h = ctx.ObjActHelper(I(0));
                if (h == null) return []; // DS2 doors carry their own action
                return [C(131638, h.Value, I(x.ID == 6 ? 2 : 3) != 0 ? 0 : 1)];
            }
            case (2007, 1): // Display Generic Dialog(msg, type, options, entity, distance)
            {
                if (I(0) <= 0) return []; // no message (11810100's inner door: X8 = 0, skipped by DS1's own comparison)
                var m = ctx.Message(I(0));
                if (m == null) { missing.Add($"message {I(0)}"); return null; }
                if (m == 1005) // "Used %s": the DS2 door's lock shows it; elsewhere DS2 would print the placeholder
                {
                    if (keyDoorWait) return [];
                    missing.Add($"message {I(0)} (item placeholder outside a key door)");
                    return null;
                }
                return [C(130443, m.Value, 3, 15, 220, 2, 0, 0)];
            }
            case (2003, 26): // Set Visibility of Message(entity, state): DS1 blood messages
            {
                if (ctx.MessageAbsent(I(0))) { absent.Add($"message {I(0)}"); return []; }
                missing.Add($"blood message {I(0)}");
                return null;
            }
            // ---- characters
            case (2004, 5): // Change Character Enable State(entity, state) → pause/unpause
                return Chr(I(0)) is int g5 ? [C(131731, g5, I(1) != 0 ? 0 : 1)] : [];
            case (2004, 4): // Force Character Death(entity, souls) → delete, counted as dead
                return Chr(I(0)) is int g4 ? [C(131721, g4, 1)] : [];
            case (2004, 29): // Set Character Backread State(entity, removed): out of processing during a cutscene → paused (P)
                return Chr(I(0)) is int g29 ? [C(131731, g29, I(1) != 0 ? 1 : 0)] : [];
            case (2004, 41): // Issue Short Warp Request(entity, type, destination, dummy)
            {
                int e = I(0), dest = I(2);
                if (I(1) != 1) { missing.Add($"2004:41 warp type {I(1)}"); return null; }
                if (e == Player && fogEvent) return []; // onto the fog button's spot: the white door places the player
                if (e != Player && ctx.Generator(e) == null) { absent.Add($"chr {e}"); return []; }
                var p = ctx.Point(dest);
                if (p == null) { missing.Add($"point {dest}"); return null; }
                return e == Player ? [C(132121, p.Value)] : [C(131704, ctx.Generator(e)!.Value, p.Value)];
            }
            case (2004, 1): // Set Character AI State: DS2 stops boss generators outside a boss battle (bossBattleStopDisable)
            {
                if (Chr(I(0)) == null) return [];
                if (ctx.IsBoss(I(0))) return [];
                missing.Add($"2004:1 AI state of chr {I(0)}");
                return null;
            }
            case (2004, 14): // Rotate Character(entity, toward)
                if (I(0) == Player && fogEvent) return []; // facing through the fog: the white door turns the player
                if (I(0) != Player && Chr(I(0)) == null) return [];
                missing.Add($"2004:14 rotate {I(0)}");
                return null;
            case (2004, 8): // Set SpEffect(entity, id)
                if (I(0) == Player && ctx.SpEffectGatesObjAct(I(1))) return []; // the door's region (131602) does the gating
                if (I(0) != Player && Chr(I(0)) == null) return [];
                missing.Add($"2004:8 SpEffect {I(1)} on {I(0)}");
                return null;
            // commands that only shape a character DS2 doesn't have yet (no DS2 rule needed until it is ported)
            case (2004, 2) or (2004, 9) or (2004, 13) or (2004, 15) or (2004, 17) or (2004, 21) or (2004, 30) or (2004, 37) or (2004, 45):
                // Set Special Animation(s) on the player (the nest's waiting pose 7816): DS1 player animations are dropped
                if (I(0) == Player && x.ID == 9) { absent.Add("player special animations"); return []; }
                if (I(0) != Player && Chr(I(0)) == null) return [];
                missing.Add($"{x.Bank}:{x.ID} {Name(x)} on {I(0)}");
                return null;
            // ---- bosses
            case (2003, 11): // Display Boss Health Bar(state, entity, slot, name): a present boss is handled by the state loop
            {                // (guarded by f132201); here: no DS1 boss data, or the boss is absent (no-op)
                var b = ctx.BossBattle(I(1), I(3));
                if (b == null) { missing.Add($"boss bar for chr {I(1)} (no DS1 boss data)"); return null; }
                if (Chr(I(1)) == null) return [];
                return [C(I(0) != 0 ? 132201 : 132204, b.Value)];
            }
            case (2003, 12): // Handle Boss Defeat(entity)
            {
                var b = ctx.BossBattle(I(0), 0);
                if (b == null) { missing.Add($"boss defeat for chr {I(0)} (no DS1 boss data)"); return null; }
                if (Chr(I(0)) == null) return [];
                return [C(132202, b.Value)];
            }
            // ---- items
            case (2003, 36) or (2003, 4): // Award Items (Including Clients)(lot) / Award Item Lot(lot)
            {
                var lot = ctx.ItemLot(I(0));
                if (lot == null) { missing.Add($"item lot {I(0)} (no item in DS2 yet)"); return null; }
                return [C(131402, lot.Value, 1)];
            }
            // ---- objects
            case (2005, 1) or (2005, 2) or (2005, 4): // Request Object Destruction / Restoration, Set Object Treasure State
            {
                int e = I(0);
                if (ctx.Object(e) is int o)
                    return x.ID switch { 1 => [C(131613, o, o, 0)], 2 => [C(131652, o)], _ => [C(131411, o, I(1) != 0 ? 1 : 0)] };
                if (ctx.ObjectAbsent(e)) { absent.Add($"object {e}"); return []; }
                missing.Add($"object {e}");
                return null;
            }
            case (2005, 9): // Create Damaging Object(flag, entity, …): the object's instance row deals the damage
                if (ctx.ObjectDamages(I(1))) return [];
                missing.Add($"2005:9 damaging object {I(1)}");
                return null;
            // ---- session 9 (track firelink)
            case (2003, 8): // Set Event State(event, slot, state): Restart → the target's restart-request flag (see Translate)
            {
                if (I(2) != 1) { missing.Add($"2003:8 event state {I(2)} (only Restart has a rule)"); return null; }
                if (!restartTargets.Contains((I(0), I(1))) || ctx.Flag(I(0) + I(1)) is null) { missing.Add($"2003:8 restart of event {I(0)} slot {I(1)} (not in this map's script)"); return null; }
                if (FlagRules.Restart(ctx.Ds1Map, I(0) + I(1)) is not int request) { missing.Add($"2003:8 restart of event {I(0)} slot {I(1)}: no request flag (FlagRules F3)"); return null; }
                return [C(130101, request, 1)];
            }
            case (2004, 10) or (2004, 12): // Set Character Gravity / Immortality: only shape a character (as 2004:2 …)
                if (I(0) != Player && Chr(I(0)) == null) return [];
                missing.Add($"{x.Bank}:{x.ID} {Name(x)} on {I(0)}");
                return null;
            // ---- collision
            case (2011, 1): // Activate Hit(hit, state)
                return ctx.HitGroup(I(0)) is int hg ? [C(132153, hg, I(1) != 0 ? 1 : 0)] : []; // left out by the builder: nothing to toggle
            // ---- cutscenes
            case (2002, 4): // Play Cutscene and Warp Player(cutscene, method, point, area, block, player)
            {
                bool here = I(3) == int.Parse(ctx.Ds1Map[1..3]) && I(4) == int.Parse(ctx.Ds1Map[4..6]);
                if (here) return []; // same-map: DS2 arrives at the start point (no cutscene converter yet)
                var mp = ctx.MapPoint(I(3), I(4), I(2));
                if (mp == null) { missing.Add($"map warp to m{I(3)}_{I(4):D2} point {I(2)}"); return null; }
                var (before, after) = warpDemos.TryGetValue(x, out var d) ? d : (0, 0);
                return [C(130613, 1), C(132125, before, after, mp.Value.Map, mp.Value.Point, 0)];
            }
            // ---- sound
            case (2010, 3): // Set Map Sound State(entity, state): the map's DS1 sound region (BGM) started / stopped
            {
                if (ctx.Sound(I(0)) is int snd) return [C(I(1) != 0 ? 131201 : 131202, snd)];
                absent.Add($"sound region {I(0)}"); // the map builder placed no region for it (DS1 sound not ported)
                return [];
            }
            // dropped (no DS2 counterpart needed): network sync, prefetch, save request, achievements, MP buffs, boss-room
            // notifications, Register Bonfire / Ladder (the map builder), Initialize Event (its own group)
            case (2000, 2) or (2000, 4) or (2000, 5) or (2003, 28) or (2009, 4) or (2009, 6) or (2009, 3) or (2009, 0) or (2000, 0):
                return [];
            // session 10 (asy-sound, rule SND4): Play SE(entity, type, id) → 131203(key) 「ポイント指定でワンショットSE再生」 on the
            // point Sound region the map builder placed at the entity (stop + play: FUN_14047d7d0)
            case (2010, 2):
            {
                if (ctx.SoundEffect(I(0), I(1), I(2)) is int key) return [C(131203, key)];
                absent.Add($"SE {MapSounds.Ds1Event(I(1), I(2))} at {I(0)}");
                return [];
            }
            // session 10 (asy-sound, rule SND5): Spawn Oneshot SFX(type, entity, dummy, sfx) → 131503(key) on the keyed SFX
            // region placed at the entity
            case (2006, 3):
            {
                if (ctx.OneShotSfx(I(1), I(3)) is int key) return [C(131503, key)];
                absent.Add($"one-shot SFX {I(3)} at {I(1)}");
                return [];
            }
            // provisional drops (rulebook P): cutscenes without a warp (no DS1 cutscene port yet), respawn point (DS2
            // respawns at the bonfire)
            case (2002, 3) or (2003, 23):
                return [];
            default:
                missing.Add($"{x.Bank}:{x.ID} {Name(x)}");
                return null;
        }
    }

    // ---------------------------------------------------------------- helpers
    string Name(EMEVD.Instruction x) => defs.TryGetValue((x.Bank, x.ID), out var d) ? d.Name : "?";
    /// <summary>DS1 character entities: map characters 1AAB0nnn / 1AAB3nnn and global NPCs 6000-6999.</summary>
    static bool IsCharacter(int e) => e is >= 6000 and < 7000 || e >= 1_000_000 && e % 10000 / 1000 is 0 or 3;

    static EMEVD.Instruction Substitute(EMEVD.Event ev, int i, EMEVD.Instruction x, byte[] args)
    {
        var y = new EMEVD.Instruction(x.Bank, x.ID, (byte[])x.ArgData.Clone());
        foreach (var p in ev.Parameters.Where(p => p.InstructionIndex == i))
            if (p.SourceStartByte + p.ByteCount <= args.Length)
                Array.Copy(args, p.SourceStartByte, y.ArgData, p.TargetStartByte, p.ByteCount);
        return y;
    }

    static readonly byte[] True = [0x41, 0xA1];
    /// <summary>The evaluator calls f140001 (push int 140001, then its slot and a 1-argument call).</summary>
    static bool ReadsGroup(byte[] b)
    {
        for (int i = 0; i + 6 < b.Length; i++)
            if (b[i] == 0x82 && BitConverter.ToInt32(b, i + 1) == 140001 && b[i + 6] == 0x85) return true;
        return false;
    }
    /// <summary>Rule G1c (track nestfix): every flag test of <see cref="FlagExpr"/>'s shape (f6(flag) != 0 / == 0) in an
    /// evaluator → f140001(slot) of a new 140301(slot, flag, 1|0) registration on the next free slot; null when there is
    /// none or the free slots run out (the evaluator is then left as it is).</summary>
    static byte[]? GateFlags(byte[] b, Queue<int> free, List<ESD.CommandCall> entry)
    {
        var o = new List<byte>();
        var added = new List<ESD.CommandCall>();
        var slots = new Queue<int>(free);
        for (int i = 0; i < b.Length;)
        {
            if (i + 10 <= b.Length && b[i] == 0x46 && b[i + 1] == 0x82 && b[i + 6] == 0x85 && b[i + 7] == 0xA6 && b[i + 8] == 0x40 && b[i + 9] is 0x95 or 0x96)
            {
                if (slots.Count == 0) return null;
                int slot = slots.Dequeue();
                added.Add(C(140301, slot, BitConverter.ToInt32(b, i + 2), b[i + 9] == 0x96 ? 1 : 0));
                o.AddRange([0x82, .. BitConverter.GetBytes(140001), (byte)(0x40 + slot), 0x85, 0xA6]);
                i += 10;
                continue;
            }
            int len = b[i] switch { 0x80 or 0x82 => 5, 0x81 => 9, _ => 1 };
            if (b[i] == 0xA5) { len = 1; while (i + len + 1 < b.Length && (b[i + len] | b[i + len + 1]) != 0) len += 2; len += 2; }
            o.AddRange(b.AsSpan(i, Math.Min(len, b.Length - i)).ToArray());
            i += len;
        }
        if (added.Count == 0) return null;
        while (free.Count > slots.Count) free.Dequeue();
        entry.AddRange(added);
        return [.. o];
    }
    static byte[] Push(int v) => v is >= -64 and < 64 ? [(byte)(0x40 + v)] : [0x82, .. BitConverter.GetBytes(v)];
    static byte[] Int(int v) => [.. Push(v), 0xA1];
    static byte[] FlagExpr(int flag, bool on) => [0x46, .. Push(flag), 0x85, 0xA6, 0x40, on ? (byte)0x96 : (byte)0x95];
    static ESD.CommandCall C(int id, params int[] args) => new(1, id, args.Select(Int).ToArray());
    static ESD.State S(IEnumerable<ESD.CommandCall> entry, params (byte[] If, long Then)[] conds)
    {
        var s = new ESD.State();
        s.EntryCommands.AddRange(entry);
        foreach (var (c, t) in conds) s.Conditions.Add(new ESD.Condition(t, c));
        return s;
    }
}
