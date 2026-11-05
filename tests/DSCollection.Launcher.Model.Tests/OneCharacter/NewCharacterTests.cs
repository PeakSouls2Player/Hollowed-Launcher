using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Looks;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.OneCharacter;
using Xunit;

namespace DSCollection.Launcher.Model.Tests.OneCharacter;

/// <summary>The launcher's character creator: class table, HP/stamina, names, and (with a real save in data/saves) a full make.</summary>
public class NewCharacterTests
{
    [Theory]
    [InlineData(10, 403)]
    [InlineData(12, 454)]   // Knight slots: base max HP 454
    [InlineData(14, 515)]
    [InlineData(18, 681)]   // Warrior slot: base max HP 681
    [InlineData(20, 764)]
    [InlineData(27, 1000)]
    public void Hp_follows_the_regulation_graph(int vigor, int hp) => Assert.Equal(hp, Ds3ClassStarts.HpFor(vigor));

    [Fact]
    public void Stamina_table_matches_the_saves()
    {
        Assert.Equal(95, Ds3ClassStarts.StaminaFor(11));
        Assert.Equal(97, Ds3ClassStarts.StaminaFor(12));
        Assert.Null(Ds3ClassStarts.StaminaFor(40));
    }

    [Fact]
    public void Ten_classes_add_up()
    {
        var classes = Ds3ClassStarts.FromTables();
        Assert.Equal(10, classes.Count);
        Assert.All(classes, c => Assert.Equal(c.SoulLevel, c.Stats.Sum() - 89));
        Assert.Equal(["Knight", "Mercenary", "Warrior", "Herald", "Thief", "Assassin", "Sorcerer", "Pyromancer", "Cleric", "Deprived"], classes.Select(c => c.Name));
    }

    [Theory]
    [InlineData("Ashen One", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Sixteen letters!", true)]
    [InlineData("Seventeen letters", false)]
    public void Names(string name, bool ok) => Assert.Equal(ok, NewCharacterSpec.NameProblem(name) == null);

    [Fact]
    public void Fresh_means_minutes_old_with_no_boss_and_no_death()
    {
        var ch = new GameCharacter { Game = Game.Ds3, Slot = 0, Name = "x", SoulLevel = 9, Stats = [], PlayTimeSeconds = 240, Deaths = 0, NewGamePlus = 0, SoulMemory = 0 };
        Assert.Empty(Ds3SlotProvisioner.FreshProblems(ch));
        Assert.NotEmpty(Ds3SlotProvisioner.FreshProblems(ch with { Deaths = 1 }));
        Assert.NotEmpty(Ds3SlotProvisioner.FreshProblems(ch with { BossesDefeated = ["iudex-gundyr"] }));
        Assert.NotEmpty(Ds3SlotProvisioner.FreshProblems(ch with { PlayTimeSeconds = 3600 }));
    }

    [Fact]
    public void Class_gear_replaces_the_start_gear_and_keeps_its_goods()
    {
        var start = new GameCharacter
        {
            Game = Game.Ds3, Slot = 3, Name = "MP", SoulLevel = 9, Stats = [],
            Inventory = [new(ItemCategory.Weapon, 2010000, 1), new(ItemCategory.Goods, 151, 3), new(ItemCategory.Goods, 191, 1)],
        };
        var thief = Ds3ClassStarts.FromTables()[4] with
        {
            Items = [new(ItemCategory.Weapon, 1010000, 1), new(ItemCategory.Ammo, 400600, 30), new(ItemCategory.Goods, 151, 3), new(ItemCategory.Goods, 117, 1)],
            Equipped = new Loadout([1010000, null, null], [null, null, null], null, null, null, null, new int?[4], []),
        };
        var made = NewCharacterMaker.Character(start, "Ashen One", thief);
        Assert.Equal("Ashen One", made.Name);
        Assert.Equal(5, made.SoulLevel);
        Assert.DoesNotContain(made.Inventory, i => i.Id == 2010000);
        Assert.Contains(made.Inventory, i => i.Id == 1010000);
        Assert.Contains(made.Inventory, i => i.Id == 191);                 // the start's Ashen Estus stays
        Assert.Single(made.Inventory, i => i.Id == 151);                   // Estus is not doubled
        Assert.Contains(made.Inventory, i => i.Id == 117);                 // the class's Darksign is added
    }

    static string? RealSave(string file)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "DSCollection.slnx")))
                return File.Exists(Path.Combine(d.FullName, "data", "saves", file)) ? Path.Combine(d.FullName, "data", "saves", file) : null;
        return null;
    }

    /// <summary>Every class made into a new slot of a copy of the real Collection save, from slot 2 used as the start.</summary>
    [Fact]
    public void Every_class_makes_a_character_on_a_real_save()
    {
        if (RealSave("BonfireCollection.sl2") is not { } save) return;   // data/saves is gitignored
        var start = new Ds3SlotProvisioner().Capture(save, 2) with { Kind = Ds3SlotProvisioner.KindFresh };
        var look = Ds3Look.Read(start.Part(Ds3SlotProvisioner.PartSlot)).Clone();
        look.BodyType = Ds3Look.TypeB;
        var migrator = new Migrator();
        string dir = Path.Combine(Path.GetTempPath(), "dsc-new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var c in Ds3ClassStarts.FromTables())
            {
                string outPath = Path.Combine(dir, c.Name + ".sl2");
                var made = NewCharacterMaker.Make(save, outPath, start, new NewCharacterSpec($"Test {c.Name}"[..Math.Min(16, 5 + c.Name.Length)], c.Id, look), Ds3ClassStarts.FromTables(), migrator);
                Assert.True(made.Ok, string.Join("; ", made.Problems));
                var back = MigrationSaves.Read(Game.Ds3, outPath).Single(x => x.Slot == made.Slot);
                Assert.Equal(c.SoulLevel, back.SoulLevel);
                Assert.Equal(c.Name, MigrationSaves.StartingClass(Game.Ds3, outPath, made.Slot!.Value));
                Assert.Equal(Ds3Look.TypeB, LookWriter.ReadDs3(outPath, made.Slot.Value)!.BodyType);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
