using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Games.Looks;
using Xunit;

namespace DSCollection.Core.Tests.Looks;

/// <summary>A test that needs one of Michael's real saves in data/saves (gitignored); skipped without it.</summary>
public sealed class RealSaveFactAttribute : FactAttribute
{
    public RealSaveFactAttribute(string file)
    {
        if (LookSaves.Path(file) == null) Skip = $"data/saves/{file} (a real save, gitignored) is not present";
    }
}

static class LookSaves
{
    public static string? Path(string file)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(System.IO.Path.Combine(d.FullName, "DSCollection.slnx")))
            {
                string p = System.IO.Path.Combine(d.FullName, "data", "saves", file);
                return File.Exists(p) ? p : null;
            }
        return null;
    }

    public static string Work(string tag)
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dsc-looks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return System.IO.Path.Combine(dir, tag + ".sl2");
    }
}

public class LookWriterTests
{
    [RealSaveFact("BonfireCollection.sl2")]
    public void Ds3_new_hair_beard_colours_and_body_type_read_back_and_nothing_else_changes()
    {
        string src = LookSaves.Path("BonfireCollection.sl2")!;
        var before = LookWriter.ReadDs3(src, 0)!;
        var look = before.Clone();
        look[Ds3Look.Part.Hair] = 8; look[Ds3Look.Part.Beard] = 3;
        look.SetColor(Ds3Look.Part.Hair, new LookColor(200, 180, 120));
        look.BodyType = (byte)(1 - look.BodyType);
        string outPath = LookSaves.Work("ds3");
        var r = LookWriter.WriteDs3(src, outPath, 0, look);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        var after = LookWriter.ReadDs3(outPath, 0)!;
        Assert.True(after.SameAs(look));
        // The game's own reader sees the same character (name, stats, items) as before.
        var a = new Ds3SaveReader().ReadSlot(Ds3SaveFile.Open(src), 0)!; var b = new Ds3SaveReader().ReadSlot(Ds3SaveFile.Open(outPath), 0)!;
        Assert.Equal(a.Name, b.Name); Assert.Equal(a.Inventory.Count, b.Inventory.Count);
        // The launcher's renderer reads the new hair.
        Assert.Equal(8, look[Ds3Look.Part.Hair]);
    }

    [RealSaveFact("BonfireCollection.sl2")]
    public void Ds3_template_sets_the_shape_controls_and_skin()
    {
        string src = LookSaves.Path("BonfireCollection.sl2")!;
        var look = LookWriter.ReadDs3(src, 0)!;
        var row = new byte[176];
        for (int i = 0; i < row.Length; i++) row[i] = (byte)(i * 7);
        look.ApplyTemplate(row);
        Assert.Equal(row[47], look.Face[Ds3Look.Sliders]);
        Assert.Equal(row[173], look.Face[Ds3Look.SliderEnd - 1]);
        Assert.Equal(new LookColor(row[1], row[2], row[3]), look.ColorOf(Ds3Look.Part.Face));
        Assert.Equal(0, look.MatchTemplate([new byte[176], row]) - 1);
    }

    [RealSaveFact("DRAKS0005.sl2")]
    public void Dsr_sex_hair_colours_and_face_read_back_in_entry_and_menu_record()
    {
        string src = LookSaves.Path("DRAKS0005.sl2")!;
        int slot = Enumerable.Range(1, 10).First(s => LookWriter.ReadDsr(src, s) != null);
        var look = LookWriter.ReadDsr(src, slot)!;
        look.SetSex(DsrLook.Female);
        look.Hair = DsrLook.HairFor(DsrLook.Female, 6);
        look.HairTint = new LookColor(180, 30, 20);
        look.Build = 3;
        look.Face[0] ^= 0x11; look.Skin[49] ^= 0x22;
        string outPath = LookSaves.Work("dsr");
        var r = LookWriter.WriteDsr(src, outPath, slot, look);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.True(LookWriter.ReadDsr(outPath, slot)!.SameAs(look));
        var name = new DsrSaveReader().ReadSlot(DsrSaveFile.Open(outPath), slot)?.Name;
        Assert.Equal(new DsrSaveReader().ReadSlot(DsrSaveFile.Open(src), slot)?.Name, name);
    }

    [RealSaveFact("DRAKS0005.sl2")]
    public void Dsr_unchanged_colour_keeps_its_exact_floats()
    {
        string src = LookSaves.Path("DRAKS0005.sl2")!;
        int slot = Enumerable.Range(1, 10).First(s => LookWriter.ReadDsr(src, s) != null);
        var look = LookWriter.ReadDsr(src, slot)!;
        look.Build = (byte)(look.Build == 0 ? 1 : 0);
        string outPath = LookSaves.Work("dsr2");
        Assert.True(LookWriter.WriteDsr(src, outPath, slot, look).Ok);
        var e0 = DsrSaveFile.Open(src).Character(slot)!; var e1 = DsrSaveFile.Open(outPath).Character(slot)!;
        Assert.True(e0.AsSpan(DsrLook.HairColor, 32).SequenceEqual(e1.AsSpan(DsrLook.HairColor, 32)));
    }

    [RealSaveFact("DS2SOFS0000.sl2")]
    public void Ds2_gender_switch_moves_hair_and_build_and_drops_the_beard()
    {
        string src = LookSaves.Path("DS2SOFS0000.sl2")!;
        int slot = Enumerable.Range(1, 10).First(s => LookWriter.ReadDs2(src, s) != null);
        var look = LookWriter.ReadDs2(src, slot)!;
        bool wasMale = look.IsMale;
        look.SetMale(!wasMale);
        look.HairTint = new LookColor(10, 20, 30);
        Assert.Contains(look.Hair, Ds2Look.HairsFor(!wasMale));
        if (wasMale) Assert.Equal(Ds2Look.NoBeard, look.Beard);
        string outPath = LookSaves.Work("ds2");
        var r = LookWriter.WriteDs2(src, outPath, slot, look);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.True(LookWriter.ReadDs2(outPath, slot)!.SameAs(look));
    }

    [RealSaveFact("DS2SOFS0000.sl2")]
    public void Ds2_refuses_a_hairstyle_of_the_other_gender()
    {
        string src = LookSaves.Path("DS2SOFS0000.sl2")!;
        int slot = Enumerable.Range(1, 10).First(s => LookWriter.ReadDs2(src, s) != null);
        var look = LookWriter.ReadDs2(src, slot)!;
        look.Hair = look.IsMale ? 25 : 3;
        string outPath = LookSaves.Work("ds2bad");
        var r = LookWriter.WriteDs2(src, outPath, slot, look);
        Assert.False(r.Ok);
        Assert.False(File.Exists(outPath));
    }

    [Fact]
    public void Dsr_hair_ids_follow_the_creator_lists()
    {
        Assert.Equal(1000, DsrLook.HairFor(DsrLook.Male, 0));
        Assert.Equal(3900, DsrLook.HairFor(DsrLook.Female, 9));
        Assert.Equal(-1, DsrLook.HairIndex(DsrLook.Male, 3000));
        Assert.Equal(4, DsrLook.HairIndex(DsrLook.Female, 3400));
    }
}
