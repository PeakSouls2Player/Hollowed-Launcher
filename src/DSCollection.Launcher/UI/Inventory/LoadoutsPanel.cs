using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// The Equipment page's saved loadouts (<see cref="SavedLoadouts"/>, loadouts.json): one chip per loadout and a Save
/// button. A chip puts its loadout on the page's <see cref="LoadoutDraft"/>, so the tiles, the 3D character and the next
/// Travel all follow; items the character no longer holds are skipped and named in the line below. Pad: A equips,
/// X renames, Y opens Rename / Save current gear here / Delete. Mouse: right-click a chip for the same menu.
/// </summary>
public partial class LoadoutsPanel : VBoxContainer, IPadHints, IPadActions
{
    readonly SavedLoadouts _store = SavedLoadouts.Load();
    readonly EquipmentRules _rules;
    LoadoutDraft? _draft;
    SavedLoadout? _current;

    readonly HFlowContainer _chips;
    readonly Label _line;
    readonly LineEdit _rename;
    readonly PopupMenu _menu;
    readonly ConfirmationDialog _confirm;
    readonly Dictionary<Button, SavedLoadout> _byChip = new();
    SavedLoadout? _target;

    public LoadoutsPanel(EquipmentRules rules)
    {
        _rules = rules;
        AddThemeConstantOverride("separation", 6);
        AddChild(Ui.Label("LOADOUTS", "Caption"));
        _chips = new HFlowContainer();
        _chips.AddThemeConstantOverride("h_separation", 8);
        _chips.AddThemeConstantOverride("v_separation", 8);
        _chips.CustomMinimumSize = new Vector2(460, 0);
        AddChild(_chips);

        _rename = new LineEdit { Visible = false, MaxLength = SavedLoadouts.MaxNameLength, PlaceholderText = "Loadout name", CustomMinimumSize = new Vector2(300, 40), SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        _rename.TextSubmitted += _ => FinishRename(commit: true);
        _rename.FocusExited += () => FinishRename(commit: true);
        _rename.GuiInput += e =>
        {
            if (e.IsActionPressed("ui_cancel")) { FinishRename(commit: false); AcceptEvent(); }
        };
        AddChild(_rename);

        _line = Ui.Label("", "Caption");
        // One line, so the column never grows past the page (the full text is the tooltip).
        _line.ClipText = true;
        _line.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _line.MouseFilter = MouseFilterEnum.Pass;
        _line.CustomMinimumSize = new Vector2(460, 0);
        AddChild(_line);

        _menu = new PopupMenu();
        _menu.AddItem("Equip", 0);
        _menu.AddItem("Rename", 1);
        _menu.AddItem("Save current gear here", 2);
        _menu.AddSeparator();
        _menu.AddItem("Delete", 3);
        _menu.IdPressed += OnMenu;
        AddChild(_menu);

        _confirm = new ConfirmationDialog { Title = "Delete loadout", OkButtonText = "Delete", CancelButtonText = "Keep" };
        _confirm.Confirmed += () => { if (_target is { } t) Delete(t); };
        _confirm.Canceled += () => FocusChip(_target);
        AddChild(_confirm);

        _store.Changed += Rebuild;
        Rebuild();
        if (_store.Problem is { } p) Say(p);
    }

    /// <summary>The page's draft (a new one each time a character is read). Null: nothing to save or equip.</summary>
    public void Bind(LoadoutDraft? draft)
    {
        _draft = draft;
        _current = null;
        Rebuild();
        // DSC_LOADOUTS_SHOT=save|row|menu|rename|equip:<name> (for screenshots): one action once a character is read.
        if (draft != null && System.Environment.GetEnvironmentVariable("DSC_LOADOUTS_SHOT") is { Length: > 0 } shot)
            GetTree().CreateTimer(1.5).Timeout += () => ScreenshotAction(shot);
    }

    void ScreenshotAction(string shot)
    {
        var first = _store.For(_draft?.Game ?? DSCollection.Core.Model.Game.Ds3).FirstOrDefault();
        switch (shot)
        {
            case "save": SaveNew(); break;
            case "row": FocusChip(first); break;
            case "menu" when first != null:
                if (_byChip.FirstOrDefault(kv => ReferenceEquals(kv.Value, first)).Key is not { } chip) break;
                chip.GrabFocus();
                PadAction(PadButton.Y);
                break;
            case "rename" when first != null: StartRename(first); break;
            case var e when e.StartsWith("equip:") && _store.Find(e[6..]) is { } lo: Equip(lo); FocusChip(lo); break;
        }
    }

    // ================================================================ chips

    void Rebuild()
    {
        var focused = GetViewport()?.GuiGetFocusOwner() is Button b && _byChip.TryGetValue(b, out var had) ? had.Name : null;
        _chips.QueueFreeChildren();
        _byChip.Clear();
        var game = _draft?.Game ?? DSCollection.Core.Model.Game.Ds3;
        var group = new ButtonGroup { AllowUnpress = true };
        Button? refocus = null;
        foreach (var lo in _store.For(game))
        {
            var chip = new Button
            {
                Text = lo.Name, ThemeTypeVariation = "SlotButton", ToggleMode = true, ButtonGroup = group,
                FocusMode = FocusModeEnum.All, MouseDefaultCursorShape = CursorShape.PointingHand,
                CustomMinimumSize = new Vector2(0, 40),
                TooltipText = $"{lo.Name}: {lo.Slots.Count} items, saved {lo.SavedUtc.ToLocalTime():d MMM yyyy}\nRight-click for more",
            };
            chip.AddThemeFontSizeOverride("font_size", 14);
            chip.SetPressedNoSignal(_current != null && _current.Name == lo.Name);
            var l = lo;
            chip.Pressed += () => Equip(l);
            chip.GuiInput += e =>
            {
                if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }) OpenMenu(l, GetGlobalMousePosition());
            };
            _byChip[chip] = lo;
            _chips.AddChild(chip);
            if (lo.Name == focused) refocus = chip;
        }
        var save = new Button
        {
            Text = "+  SAVE CURRENT", ThemeTypeVariation = "SlotButton", FocusMode = FocusModeEnum.All,
            MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(0, 40), Disabled = _draft == null,
            TooltipText = "Save what is equipped now as a new loadout",
        };
        save.AddThemeFontSizeOverride("font_size", 14);
        save.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        save.Pressed += SaveNew;
        _chips.AddChild(save);
        if (refocus != null) Callable.From(() => { if (IsInstanceValid(refocus)) refocus.GrabFocus(); }).CallDeferred();
    }

    SavedLoadout? ChipLoadout(Control? focus) => focus is Button b && _byChip.TryGetValue(b, out var lo) ? lo : null;

    void FocusChip(SavedLoadout? lo)
    {
        Callable.From(() =>
        {
            var chip = _byChip.FirstOrDefault(kv => lo != null && kv.Value.Name == lo.Name).Key
                       ?? _chips.GetChildren().OfType<Button>().LastOrDefault(b => !b.IsQueuedForDeletion());
            if (chip != null && IsInstanceValid(chip)) chip.GrabFocus();
        }).CallDeferred();
    }

    // ================================================================ actions

    void Say(string text)
    {
        _line.Text = text;
        _line.TooltipText = text;
    }

    void Equip(SavedLoadout lo)
    {
        if (_draft == null) return;
        var result = SavedLoadouts.Apply(lo, _draft, _rules);
        _current = lo;
        Say(result.Summary(lo.Name) + (result.Missing.Count > 0 ? "" : "  ·  Travel takes it along"));
        foreach (var (chip, l) in _byChip) chip.SetPressedNoSignal(ReferenceEquals(l, lo));
    }

    void SaveNew()
    {
        if (_draft == null) return;
        var lo = _store.Save(_store.NextName(), _draft);
        _current = lo;
        Say(_store.Problem ?? $"Saved “{lo.Name}”  ·  X renames it");
        FocusChip(lo);
    }

    void Overwrite(SavedLoadout lo)
    {
        if (_draft == null) return;
        var saved = _store.Save(lo.Name, _draft);
        _current = saved;
        Say(_store.Problem ?? $"“{saved.Name}” now holds what is equipped");
        FocusChip(saved);
    }

    void StartRename(SavedLoadout lo)
    {
        _target = lo;
        _rename.Text = lo.Name;
        _chips.Visible = false;   // the box takes the chips' place, so the column keeps its height
        _rename.Visible = true;
        _rename.GrabFocus();
        _rename.SelectAll();
        Say("Type a name  ·  Enter keeps it, Esc cancels");
    }

    void FinishRename(bool commit)
    {
        if (!_rename.Visible) return;
        _rename.Visible = false;
        _chips.Visible = true;
        var lo = _target;
        if (commit && lo != null && _rename.Text.Trim() != lo.Name)
        {
            if (_store.Rename(lo, _rename.Text))
            {
                var renamed = _store.Find(_rename.Text);
                if (ReferenceEquals(_current, lo)) _current = renamed;
                lo = renamed;
            }
            else Say(_rename.Text.Trim().Length == 0 ? "A loadout needs a name." : $"There is already a loadout called “{_rename.Text.Trim()}”.");
        }
        if (_line.Text.StartsWith("Type a name")) Say(_store.Problem ?? "");
        FocusChip(lo);
    }

    void AskDelete(SavedLoadout lo)
    {
        _target = lo;
        _confirm.DialogText = $"Delete the loadout “{lo.Name}”? The items stay in your inventory.";
        _confirm.PopupCentered();
        _confirm.GetCancelButton().GrabFocus();
    }

    void Delete(SavedLoadout lo)
    {
        if (!_store.Delete(lo)) return;
        if (ReferenceEquals(_current, lo)) _current = null;
        Say(_store.Problem ?? $"Deleted “{lo.Name}”");
        FocusChip(null);
    }

    void OpenMenu(SavedLoadout lo, Vector2 at)
    {
        _target = lo;
        _menu.Position = (Vector2I)at;
        _menu.Popup();
        _menu.SetFocusedItem(0);
    }

    void OnMenu(long id)
    {
        if (_target is not { } lo) return;
        switch (id)
        {
            case 0: Equip(lo); FocusChip(lo); break;
            case 1: StartRename(lo); break;
            case 2: Overwrite(lo); break;
            case 3: AskDelete(lo); break;
        }
    }

    // ================================================================ pad

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (focus == _rename) { hints.Add(PadButton.A, "Type").Add(PadButton.B, "Cancel"); return; }
        if (ChipLoadout(focus) is null) { if (focus is Button) hints.Add(PadButton.A, "Save loadout"); return; }
        hints.Add(PadButton.A, "Equip").Add(PadButton.X, "Rename").Add(PadButton.Y, "Options");
    }

    public bool PadAction(PadButton button)
    {
        var focus = GetViewport().GuiGetFocusOwner();
        if (focus == _rename) return true;   // typing: X and Y do nothing else (no body change behind the box)
        if (ChipLoadout(focus) is not { } lo) return false;
        if (button == PadButton.X) { StartRename(lo); return true; }
        if (button == PadButton.Y)
        {
            var chip = _byChip.First(kv => ReferenceEquals(kv.Value, lo)).Key;
            OpenMenu(lo, chip.GlobalPosition + new Vector2(0, chip.Size.Y + 4));
            return true;
        }
        return false;
    }
}
