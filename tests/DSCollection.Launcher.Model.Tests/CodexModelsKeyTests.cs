using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

public class CodexModelsKeyTests
{
    [Fact]
    public void Wiki_titles_meet_the_games_own_item_names()
    {
        Assert.Equal(CodexModels.Key("Red and White Round Shield"), CodexModels.Key("Red & White Round Shield"));
        Assert.Equal(CodexModels.Key("Tin Crystallization Catalyst"), CodexModels.Key("Tin Crystallization Ctlyst."));
        Assert.Equal("lautrecs comrade warrior", CodexModels.Key("Lautrec's Comrade, Warrior"));
    }
}
