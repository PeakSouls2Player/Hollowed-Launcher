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
    public void Item_data_comes_from_the_shipped_mods_first_and_the_dev_folders_after()
    {
        Directory.CreateDirectory(Path.Combine(_root, "ds2", "pack"));
        Directory.CreateDirectory(Path.Combine(_root, "ds3", "1-bonfire"));
        Directory.CreateDirectory(Path.Combine(_root, "ds3", "2-build"));
        BundledMods.Reset(_root);
        Assert.Equal([Path.Combine(_root, "ds2", "pack", "title", "enc_regulation.bnd.dcx"), Games.Ds2.Ds2ParamTables.DevRegulation],
            Games.Ds2.Ds2ParamTables.DefaultRegulations);
        // The later package wins, as in me3's load order.
        Assert.Equal(Path.Combine(_root, "ds3", "2-build", "Data0.bdt"), Games.Ds3.Ds3ParamTables.DefaultRegulations[0]);
        Assert.Equal(Path.Combine(_root, "ds3", "1-bonfire", "Data0.bdt"), Games.Ds3.Ds3ParamTables.DefaultRegulations[1]);
        Assert.Equal(Games.Ds3.Ds3ParamTables.DevRegulation, Games.Ds3.Ds3ParamTables.DefaultRegulations[2]);
    }

    [Fact]
    public void Without_shipped_mods_the_dev_folders_stay_the_defaults()
    {
        BundledMods.Reset(_root);
        Assert.Equal([Games.Ds2.Ds2ParamTables.DevRegulation], Games.Ds2.Ds2ParamTables.DefaultRegulations);
        Assert.Equal(Games.Ds3.Ds3ParamTables.DevRegulation, Games.Ds3.Ds3ParamTables.DefaultRegulations[0]);
    }

    [Fact]
    public void A_ds3_folder_without_subfolders_is_one_package()
    {
        Directory.CreateDirectory(Path.Combine(_root, "ds3"));
        BundledMods.Reset(_root);
        Assert.Equal([Path.Combine(_root, "ds3")], BundledMods.Ds3Packages);
    }
}
