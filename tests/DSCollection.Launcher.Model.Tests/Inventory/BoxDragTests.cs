using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;

namespace DSCollection.Launcher.Model.Tests.Inventory;

/// <summary>Character &gt; Inventory side by side: what a drop between the bag and the Bottomless Box asks and moves.</summary>
public sealed class BoxDragTests
{
    sealed class FakeBox : IBoxMoves
    {
        public readonly List<string> Calls = [];
        public (bool Ok, string Message) DepositRecord(Game game, InventoryItem record, int? count = null)
        {
            Calls.Add($"deposit {game} {record.Category} {record.Id} q{record.Quantity} n{count?.ToString() ?? "all"}");
            return (true, "in");
        }
        public (bool Ok, string Message) Withdraw(int uid, int? units = null)
        {
            Calls.Add($"withdraw {uid} n{units?.ToString() ?? "all"}");
            return (true, "out");
        }
    }

    static readonly InventoryItem Sword = new(ItemCategory.Weapon, 2000000, 1, 5);
    static readonly InventoryItem Knives = new(ItemCategory.Goods, 290, 12);

    static BoxDragItem BagSword(bool equipped = false) => BoxDragItem.FromBag(Game.Ds3, "Longsword", Sword, 41, false, false, equipped);
    static BoxDragItem BagKnives() => BoxDragItem.FromBag(Game.Ds3, "Throwing Knife", Knives, 77, true, false, false);
    static BoxDragItem Boxed(int uid, int qty, bool stackable) =>
        BoxDragItem.FromBox(new BoxEntry(uid, "k", "Item", new InventoryItem(ItemCategory.Goods, 290, qty), Game.Dsr, qty, stackable, []));

    [Fact]
    public void A_weapon_dropped_on_the_box_goes_in_whole()
    {
        var plan = BoxDrag.Plan(BagSword(), BoxSide.Box, wholeStack: false, blocked: null);
        Assert.Equal(BoxDropKind.Move, plan.Kind);
        var box = new FakeBox();
        Assert.True(BoxDrag.Execute(box, BagSword(), plan.Count).Ok);
        Assert.Equal(["deposit Ds3 Weapon 2000000 q1 nall"], box.Calls);
    }

    [Fact]
    public void An_equipped_weapon_still_goes_in()
    {
        Assert.Equal(BoxDropKind.Move, BoxDrag.Plan(BagSword(equipped: true), BoxSide.Box, false, null).Kind);
    }

    [Fact]
    public void A_stack_asks_how_many_with_all_as_the_default()
    {
        var plan = BoxDrag.Plan(BagKnives(), BoxSide.Box, wholeStack: false, blocked: null);
        Assert.Equal(BoxDropKind.AskCount, plan.Kind);
        Assert.Equal(12, plan.Count);
        var box = new FakeBox();
        BoxDrag.Execute(box, BagKnives(), 5);
        Assert.Equal(["deposit Ds3 Goods 290 q12 n5"], box.Calls);
    }

    [Fact]
    public void Shift_moves_the_whole_stack_and_counts_are_clamped()
    {
        var plan = BoxDrag.Plan(BagKnives(), BoxSide.Box, wholeStack: true, blocked: null);
        Assert.Equal(new BoxDrop(BoxDropKind.Move, Count: 12), plan);
        var box = new FakeBox();
        BoxDrag.Execute(box, BagKnives(), plan.Count);
        BoxDrag.Execute(box, BagKnives(), 99);
        BoxDrag.Execute(box, BagKnives(), 0);
        Assert.Equal(["deposit Ds3 Goods 290 q12 n12", "deposit Ds3 Goods 290 q12 n12", "deposit Ds3 Goods 290 q12 n1"], box.Calls);
    }

    [Fact]
    public void The_view_quantity_is_what_is_offered_after_part_went_in()
    {
        // The save still holds 12 until the next travel; 4 went in already, so the view (and the move) has 8.
        var item = BagKnives() with { Quantity = 8 };
        var box = new FakeBox();
        BoxDrag.Execute(box, item, null);
        Assert.Equal(["deposit Ds3 Goods 290 q8 n8"], box.Calls);
    }

    [Fact]
    public void Taking_out_withdraws_the_entry_by_uid()
    {
        var box = new FakeBox();
        var single = Boxed(9, 1, false);
        Assert.Equal(BoxDropKind.Move, BoxDrag.Plan(single, BoxSide.Bag, false, null).Kind);
        BoxDrag.Execute(box, single, null);
        var stack = Boxed(10, 30, true);
        var ask = BoxDrag.Plan(stack, BoxSide.Bag, false, null);
        Assert.Equal((BoxDropKind.AskCount, 30), (ask.Kind, ask.Count!.Value));
        BoxDrag.Execute(box, stack, 7);
        BoxDrag.Execute(box, stack, BoxDrag.Plan(stack, BoxSide.Bag, true, null).Count);
        Assert.Equal(["withdraw 9 n1", "withdraw 10 n7", "withdraw 10 n30"], box.Calls);
    }

    [Fact]
    public void A_drop_on_its_own_side_does_nothing()
    {
        Assert.Equal(BoxDrop.None, BoxDrag.Plan(BagSword(), BoxSide.Bag, false, null));
        Assert.Equal(BoxDrop.None, BoxDrag.Plan(Boxed(1, 1, false), BoxSide.Box, false, "blocked"));
    }

    [Fact]
    public void Refusals_keep_the_cards_rules()
    {
        var bound = BoxDragItem.FromBag(Game.Ds2, "Pharros' Lockstone", new InventoryItem(ItemCategory.Goods, 60536000, 1), null, true, true, false);
        Assert.Equal(BoxDrop.Refuse(BoxDrag.GameBoundMessage), BoxDrag.Plan(bound, BoxSide.Box, false, null));
        var stranger = BoxDragItem.FromBag(Game.Dsr, "Club", new InventoryItem(ItemCategory.Weapon, 303000, 1), null, false, false, false);
        Assert.Equal(BoxDrop.Refuse(BoxDrag.NotSharedMessage), BoxDrag.Plan(stranger, BoxSide.Box, false, null));
        var inGameBox = BoxDragItem.FromBag(Game.Ds3, "Longsword", Sword with { InStorage = true }, 41, false, false, false);
        Assert.Equal(BoxDrop.Refuse(BoxDrag.AlreadyBoxedMessage), BoxDrag.Plan(inGameBox, BoxSide.Box, false, null));
    }

    [Fact]
    public void Nothing_moves_while_a_cut_short_write_is_pending_or_over_a_running_game()
    {
        const string blocked = "An earlier Dark Souls III save write was cut short.";
        Assert.Equal(BoxDrop.Refuse(blocked), BoxDrag.Plan(BagSword(), BoxSide.Box, true, blocked));
        Assert.Equal(BoxDrop.Refuse(blocked), BoxDrag.Plan(Boxed(3, 5, true), BoxSide.Bag, true, blocked));
        Assert.Equal(BoxDrop.Refuse("live"), BoxDrag.Plan(BagKnives(), BoxSide.Box, true, null, readOnly: "live"));
    }

    [Fact]
    public void Execute_without_a_record_or_uid_moves_nothing()
    {
        var box = new FakeBox();
        Assert.False(BoxDrag.Execute(box, BagSword() with { Record = null }, null).Ok);
        Assert.False(BoxDrag.Execute(box, Boxed(1, 1, false) with { Uid = null }, null).Ok);
        Assert.Empty(box.Calls);
    }
}
