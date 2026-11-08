using System.Buffers.Binary;
using DSCollection.Core.Difficulty;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Launch;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using L = DSCollection.Core.Games.Dsr.DsrSaveLayout;

namespace DSCollection.Core.Tests.Writers;

/// <summary>
/// Warp preload (docs/research/warp-preload.md): the DSR spawn table and the DSR writer's spawn write. The writer tests run on
/// a synthetic save with a position section planted the way Michael's six slots hold it (header +0x48 points at it; x, y, z
/// at +4, 1.0 at +0x10, facing at +0x18), so they prove the write path, not the game's layout (that is the in-game check).
/// </summary>
public sealed class WarpPreloadTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-warp-preload-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ---------------------------------------------------------------- the DSR writer

    // What the DSR locator reads from the 2022 MSBs (checked against the install in Dsr_locator_* below).
    static readonly BonfireSpawn Firelink = new(Game.Dsr, 1022960, 10, 2, -47.41f, -59.82f, 53.3f, 145f * MathF.PI / 180);
    static readonly BonfireSpawn Burg = new(Game.Dsr, 1012961, 10, 1, 23.1f, 9.5f, -24.4f, 120f * MathF.PI / 180);

    const int Section = 0x35FD6, Slot = 2;

    static DsrSyntheticCharacter Character() =>
        new("ASH", [11, 8, 12, 13, 13, 11, 9, 9], 4, 0, 0, 0, 0, 3, 600,
            [(0x00000000, 1100000, 1)], [-1, 1100000, -1, -1, -1, -1, -1, -1, -1, -1], [16, 200], WorldShift: -0x9C);

    /// <summary>A synthetic save whose slot 2 stands in m10_01 at (61.57, 17.22, -116.32), like Michael's Plato.</summary>
    string Input(bool plantPosition = true)
    {
        var raw = DsrSyntheticSave.Build(new Dictionary<int, DsrSyntheticCharacter> { [Slot] = Character() });
        if (plantPosition)
        {
            var box = DsrSaveContainer.Parse(raw);
            foreach (var (name, edit) in new (string, Action<byte[]>)[]
                     {
                         (L.CharacterEntry(Slot), c =>
                         {
                             BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(L.HeaderMap), 0x0A010000);
                             BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(L.HeaderPositionSection), Section);
                             BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(L.HeaderPositionSection + 4), 0x168);
                             BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(Section + L.PosX), 61.57f);
                             BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(Section + L.PosX + 4), 17.22f);
                             BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(Section + L.PosX + 8), -116.32f);
                             BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(Section + L.PosOne), 1f);
                             BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(Section + L.PosAngle), -2.115f);
                             // No spell attuned, as the game keeps it: (-1, 0) pairs (the synthetic slot leaves zeros).
                             for (int k = 0; k < L.AttunedRecords; k++) BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(L.Attuned + 8 * k), -1);
                         }),
                         (L.MenuEntry, m =>
                         {
                             int rec = L.MenuRecordBase + L.MenuRecordStride * (Slot - 1);
                             BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(rec + L.MenuMap), 0x0A010000);
                             BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(rec + L.MenuPlace), 1010);
                         }),
                     })
            {
                var e = box.Find(name)!;
                var plain = DsrSaveCrypto.DecryptEntry(raw.AsSpan(e.Offset, e.Size).ToArray());
                edit(plain);
                DsrSaveContainer.Encrypt(plain, box.Iv(e)).CopyTo(raw, e.Offset);
            }
        }
        string p = Path.Combine(_dir, $"in-{Guid.NewGuid():N}.sl2");
        File.WriteAllBytes(p, raw);
        return p;
    }

    [Fact]
    public void Dsr_writer_puts_the_slot_at_the_spawn_and_nothing_else_moves()
    {
        string input = Input(), output = Path.Combine(_dir, "out.sl2");
        var spawn = Firelink;
        var before = DsrSaveFile.Open(input);
        var r = new DsrSaveWriter().Write(input, output, new WritePlan { Game = Game.Dsr, Slot = Slot, Spawn = spawn });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Contains(r.Checks, c => c.StartsWith("spawn: slot 2 set to stand at", StringComparison.Ordinal));

        var after = DsrSaveFile.Open(output);
        var got = DsrSaveWriter.ReadSpawn(after.Character(Slot)!)!.Value;
        Assert.Equal((0x0A020000u, Section, spawn.X, spawn.Y, spawn.Z, spawn.AngleRad), got);
        int rec = L.MenuRecordBase + L.MenuRecordStride * (Slot - 1);
        Assert.Equal(0x0A020000u, BinaryPrimitives.ReadUInt32LittleEndian(after.Menu!.AsSpan(rec + L.MenuMap)));
        Assert.Equal(1020u, BinaryPrimitives.ReadUInt32LittleEndian(after.Menu!.AsSpan(rec + L.MenuPlace)));
        Assert.Equal(1022960, new DsrSaveReader().Read(output).Single().LastBonfire);

        // Every changed plaintext byte is one of the written fields.
        var c0 = before.Character(Slot)!; var c1 = after.Character(Slot)!;
        var allowed = new HashSet<int>();
        void Allow(int at, int len) { for (int i = 0; i < len; i++) allowed.Add(at + i); }
        Allow(L.HeaderMap, 4); Allow(Section + L.PosX, 12); Allow(Section + L.PosAngle, 4);
        Allow(DsrEventFlags.FindWorldBlock(c0)!.Deaths + 8, 4);
        for (int i = 0; i < c0.Length; i++) if (c0[i] != c1[i]) Assert.Contains(i, allowed);
        foreach (var n in before.EntryNames.Where(n => n != L.CharacterEntry(Slot) && n != L.MenuEntry))
            Assert.Equal(before.Entry(n), after.Entry(n));
    }

    [Fact]
    public void Dsr_writer_keeps_the_map_fields_when_the_spawn_is_in_the_same_map()
    {
        string input = Input(), output = Path.Combine(_dir, "out.sl2");
        var spawn = Burg; // Undead Burg, m10_01 like the slot
        var r = new DsrSaveWriter().Write(input, output, new WritePlan { Game = Game.Dsr, Slot = Slot, Spawn = spawn });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        var before = DsrSaveFile.Open(input); var after = DsrSaveFile.Open(output);
        Assert.Equal(before.Menu, after.Menu);
        Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(before.Character(Slot)!.AsSpan(L.HeaderMap)),
            BinaryPrimitives.ReadUInt32LittleEndian(after.Character(Slot)!.AsSpan(L.HeaderMap)));
        Assert.Equal(spawn.X, DsrSaveWriter.ReadSpawn(after.Character(Slot)!)!.Value.X);
    }

    [Fact]
    public void Dsr_writer_refuses_a_spawn_when_the_position_section_is_not_recognised()
    {
        string input = Input(plantPosition: false), output = Path.Combine(_dir, "out.sl2");
        var r = new DsrSaveWriter().Write(input, output, new WritePlan { Game = Game.Dsr, Slot = Slot, Spawn = Firelink });
        Assert.False(r.Ok);
        Assert.Contains(r.Problems, p => p.StartsWith("Spawn:", StringComparison.Ordinal));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Writers_refuse_a_spawn_of_another_game_and_ds3_refuses_any()
    {
        string missing = Path.Combine(_dir, "none.sl2");
        var r2 = new Ds2SaveWriter().Write(missing, Path.Combine(_dir, "o2.sl2"), new WritePlan { Game = Game.Ds2, Slot = 1, Spawn = Firelink });
        var r3 = new Ds3SaveWriter().Write(missing, Path.Combine(_dir, "o3.sl2"), new WritePlan { Game = Game.Ds3, Slot = 0, Spawn = Ds2FireKeeper });
        var rr = new DsrSaveWriter().Write(missing, Path.Combine(_dir, "or.sl2"), new WritePlan { Game = Game.Dsr, Slot = 1, Spawn = Ds2FireKeeper });
        foreach (var r in new[] { r2, r3, rr })
        {
            Assert.False(r.Ok);
            Assert.Contains(r.Problems, p => p.StartsWith("Spawn:", StringComparison.Ordinal));
        }
    }

    // ---------------------------------------------------------------- the DS2 writer (a copy of Michael's backed-up save)

    // What the DS2 locator reads for Fire Keeper's Dwelling (2650): the real warp there saved exactly this.
    static readonly BonfireSpawn Ds2FireKeeper = new(Game.Ds2, 2650, 10, 2, -180.41425f, 12.026789f, -139.61154f, 135f * MathF.PI / 180);

    string Ds2Input()
    {
        string to = Path.Combine(_dir, $"ds2-{Guid.NewGuid():N}.sl2");
        File.Copy(Path.Combine(Saves.HumanityTests.Backup, @"ds2s\DS2SOFS0000.sl2"), to);
        return to;
    }

    [Saves.TestSavesFact]
    public void Ds2_writer_puts_the_slot_at_the_spawn_and_only_those_fields_change()
    {
        string input = Ds2Input(), output = Path.Combine(_dir, "ds2-out.sl2");
        var before = Ds2SaveFile.Open(input);
        int slot = Enumerable.Range(1, 10).First(s => Ds2SaveWriter.ReadSpawn(before.Character(s) ?? []) is { } p && p.Map != Ds2FireKeeper.MapId);
        var r = new Ds2SaveWriter().Write(input, output, new WritePlan { Game = Game.Ds2, Slot = slot, Spawn = Ds2FireKeeper });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Contains(r.Checks, c => c.StartsWith("re-read: spawn", StringComparison.Ordinal));

        var after = Ds2SaveFile.Open(output);
        var got = Ds2SaveWriter.ReadSpawn(after.Character(slot)!)!.Value;
        Assert.Equal((Ds2FireKeeper.MapId, Ds2FireKeeper.X, Ds2FireKeeper.Y, Ds2FireKeeper.Z, Ds2FireKeeper.MapId), (got.Map, got.X, got.Y, got.Z, got.SpotMap));
        Assert.InRange(got.Angle, Ds2FireKeeper.AngleRad - 1e-4f, Ds2FireKeeper.AngleRad + 1e-4f);
        Assert.Equal(2650, new Ds2SaveReader().Read(output).Single(c => c.Slot == slot).LastBonfire);
        Assert.Equal(10020000, BitConverter.ToInt32(after.Header!, Ds2SaveLayout.SummaryBase + Ds2SaveLayout.SummaryStride * (slot - 1) + Ds2SaveLayout.SumMap));

        var c0 = before.Character(slot)!; var c1 = after.Character(slot)!;
        for (int i = 0; i < c0.Length; i++)
            if (c0[i] != c1[i]) Assert.True(i is >= Ds2SaveLayout.Position and < Ds2SaveLayout.Map + 4 || i is >= Ds2SaveLayout.SpotMap and < Ds2SaveLayout.SpotAngle + 4, $"+0x{i:X} changed");
        var w0 = before.Entry(Ds2SaveLayout.WorldEntry(slot))!; var w1 = after.Entry(Ds2SaveLayout.WorldEntry(slot))!;
        for (int i = 0; i < w0.Length; i++)
            if (w0[i] != w1[i]) Assert.InRange(i, Ds2SaveLayout.LastBonfire, Ds2SaveLayout.LastBonfire + 3);
        foreach (var n in before.EntryNames.Where(n => n != Ds2SaveLayout.CharacterEntry(slot) && n != Ds2SaveLayout.WorldEntry(slot)
                                                      && n != Ds2SaveLayout.HeaderEntry && n != Ds2SaveLayout.Header2Entry))
            Assert.Equal(before.Entry(n), after.Entry(n));
    }

    [Saves.TestSavesFact]
    public void Ds2_writer_refuses_a_spawn_on_an_unrecognised_position_block()
    {
        string input = Ds2Input();
        var file = Ds2SaveFile.Open(input);
        // An occupied slot whose block is planted wrong cannot be built without re-encrypting; ReadSpawn's refusals are
        // checked on the plaintext instead, and the writer's refusal path on an occupied slot through a bad spawn game above.
        var chr = (byte[])file.Character(Enumerable.Range(1, 10).First(s => Ds2SaveWriter.ReadSpawn(file.Character(s) ?? []) != null))!.Clone();
        Assert.NotNull(Ds2SaveWriter.ReadSpawn(chr));
        BitConverter.TryWriteBytes(chr.AsSpan(Ds2SaveLayout.PositionOne), 0.5f);
        Assert.Null(Ds2SaveWriter.ReadSpawn(chr));
    }

    // ---------------------------------------------------------------- the locators, on the player's own install

    const string SteamCommon = @"C:\Program Files (x86)\Steam\steamapps\common";
    static string DsrInstall => Path.Combine(SteamCommon, "DARK SOULS REMASTERED");
    static string Ds2Game => Path.Combine(SteamCommon, "Dark Souls II Scholar of the First Sin", "Game");

    public sealed class InstallFactAttribute : FactAttribute
    {
        public InstallFactAttribute(string game)
        {
            string dir = game == "dsr" ? Path.Combine(DsrInstall, "map", "MapStudio") : Path.Combine(Ds2Game, "GameDataEbl.bhd");
            if (!Directory.Exists(dir) && !File.Exists(dir)) Skip = $"{dir} is not present";
        }
    }

    [InstallFact("dsr")]
    public void Dsr_locator_finds_every_travel_bonfire_and_firelink_where_the_warp_landed()
    {
        var ids = TierTable.Load().Bonfires.Where(b => b.Game == Game.Dsr).Select(b => b.Id).ToList();
        Assert.Equal(21, ids.Count);
        foreach (int id in ids) Assert.True(BonfireSpawns.Dsr(id, [DsrInstall], out string why) is { } s && s.SaveId == id, $"{id}: {why}");
        var f = BonfireSpawns.Dsr(1022960, [Path.Combine(_dir, "no-mod-here"), DsrInstall], out _)!;
        // The real boot warp to Firelink (2026-11-07) saved (-47.32, -59.87, 53.17) facing 2.531 rad: the region, settled.
        Assert.Equal((10, 2), (f.Area, f.Block));
        Assert.InRange(f.X, -47.52f, -47.12f); Assert.InRange(f.Y, -60.07f, -59.67f); Assert.InRange(f.Z, 52.97f, 53.37f);
        Assert.InRange(f.AngleRad, 2.521f, 2.541f);
        Assert.Null(BonfireSpawns.Dsr(1021960, [DsrInstall], out _)); // the object id is not a SpawnPoint
        Assert.Null(BonfireSpawns.Dsr(2650, [DsrInstall], out _));
    }

    [InstallFact("ds2")]
    public void Ds2_locator_finds_every_travel_bonfire_and_both_real_samples_exactly()
    {
        var ids = TierTable.Load().Bonfires.Where(b => b.Game == Game.Ds2).Select(b => b.Id).ToList();
        Assert.True(ids.Count >= 70);
        foreach (int id in ids) Assert.True(BonfireSpawns.Ds2(id, Ds2Game, null, out string why) is { } s && s.SaveId == id, $"{id}: {why}");
        // Fire Keeper's Dwelling: the real warp saved (-180.414, 12.015, -139.612) facing (0.707, 0, -0.707).
        var fk = BonfireSpawns.Ds2(2650, Ds2Game, null, out _)!;
        Assert.Equal((10, 2), (fk.Area, fk.Block));
        Assert.InRange(fk.X, -180.42f, -180.40f); Assert.InRange(fk.Z, -139.62f, -139.60f); Assert.InRange(fk.Y, 11.99f, 12.04f);
        Assert.InRange(fk.AngleRad, 2.355f, 2.357f);
        // The Far Fire: MP's save stood at (10.526, 5.924, -16.255) facing (-0.766, 0, -0.643) = -2.269 rad.
        var ff = BonfireSpawns.Ds2(4650, Ds2Game, null, out _)!;
        Assert.Equal((10, 4), (ff.Area, ff.Block));
        Assert.InRange(ff.X, 10.51f, 10.54f); Assert.InRange(ff.Z, -16.27f, -16.24f); Assert.InRange(ff.AngleRad, -2.27f, -2.268f);
        Assert.Null(BonfireSpawns.Ds2(1, Ds2Game, null, out _));
    }

    [InstallFact("ds2")]
    public void Raw_param_reader_agrees_with_the_bonfire_param_layout()
    {
        var reg = Ds2Regulation.Read(File.ReadAllBytes(Path.Combine(Ds2Game, "enc_regulation.bnd.dcx")), out _);
        var bytes = reg.Files.First(f => f.Name.EndsWith("MapObjectBonfireParam.param", StringComparison.OrdinalIgnoreCase)).Bytes;
        var rows = RawParam.Rows(bytes).ToList();
        Assert.Equal(SoulsFormats.PARAM.Read(bytes).Rows.Select(r => r.ID), rows.Select(r => r.Id));
        Assert.Equal(10020000, BitConverter.ToInt32(bytes, (int)RawParam.Row(bytes, 2650)!.Value));
        Assert.Equal(10040000, BitConverter.ToInt32(bytes, (int)RawParam.Row(bytes, 4650)!.Value));
    }
}
