using DSCollection.Core.Migration;

namespace DSCollection.Core.Tests.Migration;

/// <summary>The launcher's item favorites ride on the shared character: they survive the JSON round trip and
/// <see cref="LauncherCharacter.Clone"/> (Migrator.ReadBackDetailed starts from a clone), and a file without them stays without.</summary>
public class FavoritesFieldTests
{
    [Fact]
    public void FavoritesSurviveCloneAndJson()
    {
        var ch = new LauncherCharacter { Name = "Ashen", Favorites = ["dagger", "dsr:weapon:100000"] };
        var clone = ch.Clone();
        Assert.Equal(ch.Favorites, clone.Favorites);
        Assert.NotSame(ch.Favorites, clone.Favorites);
        Assert.Equal(ch.Favorites, LauncherCharacter.FromJson(ch.ToJson()).Favorites);
    }

    [Fact]
    public void NoFavoritesWritesNoField()
    {
        var ch = new LauncherCharacter { Name = "Ashen" };
        Assert.DoesNotContain("favorites", ch.ToJson());
        Assert.Null(ch.Clone().Favorites);
    }
}
