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

    // ---------------------------------------------------------------- the table

    [Fact]
    public void Dsr_table_covers_every_dsr_travel_bonfire_once()
    {
        var tiers = TierTable.Load();
        var dsr = tiers.Bonfires.Where(b => b.Game == Game.Dsr).Select(b => b.Id).ToList();
        Assert.Equal(21, dsr.Count);
        foreach (int id in dsr)
        {
            var s = BonfireSpawns.Of(Game.Dsr, id);
            Assert.NotNull(s);
            Assert.Equal(id, s!.SaveId);
            Assert.InRange(s.Area, 10, 18);
        }
        Assert.Null(BonfireSpawns.Of(Game.Ds2, 2650));
        Assert.Null(BonfireSpawns.Of(Game.Ds3, 4002950));
        Assert.Null(BonfireSpawns.Of(Game.Dsr, 1021960)); // the object id is not the save's id
    }

    /// <summary>The real boot warp to Firelink (2026-11-07, Part A) saved (-47.32, -59.87, 53.17) facing 2.531 rad; the table's
    /// spawn region is where the game puts the character before it settles on the ground.</summary>
    [Fact]
    public void Dsr_firelink_row_matches_where_the_games_own_warp_landed()
    {
        var s = BonfireSpawns.Of(Game.Dsr, 1022960)!;
        Assert.Equal((10, 2), (s.Area, s.Block));
        Assert.Equal(0x0A020000u, s.DsrMapId);
        Assert.InRange(s.X, -47.32f - 0.2f, -47.32f + 0.2f);
        Assert.InRange(s.Y, -59.87f - 0.2f, -59.87f + 0.2f);
        Assert.InRange(s.Z, 53.17f - 0.2f, 53.17f + 0.2f);
        Assert.InRange(s.AngleRad, 2.531f - 0.01f, 2.531f + 0.01f);
    }

    [Theory]
    [InlineData("1\tm10_02\t1\t2\t3")]                // a field short
    [InlineData("1\tx10_02\t1\t2\t3\t0")]             // not a map name
    [InlineData("1\tm10_02\t1\tNaN\t3\t0")]           // not a position
    [InlineData("1\tm10_02\t1\t2\t3\t400")]           // not an angle
    public void Table_rows_that_do_not_parse_are_refused(string row) =>
        Assert.ThrowsAny<Exception>(() => BonfireSpawns.Parse(Game.Dsr, ["# c", "bonfire\tmap\tx\ty\tz\tangle_deg", row]));

    [Fact]
    public void Table_refuses_an_id_twice() =>
        Assert.Throws<InvalidDataException>(() => BonfireSpawns.Parse(Game.Dsr,
            ["bonfire\tmap\tx\ty\tz\tangle_deg", "1\tm10_02\t1\t2\t3\t0", "1\tm10_01\t1\t2\t3\t0"]));

    // ---------------------------------------------------------------- the DSR writer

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
        var spawn = BonfireSpawns.Of(Game.Dsr, 1022960)!;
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
        var spawn = BonfireSpawns.Of(Game.Dsr, 1012961)!; // Undead Burg, m10_01 like the slot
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
        var r = new DsrSaveWriter().Write(input, output, new WritePlan { Game = Game.Dsr, Slot = Slot, Spawn = BonfireSpawns.Of(Game.Dsr, 1022960) });
        Assert.False(r.Ok);
        Assert.Contains(r.Problems, p => p.StartsWith("Spawn:", StringComparison.Ordinal));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Ds2_and_ds3_writers_refuse_a_spawn()
    {
        var spawn = BonfireSpawns.Of(Game.Dsr, 1022960)!;
        string missing = Path.Combine(_dir, "none.sl2");
        var r2 = new Ds2SaveWriter().Write(missing, Path.Combine(_dir, "o2.sl2"), new WritePlan { Game = Game.Ds2, Slot = 1, Spawn = spawn });
        var r3 = new Ds3SaveWriter().Write(missing, Path.Combine(_dir, "o3.sl2"), new WritePlan { Game = Game.Ds3, Slot = 0, Spawn = spawn });
        Assert.False(r2.Ok);
        Assert.False(r3.Ok);
        Assert.Contains(r2.Problems, p => p.StartsWith("Spawn:", StringComparison.Ordinal));
        Assert.Contains(r3.Problems, p => p.StartsWith("Spawn:", StringComparison.Ordinal));
    }
}
