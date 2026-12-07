using System.Numerics;
using SoulsFormats;

namespace BonfireCollection;

/// <summary>
/// DS2 maps that share one DS3 slot (Rules\map-ids.tsv rows with the same target, the first row is the primary).
/// DS2 streams neighbouring maps in seamlessly (MSB2 ConnectCollision parts name the map to load), each map in its
/// own local frame placed by its MapOffset event (Majula has none: it is the origin; the Forest of Fallen Giants sits at
/// (208, 10, -133)). DS3 1.15.2 only loads the few slot IDs its exe lists, so neighbours are merged into the primary's
/// slot instead: everything of member k moves by its offset relative to the primary, and its names move to their own
/// range so they never clash with the primary's:
/// - collision hAA_BBBB -> h(10k + AA)_BBBB, h99 -> h(90 + k) (DS2 uses h00-h09 and h99; k <= 8), navmesh n(k*1000 + mesh);
/// - map piece model mNNNN -> m(k*100000 + NNNN), part names get the suffix _k.
/// </summary>
public static class Ds2Group
{
    static List<(string Map, string Target)>? rows;
    static List<(string Map, string Target)> Rows => rows ??= File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "map-ids.tsv"))
        .Where(l => l.StartsWith("ds2-")).Select(l => l.Split('\t')).Select(c => (c[0][4..], c[1])).ToList();

    /// <summary>The DS2 maps built into a DS3 slot, primary first (index = k).</summary>
    public static List<string> Members(string target) => Rows.Where(r => r.Target == target).Select(r => r.Map).ToList();

    /// <summary>A DS2 map's group: its primary map and its index k in the group.</summary>
    public static (string Primary, int Index) Of(string map)
    {
        var members = Members(MapIds.Target("ds2-" + map));
        return members.Count == 0 ? (map, 0) : (members[0], Math.Max(0, members.IndexOf(map)));
    }

    static readonly Dictionary<string, Vector3> offsets = new();

    /// <summary>The MSB2 MapOffset translation of a DS2 map (zero when it has none).</summary>
    public static Vector3 MapOffset(string map, string data)
    {
        lock (offsets)
            if (!offsets.TryGetValue(map, out var o))
                offsets[map] = o = MSB2.Read(Path.Combine(data, "map", map, map + ".msb")).Events.MapOffsets.FirstOrDefault()?.Translation ?? Vector3.Zero;
        lock (offsets) return offsets[map];
    }

    /// <summary>How far member <paramref name="map"/>'s local coordinates move into its group's frame (the primary's):
    /// for its navmesh (NGP vertices are map-local) and its param placements (GeneratorLocation, EventLocation).</summary>
    public static Vector3 Delta(string map, string data) => MapOffset(map, data) - MapOffset(Of(map).Primary, data);

    static readonly Dictionary<string, bool> world = new();

    /// <summary>
    /// Whether a map's MSB part positions are already in DS2's world frame. The Forest places every collision part at
    /// its MapOffset (208, 10, -133) and its pieces/objects in world coordinates (nav-coll-check: navmesh + offset sits on
    /// collision placed by the MSB alone; Things Betwixt's bonfire (MSB) is 20 m from Milibeth (GeneratorLocation +
    /// offset)), while Grave of Saints leaves its collisions at the origin (local MSB, + offset needed). Test: any
    /// collision part placed away from the origin.
    /// </summary>
    public static bool MsbIsWorld(string map, string data)
    {
        lock (world)
            if (!world.TryGetValue(map, out bool w))
                world[map] = w = MapOffset(map, data) != Vector3.Zero && MSB2.Read(Path.Combine(data, "map", map, map + ".msb")).Parts.Collisions.Any(p => p.Position.Length() > 1e-3f);
        lock (world) return world[map];
    }

    /// <summary>How far a member's MSB part positions (pieces, collisions, objects) move into the group frame.</summary>
    public static Vector3 PartDelta(string map, string data) => MsbIsWorld(map, data) ? -MapOffset(Of(map).Primary, data) : Delta(map, data);

    /// <summary>DS2 collision model name hAA_BBBB of member k, renamed into the group (k = 0 keeps it).</summary>
    /// DS2 uses h00-h09 and h99 (special volumes): member k (1-8) takes h(10k + AA) and h(90 + k).
    public static string Collision(string name, int k) =>
        k == 0 || name.Length < 4 || !int.TryParse(name[1..3], out int aa) ? name : $"{name[0]}{(aa >= 90 ? 90 + k : 10 * k + aa % 10):00}{name[3..]}";

    /// <summary>
    /// DS3 entity ID of a DS2 map object instance (MapObjectInstanceParam ID AABBLLLL = map mAA_BB, local LLLL), the ID
    /// DS2's event presets name objects by: 54kLLLL with k the member (5400000 + 10000k + LLLL; area 54 is unused, so no
    /// clash with the slot's own 53xxxxx entities). -1 for an instance outside the group.
    /// </summary>
    public static int ObjectEntity(int instance, List<string> members)
    {
        if (instance <= 0) return -1;
        int map = instance / 10000;   // 1004
        int k = members.FindIndex(m => int.Parse(m[1..3]) * 100 + int.Parse(m[4..6]) == map);
        return k < 0 ? -1 : 5400000 + 10000 * k + instance % 10000;
    }

    /// <summary>DS3 map piece model number (6 digits) of member k's DS2 model mNNNN.</summary>
    /// DS2 also has suffixed variants (m0650_s, Things Betwixt): the suffix takes the 10000s digit (1-9 from a stable
    /// hash of its text, so every tool numbers it alike without sharing state).
    public static string Model(string ds2Model, int k)
    {
        string n = ds2Model.TrimStart('m', 'M');
        int digits = n.TakeWhile(char.IsDigit).Count();
        int number = int.Parse(n[..Math.Min(4, digits)]);
        string suffix = n[digits..];
        int variant = suffix.Length == 0 ? 0 : 1 + (int)(suffix.Aggregate(17u, (h, ch) => h * 31 + char.ToLowerInvariant(ch)) % 9);
        return (k * 100000 + variant * 10000 + number).ToString("000000");
    }
}
