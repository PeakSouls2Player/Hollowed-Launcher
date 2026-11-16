using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using Lordran.Tools.Build.Chr;
using Lordran.Tools.Formats;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Movesets;

/// <summary>
/// DS3 → DS2 spell cast animations (2026-11-16, spell-look; rules SC1-SC7). A converter step of <see cref="BuildAll"/>
/// (port-ds2-movesets / merge-ds2-movesets, on by default; <c>--spell-casts 0</c> turns it off), so every DS2 animation rebuild
/// carries it, and the stand-alone <c>port-ds2-spell-cast</c> (stage / dry run on a pack's files).
/// <list type="bullet">
/// <item><b>SC1 scope</b>: the DS3 → DS2 spells of out\ds2\spells.tsv (result ok) whose DS3 Magic.refType (Motion Category) is
/// shared by at most 3 DS3 spells ("unique" / "few" in spell-look-audit); spells on a school's generic motion keep DS2's school
/// cast. DS3's cast animation (OBSERVED 11-16, behaviour + HKS; the 11-16 prototype's a00 60000 + refType·10 guess was WRONG:
/// those are Event animations, Event60370_CMSG): Magic.refType = MAGIC_MOTION_TYPE; c0000.hks requests MAGIC_REQUEST =
/// refType + 1 (its constant table: ENBULLET 1 … CHOP 38 … FAN 51, every enum name matches); each request's behaviour states
/// play {Name}RightLaunch a000_0400SS (wind-up; its length is the enum's bracketed time: Chop 0.67 s, Farron Dart 0.40 s,
/// Scythe 1.17 s) then {Name}RightFire a000_0403SS (release), SS = <see cref="Ds3MagicSuffix"/>.</item>
/// <item><b>SC2 DS2 routing</b> (OBSERVED, nmb-where): c0001 SM 4620; hub states 0 / 1 enter the cast states on AttackID_Number =
/// cast number (one transition per hub) and the chant states on the chant number (two per hub: IsMoving in [0,0] and its
/// inverse); inside, AttackID_Category / AttackID_Number switches pick the a{cat}_{HH}_{NNNN} leaf. SpellParam
/// *AnimIdSpellChanting / *AnimIdSpellCasting = category·10⁶ + number.</item>
/// <item><b>SC3 no DS2 lead-in</b>: DS3's Launch plays in a clone of the DS2 chant state(s), DS3's Fire in a clone of the cast
/// state(s), so chant + cast = DS3's two clips (a cast while moving, which DS2 starts without a chant, starts at Fire). No
/// Launch clip (e.g. Force): DS2's chant stays. Both hubs get the RIGHT-hand clips: DS2's left-hand states play the same
/// clip as the right ones (template leaves share the clip; OBSERVED), so DS3's left clips (042xxx) would be mirrored twice.</item>
/// <item><b>SC4 timing</b>: the cast's TAE (pl/snd/sfx) is a copy of the template cast's, warped by anchors: DS2 2300 (bullet)
/// start → JumpTable 87 start in DS3's Fire (Common Key Input: Farron Dart 0.17 s = DS2's own 0.17 s; INFERRED fire moment, DS3
/// spawns the spell from the behaviour, not the TAE), DS2 101100 end → JumpTable 29 (Magic Anim Cancel) start. The chant's TAE
/// is the template chant's, scaled to the Launch length.</item>
/// <item><b>SC5 numbers</b>: chant / cast numbers 119000 + 20k + 10 / + 20, k from out\ds2\movesets\spell-casts-numbers.tsv
/// (append-only, keyed by category, refType, template chant and cast), so ids stay stable across rebuilds.</item>
/// <item><b>SC6 sharing</b>: spells with the same key share one pair of clips, clones and TAE entries.</item>
/// <item><b>SC8 held spells</b>: a DS3 Fire shorter than 0.5 s is the loop of a held spell (Fire Surge): that port keeps DS2's
/// cast.</item>
/// <item><b>SC7 params</b>: SpellParam fields equal to the template ids are re-pointed (out\ds2\regulation.bnd) and listed in
/// out\ds2\movesets\spell-casts.tsv, which merge-ds2 (both modes) and ds2-apply-spell-casts apply to a pack.</item>
/// </list>
/// </summary>
public static partial class Ds2MovesetPorter
{
    public const int SpellSm = 4620, SpellNumberBase = 119000;
    public const string SpellCastTable = "spell-casts.tsv", SpellNumberTable = "spell-casts-numbers.tsv";
    static readonly CultureInfo SInv = CultureInfo.InvariantCulture;

    /// <summary>MAGIC_MOTION_TYPE (Magic.refType) → behaviour animation suffix SS of a000_0400SS (Launch) / a000_0403SS (Fire):
    /// request refType + 1 (c0000.hks constants) → that request's {Name}RightLaunch / Fire CMSG animIds (c0000.hkx). OBSERVED
    /// 2026-11-16 by name (ds3-clip-triggers clips:^a000_04): e.g. 23 Fire Surge → FLAMETHROWER → 25, 31 Soul Stream →
    /// BEAM_CANNON → 40, 37 Dark Edge → CHOP → 37, 50 Flame Fan → FAN → 51.</summary>
    public static readonly Dictionary<int, int> Ds3MagicSuffix = new()
    {
        [0] = 0, [1] = 0, [2] = 2, [5] = 4, [6] = 5, [8] = 7, [9] = 8, [10] = 9, [11] = 10, [12] = 22, [13] = 11, [17] = 16, [18] = 17,
        [19] = 18, [20] = 19, [22] = 24, [23] = 25, [24] = 26, [25] = 27, [26] = 3, [27] = 28, [28] = 29, [29] = 30, [30] = 31, [31] = 40,
        [32] = 32, [33] = 33, [34] = 34, [35] = 35, [36] = 36, [37] = 37, [38] = 38, [39] = 39, [40] = 41, [41] = 42, [42] = 43, [43] = 44,
        [44] = 45, [45] = 46, [46] = 47, [47] = 48, [48] = 49, [49] = 50, [50] = 51,
    };

    public sealed class SpellCast
    {
        public string Key = "";
        public int Cat, ChantCat, RefType, Suffix, TemplateCast, TemplateChant, K, ChantNumber, CastNumber;
        public List<(int Item, string Name)> Spells = [];
        public Ds3AnimSource.Resolved? Launch;
        public Ds3AnimSource.Resolved Res = null!;   // Fire
        public double Fire = double.NaN, Cancel = double.NaN;
        public bool HasChant => Launch != null;
        public List<string> Log = [];
        public int NewChant => ChantCat * 1_000_000 + ChantNumber;
        public int NewCast => Cat * 1_000_000 + CastNumber;
    }

    public sealed class SpellStepResult
    {
        public List<(int Index, string Name, byte[] Nsa)> Clips = [];
        public Dictionary<int, (int Chant, int Cast, int OldChant, int OldCast)> Fields = [];
        public List<string> Report = [];
        public List<SpellCast> Ports = [];
    }

    static SortedDictionary<int, List<(int State, int Transition, int Src)>> NumbersOf(byte[] x, int smNode)
    {
        var net = new NmbNetwork(x);
        var names = NmbNetEdit.NodeNames(x);
        int A = net.GetNode(smNode).Attribs.First(a => a.Type == 38).Offset;
        var sm = NmbNetEdit.ReadSmDef(x, A);
        long pC = (long)BinaryPrimitives.ReadUInt64LittleEndian(x.AsSpan(A + 0x30));
        var o = new SortedDictionary<int, List<(int, int, int)>>();
        foreach (var st in sm.States.Where(s => net.GetNode(s.Node).Type is 400 or 402 && s.Dst < sm.States.Count))
            foreach (int ci in st.Entry)
            {
                int c = A + (int)(long)BinaryPrimitives.ReadUInt64LittleEndian(x.AsSpan(A + (int)pC + 8 * ci));
                if (BinaryPrimitives.ReadUInt16LittleEndian(x.AsSpan(c)) != 627) continue;
                if (!names.TryGetValue(BinaryPrimitives.ReadUInt16LittleEndian(x.AsSpan(c + 0x48)), out var nm) || nm != "ControlParameters|" + NumberCp) continue;
                float lo = BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(c + 0x4C)), hi = BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(c + 0x50));
                if (lo != hi) continue;
                if (!o.TryGetValue((int)lo, out var l)) o[(int)lo] = l = [];
                l.Add((sm.States[st.Dst].Node, st.Node, st.Src));
            }
        return o;
    }

    /// <summary>The spells in scope (SC1) with their template chant / cast ids (from <paramref name="ds2"/>, else
    /// <paramref name="fallback"/> when its value is still routed in SM 4620).</summary>
    static List<(int Item, string Name, int Ds3, int RefType, int Chant, int Cast)> SpellScope(GameParams ds2, GameParams? fallback, ISet<int> routed, List<string> log)
    {
        var o = new List<(int, string, int, int, int, int)>();
        string tsv = Path.Combine(Program.Paths["out"], "ds2", "spells.tsv");
        if (!File.Exists(tsv)) { log.Add("spell casts: no out\\ds2\\spells.tsv"); return o; }
        var lines = File.ReadAllLines(tsv).Select(l => l.Split('\t')).ToList();
        int C(string c) => Array.IndexOf(lines[0], c);
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var magic = ds3["Magic"].Rows.Where(r => ds3["EquipParamGoods"][r.ID] != null).ToList();
        var share = magic.GroupBy(r => I(r, "refType")).ToDictionary(g => g.Key, g => g.Count());
        // ids an earlier run of this step wrote (spell-casts.tsv: new → template), so a rebuild on an installed pack finds the
        // template again
        var back = new Dictionary<int, int>();
        string tablePath = Path.Combine(Program.Paths["out"], "ds2", "movesets", SpellCastTable);
        if (File.Exists(tablePath))
            foreach (var t in File.ReadLines(tablePath).Skip(1).Select(l => l.Split('\t')).Where(t => t.Length >= 5))
            { back[int.Parse(t[3], SInv)] = int.Parse(t[1], SInv); back[int.Parse(t[4], SInv)] = int.Parse(t[2], SInv); }
        foreach (var c in lines.Skip(1).Where(c => c.Length > C("ds2Item") && c[C("result")] == "ok"))
        {
            int item = int.Parse(c[C("ds2Item")], SInv), ds3Id = int.Parse(c[C("ds3Id")], SInv);
            string name = c[C("name")];
            if (ds3["Magic"][ds3Id] is not { } m) { log.Add($"  {item} {name}: no DS3 Magic {ds3Id}"); continue; }
            int rt = I(m, "refType");
            if (share.GetValueOrDefault(rt) > 3) continue;   // generic school motion: DS2's school cast stays
            (int ch, int ca)? Read(GameParams g)
            {
                if (g["SpellParam"][item] is not { } r) return null;
                int ch = r.Cells.Where(x => x.Def.InternalName.EndsWith("AnimIdSpellChanting")).Select(x => Convert.ToInt32(x.Value)).GroupBy(v => v).OrderByDescending(gg => gg.Count()).First().Key;
                int ca = r.Cells.Where(x => x.Def.InternalName.EndsWith("AnimIdSpellCasting")).Select(x => Convert.ToInt32(x.Value)).GroupBy(v => v).OrderByDescending(gg => gg.Count()).First().Key;
                ch = back.GetValueOrDefault(ch, ch); ca = back.GetValueOrDefault(ca, ca);
                return routed.Contains(ca % 1_000_000) ? (ch, ca) : null;
            }
            var t = Read(ds2) ?? (fallback != null ? Read(fallback) : null);
            if (t == null) { log.Add($"  {item} {name}: no SpellParam row with a vanilla-routed cast id (out regulation{(fallback != null ? " or pack" : "")}): skipped"); continue; }
            o.Add((item, name, ds3Id, rt, t.Value.ch, t.Value.ca));
        }
        return o;
    }

    /// <summary>SC1-SC7 on an open c0001 network (after the moveset clones) and the open TAEs. New clips are added to the
    /// network's file table (indices returned for the binder); SpellParam fields are set in <paramref name="ds2"/>.</summary>
    public static SpellStepResult SpellCastStep(NmbNetClone ed, Dictionary<string, Ds2TaeFile> taes, NmbRig rig, Dictionary<uint, NmbChannelMap> maps,
        GameParams ds2, GameParams? fallback, Ds3AnimSource src, bool dry)
    {
        var res = new SpellStepResult(); var R = res.Report;
        var net0 = ed.View();
        if (net0.NodeCount <= SpellSm || net0.GetNode(SpellSm).Type != 10) { R.Add($"spell casts: c0001 node {SpellSm} is not a state machine: skipped"); return res; }
        var fileNames = NmbFileNamesFull.Read(ed.Nmb.Bundles[ed.Nmb.IndexOf(13)].Data).Files;
        var numbers = NumbersOf(ed.X, SpellSm);
        var scope = SpellScope(ds2, fallback, numbers.Keys.ToHashSet(), R);
        string mvDir = Path.Combine(Program.Paths["out"], "ds2", "movesets");
        string tablePath = Path.Combine(mvDir, SpellNumberTable);
        var table = File.Exists(tablePath) ? File.ReadLines(tablePath).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length >= 2).ToDictionary(c => c[0], c => int.Parse(c[1], SInv)) : [];
        var taeIds = taes.Values.SelectMany(t => t.Anims.Select(a => a.Id)).ToHashSet();
        List<int> Reach(int root)
        {
            var o = new List<int>(); var seen = new HashSet<int>(); var st = new Stack<int>(); st.Push(root);
            while (st.Count > 0)
            {
                int i = st.Pop();
                if (i == 0xFFFF || i >= net0.NodeCount || !seen.Add(i)) continue;
                o.Add(i);
                foreach (int c in net0.GetNode(i).Children) st.Push(c);
            }
            return o;
        }
        (int Leaf, int Clip, double Dur, uint Map)? LeafOf(int state, int cat, int number)
        {
            var re = new Regex($@"^a{cat:D2}_{number / 10_000 % 100:D2}_{number % 10_000:D4}_", RegexOptions.IgnoreCase);
            foreach (int n in Reach(state))
                if (net0.GetNode(n) is { Type: 104 } nd && NmbNetwork.Find(nd, 21) is { } sa && net0.ClipIndex(sa) < fileNames.Count && re.IsMatch(fileNames[net0.ClipIndex(sa)]))
                    return (n, net0.ClipIndex(sa), net0.ClipDuration(sa), net0.U32(sa.Offset + 0x78));
            return null;
        }

        // ---- ports (SC1, SC6)
        var ports = new Dictionary<string, SpellCast>();
        foreach (var s in scope)
        {
            string key = $"{s.Cast / 1_000_000}:{s.RefType}:{s.Chant}:{s.Cast}";
            if (!ports.TryGetValue(key, out var p))
            {
                if (!Ds3MagicSuffix.TryGetValue(s.RefType, out int sfx)) { R.Add($"  {s.Item} {s.Name}: DS3 motion type {s.RefType} has no known behaviour: skipped"); continue; }
                p = new SpellCast { Key = key, Cat = s.Cast / 1_000_000, ChantCat = s.Chant / 1_000_000, RefType = s.RefType, Suffix = sfx, TemplateCast = s.Cast, TemplateChant = s.Chant };
                try { p.Res = src.Resolve(0, 0, 40300 + sfx)!; } catch (Exception e) { R.Add($"  {s.Item} {s.Name}: DS3 Fire a000_{40300 + sfx:D6}: {e.Message}: skipped"); continue; }
                if (p.Res == null) { R.Add($"  {s.Item} {s.Name}: DS3 a00 has no Fire {40300 + sfx}: skipped"); continue; }
                try { p.Launch = src.Resolve(0, 0, 40000 + sfx); } catch (Exception) { p.Launch = null; }
                ports[key] = p;
            }
            p.Spells.Add((s.Item, s.Name));
        }
        R.Add($"spell casts: {scope.Count} DS3 spells with a unique / few-shared DS3 motion → {ports.Count} ports");

        // ---- per port: template states and leaves, DS3 timing, numbers, clips, TAE
        var castReqs = new List<(SpellCast P, NmbNetClone.BatchRequest Rq, List<(int Transition, int Src)> Extra, bool Chant, int KeepClip)>();
        var clipsOf = new Dictionary<SpellCast, (ClipResult? Chant, ClipResult Cast)>();
        var used = new HashSet<int>(table.Values);
        foreach (var p in ports.Values.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            int castNo = p.TemplateCast % 1_000_000, chantNo = p.TemplateChant % 1_000_000;
            if (!numbers.TryGetValue(castNo, out var castRoutes)) { p.Log.Add($"cast {p.TemplateCast} not routed: skipped"); continue; }
            numbers.TryGetValue(chantNo, out var chantRoutes);
            var castLeaf = LeafOf(castRoutes[0].State, p.Cat, castNo);
            if (castLeaf == null) { p.Log.Add($"cast {p.TemplateCast}: no a{p.Cat}_.._{castNo % 10_000:D4} leaf: skipped"); continue; }
            var chantLeaf = chantRoutes != null ? LeafOf(chantRoutes[0].State, p.ChantCat, chantNo) : null;
            var evs = p.Res.Entry.Events;
            double Jt(int id) => evs.Where(e => e.Type == 0 && BitConverter.ToInt32(e.GetParameterBytes(false), 0) == id).Select(e => (double)e.StartTime).DefaultIfEmpty(double.NaN).Min();
            p.Fire = Jt(87);
            p.Cancel = Jt(29);
            if (chantLeaf == null) p.Launch = null;   // no chant state to host the wind-up
            p.Log.Add($"DS3 Fire a000_{40300 + p.Suffix:D6} ({p.Res.How}), JT87 {p.Fire:0.00} s, JT29 {p.Cancel:0.00} s; Launch {(p.Launch != null ? $"a000_{40000 + p.Suffix:D6}" : "none: DS2 chant kept")}; template chant {p.TemplateChant} (leaf {chantLeaf?.Leaf}, {chantLeaf?.Dur:0.00} s), cast {p.TemplateCast} (leaf {castLeaf.Value.Leaf}, {castLeaf.Value.Dur:0.00} s)");
            // SC5 numbers
            if (!table.TryGetValue(p.Key, out int k)) { k = 0; while (used.Contains(k)) k++; table[p.Key] = k; used.Add(k); }
            p.K = k; p.ChantNumber = SpellNumberBase + 20 * k + 10; p.CastNumber = SpellNumberBase + 20 * k + 20;
            if (numbers.ContainsKey(p.CastNumber) || numbers.ContainsKey(p.ChantNumber) || taeIds.Contains(p.NewCast) || (p.HasChant && taeIds.Contains(p.NewChant)))
                throw new InvalidDataException($"spell casts: numbers {p.ChantNumber}/{p.CastNumber} (k {k}) already used in SM {SpellSm} or the TAEs");
            if (dry) { res.Ports.Add(p); continue; }
            // clips (MV3 converter)
            var castClip = ConvertClip(src.Samples(p.Res.ClipId), rig, maps[castLeaf.Value.Map]);
            // SC8: a held spell's Fire is a short loop clip (Fire Surge a000_040325: 11 frames) that DS3 repeats while the button is
            // held; DS2's template cast is one long multi-shot animation, so squeezing it into the loop would fire every shot at
            // once. Such ports keep DS2's cast (and chant).
            if ((castClip.Back.Frames - 1) / castClip.Back.Fps < 0.5)
            {
                R.Add($"  {string.Join(", ", p.Spells.Select(s => $"{s.Item} {s.Name}"))}: DS3 Fire a000_{40300 + p.Suffix:D6} is a {castClip.Back.Frames}-frame loop (held spell): DS2's cast kept");
                continue;
            }
            ClipResult? chantClip = p.HasChant ? ConvertClip(src.Samples(p.Launch!.ClipId), rig, maps[chantLeaf!.Value.Map]) : null;
            clipsOf[p] = (chantClip, castClip);
            p.Log.Add($"clips: cast {castClip.Back.Frames} f ({castClip.Mapped}/{castClip.Ds2Bones} bones, encode {castClip.EncodeMaxDeg:0.###}°, step {castClip.MaxStepDeg:0.#}° {castClip.MaxStepBone}){(chantClip != null ? $", chant {chantClip.Back.Frames} f" : "")}");
            foreach (var g in castRoutes.GroupBy(r => r.State))
            {
                var tl = LeafOf(g.Key, p.Cat, castNo);
                if (tl == null) { p.Log.Add($"cast state {g.Key}: no template leaf: not cloned"); continue; }
                var hubs = g.Select(r => r.Src).Distinct().ToList();
                var extra = g.GroupBy(r => r.Src).SelectMany(h => h.Skip(1)).Select(r => (r.Transition, r.Src)).ToList();
                castReqs.Add((p, new NmbNetClone.BatchRequest(g.Key, p.CastNumber, hubs, tl.Value.Clip), extra, false, tl.Value.Clip));
            }
            if (p.HasChant)
                foreach (var g in chantRoutes!.GroupBy(r => r.State))
                {
                    var tl = LeafOf(g.Key, p.ChantCat, chantNo);
                    if (tl == null) { p.Log.Add($"chant state {g.Key}: no template leaf: not cloned"); continue; }
                    var hubs = g.Select(r => r.Src).Distinct().ToList();
                    var extra = g.GroupBy(r => r.Src).SelectMany(h => h.Skip(1)).Select(r => (r.Transition, r.Src)).ToList();
                    castReqs.Add((p, new NmbNetClone.BatchRequest(g.Key, p.ChantNumber, hubs, tl.Value.Clip), extra, true, tl.Value.Clip));
                }
            res.Ports.Add(p);
        }
        Directory.CreateDirectory(mvDir);
        if (!dry) File.WriteAllLines(tablePath, new[] { "key (cat:refType:templateChant:templateCast)\tk" }.Concat(table.OrderBy(kv => kv.Value).Select(kv => $"{kv.Key}\t{kv.Value}")));
        if (dry)
        {
            foreach (var p in res.Ports)
            {
                R.Add($"  port {p.Key} k {p.K}: {string.Join(", ", p.Spells.Select(s => $"{s.Item} {s.Name}"))}; {string.Join("; ", p.Log)}");
                if (Environment.GetEnvironmentVariable("SPELLCAST_EVENTS") == "1")
                    R.Add("    events: " + string.Join(" ", p.Res.Entry.Events.OrderBy(e => e.StartTime).Select(e => e.Type == 0
                        ? $"JT{BitConverter.ToInt32(e.GetParameterBytes(false), 0)}@{e.StartTime:0.00}-{e.EndTime:0.00}"
                        : $"{e.Type}@{e.StartTime:0.00}-{e.EndTime:0.00}[{Convert.ToHexString(e.GetParameterBytes(false).Take(8).ToArray())}]")));
            }
            return res;
        }
        var ok = res.Ports.Where(p => clipsOf.ContainsKey(p)).ToList();
        if (ok.Count == 0) return res;

        // ---- clips into the file table (SC3)
        var portOf = new Dictionary<SpellCast, (int Chant, int Cast)>();
        foreach (var p in ok)
        {
            var (ch, ca) = clipsOf[p];
            uint crc = NmbNetClone.Crc32Bzip2(ca.Nsa);
            string tag = src.ClipTag(p.Res.ClipId);
            string castName = NmbNetClone.NsaName($"a{p.Cat:D2}_{p.CastNumber / 10_000 % 100:D2}_{p.CastNumber % 10_000:D4}_{tag}", "untitled", crc);
            int ci = ed.AddClips([(castName, $"$(RootDir)\\motion_xmd\\c0001_a{p.Cat:D2}_{p.CastNumber / 10_000 % 100:D2}_{p.CastNumber % 10_000:D4}.xmd", "untitled", crc)]);
            res.Clips.Add((ci, castName, ca.Nsa));
            int hi = -1;
            if (ch != null)
            {
                uint crc2 = NmbNetClone.Crc32Bzip2(ch.Nsa);
                string chantName = NmbNetClone.NsaName($"a{p.ChantCat:D2}_{p.ChantNumber / 10_000 % 100:D2}_{p.ChantNumber % 10_000:D4}_{src.ClipTag(p.Launch!.ClipId)}", "untitled", crc2);
                hi = ed.AddClips([(chantName, $"$(RootDir)\\motion_xmd\\c0001_a{p.ChantCat:D2}_{p.ChantNumber / 10_000 % 100:D2}_{p.ChantNumber % 10_000:D4}.xmd", "untitled", crc2)]);
                res.Clips.Add((hi, chantName, ch.Nsa));
            }
            portOf[p] = (hi, ci);
        }

        // ---- network (CloneBatch, then the same-hub second entries)
        var reqs = castReqs.Where(r => clipsOf.ContainsKey(r.P)).ToList();
        var clones = ed.CloneBatch(reqs.Select(r => r.Rq).ToList(), NumberCp);
        foreach (var l in ed.Log.TakeLast(reqs.Count * 2)) R.Add($"  clone: {l}");
        var newStates = new List<int>();
        for (int i = 0; i < reqs.Count; i++)
        {
            newStates.Add(clones[i].Result.NewSm);
            foreach (var (tr, hub) in reqs[i].Extra) ed.AddEntry(clones[i].Result.NewSm, reqs[i].Rq.TemplateState, hub, reqs[i].Rq.Value, NumberCp, tr, clones[i].Result.FullMap);
        }
        var net = ed.View();
        int nextKey = 0;
        for (int i = 0; i < reqs.Count; i++)
        {
            var (p, rq, extra, chant, keep) = reqs[i];
            var clip = chant ? clipsOf[p].Chant! : clipsOf[p].Cast;
            int clipIndex = chant ? portOf[p].Chant : portOf[p].Cast;
            double dur = (clip.Back.Frames - 1) / clip.Back.Fps;
            var leaves = clones[i].Result.IdMap.Values.Where(n => net.GetNode(n).Type == 104 && net.GetNode(n).Attribs.Any(a => a.Type == 21 && net.ClipIndex(a) == keep)).ToList();
            if (leaves.Count == 0) throw new InvalidDataException($"spell casts {p.Key}: clone of {rq.TemplateState} has no leaf on clip {keep}");
            var tsa = NmbNetwork.Find(net0.GetNode(LeafOf(rq.TemplateState, chant ? p.ChantCat : p.Cat, (chant ? p.TemplateChant : p.TemplateCast) % 1_000_000)!.Value.Leaf), 21)!;
            double tDur = net0.ClipDuration(tsa);
            // the warp of SC4 (chant: identity)
            var from = new List<double> { 0 }; var to = new List<double> { 0 };
            var tplTae = taes["pl"].Find(TimeActOf(ed, leaves[0]));
            if (!chant && tplTae != null)
            {
                var te = Ds2TaeFile.Events(tplTae);
                void Anchor(double? t2, double t3)
                {
                    if (t2 is not { } a || double.IsNaN(t3)) return;
                    double u2 = Math.Clamp(a / tDur, 0, 1), u3 = t3 / dur;
                    if (u2 > from[^1] + 1e-4 && u3 > to[^1] + 1e-4 && u2 < 1 && u3 < 1) { from.Add(u2); to.Add(u3); }
                }
                Anchor(te.Where(e => e.Type == 2300).Select(e => (double?)e.Start).Min(), p.Fire);
                Anchor(te.Where(e => e.Type == 101100).Select(e => (double?)e.End).Max(), p.Cancel);
            }
            from.Add(1); to.Add(1);
            var port = new Port
            {
                Key = p.Key, FirstUse = p.Key, Ds3 = chant ? p.Launch! : p.Res, Src = src, Cc = chant ? p.ChantCat : p.Cat, NewAnim = chant ? p.NewChant : p.NewCast,
                TemplateDuration = tDur, Ds3Duration = dur, Clip = clip, From = [.. from], To = [.. to],
            };
            if (!chant)
                foreach (var e in p.Res.Entry.Events.Where(e => e.Type == 0))
                {
                    int jt = BitConverter.ToInt32(e.GetParameterBytes(false), 0);
                    if (!port.Ds3Jt.ContainsKey(jt)) port.Ds3Jt[jt] = e.StartTime;
                }
            // TAE (once per port and kind)
            long tplId = TimeActOf(ed, leaves[0]);
            foreach (var (kind, t) in taes)
            {
                if (t.Find(port.NewAnim) != null || t.Find(tplId) is not { } tpl) continue;
                var a = new Ds2TaeFile.Anim { Id = port.NewAnim, Record = (byte[])tpl.Record.Clone(), Blob = (byte[])tpl.Blob.Clone(), BlobStart = tpl.BlobStart, BlobPtrs = [.. tpl.BlobPtrs] };
                long pT = BinaryPrimitives.ReadInt64LittleEndian(a.Record.AsSpan(16));
                int nT = BinaryPrimitives.ReadInt32LittleEndian(a.Record.AsSpan(40));
                float prev = float.NegativeInfinity;
                for (int k2 = 0; k2 < nT && pT != 0; k2++)
                {
                    int o = (int)(pT - a.BlobStart) + 4 * k2;
                    double t0 = BinaryPrimitives.ReadSingleLittleEndian(a.Blob.AsSpan(o));
                    float t1 = (float)(Warp(t0 / tDur, port.From, port.To) * dur);
                    if (t1 <= prev) t1 = prev + 1e-4f;
                    BinaryPrimitives.WriteSingleLittleEndian(a.Blob.AsSpan(o), t1); prev = t1;
                }
                long inner = BinaryPrimitives.ReadInt64LittleEndian(a.Blob.AsSpan(8));
                if (BinaryPrimitives.ReadInt32LittleEndian(a.Blob) == 0 && inner != 0)
                    BinaryPrimitives.WriteInt32LittleEndian(a.Blob.AsSpan((int)(inner - a.BlobStart) + 12), (int)Math.Round(dur * 30));
                t.Anims.Add(a);
                if (kind == "pl") p.Log.Add($"TAE {port.NewAnim} ← {tplId}: " + string.Join(" ", Ds2TaeFile.Events(a).Where(e => e.Type is 2300 or 101100).Select(e => $"{e.Type}@{e.Start:0.00}-{e.End:0.00}")));
            }
            var trackMap = new Dictionary<uint, uint>();
            foreach (int leaf in leaves)
            {
                foreach (var et in net.GetNode(leaf).Attribs.Where(a => a.Type == 23))
                    foreach (var (_, tid, _) in net.Tracks(et))
                    {
                        if (trackMap.ContainsKey(tid)) continue;
                        var tr = ed.Track(tid);
                        var (tevs, _) = TrackEvents(tr, port);
                        trackMap[tid] = ed.AddTrack(tid, tevs, $"gearport:c0001:spellcast:{port.NewAnim}:{tr.Name}:{nextKey++}");
                    }
                PointLeaf(ed, leaf, clipIndex, clip.Back, trackMap);
                net = ed.View();
            }
            p.Log.Add($"{(chant ? "chant" : "cast")} state {rq.TemplateState} → {clones[i].Result.NewSm} (hubs {string.Join(",", rq.Hubs)}{(extra.Count > 0 ? $", +{extra.Count} same-hub entries" : "")}), leaves {string.Join(",", leaves)}, clip {clipIndex}");
        }

        // ---- params (SC7)
        foreach (var p in ok)
            foreach (var (item, name) in p.Spells)
            {
                int chantNew = p.HasChant ? p.NewChant : p.TemplateChant;
                res.Fields[item] = (chantNew, p.NewCast, p.TemplateChant, p.TemplateCast);   // the table covers rows only the pack has
                if (ds2["SpellParam"][item] is not { } row) continue;
                foreach (var c in row.Cells.Where(c => c.Def.InternalName.EndsWith("AnimIdSpellCasting") && Convert.ToInt32(c.Value) == p.TemplateCast)) Set(row, c.Def.InternalName, p.NewCast);
                foreach (var c in row.Cells.Where(c => c.Def.InternalName.EndsWith("AnimIdSpellChanting") && Convert.ToInt32(c.Value) == p.TemplateChant)) Set(row, c.Def.InternalName, chantNew);
            }
        foreach (var p in ok) R.Add($"  port {p.Key} k {p.K} chant {p.NewChant} cast {p.NewCast}: {string.Join(", ", p.Spells.Select(s => $"{s.Item} {s.Name}"))}; {string.Join("; ", p.Log)}");
        File.WriteAllLines(Path.Combine(mvDir, SpellCastTable), new[] { "spell\ttemplateChant\ttemplateCast\tchant\tcast" }
            .Concat(res.Fields.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}\t{kv.Value.OldChant}\t{kv.Value.OldCast}\t{kv.Value.Chant}\t{kv.Value.Cast}")));
        R.Add($"spell casts: {ok.Count} ports, {res.Fields.Count} spells, {res.Clips.Count} clips, {reqs.Count} cloned states; network {net0.NodeCount} → {ed.View().NodeCount} nodes");
        return res;
    }

    /// <summary>The spell-casts.tsv table on a GameParams (SpellParam fields equal to the template ids → the new ids).
    /// Returns the cells changed.</summary>
    public static int ApplySpellCastTable(GameParams g, List<string> log)
    {
        string path = Path.Combine(Program.Paths["out"], "ds2", "movesets", SpellCastTable);
        if (!File.Exists(path)) return 0;
        int n = 0;
        foreach (var c in File.ReadLines(path).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length >= 5))
        {
            int item = int.Parse(c[0], SInv), oCh = int.Parse(c[1], SInv), oCa = int.Parse(c[2], SInv), ch = int.Parse(c[3], SInv), ca = int.Parse(c[4], SInv);
            if (g["SpellParam"][item] is not { } row) continue;
            foreach (var cell in row.Cells.Where(c => c.Def.InternalName.EndsWith("AnimIdSpellCasting") || c.Def.InternalName.EndsWith("AnimIdSpellChanting")))
            {
                string f = cell.Def.InternalName; int v = Convert.ToInt32(cell.Value);
                int nv = f.EndsWith("AnimIdSpellCasting") && v == oCa ? ca : f.EndsWith("AnimIdSpellChanting") && v == oCh ? ch : v;
                if (nv != v) { Set(row, f, nv); n++; }
            }
        }
        log.Add($"spell casts: {n} SpellParam cells from {path}");
        return n;
    }

    /// <summary><c>ds2-apply-spell-casts --pack PACK --out-stage DIR</c>: PACK's regulation with spell-casts.tsv applied, to
    /// DIR\title\enc_regulation.bnd.dcx (PACK only read).</summary>
    public static int ApplySpellCastsCommand()
    {
        string pack = Program.Paths.GetValueOrDefault("pack") ?? "", stage = Program.Paths.GetValueOrDefault("out-stage") ?? "";
        if (pack.Length == 0 || stage.Length == 0) { Console.Error.WriteLine("ds2-apply-spell-casts needs --pack PACK --out-stage DIR"); return 1; }
        byte[] enc = File.ReadAllBytes(Path.Combine(pack, "title", "enc_regulation.bnd.dcx"));
        var reg = BND4.Read(Ds2RegulationCipher.Decrypt(enc));
        var g = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var log = new List<string>();
        ApplySpellCastTable(g, log);
        foreach (var f in reg.Files) if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == "SpellParam") f.Bytes = g["SpellParam"].Write();
        Directory.CreateDirectory(Path.Combine(stage, "title"));
        File.WriteAllBytes(Path.Combine(stage, "title", "enc_regulation.bnd.dcx"), Ds2RegulationCipher.Encrypt(Ds2RegulationCipher.WriteBnd(reg), enc));
        foreach (var l in log) Console.WriteLine(l);
        return 0;
    }

    /// <summary><c>port-ds2-spell-cast --base DIR [--dry 1] [--out-stage DIR]</c>: the spell step alone on DIR's
    /// morpheme4\chr\c0001.anibnd.dcx and timeact\chr\c000100_*.tae (e.g. out\ds2\movesets after port-ds2-movesets
    /// --spell-casts 0); with --out-stage the files go there (gamedata\...).</summary>
    public static int RunSpellCast(string[] args)
    {
        string bas = Program.Paths.GetValueOrDefault("base") ?? Path.Combine(Program.Paths["out"], "ds2", "movesets");
        bool dry = Program.Paths.GetValueOrDefault("dry", "0") == "1";
        var (bnd, comp, nmbFile) = ReadAnibnd(File.ReadAllBytes(Path.Combine(bas, "morpheme4", "chr", "c0001.anibnd.dcx")));
        var ed = new NmbNetClone(nmbFile.Bytes);
        var rig = NmbRig.Read(ed.Nmb.Bundles[ed.Nmb.IndexOf(1)].Data);
        var maps = ed.Nmb.Bundles.Where(x => x.Type == 2).ToDictionary(x => x.AssetId, x => NmbChannelMap.Read(x.Data));
        var taes = new[] { "pl", "snd", "sfx" }.ToDictionary(k => k, k => Ds2TaeFile.Read(File.ReadAllBytes(Path.Combine(bas, "timeact", "chr", $"c000100_{k}.tae"))));
        string regPath = Path.Combine(Program.Paths["out"], "ds2", "regulation.bnd");
        var ds2 = GameParams.LoadDs2(BND4.Read(regPath), Program.Paths["smithbox"]);
        GameParams? packParams = Program.Paths.TryGetValue("pack", out var pk) ? GameParams.LoadDs2(BND4.Read(Ds2RegulationCipher.Decrypt(File.ReadAllBytes(Path.Combine(pk, "title", "enc_regulation.bnd.dcx")))), Program.Paths["smithbox"]) : null;
        var r = SpellCastStep(ed, taes, rig, maps, ds2, packParams, Ds3AnimSource.Open(Ds3ChrDir()), dry);
        foreach (var l in r.Report) Console.WriteLine(l);
        if (dry || !Program.Paths.TryGetValue("out-stage", out var stage)) return 0;
        var proto = bnd.Files.First(f => f.Name.EndsWith(".nsa", StringComparison.OrdinalIgnoreCase));
        string dir = proto.Name[..(Math.Max(proto.Name.LastIndexOf('\\'), proto.Name.LastIndexOf('/')) + 1)];
        foreach (var c in r.Clips.OrderBy(c => c.Index)) bnd.Files.Insert(bnd.Files.IndexOf(nmbFile), new BinderFile(proto.Flags, c.Index, dir + c.Name, c.Nsa));
        if (r.Clips.Count > 0) nmbFile.ID = r.Clips.Max(c => c.Index) + 1;
        nmbFile.Bytes = ed.Build();
        byte[] outBnd = bnd.Write();
        Directory.CreateDirectory(Path.Combine(stage, "gamedata", "morpheme4", "chr")); Directory.CreateDirectory(Path.Combine(stage, "gamedata", "timeact", "chr"));
        File.WriteAllBytes(Path.Combine(stage, "gamedata", "morpheme4", "chr", "c0001.anibnd.dcx"), comp != null ? DCX.Compress(outBnd, comp) : outBnd);
        foreach (var (k, t) in taes) File.WriteAllBytes(Path.Combine(stage, "gamedata", "timeact", "chr", $"c000100_{k}.tae"), t.Write());
        File.WriteAllLines(Path.Combine(stage, "port-ds2-spell-cast.log"), r.Report);
        return 0;
    }
}
