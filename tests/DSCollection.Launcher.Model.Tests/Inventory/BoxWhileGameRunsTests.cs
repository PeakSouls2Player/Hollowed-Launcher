using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.Inventory;

/// <summary>
/// While a Collection game runs the shared box waits (live sync stage 1, 2026-12-01): the card's Put in box / Take out,
/// a drag or the split view's controller/keyboard move all go through <see cref="SharedBoxService"/>, which refuses them
/// with "Changes wait for &lt;game&gt; to close." and leaves character.json as it was. The box shows the master as the game
/// has it (<see cref="SharedBoxService.LiveView"/>).
/// </summary>
public sealed class BoxWhileGameRunsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"box-running-{Guid.NewGuid():N}");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static readonly InventoryItem Sword = new(ItemCategory.Weapon, 2010003, 1, 3, null, "Long Sword");
    static readonly InventoryItem Shards = new(ItemCategory.Goods, 1000, 150);

    static GameCharacter Ds3Knight()
    {
        var b = StatClassTables.Baseline(Game.Ds3, "Knight");
        var st = b.Stats.ToArray();
        return new GameCharacter
        {
            Game = Game.Ds3, Slot = 0, Name = "TEST", SoulLevel = StatTranslator.SoulLevel(Game.Ds3, st, b),
            Stats = StatTranslator.StatNames(Game.Ds3).Select((n, i) => new KeyValuePair<string, int>(n, st[i])).ToArray(),
            Souls = 1000, Inventory = [Sword, Shards], BossesDefeated = [],
            Equipped = new Loadout([null, null, null], [null, null, null], null, null, null, null, [null, null, null, null], []),
        };
    }

    (CharacterStore Store, LauncherCharacter Master) Setup()
    {
        var store = new CharacterStore(_dir);
        var master = new Migrator().Import(Ds3Knight(), Game.Ds3, "Knight");
        store.Save(master);
        return (store, store.Load()!);
    }

    [Fact]
    public void Every_move_waits_while_a_game_runs_and_goes_through_once_it_closed()
    {
        var (store, master) = Setup();
        Game? running = Game.Dsr;
        var box = new SharedBoxService(store) { RunningGame = () => running };
        string file = Path.Combine(_dir, "character.json");
        var before = File.ReadAllBytes(file);
        string wait = SharedBoxService.WaitsFor(Game.Dsr);
        Assert.Equal("Changes wait for Dark Souls Remastered to close.", wait);

        int sword = master.Inventory.Single(i => i.Key == "long-sword").Uid;
        var bagSword = BoxDragItem.FromBag(Game.Ds3, "Long Sword", Sword, sword, false, false, false);
        Assert.Equal((false, wait), box.Deposit(sword));                         // the card's Put in box (by entry)
        Assert.Equal((false, wait), box.DepositRecord(Game.Ds3, Sword));         // the card's Put in box (by record)
        Assert.Equal((false, wait), BoxDrag.Execute(box, bagSword, null));       // a drag / the split view's Y move
        Assert.Equal(wait, box.Load().Blocked);                                  // the note over the box
        Assert.Equal(before, File.ReadAllBytes(file));

        // The game closed: the same move goes through, and taking it out waits again while a game runs.
        running = null;
        Assert.True(box.Deposit(sword).Ok);
        Assert.Null(box.Load().Blocked);
        running = Game.Ds2;
        var inBox = BoxDragItem.FromBox(box.Load().Items.Single());
        Assert.Equal((false, SharedBoxService.WaitsFor(Game.Ds2)), box.Withdraw(sword));   // the card's Take out
        Assert.Equal((false, SharedBoxService.WaitsFor(Game.Ds2)), BoxDrag.Execute(box, inBox, null));
        Assert.True(store.Load()!.Item(sword)!.InBox);
    }

    [Fact]
    public void The_box_shows_the_master_as_the_running_game_has_it_without_saving_it()
    {
        var (store, master) = Setup();
        int sword = master.Inventory.Single(i => i.Key == "long-sword").Uid;
        // Stand-in for the live fold (LauncherRoot: LiveMaster.Fold of the game's live character): the sword is in the box.
        var box = new SharedBoxService(store)
        {
            RunningGame = () => Game.Ds3,
            LiveView = m => { var c = m.Clone(); c.Item(sword)!.InBox = true; return c; },
        };
        var state = box.Load();
        Assert.Single(state.Items);
        Assert.Equal(sword, state.Items[0].Uid);
        Assert.False(store.Load()!.Item(sword)!.InBox);   // character.json is untouched
    }
}

/// <summary>Stage 2: where the running game takes box moves (DSR), the card's buttons and drags move inside it.</summary>
public sealed class BoxMovesInGameTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"box-ingame-{Guid.NewGuid():N}");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static readonly InventoryItem Firebombs = new(ItemCategory.Goods, 292, 3, Name: "Firebomb");
    static readonly InventoryItem Dagger = new(ItemCategory.Weapon, 101000, 1, Name: "Parrying Dagger");

    [Fact]
    public void A_move_in_the_running_game_goes_to_the_game_and_never_to_character_json()
    {
        var store = new CharacterStore(_dir);
        var calls = new List<string>();
        (bool, string) answer = (true, "");
        var box = new SharedBoxService(store)
        {
            RunningGame = () => Game.Dsr,
            MovesInGame = g => g == Game.Dsr,
            MoveInGame = (g, item, toBox, n) => { calls.Add($"{g} {(toBox ? "put" : "take")} {item.Category} {item.Id} x{n}"); return answer; },
        };
        var (ok, message) = box.DepositRecord(Game.Dsr, Firebombs, 2);
        Assert.True(ok, message);
        Assert.Contains("Firebomb x2 went into the box in Dark Souls Remastered", message);
        Assert.True(box.DepositRecord(Game.Dsr, Dagger, 5).Ok);          // one at a time for a weapon
        Assert.True(BoxDrag.Execute(box, BoxDragItem.FromBag(Game.Dsr, "Firebomb", Firebombs, null, true, false, false), 9).Ok); // clamped to 3
        Assert.Equal(["Dsr put Goods 292 x2", "Dsr put Weapon 101000 x1", "Dsr put Goods 292 x3"], calls);
        Assert.False(File.Exists(Path.Combine(_dir, "character.json")));

        // The game refuses: nothing changes, and why is shown.
        answer = (false, "it is equipped");
        Assert.Equal((false, "Not moved: it is equipped."), box.DepositRecord(Game.Dsr, Dagger));
        // Another game's bag still waits for the running one to close; so does a game that takes no moves.
        Assert.Equal((false, SharedBoxService.WaitsFor(Game.Dsr)), box.DepositRecord(Game.Ds3, Dagger));
        box.MovesInGame = _ => false;
        Assert.Equal((false, SharedBoxService.WaitsFor(Game.Dsr)), box.DepositRecord(Game.Dsr, Dagger));
        // Out of the game's own box (the bag view's boxed records), inside the game.
        box.MovesInGame = g => g == Game.Dsr;
        answer = (true, "");
        Assert.True(box.WithdrawRecord(Game.Dsr, Firebombs with { InStorage = true }, 2).Ok);
        Assert.Equal("Dsr take Goods 292 x2", calls[^1]);
        Assert.Equal((false, SharedBoxService.WaitsFor(Game.Dsr)), box.WithdrawRecord(Game.Ds2, Firebombs, 1));
        Assert.Equal(5, calls.Count);
    }
}
