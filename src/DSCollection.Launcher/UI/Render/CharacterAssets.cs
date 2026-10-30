using System.Collections.Concurrent;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// What every 3D view shares: the DS3 part assembler (loaded once, in the background), the preview item map,
/// the equipment rules and the decoded textures. Call <see cref="Configure"/> once at startup.
/// </summary>
public static class CharacterAssets
{
    static Task<Ds3CharacterAssembler?> _assembler = Task.FromResult<Ds3CharacterAssembler?>(null);
    static Lazy<Ds2CharacterAssembler?> _ds2 = new(() => null);
    static Lazy<Ds3CharacterAssembler?> _dsr = new(() => null);
    static Lazy<Ds3CharacterAssembler?> _dsrOwn = new(() => null);
    static bool _configured;

    public static string? Problem { get; private set; } = "3D data not configured.";
    public static PreviewItemMap PreviewMap { get; } = new();
    public static EquipmentRules Rules { get; } = new();
    public static PartMeshes Meshes { get; } = new();

    public static Task<Ds3CharacterAssembler?> Assembler => _assembler;

    /// <summary>
    /// Makes repo-relative data (data/ref, data/bosses) findable. Run from the Godot editor, neither the process's
    /// working directory nor AppContext.BaseDirectory is guaranteed to sit under the repo, so start from the project
    /// folder (res://), which does.
    /// </summary>
    public static void EnsureDataFindable()
    {
        if (DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3")) != null) return;
        string project = Godot.ProjectSettings.GlobalizePath("res://");
        if (Directory.Exists(project)) Directory.SetCurrentDirectory(project);
    }

    public static void Configure(LauncherSettings settings)
    {
        if (_configured) return;
        _configured = true;
        EnsureDataFindable();
        var dirs = settings.ResolveDs3DataDirs();
        var regulation = settings.ResolveDs3Regulation();
        if (dirs.Count == 0 || regulation == null)
        {
            Problem = dirs.Count == 0
                ? "No unpacked DS3 data found (parts\\ and chr\\). Set Ds3DataDirs in launcher.json to show the real model."
                : "No DS3 regulation (Data0.bdt) found. Set Ds3Regulation in launcher.json to show the real model.";
            return;
        }
        _ds2 = new(() =>
        {
            var ds2Dirs = settings.ResolveDs2ModelDirs();
            if (ds2Dirs.Count == 0) return null;
            try { return new Ds2CharacterAssembler(ds2Dirs, new Ds2GearMap(settings.ResolveGearPortOut())) { RestPose = On(Game.Ds2, Pose.Ds3Idle) }; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        });
        _dsr = new(() =>
        {
            // DSR's own parts, skeleton and params from the install (read only), GearPort's converted DS3 gear first.
            string install = settings.InstallDirOf(Game.Dsr);
            string gameParam = Path.Combine(install, "param", "GameParam", "GameParam.parambnd.dcx");
            string paramdefs = Path.Combine(install, "paramdef", "paramdef.paramdefbnd.dcx");
            string gearPort = Path.Combine(settings.ResolveGearPortOut(), "dsr");
            if (!File.Exists(gameParam) || !File.Exists(paramdefs)) return null;
            try
            {
                return new Ds3CharacterAssembler([gearPort, install], new DsrModelTable(gameParam, paramdefs, gearPort))
                {
                    DrawModelZero = true,
                    // DSR's player face is FaceGen-made at run time; FC_M_9000 is its stock full head.
                    BodyParts = ["FC_M_9000", "HR_M_0001"],
                    RestPose = On(Game.Dsr, Pose.Ds3Idle),
                };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
        });
        _dsrOwn = new(() =>
        {
            // DSR's own rows on DSR's own parts (the install only): the Codex's DS1 items and armoured NPCs.
            string install = settings.InstallDirOf(Game.Dsr);
            string gameParam = Path.Combine(install, "param", "GameParam", "GameParam.parambnd.dcx");
            string paramdefs = Path.Combine(install, "paramdef", "paramdef.paramdefbnd.dcx");
            if (!File.Exists(gameParam) || !File.Exists(paramdefs)) return null;
            try
            {
                return new Ds3CharacterAssembler([install], new DsrOwnTable(gameParam, paramdefs))
                {
                    DrawModelZero = true,
                    BodyParts = ["FC_M_9000", "HR_M_0001"],
                    RestPose = On(Game.Dsr, Pose.Ds3Idle),
                };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
        });
        Problem = null;
        _assembler = Task.Run<Ds3CharacterAssembler?>(() =>
        {
            try { return new Ds3CharacterAssembler(dirs, new Ds3ModelTable(regulation)); }
            catch (Exception ex)
            {
                Problem = $"Could not read {Path.GetFileName(regulation)}: {ex.Message}";
                return null;
            }
        });
    }

    static readonly ConcurrentDictionary<(Game, string), Pose> _poses = new();

    /// <summary>
    /// A pose sampled on DS3's skeleton (the idle, the bonfire sit) carried over to DS2's or DSR's body. Hand-made
    /// poses and the DS3 body take the pose as it is; without DS3's skeleton the game's own rest pose stands in.
    /// </summary>
    static Pose On(Game body, Pose pose)
    {
        if (body == Game.Ds3 || pose.Placed.Count == 0) return pose;
        return _poses.GetOrAdd((body, pose.Name), _ =>
        {
            var skeleton = _assembler.Result?.Skeleton;
            if (skeleton == null) return body == Game.Ds2 ? Pose.Ds2Rest : Pose.DsrRest;
            return Pose.Retarget($"{pose.Name}On{body}", pose, skeleton, body == Game.Ds2 ? Pose.Ds2Helpers : Pose.DsrHelpers);
        });
    }

    /// <summary>The DS3 row to draw for an item of <paramref name="game"/>, or null.</summary>
    public static int? Ds3Row(Game game, InventoryItem? item) =>
        item == null ? null : PreviewMap.ToDs3(game, item.Category, item.Id, item.Name);

    /// <summary>
    /// Builds the character wearing a loadout, off the main thread, on <paramref name="body"/>'s body. The gear is
    /// always DS3's (the home game's) so it looks the same everywhere; DS2 and DSR fit it to their own skeleton and put
    /// their stock head on it, and fall back to DS3 when their data is missing. Null when there is no 3D data.
    /// </summary>
    public static async Task<AssembledCharacter?> AssembleAsync(LoadoutDraft draft, Pose? pose = null, Game body = Game.Ds3)
    {
        int? Row(SlotKind kind) => Ds3Row(draft.Game, draft[new EquipSlot(kind, 0)]);
        var ids = (Head: Row(SlotKind.Head), Chest: Row(SlotKind.Chest), Hands: Row(SlotKind.Hands), Legs: Row(SlotKind.Legs),
            Right: Row(SlotKind.RightHand), Left: Row(SlotKind.LeftHand));
        var assembler = await _assembler.ConfigureAwait(false);
        if (assembler == null) return null;
        // The face is the save's own when the loader read one (DS3); otherwise the default look.
        var look = Appearance.Of(draft.Character) ?? Appearance.Default;
        if (body != Game.Ds3 && Fitted(body, assembler) is { } fitted)
            return await Task.Run(() => fitted.Assemble(ids.Head, ids.Chest, ids.Hands, ids.Legs, ids.Right, ids.Left, On(body, pose ?? Pose.Ds3Idle), look))
                .ConfigureAwait(false);
        return await Task.Run(() => assembler.Assemble(ids.Head, ids.Chest, ids.Hands, ids.Legs, ids.Right, ids.Left, pose, look)).ConfigureAwait(false);
    }

    static readonly ConcurrentDictionary<Game, FittedCharacterAssembler?> _fitted = new();

    /// <summary>DS3's gear on DS2's or DSR's skeleton with that game's head; null when that game's data is missing.</summary>
    static FittedCharacterAssembler? Fitted(Game body, Ds3CharacterAssembler home) => _fitted.GetOrAdd(body, _ =>
    {
        if (body == Game.Ds2 && _ds2.Value is { Skeleton: { } s2 } ds2)
            return new FittedCharacterAssembler(home, s2, () => ds2.LoadPart("face", ds2.Face) is { } f ? [f] : []);
        if (body == Game.Dsr && _dsr.Value is { Skeleton: { } sr } dsr)
            return new FittedCharacterAssembler(home, sr, () => dsr.BodyParts.Select(dsr.LoadPart).OfType<PartModel>().ToList());
        return null;
    });

    /// <summary>
    /// Armoured humans in their own gear, side by side (the Bosses page's human lords): DS3 figures on DS3's body,
    /// DS2 figures on DS2's body with DS2's own part models. Off the main thread; null when there is no 3D data.
    /// </summary>
    public static async Task<AssembledCharacter?> AssembleFiguresAsync(Game game, IReadOnlyList<HumanFigure> figures)
    {
        var assembler = await _assembler.ConfigureAwait(false);
        if (assembler == null || figures.Count == 0) return null;
        return await Task.Run(() =>
        {
            const float Gap = 1.1f;
            var parts = new List<PlacedPart>();
            var notes = new List<string>();
            Appearance? look = null;
            for (int i = 0; i < figures.Count; i++)
            {
                var f = figures[i];
                AssembledCharacter one = game == Game.Ds2 && _ds2.Value is { } ds2
                    ? ds2.Assemble(f.Head, f.Chest, f.Hands, f.Legs, f.Right, f.Left, On(Game.Ds2, Pose.Ds3Idle), Appearance.Default, modelNumbers: true)
                    : assembler.Assemble(f.Head, f.Chest, f.Hands, f.Legs, f.Right, f.Left, Pose.Ds3Idle, Appearance.Default);
                var shift = System.Numerics.Matrix4x4.CreateTranslation((i - (figures.Count - 1) / 2f) * Gap, 0, 0);
                parts.AddRange(one.Parts.Select(p => p with { Transform = p.Transform * shift }));
                notes.AddRange(one.Notes);
                look ??= one.Look;
            }
            return new AssembledCharacter(parts, notes, look);
        }).ConfigureAwait(false);
    }

    /// <summary>A DSR item's own part (EquipParamWeapon / EquipParamProtector row), off the main thread; null without DSR's data.</summary>
    public static Task<PartModel?> DsrItemPartAsync(ItemCategory category, int id) => Task.Run(() =>
    {
        try { return _dsrOwn.Value?.ItemPart(category, id); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return null; }
    });

    /// <summary>A DS2 part by folder and name (parts\weapon\wp_1150_m.bnd), off the main thread; null without DS2's data.</summary>
    public static Task<PartModel?> Ds2PartAsync(string folder, string name) => Task.Run(() => _ds2.Value?.LoadPart(folder, name));

    /// <summary>
    /// A DSR NPC in their own gear (DSR's own rows and parts, DSR's body), standing at rest. Off the main thread; null
    /// without DSR's data.
    /// </summary>
    public static Task<AssembledCharacter?> AssembleDsrFigureAsync(HumanFigure f) => Task.Run(() =>
        _dsrOwn.Value is { } dsr ? dsr.Assemble(f.Head, f.Chest, f.Hands, f.Legs, f.Right, f.Left) : null);

    /// <summary>One item's part (DS3 model), off the main thread.</summary>
    public static async Task<PartModel?> ItemPartAsync(Game game, InventoryItem item)
    {
        if (Ds3Row(game, item) is not int row) return null;
        var assembler = await _assembler.ConfigureAwait(false);
        return assembler == null ? null : await Task.Run(() => assembler.ItemPart(item.Category, row)).ConfigureAwait(false);
    }
}
