using DSCollection.Core.Games;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Looks;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>What the player chose in the launcher's character creator.</summary>
/// <param name="Name">1-16 characters (DS3's limit).</param>
/// <param name="ClassId">DS3 class id 0-9 (Ds3Summary.ClassNames: Knight ... Deprived).</param>
/// <param name="Look">Body type and FACE block, or null to keep the starting slot's.</param>
public sealed record NewCharacterSpec(string Name, int ClassId, Ds3Look? Look = null)
{
    public const int MaxNameLength = 16;

    /// <summary>Why the name can't be used, or null.</summary>
    public static string? NameProblem(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Give your character a name.";
        if (name.Trim().Length > MaxNameLength) return $"Names are at most {MaxNameLength} characters.";
        if (name.Any(c => char.IsControl(c))) return "That name has a character the games can't show.";
        return null;
    }
}

/// <summary>Outcome of <see cref="NewCharacterMaker.Make"/>.</summary>
public sealed record NewCharacterMade(bool Ok, int? Slot, string OutputPath, IReadOnlyList<string> Checks, IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings);

/// <summary>
/// Makes a NEW DS3 character in an empty slot of a NEW copy of the Collection's DS3 save, from a just-created starting slot
/// (<see cref="Ds3SlotProvisioner.CaptureFresh"/>). Four steps, each a new file proved and re-read by its own writer:
///  1. provision: the starting slot is cloned into the first never-used slot (<see cref="Ds3SlotProvisioner.Provision"/>);
///  2. class: the class byte and its load-screen copy (<see cref="Ds3ClassWriter"/>);
///  3. name, stats, gear: a character with the class row's stats and gear, planned and written by the unchanged
///     <see cref="Migrator"/> and <see cref="Ds3SaveWriter"/> (the starting slot's Estus, Darksign and other game-bound goods
///     are kept, its own class gear goes);
///  4. look: body type and FACE block (<see cref="LookWriter.WriteDs3"/>).
/// Then the output is checked against the ORIGINAL input: every other character reads exactly as before. The input is never
/// written; the caller backs it up and swaps the file in (<see cref="OneCharacterService.CreateNew"/>).
/// </summary>
public static class NewCharacterMaker
{
    public static NewCharacterMade Make(string inputPath, string outputPath, SlotTemplate fresh, NewCharacterSpec spec, IReadOnlyList<Ds3ClassStart> classes, Migrator migrator, Ds3WriterOptions? writer = null)
    {
        var checks = new List<string>(); var problems = new List<string>(); var warnings = new List<string>();
        int? slot = null;
        NewCharacterMade Done(bool ok) => new(ok, slot, outputPath, checks, problems, warnings.Distinct().ToList());

        if (NewCharacterSpec.NameProblem(spec.Name) is { } np) { problems.Add(np); return Done(false); }
        string name = spec.Name.Trim();
        var cls = classes.FirstOrDefault(c => c.Id == spec.ClassId);
        if (cls == null) { problems.Add($"class {spec.ClassId} is not one of DS3's classes"); return Done(false); }
        if (fresh.Game != Game.Ds3 || fresh.Kind != Ds3SlotProvisioner.KindFresh) { problems.Add($"the starting slot is a {fresh.Game} '{fresh.Kind}' template, not a just-created DS3 character"); return Done(false); }
        if (string.Equals(Path.GetFullPath(inputPath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase)) { problems.Add("output path is the input path; the input is never written"); return Done(false); }

        string inFull = Path.GetFullPath(inputPath), outFull = Path.GetFullPath(outputPath);
        string stem = outFull + $".new-{Guid.NewGuid():N}";
        string t1 = stem + ".1.tmp", t2 = stem + ".2.tmp", t3 = stem + ".3.tmp";
        bool written = false;
        try
        {
            byte[] input0 = ReadShared(inFull);

            // ---- 1. a new slot from the starting slot
            var pr = new Ds3SlotProvisioner().Provision(inFull, t1, fresh);
            checks.AddRange(pr.Checks.Select(c => "provision: " + c));
            if (!pr.Ok) { problems.AddRange(pr.Problems.Select(p => "provision: " + p)); return Done(false); }
            int d = pr.Slot!.Value; slot = d;

            // ---- 2. class
            var cw = Ds3ClassWriter.Write(t1, t2, d, cls.Id, cls.Hp, cls.Stamina);
            checks.AddRange(cw.Checks.Select(c => "class: " + c));
            if (!cw.Ok) { problems.AddRange(cw.Problems.Select(p => "class: " + p)); return Done(false); }

            // ---- 3. name, stats, gear through the migrator and the DS3 writer
            var start = MigrationSaves.Read(Game.Ds3, t2).SingleOrDefault(c => c.Slot == d);
            if (start == null) { problems.Add($"the new slot {d} does not read"); return Done(false); }
            var made = Character(start, name, cls);
            if (!cls.HasGear) warnings.Add($"the game's class rows could not be read, so the new {cls.Name} keeps the starting slot's gear");
            LauncherCharacter master;
            try { master = migrator.Import(made, Game.Ds3, cls.Name); }
            catch (MigrationRefusedException ex) { problems.Add($"the {cls.Name} start does not add up: {ex.Message}"); return Done(false); }
            var (plan, report) = migrator.Plan(master, Game.Ds3, d, start, new MigrationOptions { TargetClass = cls.Name, MakeLastPlayed = true, DiscardUnsyncedTargetChanges = true });
            if (!report.Ok) { problems.AddRange(report.Problems.Select(p => "plan: " + p)); return Done(false); }
            var wr = new Ds3SaveWriter(options: writer).Write(t2, spec.Look == null ? outFull : t3, plan);
            checks.AddRange(wr.Checks.Select(c => "writer: " + c));
            warnings.AddRange(wr.Warnings);
            if (!wr.Ok) { problems.AddRange(wr.Problems.Select(p => "writer: " + p)); return Done(false); }
            written = spec.Look == null;

            // ---- 4. look
            if (spec.Look != null)
            {
                var lw = LookWriter.WriteDs3(t3, outFull, d, spec.Look);
                checks.AddRange(lw.Checks.Select(c => "look: " + c));
                if (!lw.Ok) { problems.AddRange(lw.Problems.Select(p => "look: " + p)); return Done(false); }
                written = true;
            }

            // ---- 5. against the original input
            var fails = FinalCheck(inFull, input0, outFull, d, name, cls, spec.Look);
            if (fails.Count > 0)
            {
                problems.AddRange(fails.Select(f => "final check: " + f));
                problems.Add($"the output did not verify and was {Reject(outFull)}");
                return Done(false);
            }
            checks.Add($"final check: '{name}' {cls.Name} SL {cls.SoulLevel} in slot {d}; every other character reads exactly as before");
            return Done(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException || (written && ex is not OutOfMemoryException))
        {
            problems.Add($"{(written ? "failed after the write" : "nothing written")}: {ex.GetType().Name}: {ex.Message}");
            if (written && File.Exists(outFull)) problems.Add($"the unverified output was {Reject(outFull)}");
            return Done(false);
        }
        finally
        {
            var dir = Path.GetDirectoryName(stem)!;
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, Path.GetFileName(stem) + "*") : [])
                try { File.Delete(f); } catch (IOException) { }
        }
    }

    /// <summary>
    /// The starting slot's character as the chosen class starts: its name, the class row's SL and stats, and the class
    /// row's weapons, armour, rings, spells and ammunition in place of the starting slot's own (its goods stay: Estus,
    /// Ashen Estus, Darksign and the rest are every class's).
    /// </summary>
    public static GameCharacter Character(GameCharacter start, string name, Ds3ClassStart cls)
    {
        var stats = Ds3SaveReader.StatNames.Select((n, i) => new KeyValuePair<string, int>(n, cls.Stats[i])).ToList();
        if (!cls.HasGear) return start with { Name = name, SoulLevel = cls.SoulLevel, Stats = stats };
        static bool Gear(InventoryItem i) => i.Category is ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring or ItemCategory.Spell or ItemCategory.Ammo;
        var goods = start.Inventory.Where(i => !Gear(i)).ToList();
        var extra = cls.Items.Where(i => !Gear(i) && !goods.Any(g => g.Category == i.Category && g.Id == i.Id));
        return start with
        {
            Name = name, SoulLevel = cls.SoulLevel, Stats = stats,
            Inventory = [.. cls.Items.Where(Gear), .. goods, .. extra],
            Equipped = cls.Equipped,
        };
    }

    static List<string> FinalCheck(string input, byte[] input0, string output, int slot, string name, Ds3ClassStart cls, Ds3Look? look)
    {
        var fails = new List<string>();
        if (!ReadShared(input).AsSpan().SequenceEqual(input0)) fails.Add("the input changed while it was being written from");
        var before = MigrationSaves.Read(Game.Ds3, input);
        var after = MigrationSaves.Read(Game.Ds3, output);
        static string Sig(GameCharacter c) => System.Text.Json.JsonSerializer.Serialize(c with { Warnings = [] });
        if (!before.Select(Sig).SequenceEqual(after.Where(c => c.Slot != slot).Select(Sig))) fails.Add("another character reads differently");
        var ch = after.SingleOrDefault(c => c.Slot == slot);
        if (ch == null) { fails.Add($"slot {slot} does not read"); return fails; }
        if (ch.Name != name) fails.Add($"name reads '{ch.Name}', not '{name}'");
        if (ch.SoulLevel != cls.SoulLevel) fails.Add($"SL reads {ch.SoulLevel}, not {cls.SoulLevel}");
        if (!ch.Stats.Select(s => s.Value).SequenceEqual(cls.Stats)) fails.Add($"stats read {string.Join(" ", ch.Stats.Select(s => s.Value))}, not {string.Join(" ", cls.Stats)}");
        if (MigrationSaves.StartingClass(Game.Ds3, output, slot) is not { } c || !string.Equals(c, cls.Name, StringComparison.OrdinalIgnoreCase)) fails.Add($"class does not read as {cls.Name}");
        if (cls.Equipped is { } lo && ch.Equipped is { } e && (e.RightHand[0] != lo.RightHand[0] || e.Chest != lo.Chest)) fails.Add("the class's weapon or armour is not equipped");
        if (look != null && LookWriter.ReadDs3(output, slot) is { } got && !got.SameAs(look)) fails.Add("the look does not read back");
        return fails;
    }

    static byte[] ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Moves an output that did not verify to &lt;output&gt;.rejected, so it is never where the caller expects a result.</summary>
    static string Reject(string path)
    {
        try { File.Move(path, path + ".rejected", overwrite: true); return $"moved to {path}.rejected"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(path); return "deleted"; } catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException) { return $"left in place ({ex.Message})"; }
        }
    }
}
