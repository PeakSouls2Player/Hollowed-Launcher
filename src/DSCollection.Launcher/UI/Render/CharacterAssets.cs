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
    static bool _matchArmor;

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
        _matchArmor = settings.MatchArmorAcrossGames;
        PartMeshes.RefillBlanks();
        EnsureDataFindable();
        var dirs = settings.ResolveDs3DataDirs();
        var regulation = settings.ResolveDs3Regulation();
        if (dirs.Count == 0 || regulation == null)
        {
            Problem = dirs.Count == 0
                ? "Dark Souls III's character models were not found. Check the Dark Souls III install folder in Settings > Games to show the real model."
                : "Dark Souls III's game data (Data0.bdt) was not found. Check the Dark Souls III install folder in Settings > Games to show the real model.";
            return;
        }
        _ds2 = new(() =>
        {
            var ds2Dirs = settings.ResolveDs2ModelDirs();
            if (ds2Dirs.Count == 0) return null;
            try { return new Ds2CharacterAssembler(ds2Dirs, new Ds2GearMap(settings.ResolveGearPortOut())) { RestPose = On(Game.Ds2, Pose.Ds3Idle), FaceGen = Ds2FaceGen.Read(ds2Dirs) }; }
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
                var face = DsrFaceGen.Read(Path.Combine(install, "facegen", "FaceGen.fgbnd"));
                return new Ds3CharacterAssembler([gearPort, install], new DsrModelTable(gameParam, paramdefs, gearPort))
                {
                    FallbackSkeleton = "dsr-c0000",
                    DrawModelZero = true,
                    // DSR's player face is FaceGen-made at run time (DsrFaceGen: its FaceGen head, here FaceGen's mean face);
                    // FC_M_9000, its stock NPC head with no eyes, stands in only when FaceGen.fgbnd cannot be read.
                    DsrFace = face,
                    // DSR's FaceGen head is the face alone (FG_A_0000: face, jaw front, eyes); the skull, ears and neck behind it are
                    // FC_M_0000, as DSR draws them together. Without it a shaved or bare head was a mask with nothing behind.
                    BodyParts = face != null ? [DsrFaceGen.PartName, "FC_M_0000", "HR_M_0001"] : ["FC_M_9000", "HR_M_0001"],
                    RestPose = On(Game.Dsr, Pose.Ds3Idle),
                };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
        });
        _dsrOwn = new(() =>
        {
            // DSR's own rows on DSR's own parts: the Codex's DS1 items and armoured NPCs, and the rows GearPort's DSR build adds.
            // Its GameParam is the install's plus the ported rows, and its parts folder holds their models, so a DSR row
            // ported from DS2 (Smelter Demon Helm, King's Crown: no DS3 row to route through) draws on its own model, as in
            // the game. Without GearPort's build, the install alone.
            string install = settings.InstallDirOf(Game.Dsr);
            string gearPort = Path.Combine(settings.ResolveGearPortOut(), "dsr");
            string builtParam = Path.Combine(gearPort, "param", "GameParam", "GameParam.parambnd.dcx");
            string gameParam = File.Exists(builtParam) ? builtParam : Path.Combine(install, "param", "GameParam", "GameParam.parambnd.dcx");
            string paramdefs = Path.Combine(install, "paramdef", "paramdef.paramdefbnd.dcx");
            if (!File.Exists(gameParam) || !File.Exists(paramdefs)) return null;
            try
            {
                return new Ds3CharacterAssembler(gameParam == builtParam ? [gearPort, install] : [install], new DsrOwnTable(gameParam, paramdefs))
                {
                    FallbackSkeleton = "dsr-c0000",
                    DrawModelZero = true,
                    // For a DSR save's own head (AssembleAsync); NPC figures keep their stock heads (BodyParts, their look's Parts).
                    DsrFace = DsrFaceGen.Read(Path.Combine(install, "facegen", "FaceGen.fgbnd")),
                    BodyParts = ["FC_M_9000", "HR_M_0001"],
                    RestPose = On(Game.Dsr, Pose.Ds3Idle),
                };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
        });
        Problem = null;
        _assembler = Task.Run<Ds3CharacterAssembler?>(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { var made = new Ds3CharacterAssembler(dirs, new Ds3ModelTable(regulation)) { FallbackSkeleton = "ds3-c0000" }; PerfProbe.Note("DS3 assembler built (background)", sw.Elapsed.TotalMilliseconds); return made; }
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
    /// Builds the character wearing a loadout, off the main thread, on <paramref name="body"/>'s body. DS2 and DSR draw
    /// their own body, head and versions of the gear (GearPort's tables); a piece that game has no version of is DS3's,
    /// fitted to that body. With <see cref="LauncherSettings.MatchArmorAcrossGames"/> all the gear is DS3's, fitted.
    /// Either falls back to DS3 when that game's data is missing. Null when there is no 3D data.
    /// </summary>
    public static async Task<AssembledCharacter?> AssembleAsync(LoadoutDraft draft, Pose? pose = null, Game body = Game.Ds3)
    {
        int? Row(SlotKind kind) => Ds3Row(draft.Game, draft[new EquipSlot(kind, 0)]);
        var ids = (Head: Row(SlotKind.Head), Chest: Row(SlotKind.Chest), Hands: Row(SlotKind.Hands), Legs: Row(SlotKind.Legs),
            Right: Row(SlotKind.RightHand), Left: Row(SlotKind.LeftHand));
        var assembler = await _assembler.ConfigureAwait(false);
        if (assembler == null) return null;
        // The face is the save's own when the loader read one (DS3's FACE block, DSR's FaceGen look); otherwise the default look.
        var dsrLook = Appearance.DsrLookOf(draft.Character);
        var look = Appearance.Of(draft.Character) ?? (dsrLook != null ? Appearance.FromDsr(dsrLook, assembler.FaceSkin) : Appearance.Default);
        if (body != Game.Ds3 && !_matchArmor)
        {
            var bodyPose = On(body, pose ?? Pose.Ds3Idle);
            // A DSR character on DSR's body: its own items on DSR's own models and hiding flags, as DSR draws them. Through
            // DS3's rows they came back as GearPort's DS3 ports of the DS1 gear (flat placeholder specular and normal maps)
            // fitted to the body, and a ported hood left DSR's hair showing through it.
            if (body == Game.Dsr && draft.Game == Game.Dsr && _dsrOwn.Value is { } native)
            {
                int? Native(SlotKind kind) => draft[new EquipSlot(kind, 0)]?.Id;
                var nativeIds = (Head: Native(SlotKind.Head), Chest: Native(SlotKind.Chest), Hands: Native(SlotKind.Hands), Legs: Native(SlotKind.Legs),
                    Right: Native(SlotKind.RightHand), Left: Native(SlotKind.LeftHand));
                // The save's own head: DSR's FaceGen head with the save's face (the stock head when FaceGen.fgbnd is not
                // readable) and its hairstyle (a protector row, with the groups it hides).
                var hairRow = dsrLook != null && native.Table is DsrOwnTable t ? t.Hair(dsrLook.Hair) : null;
                string sex = dsrLook?.IsMale == false ? "F" : "M";
                var headLook = dsrLook == null ? null : look with
                {
                    Parts = [.. native.DsrFace != null ? new[] { DsrFaceGen.PartName, $"FC_{sex}_0000" } : new[] { $"FC_{sex}_9000" }, .. hairRow != null ? new[] { $"HR_{sex}_{hairRow.ModelId:D4}" } : []],
                };
                var mine = await Task.Run(() => native.Assemble(nativeIds.Head, nativeIds.Chest, nativeIds.Hands, nativeIds.Legs, nativeIds.Right, nativeIds.Left, bodyPose,
                    headLook, alsoHidden: hairRow?.HiddenGroups)).ConfigureAwait(false);
                var gaps = MissingRoles(mine, nativeIds, bodyPose);
                if (gaps.Count == 0) return mine with { Look = look };
                // A piece DSR's own tables cannot draw: the GearPort / DS3 route for that piece only.
                var routed = await AssembleOtherBody(body, assembler, ids, bodyPose, look).ConfigureAwait(false);
                if (routed != null)
                    return PartFill.Replace(mine, routed, gaps, mine.Notes.Where(n => !gaps.Any(r => n.StartsWith(r + ":", StringComparison.Ordinal))).Concat(routed.Notes), look);
            }
            // A DS2 character on DS2's body: its own head (DS2's FaceGen face with the save's look, hair, brows, beard).
            var head = body == Game.Ds2 && draft.Game == Game.Ds2 && Appearance.Ds2LookOf(draft.Character) is { } d2 ? Appearance.HeadOf(d2) : null;
            // A DS2 character on DS2's body: its own items on DS2's own models (part numbers from the item ids), as DS2 draws
            // them. Through DS3's rows they came back as Bonfire's ports, which GearPort's table does not map back to DS2: every
            // slot fell to a fitted DS3 piece and MIKE was drawn as a head alone.
            // A DS3 character's pieces that are Bonfire Collection's ports of DS2 items (Lion Warrior Helm, Black Dragon Armor) take
            // the same route on DS2's body: DS2's own models. Through the ports they lost meshes (the Lion Warrior Helm's port is
            // its crest alone) and fitted DS3 geometry to DS2's body.
            int? FromDs3(SlotKind kind) => draft[new EquipSlot(kind, 0)] is { } it ? PreviewMap.Ds3ToDs2(it.Category, it.Id) : null;
            var ds3Slots = new[] { SlotKind.Head, SlotKind.Chest, SlotKind.Hands, SlotKind.Legs, SlotKind.RightHand, SlotKind.LeftHand };
            bool ds3HasDs2 = body == Game.Ds2 && draft.Game == Game.Ds3 && ds3Slots.Any(k => FromDs3(k) != null);
            if (body == Game.Ds2 && (draft.Game == Game.Ds2 || ds3HasDs2) && _ds2.Value is { } ds2Own)
            {
                int? Ds2Id(SlotKind kind) => draft.Game == Game.Ds3 ? FromDs3(kind) : draft[new EquipSlot(kind, 0)]?.Id;
                // The item's own model as the live pack's params give it (a DS1 port's number is not its id's: Dragon Greatsword
                // 7354000 is wp_6354), else a ported armour item's own ArmorParam model (GearPort's log: the bare body for a piece
                // with no DS3 mesh), else the model number DS2's own ids carry.
                var models = await Task.Run(() => CodexModelAssets.Ds2Items.Value).ConfigureAwait(false);
                int? Part(SlotKind kind, bool armor) => Ds2Id(kind) is not int id ? null
                    : models.Of(id) is { } m && m.IsHeld != armor ? m.Model
                    : armor && ds2Own.Map.PortedItemModel(id) is int pm ? pm : Ds2Part(id, armor);
                // A part number alone does not say weapon or shield (DS2 reuses numbers across the two folders).
                bool Shield(SlotKind kind) => Ds2Id(kind) is int id && (Ds2CharacterAssembler.IsShieldItem(id) || models.Of(id)?.Slot == Core.Games.Ds2.Ds2ItemModel.Shield);
                var own = (Head: Part(SlotKind.Head, true), Chest: Part(SlotKind.Chest, true), Hands: Part(SlotKind.Hands, true), Legs: Part(SlotKind.Legs, true),
                    Right: Part(SlotKind.RightHand, false), Left: Part(SlotKind.LeftHand, false));
                var mine = await Task.Run(() => ds2Own.Assemble(own.Head, own.Chest, own.Hands, own.Legs, own.Right, own.Left, bodyPose, look,
                    modelNumbers: true, playerHead: head, rightShield: Shield(SlotKind.RightHand), leftShield: Shield(SlotKind.LeftHand))).ConfigureAwait(false);
                var gaps = MissingRoles(mine, own, bodyPose);
                // An id that is not a DS2 part number (or a part not in the data) counts as missing too: the DS3 route draws that slot.
                foreach (var (role, id) in new[] { ("Head", draft[new EquipSlot(SlotKind.Head, 0)]?.Id), ("Chest", draft[new EquipSlot(SlotKind.Chest, 0)]?.Id),
                             ("Hands", draft[new EquipSlot(SlotKind.Hands, 0)]?.Id), ("Legs", draft[new EquipSlot(SlotKind.Legs, 0)]?.Id),
                             ("RightWeapon", draft[new EquipSlot(SlotKind.RightHand, 0)]?.Id), ("LeftWeapon", draft[new EquipSlot(SlotKind.LeftHand, 0)]?.Id) })
                    if (id != null && (mine.Notes.Any(n => n.StartsWith(role + ":", StringComparison.Ordinal) && (n.Contains("not found") || n.Contains("no DS2")))
                                       // A DS3 character's own DS3 piece: no DS2 model, the DS3 route draws it.
                                       || draft.Game == Game.Ds3 && !mine.Parts.Any(p => p.Role == role && p.Meshes.Count > 0 && !PartFillIsBare(p)))) gaps.Add(role);
                if (gaps.Count == 0 && draft.Game != Game.Ds3) return mine with { Look = look };
                // A DS3 character: DS3's whole figure fitted (its body under its own pieces), DS2's own models only where DS2 has one.
                // Also when DS2 has every piece: drawn on DS2's own body, the empty slots showed DS2's loincloth, bare chest and
                // stock bearded head, where the same character with one DS3-only piece showed DS3's trousers and the save's face.
                if (draft.Game == Game.Ds3 && await WholeDs3(body, assembler, ids, bodyPose, look).ConfigureAwait(false) is { } fittedWhole)
                {
                    var ds2Natives = new[] { "Head", "Chest", "Hands", "Legs", "RightWeapon", "LeftWeapon" }
                        .Where(r => !gaps.Contains(r) && mine.Parts.Any(p => p.Role == r && p.Meshes.Count > 0 && !PartFillIsBare(p))).ToHashSet();
                    if (ds2Natives.Count == 0) return fittedWhole;
                    // A DS2 model with a body of its own inside (the Xanthous Overcoat's BD_body_M, DS2's chest, arms and belly in
                    // DS2's skin) put a second body over DS3's, cut and hidden for DS3's port of the piece: pale patches on the
                    // arms, a stepped line across the belly, a cuff at the elbow. DS3's body is kept bare in that slot instead
                    // (as an empty slot shows it) and DS3's skin goes only where the piece covers it. The piece's own skin goes too,
                    // except on legs away from DS3's body (its skin and briefs): DS3 has no skin under its trouser legs, and there
                    // it is the skin seen through the slits of the Leggings of Aurous. (A chest's arms stay out: posed, DS2's upper
                    // arm stood more than 4 cm off DS3's and showed as a pale patch below the Xanthous Overcoat's sleeve.)
                    var skinned = ds2Natives.Where(r => mine.Parts.Any(p => p.Role == r && CarriesSkin(p))).ToHashSet();
                    if (skinned.Count == 0) return PartFill.Replace(fittedWhole, mine, ds2Natives, fittedWhole.Notes, look);
                    int? Unless(string role, int? id) => skinned.Contains(role) ? null : id;
                    var bareIds = (Head: Unless("Head", ids.Head), Chest: Unless("Chest", ids.Chest), Hands: Unless("Hands", ids.Hands), Legs: Unless("Legs", ids.Legs), ids.Right, ids.Left);
                    var under = await WholeDs3(body, assembler, bareIds, bodyPose, look).ConfigureAwait(false) ?? fittedWhole;
                    var mixed = PartFill.Replace(under, mine, ds2Natives, fittedWhole.Notes, look);
                    var cover = mixed.Parts.Where(p => skinned.Contains(p.Role)).Select(WithoutSkin).OfType<PlacedPart>().ToList();
                    var ds3Body = mixed.Parts.Where(p => !GearRoles.Contains(p.Role)).Select(BodySurface).OfType<PlacedPart>().ToList();
                    return mixed with { Parts = [.. mixed.Parts.Select(p => !skinned.Contains(p.Role) ? GearRoles.Contains(p.Role) ? p : SkinUnder(p, cover, skinned)
                        : p.Role == "Legs" ? SkinAwayFrom(p, ds3Body) : WithoutSkin(p)).OfType<PlacedPart>()] };
                }
                if (gaps.Count == 0) return mine with { Look = look };
                var routed = await AssembleOtherBody(body, assembler, ids, bodyPose, look, head, ds3Draft: draft.Game == Game.Ds3).ConfigureAwait(false);
                if (routed != null)
                    return PartFill.Replace(mine, routed, gaps, mine.Notes.Concat(routed.Notes.Where(n => gaps.Any(r => n.StartsWith(r + ":", StringComparison.Ordinal)))), look);
                return mine with { Look = look };
            }
            if (draft.Game == Game.Ds3 && await WholeDs3(body, assembler, ids, bodyPose, look).ConfigureAwait(false) is { } wholeDs3)
                return wholeDs3;
            if (await AssembleOtherBody(body, assembler, ids, bodyPose, look, head, bareUnder: draft.Game == Game.Ds3, ds3Draft: draft.Game == Game.Ds3).ConfigureAwait(false) is { } other)
            {
                // A DSR character on DS2's body: a piece DS2 has no version of is DSR's own part fitted to DS2's skeleton (the
                // two games name their bones alike). Through DS3's rows it fell to Bonfire's ports, whose part files are not
                // there, and drew nothing (17 of 96 DSR pieces in the cross-game sweep, the bare slot gone with them).
                if (body == Game.Ds2 && draft.Game == Game.Dsr && _dsrOwn.Value is { Skeleton: { } dsrSkeleton } dsrNative
                    && _ds2.Value is { Skeleton: { } ds2Skeleton } ds2Body)
                {
                    var slots = new (string Role, SlotKind Kind)[] { ("Head", SlotKind.Head), ("Chest", SlotKind.Chest), ("Hands", SlotKind.Hands),
                        ("Legs", SlotKind.Legs), ("RightWeapon", SlotKind.RightHand), ("LeftWeapon", SlotKind.LeftHand) };
                    int? Own(SlotKind kind) => draft[new EquipSlot(kind, 0)]?.Id;
                    var gaps = slots.Where(s => Own(s.Kind) != null && !other.Parts.Any(p => p.Role == s.Role && p.Meshes.Count > 0 && !PartFillIsBare(p)))
                        .Select(s => s.Role).ToHashSet();
                    if (gaps.Count > 0)
                    {
                        int? Gap(string role, SlotKind kind) => gaps.Contains(role) ? Own(kind) : null;
                        var fit = BodyFit.Deltas(dsrSkeleton, ds2Skeleton, ds2Body.Solve(bodyPose, Own(SlotKind.RightHand) != null, Own(SlotKind.LeftHand) != null), sameNames: true);
                        var fill = await Task.Run(() => dsrNative.Assemble(Gap("Head", SlotKind.Head), Gap("Chest", SlotKind.Chest), Gap("Hands", SlotKind.Hands),
                            Gap("Legs", SlotKind.Legs), Gap("RightWeapon", SlotKind.RightHand), Gap("LeftWeapon", SlotKind.LeftHand), bodyPose, deltas: fit)).ConfigureAwait(false);
                        gaps.RemoveWhere(r => !fill.Parts.Any(p => p.Role == r && p.Meshes.Count > 0));
                        if (gaps.Count > 0)
                            return PartFill.Replace(other, fill, gaps, other.Notes.Where(n => !gaps.Any(r => n.StartsWith(r + ":", StringComparison.Ordinal)))
                                .Concat(gaps.Select(r => $"{r}: no Dark Souls II version, drawn as Dark Souls' own")), look);
                    }
                }
                return other;
            }
        }
        if (body != Game.Ds3 && Fitted(body, assembler) is { } fitted)
            return await Task.Run(() => fitted.Assemble(ids.Head, ids.Chest, ids.Hands, ids.Legs, ids.Right, ids.Left, On(body, pose ?? Pose.Ds3Idle), look))
                .ConfigureAwait(false);
        if (body == Game.Ds3 && draft.Game == Game.Dsr && await DsrOnDs3(draft, assembler, ids, pose, look).ConfigureAwait(false) is { } dsrOnDs3)
            return dsrOnDs3;
        return await Task.Run(() => assembler.Assemble(ids.Head, ids.Chest, ids.Hands, ids.Legs, ids.Right, ids.Left, pose, look)).ConfigureAwait(false);
    }

    static readonly HashSet<string> GearRoles = ["Head", "Chest", "Hands", "Legs", "RightWeapon", "LeftWeapon"];

    static bool IsSkinMesh(PlacedPart p, PartMesh m) =>
        m.Material < p.Model.Materials.Count && p.Model.Materials[m.Material].Albedo is string a && BakedSkin.IsAlbedo(a, onDs3Body: true);

    /// <summary>Whether a piece has bare-skin meshes of its own (its game's body textures).</summary>
    static bool CarriesSkin(PlacedPart p) => p.Meshes.Any(m => IsSkinMesh(p, m));

    /// <summary>A body or face part's surface a character shows bare: its skin and its briefs (P_LG groups 18, 19).</summary>
    static PlacedPart? BodySurface(PlacedPart p)
    {
        bool Shown(PartMesh m) => m.Material < p.Model.Materials.Count && p.Model.Materials[m.Material].Mtd is { } mtd
            && (mtd.Contains("Skin", StringComparison.OrdinalIgnoreCase) || mtd.StartsWith("P_LG", StringComparison.OrdinalIgnoreCase) && m.MaskGroup is 18 or 19);
        var keep = Enumerable.Range(0, p.Meshes.Count).Where(k => Shown(p.Meshes[k])).ToList();
        return keep.Count == 0 ? null : p with { Meshes = [.. keep.Select(k => p.Meshes[k])], VisibleMeshes = [.. keep.Select(k => p.VisibleMeshes[k])] };
    }

    /// <summary>The piece with its own skin only where it lies away (over 4 cm) from <paramref name="body"/>'s surface.</summary>
    static PlacedPart? SkinAwayFrom(PlacedPart p, IReadOnlyCollection<PlacedPart> body)
    {
        var skin = Enumerable.Range(0, p.Meshes.Count).Where(k => IsSkinMesh(p, p.Meshes[k])).ToList();
        if (skin.Count == 0 || body.Count == 0) return p;
        var rest = WithoutSkin(p);
        var away = BakedSkin.HideBetween(p with { Meshes = [.. skin.Select(k => p.Meshes[k])], VisibleMeshes = [.. skin.Select(k => p.VisibleMeshes[k])] },
            body, body, reach: 0.04f);
        if (away == null) return rest;
        if (rest == null) return away;
        return rest with { Meshes = [.. rest.Meshes, .. away.Meshes], VisibleMeshes = [.. rest.VisibleMeshes, .. away.VisibleMeshes] };
    }

    /// <summary>The piece less its own bare-skin meshes; null when nothing else is left.</summary>
    static PlacedPart? WithoutSkin(PlacedPart p)
    {
        var keep = Enumerable.Range(0, p.Meshes.Count).Where(k => !IsSkinMesh(p, p.Meshes[k])).ToList();
        return keep.Count == 0 ? null : keep.Count == p.Meshes.Count ? p
            : p with { Meshes = [.. keep.Select(k => p.Meshes[k])], VisibleMeshes = [.. keep.Select(k => p.VisibleMeshes[k])] };
    }

    /// <summary>
    /// A body or face part with its skin hidden where <paramref name="cover"/> covers it (<see cref="BakedSkin.HideUnder"/>)
    /// and DS3's undergarment for each of <paramref name="roles"/> gone (the trousers under DS2's leggings showed through
    /// them in white patches); its other meshes stay as they are. Null when nothing is left.
    /// </summary>
    static PlacedPart? SkinUnder(PlacedPart p, IReadOnlyCollection<PlacedPart> cover, IReadOnlySet<string> roles)
    {
        if (cover.Count == 0) return p;
        string Mtd(PartMesh m) => m.Material < p.Model.Materials.Count ? p.Model.Materials[m.Material].Mtd ?? "" : "";
        bool Skin(PartMesh m) => Mtd(m).Contains("Skin", StringComparison.OrdinalIgnoreCase);
        // DS3's undergarments: the top (P_BD) goes under a chest and the trouser legs (group 13) under legs. The briefs (P_LG
        // groups 18 and 19) stay where the piece leaves them showing, as the skin does.
        bool Lg(PartMesh m) => roles.Contains("Legs") && Mtd(m).StartsWith("P_LG", StringComparison.OrdinalIgnoreCase);
        bool Under(PartMesh m) => roles.Contains("Chest") && Mtd(m).StartsWith("P_BD", StringComparison.OrdinalIgnoreCase) || Lg(m) && m.MaskGroup == 13;
        bool Hide(PartMesh m) => Skin(m) || Lg(m) && !Under(m);
        if (!p.Meshes.Any(m => Hide(m) || Under(m))) return p;
        var meshes = new List<PartMesh>(); var visible = new List<int>();
        for (int k = 0; k < p.Meshes.Count; k++)
            if (!Hide(p.Meshes[k]) && !Under(p.Meshes[k])) { meshes.Add(p.Meshes[k]); visible.Add(p.VisibleMeshes[k]); }
        // Skin and briefs apart: HideUnder keeps only the skin of a part that has some.
        foreach (Func<PartMesh, bool> set in new Func<PartMesh, bool>[] { Skin, m => Hide(m) && !Skin(m) })
        {
            var ks = Enumerable.Range(0, p.Meshes.Count).Where(k => set(p.Meshes[k])).ToList();
            if (ks.Count > 0 && BakedSkin.HideUnder(p with { Meshes = [.. ks.Select(k => p.Meshes[k])], VisibleMeshes = [.. ks.Select(k => p.VisibleMeshes[k])] },
                    cover, reach: 0.02f, inside: 0.025f, near: 0.01f) is { } kept)
            { meshes.AddRange(kept.Meshes); visible.AddRange(kept.VisibleMeshes); }
        }
        return meshes.Count == 0 ? null : p with { Meshes = meshes, VisibleMeshes = visible };
    }

    /// <summary>
    /// A DS3 character on DS2's or DSR's body, whole: DS3's armour, weapons and DS3's own body under them (FC_M_0000, hidden
    /// where DS3 hides it under each piece), all fitted bone by bone to that game's skeleton, with the save's own DS3 head (the same face and skin as on DS3's tab:
    /// another game's stock head met DS3's neck at a seam, in another skin tone). Mixing
    /// DS3's fitted pieces with the other body's bare skin underneath drew that skin through the chest and skirts, a gap at
    /// the collar and bare arms and legs, since the two bodies' shapes differ; DS3's pieces only fit DS3's body. An empty
    /// slot shows DS3's undergarments, as in DS3. Null when that game's skeleton or DS3's data is missing.
    /// </summary>
    static async Task<AssembledCharacter?> WholeDs3(Game body, Ds3CharacterAssembler assembler,
        (int? Head, int? Chest, int? Hands, int? Legs, int? Right, int? Left) ids, Pose bodyPose, Appearance look)
    {
        if (Fitted(body, assembler) is not { } fitted) return null;
        var whole = await Task.Run(() => fitted.Assemble(ids.Head, ids.Chest, ids.Hands, ids.Legs, ids.Right, ids.Left, bodyPose, look,
            ownHead: true)).ConfigureAwait(false);
        return whole.Parts.Count > 0 ? whole : null;
    }

    /// <summary>
    /// A DSR character on DS3's body (the Appearance page draws every world in DS3's parts): each piece with no DS3 version
    /// (most of DS1's own armour, its catalysts, talismans and many weapons: 183 of its 432 rows) is DSR's own part fitted
    /// onto DS3's body, instead of being left out (a bare torso where the chest armour was). A mapped row DS3's table does
    /// not have counts as no version. Null when every piece has a DS3 version or DSR's data is missing.
    /// </summary>
    static async Task<AssembledCharacter?> DsrOnDs3(LoadoutDraft draft, Ds3CharacterAssembler assembler,
        (int? Head, int? Chest, int? Hands, int? Legs, int? Right, int? Left) ids, Pose? pose, Appearance look)
    {
        if (_dsrOwn.Value is not { Skeleton: { } dsrSkeleton } native || assembler.Skeleton is not { } ds3Skeleton) return null;
        int? Own(SlotKind kind) => draft[new EquipSlot(kind, 0)]?.Id;
        int? Known(int? row, bool weapon) => row is int r && (weapon ? assembler.Table.WeaponModel(r) != null : assembler.Table.Armor(r) != null) ? r : null;
        // Armour is always DSR's own part fitted to DS3's skeleton: Bonfire Collection's DS3 rows of DS1 armour carry DS1's
        // mesh at DS1's bind heights (Plato's Thief Mask hung 5-10 cm low, its veil at the chin and the face in front of it).
        var slots = new (string Role, int? Own, int? Ds3)[]
        {
            ("Head", Own(SlotKind.Head), null), ("Chest", Own(SlotKind.Chest), null),
            ("Hands", Own(SlotKind.Hands), null), ("Legs", Own(SlotKind.Legs), null),
            ("RightWeapon", Own(SlotKind.RightHand), Known(ids.Right, true)), ("LeftWeapon", Own(SlotKind.LeftHand), Known(ids.Left, true)),
        };
        var gaps = slots.Where(s => s.Own != null && s.Ds3 == null).Select(s => s.Role).ToHashSet();
        if (gaps.Count == 0) return null;
        HeldKind Kind(int i) => slots[i].Ds3 is int d ? assembler.Table.WeaponKind(d) : slots[i].Own is int n ? native.Table.WeaponKind(n) : HeldKind.Unknown;
        var held = (pose ?? Pose.Ds3Idle).Holding(Kind(4), Kind(5));
        return await Task.Run(() =>
        {
            var built = assembler.Assemble(slots[0].Ds3, slots[1].Ds3, slots[2].Ds3, slots[3].Ds3, slots[4].Ds3, slots[5].Ds3, held, look);
            // The same bone moves DS3's body is skinned with (its relaxed empty arms included), so DSR's sleeves stay on its arms.
            bool Holding(int i) => slots[i].Own != null || slots[i].Ds3 != null;
            var fit = BodyFit.Deltas(dsrSkeleton, ds3Skeleton, assembler.Solve(held, Holding(4), Holding(5)), toDs3: true);
            int? Gap(int i) => gaps.Contains(slots[i].Role) ? slots[i].Own : null;
            var fill = native.Assemble(Gap(0), Gap(1), Gap(2), Gap(3), Gap(4), Gap(5), held, deltas: fit);
            var notes = built.Notes.Concat(fill.Notes.Where(n => gaps.Any(r => n.StartsWith(r + ":", StringComparison.Ordinal))))
                .Concat(gaps.Select(r => $"{r}: no Dark Souls III version, drawn as Dark Souls' own"));
            // DSR's own armour carries DSR's bare skin (its arms, its neck): only where DS3's body is not shown (BakedSkin).
            var replaced = PartFill.Replace(built, fill, gaps, notes, look);
            return replaced with { Parts = BakedSkin.Trim(replaced.Parts) };
        }).ConfigureAwait(false);
    }

    /// <summary>DS2's or DSR's own body wearing DS3 rows through GearPort's tables, DS3's pieces fitted where that game has none.</summary>
    static async Task<AssembledCharacter?> AssembleOtherBody(Game body, Ds3CharacterAssembler assembler,
        (int? Head, int? Chest, int? Hands, int? Legs, int? Right, int? Left) ids, Pose bodyPose, Appearance look, Ds2Head? head = null,
        bool bareUnder = false, bool ds3Draft = false)
    {
        // The grips DS3 knows for these weapons (a Knight Shield is a shield), set before either build: the other game's assembler
        // does not know DS3's ids and kept the clip's hands, so its bare arms (kept under DS3's fitted armour) stood out of the
        // sleeves when a weapon or shield was held.
        bodyPose = assembler.Holding(bodyPose, ids.Right, ids.Left);
        AssembledCharacter? Build((int? Head, int? Chest, int? Hands, int? Legs, int? Right, int? Left) i) => body == Game.Ds2
            ? _ds2.Value?.Assemble(i.Head, i.Chest, i.Hands, i.Legs, i.Right, i.Left, bodyPose, look, playerHead: head)
            // No DS3 look for DSR's body: its own head parts (BodyParts), not DS3's face pieces.
            : _dsr.Value?.Assemble(i.Head, i.Chest, i.Hands, i.Legs, i.Right, i.Left, bodyPose);
        var own = await Task.Run(() => Build(ids)).ConfigureAwait(false);
        if (own == null) return null;
        if (Fitted(body, assembler) is { } fill)
            own = await Task.Run(() => WithFittedFallback(own, fill, ids, bodyPose, look, ds3Draft)).ConfigureAwait(false);
        // A DS3 character's pieces on DS2's or DSR's body keep that body's bare skin under them (PartFill.WithBareUnder), under
        // whichever piece is drawn. The bare build holds the same weapons, so its arms take the same pose.
        if (bareUnder && await Task.Run(() => Build((null, null, null, null, ids.Right, ids.Left))).ConfigureAwait(false) is { } bare)
        {
            // Posed with the fitted pieces' own body moves, so the skin kept under them lies where their sleeves and legs are.
            if (Fitted(body, assembler) is { } fa)
            {
                var moves = fa.BodyDeltas(bodyPose, ids.Right, ids.Left);
                bare = bare with { Parts = bare.Parts.Select(p => p.Role is "Chest" or "Hands" or "Legs" && p.Transform.IsIdentity && p.Model.NodeNames.Count > 0
                    ? PartFill.Repose(p, moves) : p).ToList() };
            }
            own = PartFill.WithBareUnder(own, bare);
        }
        return own;
    }

    /// <summary>
    /// The own-game character with each piece that game has no version of (a note names its slot, or a weapon is not
    /// drawn) replaced by DS3's piece fitted to that body, so nothing equipped goes missing.
    /// </summary>
    static AssembledCharacter WithFittedFallback(AssembledCharacter own, FittedCharacterAssembler fitted,
        (int? Head, int? Chest, int? Hands, int? Legs, int? Right, int? Left) ids, Pose pose, Appearance look, bool ds3Draft = false)
    {
        var missing = MissingRoles(own, ids, pose);
        // A DS3 character's own DS3 armour: DS3's model fitted to this body, not GearPort's DS2/DSR port of it. Compared over
        // all 96 sweep pieces the fitted model was never worse, and the ports of DS3's metal (Executioner Helm, Firelink,
        // Outrider Knight, Gundyr's, Black Knight) drew dark and matte, the Winged Knight Helm's DSR port as a black hood.
        // The port stays when DS3's model draws nothing. Preview only; the ports the games load are not touched.
        var armour = new (string Role, int? Id)[] { ("Head", ids.Head), ("Chest", ids.Chest), ("Hands", ids.Hands), ("Legs", ids.Legs) };
        var candidates = ds3Draft
            ? armour.Where(a => a.Id != null && !missing.Contains(a.Role) && own.Parts.Any(p => p.Role == a.Role && p.Meshes.Count > 0 && !PartFillIsBare(p)))
                .Select(a => a.Role).ToHashSet()
            : [];
        if (missing.Count == 0 && candidates.Count == 0) return own;
        int? Only(string role, int? id) => missing.Contains(role) || candidates.Contains(role) ? id : null;
        var fill = fitted.Assemble(Only("Head", ids.Head), Only("Chest", ids.Chest), Only("Hands", ids.Hands), Only("Legs", ids.Legs),
            Only("RightWeapon", ids.Right), Only("LeftWeapon", ids.Left), pose, look);
        // A weapon DS3's model has nothing to draw for (Demon's Scar, the pyromancy flames: effects in game) keeps the
        // game's own piece, when it drew one.
        missing.RemoveWhere(r => r.EndsWith("Weapon", StringComparison.Ordinal) && own.Parts.Any(p => p.Role == r)
            && !fill.Parts.Any(p => p.Role == r && p.Meshes.Count > 0));
        var replaced = new List<string>();
        foreach (var role in candidates)
            if (own.Parts.FirstOrDefault(p => p.Role == role && p.Meshes.Count > 0 && !PartFillIsBare(p)) is { } port
                && fill.Parts.Any(p => p.Role == role && p.Meshes.Count > 0))
                replaced.Add($"{role}: drawn as Dark Souls III's own, fitted (GearPort's port {port.Model.Name} is a converted copy)");
        var swap = missing.Concat(replaced.Select(n => n[..n.IndexOf(':')])).ToHashSet();
        if (swap.Count == 0) return own with { Notes = own.Notes.Where(n => !n.Contains("GearPort's conversion", StringComparison.Ordinal)).Concat(replaced).ToList() };
        var notes = own.Notes.Where(n => !swap.Any(r => n.StartsWith(r + ":", StringComparison.Ordinal)))
            .Concat(missing.Select(r => $"{r}: no version of its own in this game, drawn as Dark Souls III's")).Concat(replaced);
        return PartFill.Replace(own, fill, swap, notes, look);
    }

    /// <summary>The roles a build could not draw: a note names the slot, or an asked-for weapon is not there.</summary>
    /// <summary>
    /// A DS2 item's own part number: armour items are ArmorParam rows plus 10,000,000 and the part is the row's thousands
    /// digits (Tseldora Cap 22460100: row 12460100, hd_2460); weapons and shields likewise (Scimitar 1650000: wp_1650).
    /// </summary>
    static int? Ds2Part(int itemId, bool armor)
    {
        int row = armor && itemId >= 20_000_000 ? itemId - 10_000_000 : itemId;
        int part = row / 1000 % 10000;
        return part > 0 ? part : null;
    }

    /// <summary>A body's own bare part (DS2's model 1001, DSR's model 0) standing in for a slot it could not fill.</summary>
    static bool PartFillIsBare(PlacedPart p) =>
        p.Model.Name.Contains("_1001", StringComparison.OrdinalIgnoreCase) || p.Model.Name.EndsWith("_0000", StringComparison.OrdinalIgnoreCase);

    static HashSet<string> MissingRoles(AssembledCharacter built, (int? Head, int? Chest, int? Hands, int? Legs, int? Right, int? Left) ids, Pose pose)
    {
        bool Missing(string role, int? id) => id != null && (built.Notes.Any(n => n.StartsWith(role + ":", StringComparison.Ordinal))
            || (role.EndsWith("Weapon", StringComparison.Ordinal) && !pose.HidesWeapons && built.Parts.All(p => p.Role != role)));
        return new[] { ("Head", ids.Head), ("Chest", ids.Chest), ("Hands", ids.Hands), ("Legs", ids.Legs), ("RightWeapon", ids.Right), ("LeftWeapon", ids.Left) }
            .Where(s => Missing(s.Item1, s.Item2)).Select(s => s.Item1).ToHashSet();
    }

    static readonly ConcurrentDictionary<Game, FittedCharacterAssembler?> _fitted = new();

    /// <summary>DS3's gear on DS2's or DSR's skeleton with that game's head; null when that game's data is missing.</summary>
    static FittedCharacterAssembler? Fitted(Game body, Ds3CharacterAssembler home) => _fitted.GetOrAdd(body, _ =>
    {
        if (body == Game.Ds2 && _ds2.Value is { Skeleton: { } s2 } ds2)
            return new FittedCharacterAssembler(home, s2, () => ds2.LoadPart("face", ds2.Face) is { } f ? [f] : []);
        if (body == Game.Dsr && _dsr.Value is { Skeleton: { } sr } dsr)
            return new FittedCharacterAssembler(home, sr, () => dsr.BodyParts.Select(n => n == DsrFaceGen.PartName && dsr.DsrFace is { } df ? df.For(null, female: false) : dsr.LoadPart(n)).OfType<PartModel>().ToList());
        return null;
    });

    /// <summary>
    /// Armoured humans in their own gear, side by side (the Bosses page's human lords): DS3 figures on DS3's body,
    /// DS2 figures on DS2's body with DS2's own part models. Off the main thread; null when there is no 3D data.
    /// </summary>
    /// <param name="pose">Their pose, sampled on DS3's skeleton (a seated NPC's sitting pose); null stands them in DS3's idle.</param>
    public static async Task<AssembledCharacter?> AssembleFiguresAsync(Game game, IReadOnlyList<HumanFigure> figures, Pose? pose = null)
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
                    ? ds2.Assemble(f.Head, f.Chest, f.Hands, f.Legs, f.Right, f.Left, On(Game.Ds2, pose ?? Pose.Ds3Idle), Appearance.Default, modelNumbers: true, female: f.Female, faceId: f.Face)
                    : assembler.Assemble(f.Head, f.Chest, f.Hands, f.Legs, f.Right, f.Left, pose ?? Pose.Ds3Idle, f.Look ?? (f.Female ? Appearance.Default with { Female = true, Beard = 0 } : Appearance.Default));
                var shift = System.Numerics.Matrix4x4.CreateTranslation((i - (figures.Count - 1) / 2f) * Gap, 0, 0);
                parts.AddRange(one.Parts.Select(p => p with { Transform = p.Transform * shift }));
                notes.AddRange(one.Notes);
                look ??= one.Look;
            }
            var together = new AssembledCharacter(parts, notes, look);
            PrepareTextures(together);
            return together;
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Off the main thread, right after a model is loaded: decodes the textures the stage will draw it with (see
    /// <see cref="PartMeshes.Prepare"/>), so showing it on the main thread only uploads them. Any failure leaves the
    /// decoding to the main thread as before.
    /// </summary>
    public static void PrepareTextures(object? loaded)
    {
        try
        {
            switch (loaded)
            {
                case AssembledCharacter c: Meshes.Prepare(c.Parts.Select(p => (p.Model, p.Meshes))); break;
                case PartModel p: Meshes.Prepare([(p, p.Meshes)]); break;
                case BossModel b: Meshes.Prepare([(b.Part, b.Part.Meshes)]); break;
                case CodexModelAssets.ItemModel i: Meshes.Prepare([(i.Part, i.Part.Meshes)]); break;
            }
        }
        catch (Exception ex) { Godot.GD.PushWarning($"Model textures not prepared ahead: {ex.Message}"); }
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
    /// <param name="pose">A pose sampled on DSR's own skeleton (a seated NPC's); null stands them at rest.</param>
    public static Task<AssembledCharacter?> AssembleDsrFigureAsync(HumanFigure f, Pose? pose = null) => Task.Run(() =>
        _dsrOwn.Value is { } dsr ? dsr.Assemble(f.Head, f.Chest, f.Hands, f.Legs, f.Right, f.Left, pose, look: f.Look) : null);

    /// <summary>One item's part (DS3 model), off the main thread.</summary>
    public static async Task<PartModel?> ItemPartAsync(Game game, InventoryItem item)
    {
        if (Ds3Row(game, item) is not int row) return null;
        var assembler = await _assembler.ConfigureAwait(false);
        return assembler == null ? null : await Task.Run(() => assembler.ItemPart(item.Category, row)).ConfigureAwait(false);
    }
}
