using System.Text;
using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using Xunit;

namespace DSCollection.Core.Tests.Graphics;

/// <summary>The raw driver database reader and <see cref="FrameGen.StateOf"/>, on bytes laid out as driver 617.42 saves them.</summary>
public sealed class DrsDatabaseTests
{
    /// <summary>Builds a database: some header bytes, then each profile as 53 00 | size | size | count | name offset,
    /// its records (dword: A4 00 10 00 | id | flags | value; string: A5 00 | size | id | flags | UTF-16), then its name.</summary>
    private sealed class Db
    {
        private readonly MemoryStream _bytes = new();
        private readonly BinaryWriter _w;

        public Db()
        {
            _w = new BinaryWriter(_bytes);
            _w.Write(Encoding.ASCII.GetBytes("DVSReal r617_07 617.42\0\0")); // not a profile
        }

        public Db Profile(string name, params (uint Id, uint Flags, object Value)[] records)
        {
            var body = new MemoryStream();
            var b = new BinaryWriter(body);
            foreach (var (id, flags, value) in records)
            {
                if (value is uint dword)
                {
                    b.Write((ushort)0xA4); b.Write((ushort)16); b.Write(id); b.Write(flags); b.Write(dword);
                    continue;
                }
                byte[] text = Encoding.Unicode.GetBytes((string)value + "\0");
                int size = (12 + text.Length + 3) / 4 * 4;
                b.Write((ushort)0xA5); b.Write((ushort)size); b.Write(id); b.Write(flags); b.Write(text);
                b.Write(new byte[size - 12 - text.Length]);
            }
            byte[] nameBytes = Encoding.Unicode.GetBytes(name + "\0");
            int start = (int)_bytes.Length, total = (16 + (int)body.Length + nameBytes.Length + 3) / 4 * 4;
            _w.Write((ushort)0x53); _w.Write((ushort)total); _w.Write(total); _w.Write(records.Length);
            _w.Write(start + 16 + (int)body.Length);
            _w.Write(body.ToArray());
            _w.Write(nameBytes);
            _w.Write(new byte[total - 16 - (int)body.Length - nameBytes.Length]);
            return this;
        }

        public byte[] Bytes => _bytes.ToArray();
    }

    private const uint Driver = 0x1000, User = 0x1002;

    [Fact]
    public void Records_carry_the_profile_that_holds_them_past_string_records()
    {
        var db = new Db()
            .Profile("Dark Souls II", (0x00A06946, Driver, 0x80020F5u), (0x10E41E06, User, 0u))
            .Profile("Dark Souls III", (FrameGen.SmoothMotion, User, 2u), (0x00A06946, Driver, "Buffers=(Depth)"),
                (0x10E41E06, User, 0u), (FrameGen.SmoothMotionEnable, User, 1u))
            .Bytes;

        Assert.Equal(["Dark Souls II", "Dark Souls III"], DrsDatabase.Records(db, 0x10E41E06).Select(r => r.Profile));
        var sm = Assert.Single(DrsDatabase.Records(db, FrameGen.SmoothMotion));
        Assert.Equal(("Dark Souls III", 2u, true), (sm.Profile, sm.Value, sm.UserSet));
        Assert.Equal("Dark Souls III", DrsDatabase.Find(db, "Dark Souls III", FrameGen.SmoothMotionEnable)?.Profile);
        Assert.Null(DrsDatabase.Find(db, "Dark Souls II", FrameGen.SmoothMotion));
        Assert.DoesNotContain(DrsDatabase.Records(db, 0x00A06946), r => r.Profile == "Dark Souls III"); // the string one is not a dword
    }

    [Fact]
    public void A_record_outside_any_profile_has_no_name_and_garbage_reads_as_nothing()
    {
        var bytes = new Db().Profile("Dark Souls", (0x106D5CFF, Driver, 0u)).Bytes.ToList();
        bytes.AddRange([0xA4, 0, 0x10, 0, 0x43, 0xF5, 0x05, 0, 0x02, 0x10, 0, 0, 2, 0, 0, 0]); // a stray record after the last profile
        Assert.Equal("?", Assert.Single(DrsDatabase.Records([.. bytes], FrameGen.SmoothMotion)).Profile);

        var noise = new byte[4096];
        new Random(7).NextBytes(noise);
        Assert.Empty(DrsDatabase.Records(noise, FrameGen.SmoothMotion));
    }

    [Fact]
    public void The_selector_file_picks_the_database()
    {
        string dir = Directory.CreateTempSubdirectory("dsc-drs-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "nvdrsdb0.bin"), [0]);
            File.WriteAllBytes(Path.Combine(dir, "nvdrsdb1.bin"), [1, 1]);
            Assert.Equal(1, DrsDatabase.ReadCurrent(dir)?.Length); // no nvdrssel.bin: 0
            File.WriteAllBytes(Path.Combine(dir, "nvdrssel.bin"), [1]);
            Assert.Equal(2, DrsDatabase.ReadCurrent(dir)?.Length);
            Assert.Null(DrsDatabase.ReadCurrent(Path.Combine(dir, "missing")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void State_is_on_off_or_unknown_from_the_first_candidate_the_driver_knows()
    {
        var db = new Db()
            .Profile("Dark Souls III", (FrameGen.SmoothMotion, User, 2u), (FrameGen.SmoothMotionEnable, User, 1u))
            .Profile("Dark Souls II", (FrameGen.SmoothMotion, User, 0u))
            .Profile("Dark Souls Remastered", (FrameGen.SmoothMotionEnable, User, 1u)) // stale legacy value
            .Bytes;
        var on = FrameGen.StateOf("Dark Souls III", db);
        Assert.Equal((SmoothMotionState.On, FrameGen.SmoothMotion, 2u), (on.State, on.SettingId, on.Value));
        Assert.Equal("On in NVIDIA App", on.Label);
        Assert.Equal(SmoothMotionState.Off, FrameGen.StateOf("Dark Souls II", db).State);
        Assert.Equal(SmoothMotionState.Off, FrameGen.StateOf("Dark Souls Remastered", db).State); // the driver has 0x5F543
        Assert.Equal("Unknown", FrameGen.StateOf("Dark Souls III", null).Label);

        // A driver that never heard of 0x5F543 goes by the legacy enable.
        var old = new Db().Profile("Dark Souls Remastered", (FrameGen.SmoothMotionEnable, User, 1u)).Bytes;
        Assert.Equal((SmoothMotionState.On, FrameGen.SmoothMotionEnable), (FrameGen.StateOf("Dark Souls Remastered", old).State, FrameGen.StateOf("Dark Souls Remastered", old).SettingId));
        Assert.Equal(SmoothMotionState.Off, FrameGen.StateOf("Dark Souls", old).State);
    }

    [Fact]
    public void ReadState_finds_the_exes_profile_and_needs_a_driver()
    {
        var db = new Db().Profile("Dark Souls III", (FrameGen.SmoothMotion, User, 2u)).Bytes;
        Assert.Equal(SmoothMotionState.On, FrameGen.ReadState(Game.Ds3, () => new OneProfile("DarkSoulsIII.exe", "Dark Souls III"), () => db).State);
        Assert.Equal(SmoothMotionState.Off, FrameGen.ReadState(Game.Ds2, () => new OneProfile("DarkSoulsIII.exe", "Dark Souls III"), () => db).State);
        Assert.Equal(SmoothMotionState.Unknown, FrameGen.ReadState(Game.Ds3, () => null, () => db).State);
        Assert.Equal(SmoothMotionState.Unknown, FrameGen.ReadState(Game.Ds3, () => new OneProfile("DarkSoulsIII.exe", "Dark Souls III"), () => null).State);
    }

    private sealed class OneProfile(string exe, string profile) : IDrsSession
    {
        public string? FindAppProfile(string e) => e == exe ? profile : null;
        public bool CreateAppProfile(string p, string e) => false;
        public bool DeleteProfile(string p) => false;
        public DrsValue? Get(string p, uint id) => null;
        public bool Set(string p, uint id, uint value) => false;
        public bool Delete(string p, uint id) => false;
        public bool Save() => false;
        public void Dispose() { }
    }
}
