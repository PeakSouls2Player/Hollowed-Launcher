using System.Numerics;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// Moves one game's parts onto another game's skeleton, bone by bone: each bone is carried to the matching bone, the
/// segment it starts (a limb, and the spine from the pelvis up to the head) turned to lie along the target's segment
/// and stretched to its length, and the trunk widened or narrowed to the target's shoulders and hips; then posed with
/// that skeleton's pose. A vertex weighted to several bones blends their fits (linear blend skinning), so armour keeps
/// its place on each bone: a point a third of the way down the source forearm lands a third of the way down the
/// target's. Bones the other skeleton lacks (cloth, ornaments, twist helpers it names differently) follow their nearest
/// mapped ancestor. Michael: "The armors need to scale properly to fit the skeletons of each game."
/// </summary>
public static class BodyFit
{
    // DS3's spine has three bones where DS1 and DS2 have two: DS3's chest (Spine2) is their Spine1, DS3's Spine1 rides along.
    static readonly Dictionary<string, string?> Alias = new Dictionary<string, string?> { ["Spine1"] = null, ["Spine2"] = "Spine1" }
        .Concat(Twists.Select(t => KeyValuePair.Create(t.Ds3, (string?)t.Old))).ToDictionary(p => p.Key, p => p.Value);
    // The other way (DS1's or DS2's parts on DS3's body): their chest (Spine1) is DS3's Spine2.
    static readonly Dictionary<string, string?> AliasToDs3 = new Dictionary<string, string?> { ["Spine1"] = "Spine2" }
        .Concat(Twists.Select(t => KeyValuePair.Create(t.Old, (string?)t.Ds3))).ToDictionary(p => p.Key, p => p.Value);

    // Twist bones, named differently: DS1's and DS2's LUpArmTwist / L_ForeTwist / LCalfTwist are DS3's L_UpArmTwist /
    // L_ForeArmTwist / L_CalfTwist. Unmatched, DSR's Hollow Soldier chest (its bare upper arms weighted to LUpArmTwist)
    // followed the clavicle and kept DSR's bind-pose arms: a second pair of arms standing out beside DS3's.
    static (string Old, string Ds3)[] Twists => [.. new[] { "L", "R" }.SelectMany(s => new[]
    {
        (s + "UpArmTwist", s + "_UpArmTwist"), (s + "_ForeTwist", s + "_ForeArmTwist"), (s + "CalfTwist", s + "_CalfTwist"),
    })];

    // The limb each twist bone lies along (either game's names), from joint to joint.
    static readonly Dictionary<string, (string Start, string End)> TwistSpan = new[] { "L", "R" }.SelectMany(c => new[]
    {
        (c + "UpArmTwist", (c + "_UpperArm", c + "_Forearm")), (c + "_UpArmTwist", (c + "_UpperArm", c + "_Forearm")),
        (c + "_ForeTwist", (c + "_Forearm", c + "_Hand")), (c + "_ForeArmTwist", (c + "_Forearm", c + "_Hand")),
        (c + "CalfTwist", (c + "_Calf", c + "_Foot")), (c + "_CalfTwist", (c + "_Calf", c + "_Foot")),
    }).ToDictionary(p => p.Item1, p => p.Item2);

    // Bones whose limb line (joint to the named bone further along) is matched between skeletons.
    static readonly Dictionary<string, string> Limb = new[] { "L", "R" }.SelectMany(c => new[]
    {
        (c + "_Clavicle", c + "_UpperArm"), (c + "_UpperArm", c + "_Forearm"), (c + "_Forearm", c + "_Hand"), (c + "_Hand", c + "_Finger2"),
        (c + "_Thigh", c + "_Calf"), (c + "_Calf", c + "_Foot"), (c + "_Foot", c + "_Toe0"),
        // Twist bones lie along their limb and take its turn and stretch (DS1/DS2 names, then DS3's).
        (c + "UpArmTwist", c + "_Forearm"), (c + "_ForeTwist", c + "_Hand"), (c + "CalfTwist", c + "_Foot"),
        (c + "_UpArmTwist", c + "_Forearm"), (c + "_UpArmTwist1", c + "_Forearm"), (c + "_ForeArmTwist", c + "_Hand"), (c + "_ForeArmTwist1", c + "_Hand"),
        (c + "_CalfTwist", c + "_Foot"), (c + "_CalfTwist1", c + "_Foot"), (c + "_ThighTwist", c + "_Calf"), (c + "_ThighTwist1", c + "_Calf"),
    }).ToDictionary(p => p.Item1, p => p.Item2);

    // The trunk, pelvis to head, in either game's names (DS3 has Spine1 and Spine2 where DS1 and DS2 have Spine1).
    static readonly string[] Trunk = ["Pelvis", "Spine", "Spine1", "Spine2", "Neck", "Head"];
    // Trunk bones widened to the target's shoulders, and to its hips.
    static readonly HashSet<string> Chest = ["Spine1", "Spine2", "Neck"], Hips = ["Pelvis", "Spine"];

    /// <param name="from">DS3's skeleton, which the parts are skinned to.</param>
    /// <param name="to">The skeleton to draw them on.</param>
    /// <param name="toDeltas">That skeleton's pose (<see cref="Pose.Solve"/> on <paramref name="to"/>).</param>
    /// <returns>Per DS3 bone, the matrix taking a DS3 bind-pose point to its place on the posed other body.</returns>
    /// <param name="toDs3">The parts are DS1's or DS2's and <paramref name="to"/> is DS3's skeleton (the spine bones named the other way round).</param>
    /// <param name="sameNames">Both skeletons name their bones the same way (DSR's parts on DS2's body): no aliasing.</param>
    /// <param name="fromDeltas">The same pose solved on <paramref name="from"/>: a bone <paramref name="to"/> has no counterpart for
    /// (DS3's skirt bones) keeps its own turn from its parent there. Without it such a bone rides on its parent as in the bind
    /// pose, and DS3's coat skirts, children of the thighs, splayed with DS2's legs.</param>
    public static IReadOnlyDictionary<string, Matrix4x4> Deltas(Skeleton from, Skeleton to, IReadOnlyDictionary<string, Matrix4x4> toDeltas, bool toDs3 = false,
        bool sameNames = false, IReadOnlyDictionary<string, Matrix4x4>? fromDeltas = null)
    {
        var alias = sameNames ? new Dictionary<string, string?>() : toDs3 ? AliasToDs3 : Alias;
        string? Target(string bone) => alias.TryGetValue(bone, out var a) ? a : to.World.ContainsKey(bone) ? bone : null;
        var root = toDeltas.TryGetValue("Pelvis", out var pd) && to.World.TryGetValue("Pelvis", out var pw) && from.World.TryGetValue("Pelvis", out var fw)
            ? Matrix4x4.CreateTranslation(pw.Translation - fw.Translation) * pd
            : Matrix4x4.Identity;
        // The next trunk bone above this one that has a counterpart (DS3's Spine1 has none in DS1 and DS2).
        string? TrunkNext(string bone)
        {
            int i = Array.IndexOf(Trunk, bone);
            if (i < 0) return null;
            for (int k = i + 1; k < Trunk.Length; k++)
                if (from.World.ContainsKey(Trunk[k]) && Target(Trunk[k]) is { } tk && to.World.ContainsKey(tk)) return Trunk[k];
            return null;
        }
        float Width(Skeleton s, string a, string b, bool target) =>
            s.World.TryGetValue(target ? Target(a) ?? a : a, out var ma) && s.World.TryGetValue(target ? Target(b) ?? b : b, out var mb)
                ? Vector3.Distance(ma.Translation, mb.Translation) : 0f;
        float Ratio(string a, string b)
        {
            float f = Width(from, a, b, false), t = Width(to, a, b, true);
            return f > 1e-4f && t > 1e-4f ? Math.Clamp(t / f, 0.85f, 1.2f) : 1f;
        }
        float shoulders = Ratio("L_UpperArm", "R_UpperArm"), hips = Ratio("L_Thigh", "R_Thigh");
        var fit = new Dictionary<string, Matrix4x4>();
        foreach (var bone in from.Order)
        {
            if (Target(bone) is not { } t || !toDeltas.TryGetValue(t, out var d))
            {
                string? p = from.Parent.TryGetValue(bone, out var pp) ? pp : null;
                var pf = p != null && fit.TryGetValue(p, out var f) ? f : root;
                // Its own turn from its parent in the source pose (DS3's skirts hang between the legs, not along a thigh).
                if (p != null && fromDeltas != null && fromDeltas.TryGetValue(bone, out var db) && fromDeltas.TryGetValue(p, out var dp)
                    && Matrix4x4.Invert(dp, out var idp))
                    pf = db * idp * pf;
                fit[bone] = pf;
                continue;
            }
            var p3 = from.World[bone].Translation;
            var pt = to.World[t].Translation;
            // A twist bone goes as far down its limb as it lies in the source, not where the other game put its own: DS3's
            // calf and forearm twists are halfway down, DS1's and DS2's at the knee and elbow. Carried to the knee, DS3's shin
            // stepped in under the trouser cuff on DSR's and DS2's bodies, and the forearm stood out in a cuff.
            if (TwistSpan.TryGetValue(bone, out var span) && from.World.TryGetValue(span.Start, out var s3) && from.World.TryGetValue(span.End, out var e3)
                && Target(span.Start) is { } ts && Target(span.End) is { } te && to.World.TryGetValue(ts, out var st) && to.World.TryGetValue(te, out var et))
            {
                var along = e3.Translation - s3.Translation;
                if (along.LengthSquared() > 1e-8f)
                    pt = Vector3.Lerp(st.Translation, et.Translation, Math.Clamp(Vector3.Dot(p3 - s3.Translation, along) / along.LengthSquared(), 0f, 1f));
            }
            var shape = Matrix4x4.Identity;
            if ((Limb.TryGetValue(bone, out var child) || TrunkNext(bone) is { } next && (child = next) != null)
                && from.World.TryGetValue(child, out var c3) && Target(child) is { } tc && to.World.TryGetValue(tc, out var ct))
            {
                var a = c3.Translation - p3;
                var b = ct.Translation - pt;
                if (a.LengthSquared() > 1e-8f && b.LengthSquared() > 1e-8f)
                {
                    var dir = Vector3.Normalize(b);
                    float s = Math.Clamp(b.Length() / a.Length(), 0.8f, 1.25f);
                    // Stretch along the limb only: v + (s - 1)(v.dir)dir.
                    var stretch = Matrix4x4.Identity + new Matrix4x4(
                        dir.X * dir.X, dir.X * dir.Y, dir.X * dir.Z, 0,
                        dir.Y * dir.X, dir.Y * dir.Y, dir.Y * dir.Z, 0,
                        dir.Z * dir.X, dir.Z * dir.Y, dir.Z * dir.Z, 0,
                        0, 0, 0, 0) * (s - 1);
                    shape = Matrix4x4.CreateFromQuaternion(FromTo(a, b)) * stretch;
                }
            }
            // Wider or narrower in the trunk: across the shoulders for the chest, across the hips below it.
            float wide = Chest.Contains(bone) ? shoulders : Hips.Contains(bone) ? hips : 1f;
            if (wide != 1f) shape *= Matrix4x4.CreateScale(wide, 1f, 1f);
            fit[bone] = Matrix4x4.CreateTranslation(-p3) * shape * Matrix4x4.CreateTranslation(pt) * d;
        }
        return fit;
    }

    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        a = Vector3.Normalize(a);
        b = Vector3.Normalize(b);
        float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        if (dot > 0.99999f) return Quaternion.Identity;
        var axis = Vector3.Cross(a, b);
        if (axis.LengthSquared() < 1e-12f) axis = Math.Abs(a.X) < 0.9f ? Vector3.Cross(a, Vector3.UnitX) : Vector3.Cross(a, Vector3.UnitY);
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot));
    }
}

/// <summary>
/// The character drawn on DS1's or DS2's body: the same DS3 armor, weapons and bare skin as the DS3 view, fitted to
/// that game's skeleton (<see cref="BodyFit"/>), with that game's stock head in place of DS3's face and hair.
/// </summary>
public sealed class FittedCharacterAssembler
{
    // Above this (mesh middle, bind pose) FC_M_0000 is DS3s head; its neck and body skin stay and meet the other head.
    const float HeadLine = 1.52f;
    readonly Ds3CharacterAssembler _home;
    readonly Skeleton _skeleton;
    readonly Func<IReadOnlyList<PartModel>> _head;

    /// <param name="home">DS3's assembler: armor, weapons and body come from it.</param>
    /// <param name="skeleton">The other game's player skeleton.</param>
    /// <param name="head">That game's head parts (face, hair), skinned to <paramref name="skeleton"/>.</param>
    public FittedCharacterAssembler(Ds3CharacterAssembler home, Skeleton skeleton, Func<IReadOnlyList<PartModel>> head)
    {
        _home = home;
        _skeleton = skeleton;
        _head = head;
    }

    public Skeleton Skeleton => _skeleton;

    /// <summary>
    /// The body's own bone moves for a pose with these weapons, as the fitted pieces are placed by: the hands closed around
    /// what DS3 says they hold, an empty arm relaxed on the standing idle. The body's own bare parts kept under fitted pieces
    /// are skinned with the same moves (<see cref="PartFill.Repose"/>): posed by the other game's assembler, which does not
    /// know DS3's weapon ids, DS2's bare forearm hung beside the Lothric Knight's raised gauntlet.
    /// </summary>
    public IReadOnlyDictionary<string, Matrix4x4> BodyDeltas(Pose pose, int? rightWeapon, int? leftWeapon)
    {
        pose = _home.Holding(pose, rightWeapon, leftWeapon);
        IReadOnlyDictionary<string, Matrix4x4> deltas = pose.ForHands(_home.Holds(rightWeapon), _home.Holds(leftWeapon)).Solve(_skeleton);
        if (!Ds3CharacterAssembler.IsStandingIdle(pose)) return deltas;
        var relaxed = new Dictionary<string, Matrix4x4>(deltas);
        PoseHands.Relax(relaxed, _skeleton, !_home.Holds(rightWeapon), !_home.Holds(leftWeapon));
        return relaxed;
    }

    /// <param name="pose">A pose for this body (one sampled on DS3, carried over with <see cref="Pose.Retarget"/>).</param>
    /// <param name="ownHead">Keep DS3's own head (the save's face, hair and skin) instead of that game's stock head: the whole
    /// character is DS3's, fitted, with no seam at the neck and one skin tone (a DS3 character drawn in another world).</param>
    public AssembledCharacter Assemble(int? head, int? chest, int? hands, int? legs, int? rightWeapon, int? leftWeapon, Pose pose,
        Appearance? look = null, bool ownHead = false)
    {
        // DS3's own pose, for the bones this body has no counterpart for (BodyFit's fromDeltas: the skirts).
        var source = pose.Source;
        // The hands closed around what they hold (a staff in the left hand is not gripped like a shield); an empty hand keeps the idle hand.
        var deltas = BodyDeltas(pose, rightWeapon, leftWeapon);
        pose = _home.Holding(pose, rightWeapon, leftWeapon);
        var ds3 = _home.Skeleton;
        if (ds3 == null) return new AssembledCharacter([], ["DS3 skeleton (chr\\c0000.chrbnd.dcx) not found"], look);
        var fit = BodyFit.Deltas(ds3, _skeleton, deltas,
            fromDeltas: source != null ? _home.Solve(source, _home.Holds(rightWeapon), _home.Holds(leftWeapon)) : null);
        var built = _home.Assemble(head, chest, hands, legs, rightWeapon, leftWeapon, pose, look, fit);
        if (ownHead) return built;

        var parts = new List<PlacedPart>();
        foreach (var p in built.Parts)
        {
            if (p.Role.StartsWith("FG_", StringComparison.OrdinalIgnoreCase) || p.Role.StartsWith("HR_", StringComparison.OrdinalIgnoreCase)) continue;
            if (p.Role != "Face") { parts.Add(p); continue; }
            // Keep FC_M_0000's body; its head is replaced. Judged on the bind-pose mesh.
            var keep = Enumerable.Range(0, p.VisibleMeshes.Count).Where(i => MidHeight(p.Model.Meshes[p.VisibleMeshes[i]]) < HeadLine).ToList();
            parts.Add(p with { Role = "Body", VisibleMeshes = keep.Select(i => p.VisibleMeshes[i]).ToList(), Meshes = keep.Select(i => p.Meshes[i]).ToList() });
        }

        // The helmet as worn on this body, to tell which parts of the head it covers.
        var helm = built.Parts.FirstOrDefault(p => p.Role == "Head") is { } h
            ? new HelmCover(new PartModel { Name = h.Model.Name, Meshes = h.Meshes, Materials = h.Model.Materials, Textures = h.Model.Textures })
            : null;
        foreach (var model in _head())
        {
            var meshes = new List<PartMesh>();
            var visible = new List<int>();
            for (int i = 0; i < model.Meshes.Count; i++)
            {
                var m = model.Meshes[i];
                var (pos, nrm, tan) = Pose.Skin(m, model.NodeNames, deltas, model.NodeParents);
                var posed = m with { Positions = pos, Normals = nrm, Tangents = tan };
                if (helm != null)
                {
                    // Hair pokes through helmets; the rest shows where the helmet leaves it bare.
                    if (IsHair(model, m) || helm.Covers(HelmCover.Sample(posed).ToList())) continue;
                }
                meshes.Add(posed);
                visible.Add(i);
            }
            parts.Add(new PlacedPart("Face", model, Matrix4x4.Identity, visible, meshes));
        }
        return new AssembledCharacter(parts, built.Notes, look);
    }

    static float MidHeight(PartMesh m)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 1; i < m.Positions.Length; i += 3)
        {
            lo = Math.Min(lo, m.Positions[i]);
            hi = Math.Max(hi, m.Positions[i]);
        }
        return (lo + hi) / 2;
    }

    static bool IsHair(PartModel part, PartMesh mesh) =>
        mesh.Material < part.Materials.Count && part.Materials[mesh.Material].Mtd.Contains("Hair", StringComparison.OrdinalIgnoreCase)
        && !part.Materials[mesh.Material].Mtd.Contains("decal", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// One character built from two: a game's own build with some of its pieces (by role: Head, Chest, Hands, Legs,
/// RightWeapon, LeftWeapon) taken from another build, for gear the first could not draw.
/// </summary>
public static class PartFill
{
    static readonly HashSet<string> Gear = ["Head", "Chest", "Hands", "Legs", "RightWeapon", "LeftWeapon"];

    /// <summary>
    /// <paramref name="own"/> with <paramref name="roles"/> from <paramref name="fill"/>. A helmet taken from the fill
    /// carries none of the own game's hiding flags, so the own head's hair (it pokes through helmets) and the head skin
    /// the helmet covers are hidden here, as <see cref="FittedCharacterAssembler"/> does for its head: before, DSR's hair
    /// drew through a filled-in hood as white strands either side of the face.
    /// </summary>
    public static AssembledCharacter Replace(AssembledCharacter own, AssembledCharacter fill, IReadOnlySet<string> roles,
        IEnumerable<string> notes, Appearance? look)
    {
        var helm = roles.Contains("Head") ? fill.Parts.FirstOrDefault(p => p.Role == "Head") : null;
        var cover = helm != null ? new HelmCover(new PartModel { Name = helm.Model.Name, Meshes = helm.Meshes, Materials = helm.Model.Materials, Textures = helm.Model.Textures }) : null;
        var parts = new List<PlacedPart>();
        foreach (var p in own.Parts)
        {
            if (roles.Contains(p.Role)) continue;
            if (cover == null || cover.IsEmpty || Gear.Contains(p.Role)) { parts.Add(p); continue; }
            var keep = Enumerable.Range(0, p.Meshes.Count)
                .Where(i => !IsHair(p.Model, p.Meshes[i]) && !cover.Covers(HelmCover.Sample(p.Meshes[i]).ToList())).ToList();
            if (keep.Count == p.Meshes.Count) parts.Add(p);
            else if (keep.Count > 0) parts.Add(p with { VisibleMeshes = keep.Select(i => p.VisibleMeshes[i]).ToList(), Meshes = keep.Select(i => p.Meshes[i]).ToList() });
        }
        var filled = fill.Parts.Where(p => roles.Contains(p.Role)).ToList();
        // The own body's bare part for a slot a piece from elsewhere fills (DS2's bd/am/lg_1001, DSR's model 0) stays under
        // it, less what the piece covers: a piece made for a body that draws its own skin beneath (DS3's Loincloth over
        // FC_M_0000's legs) left the thighs empty on DS2's and DSR's bodies.
        foreach (var p in own.Parts)
            if (roles.Contains(p.Role) && p.Role is "Chest" or "Hands" or "Legs" && IsBare(p.Model.Name)
                && BakedSkin.HideUnder(p with { Role = "Bare" + p.Role }, filled.Where(f => f.Role == p.Role)) is { } under)
                parts.Add(under);
        parts.AddRange(filled);
        return new AssembledCharacter(parts, notes.ToList(), own.Look ?? look);
    }

    /// <summary>
    /// <paramref name="own"/> with its body's bare chest, arms and legs (from <paramref name="bare"/>, the same body and pose
    /// with no armour) kept under each piece in those slots, less what the piece covers. DS3's pieces are made over DS3's
    /// whole bare body (FC_M_0000) and carry no skin of their own: ported to DS2's or DSR's body, the Loincloth drew a
    /// cloth and two boots with nothing between them.
    /// </summary>
    public static AssembledCharacter WithBareUnder(AssembledCharacter own, AssembledCharacter bare)
    {
        var parts = new List<PlacedPart>();
        // Not under gauntlets: DS3 hides its body's forearms under every gauntlet, which covers forearm and hand whole. The other
        // body's bare forearm kept under one stood out beside it wherever the two arms differ (DS2's beside the Lothric Knight's
        // gauntlet, raised around a sword: a second, bare forearm).
        foreach (var role in new[] { "Chest", "Legs" })
        {
            var pieces = own.Parts.Where(p => p.Role == role && p.Meshes.Count > 0 && !IsBare(p.Model.Name)).ToList();
            if (pieces.Count == 0 || own.Parts.Any(p => p.Role == "Bare" + role)) continue;
            // The arm between a chest's sleeve and a gauntlet's cuff (DS2's elbow under the Lothric Knight's) is covered by the two.
            var gauntlets = role == "Chest"
                ? own.Parts.Where(p => p.Role == "Hands" && p.Meshes.Count > 0 && !IsBare(p.Model.Name)).ToList() : [];
            foreach (var b in bare.Parts.Where(p => p.Role == role && IsBare(p.Model.Name)))
                if (BakedSkin.HideUnder(b with { Role = "Bare" + role }, pieces) is { } under
                    && BakedSkin.HideBetween(under, pieces, gauntlets) is { } shown)
                    parts.Add(shown);
        }
        return parts.Count == 0 ? own : own with { Parts = [.. parts, .. own.Parts] };
    }

    /// <summary>A part skinned to a body, posed again with that body's bone moves <paramref name="deltas"/> (from its bind pose).</summary>
    public static PlacedPart Repose(PlacedPart part, IReadOnlyDictionary<string, Matrix4x4> deltas) => part with
    {
        Meshes = part.VisibleMeshes.Select(i =>
        {
            var m = part.Model.Meshes[i];
            var (pos, nrm, tan) = Pose.Skin(m, part.Model.NodeNames, deltas, part.Model.NodeParents);
            return m with { Positions = pos, Normals = nrm, Tangents = tan };
        }).ToList(),
    };

    /// <summary>A game's bare body part: DS2's model 1001, DSR's and DS3's model 0.</summary>
    static bool IsBare(string model) =>
        model.Contains("_1001", StringComparison.OrdinalIgnoreCase) || model.EndsWith("_0000", StringComparison.OrdinalIgnoreCase)
        || model.Contains("_0000_", StringComparison.OrdinalIgnoreCase);

    internal static bool IsHair(PartModel part, PartMesh mesh) =>
        mesh.Material < part.Materials.Count && part.Materials[mesh.Material].Mtd.Contains("Hair", StringComparison.OrdinalIgnoreCase)
        && !part.Materials[mesh.Material].Mtd.Contains("decal", StringComparison.OrdinalIgnoreCase);
}
