using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Core.Stats;

namespace DSCollection.Cli;

/// <summary>
/// The writing commands: <c>dsc import</c> (a save slot -> a launcher character file), <c>dsc write</c> (a launcher file ->
/// a NEW copy of a target save) and <c>dsc migrate</c> (a save slot -> a NEW copy of another game's save, in one step).
///
/// Safety rules (README.md, "Writing saves"):
///  - no input file is ever written: every output path must differ from every input, and every input's SHA-256 is
///    checked again at the end;
///  - an existing file is never replaced unless --force (this covers &lt;out&gt;.rejected, which a writer would replace);
///  - the writer's own checks and dsc's independent checks (WriteVerifier) are always printed;
///  - --dry-run plans and prints, and writes nothing at all.
/// The updated launcher character after a write is saved NEXT TO the output save (&lt;out&gt;.launcher.json by default),
/// never over the --character input: it describes the output save, so it only becomes true once that save is used.
/// </summary>
public static class MigrateCommands
{
    public const string Usage = """
          dsc import <save.sl2> --slot N --out <launcher.json> [--game G] [--force]
          dsc write <launcher.json> --to <target.sl2> --target-slot M --out <out.sl2> [write options]
          dsc migrate <source.sl2> --slot N --to <target.sl2> --target-slot M --out <out.sl2>
                      [--character <launcher.json>] [write options]

          import          reads one character into a NEW launcher character file (the master character)
          write           writes a launcher character into slot M of a NEW copy of <target.sl2>
          migrate         import + write in one step: slot N of <source.sl2> into slot M of a NEW copy of <target.sl2>.
                          With --character, the launcher file is used instead of a fresh import: slot N of the source
                          must be the slot it is linked to, and what was played there is read back first.

        Write options (write and migrate):
          --dry-run       print the plan and the lossy report; write nothing (--out may then be left out)
          --character-out P   where the updated launcher file goes (default: <out> with .launcher.json instead of .sl2)
          --last-played   mark slot M as the game's last-played slot, so the title screen's Continue loads it
                          (DS3 single source, DS2 inferred; DSR refuses it except where it changes nothing)
          --no-mods       vault items that exist only with Michael's mods (default: allowed, except for a DS3 file
                          named DS30000.sl2, the vanilla game); --mods allows them even there
          --discard-target-changes   write over a linked slot that changed since the launcher last wrote or read it
          --source-game G / --game G   skip detection for the source / target save (dsr, ds2, ds3)
          --force         replace an existing output file (never an input)

          Slot numbers are the ones dsc show prints (DS3 0-9, DSR and DS2 1-10). M must hold a character: the writers
          write into an existing character and never create one. Its own game-bound items (keys, Estus) are kept; its
          shared gear goes to the launcher file's vault as Displaced.

          Exit codes: 0 ok, 1 usage, 2 file not found, 3 not a readable save or launcher file, 4 no character in that
          slot, 5 refused (problems printed; nothing written), 6 output is an input or already exists,
          7 the written file failed dsc's self-check (moved to <out>.rejected).
        """;

    static readonly HashSet<string> WriteValueOptions = ["--to", "--target-slot", "--out", "--character-out", "--game", "--source-game", "--slot", "--character"];
    static readonly HashSet<string> WriteFlags = ["--dry-run", "--last-played", "--no-mods", "--mods", "--discard-target-changes", "--force"];

    public static int Run(string[] args, TextWriter o, TextWriter e)
    {
        if (args.Skip(1).Any(x => x is "-h" or "--help")) { o.WriteLine("Usage:\n" + Usage); return ExitCodes.Ok; }
        try
        {
            return args[0] switch
            {
                "import" => Import(CliArgs.Parse(args, 1, new HashSet<string> { "--slot", "--out", "--game" }, new HashSet<string> { "--force" }), o),
                "write" => Write(CliArgs.Parse(args, 1, WriteValueOptions.Except(["--slot", "--character", "--source-game"]).ToHashSet(), WriteFlags), o, migrate: false),
                "migrate" => Write(CliArgs.Parse(args, 1, WriteValueOptions, WriteFlags), o, migrate: true),
                _ => throw new CliException(ExitCodes.Usage, $"unknown command '{args[0]}'"),
            };
        }
        catch (CliException ex)
        {
            o.Flush();
            e.WriteLine($"dsc {args[0]}: {ex.Message}");
            e.WriteLine("Nothing was written.");
            if (ex.ExitCode == ExitCodes.Usage) e.WriteLine("\nUsage:\n" + Usage);
            return ex.ExitCode;
        }
    }

    // ================================================================== import

    static int Import(CliArgs a, TextWriter o)
    {
        if (a.Positional.Count != 1) throw new CliException(ExitCodes.Usage, a.Positional.Count == 0 ? "no save file given" : $"exactly one save file expected, got {a.Positional.Count}");
        string save = a.Positional[0];
        int slot = a.RequiredInt("--slot");
        string outPath = a.Required("--out", "launcher.json");
        bool force = a.Flag("--force");

        var inputs = new List<(string Label, string Path)> { ("save", save) };
        RequireInputs(inputs);
        CheckOutputs(inputs, [("--out", outPath)], force, sl2Out: null);
        var hashes = HashInputs(inputs);

        var src = OpenSave(save, ParseGame(a.Value("--game"), "--game"));
        var c = Slot(src, slot, "--slot");
        var m = new Migrator();
        string cls = StartingClasses.Of(src.Save, slot).Name
            ?? throw new CliException(ExitCodes.Refused, $"the starting class of {Label(src.Game)} slot {slot} cannot be read; it is the import baseline, so the import is refused");

        o.WriteLine($"Import: {Label(src.Game)} slot {slot} of {save}: {Describe(c, cls)}");
        LauncherCharacter ch;
        try { ch = m.Import(c, src.Game, cls); }
        catch (MigrationRefusedException ex)
        {
            o.WriteLine($"REFUSED: {ex.Message}");
            o.WriteLine("Nothing was written.");
            PrintChecks(o, InputChecks(hashes));
            return ExitCodes.Refused;
        }

        o.WriteLine();
        PrintMaster(o, ch, m.Catalog);

        string json = ch.ToJson();
        SaveJson(outPath, json, force);
        var checks = new List<SelfCheck>();
        checks.AddRange(JsonChecks(outPath, json));
        checks.AddRange(InputChecks(hashes));
        o.WriteLine();
        PrintChecks(o, checks);
        bool ok = checks.All(x => x.Pass);
        o.WriteLine();
        o.WriteLine(ok ? $"Wrote the launcher character file {outPath}" : $"Self-check FAILED for {outPath}");
        return ok ? ExitCodes.Ok : ExitCodes.SelfCheckFailed;
    }

    // ================================================================== write / migrate

    static int Write(CliArgs a, TextWriter o, bool migrate)
    {
        if (a.Positional.Count != 1)
            throw new CliException(ExitCodes.Usage, a.Positional.Count == 0 ? $"no {(migrate ? "source save" : "launcher file")} given" : $"exactly one {(migrate ? "source save" : "launcher file")} expected, got {a.Positional.Count}");
        string first = a.Positional[0];
        string target = a.Required("--to", "target.sl2");
        int targetSlot = a.RequiredInt("--target-slot");
        bool dryRun = a.Flag("--dry-run"), force = a.Flag("--force");
        string? outPath = a.Value("--out");
        if (outPath == null && !dryRun) throw new CliException(ExitCodes.Usage, "--out <out.sl2> is required (only --dry-run may leave it out)");
        if (a.Flag("--mods") && a.Flag("--no-mods")) throw new CliException(ExitCodes.Usage, "--mods and --no-mods exclude each other");
        string? characterIn = migrate ? a.Value("--character") : first;
        string? characterOut = a.Value("--character-out") ?? (outPath != null ? SidecarPath(outPath) : null);
        int? sourceSlot = migrate ? a.RequiredInt("--slot") : null;

        var inputs = new List<(string Label, string Path)>();
        if (migrate) inputs.Add(("source save", first));
        if (characterIn != null) inputs.Add((migrate ? "--character" : "launcher file", characterIn));
        inputs.Add(("--to", target));
        RequireInputs(inputs);
        if (outPath != null)
            CheckOutputs(inputs, characterOut != null ? [("--out", outPath), ("--character-out", characterOut)] : [("--out", outPath)], force, sl2Out: outPath);
        var hashes = HashInputs(inputs);

        var m = new Migrator();
        var checks = new List<SelfCheck>();

        // ---- the target save and slot
        var tgt = OpenSave(target, ParseGame(a.Value("--game"), "--game"));
        var existing = Slot(tgt, targetSlot, "--target-slot");
        string? targetClass = StartingClasses.Of(tgt.Save, targetSlot).Name;

        // ---- the master character
        LauncherCharacter master;
        string origin;
        if (migrate)
        {
            var src = OpenSave(first, ParseGame(a.Value("--source-game"), "--source-game"));
            if (src.Game == tgt.Game)
                throw new CliException(ExitCodes.Refused, $"source and target are both {Label(src.Game)} saves; dsc migrate moves a character between games (a slot's class baseline and link are per game)");
            var c = Slot(src, sourceSlot!.Value, "--slot");
            if (characterIn == null)
            {
                string cls = StartingClasses.Of(src.Save, c.Slot).Name
                    ?? throw new CliException(ExitCodes.Refused, $"the starting class of {Label(src.Game)} slot {c.Slot} cannot be read; it is the import baseline, so the import is refused");
                origin = $"{Label(src.Game)} slot {c.Slot} of {first}: {Describe(c, cls)} (imported now)";
                try { master = m.Import(c, src.Game, cls); }
                catch (MigrationRefusedException ex) { return RefusedBeforePlan(o, origin, $"import refused: {ex.Message}", hashes); }
            }
            else
            {
                var loaded = LoadMaster(characterIn);
                origin = $"launcher file {characterIn} ('{loaded.Name}', revision {loaded.Revision}), read back from {Label(src.Game)} slot {c.Slot} of {first}";
                if (!loaded.Links.TryGetValue(src.Game, out var link))
                    return RefusedBeforePlan(o, origin, $"the launcher file is not linked to {Label(src.Game)}; leave out --character to import slot {c.Slot}, or use dsc write", hashes);
                if (link.Slot != c.Slot)
                    return RefusedBeforePlan(o, origin, $"the launcher file is linked to {Label(src.Game)} slot {link.Slot}, not slot {c.Slot}", hashes);
                var rb = m.ReadBackDetailed(loaded, src.Game, c);
                if (rb.Problems.Count > 0)
                    return RefusedBeforePlan(o, origin, "read-back refused: " + string.Join("; ", rb.Problems), hashes);
                master = rb.Character;
                o.WriteLine($"Read back {Label(src.Game)} slot {c.Slot}: {(rb.Changed ? "changes found" : "no changes since the launcher last wrote or read it")}");
                foreach (var n in rb.Notes) o.WriteLine($"  - {n}");
                o.WriteLine();
            }
        }
        else
        {
            master = LoadMaster(first);
            origin = $"launcher file {first} ('{master.Name}', revision {master.Revision})";
        }

        // ---- plan
        bool allowMods = a.Flag("--mods") || (!a.Flag("--no-mods") && !IsVanillaDs3(tgt.Game, target));
        var options = new MigrationOptions
        {
            TargetClass = targetClass,
            MakeLastPlayed = a.Flag("--last-played"),
            AllowModItems = allowMods,
            DiscardUnsyncedTargetChanges = a.Flag("--discard-target-changes"),
        };
        var (plan, rep) = m.Plan(master, tgt.Game, targetSlot, existing, options);

        o.WriteLine($"From:   {origin}");
        o.WriteLine($"To:     {Label(tgt.Game)} slot {targetSlot} of {target}: {Describe(existing, targetClass)} (this character is written over)");
        o.WriteLine($"Mod items: {(allowMods ? "allowed (Michael's mods are required)" : "vaulted" + (a.Flag("--no-mods") ? " (--no-mods)" : " (DS30000.sl2 is the vanilla DS3 save; --mods overrides)"))}; " +
                    $"last-played: {(plan.MakeLastPlayed ? "mark this slot" : "leave as is")}");
        o.WriteLine();
        PrintPlan(o, master, plan, rep, existing, m.Catalog);

        if (!rep.Ok)
        {
            o.WriteLine();
            o.WriteLine("REFUSED: the plan has problems (listed above). Nothing was written.");
            o.WriteLine();
            PrintChecks(o, InputChecks(hashes));
            return ExitCodes.Refused;
        }
        if (dryRun)
        {
            o.WriteLine();
            o.WriteLine("Dry run: nothing was written. The writer's checks run only on a real write.");
            o.WriteLine();
            PrintChecks(o, InputChecks(hashes));
            return InputChecks(hashes).All(x => x.Pass) ? ExitCodes.Ok : ExitCodes.SelfCheckFailed;
        }

        // ---- write
        ISaveWriter writer = tgt.Game switch
        {
            Game.Dsr => new DsrSaveWriter(options: new DsrWriterOptions { AllowModIds = allowMods }),
            // Mod ids allowed = a Collection save, whose bag (invcap loader) holds the Collection's main-list cap.
            Game.Ds2 => new Ds2SaveWriter(options: new Ds2WriterOptions
            {
                AllowModIds = allowMods,
                MainListCapacity = allowMods ? Ds2WriterOptions.CollectionMainListCapacity : Ds2WriterOptions.VanillaMainListCapacity,
            }),
            _ => new Ds3SaveWriter(options: new Ds3WriterOptions { AllowModIds = allowMods }),
        };
        var before = MigrationSaves.Read(tgt.Game, target);
        var wr = writer.Write(target, outPath!, plan);

        o.WriteLine();
        o.WriteLine($"Writer ({writer.GetType().Name}): {(wr.Ok ? "OK" : "REFUSED")}; changed entries: {(wr.ChangedEntries.Count == 0 ? "none" : string.Join(", ", wr.ChangedEntries))}");
        o.WriteLine($"  Writer self-checks ({wr.Checks.Count}):");
        foreach (var c in wr.Checks) o.WriteLine($"    - {c}");
        if (wr.Warnings.Count > 0)
        {
            o.WriteLine($"  Writer warnings ({wr.Warnings.Count}):");
            foreach (var w in wr.Warnings) o.WriteLine($"    - {w}");
        }
        if (wr.Problems.Count > 0)
        {
            o.WriteLine($"  Writer problems ({wr.Problems.Count}):");
            foreach (var p in wr.Problems) o.WriteLine($"    - {p}");
        }
        if (!wr.Ok)
        {
            o.WriteLine();
            o.WriteLine(File.Exists(outPath + ".rejected")
                ? $"REFUSED: nothing at {outPath}; the writer kept the failed file as {outPath}.rejected for inspection."
                : $"REFUSED: nothing was written at {outPath}.");
            o.WriteLine("The launcher file was not written.");
            o.WriteLine();
            PrintChecks(o, InputChecks(hashes));
            return ExitCodes.Refused;
        }

        // Items the writer left out (DS2: not in the Collection's DS2) stay on the master, in this game's vault.
        if (Migrator.VaultNotWritten(rep, wr) is { Count: > 0 } refused)
        {
            o.WriteLine();
            o.WriteLine($"Refused by the writer ({refused.Count}; kept on the master character, in its {Label(tgt.Game)} vault):");
            foreach (var v in refused) o.WriteLine($"  {v.Key}: {v.Reason}");
        }

        // ---- dsc's own checks
        checks.AddRange(WriteVerifier.Verify(tgt.Game, target, outPath!, plan, wr, before));
        checks.AddRange(InputChecks(hashes));
        bool saveOk = checks.All(x => x.Pass);
        if (saveOk && characterOut != null && rep.Committed != null)
        {
            string json = rep.Committed.ToJson();
            SaveJson(characterOut, json, force);
            checks.AddRange(JsonChecks(characterOut, json));
        }
        o.WriteLine();
        PrintChecks(o, checks);
        o.WriteLine();
        if (!checks.All(x => x.Pass))
        {
            if (!saveOk && File.Exists(outPath))
            {
                File.Move(outPath!, outPath + ".rejected", overwrite: true);
                o.WriteLine($"Self-check FAILED: the output was moved to {outPath}.rejected; the launcher file was not written.");
            }
            else o.WriteLine("Self-check FAILED (see above).");
            return ExitCodes.SelfCheckFailed;
        }
        o.WriteLine($"Wrote {outPath}");
        o.WriteLine($"Wrote {characterOut} (the launcher character as it is in {Path.GetFileName(outPath)}; use it from now on only if you use that save)");
        return ExitCodes.Ok;
    }

    static int RefusedBeforePlan(TextWriter o, string origin, string why, Dictionary<string, (string Label, string Sha)> hashes)
    {
        o.WriteLine($"From:   {origin}");
        o.WriteLine($"REFUSED: {why}");
        o.WriteLine("Nothing was written.");
        o.WriteLine();
        PrintChecks(o, InputChecks(hashes));
        return ExitCodes.Refused;
    }

    // ================================================================== paths and files

    /// <summary>&lt;out&gt;.launcher.json next to the output save.</summary>
    public static string SidecarPath(string outPath) =>
        Path.Combine(Path.GetDirectoryName(outPath) ?? "", Path.GetFileNameWithoutExtension(outPath) + ".launcher.json");

    static bool IsVanillaDs3(Game g, string path) =>
        g == Game.Ds3 && string.Equals(Path.GetFileName(path), "DS30000.sl2", StringComparison.OrdinalIgnoreCase);

    static string Resolve(string p)
    {
        string full = Path.GetFullPath(p);
        try
        {
            var fi = new FileInfo(full);
            return fi.Exists && fi.LinkTarget != null ? (fi.ResolveLinkTarget(true)?.FullName ?? full) : full;
        }
        catch (IOException) { return full; }
    }

    /// <summary>Same file by full path (ignoring case, the stricter choice on Windows) or through a symbolic link.</summary>
    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Resolve(a), Resolve(b), StringComparison.OrdinalIgnoreCase);

    static void RequireInputs(IEnumerable<(string Label, string Path)> inputs)
    {
        foreach (var (label, p) in inputs)
            if (!File.Exists(p)) throw new CliException(ExitCodes.NotFound, $"{label}: file not found: {p}");
    }

    static void CheckOutputs(IReadOnlyList<(string Label, string Path)> inputs, IReadOnlyList<(string Label, string Path)> outputs, bool force, string? sl2Out)
    {
        foreach (var (ol, op) in outputs)
        {
            foreach (var (il, ip) in inputs)
                if (SamePath(op, ip)) throw new CliException(ExitCodes.OutputConflict, $"{ol} {op} is the same file as the {il}; dsc never writes an input");
            if (Directory.Exists(op)) throw new CliException(ExitCodes.OutputConflict, $"{ol} {op} is a folder");
            string? dir = Path.GetDirectoryName(Path.GetFullPath(op));
            if (dir == null || !Directory.Exists(dir)) throw new CliException(ExitCodes.NotFound, $"{ol}: folder {dir} does not exist");
            if (File.Exists(op) && !force) throw new CliException(ExitCodes.OutputConflict, $"{ol} {op} already exists; pass --force to replace it");
        }
        for (int i = 0; i < outputs.Count; i++)
            for (int j = i + 1; j < outputs.Count; j++)
                if (SamePath(outputs[i].Path, outputs[j].Path))
                    throw new CliException(ExitCodes.OutputConflict, $"{outputs[i].Label} and {outputs[j].Label} are the same file ({outputs[i].Path})");
        if (sl2Out != null)
        {
            string rejected = sl2Out + ".rejected";
            foreach (var (il, ip) in inputs)
                if (SamePath(rejected, ip)) throw new CliException(ExitCodes.OutputConflict, $"{rejected} (where a failed write is kept) is the {il}");
            if (File.Exists(rejected) && !force)
                throw new CliException(ExitCodes.OutputConflict, $"{rejected} already exists and a failed write would replace it; move it away or pass --force");
        }
    }

    static Dictionary<string, (string Label, string Sha)> HashInputs(IEnumerable<(string Label, string Path)> inputs)
    {
        var d = new Dictionary<string, (string, string)>();
        foreach (var (label, p) in inputs) d[p] = (label, WriteVerifier.Sha256(p));
        return d;
    }

    static List<SelfCheck> InputChecks(Dictionary<string, (string Label, string Sha)> hashes) =>
        hashes.Select(kv =>
        {
            string now = File.Exists(kv.Key) ? WriteVerifier.Sha256(kv.Key) : "(missing)";
            return new SelfCheck($"{kv.Value.Label} not modified", now == kv.Value.Sha, $"{kv.Key} SHA-256 {kv.Value.Sha[..16]}{(now == kv.Value.Sha ? "" : $" -> {now}")}");
        }).ToList();

    /// <summary>Writes a temp file next to the target, then moves it into place; without --force the move refuses an existing file.</summary>
    static void SaveJson(string path, string json, bool force)
    {
        string tmp = Path.GetFullPath(path) + $".{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, json);
        try { File.Move(tmp, path, overwrite: force); }
        catch (IOException) when (File.Exists(path) && !force)
        {
            File.Delete(tmp);
            throw new CliException(ExitCodes.OutputConflict, $"{path} appeared while dsc was running; not replaced (pass --force)");
        }
    }

    static IEnumerable<SelfCheck> JsonChecks(string path, string json)
    {
        const string name = "launcher file re-read: format, version and structure valid, content identical";
        try
        {
            var back = LauncherCharacter.Load(path);
            bool same = back.ToJson() == json && File.ReadAllText(path) == json;
            return [new(name, same, same ? $"{path} ({back.Inventory.Count} items, revision {back.Revision})" : $"{path} differs from what was written")];
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Text.Json.JsonException)
        {
            return [new(name, false, ex.Message)];
        }
    }

    static LauncherCharacter LoadMaster(string path)
    {
        try { return LauncherCharacter.Load(path); }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            throw new CliException(ExitCodes.CannotOpen, $"{path}: not a usable launcher character file ({ex.Message})");
        }
    }

    static Game? ParseGame(string? v, string option) =>
        v == null ? null : GameNames.Parse(v) ?? throw new CliException(ExitCodes.Usage, $"{option}: unknown game '{v}' (use dsr, ds2 or ds3)");

    sealed record Opened(OpenedSave Save, IReadOnlyList<GameCharacter> Characters)
    {
        public Game Game => Save.Game;
        public string Path => Save.Path;
    }

    /// <summary>The game readers with one set of item-name tables for every save this command opens.</summary>
    static readonly SaveReaders Readers = new();

    /// <summary>Detects the game and reads every character from the decrypted file (Core.Saves); the first slot that cannot be read fails the open.</summary>
    static Opened OpenSave(string path, Game? forced)
    {
        try
        {
            var s = SaveFiles.Detect(path, forced);
            return new Opened(s, Readers.ReadAll(s));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException or EndOfStreamException or InvalidOperationException or NotSupportedException)
        {
            throw new CliException(ExitCodes.CannotOpen, ex.Message);
        }
    }

    static GameCharacter Slot(Opened s, int slot, string option)
    {
        var c = s.Characters.FirstOrDefault(x => x.Slot == slot);
        if (c != null) return c;
        string have = s.Characters.Count == 0 ? "none" : string.Join(", ", s.Characters.Select(x => $"{x.Slot} '{x.Name}'"));
        throw new CliException(ExitCodes.NoSuchSlot, $"{option} {slot}: no character in that slot of {s.Path} ({Label(s.Game)}; occupied slots: {have}). " +
                                                     "The writers write into an existing character and never create one.");
    }

    // ================================================================== printing

    static string Label(Game g) => Program.GameLabel(g);

    static string Describe(GameCharacter c, string? cls) =>
        $"'{c.Name}', {cls ?? "class unknown"} SL {c.SoulLevel}" + (c.PlayTimeSeconds is int t ? $", played {t / 3600}:{t / 60 % 60:00}:{t % 60:00}" : "");

    static string Stats(Game g, IReadOnlyList<int> stats) =>
        string.Join(" ", StatTranslator.StatNames(g).Select((n, i) => $"{n} {stats[i]}"));

    static string Points(LauncherCharacter ch) =>
        string.Join(" ", Enum.GetValues<LauncherStat>().Select(s => $"{LauncherPoints.NameOf(s)} {ch.Points[(int)s]}"));

    static string ItemName(ItemCatalog cat, string key) => cat[key]?.Name ?? key;

    static string Native(NativeState n) =>
        $"{Label(n.Game)} {n.Id}{(n.Level > 0 ? $" +{n.Level}" : "")}{(n.Infusion != null ? " " + n.Infusion : "")}";

    static string MasterItem(LauncherCharacter ch, ItemCatalog cat, int? uid)
    {
        if (uid is not int u) return "-";
        var i = ch.Item(u);
        if (i == null) return $"<uid {u}>";
        return ItemName(cat, i.Key) + (i.Native.Level > 0 ? $" +{i.Native.Level}" : "") + (i.Quantity > 1 ? $" x{i.Quantity}" : "");
    }

    static void PrintMaster(TextWriter o, LauncherCharacter ch, ItemCatalog cat)
    {
        o.WriteLine($"Master character '{ch.Name}' (launcher file format {LauncherCharacter.FormatName} v{ch.FormatVersion}, revision {ch.Revision})");
        o.WriteLine($"  launcher points  {Points(ch)} (level {ch.LauncherPoints.Level})");
        o.WriteLine($"  souls            {ch.Souls}");
        foreach (var (g, l) in ch.Links)
            o.WriteLine($"  linked           {Label(g)} slot {l.Slot}, class {l.ClassName} (baseline SL {l.BaselineSoulLevel}), stats {Stats(g, l.WrittenStats ?? l.BaselineStats)} SL {l.WrittenSoulLevel}");
        o.WriteLine($"  shared items     {ch.Inventory.Count}: " + string.Join(", ", ch.Inventory.GroupBy(i => cat[i.Key]?.Category.ToString() ?? "?").OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToLowerInvariant()}")));
        foreach (var i in ch.Inventory)
            o.WriteLine($"    {ItemName(cat, i.Key)}{(i.Quantity > 1 ? $" x{i.Quantity}" : "")}  [{i.Key}; {Native(i.Native)}]");
        var l0 = ch.Loadout;
        o.WriteLine($"  loadout          R {string.Join(" / ", l0.RightHand.Select(u => MasterItem(ch, cat, u)))}; L {string.Join(" / ", l0.LeftHand.Select(u => MasterItem(ch, cat, u)))}");
        o.WriteLine($"                   head {MasterItem(ch, cat, l0.Head)}, chest {MasterItem(ch, cat, l0.Chest)}, hands {MasterItem(ch, cat, l0.Hands)}, legs {MasterItem(ch, cat, l0.Legs)}");
        o.WriteLine($"                   rings {string.Join(" / ", l0.Rings.Select(u => MasterItem(ch, cat, u)))}");
        foreach (var (g, v) in ch.Vaults)
        {
            o.WriteLine($"  {Label(g)} vault        {v.NativeOnly.Count} game-bound item(s) (keys, Estus, unknown ids: stay in {Label(g)}), {v.Storage.Count} in the storage box (not migrated), {v.Held.Count} held, {v.Displaced.Count} displaced");
            foreach (var n in v.NativeOnly) o.WriteLine($"    {n.Name ?? $"id {n.Id}"}{(n.Quantity > 1 ? $" x{n.Quantity}" : "")}  [{n.Category} {n.Id}; {n.Reason}]");
        }
        foreach (var (g, h) in ch.History)
            foreach (var n in h.LastSyncNotes) o.WriteLine($"  note ({Label(g)})      {n}");
    }

    static void PrintPlan(TextWriter o, LauncherCharacter master, WritePlan plan, MigrationReport rep, GameCharacter existing, ItemCatalog cat)
    {
        var g = plan.Game;
        string PName(PlannedItem p)
        {
            string name = p.CanonicalKey != null ? ItemName(cat, p.CanonicalKey)
                : existing.Inventory.FirstOrDefault(i => !i.InStorage && i.Category == p.Category && i.Id == p.Id)?.Name ?? $"<id {p.Id}>";
            return $"{(p.Infusion != null ? p.Infusion + " " : "")}{name}{(p.Upgrade > 0 ? $" +{p.Upgrade}" : "")}{(p.Quantity != 1 ? $" x{p.Quantity}" : "")}  [{p.Category} {p.Id}]";
        }
        string Slot(int? idx) => idx is int i && plan.Items != null ? PName(plan.Items[i]).Split("  [")[0] : "-";

        o.WriteLine($"Plan for {Label(g)} slot {plan.Slot}:");
        o.WriteLine($"  name     {plan.Name ?? "(kept)"} (was '{existing.Name}')");
        if (plan.Stats != null) o.WriteLine($"  stats    SL {plan.SoulLevel}: {Stats(g, plan.Stats)}");
        o.WriteLine($"           (was SL {existing.SoulLevel}: {Stats(g, StatTranslator.StatsOf(existing))})");
        o.WriteLine($"  souls    {plan.Souls?.ToString() ?? "(kept)"} (was {existing.Souls})");
        if (plan.Items == null) o.WriteLine("  items    (kept: no existing character given)");
        else
        {
            int displacedBefore = master.Vaults.TryGetValue(g, out var vb) ? vb.Displaced.Count : 0;
            int displaced = (rep.Committed?.Vault(g).Displaced.Count ?? displacedBefore) - displacedBefore;
            o.WriteLine($"  items    {plan.Items.Count} held after the write: {rep.Written.Count} from the master, {rep.Kept.Count} of the slot's own kept; " +
                        $"{rep.Vaulted.Count} master item(s) vaulted; {displaced} of the slot's shared item(s) displaced to the vault");
        }
        if (plan.Equipped is { } e)
        {
            o.WriteLine($"  equipped R {string.Join(" / ", e.RightHand.Select(Slot))}; L {string.Join(" / ", e.LeftHand.Select(Slot))}");
            o.WriteLine($"           head {Slot(e.Head)}, chest {Slot(e.Chest)}, hands {Slot(e.Hands)}, legs {Slot(e.Legs)}");
            o.WriteLine($"           rings {string.Join(" / ", e.Rings.Select(Slot))}");
        }

        if (plan.Items != null)
        {
            var fromMaster = rep.Written.Values.ToHashSet();
            o.WriteLine();
            o.WriteLine($"Written from the master ({rep.Written.Count}):");
            foreach (var (_, idx) in rep.Written.OrderBy(kv => kv.Value)) o.WriteLine($"  {PName(plan.Items[idx])}");
            o.WriteLine($"Kept from the slot ({rep.Kept.Count}; game-bound or unknown items stay exactly as they are):");
            foreach (var k in rep.Kept) o.WriteLine($"  {PName(k)}");
            var others = plan.Items.Select((p, i) => (p, i)).Where(x => !fromMaster.Contains(x.i) && !rep.Kept.Contains(x.p)).ToList();
            if (others.Count > 0)
            {
                o.WriteLine($"Other planned entries ({others.Count}):");
                foreach (var (p, _) in others) o.WriteLine($"  {PName(p)}");
            }
            if (rep.Committed != null)
            {
                int before = master.Vaults.TryGetValue(g, out var vb) ? vb.Displaced.Count : 0;
                var disp = rep.Committed.Vault(g).Displaced.Skip(before).ToList();
                if (disp.Count > 0)
                {
                    o.WriteLine($"Displaced ({disp.Count}; the slot's own shared gear, kept in the launcher file's {Label(g)} vault, still in the input save):");
                    foreach (var d in disp) o.WriteLine($"  {d.Name ?? $"id {d.Id}"}{(d.Upgrade > 0 ? $" +{d.Upgrade}" : "")}{(d.Quantity > 1 ? $" x{d.Quantity}" : "")}  [{d.Category} {d.Id}]");
                }
            }
        }

        o.WriteLine();
        o.WriteLine($"Lossy report ({rep.Lossy.Count} step(s), {rep.Vaulted.Count} of them vaulted items; nothing is lost: what is not written stays on the master character, in its {Label(g)} vault):");
        if (rep.Lossy.Count == 0) o.WriteLine("  none");
        foreach (var l in rep.Lossy) o.WriteLine($"  - {Readable(cat, l)}");
        if (rep.NeedsInGameCheck.Count > 0)
        {
            o.WriteLine($"Needs in-game check ({rep.NeedsInGameCheck.Count}):");
            foreach (var n in rep.NeedsInGameCheck) o.WriteLine($"  - {n}");
        }
        if (rep.Notes.Count > 0)
        {
            o.WriteLine($"Notes ({rep.Notes.Count}):");
            foreach (var n in rep.Notes) o.WriteLine($"  - {n}");
        }
        if (rep.Problems.Count > 0)
        {
            o.WriteLine($"Problems ({rep.Problems.Count}):");
            foreach (var p in rep.Problems) o.WriteLine($"  - {p}");
        }
    }

    static string Readable(ItemCatalog cat, LossyStep l) =>
        l.Key == null ? $"{l.Kind}: {l.Detail}" : $"{l.Kind}: {ItemName(cat, l.Key)} [{l.Key}]: {l.Detail}";

    static void PrintChecks(TextWriter o, IReadOnlyList<SelfCheck> checks)
    {
        o.WriteLine($"dsc self-check ({checks.Count(c => c.Pass)} of {checks.Count} pass):");
        foreach (var c in checks) o.WriteLine($"  {c}");
    }
}
