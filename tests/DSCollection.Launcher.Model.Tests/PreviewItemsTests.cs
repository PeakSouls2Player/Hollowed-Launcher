using System.Numerics;
using DSCollection.Launcher.Model.Models;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>How items sit on the preview character: grips per kind of item, rigid meshes in their node's space, texture lookups.</summary>
public class PreviewItemsTests
{
    static Vector3 Axis(Matrix4x4 m, int row) => row switch
    {
        0 => new(m.M11, m.M12, m.M13),
        1 => new(m.M21, m.M22, m.M23),
        _ => new(m.M31, m.M32, m.M33),
    };

    [Fact]
    public void Left_hand_weapons_and_catalysts_are_held_as_the_right_hand_holds_them_mirrored()
    {
        var pose = Pose.Rest.Holding(HeldKind.Weapon, HeldKind.Catalyst);
        var right = pose.Grips["R_Weapon"];
        var left = pose.Grips["L_Weapon"];
        // The blade (the item's Y) points the same way but across the body: X mirrored.
        var ry = Axis(right, 1);
        var ly = Axis(left, 1);
        Assert.Equal(-ry.X, ly.X, 3);
        Assert.Equal(ry.Y, ly.Y, 3);
        Assert.Equal(ry.Z, ly.Z, 3);
        // Still a rotation (a model is never turned inside out).
        Assert.Equal(1f, Matrix4x4.Identity.GetDeterminant(), 3);
        Assert.Equal(1f, left.GetDeterminant(), 3);
    }

    [Fact]
    public void Shields_keep_the_shield_grip_and_greatshields_stand_on_their_long_axis()
    {
        var shield = Pose.Rest.Grips["L_Weapon"];
        Assert.Equal(shield, Pose.Rest.Holding(HeldKind.Weapon, HeldKind.Shield).Grips["L_Weapon"]);
        Assert.Same(Pose.Rest, Pose.Rest.Holding(HeldKind.Weapon, HeldKind.Unknown));
        var great = Pose.Rest.Holding(HeldKind.Unknown, HeldKind.Greatshield).Grips["L_Weapon"];
        // The face (Z) stays where the shield's was; the long Y axis takes the shield's upright X.
        Assert.True(Vector3.Dot(Axis(great, 2), Axis(shield, 2)) > 0.999f);
        Assert.True(Vector3.Dot(Axis(great, 1), Axis(shield, 0)) > 0.99f);
        Assert.True(Axis(great, 1).Y > 0.5f, "a greatshield stands upright");
    }

    [Fact]
    public void Holding_again_starts_from_the_poses_own_shield_grip()
    {
        var once = Pose.Rest.Holding(HeldKind.Weapon, HeldKind.Greatshield);
        var twice = once.Holding(HeldKind.Weapon, HeldKind.Greatshield);
        Assert.Equal(once.Grips["L_Weapon"], twice.Grips["L_Weapon"]);
        // And back to a shield: the original grip, not a turned one.
        Assert.Equal(Pose.Rest.Grips["L_Weapon"], twice.Holding(HeldKind.Weapon, HeldKind.Shield).Grips["L_Weapon"]);
        // Hands that follow the grips close around the new one too.
        Assert.True(Pose.Ds3Idle.Holding(HeldKind.Weapon, HeldKind.Catalyst).HandsFollowGrips);
    }

    static PartModel Stick(float length) => new()
    {
        Name = "stick", Materials = [], Textures = new Dictionary<string, byte[]>(),
        Meshes = [new PartMesh(0, [0, 0.2f, 0, 0, -length, 0, 0.02f, -length, 0], new float[9], new float[6], [0, 1, 2], -1, new int[12], new float[12], new float[12])],
    };

    [Fact]
    public void A_long_weapon_rests_its_tip_on_the_floor_and_a_short_one_is_left_alone()
    {
        var at = Pose.Rest.Grips["R_Weapon"];
        at.Translation = new Vector3(0.3f, 0.8f, -0.1f);
        Assert.Equal(at, Pose.RestOnFloor(at, Stick(0.5f)));
        var halberd = Pose.RestOnFloor(at, Stick(2.2f));
        Assert.NotEqual(at, halberd);
        Assert.Equal(at.Translation, halberd.Translation);
        float lowest = Vector3.Transform(new Vector3(0, -2.2f, 0), halberd).Y;
        Assert.InRange(lowest, 0.0f, 0.05f);
        Assert.Equal(1f, halberd.GetDeterminant(), 3);
    }

    /// <summary>A 16x16 DXT5 DDS (16 blocks) whose first <paramref name="clearBlocks"/> blocks have alpha endpoints of 20.</summary>
    static byte[] Dxt5(int clearBlocks)
    {
        var dds = new byte[128 + 16 * 16];
        "DDS "u8.CopyTo(dds);
        BitConverter.GetBytes(16).CopyTo(dds, 12);
        BitConverter.GetBytes(16).CopyTo(dds, 16);
        "DXT5"u8.CopyTo(dds.AsSpan(84));
        for (int i = 0; i < 16; i++) dds[128 + i * 16] = dds[128 + i * 16 + 1] = (byte)(i < clearBlocks ? 20 : 255);
        return dds;
    }

    [Fact]
    public void A_ds2_diffuse_whose_alpha_is_data_is_not_cut_out()
    {
        Assert.True(AlbedoAlpha.IsPortData("P_WP[ARSN].mtd", "wp_5220_m_d", Dxt5(13)));
        // A real mask (mostly solid with holes), a DS3-named albedo, or an explicit alpha material keep the cut.
        Assert.False(AlbedoAlpha.IsPortData("P_WP[ARSN].mtd", "wp_5220_m_d", Dxt5(6)));
        Assert.False(AlbedoAlpha.IsPortData("P_WP[ARSN].mtd", "wp_a_0201_a", Dxt5(13)));
        Assert.False(AlbedoAlpha.IsPortData("P_WP[ARSN]_Alp.mtd", "wp_5220_m_d", Dxt5(13)));
        Assert.False(AlbedoAlpha.IsPortData("P_WP[ARSN].mtd", "wp_5220_m_d", null));
    }

    [Theory]
    [InlineData(12, 48, HeldKind.Shield)]
    [InlineData(12, 47, HeldKind.Greatshield)]
    [InlineData(8, 41, HeldKind.Catalyst)]
    [InlineData(10, 44, HeldKind.Bow)]
    [InlineData(11, 46, HeldKind.Bow)]
    [InlineData(1, 20, HeldKind.Weapon)]
    public void Weapon_rows_tell_their_kind_by_category_and_stance(int category, int motion, HeldKind kind) =>
        Assert.Equal(kind, IPartTable.Kind(category, motion));

    /// <summary>One triangle on node 1, which sits 0.9 m along Z and is turned a quarter round about X (DS3's Dagger, DSR's Greatsword of Artorias).</summary>
    static FLVER2 RigidOnMovedNode()
    {
        var flver = new FLVER2();
        flver.Header.Version = 0x20014;
        flver.Nodes.Add(new FLVER.Node { Name = "root", ParentIndex = -1, FirstChildIndex = 1, NextSiblingIndex = -1, PreviousSiblingIndex = -1, Scale = Vector3.One });
        flver.Nodes.Add(new FLVER.Node { Name = "blade", ParentIndex = 0, FirstChildIndex = -1, NextSiblingIndex = -1, PreviousSiblingIndex = -1,
            Translation = new Vector3(0, 0, 0.9f), Rotation = new Vector3(-MathF.PI / 2, 0, 0), Scale = Vector3.One });
        flver.Materials.Add(new FLVER2.Material { Name = "m", MTD = "P_Metal[DSB].mtd" });
        var mesh = new FLVER2.Mesh { NodeIndex = 1, MaterialIndex = 0, UseBoneWeights = false };
        foreach (var p in new[] { new Vector3(0, 0, -1), new Vector3(0.1f, 0, -1), new Vector3(0, 0, 0) })
        {
            var v = new FLVER.Vertex();
            v.Positions.Add(p);
            v.Normals.Add(Vector3.UnitY);
            v.BoneIndices = new FLVER.VertexBoneIndices();
            v.BoneIndices[0] = 1;
            v.BoneWeights = new FLVER.VertexBoneWeights();
            v.UVs.Add(Vector3.Zero);
            v.Tangents.Add(new Vector4(1, 0, 0, 1));
            mesh.Vertices.Add(v);
        }
        mesh.FaceSets.Add(new FLVER2.FaceSet { Flags = FLVER2.FaceSet.FSFlags.None, TriangleStrip = false, Indices = [0, 1, 2] });
        flver.Meshes.Add(mesh);
        return flver;
    }

    [Fact]
    public void Rigid_meshes_of_character_parts_are_placed_by_their_node()
    {
        var part = PartModel.FromFlver("wp_test", RigidOnMovedNode(), new Dictionary<string, byte[]>(), rigidInModelSpace: true);
        var m = part.Meshes.Single();
        // The point at the node's origin lands where the node is: 0.9 m along Z (X is mirrored into Godot's space).
        var origin = new Vector3(m.Positions[6], m.Positions[7], m.Positions[8]);
        Assert.True(Vector3.Distance(origin, new Vector3(0, 0, 0.9f)) < 1e-4f, $"origin at {origin}");
        // The point a metre down the node's -Z is turned a quarter round about X: now a metre along Y from the node.
        var tip = new Vector3(m.Positions[0], m.Positions[1], m.Positions[2]);
        Assert.True(MathF.Abs(MathF.Abs(tip.Y) - 1f) < 1e-3f && MathF.Abs(tip.Z - 0.9f) < 1e-3f, $"tip at {tip}");
        // Each vertex rides on that node alone.
        Assert.All(Enumerable.Range(0, m.VertexCount), v => Assert.Equal(1, m.Bones[v * 4]));
        Assert.All(Enumerable.Range(0, m.VertexCount), v => Assert.Equal(-1, m.Bones[v * 4 + 1]));
    }

    [Fact]
    public void Ds3_rigid_vertices_ride_on_the_node_their_normal_w_names()
    {
        // Astora's Straight Sword: one mesh on node 0, its guard's rivets on nodes scaled to 4.5%, named per vertex in NormalW.
        var flver = RigidOnMovedNode();
        var mesh = flver.Meshes[0];
        mesh.NodeIndex = 0;
        foreach (var v in mesh.Vertices) { v.BoneIndices[0] = 0; v.NormalWs.Clear(); v.NormalWs.Add(1); }
        var bare = PartModel.FromFlver("wp", flver, new Dictionary<string, byte[]>(), rigidInModelSpace: true).Meshes.Single();
        var byW = PartModel.FromFlver("wp", flver, new Dictionary<string, byte[]>(), rigidInModelSpace: true, rigidBoneInNormalW: true).Meshes.Single();
        Assert.Equal(0, bare.Bones[0]);
        Assert.Equal(1, byW.Bones[0]);
        Assert.Equal(0.9f, byW.Positions[8], 3);   // the node's origin point, placed by node 1
        // DS1's FLVERs (before 0x20013) keep 127 there: ignored.
        flver.Header.Version = 0x2000C;
        foreach (var v in mesh.Vertices) v.NormalWs[0] = 127;
        Assert.Equal(0, PartModel.FromFlver("wp", flver, new Dictionary<string, byte[]>(), rigidInModelSpace: true, rigidBoneInNormalW: true).Meshes.Single().Bones[0]);
    }

    [Fact]
    public void Gearports_renamed_weapon_textures_are_found()
    {
        var flver = RigidOnMovedNode();
        flver.Materials[0].Textures.Add(new FLVER2.Texture { ParamName = "g_Diffuse", Path = @"N:\x\WP_A_3116_longspear.tga" });
        flver.Materials[0].Textures.Add(new FLVER2.Texture { ParamName = "g_Bumpmap", Path = @"N:\x\WP_A_3116_longspear_n.tga" });
        flver.Materials[0].Textures.Add(new FLVER2.Texture { ParamName = "g_Specular", Path = @"N:\x\WP_A_3116_longspear_s.tga" });
        var textures = new Dictionary<string, byte[]> { ["wp_a_3116"] = [1], ["wp_a_3116_n"] = [2], ["wp_a_3116_s"] = [3] };
        var mat = PartModel.FromFlver("wp_a_3116", flver, textures).Materials.Single();
        Assert.Equal("wp_a_3116", mat.Albedo);
        Assert.Equal("wp_a_3116_n", mat.Normal);
        Assert.Equal("wp_a_3116_s", mat.Reflectance);
    }

    [Fact]
    public void Ds1_parts_fit_onto_ds3s_chest_bone()
    {
        // BodyFit toward DS3: DS1's chest (Spine1) goes to DS3's Spine2, not DS3's lower Spine1.
        static Skeleton Make(params (string Name, int Parent, Vector3 At)[] bones)
        {
            var f = new FLVER2();
            foreach (var (name, parent, at) in bones)
                f.Nodes.Add(new FLVER.Node { Name = name, ParentIndex = (short)parent, FirstChildIndex = -1, NextSiblingIndex = -1, PreviousSiblingIndex = -1, Translation = at, Scale = Vector3.One });
            return Skeleton.FromFlver(f);
        }
        var ds1 = Make(("Pelvis", -1, new(0, 1, 0)), ("Spine", 0, new(0, 0.1f, 0)), ("Spine1", 1, new(0, 0.3f, 0)));
        var ds3 = Make(("Pelvis", -1, new(0, 1, 0)), ("Spine", 0, new(0, 0.1f, 0)), ("Spine1", 1, new(0, 0.15f, 0)), ("Spine2", 2, new(0, 0.15f, 0)));
        var still = ds3.World.Keys.ToDictionary(k => k, _ => Matrix4x4.Identity);
        var fit = BodyFit.Deltas(ds1, ds3, still, toDs3: true);
        // DS1's chest bone (at 1.4 m) lands on DS3's chest (Spine2, also 1.4 m): a point on it stays put.
        var p = Vector3.Transform(new Vector3(0, 1.4f, 0.1f), fit["Spine1"]);
        Assert.True(Vector3.Distance(p, new Vector3(0, 1.4f, 0.1f)) < 1e-4f, $"chest point at {p}");
    }
}

/// <summary>Real files (DSC_DS3_DATA, DSC_DS3_REGULATION): what the regulation says each row is held as, and the Dagger in the hand.</summary>
public class PreviewItemsRealFilesTests
{
    static (string Data, string Regulation)? Files()
    {
        string? data = Environment.GetEnvironmentVariable("DSC_DS3_DATA");
        string? reg = Environment.GetEnvironmentVariable("DSC_DS3_REGULATION");
        return data != null && reg != null && Directory.Exists(data) && File.Exists(reg) ? (data, reg) : null;
    }

    [Fact]
    public void Regulation_kinds_of_weapon_rows()
    {
        if (Files() is not var (_, reg)) return;
        var table = new Ds3ModelTable(reg);
        Assert.Equal(HeldKind.Greatshield, table.WeaponKind(20150000));   // Havel's Greatshield
        Assert.Equal(HeldKind.Shield, table.WeaponKind(21120000));
        Assert.Equal(HeldKind.Catalyst, table.WeaponKind(13110000));      // Archdeacon's Great Staff
        Assert.Equal(HeldKind.Catalyst, table.WeaponKind(13110010));      // +10
        Assert.Equal(HeldKind.Bow, table.WeaponKind(14010000));
        Assert.Equal(HeldKind.Weapon, table.WeaponKind(2010000));
    }

    [Fact]
    public void The_dagger_is_in_the_hand()
    {
        if (Files() is not var (data, reg)) return;
        var assembler = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg));
        var c = assembler.Assemble(null, null, null, null, 1000000, 13110000);
        foreach (var role in new[] { "RightWeapon", "LeftWeapon" })
        {
            var w = c.Parts.Single(p => p.Role == role);
            // Every point of the weapon within its length of the hand: before, the Dagger hung 0.9 m off it (its mesh sits on
            // a node 0.89 m along Z).
            float far = 0;
            foreach (var m in w.Meshes)
                for (int v = 0; v < m.VertexCount; v++)
                    far = MathF.Max(far, new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]).Length());
            Assert.InRange(far, 0.1f, role == "RightWeapon" ? 0.5f : 2.2f);
        }
        // The staff in the left hand points down and forward like a sword, not across the body.
        var staff = c.Parts.Single(p => p.Role == "LeftWeapon");
        var down = Vector3.TransformNormal(-Vector3.UnitY, staff.Transform);
        Assert.True(down.Y < -0.3f, $"staff tip direction {down}");
    }

    [Fact]
    public void The_black_witch_hat_has_no_ds2_veil()
    {
        if (Files() is not var (data, reg)) return;
        var assembler = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg));
        var model = assembler.LoadPart("HD_M_8250");
        Assert.NotNull(model);
        // Its DS2 leftovers: materials with DS2's shaders (N:\FRPG2\...), which DS3's allmaterialbnd does not have.
        string[] ds2Mtds = ["P[Cloth][Ibl]_Alp_1bit.mtd", "P[Ibl][DSB].mtd"];
        var ds2 = Enumerable.Range(0, model.Meshes.Count)
            .Where(i => ds2Mtds.Contains(model.Materials[model.Meshes[i].Material].MtdFile, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(ds2);
        Assert.True(ds2.Count < model.Meshes.Count, "the hat itself stays");
        var hat = assembler.Assemble(82500000, null, null, null, null, null).Parts.Single(p => p.Role == "Head");
        Assert.Equal(Enumerable.Range(0, model.Meshes.Count).Except(ds2), hat.VisibleMeshes);
    }
}
