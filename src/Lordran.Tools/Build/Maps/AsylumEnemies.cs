using System.Numerics;
using Lordran.Tools.Build.Chr;
using Lordran.Tools.Build.Events;
using SoulsFormats;

namespace Lordran.Tools.Build.Maps;

/// <summary>
/// DS1's own enemy placements for a converted map, as DS2 generators: every MSB enemy part of a ported character
/// (ChrPorter) whose DS1 NpcParam has a variant, at its DS1 position and facing. Only the first visit's enemies
/// (entity group 1, 18101xx in the Asylum): DS1 places a second set (18102xx) at the same spots for the return trip.
/// Generators clone Things Betwixt's generator 1600 (an Ogre: spawns on approach, aggroes; see EnemyTest).
/// Session 8: generator ids follow the DS1 entity (<see cref="EntityRules.Generator"/>: 1810101 → 101) instead of an
/// MSB-order counter from the model id (2500, 2501 …), so translated DS1 events address the same character; a DS1 boss
/// (DS1 GameAreaParam row) gets the boss event group (<see cref="EntityRules.BossEventGroup"/>, BossBattleParam
/// genEventGroupId1). Parts without an entity id (none in the Asylum) keep a model-based id (NewModel·10 + n).
/// Fix pass (review): Firelink's ids 210/211 equal Things Betwixt generator ids of the template param; EnemyTest keeps
/// only the row objects it created, so TB's rows are dropped (checked offline: every generator, location and regist row
/// of both maps equals the installed pack's apart from the id, and 210/211 carry our skeleton regist 29000000).
/// </summary>
public static class AsylumEnemies
{
    public sealed record Placed(int Entity, int Generator, ChrPorter.Variant Variant, Vector3 Position, float Yaw, bool Boss);

    /// <summary>The generators <see cref="Build"/> places (pure: the event translator asks the same question).</summary>
    public static List<Placed> Placements(MSB1 msb, string ds1Map, IEnumerable<ChrPorter.Options> chrs, int? onlyGroup = 1)
    {
        // DS1 entity ids: AA*100000 + BB*10000 + group*100 + n (Asylum 1810101 = group 1, the first visit; group 2 = return)
        int mapBase = int.Parse(ds1Map[1..3]) * 100000 + int.Parse(ds1Map[4..6]) * 10000;
        var areas = Ds1Source.LoadParam(Program.DefaultDsrRoot, "GameAreaParam");
        var list = new List<Placed>();
        foreach (var chr in chrs)
        {
            var variants = chr.Variants.ToDictionary(v => v.Ds1Npc);
            int n = 0;
            foreach (var e in msb.Parts.Enemies.Where(e => e.ModelName == chr.Ds1Chr))
            {
                bool inGroup = onlyGroup == null || (e.EntityID - mapBase) / 100 == onlyGroup;
                if (!inGroup || !variants.TryGetValue(e.NPCParamID, out var v)) continue;
                int gen = e.EntityID > 0 ? EntityRules.Generator(e.EntityID) : chr.NewModel * 10 + n;
                n++;
                list.Add(new Placed(e.EntityID, gen, v, e.Position, e.Rotation.Y, e.EntityID > 0 && areas?[e.EntityID] != null));
            }
        }
        var dup = list.GroupBy(p => p.Generator).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new InvalidDataException($"{ds1Map}: two DS1 characters map to generator {dup.Key} ({string.Join(", ", dup.Select(p => p.Entity))})");
        return list;
    }

    /// <param name="onlyGroup">DS1 entity group to place (Asylum: 1 = first visit), or null for every part.</param>
    /// <param name="npcs">Session 8 (track npc): the map's DS1 NPC generators (<see cref="NpcPorter"/>), written into the
    /// same generator params (one EnemyTest.Build per map: a second call would replace the files).</param>
    /// <returns>DS1 character entity → DS2 generator, for the event translator.</returns>
    public static Dictionary<int, int> Build(Pack pack, string dsrRoot, MapBuilder.Options map, IEnumerable<ChrPorter.Options> chrs, int? onlyGroup = 1,
        IReadOnlyList<NpcPorter.Placed>? npcs = null)
    {
        var msb = MSB1.Read(Path.Combine(dsrRoot, "map", "MapStudio", map.Ds1Map + ".msb"));
        var placed = Placements(msb, map.Ds1Map, chrs, onlyGroup);
        var customs = placed.Select(p => new EnemyTest.Custom(1600, p.Generator, p.Variant.EnemyParamId, p.Variant.HighLogic, p.Variant.LowLogic, p.Position, p.Yaw)
            { EventGroup = p.Boss ? EntityRules.BossEventGroup : 0 }).ToList();
        var clash = npcs?.FirstOrDefault(n => placed.Any(p => p.Generator == n.Custom.NewGenerator));
        if (clash != null) throw new InvalidDataException($"{map.Ds1Map}: NPC {clash.Name} and an enemy share generator {clash.Custom.NewGenerator}");
        // session 9 (track npcplace): the enemies' customs carry DS1's MSB position and rotation up to here: rules P1 (DS2
        // yaw = DS1 yaw + 180) and P2 standing (root on our DS2 collision), Ds1Placement.Generator. (Here, after the clash
        // check, so the line survives other tracks' rewrites of the customs construction; the NPCs added below are placed
        // by NpcPorter; the boss track's BossCustom needs the same call: NOTES §5.)
        var probe = FloorProbe.FromPack(pack, map.Ds2Map);
        customs = [.. customs.Select(c => Ds1Placement.Generator(probe, c))];
        if (npcs != null) customs.AddRange(npcs.Select(n => n.Custom));
        foreach (var chr in chrs)
        {
            int count = placed.Count(p => chr.Variants.Contains(p.Variant));
            pack.Note($"{map.Ds2Map}: {count} DS1 {chr.Ds1Chr} enemies placed from the MSB ({(onlyGroup == 1 ? "first visit" : "all")}); generators {string.Join(", ", placed.Where(p => chr.Variants.Contains(p.Variant)).Select(p => $"{p.Entity}→{p.Generator}"))}");
            Console.WriteLine($"  {map.Ds2Map}: {count} DS1 {chr.Ds1Chr} enemies from the MSB");
        }
        EnemyTest.Build(pack, map, [], customs);
        var result = placed.Where(p => p.Entity > 0).ToDictionary(p => p.Entity, p => p.Generator);
        foreach (var n in npcs ?? []) result[n.Entity] = n.Custom.NewGenerator;
        return result;
    }
}
