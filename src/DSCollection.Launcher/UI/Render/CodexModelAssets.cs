using System.Collections.Concurrent;
using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Models;
using DSCollection.Launcher.UI.Shell;

namespace DSCollection.Launcher.UI.Render;

/// <summary>What a Codex wiki page shows in 3D: an item's part, a creature (posed), an NPC in their own gear, or a lord as the Bosses page shows them.</summary>
public abstract record CodexModelSource(Game Game, string Name)
{
    public sealed record Boss(Game Game, string Name, BossEntry Entry) : CodexModelSource(Game, Name);
    public sealed record Item(Game Game, string Name, LoreEntry Entry) : CodexModelSource(Game, Name);
    public sealed record Creature(Game Game, string Name, CodexModelEntry Entry) : CodexModelSource(Game, Name);
    public sealed record Human(Game Game, string Name, CodexModelEntry Entry) : CodexModelSource(Game, Name);
    /// <summary>An armor set's page: a figure wearing its pieces (head, chest, hands, legs; at least two of them).</summary>
    public sealed record ArmorSet(Game Game, string Name, IReadOnlyList<LoreEntry> Pieces) : CodexModelSource(Game, Name);
}

/// <summary>
/// The Codex's 3D models, from the player's own game data as on the Bosses page: weapons, shields, catalysts and armor
/// as their own game draws them (DS3's counterpart only where a DS1 or DS2 item's own part is missing), enemies and
/// NPCs from data/codex/models.tsv through <see cref="BossModels"/>, armoured NPCs in their own game's gear.
/// </summary>
public static class CodexModelAssets
{
    static readonly Lazy<CodexModels> Table = new(() => new CodexModels(DataFiles.FindUp(Path.Combine("data", "codex", "models.tsv"))),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static CodexModels Models => Table.Value;

    static readonly Lazy<CodexPhantoms> PhantomTable = new(() => new CodexPhantoms(DataFiles.FindUp(Path.Combine("data", "codex", "phantoms.tsv"))),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>data/codex/phantoms.tsv: the characters met in game as phantoms, with their glow colours.</summary>
    public static CodexPhantoms Phantoms => PhantomTable.Value;

    /// <summary>
    /// The model a page shows, or null: a lord's page (the Bosses page's model, pose and effects; needs
    /// <paramref name="wiki"/> to match the page to the lord), an item page whose title is one of the game's weapons or
    /// armor pieces, or an enemy, NPC or lesser boss page listed in models.tsv. Category pages ("Axes") name no item and get none.
    /// Call on the main thread.
    /// </summary>
    public static CodexModelSource? Of(WikiPage page, IReadOnlyList<LoreEntry> gameText, WikiLibrary? wiki = null)
    {
        string title = WikiClassifier.BaseTitle(page.Title);
        if (wiki != null && page.Kind is WikiKind.Boss or WikiKind.Npc or WikiKind.Enemy or WikiKind.Other && BossOf(page, wiki) is { } lord)
            return new CodexModelSource.Boss(lord.Game, title, lord.Boss);
        if (page.Kind is WikiKind.Enemy or WikiKind.Npc or WikiKind.Boss or WikiKind.Other && Models.Find(title, page.Game) is { } row)
            return row.Chr != null ? new CodexModelSource.Creature(row.Game, title, row) : new CodexModelSource.Human(row.Game, title, row);
        if (page.Kind is not (WikiKind.Weapon or WikiKind.Armor or WikiKind.Item or WikiKind.Other)) return null;
        string key = CodexModels.Key(title);
        var hits = gameText.Where(e => e.Category is ItemCategory.Weapon or ItemCategory.Armor && CodexModels.Key(e.Name) == key).ToList();
        var hit = hits.FirstOrDefault(e => e.Game == page.Game) ?? (page.Game == null ? hits.OrderBy(e => e.Game == Game.Ds3 ? 0 : 1).FirstOrDefault() : null);
        if (hit != null) return new CodexModelSource.Item(hit.Game, title, hit);
        return page.Kind is WikiKind.Armor or WikiKind.Other && page.Game is { } game && SetPieces(page, game, gameText) is { Count: >= 2 } pieces
            ? new CodexModelSource.ArmorSet(game, title, pieces) : null;
    }

    static readonly System.Text.RegularExpressions.Regex PieceName = new(
        @"\[\[([^\]|#]+)|Armor Piece\d+\s*=\s*([^\n|}]+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// An armor set page's pieces, one per slot: the armor its text names (the fandom wiki's links, the DS2 wiki's
    /// "Armor Piece0 = …" table), else the game's armor named after the set ("Havel's Set": Havel's Helm…; "Set of
    /// Artorias": Helm of Artorias…). Empty for pages that are not about one set (lists, comparisons).
    /// </summary>
    static List<LoreEntry> SetPieces(WikiPage page, Game game, IReadOnlyList<LoreEntry> gameText)
    {
        string title = WikiClassifier.BaseTitle(page.Title);
        bool setOf = title.StartsWith("Set of ", StringComparison.OrdinalIgnoreCase);
        if (!setOf && !title.EndsWith(" Set", StringComparison.OrdinalIgnoreCase)) return [];
        var armor = gameText.Where(e => e.Game == game && e.Category == ItemCategory.Armor).ToList();
        var named = new List<LoreEntry>();
        foreach (System.Text.RegularExpressions.Match m in PieceName.Matches(page.Wikitext))
        {
            string name = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
            string key = CodexModels.Key(System.Text.RegularExpressions.Regex.Replace(name, @"\s*\(.*?\)", ""));
            named.AddRange(armor.Where(e => CodexModels.Key(e.Name) == key));
        }
        string stem = CodexModels.Key(setOf ? title[7..] : title[..^4]);
        if (stem.Length >= 4)
            named.AddRange(armor.Where(e => CodexModels.Key(e.Name) is var k && (setOf ? k.EndsWith(" of " + stem) : k.StartsWith(stem + " "))));
        // One piece per slot, in the order the page names them.
        return named.GroupBy(e => ArmorSlot(game, e.Id)).Where(g => g.Key != null).Select(g => g.First()).ToList();
    }

    /// <summary>An armor item's slot: 0 head, 1 chest, 2 hands, 3 legs (DS2: the id's last digit; DSR, DS3: its thousands).</summary>
    static int? ArmorSlot(Game game, int id) => (game == Game.Ds2 ? id % 10 : id / 1000 % 10) is var s and >= 0 and <= 3 ? s : null;

    /// <summary>The lord whose wiki page this is (as the Bosses page finds it), when the Bosses page has a model for them.</summary>
    static (Game Game, BossEntry Boss)? BossOf(WikiPage page, WikiLibrary wiki)
    {
        foreach (var game in page.Game is { } only ? [only] : new[] { Game.Ds3, Game.Ds2, Game.Dsr })
            foreach (var boss in BossList.For(game))
                if (wiki.FindBoss(boss.Name, game) == page
                    && (BossAssets.Entry(game, boss.Id) is { Models.Count: > 0 } || BossAssets.HumansOf(game, boss.Id).Count > 0))
                    return (game, boss);
        return null;
    }

    // The last few models shown or preloaded (the list's next and previous pages are loaded ahead).
    static readonly RecentLoads<object> Loaded = new(6);

    /// <summary>
    /// A page's model, loaded off the main thread and kept among the last few: an <see cref="ItemModel"/>, a creature's
    /// <see cref="BossModel"/> or an NPC's <see cref="AssembledCharacter"/>. Null when the game data lacks it. Lords load
    /// through the Bosses page (<see cref="BossAssets.LoadAsync"/>): null here.
    /// </summary>
    public static Task<object?> LoadAsync(CodexModelSource source) => source switch
    {
        CodexModelSource.Item item => Loaded.GetOrAdd($"item|{item.Game}|{item.Entry.Category}|{item.Entry.Id}",
            async () => await ItemModelAsync(item.Game, new InventoryItem(item.Entry.Category, item.Entry.Id, 1)).ConfigureAwait(false)),
        CodexModelSource.Creature c => Loaded.GetOrAdd($"chr|{c.Game}|{c.Entry.Chr}|{c.Entry.Pose}", async () => await CreatureAsync(c.Entry).ConfigureAwait(false)),
        CodexModelSource.Human h => Loaded.GetOrAdd($"human|{h.Game}|{h.Entry.CharaInit}|{h.Name}", async () => await HumanAsync(h.Entry, h.Name).ConfigureAwait(false)),
        CodexModelSource.ArmorSet s => Loaded.GetOrAdd($"set|{s.Game}|{s.Name}", async () => await ArmorSetAsync(s).ConfigureAwait(false)),
        _ => Task.FromResult<object?>(null),
    };

    /// <summary>Starts loading a page's model in the background (the next or previous one in a list), so it shows at once when picked.</summary>
    public static void Preload(CodexModelSource source)
    {
        if (source is CodexModelSource.Boss boss) _ = BossAssets.LoadAsync(boss.Game, boss.Entry.Id);
        else _ = LoadAsync(source);
    }

    /// <summary>The stage's starting turn for a creature, radians: its pose's suggested view_yaw (a 3/4 view where the face reads better), else face on.</summary>
    public static float ViewYaw(CodexModelEntry row) =>
        row.Chr is { } chr ? BossAssets.CodexChrs.Value.PoseViewYaw(row.Game, chr) * MathF.PI / 180f : 0f;

    /// <summary>
    /// How large to frame an item, in metres: as if its longest side were between its own and a reference piece's
    /// (a greatsword for weapons, a chest piece for armor), so a dagger stands small on the stage and a greatsword fills it.
    /// </summary>
    public static float FrameAs(ItemCategory category, PartModel part)
    {
        var size = SizeOf(part);
        float length = Math.Max(size.X, Math.Max(size.Y, size.Z));
        float reference = category == ItemCategory.Armor ? 1.0f : 1.6f;
        return Math.Max(length, MathF.Sqrt(length * reference));
    }

    /// <summary>
    /// A shield stood up to face the camera: a plate-shaped part (its thinnest side, grip and boss included, under 0.6
    /// of its middle one, the middle at least 0.45 of its longest; a blade is far narrower) is turned so its longest
    /// side is vertical and its face points at the viewer. Shield parts lie as the hand holds them, so on the stage
    /// they lay flat on their long side.
    /// </summary>
    public static PartModel Upright(PartModel part)
    {
        var size = SizeOf(part);
        float[] s = [size.X, size.Y, size.Z];
        var order = new[] { 0, 1, 2 }.OrderBy(i => s[i]).ToArray(); // thinnest, middle, longest
        if (s[order[0]] > s[order[1]] * 0.6f || s[order[1]] < s[order[2]] * 0.45f) return part;
        // Rows: where each axis goes. Longest -> Y, thinnest -> Z, middle -> X, kept a rotation (no mirror).
        var to = new System.Numerics.Vector3[3];
        to[order[2]] = System.Numerics.Vector3.UnitY;
        to[order[0]] = System.Numerics.Vector3.UnitZ;
        to[order[1]] = System.Numerics.Vector3.UnitX;
        System.Numerics.Matrix4x4 Rows() => new(to[0].X, to[0].Y, to[0].Z, 0, to[1].X, to[1].Y, to[1].Z, 0, to[2].X, to[2].Y, to[2].Z, 0, 0, 0, 0, 1);
        if (Rows().GetDeterminant() < 0) to[order[1]] = -System.Numerics.Vector3.UnitX;
        var m = Rows();
        // Wider end up, as a kite shield is carried: turned half round the facing axis when its bottom is the wider.
        float low = float.MaxValue, high = float.MinValue;
        foreach (var mesh in part.Meshes)
            for (int i = 0; i * 3 + 2 < mesh.Positions.Length; i++)
            {
                float y = System.Numerics.Vector3.Transform(new(mesh.Positions[i * 3], mesh.Positions[i * 3 + 1], mesh.Positions[i * 3 + 2]), m).Y;
                low = Math.Min(low, y); high = Math.Max(high, y);
            }
        float WidthNear(float at)
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (var mesh in part.Meshes)
                for (int i = 0; i * 3 + 2 < mesh.Positions.Length; i++)
                {
                    var p = System.Numerics.Vector3.Transform(new(mesh.Positions[i * 3], mesh.Positions[i * 3 + 1], mesh.Positions[i * 3 + 2]), m);
                    if (Math.Abs(p.Y - at) > (high - low) * 0.1f) continue;
                    min = Math.Min(min, p.X); max = Math.Max(max, p.X);
                }
            return max - min;
        }
        if (WidthNear(low + (high - low) * 0.15f) > WidthNear(high - (high - low) * 0.15f) * 1.15f)
            m *= System.Numerics.Matrix4x4.CreateRotationZ(MathF.PI);
        var meshes = part.Meshes.Select(mesh =>
        {
            var pos = (float[])mesh.Positions.Clone();
            var nrm = (float[])mesh.Normals.Clone();
            var tan = (float[])mesh.Tangents.Clone();
            for (int i = 0; i * 3 + 2 < pos.Length; i++)
            {
                var p = System.Numerics.Vector3.Transform(new(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]), m);
                pos[i * 3] = p.X; pos[i * 3 + 1] = p.Y; pos[i * 3 + 2] = p.Z;
                if (i * 3 + 2 < nrm.Length)
                {
                    var n = System.Numerics.Vector3.TransformNormal(new(nrm[i * 3], nrm[i * 3 + 1], nrm[i * 3 + 2]), m);
                    nrm[i * 3] = n.X; nrm[i * 3 + 1] = n.Y; nrm[i * 3 + 2] = n.Z;
                }
                if (i * 4 + 3 < tan.Length)
                {
                    var t = System.Numerics.Vector3.TransformNormal(new(tan[i * 4], tan[i * 4 + 1], tan[i * 4 + 2]), m);
                    tan[i * 4] = t.X; tan[i * 4 + 1] = t.Y; tan[i * 4 + 2] = t.Z;
                }
            }
            return mesh with { Positions = pos, Normals = nrm, Tangents = tan };
        }).ToList();
        return new PartModel { Name = part.Name, Meshes = meshes, Materials = part.Materials, Textures = part.Textures, NodeNames = part.NodeNames, NodeParents = part.NodeParents };
    }

    /// <summary>An item drawn in 3D: its part, and whether that is its own game's (false: its DS3 counterpart).</summary>
    public sealed record ItemModel(PartModel Part, bool Own);

    /// <summary>Weapons, shields, catalysts and armor have parts; rings, goods and spells never do.</summary>
    public static bool MayHaveModel(ItemCategory category) => category is ItemCategory.Weapon or ItemCategory.Armor;

    /// <summary>
    /// An item as the Codex and the Inventory draw it: its own game's part, the DS3 counterpart only where that is
    /// missing. Off the main thread; null when the player's game data has no part for it.
    /// </summary>
    public static async Task<ItemModel?> ItemModelAsync(Game game, InventoryItem item)
    {
        if (!MayHaveModel(item.Category)) return null;
        var part = await OwnItemAsync(game, item.Category, item.Id).ConfigureAwait(false);
        bool own = part != null || game == Game.Ds3;
        part ??= await CharacterAssets.ItemPartAsync(game, item).ConfigureAwait(false);
        return part == null ? null : new ItemModel(part, own);
    }

    /// <summary>The stage's caption for an item: its length, and when it is drawn as its DS3 counterpart.</summary>
    /// <param name="hint">Ends with "drag to turn" (a showcase stage shows its own hint instead).</param>
    public static string Caption(ItemModel model, bool hint = true)
    {
        var size = SizeOf(model.Part);
        float length = Math.Max(size.X, Math.Max(size.Y, size.Z));
        string body = model.Own ? "" : "  ·  drawn as its Dark Souls III counterpart";
        return $"{length:0.##} m{body}{(hint ? "  ·  drag to turn" : "")}";
    }

    /// <summary>
    /// A DS1 or DS2 item's own part, as its own game draws it: DSR's EquipParam model, DS2's part model number
    /// (<see cref="Ds2Items"/>: the live pack's params, then data/codex/ds2-item-models.tsv). Null for DS3 items and when the game's files lack it.
    /// </summary>
    static async Task<PartModel?> OwnItemAsync(Game game, ItemCategory category, int id)
    {
        if (game == Game.Dsr) return await CharacterAssets.DsrItemPartAsync(category, id).ConfigureAwait(false);
        if (game != Game.Ds2) return null;
        if (await Task.Run(() => Ds2Items.Value.Of(id)).ConfigureAwait(false) is not { } m) return null;
        // A shield's number may also be a weapon's (Loyce Shield's 1290 is a sword's wp_1290): a shield looks in parts\shield first.
        if (m.IsHeld && (m.Slot == Core.Games.Ds2.Ds2ItemModel.Shield || Ds2CharacterAssembler.IsShieldItem(id)))
            return await CharacterAssets.Ds2PartAsync("shield", $"sd_{m.Model:D4}_m").ConfigureAwait(false)
                   ?? await CharacterAssets.Ds2PartAsync("weapon", $"wp_{m.Model:D4}_m").ConfigureAwait(false);
        if (m.IsHeld)
            return await CharacterAssets.Ds2PartAsync("weapon", $"wp_{m.Model:D4}_m").ConfigureAwait(false)
                   ?? await CharacterAssets.Ds2PartAsync("shield", $"sd_{m.Model:D4}_m").ConfigureAwait(false);
        var (folder, prefix) = m.Slot switch { "head" => ("head", "hd"), "chest" => ("body", "bd"), "hands" => ("arm", "am"), _ => ("leg", "lg") };
        return await CharacterAssets.Ds2PartAsync(folder, $"{prefix}_{m.Model:D4}_m").ConfigureAwait(false);
    }

    /// <summary>
    /// DS2 item id to its part model number and armor slot ("-" for weapons, "shield" for shields): the regulations the Inventory reads (the
    /// Collection's live DS2 pack first, so its DS1 and DS3 gear ports draw their own models), then
    /// data/codex/ds2-item-models.tsv (vanilla DS2). Read once, off the main thread.
    /// </summary>
    internal static readonly Lazy<Ds2ItemModels> Ds2Items = new(() => Ds2ItemModels.Read(LauncherSettings.Load().ResolveDs2ItemSources().Regulations,
            DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS2S")), DataFiles.FindUp(Path.Combine("data", "codex", "ds2-item-models.tsv"))),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>data/codex/ds2-npc-gear.tsv: an NpcPlayerStatusParam row's gear as part model numbers.</summary>
    static readonly Lazy<Dictionary<int, HumanFigure>> Ds2Npcs = new(() =>
        Rows(Path.Combine("data", "codex", "ds2-npc-gear.tsv"), "status_id").Where(f => f.Length >= 8 && int.TryParse(f[0], out _))
            .GroupBy(f => int.Parse(f[0])).ToDictionary(g => g.Key, g =>
            {
                var f = g.First();
                static int? Id(string s) => int.TryParse(s.Trim(), out int v) ? v : null;
                return new HumanFigure(f[1], Id(f[2]), Id(f[3]), Id(f[4]), Id(f[5]), Id(f[6]), Id(f[7]), Female: f.Length > 8 && f[8].Trim() == "f", Face: f.Length > 9 ? Id(f[9]) : null);
            }));

    /// <summary>A table's rows split on tabs, without comments or its header (the line starting with <paramref name="header"/>).</summary>
    static IEnumerable<string[]> Rows(string relative, string header) =>
        DataFiles.FindUp(relative) is { } path
            ? File.ReadLines(path).Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith(header)).Select(l => l.Split('\t'))
            : [];

    /// <summary>A creature scaled to the stage's size, with its real size; null when its files are missing.</summary>
    public static Task<BossModel?> CreatureAsync(CodexModelEntry row) => Task.Run(() =>
    {
        try
        {
            return (Seated(row) ?? BossAssets.CodexChrs.Value.LoadModels(row.Game, $"{row.Game}_{row.Chr}", [row.Chr!]))?.ScaledTo(BossAssets.StageSize);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    });

    static readonly Lazy<CodexSeats> SeatTable = new(() => new CodexSeats(DataFiles.FindUp(Path.Combine("data", "codex", "seats.tsv"))),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>data/codex/seats.tsv: the NPCs the game seats on a chair, a throne or a stool (tools/NpcSeats).</summary>
    public static CodexSeats Seats => SeatTable.Value;

    /// <summary>
    /// An NPC the game seats (data/codex/seats.tsv) in their sitting pose on the seat's own model, placed as the map
    /// places it; null when the NPC has no seat or the seat's files are missing (the NPC then stands as before).
    /// </summary>
    static BossModel? Seated(CodexModelEntry row)
    {
        // NPC pages only: an enemy page of the same chr (DSR's Giant, the Giant Blacksmith's c2860) stands as before.
        if (row.Pose != CodexPose.Idle || row.Chr is not { } chr || Seats.ForChr(row.Game, chr) is not { } seat) return null;
        // Sitting on the ground (no seat): the sitting pose alone, the body on the floor.
        if (seat.OnGround) return BossAssets.SeatedChrs.Value.LoadModels(row.Game, $"{row.Game}_{chr}_sitting", [chr]);
        return SeatModel(seat) is { } placed ? BossAssets.SeatedChrs.Value.LoadSeated(row.Game, $"{row.Game}_{chr}_seated", chr, placed) : null;
    }

    /// <summary>The seat's model from the player's own game data, placed in the NPC's root space; null when missing.</summary>
    static PartModel? SeatModel(CodexSeat seat)
    {
        var settings = LauncherSettings.Load();
        var dirs = seat.Game switch
        {
            Game.Ds3 => settings.ResolveDs3DataDirs(),
            Game.Dsr => settings.ResolveDsrDataDirs(),
            _ => settings.ResolveDs2DataDirs(),
        };
        return CodexSeats.LoadModel(seat, dirs) is { } model ? seat.Place(model) : null;
    }

    /// <summary>
    /// A seated armoured human (DS3, DSR): their sitting pose (data/ref/poses/seats, sampled on their own game's body) with the
    /// clip's weapons put down, and the seat as one more part. Null when the human has no seat or its files are missing.
    /// </summary>
    static async Task<AssembledCharacter?> SeatedHumanAsync(CodexModelEntry row, HumanFigure figure)
    {
        if (row.Game == Game.Ds2 || row.CharaInit is not int init || Seats.ForHuman(row.Game, init) is not { } seat) return null;
        if (DataFiles.FindUp(Path.Combine("data", "ref", "poses", "seats", seat.PoseFile)) is not { } table) return null;
        var placed = seat.OnGround ? null : await Task.Run(() => SeatModel(seat)).ConfigureAwait(false);
        if (placed == null && !seat.OnGround) return null;
        using var reader = File.OpenText(table);
        var sampled = Pose.FromTable(seat.PoseFile, reader);
        // DSR's clips are sampled on DSR's own skeleton: they pose DSR's own body as they are (DS3's are carried over by the
        // assembler). Weapons are put down either way.
        var pose = new Pose(seat.PoseFile, [], Pose.Rest.Grips, sampled.Placed) { HidesWeapons = true, HandsFollowGrips = row.Game == Game.Ds3 };
        var body = row.Game == Game.Dsr
            ? await CharacterAssets.AssembleDsrFigureAsync(figure, pose).ConfigureAwait(false)
            : await CharacterAssets.AssembleFiguresAsync(Game.Ds3, [figure], pose).ConfigureAwait(false);
        if (body is not { Parts.Count: > 0 }) return null;
        if (placed == null) return body;
        var seatPart = new PlacedPart("Seat", placed, System.Numerics.Matrix4x4.Identity, Enumerable.Range(0, placed.Meshes.Count).ToList(), placed.Meshes);
        return body with { Parts = [.. body.Parts, seatPart] };
    }

    static readonly ConcurrentDictionary<Game, CharaInitGear?> Gear = new();

    static CharaInitGear? GearOf(Game game) => Gear.GetOrAdd(game, g =>
    {
        var settings = LauncherSettings.Load();
        try
        {
            if (g == Game.Ds3)
                return settings.ResolveDs3Regulation() is { } reg && DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3")) is { } defs
                    ? CharaInitGear.FromDs3Regulation(reg, defs) : null;
            string install = settings.InstallDirOf(Game.Dsr);
            return g == Game.Dsr ? CharaInitGear.FromDsrInstall(Path.Combine(install, "param", "GameParam", "GameParam.parambnd.dcx"),
                Path.Combine(install, "paramdef", "paramdef.paramdefbnd.dcx")) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException) { return null; }
    });

    /// <summary>
    /// An armoured NPC in their own gear, as their own game draws it: DS3's CharaInitParam row on DS3's body, DSR's on
    /// DSR's body with DSR's parts (DS3 counterparts only if DSR's data is missing), DS2's NpcPlayerStatusParam gear
    /// (data/codex/ds2-npc-gear.tsv) with DS2's parts. Off the main thread; null when the row or the 3D data is missing.
    /// </summary>
    public static async Task<AssembledCharacter?> HumanAsync(CodexModelEntry row, string name)
    {
        if (row.CharaInit is not int init) return null;
        if (row.Game == Game.Ds2)
            return Ds2Npcs.Value.TryGetValue(init, out var npc)
                ? await CharacterAssets.AssembleFiguresAsync(Game.Ds2, [npc with { Name = name }]).ConfigureAwait(false) : null;
        var figure = await Task.Run(() => GearOf(row.Game)?.Figure(init, name)).ConfigureAwait(false);
        if (figure == null) return null;
        return await SeatedHumanAsync(row, figure).ConfigureAwait(false) ?? await AssembleAsync(row.Game, figure).ConfigureAwait(false);
    }

    /// <summary>
    /// A figure in an armor set's pieces (no weapons), its own game's parts: DS2's through data/codex/ds2-item-models.tsv,
    /// DSR's and DS3's item ids as they are. Null when no piece has a part.
    /// </summary>
    public static async Task<AssembledCharacter?> ArmorSetAsync(CodexModelSource.ArmorSet set)
    {
        var ds2 = set.Game == Game.Ds2 ? await Task.Run(() => Ds2Items.Value).ConfigureAwait(false) : null;
        int? Piece(int slot)
        {
            var e = set.Pieces.FirstOrDefault(p => ArmorSlot(set.Game, p.Id) == slot);
            if (e == null) return null;
            return ds2 != null ? ds2.Of(e.Id)?.Model : e.Id;
        }
        var figure = new HumanFigure(set.Name, Piece(0), Piece(1), Piece(2), Piece(3), null, null);
        if (set.Game == Game.Ds2) return await CharacterAssets.AssembleFiguresAsync(Game.Ds2, [figure]).ConfigureAwait(false);
        return await AssembleAsync(set.Game, figure).ConfigureAwait(false);
    }

    /// <summary>A DSR or DS3 figure (item ids of its own game) on its own game's body and parts; DSR's falls back to DS3's counterparts.</summary>
    static async Task<AssembledCharacter?> AssembleAsync(Game game, HumanFigure figure)
    {
        if (game == Game.Dsr && await CharacterAssets.AssembleDsrFigureAsync(figure).ConfigureAwait(false) is { Parts.Count: > 0 } own) return own;
        if (game == Game.Dsr)
        {
            int? Ds3(ItemCategory c, int? id) => id is int i
                ? CharacterAssets.PreviewMap.ToDs3(Game.Dsr, c, i, null) ?? CharacterAssets.PreviewMap.ToDs3(Game.Dsr, c, i - i % 1000, null) : null;
            figure = figure with
            {
                Head = Ds3(ItemCategory.Armor, figure.Head), Chest = Ds3(ItemCategory.Armor, figure.Chest), Hands = Ds3(ItemCategory.Armor, figure.Hands),
                Legs = Ds3(ItemCategory.Armor, figure.Legs), Right = Ds3(ItemCategory.Weapon, figure.Right), Left = Ds3(ItemCategory.Weapon, figure.Left),
                // DSR's heads (FC_F_9000) are not DS3 parts: DS3's stock look of their sex instead.
                Look = figure.Female ? Appearance.Default with { Female = true, Beard = 0 } : null,
            };
        }
        return await CharacterAssets.AssembleFiguresAsync(Game.Ds3, [figure]).ConfigureAwait(false);
    }

    /// <summary>A part's size in metres (its bounding box), for the stage's caption.</summary>
    public static System.Numerics.Vector3 SizeOf(PartModel part)
    {
        var min = new System.Numerics.Vector3(float.MaxValue);
        var max = new System.Numerics.Vector3(float.MinValue);
        foreach (var m in part.Meshes)
            for (int i = 0; i + 2 < m.Positions.Length; i += 3)
            {
                var v = new System.Numerics.Vector3(m.Positions[i], m.Positions[i + 1], m.Positions[i + 2]);
                min = System.Numerics.Vector3.Min(min, v);
                max = System.Numerics.Vector3.Max(max, v);
            }
        return min.X > max.X ? default : max - min;
    }
}
