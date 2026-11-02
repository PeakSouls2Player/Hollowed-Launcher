using DSCollection.Core.Launch;
using Xunit;

namespace DSCollection.Core.Tests.Launch;

[Collection("BundledMods")]
public sealed class BundledModsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "dsc-bundled-" + Guid.NewGuid().ToString("N"));

    public BundledModsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        BundledMods.Reset();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Missing_parts_are_null_so_the_dev_defaults_stay()
    {
        BundledMods.Reset(_root);
        Assert.Null(BundledMods.DsrSource);
        Assert.Null(BundledMods.Ds2LoaderDir);
        Assert.Null(BundledMods.Ds3Packages);
        Assert.Null(BundledMods.Me3Exe);
        Assert.Null(BundledMods.ModRoot);
    }

    [Fact]
    public void Shipped_parts_are_found_and_ds3_packages_load_in_name_order()
    {
        Directory.CreateDirectory(Path.Combine(_root, "dsr"));
        Directory.CreateDirectory(Path.Combine(_root, "ds2", "loader"));
        Directory.CreateDirectory(Path.Combine(_root, "ds3", "2-build"));
        Directory.CreateDirectory(Path.Combine(_root, "ds3", "1-bonfire"));
        Directory.CreateDirectory(Path.Combine(_root, "me3", "bin"));
        File.WriteAllText(Path.Combine(_root, "me3", "bin", "me3.exe"), "");
        BundledMods.Reset(_root);
        Assert.Equal(Path.Combine(_root, "dsr"), BundledMods.DsrSource);
        Assert.Equal(Path.Combine(_root, "ds2", "loader"), BundledMods.Ds2LoaderDir);
        Assert.Null(BundledMods.Ds2Pack);
        Assert.Equal([Path.Combine(_root, "ds3", "1-bonfire"), Path.Combine(_root, "ds3", "2-build")], BundledMods.Ds3Packages);
        Assert.Equal(Path.Combine(_root, "me3", "bin", "me3.exe"), BundledMods.Me3Exe);
        Assert.Equal(Path.Combine(_root, "ds3"), BundledMods.ModRoot);
    }

    [Fact]
    public void A_ds3_folder_without_subfolders_is_one_package()
    {
        Directory.CreateDirectory(Path.Combine(_root, "ds3"));
        BundledMods.Reset(_root);
        Assert.Equal([Path.Combine(_root, "ds3")], BundledMods.Ds3Packages);
    }
}
