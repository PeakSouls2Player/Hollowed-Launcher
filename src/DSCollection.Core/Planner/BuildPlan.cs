using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Stats;

namespace DSCollection.Core.Planner;

/// <summary>Equipment slots of a plan. Three per hand, four rings (DS3 has four; DSR shows two of them, DS2 four).</summary>
public enum PlanSlot { R1, R2, R3, L1, L2, L3, Head, Chest, Hands, Legs, Ring1, Ring2, Ring3, Ring4 }

/// <summary>A planned item: its DS3 row, upgrade level (-1 = the weapon's maximum) and DS3 infusion index (0 = none).</summary>
public sealed record PlannedGear(int Ds3Id, int Upgrade = -1, int Infusion = 0);

/// <summary>
/// A build to try before spending souls: launcher points, gear, attuned spells. Plain data; save/load as JSON in
/// %LocalAppData%\DSCollection\plans. Nothing here touches a save.
/// </summary>
public sealed class BuildPlan
{
    public string Name { get; set; } = "New build";
    public LauncherPoints Points { get; set; } = LauncherPoints.Zero;
    public Dictionary<PlanSlot, PlannedGear> Gear { get; set; } = new();
    public List<int> Spells { get; set; } = new();
    /// <summary>Two-hand the right weapon: STR counts 1.5x for its requirements and attack, as in all three games.</summary>
    public bool TwoHand { get; set; }

    public BuildPlan Clone() => new()
    {
        Name = Name, Points = Points, Gear = new Dictionary<PlanSlot, PlannedGear>(Gear), Spells = new List<int>(Spells), TwoHand = TwoHand,
    };

    public static bool IsHand(PlanSlot s) => s <= PlanSlot.L3;
    public static bool IsRing(PlanSlot s) => s >= PlanSlot.Ring1;

    public static GearKind[] KindsFor(PlanSlot s) => s switch
    {
        PlanSlot.Head => [GearKind.Head],
        PlanSlot.Chest => [GearKind.Chest],
        PlanSlot.Hands => [GearKind.Hands],
        PlanSlot.Legs => [GearKind.Legs],
        >= PlanSlot.Ring1 => [GearKind.Ring],
        _ => [GearKind.Weapon, GearKind.Shield, GearKind.Staff, GearKind.Talisman, GearKind.Flame, GearKind.Bow],
    };

    // ---- JSON ----
    sealed record Dto(string Name, int[] Points, Dictionary<string, PlannedGear> Gear, List<int> Spells, bool TwoHand);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public string ToJson() => JsonSerializer.Serialize(
        new Dto(Name, Points.Values.ToArray(), Gear.ToDictionary(k => k.Key.ToString(), k => k.Value), Spells, TwoHand), Json);

    public static BuildPlan FromJson(string json)
    {
        var d = JsonSerializer.Deserialize<Dto>(json, Json) ?? throw new InvalidDataException("empty plan");
        var plan = new BuildPlan { Name = d.Name, Points = new LauncherPoints(d.Points), Spells = d.Spells ?? new(), TwoHand = d.TwoHand };
        foreach (var (k, v) in d.Gear ?? new())
            if (Enum.TryParse<PlanSlot>(k, out var slot)) plan.Gear[slot] = v;
        return plan;
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSCollection", "plans");

    public string Save(string? directory = null)
    {
        directory ??= DefaultDirectory;
        Directory.CreateDirectory(directory);
        string safe = string.Concat(Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        string path = Path.Combine(directory, (safe.Length == 0 ? "build" : safe) + ".json");
        File.WriteAllText(path, ToJson());
        return path;
    }

    /// <summary>The plan being edited, kept between launches (outside the saved-builds folder so it is not listed there).</summary>
    public static string DraftPath =>
        Path.Combine(Path.GetDirectoryName(DefaultDirectory)!, "planner-draft.json");

    public void SaveDraft(string? path = null)
    {
        path ??= DraftPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, ToJson());
    }

    /// <summary>The draft left by the last session, or null when there is none or it cannot be read.</summary>
    public static BuildPlan? LoadDraft(string? path = null)
    {
        path ??= DraftPath;
        if (!File.Exists(path)) return null;
        try { return FromJson(File.ReadAllText(path)); }
        catch (Exception e) when (e is JsonException or InvalidDataException or ArgumentException or IOException) { return null; }
    }

    public static IReadOnlyList<BuildPlan> LoadAll(string? directory = null)
    {
        directory ??= DefaultDirectory;
        if (!Directory.Exists(directory)) return [];
        var list = new List<BuildPlan>();
        foreach (var f in Directory.GetFiles(directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try { list.Add(FromJson(File.ReadAllText(f))); }
            catch (Exception e) when (e is JsonException or InvalidDataException or ArgumentException) { /* skip a broken file */ }
        }
        return list;
    }
}
