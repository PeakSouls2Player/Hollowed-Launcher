using DSCollection.Launcher.Model.Items;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// The icon cache's "done" marker records its source files (path, size, write time): a cache built before a source changed
/// is rebuilt (2026-12-03: icons\dsr-v1 built 10-30 from the install never picked up GearPort's ported DSR icons).
/// </summary>
public sealed class IconCacheMarkerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dsc-iconmarker-" + Guid.NewGuid().ToString("N"));

    public IconCacheMarkerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    string File(string name, string text, DateTime? written = null)
    {
        string p = Path.Combine(_dir, name);
        System.IO.File.WriteAllText(p, text);
        System.IO.File.SetLastWriteTimeUtc(p, written ?? new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc));
        return p;
    }

    [Fact]
    public void The_same_sources_keep_the_cache()
    {
        string a = File("menu.drb", "ptde"), b = File("menu_5.tpf.dcx", "atlas");
        string marker = Path.Combine(_dir, "done");
        IconCacheMarker.Write(marker, IconCacheMarker.Signature([a, b]), "950 icons");
        Assert.True(IconCacheMarker.IsCurrent(marker, IconCacheMarker.Signature([a, b])));
    }

    [Fact]
    public void A_changed_size_write_time_or_file_list_rebuilds()
    {
        string a = File("menu.drb", "ptde"), b = File("menu_5.tpf.dcx", "atlas");
        string marker = Path.Combine(_dir, "done");
        IconCacheMarker.Write(marker, IconCacheMarker.Signature([a, b]), "950 icons");

        File("menu_5.tpf.dcx", "atlas plus ported icons");   // size
        Assert.False(IconCacheMarker.IsCurrent(marker, IconCacheMarker.Signature([a, b])));

        IconCacheMarker.Write(marker, IconCacheMarker.Signature([a, b]), "1200 icons");
        File("menu_5.tpf.dcx", "atlas plus ported icons", new DateTime(2026, 11, 15, 17, 27, 0, DateTimeKind.Utc));   // same size, newer
        Assert.False(IconCacheMarker.IsCurrent(marker, IconCacheMarker.Signature([a, b])));

        IconCacheMarker.Write(marker, IconCacheMarker.Signature([a, b]), "1200 icons");
        string dlc = File("menu.drb.dcx", "dlc layout");   // a source added (the mod's layout)
        Assert.False(IconCacheMarker.IsCurrent(marker, IconCacheMarker.Signature([a, dlc, b])));
        Assert.True(IconCacheMarker.IsCurrent(marker, IconCacheMarker.Signature([a, b])));
    }

    [Fact]
    public void An_old_marker_without_a_signature_or_no_marker_is_stale()
    {
        string a = File("menu.drb", "ptde");
        string marker = Path.Combine(_dir, "done");
        Assert.False(IconCacheMarker.IsCurrent(marker, IconCacheMarker.Signature([a])));
        System.IO.File.WriteAllText(marker, @"950 icons from C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\menu");
        Assert.False(IconCacheMarker.IsCurrent(marker, IconCacheMarker.Signature([a])));
    }

    [Fact]
    public void Mod_menu_files_come_before_the_install_one_atlas_per_name()
    {
        string mod = Directory.CreateDirectory(Path.Combine(_dir, "mod")).FullName, install = Directory.CreateDirectory(Path.Combine(_dir, "install")).FullName;
        foreach (var n in new[] { "menu.drb", "menu.drb.dcx", "menu_0.tpf.dcx", "menu_5.tpf.dcx" }) System.IO.File.WriteAllText(Path.Combine(install, n), n);
        foreach (var n in new[] { "menu.drb.dcx", "menu_5.tpf.dcx" }) System.IO.File.WriteAllText(Path.Combine(mod, n), n);
        var files = Ds1IconFiles.Find([mod, install])!;
        Assert.Equal(Path.Combine(install, "menu.drb"), files.Ptde);   // only the install has PTDE's loose layout
        Assert.Equal(Path.Combine(mod, "menu.drb.dcx"), files.Dlc);
        Assert.Equal([Path.Combine(mod, "menu_5.tpf.dcx"), Path.Combine(install, "menu_0.tpf.dcx")], files.Atlases);
        Assert.Null(Ds1IconFiles.Find([mod]));   // no menu.drb anywhere
    }
}
