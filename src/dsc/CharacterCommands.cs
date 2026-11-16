using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;

namespace DSCollection.Cli;

/// <summary>
/// <c>dsc character</c>: the launcher's one-character flow from the command line, through the same code the launcher runs
/// (<see cref="OneCharacterService"/>, <see cref="SaveWriteStep"/>, <see cref="ReadBackStep"/>; docs/research/one-character.md).
/// It works on the launcher folder (character.json, sync records, backups), %LocalAppData%\DSCollection by default.
///
/// Unlike <c>dsc write</c>, <c>sync --write</c> replaces the game's save IN PLACE, as a launch does: the save is backed up
/// first (backups\&lt;game&gt;\ in the launcher folder), the new file is checked before the replace, and the replace is
/// atomic. Without <c>--write</c> it is a dry run that changes nothing. Saves under data/saves (the repo's reference copies)
/// are never written.
/// </summary>
public static class CharacterCommands
{
    public const string Usage = """
          dsc character create <ds3 Collection save.sl2> [--slot N] [--replace] [--dir D]
          dsc character status [--dir D]
          dsc character sync --game dsr|ds2|ds3 [--save <save.sl2>] [--write] [--discard-target-changes] [--dir D]
          dsc character readback --game dsr|ds2|ds3 [--save <save.sl2>] [--dir D]
          dsc character template --game dsr|ds2 [--save <save.sl2>] [--slot N] [--accept] [--dir D]
          dsc character new --name N --class C [--body a|b] [--face 1-10] [--write] [--replace] [--dir D]
                            [--regulation Data0.bdt] [--save <ds3.sl2> --out <out.sl2>] [--start <save.sl2>:<slot> [--any-start | --store-start]]

          The one character (the launcher's master character), made in DS3 and kept in DSR and DS2 by the launcher.
          create          makes DS3 slot N the character (the save is only read). Without --slot it lists the DS3
                          characters. The save must be DS3's Collection save, the one DS3 Cross Mode plays:
                          BonfireCollection.sl2 (or Ds3Savefile in <dir>\launcher.json); DS30000.sl2 is Classic's and is
                          refused. There is only one character: if one exists, --replace is needed, and the old
                          one is archived under <dir>\backups\replaced\ first
          status          the character and its slot in each game
          sync            writes the character into the game's save now, as a launch does (a game it has no slot in yet
                          gets one from the slot provisioner). Dry run unless --write; with --write the save is replaced
                          in place after a backup and every check. --save is needed until the game has a slot
          readback        reads what was played in the game back into the character, as after a game exits
          template        the starting point the launcher clones a new DSR or DS2 slot from: a fresh character the game
                          itself made in that save (it stays as it is). Without --accept it shows what is stored, or the
                          one question the launcher asks; --accept answers yes (the save is only read) and stores it in
                          <dir>\templates\. --slot picks another fresh character than the one proposed
          new             makes a NEW character in the launcher (no DS3 creator): name, DS3 class (Knight ... Deprived),
                          body type and face template, cloned from a just-created DS3 starting slot. Without --write it
                          is a dry run; --write replaces the Collection save after a backup and makes it the character
                          (--replace when one exists). --save/--out write a NEW file only (tests). --start takes the
                          starting slot from that save and slot instead of the stored one; --any-start skips the
                          just-created check (tests only: the starting slot's world comes along); --store-start keeps
                          the --start slot as the launcher's starting slot (<dir>\templates\ds3\new-character.json) and stops
          --dir D         the launcher folder (default %LocalAppData%\DSCollection, or DSC_DATA_DIR when it is set)

          Play a written character offline, or with Seamless Co-op or the private server: never on FromSoftware's
          servers. Exit codes: 0 ok, 1 usage, 2 file not found, 3 not readable, 4 no such slot, 5 refused.
        """;

    public static int Run(string[] args, TextWriter o, TextWriter e)
    {
        if (args.Length < 2 || args.Skip(1).Any(x => x is "-h" or "--help")) { o.WriteLine("Usage:\n" + Usage); return args.Length < 2 ? ExitCodes.Usage : ExitCodes.Ok; }
        string sub = args[1];
        try
        {
            return sub switch
            {
                "create" => Create(CliArgs.Parse(args, 2, new HashSet<string> { "--slot", "--dir" }, new HashSet<string> { "--replace" }), o),
                "status" => Status(CliArgs.Parse(args, 2, new HashSet<string> { "--dir" }, new HashSet<string>()), o),
                "sync" => Sync(CliArgs.Parse(args, 2, new HashSet<string> { "--game", "--save", "--dir" }, new HashSet<string> { "--write", "--discard-target-changes" }), o),
                "readback" => ReadBack(CliArgs.Parse(args, 2, new HashSet<string> { "--game", "--save", "--dir" }, new HashSet<string>()), o),
                "new" => New(CliArgs.Parse(args, 2, new HashSet<string> { "--name", "--class", "--body", "--face", "--dir", "--regulation", "--save", "--out", "--start" },
                    new HashSet<string> { "--write", "--replace", "--any-start", "--store-start" }), o),
                "template" => Template(CliArgs.Parse(args, 2, new HashSet<string> { "--game", "--save", "--slot", "--dir" }, new HashSet<string> { "--accept" }), o),
                _ => throw new CliException(ExitCodes.Usage, $"unknown subcommand '{sub}'"),
            };
        }
        catch (CliException ex)
        {
            o.Flush();
            e.WriteLine($"dsc character {sub}: {ex.Message}");
            if (ex.ExitCode == ExitCodes.Usage) e.WriteLine("\nUsage:\n" + Usage);
            return ex.ExitCode;
        }
    }

    // No provisioner passed: SlotProvisioners.For(store), Core's provisioners with the templates in <dir>\templates.
    // The DS3 Collection save name comes from <dir>\launcher.json (Ds3Savefile, else BonfireCollection.sl2), the name
    // the launcher's me3 profile plays; read once, since dsc is one command per process (round 6).
    static OneCharacterService Service(CliArgs a)
    {
        var store = new CharacterStore(a.Value("--dir"));
        string? ds3 = SaveWriteStep.CollectionSaveNameFrom(LauncherSettings.Load(Path.Combine(store.Directory, "launcher.json")))(Game.Ds3);
        return new(store) { CollectionSaveName = g => g == Game.Ds3 ? ds3 : null };
    }

    static int New(CliArgs a, TextWriter o)
    {
        string name = a.Required("--name", "the character's name");
        string clsName = a.Required("--class", "a DS3 class");
        var settings = LauncherSettings.Load(Path.Combine(new CharacterStore(a.Value("--dir")).Directory, "launcher.json"));
        string? reg = a.Value("--regulation") ?? settings.ResolveDs3Regulation();
        string? defs = DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3"));
        var classes = Ds3ClassStarts.Load(reg, defs);
        var cls = classes.FirstOrDefault(c => string.Equals(c.Name, clsName, StringComparison.OrdinalIgnoreCase))
            ?? throw new CliException(ExitCodes.Usage, $"unknown DS3 class '{clsName}' ({string.Join(", ", classes.Select(c => c.Name))})");
        o.WriteLine($"Class: {cls.Name}, SL {cls.SoulLevel}, {string.Join(" ", Core.Games.Ds3.Ds3SaveReader.StatNames.Select((n, i) => $"{n} {cls.Stats[i]}"))}");
        o.WriteLine(cls.HasGear ? $"Gear:  {string.Join(", ", cls.Items.Select(i => $"{i.Category} {i.Id}{(i.Quantity > 1 ? $" x{i.Quantity}" : "")}"))}" : "Gear:  (class rows not read: the starting slot's gear is kept)");

        var one = Service(a);
        var svc = new NewCharacterService(one);
        Core.Games.SlotTemplate? start = null;
        if (a.Value("--start") is { } st)
        {
            int colon = st.LastIndexOf(':');
            if (colon < 0 || !int.TryParse(st[(colon + 1)..], out int ss)) throw new CliException(ExitCodes.Usage, "--start is <save.sl2>:<slot 0-9>");
            string sp = ExistingSave(st[..colon])!;
            var prov = new Core.Games.Ds3.Ds3SlotProvisioner();
            try { start = a.Flag("--any-start") ? prov.Capture(sp, ss) with { Kind = Core.Games.Ds3.Ds3SlotProvisioner.KindFresh } : prov.CaptureFresh(sp, ss); }
            catch (Core.Games.TemplateRefusedException ex) { throw new CliException(ExitCodes.Refused, ex.Message); }
        }
        else
        {
            var (t, problem) = svc.FindTemplate(store: a.Flag("--write"));
            start = t ?? throw new CliException(ExitCodes.Refused, problem ?? "no starting slot");
        }
        o.WriteLine($"Start: {start.Id}");
        if (a.Flag("--store-start"))
        {
            if (start.Kind != Core.Games.Ds3.Ds3SlotProvisioner.KindFresh || a.Flag("--any-start")) throw new CliException(ExitCodes.Refused, "only a just-created starting slot is stored (no --any-start)");
            start.Save(svc.TemplatePath, overwrite: true);
            o.WriteLine($"Stored: {svc.TemplatePath}. The launcher's creator makes characters from it now.");
            return ExitCodes.Ok;
        }

        Core.Games.Looks.Ds3Look? look = null;
        if (a.Value("--body") != null || a.Value("--face") != null)
        {
            var baseLook = Core.Games.Looks.Ds3Look.Read(start.Part(Core.Games.Ds3.Ds3SlotProvisioner.PartSlot)).Clone();
            byte body = a.Value("--body") switch { null => baseLook.BodyType, "a" or "A" => (byte)Core.Games.Looks.Ds3Look.TypeA, "b" or "B" => (byte)Core.Games.Looks.Ds3Look.TypeB, var x => throw new CliException(ExitCodes.Usage, $"--body {x}: a or b") };
            baseLook.BodyType = body;
            if (a.Value("--face") is { } fs)
            {
                if (!int.TryParse(fs, out int fi) || fi is < 1 or > 10) throw new CliException(ExitCodes.Usage, "--face is 1-10");
                var cat = DSCollection.Launcher.Model.Looks.LookCatalog.Load(reg, defs, null);
                var rows = cat.Ds3Templates(body);
                if (rows.Count < fi) throw new CliException(ExitCodes.Refused, "the DS3 face templates could not be read (pass --regulation)");
                baseLook.ApplyTemplate(rows[fi - 1]);
            }
            look = baseLook;
        }
        var spec = new NewCharacterSpec(name, cls.Id, look);

        if (a.Value("--out") is { } outPath)
        {
            string save = ExistingSave(a.Value("--save") ?? throw new CliException(ExitCodes.Usage, "--out needs --save"))!;
            if (File.Exists(outPath)) throw new CliException(ExitCodes.Refused, $"{outPath} exists");
            var made = NewCharacterMaker.Make(save, outPath, start, spec, classes, new Core.Migration.Migrator(), Ds3ClassStarts.WriterOptions(reg, defs));
            foreach (var c in made.Checks) o.WriteLine("  ok   " + c);
            foreach (var w in made.Warnings) o.WriteLine("  warn " + w);
            foreach (var p in made.Problems) o.WriteLine("  FAIL " + p);
            o.WriteLine(made.Ok ? $"Written: {outPath}, slot {made.Slot}" : "Nothing written.");
            return made.Ok ? ExitCodes.Ok : ExitCodes.Refused;
        }
        var ready = svc.Readiness();
        o.WriteLine(ready.Ready ? $"Ready: {ready.Save} ({ready.StartingSlot})" : $"Not ready: {ready.Problem}");
        if (!a.Flag("--write")) { o.WriteLine("Dry run: nothing written (add --write)."); return ready.Ready ? ExitCodes.Ok : ExitCodes.Refused; }
        var r = svc.CreateNew(spec, classes, a.Flag("--replace"), Ds3ClassStarts.WriterOptions(reg, defs));
        o.WriteLine(r.Message);
        if (r.Backup != null) o.WriteLine($"Backup: {r.Backup}");
        foreach (var p in r.Made?.Problems ?? []) o.WriteLine("  FAIL " + p);
        return r.Ok ? ExitCodes.Ok : ExitCodes.Refused;
    }

    static Game GameOf(CliArgs a)
    {
        string g = a.Required("--game", "dsr|ds2|ds3");
        return GameNames.Parse(g) ?? throw new CliException(ExitCodes.Usage, $"unknown game '{g}' (use dsr, ds2 or ds3)");
    }

    static string? ExistingSave(string? path)
    {
        if (path == null) return null;
        if (!File.Exists(path)) throw new CliException(ExitCodes.NotFound, $"file not found: {path}");
        return Path.GetFullPath(path);
    }

    static int Create(CliArgs a, TextWriter o)
    {
        if (a.Positional.Count != 1) throw new CliException(ExitCodes.Usage, "give exactly one DS3 save");
        string save = ExistingSave(a.Positional[0])!;
        var svc = Service(a);
        if (a.Int("--slot") is not int slot)
        {
            // Only the Collection save can hold the character (DS30000.sl2 is Classic's): said instead of listing slots that
            // every --slot N would then refuse (polish audit). With --slot, Create says it.
            if (CollectionSave.Problem(Game.Ds3, save, svc.CollectionSaveName) is { } wrongSave)
                throw new CliException(ExitCodes.Refused, $"the character is created from DS3's Collection save only: {wrongSave}. Nothing was listed");
            IReadOnlyList<CharacterSummary> list;
            try { list = svc.Candidates(save); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            { throw new CliException(ExitCodes.CannotOpen, ex.Message); }
            o.WriteLine($"DS3 characters in DS3's Collection save {save} (choose one with --slot N; N is the slot number, load screen position in brackets):");
            foreach (var c in list) o.WriteLine($"  --slot {c.Slot}  [{c.MenuPosition}] {c.Name}, SL {c.SoulLevel}, {c.StartingClass ?? "class ?"}{(c.PlayTime is { } t ? $", {t}" : "")}{(c.Problem != null ? $"  ({c.Problem})" : "")}");
            if (list.Count == 0) o.WriteLine("  (none: create a character in DS3 first)");
            return ExitCodes.Ok;
        }
        var r = svc.Create(save, slot, a.Flag("--replace"));
        o.WriteLine(r.Message);
        if (!r.Ok) return r.Message.Contains("holds no character", StringComparison.Ordinal) ? ExitCodes.NoSuchSlot : ExitCodes.Refused;
        o.WriteLine($"  character file: {svc.Store.Path}");
        if (r.CharacterBackup != null) o.WriteLine($"  previous character.json: {r.CharacterBackup}");
        if (r.ReplacedArchive != null) o.WriteLine($"  archived: {r.ReplacedArchive}");
        return ExitCodes.Ok;
    }

    static int Status(CliArgs a, TextWriter o)
    {
        var svc = Service(a);
        var st = svc.Status();
        o.WriteLine($"Launcher folder: {svc.Store.Directory}");
        o.WriteLine($"State: {st.State}");
        o.WriteLine(st.Summary);
        if (st.Problem != null) o.WriteLine($"Problem: {st.Problem}");
        if (st.Origin is { } org) o.WriteLine($"Created {org.CreatedUtc:yyyy-MM-dd HH:mm} UTC from {GameNames.Short(org.HomeGame)} slot {SaveSlots.MenuPosition(org.HomeGame, org.Slot)} (--slot {org.Slot}) of {org.SavePath}");
        foreach (var g in st.Games) o.WriteLine("  " + g.Line);
        o.WriteLine($"Slot provisioner: {(Core.Migration.ItemCatalog.AllGames.Any(svc.Provisioner.Supports) ? string.Join(", ", Core.Migration.ItemCatalog.AllGames.Where(svc.Provisioner.Supports).Select(GameNames.Short)) : "none connected (a game without a copy cannot get one yet)")}");
        return st.State == OneCharacterState.Broken ? ExitCodes.CannotOpen : ExitCodes.Ok;
    }

    static int Sync(CliArgs a, TextWriter o)
    {
        var game = GameOf(a);
        string? save = ExistingSave(a.Value("--save"));
        bool write = a.Flag("--write");
        var svc = Service(a);
        string? target = save ?? SaveSyncRecord.Load(svc.Store.Directory, game)?.SavePath;
        if (write && target != null && IsReferenceCopy(target))
            throw new CliException(ExitCodes.Refused, $"{target} is one of the repo's reference saves (data/saves), which are never written; copy it elsewhere first");
        var (r, rep) = svc.SyncAsync(game, save, dryRun: !write, discardTargetChanges: a.Flag("--discard-target-changes")).GetAwaiter().GetResult();
        o.WriteLine($"{(r.Ok ? "OK" : "REFUSED")}: {r.Message}");
        if (rep != null) Print(rep, o, svc.Store.Directory);
        if (r.Ok && !write) o.WriteLine("Dry run: nothing was changed. Add --write to replace the save (it is backed up first).");
        return r.Ok ? ExitCodes.Ok : ExitCodes.Refused;
    }

    static int Template(CliArgs a, TextWriter o)
    {
        var game = GameOf(a);
        string? save = ExistingSave(a.Value("--save"));
        var svc = Service(a);
        if (a.Flag("--accept"))
        {
            var (ok, msg) = svc.ConfirmTemplate(game, save, a.Int("--slot"));
            o.WriteLine($"{(ok ? "OK" : "REFUSED")}: {msg}");
            return ok ? ExitCodes.Ok : ExitCodes.Refused;
        }
        if (svc.TemplateStatus(game, save) is not { } st) { o.WriteLine("this launcher's slot provisioner keeps no templates"); return ExitCodes.Refused; }
        o.WriteLine($"Template file: {st.Path}");
        if (st.Ready) { o.WriteLine($"Stored: {st.StoredId}"); return ExitCodes.Ok; }
        if (st.Problem != null) o.WriteLine($"Problem: {st.Problem}");
        if (st.Question is { } q)
        {
            o.WriteLine($"Ask ({q.Ask}): {q.Text}");
            if (q.Ask == Core.Games.ProvisionAsk.ConfirmTemplate) o.WriteLine("Answer yes with --accept.");
        }
        return ExitCodes.Ok;
    }

    static int ReadBack(CliArgs a, TextWriter o)
    {
        var game = GameOf(a);
        var svc = Service(a);
        var (r, rep) = svc.ReadBackAsync(game, ExistingSave(a.Value("--save"))).GetAwaiter().GetResult();
        o.WriteLine($"{(r.Ok ? "OK" : "REFUSED")}: {r.Message}");
        if (rep != null) foreach (var n in rep.Notes) o.WriteLine($"  {n}");
        return r.Ok ? ExitCodes.Ok : ExitCodes.Refused;
    }

    static void Print(SaveWriteReport rep, TextWriter o, string launcherDir)
    {
        foreach (var n in rep.Notes) o.WriteLine($"  note: {n}");
        foreach (var n in rep.Lossy) o.WriteLine($"  lossy: {n}");
        foreach (var n in rep.NeedsInGameCheck) o.WriteLine($"  needs in-game check: {n}");
        foreach (var n in rep.ProvisionChecks) o.WriteLine($"  provisioner: {n}");
        foreach (var n in rep.WriterChecks) o.WriteLine($"  writer: {n}");
        foreach (var n in rep.Warnings) o.WriteLine($"  warning: {n}");
        foreach (var n in rep.Checks) o.WriteLine($"  check: {n}");
        foreach (var n in rep.Problems) o.WriteLine($"  problem: {n}");
        if (rep.ProvisionQuestion is { } q)
            o.WriteLine(q.Ask == Core.Games.ProvisionAsk.ConfirmTemplate
                ? $"  ask: {q.Text} (answer yes with: dsc character template --game {GameNames.Short(rep.Game).ToLowerInvariant()} --accept)"
                : $"  ask: {q.Text}");
        if (rep.BackupPath != null) o.WriteLine($"  backup of the save: {rep.BackupPath}");
        if (rep.Record is { } rec) o.WriteLine($"  sync record: {SaveSyncRecord.PathFor(launcherDir, rec.Game)}");
    }

    static bool IsReferenceCopy(string path)
    {
        string p = Path.GetFullPath(path).Replace('\\', '/');
        return p.Contains("/data/saves/", StringComparison.OrdinalIgnoreCase);
    }
}
