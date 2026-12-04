using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

public class PreviewMapTests
{
    static readonly PreviewItemMap Map = new();

    [Fact]
    public void Ds3_ids_pass_through() => Assert.Equal(2000000, Map.ToDs3(Game.Ds3, ItemCategory.Weapon, 2000000, "Longsword"));

    [Fact]
    public void Ds2_weapons_use_bonfire_collection_rows() => Assert.Equal(40000000, Map.ToDs3(Game.Ds2, ItemCategory.Weapon, 1000000, "Dagger"));

    [Fact]
    public void Ds2_armor_item_ids_are_armor_rows_plus_ten_million()
    {
        // Seen in Michael's DS2 save: Tseldora Cap is item 22460100; ds2-armor-rows.tsv lists ArmorParam 12460100.
        Assert.Equal(120208000, Map.ToDs3(Game.Ds2, ItemCategory.Armor, 22460100, "Tseldora Cap"));
        Assert.Equal(120406000, Map.ToDs3(Game.Ds2, ItemCategory.Armor, 27440103, "Hard Leather Boots"));
    }

    [Fact]
    public void Dsr_items_go_through_ds2()
    {
        // DSR Dagger 100000 -> DS2 1000000 (Echoes item map) -> DS3 40000000 (Bonfire Collection rows).
        Assert.Equal(40000000, Map.ToDs3(Game.Dsr, ItemCategory.Weapon, 100000, "Dagger"));
    }

    [Fact]
    public void Rings_and_goods_have_no_model() => Assert.Null(Map.ToDs3(Game.Ds2, ItemCategory.Ring, 40010000, "Ring"));
}

/// <summary>
/// Runs against real DS3 files when DSC_DS3_DATA (an unpacked DS3 folder with parts\ and chr\) and DSC_DS3_REGULATION
/// (Data0.bdt) are set; returns early otherwise, since game files are never in the repo.
/// </summary>
public class Ds3AssemblyTests
{
    static (string Data, string Regulation)? Files()
    {
        string? data = Environment.GetEnvironmentVariable("DSC_DS3_DATA");
        string? reg = Environment.GetEnvironmentVariable("DSC_DS3_REGULATION");
        return data != null && reg != null && Directory.Exists(data) && File.Exists(reg) ? (data, reg) : null;
    }

    [Theory]
    [InlineData(54000000)]   // Black Knight Helm: open below the brow guard, its row hides the mouth and chin (group 1)
    [InlineData(85000000)]   // Silver Knight Helm: its row hides the lower face (group 0)
    public void A_ds3_helm_hides_every_face_group_its_row_hides(int helm)
    {
        if (Files() is not var (data, reg)) return;
        var table = new Ds3ModelTable(reg);
        var c = new Ds3CharacterAssembler([data], table).Assemble(helm, null, null, null, null, null, null, Appearance.Default);
        var hidden = table.Armor(helm)!.HiddenGroups.ToHashSet();
        foreach (var p in c.Parts.Where(p => p.Role == "Face" || p.Role.StartsWith("FG_")))
            Assert.DoesNotContain(p.VisibleMeshes, i => hidden.Contains(p.Model.Meshes[i].MaskGroup));
    }

    [Fact]
    public void Knight_set_assembles_with_masks_and_hand_bones()
    {
        if (Files() is not var (data, reg)) return;
        var assembler = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg));
        var c = assembler.Assemble(21000000, 21001000, 21002000, 21003000, 2000000, null);
        Assert.Empty(c.Notes);
        Assert.Equal(["Head", "Chest", "Hands", "Legs", "RightWeapon"], c.Parts.Select(p => p.Role).Where(r => r is not ("Face" or "FG_A_0100" or "FG_A_1500" or "FG_A_1600" or "FG_A_2001" or "HR_A_0001")));
        // A closed helm hides the face, eyes, brows and hair entirely.
        Assert.All(c.Parts.Where(p => p.Role.StartsWith("FG_A_15") || p.Role.StartsWith("HR_")), p => Assert.Empty(p.VisibleMeshes));

        // The chest's Mask54/55 hide the leggings' #54#/#55# meshes (the parts under the skirt).
        var legs = c.Parts.Single(p => p.Role == "Legs");
        Assert.DoesNotContain(legs.VisibleMeshes, i => legs.Model.Meshes[i].MaskGroup is 54 or 55);
        // A helmet hides the face's head groups.
        var face = c.Parts.Single(p => p.Role == "Face");
        Assert.DoesNotContain(face.VisibleMeshes, i => face.Model.Meshes[i].MaskGroup is 3 or 4);

        // In bind pose the sword hangs from R_Weapon with the arm out: the character's right hand is at +X in Godot
        // space (mirrored from FromSoftware's -X).
        var bind = assembler.Assemble(21000000, 21001000, 21002000, 21003000, 2000000, null, Pose.Bind);
        var sword = bind.Parts.Single(p => p.Role == "RightWeapon");
        Assert.InRange(sword.Transform.Translation.X, 0.5f, 0.7f);
        Assert.InRange(sword.Transform.Translation.Y, 0.8f, 1.1f);
        // The rest pose lowers the arms: the hand comes in towards the hip and down.
        var rest = c.Parts.Single(p => p.Role == "RightWeapon").Transform.Translation;
        Assert.InRange(rest.X, 0.15f, 0.45f);
        Assert.True(rest.Y < 0.9f, $"hand at {rest}");
        Assert.NotNull(c.Parts.Single(p => p.Role == "Head").Model.Materials[0].Albedo);
    }

    [Fact]
    public void Bare_character_shows_the_skin()
    {
        if (Files() is not var (data, reg)) return;
        var c = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg)).Assemble(null, null, null, null, null, null);
        Assert.DoesNotContain(c.Parts, p => p.Role is "Head" or "Chest" or "Hands" or "Legs");
        var face = c.Parts.Single(p => p.Role == "Face");
        Assert.True(face.VisibleMeshes.Count > 12);
        // The body-hair layer drawn over the skin is left out, and the skin has its texture from common_body.tpf.
        Assert.DoesNotContain(face.VisibleMeshes, i => face.Model.Materials[face.Model.Meshes[i].Material].Mtd.Contains("ChrCustom_Hair"));
        Assert.Contains(face.VisibleMeshes, i => face.Model.Materials[face.Model.Meshes[i].Material].Albedo == "fc_m_0000_a");
        // With no helmet the face, eyes and eyebrows show.
        Assert.All(c.Parts.Where(p => p.Role.StartsWith("FG_A_")), p => Assert.NotEmpty(p.VisibleMeshes));
    }

    [Fact]
    public void Empty_hands_keep_the_clips_own_hand()
    {
        if (Files() is not var (data, reg)) return;
        var skeleton = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg)).Skeleton!;
        var idle = Pose.Ds3Idle;
        var empty = idle.ForHands(rightHolds: false, leftHolds: false).Solve(skeleton);
        var held = idle.Solve(skeleton);
        static float Diff(System.Numerics.Matrix4x4 a, System.Numerics.Matrix4x4 b) =>
            new[] { a.M11 - b.M11, a.M12 - b.M12, a.M13 - b.M13, a.M21 - b.M21, a.M22 - b.M22, a.M23 - b.M23, a.M31 - b.M31, a.M32 - b.M32, a.M33 - b.M33 }.Max(MathF.Abs);
        // An empty hand is where the clip put it; a hand that holds something is turned to its grip, as before.
        Assert.True(Diff(empty["R_Hand"], idle.Placed["R_Hand"]) < 1e-4f, "empty right hand turned");
        Assert.True(Diff(held["R_Hand"], idle.Placed["R_Hand"]) > 0.05f, "held right hand not turned to the grip");
        Assert.True(Diff(idle.ForHands(true, false).Solve(skeleton)["R_Hand"], held["R_Hand"]) < 1e-4f, "held hand changed");
    }

    [Fact]
    public void Empty_arms_hang_nearer_the_body_with_a_bent_elbow()
    {
        if (Files() is not var (data, reg)) return;
        var skeleton = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg)).Skeleton!;
        var solved = Pose.Ds3Idle.ForHands(false, true).Solve(skeleton);
        var relaxed = new Dictionary<string, System.Numerics.Matrix4x4>(solved);
        PoseHands.Relax(relaxed, skeleton, rightEmpty: true, leftEmpty: false);
        System.Numerics.Vector3 At(IReadOnlyDictionary<string, System.Numerics.Matrix4x4> d, string b) =>
            System.Numerics.Vector3.Transform(skeleton.World[b].Translation, d[b]);
        // The empty right hand comes in toward the body's centre line; the held left arm is untouched.
        Assert.True(MathF.Abs(At(relaxed, "R_Hand").X) < MathF.Abs(At(solved, "R_Hand").X) - 0.03f, "right hand not lowered");
        Assert.Equal(solved["L_Hand"], relaxed["L_Hand"]);
        Assert.Equal(solved["L_Forearm"], relaxed["L_Forearm"]);
        // The shoulder stays put and the bones keep their lengths (the twist bones turned with them).
        Assert.True(System.Numerics.Vector3.Distance(At(relaxed, "R_UpperArm"), At(solved, "R_UpperArm")) < 1e-4f);
        Assert.Equal(System.Numerics.Vector3.Distance(At(solved, "R_Forearm"), At(solved, "R_Hand")),
            System.Numerics.Vector3.Distance(At(relaxed, "R_Forearm"), At(relaxed, "R_Hand")), 3);
        Assert.Equal(System.Numerics.Vector3.Distance(At(solved, "R_UpperArm"), At(solved, "R_Forearm")),
            System.Numerics.Vector3.Distance(At(relaxed, "R_UpperArm"), At(relaxed, "R_Forearm")), 3);
    }

    [Fact]
    public void The_head_box_sits_on_the_shoulders_and_holds_the_face()
    {
        if (Files() is not var (data, reg)) return;
        var c = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg)).Assemble(null, null, null, null, null, null);
        var frame = CharacterBounds.HeadFrame(c, withHelm: false);
        Assert.NotNull(frame);
        var (centre, half) = frame!.Value;
        // DS3's head stands about 1.5-1.8 m up and is 20-35 cm tall; its centre is near the middle of the body left to right.
        Assert.InRange(centre.Y, 1.45f, 1.8f);
        Assert.InRange(half * 2, 0.15f, 0.4f);
        Assert.InRange(centre.X, -0.08f, 0.08f);
    }

    [Fact]
    public void Weapons_are_held_blade_down_and_forward()
    {
        if (Files() is not var (data, reg)) return;
        // Long Sword in the right hand: its blade is the weapon's -Y, and the character faces -Z.
        foreach (var pose in new[] { Pose.Rest, Pose.Ds3Idle })
        {
            var c = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg)).Assemble(null, null, null, null, 2010000, null, pose);
            if (c.Parts.SingleOrDefault(p => p.Role == "RightWeapon") is not { } sword) return;
            var blade = -new System.Numerics.Vector3(sword.Transform.M21, sword.Transform.M22, sword.Transform.M23);
            Assert.True(blade.Y < -0.3f, $"{pose.Name} blade {blade}");
            Assert.True(blade.Z < -0.3f, $"{pose.Name} blade {blade}");
            Assert.InRange(sword.Transform.Translation.X, 0.15f, 0.45f);
        }
    }

    [Fact]
    public void Bonfire_sit_puts_the_hips_near_the_floor_and_the_weapons_down()
    {
        var sit = Pose.BonfireSit;
        Assert.True(sit.HidesWeapons);
        var hips = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(0, 0.97f, 0), sit.Placed["Pelvis"]);
        Assert.InRange(hips.Y, 0.03f, 0.2f);
    }

    [Fact]
    public void Idle_pose_comes_from_DS3s_own_clip()
    {
        var idle = Pose.Ds3Idle;
        Assert.True(idle.Placed.Count > 100, $"{idle.Placed.Count} bones");
        // The right hand uses the hand-made grip; the left holds on the clip's own bone, the model turned half round about
        // its X as the game attaches it (read straight, the bones hold blades backwards and shields inside-out).
        Assert.True(idle.HandsFollowGrips);
        Assert.Equal(Pose.Rest.Grips["R_Weapon"], idle.Grips["R_Weapon"]);
        Assert.Equal(Pose.Ds3IdleLeftGrip, idle.Grips["L_Weapon"]);
        Assert.True(idle.LeftFromClip);
        // The clip's whole-body turn is taken out: the root stays put.
        Assert.Equal(System.Numerics.Matrix4x4.Identity, idle.Placed["Master"]);
        // Arms come down from the bind pose's A: the right hand (Godot +X) drops and moves in.
        var hand = new System.Numerics.Vector3(0.534f, 1.029f, 0.016f);
        var posed = System.Numerics.Vector3.Transform(hand, idle.Placed["R_Hand"]);
        Assert.InRange(posed.Y, 0.8f, 0.95f);
        Assert.InRange(posed.X, 0.25f, 0.45f);
    }

    [Fact]
    public void Only_empty_hands_lose_their_grip()
    {
        var idle = Pose.Ds3Idle;
        Assert.Same(idle, idle.ForHands(true, true));
        var right = idle.ForHands(rightHolds: false, leftHolds: true);
        Assert.False(right.Grips.ContainsKey("R_Weapon"));
        Assert.Equal(idle.Grips["L_Weapon"], right.Grips["L_Weapon"]);
        Assert.Same(idle.Placed, right.Placed);
        // Weapons put down (the bonfire sit): both hands are empty whatever is equipped.
        Assert.Empty(Pose.BonfireSit.ForHands(true, true).Grips);
        // A pose that does not turn hands to grips (the hand-made rest) is left as it is.
        Assert.Same(Pose.Rest, Pose.Rest.ForHands(false, false));
    }

    [Fact]
    public void Appearance_names_the_head_parts_and_skips_empty_ones()
    {
        var look = Appearance.Default with { Hair = 6, Beard = 3, Brow = 0 };
        Assert.Equal(["FG_A_0100", "FG_A_1500", "FG_A_1600", "FG_A_3003", "HR_A_0006"], look.HeadParts());
        Assert.Equal(look.HairColor, look.ColorOf("hr_a_0006"));
        Assert.Null(look.ColorOf("FC_M_0000"));
    }

    [Fact]
    public void Ds2_gear_map_prefers_DS2s_own_model_for_shared_weapons()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dsc-gearmap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "ds3-to-ds2-armor.tsv"),
                "ds3Id\tname\tslot\tds3Model\tgender\tresult\tds2Item\tds2Name\tds2ArmorParam\tds2Model\n19502000\tKnight Gauntlets\t2\t1950\t4\tshared\t21050102\tKnight Gauntlets\t11050102\t1050\n");
            File.WriteAllText(Path.Combine(dir, "ds3-to-ds2-weapons.tsv"),
                "ds3Id\tname\tkind\thow\tds2Model\ttemplateModel\n2010000\tLong Sword\tmelee\tsame weapon in DS2\t7811\t1220\n21040000\tKnight Shield\tshield\tclass: medium shield\t9024\t1127\n");
            var map = new Ds2GearMap(dir);
            Assert.Equal(1050, map.Armor(19502000));
            Assert.Equal([1220, 7811], map.Weapon(2010105)!.Value.Models);
            Assert.True(map.Weapon(21040000)!.Value.Shield);
            Assert.Equal(9024, map.Weapon(21040000)!.Value.Models[0]);
        }
        finally { Directory.Delete(dir, true); }
    }
}
