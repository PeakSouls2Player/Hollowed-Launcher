using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Games;

/// <summary>
/// What the launcher has to ask the player for when a slot cannot be provisioned. The text of each case is in
/// <see cref="ProvisionResult.AskUser"/>; docs/research/provision.md, "What the launcher asks".
/// </summary>
public enum ProvisionAsk
{
    /// <summary>Nothing to ask: the slot was provisioned.</summary>
    None,
    /// <summary>No template is stored, but a usable fresh slot exists in the player's save: confirm it once as the starting point.</summary>
    ConfirmTemplate,
    /// <summary>No template and no fresh slot anywhere: the player creates one throwaway character in that game once.</summary>
    CreateFreshCharacter,
    /// <summary>Every slot of the save holds a character (or a deleted one that is never overwritten): free one in the game's load menu.</summary>
    FreeSlot,
    /// <summary>The save file does not exist or does not read: start the game once to its title screen.</summary>
    StartGameOnce,
    /// <summary>DS3 is the home game: the player creates the one character there himself.</summary>
    CreateCharacterInDs3,
    /// <summary>The stored template does not fit this save (other game version or size, damaged file): capture a new one.</summary>
    ReplaceTemplate,
}

/// <summary>
/// One slot's starting state as the game's reader sees it: the "world state" a provisioned slot starts with. Every value
/// comes from the game's own reader (or a fixed header field the provisioner names), never from a guess.
/// </summary>
public sealed record SlotWorldState
{
    public required string Name { get; init; }
    public string? ClassName { get; init; }
    public int SoulLevel { get; init; }
    /// <summary>Native stats in the reader's order (StatTranslator.StatNames).</summary>
    public IReadOnlyList<int> Stats { get; init; } = [];
    public long Souls { get; init; }
    public int? PlayTimeSeconds { get; init; }
    public int? Deaths { get; init; }
    public int? NewGamePlus { get; init; }
    /// <summary>Map the slot is saved in, as the game's map id (DSR entry header +0x08, DS2 Data List record, DS3 header byte).</summary>
    public string? Map { get; init; }
    public IReadOnlyList<string> BossesDefeated { get; init; } = [];
    /// <summary>Lit bonfires as the reader lists them (DSR: not read, always empty).</summary>
    public IReadOnlyList<int> BonfiresLit { get; init; } = [];
    /// <summary>Held and stored items as "Category:id:quantity:upgrade:infusion", sorted (the comparison key of the checks).</summary>
    public IReadOnlyList<string> Inventory { get; init; } = [];
    /// <summary>The reader's warnings for this slot (a provisioned slot must not add any).</summary>
    public IReadOnlyList<string> ReaderWarnings { get; init; } = [];
    /// <summary>Other facts the provisioner read (event flag count, position, gift...), one line each.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public static SlotWorldState From(GameCharacter c, string? className, string? map, IEnumerable<string>? notes = null) => new()
    {
        Name = c.Name,
        ClassName = className,
        SoulLevel = c.SoulLevel,
        Stats = c.Stats.Select(s => s.Value).ToArray(),
        Souls = c.Souls,
        PlayTimeSeconds = c.PlayTimeSeconds,
        Deaths = c.Deaths,
        NewGamePlus = c.NewGamePlus,
        Map = map,
        BossesDefeated = c.BossesDefeated.ToArray(),
        BonfiresLit = c.BonfiresLit.ToArray(),
        Inventory = InventorySignature(c),
        ReaderWarnings = c.Warnings.ToArray(),
        Notes = notes?.ToArray() ?? [],
    };

    public static IReadOnlyList<string> InventorySignature(GameCharacter c) =>
        c.Inventory.Select(i => $"{i.Category}:{i.Id}:{i.Quantity}:{i.Upgrade}:{(string.IsNullOrEmpty(i.Infusion) || i.Infusion == "Normal" ? "" : i.Infusion)}{(i.InStorage ? ":box" : "")}")
            .Order(StringComparer.Ordinal).ToArray();

    /// <summary>The differences between two states, ignoring the fields named in <paramref name="ignore"/> ("PlayTimeSeconds", ...).</summary>
    public IReadOnlyList<string> DiffersFrom(SlotWorldState other, params string[] ignore)
    {
        var d = new List<string>();
        void Eq<T>(string what, T a, T b) { if (!ignore.Contains(what) && !EqualityComparer<T>.Default.Equals(a, b)) d.Add($"{what}: {a} vs {b}"); }
        Eq(nameof(Name), Name, other.Name);
        Eq(nameof(SoulLevel), SoulLevel, other.SoulLevel);
        Eq(nameof(Stats), string.Join(" ", Stats), string.Join(" ", other.Stats));
        Eq(nameof(Souls), Souls, other.Souls);
        Eq(nameof(PlayTimeSeconds), PlayTimeSeconds, other.PlayTimeSeconds);
        Eq(nameof(Deaths), Deaths, other.Deaths);
        Eq(nameof(NewGamePlus), NewGamePlus, other.NewGamePlus);
        Eq(nameof(BossesDefeated), string.Join(",", BossesDefeated), string.Join(",", other.BossesDefeated));
        Eq(nameof(BonfiresLit), string.Join(",", BonfiresLit), string.Join(",", other.BonfiresLit));
        if (!ignore.Contains(nameof(Inventory)) && !Inventory.SequenceEqual(other.Inventory))
            d.Add($"{nameof(Inventory)}: {Inventory.Count} vs {other.Inventory.Count} entries, first difference " +
                  $"{Inventory.Except(other.Inventory).Concat(other.Inventory.Except(Inventory)).FirstOrDefault()}");
        return d;
    }

    public override string ToString() =>
        $"{Name} ({ClassName ?? "?"}) SL {SoulLevel}, souls {Souls}, play {(PlayTimeSeconds is int t ? TimeSpan.FromSeconds(t).ToString() : "?")}, " +
        $"deaths {Deaths?.ToString() ?? "?"}, NG+ {NewGamePlus?.ToString() ?? "?"}, map {Map ?? "?"}, bosses {BossesDefeated.Count}, bonfires {BonfiresLit.Count}, items {Inventory.Count}";
}

/// <summary>
/// A slot captured once from a save the game itself wrote, kept by the launcher (never in the repo: it is save data) and
/// cloned into an empty slot by a game's <see cref="ISlotProvisioner"/>. DSR: the character entry + its 400-byte load-menu
/// record. DS2: character entry + world entry + both 0x1F0-byte Data List records. DS3: the slot entry + its 554-byte
/// load-screen entry + the source account's SteamID64 (a DS3 "template" is a copy of a character, for recovery only).
/// Part names and evidence: docs/research/provision.md.
/// </summary>
public sealed record SlotTemplate
{
    public const string FormatName = "dscollection-slot-template";
    public const int CurrentFormatVersion = 1;

    public string Format { get; init; } = FormatName;
    public int FormatVersion { get; init; } = CurrentFormatVersion;
    public required Game Game { get; init; }
    /// <summary>"fresh" (a just-created character, the DSR/DS2 starting point) or "copy" (DS3: any character, to restore it).</summary>
    public required string Kind { get; init; }
    public required string SourceFileName { get; init; }
    /// <summary>SHA-256 of the whole source save when the template was captured.</summary>
    public required string SourceSha256 { get; init; }
    /// <summary>The source slot in the reader's numbering (DSR/DS2 1-10, DS3 0-9).</summary>
    public required int SourceSlot { get; init; }
    public required DateTimeOffset CapturedUtc { get; init; }
    /// <summary>What the source slot read as at capture; a provisioned slot must read the same (except the fields the provisioner resets).</summary>
    public required SlotWorldState Character { get; init; }
    /// <summary>Decrypted bytes per part (length prefix and padding included for whole entries).</summary>
    public required IReadOnlyDictionary<string, byte[]> Parts { get; init; }
    /// <summary>SHA-256 (hex) of each part, checked by <see cref="Load"/> and by the provisioners.</summary>
    public required IReadOnlyDictionary<string, string> PartSha256 { get; init; }
    /// <summary>DS3 only: the SteamID64 of the source save (USER_DATA010 +0x8), which the slot carries at u32[+0x58] + 0x6F.</summary>
    public ulong? SteamId { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The launcher's suggested folder: %LOCALAPPDATA%\DSCollection\templates\&lt;game&gt;\ (beside character.json; never a game save folder).</summary>
    public static string DefaultDirectory(Game game) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSCollection", "templates", game.ToString().ToLowerInvariant());

    /// <summary>The suggested file: <see cref="DefaultDirectory"/>\slot-template.json.</summary>
    public static string DefaultPath(Game game) => Path.Combine(DefaultDirectory(game), "slot-template.json");

    public static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Writes the template as JSON (parts as base64). Refuses to replace an existing file unless <paramref name="overwrite"/>.</summary>
    public void Save(string path, bool overwrite = false)
    {
        Validate();
        string full = Path.GetFullPath(path);
        if (File.Exists(full) && !overwrite) throw new IOException($"{full} exists; pass overwrite to replace it");
        if (string.Equals(Path.GetExtension(full), ".sl2", StringComparison.OrdinalIgnoreCase)) throw new IOException("a template is never written as a .sl2");
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = full + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, full, overwrite: true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
    }

    /// <summary>Reads a template written by <see cref="Save"/>. Throws InvalidDataException when the format or a part hash does not match.</summary>
    public static SlotTemplate Load(string path)
    {
        SlotTemplate? t;
        try { t = JsonSerializer.Deserialize<SlotTemplate>(File.ReadAllText(path), Json); }
        catch (JsonException ex) { throw new InvalidDataException($"{path}: not a slot template ({ex.Message})", ex); }
        if (t == null) throw new InvalidDataException($"{path}: empty template");
        t.Validate();
        return t;
    }

    /// <summary>Format, version and every part hash. Throws InvalidDataException.</summary>
    public void Validate()
    {
        if (Format != FormatName) throw new InvalidDataException($"template format '{Format}', expected '{FormatName}'");
        if (FormatVersion != CurrentFormatVersion) throw new InvalidDataException($"template format version {FormatVersion}, this build reads {CurrentFormatVersion}");
        if (Parts == null || PartSha256 == null || Parts.Count == 0) throw new InvalidDataException("template has no parts");
        foreach (var (name, bytes) in Parts)
        {
            if (!PartSha256.TryGetValue(name, out var want)) throw new InvalidDataException($"template part {name} has no hash");
            if (!string.Equals(Sha(bytes), want, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"template part {name} does not match its SHA-256 (damaged or edited)");
        }
        if (PartSha256.Keys.Except(Parts.Keys).FirstOrDefault() is { } missing) throw new InvalidDataException($"template part {missing} is missing");
    }

    /// <summary>A short, stable name of this template for logs and sync records, e.g. "dsr-fresh HAVAL 11 s, DRAKS0005.sl2 slot 5, 3f2a…".</summary>
    [JsonIgnore]
    public string Id => $"{Game.ToString().ToLowerInvariant()}-{Kind} {Character.Name} {Character.PlayTimeSeconds?.ToString() ?? "?"} s, {SourceFileName} slot {SourceSlot}, " +
                        Sha(System.Text.Encoding.ASCII.GetBytes(string.Join(",", PartSha256.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value))))[..12].ToLowerInvariant();

    /// <summary>The part, or an InvalidDataException naming it.</summary>
    public byte[] Part(string name) => Parts.TryGetValue(name, out var b) ? b : throw new InvalidDataException($"template has no part '{name}'");

    internal static Dictionary<string, string> Hashes(IReadOnlyDictionary<string, byte[]> parts) => parts.ToDictionary(kv => kv.Key, kv => Sha(kv.Value));
}

/// <summary>Raised by <see cref="ISlotProvisioner.Capture"/> when a slot cannot serve as a template; the message says why.</summary>
public sealed class TemplateRefusedException(string message) : Exception(message);

/// <summary>One occupied slot of a save judged as a template source.</summary>
public sealed record TemplateCandidate(int Slot, string Name, bool Usable, IReadOnlyList<string> Reasons, SlotWorldState? State)
{
    public override string ToString() => $"slot {Slot} '{Name}': {(Usable ? "usable" : "not usable")}{(Reasons.Count > 0 ? " (" + string.Join("; ", Reasons) + ")" : "")}";
}

/// <summary>Outcome of <see cref="ISlotProvisioner.Provision"/>: like a writer's <c>WriteResult</c>, plus what to ask the player.</summary>
public sealed record ProvisionResult
{
    public required bool Ok { get; init; }
    public required Game Game { get; init; }
    public required string OutputPath { get; init; }
    /// <summary>The slot provisioned (reader numbering), or the one that was asked for.</summary>
    public int? Slot { get; init; }
    public IReadOnlyList<string> ChangedEntries { get; init; } = [];
    public IReadOnlyList<string> Checks { get; init; } = [];
    public IReadOnlyList<string> Problems { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    /// <summary>What the launcher should ask the player when <see cref="Ok"/> is false (None when the refusal needs no player action).</summary>
    public ProvisionAsk Ask { get; init; }
    /// <summary>The exact sentence for the player.</summary>
    public string? AskUser { get; init; }
    /// <summary><see cref="SlotTemplate.Id"/> of the template the slot was made from (null when nothing was provisioned).</summary>
    public string? TemplateId { get; init; }
    /// <summary>What the new slot starts with, read back from the output.</summary>
    public SlotWorldState? StartsWith { get; init; }
    /// <summary>
    /// True when the title screen's Continue already points at the new slot or the game's writer can make it do so
    /// (<c>WritePlan.MakeLastPlayed</c>). DSR: only when the new slot is the next one after the last character (provision-dsr.md E6).
    /// </summary>
    public bool ContinueReady { get; init; }
}

/// <summary>
/// Creates a character in an EMPTY slot of a new copy of a save by cloning a template slot the game itself wrote, so that
/// the game's <c>ISaveWriter</c> can then write the master over it as over any throwaway character. Never writes its input;
/// never touches another slot. One implementation per game: <see cref="DsrSlotProvisioner"/>, <see cref="Ds2SlotProvisioner"/>,
/// <see cref="Ds3SlotProvisioner"/>.
/// </summary>
public interface ISlotProvisioner
{
    Game Game { get; }

    /// <summary>Every occupied slot of the save, judged as a template source (fresh-character rules per game). Read-only.</summary>
    IReadOnlyList<TemplateCandidate> FindTemplates(string savePath);

    /// <summary>Captures slot <paramref name="slot"/> as a template. Throws <see cref="TemplateRefusedException"/> when it does not qualify.</summary>
    SlotTemplate Capture(string savePath, int slot);

    /// <summary>The empty slots of the save the provisioner may fill, in the order it would choose them.</summary>
    IReadOnlyList<int> EmptySlots(string savePath);

    /// <summary>
    /// Clones <paramref name="template"/> into <paramref name="slot"/> (or the slot the provisioner chooses) of a new file at
    /// <paramref name="outputPath"/>. A null template returns Ok = false with <see cref="ProvisionResult.Ask"/> set.
    /// </summary>
    ProvisionResult Provision(string inputPath, string outputPath, SlotTemplate? template, int? slot = null);
}

/// <summary>The provisioner of each game.</summary>
public static class SlotProvisioners
{
    public static ISlotProvisioner For(Game game) => game switch
    {
        Game.Dsr => new DsrSlotProvisioner(),
        Game.Ds2 => new Ds2SlotProvisioner(),
        Game.Ds3 => new Ds3SlotProvisioner(),
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };

    /// <summary>Added to every provisioned slot's warnings (Michael, 2026-10-30).</summary>
    public const string OnlineRule =
        "the new slot is launcher-written (modded): play it offline or on the private server / Seamless Co-op path only, never on FromSoftware's servers";

    /// <summary>The player-facing sentences, one per <see cref="ProvisionAsk"/> case and game.</summary>
    public static string AskText(ProvisionAsk ask, Game game, string? savePath = null, TemplateCandidate? candidate = null)
    {
        string g = game switch { Game.Dsr => "Dark Souls Remastered", Game.Ds2 => "Dark Souls II: Scholar of the First Sin", _ => "Dark Souls III" };
        string file = savePath != null ? Path.GetFileName(savePath) : game switch { Game.Dsr => "DRAKS0005.sl2", Game.Ds2 => "DS2SOFS0000.sl2", _ => "DS30000.sl2" };
        return ask switch
        {
            ProvisionAsk.None => "",
            ProvisionAsk.ConfirmTemplate => candidate == null ? $"Use a fresh {g} character as the starting point for your {g} copy?" :
                $"Use {g} slot {candidate.Slot} '{candidate.Name}' ({candidate.State?.ClassName ?? "?"}, {Played(candidate.State)} played, {candidate.State?.BossesDefeated.Count ?? 0} bosses) " +
                $"as the starting point for your {g} copy? It stays as it is. Your character gets a new slot of its own that starts with that slot's world" +
                $"{(game == Game.Ds2 ? $" ({candidate.State?.BonfiresLit.Count ?? 0} bonfire(s) lit)" : "")}.",
            ProvisionAsk.CreateFreshCharacter => game switch
            {
                Game.Dsr => "Start Dark Souls Remastered offline, choose New Game, create any character (any class and name), and quit to the title " +
                            "as soon as you can move in the Undead Asylum cell. The launcher copies that fresh character once as the starting point " +
                            "for your DSR copy. You never need to play it.",
                Game.Ds2 => "Start Dark Souls II offline, choose New Game, walk to the crones' hut in Things Betwixt and finish character creation " +
                            "(any name; Deprived fits every character best), then rest at the first bonfire and quit. The launcher copies that fresh " +
                            "character once as the starting point for your DS2 copy. You never need to play it.",
                _ => "Create your character in Dark Souls III first: the launcher copies it into the other games.",
            },
            // DS3 keeps a deleted character's data and the provisioner never overwrites it (provision-ds3.md), so deleting
            // one in the load menu does not free a slot for a restore.
            ProvisionAsk.FreeSlot => game == Game.Ds3
                ? $"All 10 character slots of {file} are in use or still hold a deleted character, which the launcher never overwrites. Restore into another {g} save file."
                : $"All 10 character slots of {file} are in use. Delete one character you no longer need in {g}'s load menu, then start again.",
            ProvisionAsk.StartGameOnce => $"{file} was not found or does not read. Start {g} once (offline) until its title screen shows, quit, then start again.",
            ProvisionAsk.CreateCharacterInDs3 => "Create your character in Dark Souls III first (New Game in DS3). The launcher then keeps the DSR and DS2 copies of it for you.",
            ProvisionAsk.ReplaceTemplate => $"The stored {g} starting point no longer fits {file}. Confirm a fresh {g} character again so the launcher can capture a new one.",
            _ => "",
        };
    }

    static string Played(SlotWorldState? s) => s?.PlayTimeSeconds is int t ? TimeSpan.FromSeconds(t).ToString(@"h\:mm\:ss") : "?";
}

/// <summary>
/// The launcher's templates: one per game, captured once from the player's own save and kept in
/// <see cref="SlotTemplate.DefaultDirectory"/> (never in a game folder, never in the repo). <see cref="Provision"/> is the one
/// call the launcher needs before its normal write: stored template, or (when allowed) a fresh slot of the save itself.
/// </summary>
public sealed class SlotTemplateStore(string? root = null)
{
    /// <summary>The folder holding one subfolder per game (default %LOCALAPPDATA%\DSCollection\templates).</summary>
    public string Root { get; } = root ?? Path.GetDirectoryName(SlotTemplate.DefaultDirectory(Game.Dsr))!;

    public string PathFor(Game game) => Path.Combine(Root, game.ToString().ToLowerInvariant(), "slot-template.json");

    /// <summary>The stored template, or null when none is stored. Throws InvalidDataException when the file is damaged or edited.</summary>
    public SlotTemplate? Load(Game game) => File.Exists(PathFor(game)) ? SlotTemplate.Load(PathFor(game)) : null;

    /// <summary>Stores (or replaces) the game's template.</summary>
    public void Store(SlotTemplate template) => template.Save(PathFor(template.Game), overwrite: true);

    /// <summary>
    /// Provisions an empty slot of <paramref name="inputPath"/> into <paramref name="outputPath"/> with the stored template. With
    /// none stored and <paramref name="captureFromSave"/>, the youngest usable fresh slot of the save itself is captured, stored
    /// and used (what the player confirmed once); otherwise the result asks (<see cref="ProvisionAsk.ConfirmTemplate"/> or
    /// <see cref="ProvisionAsk.CreateFreshCharacter"/>). A damaged stored template asks <see cref="ProvisionAsk.ReplaceTemplate"/>.
    /// </summary>
    public ProvisionResult Provision(Game game, string inputPath, string outputPath, bool captureFromSave = false, int? slot = null)
    {
        var prov = SlotProvisioners.For(game);
        SlotTemplate? t;
        try { t = Load(game); }
        catch (InvalidDataException ex)
        {
            return new ProvisionResult
            {
                Ok = false, Game = game, OutputPath = outputPath, Slot = slot, Problems = [$"stored template {PathFor(game)}: {ex.Message}"],
                Ask = ProvisionAsk.ReplaceTemplate, AskUser = SlotProvisioners.AskText(ProvisionAsk.ReplaceTemplate, game, inputPath),
            };
        }
        if (t == null && captureFromSave && game != Game.Ds3 && File.Exists(inputPath))
        {
            ProvisionResult Ask(ProvisionAsk ask, string problem) => new()
            {
                Ok = false, Game = game, OutputPath = outputPath, Slot = slot, Problems = [problem], Ask = ask,
                AskUser = SlotProvisioners.AskText(ask, game, inputPath),
            };
            try
            {
                var cand = prov.FindTemplates(inputPath).FirstOrDefault(c => c.Usable);
                if (cand != null)
                {
                    t = prov.Capture(inputPath, cand.Slot);
                    Store(t);
                }
            }
            // A save that does not read is the provisioner's StartGameOnce case, never an exception for the launcher.
            catch (TemplateRefusedException ex) { return Ask(ProvisionAsk.CreateFreshCharacter, ex.Message); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
            { return Ask(ProvisionAsk.StartGameOnce, $"{inputPath} does not read: {ex.GetType().Name}: {ex.Message}"); }
        }
        return prov.Provision(inputPath, outputPath, t, slot);
    }
}

/// <summary>Helpers shared by the three provisioners.</summary>
internal static class ProvisionIo
{
    /// <summary>Refuses an output that is (or resolves to) the input.</summary>
    public static string? SamePathProblem(string inputPath, string outputPath)
    {
        string a = Path.GetFullPath(inputPath), b = Path.GetFullPath(outputPath);
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return "output path is the input path; a provisioner never writes its input";
        try
        {
            var fa = new FileInfo(a); var fb = new FileInfo(b);
            if (fa.Exists && fb.Exists && (fa.ResolveLinkTarget(true)?.FullName ?? fa.FullName) == (fb.ResolveLinkTarget(true)?.FullName ?? fb.FullName))
                return "output path resolves to the input; a provisioner never writes its input";
        }
        catch (IOException) { }
        return null;
    }

    /// <summary>Writes through a temp file next to the output, then moves it into place.</summary>
    public static void WriteNew(string outputPath, byte[] bytes)
    {
        string full = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = full + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, full, overwrite: true);
        }
        finally
        {
            // A failed write (disk full, access denied) leaves no partial file behind.
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
        }
    }

    /// <summary>Moves a file that failed verification to &lt;output&gt;.rejected (never left at the output path).</summary>
    public static string Reject(string outputPath)
    {
        string full = Path.GetFullPath(outputPath);
        if (!File.Exists(full)) return "not written";
        File.Move(full, full + ".rejected", overwrite: true);
        return $"moved to {full}.rejected";
    }

    /// <summary>Offsets [start, end) of the bytes that differ between two equal-length buffers, merged into runs.</summary>
    public static List<(int Start, int End)> DiffRuns(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var runs = new List<(int, int)>();
        int i = 0;
        while (i < a.Length)
        {
            int k = a[i..].CommonPrefixLength(b[i..]);
            i += k;
            if (i >= a.Length) break;
            int s = i;
            while (i < a.Length && a[i] != b[i]) i++;
            runs.Add((s, i));
        }
        return runs;
    }

    /// <summary>True when every differing byte lies inside one of the allowed ranges.</summary>
    public static bool OnlyInside(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, IReadOnlyList<(int Start, int End)> allowed, out string? first)
    {
        foreach (var (s, e) in DiffRuns(a, b))
            for (int k = s; k < e; k++)
                if (!allowed.Any(r => k >= r.Start && k < r.End)) { first = $"0x{k:X}"; return false; }
        first = null;
        return true;
    }
}
