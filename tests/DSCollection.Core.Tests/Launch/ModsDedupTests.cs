using DSCollection.Core.Launch;
using Xunit;

namespace DSCollection.Core.Tests.Launch;

public sealed class ModsDedupTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "dsc-dedup-" + Guid.NewGuid().ToString("N"));

    public ModsDedupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    void Write(string rel, string text)
    {
        string p = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    string Read(string rel) => File.ReadAllText(Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public void No_manifest_does_nothing() => Assert.Null(ModsDedup.Restore(_root));

    [Fact]
    public void Missing_copies_are_made_once_then_the_stamp_skips_the_scan()
    {
        Write("ds3/1-bonfire/parts/bd_m_1362.partsbnd.dcx", "armor");
        Write("ds2/pack/gamedata/a.bnd", "hq");
        Write("ds2/pack/partslq/a.bnd", "already here");
        Write(ModsDedup.ManifestName,
            "# comment\nds3/1-bonfire/parts/bd_m_1362_l.partsbnd.dcx\tds3/1-bonfire/parts/bd_m_1362.partsbnd.dcx\r\n" +
            "ds2/pack/partslq/a.bnd\tds2/pack/gamedata/a.bnd\nds3/2-build/chr/new/c1.hkx\tds3/1-bonfire/parts/bd_m_1362.partsbnd.dcx\n");

        Assert.Equal(2, ModsDedup.Restore(_root));
        Assert.Equal("armor", Read("ds3/1-bonfire/parts/bd_m_1362_l.partsbnd.dcx"));
        Assert.Equal("armor", Read("ds3/2-build/chr/new/c1.hkx"));
        Assert.Equal("already here", Read("ds2/pack/partslq/a.bnd"));   // an existing file is never replaced
        Assert.True(File.Exists(Path.Combine(_root, ModsDedup.DoneName)));

        File.Delete(Path.Combine(_root, "ds3/2-build/chr/new/c1.hkx"));
        Assert.Null(ModsDedup.Restore(_root));                          // stamped: not scanned again
    }

    [Fact]
    public void A_missing_source_throws_and_leaves_no_stamp()
    {
        Write(ModsDedup.ManifestName, "a/copy.bin\ta/source.bin\n");
        Assert.Throws<IOException>(() => ModsDedup.Restore(_root));
        Assert.False(File.Exists(Path.Combine(_root, ModsDedup.DoneName)));
    }

    [Fact]
    public void A_path_outside_the_mods_folder_is_refused()
    {
        Write("a/source.bin", "x");
        Write(ModsDedup.ManifestName, "../escape.bin\ta/source.bin\n");
        Assert.Throws<IOException>(() => ModsDedup.Restore(_root));
        Assert.False(File.Exists(Path.Combine(_root, "..", "escape.bin")));
    }
}
