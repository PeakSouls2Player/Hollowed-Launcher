using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;
using DSCollection.Core.Photos;

namespace DSCollection.Core.Tests.Photos;

public class PhotoGalleryTests
{
    [Fact]
    public void Parse_reads_game_time_and_filter_from_the_name_photo_mode_writes()
    {
        var p = PhotoGallery.Parse(@"x/DS3_2026-11-04_18-30-05_Ember.png", Game.Dsr, DateTime.MinValue, 10)!;
        Assert.Equal(Game.Ds3, p.Game);
        Assert.Equal(new DateTime(2026, 11, 4, 18, 30, 5), p.Taken);
        Assert.Equal("Ember", p.Filter);
        // A second shot in the same second gets -2.
        Assert.Equal("Natural", PhotoGallery.Parse("DSR_2026-01-02_03-04-05_Natural-2.png", Game.Ds3, DateTime.MinValue, 1)!.Filter);
    }

    [Fact]
    public void Parse_keeps_a_foreign_png_under_its_folder_game_and_file_time_and_skips_other_files()
    {
        var when = new DateTime(2025, 5, 5);
        var p = PhotoGallery.Parse("holiday.png", Game.Ds2, when, 3)!;
        Assert.Equal(Game.Ds2, p.Game);
        Assert.Equal(when, p.Taken);
        Assert.Null(PhotoGallery.Parse("DS3_2026-11-04_18-30-05_Ember.png.part", Game.Ds3, when, 3));
    }

    [Fact]
    public void List_is_newest_first_across_games_and_filters_by_game()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsc-photos-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "ds3"));
            Directory.CreateDirectory(Path.Combine(root, "dsr"));
            File.WriteAllBytes(Path.Combine(root, "ds3", "DS3_2026-11-04_18-30-05_Ember.png"), [1]);
            File.WriteAllBytes(Path.Combine(root, "dsr", "DSR_2026-11-05_08-00-00_Noir.png"), [1]);
            File.WriteAllBytes(Path.Combine(root, "dsr", "DSR_2026-11-05_08-00-01_Noir.png.part"), [1]);
            var gallery = new PhotoGallery(root);
            var all = gallery.List();
            Assert.Equal(["DSR_2026-11-05_08-00-00_Noir.png", "DS3_2026-11-04_18-30-05_Ember.png"], all.Select(p => p.FileName));
            Assert.Single(gallery.List(Game.Ds3));
            Assert.Empty(gallery.List(Game.Ds2));
            Assert.True(gallery.Delete(all[0]));
            Assert.Single(gallery.List());
            // Nothing outside the gallery is ever deleted.
            var outside = Path.Combine(Path.GetTempPath(), "dsc-outside-" + Guid.NewGuid().ToString("N") + ".png");
            File.WriteAllBytes(outside, [1]);
            Assert.False(gallery.Delete(new Photo(outside, Game.Ds3, DateTime.Now, "Natural", 1)));
            Assert.True(File.Exists(outside));
            File.Delete(outside);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Ini_section_and_pipe_message()
    {
        var ini = new AutoBootSettings { Photo = new PhotoSettings { Directory = @"C:\x\photos" } }.ToIni();
        Assert.Contains("[photo]\r\nenabled = 1\r\nhotkey = F9\r\ndir = C:\\x\\photos\r\n", ini);
        Assert.DoesNotContain("[photo]", new AutoBootSettings().ToIni());
        Assert.Equal("photo\ton\n", OverlayProtocol.Photo(true));
    }
}
