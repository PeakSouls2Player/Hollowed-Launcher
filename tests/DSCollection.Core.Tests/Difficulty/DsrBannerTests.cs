using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Tests.Difficulty;

public class DsrBannerTests
{
    const string Drb = "gamefiles/dsr/menu/menu.drb.dcx";
    const string Tpf = "gamefiles/dsr/menu/ENGLISH/menu_local.tpf.dcx";

    [Fact]
    public void Bc3_round_trips_flat_and_transparent_blocks()
    {
        int w = 8, h = 8;
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            bool left = i % w < 4;
            rgba[i * 4] = (byte)(left ? 255 : 0); rgba[i * 4 + 1] = 128; rgba[i * 4 + 2] = (byte)(left ? 0 : 255);
            rgba[i * 4 + 3] = (byte)(i / w < 4 ? 255 : 0);
        }
        var back = Bc3.Decode(Bc3.Encode(rgba, w, h), w, h);
        for (int i = 0; i < w * h; i++)
        {
            Assert.Equal(rgba[i * 4 + 3], back[i * 4 + 3]);
            if (rgba[i * 4 + 3] == 255)
                for (int k = 0; k < 3; k++) Assert.InRange(back[i * 4 + k], rgba[i * 4 + k] - 8, rgba[i * 4 + k] + 8);
        }
    }

    [Fact]
    public void Every_popup_sprite_has_a_tier_and_every_tier_a_strip()
    {
        var sprites = DsrMapNameBanner.LoadSprites();
        Assert.Equal(32, sprites.Count);
        var tiers = TierTable.Load();
        Assert.All(sprites, s => Assert.NotNull(DifficultyWriter.AreaTier(tiers, Game.Dsr, s.Value)));
        var strips = DsrMapNameBanner.LoadStrips();
        Assert.Equal(Enumerable.Range(1, 10), strips.Keys.Order());
        Assert.All(strips.Values, s => Assert.True(s.Height <= DsrMapNameBanner.StripHeight && s.Width <= 1018 && s.Text.Any(b => b > 200)));
    }

    [Fact]
    public void Tiers_follow_the_preset()
    {
        var w = new DsrBannerWriter(Path.GetTempPath(), TierTable.Load(), DsrMapNameBanner.LoadSprites(), DsrMapNameBanner.LoadStrips());
        var own = w.Tiers(new DifficultyRequest(DifficultyPreset.Hard, null, false));
        Assert.Equal(1, own["mapname_10_02_0"]);  // Firelink Shrine, a hub
        Assert.Equal(8, own["mapname_18_00_0"]);  // Kiln
        var hard9 = w.Tiers(new DifficultyRequest(DifficultyPreset.Hard, 9, false));
        Assert.Equal(9, hard9["mapname_10_02_0"]);
        Assert.Equal(9, hard9["mapname_18_00_0"]);
        var online = w.Tiers(new DifficultyRequest(DifficultyPreset.Hard, 9, true));
        Assert.Equal(1, online["mapname_10_02_0"]);
    }

    [RealSaveFact(Drb)]
    public void Redraw_keeps_every_size_and_rectangle_and_only_moves_the_rule()
    {
        byte[] drb = File.ReadAllBytes(RealSaveFactAttribute.PathOf(Drb)!), tpf = File.ReadAllBytes(RealSaveFactAttribute.PathOf(Tpf)!);
        var tiers = new Dictionary<string, int> { ["mapname_10_02_0"] = 7, ["mapname_11_00_0"] = 3, ["mapname_12_01_6"] = 10 };
        var (newDrb, newTpf, n) = DsrMapNameBanner.Build(drb, tpf, tiers, DsrMapNameBanner.LoadStrips());
        Assert.Equal(3, n);

        var before = DRB.Read(DCX.Decompress(drb), DRB.DRBVersion.DarkSoulsRemastered);
        var after = DRB.Read(DCX.Decompress(newDrb), DRB.DRBVersion.DarkSoulsRemastered);
        var b = before.Dlgs.Single(d => d.Name == "F23_MapName").Dlgos.ToDictionary(o => o.Name, o => o.Shape);
        var a = after.Dlgs.Single(d => d.Name == "F23_MapName").Dlgos.ToDictionary(o => o.Name, o => o.Shape);
        foreach (var name in b.Keys)
        {
            int shift = name == "line_white" ? DsrMapNameBanner.LineShift : 0;
            Assert.Equal((b[name].LeftEdge, b[name].TopEdge - shift, b[name].RightEdge, b[name].BottomEdge - shift),
                (a[name].LeftEdge, a[name].TopEdge, a[name].RightEdge, a[name].BottomEdge));
            if (b[name] is DRB.Shape.SpriteBase sb && a[name] is DRB.Shape.SpriteBase sa)
                Assert.Equal((sb.TexLeftEdge, sb.TexTopEdge, sb.TexRightEdge, sb.TexBottomEdge, sb.TextureIndex),
                    (sa.TexLeftEdge, sa.TexTopEdge, sa.TexRightEdge, sa.TexBottomEdge, sa.TextureIndex));
        }

        // The TPF is the stock one with three textures' bytes replaced in place: same length, same layout.
        var raw0 = DCX.Decompress(tpf);
        var raw1 = DCX.Decompress(newTpf);
        Assert.Equal(raw0.Length, raw1.Length);
        Assert.True(raw0.AsSpan(0, 0x200).SequenceEqual(raw1.AsSpan(0, 0x200)));
        var t0 = TPF.Read(raw0).Textures.ToDictionary(t => t.Name);
        var t1 = TPF.Read(raw1).Textures.ToDictionary(t => t.Name);
        foreach (var name in t0.Keys)
        {
            Assert.Equal(t0[name].Bytes.Length, t1[name].Bytes.Length);
            bool redrawn = name is "Menu20" or "Menu21" or "Menu30";
            Assert.Equal(!redrawn, t0[name].Bytes.AsSpan().SequenceEqual(t1[name].Bytes));
        }

        // The Firelink cell: a coloured line along its bottom rows; a cell not asked for keeps its stock blocks.
        var m20 = t1["Menu20"].Bytes;
        var s = (DRB.Shape.SpriteBase)a["mapname_10_02_0"];
        var img = Bc3.Decode(m20.AsSpan(128, Bc3.Size(2048, 2048)), 2048, 2048);
        int coloured = 0;
        for (int y = s.TexBottomEdge - DsrMapNameBanner.StripHeight; y < s.TexBottomEdge; y++)
            for (int x = s.TexLeftEdge; x < s.TexRightEdge; x++)
            {
                int o = (y * 2048 + x) * 4;
                if (img[o + 3] > 200 && img[o] > 180 && img[o + 1] < 160) coloured++; // tier 7 #E07AA0
            }
        Assert.True(coloured > 300, $"{coloured} texels of the tier colour");
        var depths = (DRB.Shape.SpriteBase)a["mapname_10_00_0"];
        int row = (depths.TexTopEdge + 40) / 4, bw = 2048 / 4;
        Assert.True(t0["Menu20"].Bytes.AsSpan(128 + (row * bw + depths.TexLeftEdge / 4 + 10) * 16, 64)
            .SequenceEqual(m20.AsSpan(128 + (row * bw + depths.TexLeftEdge / 4 + 10) * 16, 64)));
    }

    [RealSaveFact(Drb)]
    public void Writer_puts_the_popups_into_the_mod_folder_and_takes_them_out_for_off()
    {
        string install = Path.GetDirectoryName(Path.GetDirectoryName(RealSaveFactAttribute.PathOf(Drb))!)!;
        string root = Path.Combine(Path.GetTempPath(), "dsc-dsrbanner-" + Guid.NewGuid().ToString("N"));
        string ledger = Path.Combine(root, "ledger"), mod = Path.Combine(root, "out-dsr");
        try
        {
            var w = new DsrBannerWriter(ledger, TierTable.Load(), DsrMapNameBanner.LoadSprites(), DsrMapNameBanner.LoadStrips());
            var hard = new DifficultyRequest(DifficultyPreset.Hard, 9, false);
            Assert.Equal("area popups: 32 with a tier line", w.Apply(install, mod, hard));
            string drb = Path.Combine(mod, "menu", "menu.drb.dcx"), tpf = Path.Combine(mod, "menu", "ENGLISH", "menu_local.tpf.dcx");
            Assert.True(File.Exists(drb) && File.Exists(tpf));
            Assert.Contains("already in place", w.Apply(install, mod, hard));
            // The stock copy is kept: a later run reads it even when the install now serves the redrawn file.
            Assert.Equal("area popups: 32 with a tier line", w.Apply(null, mod, new DifficultyRequest(DifficultyPreset.Hard, 10, false)));
            Assert.Contains("2 files taken out", w.Apply(install, mod, DifficultyRequest.Vanilla));
            Assert.False(File.Exists(drb) || File.Exists(tpf));

            // Someone else's file in the mod folder is left alone.
            Directory.CreateDirectory(Path.GetDirectoryName(drb)!);
            File.WriteAllBytes(drb, [1, 2, 3]);
            Assert.Contains("not the launcher's", w.Apply(install, mod, hard));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(drb));
            Assert.Equal("area popups as shipped", w.Apply(install, mod, DifficultyRequest.Vanilla));
            Assert.True(File.Exists(drb));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    // run 22: GearPort's port-dsr-icons leaves menu.drb (stock + the ports' icon sprites) in menu\ and menu-base\. The popups
    // are drawn on that DRB, and Off puts it back instead of taking menu.drb out.
    [RealSaveFact(Drb)]
    public void Writer_builds_on_gearports_icon_drb_and_restores_it_for_off()
    {
        string install = Path.GetDirectoryName(Path.GetDirectoryName(RealSaveFactAttribute.PathOf(Drb))!)!;
        string root = Path.Combine(Path.GetTempPath(), "dsc-dsrbanner-" + Guid.NewGuid().ToString("N"));
        string ledger = Path.Combine(root, "ledger"), mod = Path.Combine(root, "out-dsr");
        try
        {
            // the "icon" DRB: stock plus one extra sprite in the Icon dialog
            var stock = DRB.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(install, "menu", "menu.drb.dcx")), out var comp).ToArray(), DRB.DRBVersion.DarkSoulsRemastered);
            var icon = stock.Dlgs.First(d => d.Name == "Icon");
            icon.Dlgos.Add(new DRB.Dlgo { Name = "EquIcon_9998", Shape = new DRB.Shape.Sprite(), Control = new DRB.Control.Static() });
            var baseBytes = DCX.Compress(stock.Write(), comp);
            string drb = Path.Combine(mod, "menu", "menu.drb.dcx"), basePath = Path.Combine(mod, "menu-base", "menu.drb.dcx");
            Directory.CreateDirectory(Path.GetDirectoryName(drb)!); Directory.CreateDirectory(Path.GetDirectoryName(basePath)!);
            File.WriteAllBytes(drb, baseBytes); File.WriteAllBytes(basePath, baseBytes);

            var w = new DsrBannerWriter(ledger, TierTable.Load(), DsrMapNameBanner.LoadSprites(), DsrMapNameBanner.LoadStrips());
            Assert.Equal("area popups: 32 with a tier line", w.Apply(install, mod, new DifficultyRequest(DifficultyPreset.Hard, 9, false)));
            var drawn = DRB.Read(DCX.Decompress(File.ReadAllBytes(drb)).ToArray(), DRB.DRBVersion.DarkSoulsRemastered);
            Assert.Contains(drawn.Dlgs.First(d => d.Name == "Icon").Dlgos, e => e.Name == "EquIcon_9998");
            Assert.NotEqual(baseBytes, File.ReadAllBytes(drb));
            Assert.Contains("taken out", w.Apply(install, mod, DifficultyRequest.Vanilla));
            Assert.Equal(baseBytes, File.ReadAllBytes(drb));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
