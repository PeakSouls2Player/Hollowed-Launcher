using DSCollection.Core.Model;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Saves;

/// <summary>
/// The pad lands on the chosen restore point. The d-pad walks the list and the detail follows; A on a row goes to
/// Restore, A on Restore asks once more ("Yes, restore"), B there steps back to the list. X keeps the chosen point
/// forever (or lets it go), Y backs up now, LT/RT step the world tabs.
/// </summary>
public partial class SavesPage : IPadPage, IPadHints, IPadActions, IPadOwnTabs
{
    /// <summary>A keyboard or pad player: focus, not the mouse, drives the page.</summary>
    static bool Steering => PadInput.Device != InputDevice.Mouse;

    public Control? PadFocus =>
        _selected != null && _rows.TryGetValue(_selected.BackupPath, out var row) && IsInstanceValid(row) && row.IsVisibleInTree() ? row
        : _rows.Values.FirstOrDefault(r => IsInstanceValid(r) && r.IsVisibleInTree()) ?? _backUpButton;

    public bool OwnsTabs => IsVisibleInTree();

    public void StepTab(int dir)
    {
        // The tabs' own order (All worlds, then WorldStyle.All).
        Game?[] order = [null, .. WorldStyle.All.Select(w => (Game?)w.Game)];
        int i = ((Array.IndexOf(order, _filter) + dir) % order.Length + order.Length) % order.Length;
        _filter = order[i];
        _worldSwitch.SelectWorld(_filter);
        _selected = null;
        Rebuild();
        Callable.From(() => PadFocus?.GrabFocus()).CallDeferred();
    }

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (focus != null && focus == _restoreButton) hints.Add(PadButton.A, _confirming ? "Yes, restore" : "Restore").Add(PadButton.B, "Back");
        else if (focus is Button b && _rows.ContainsValue(b)) hints.Add(PadButton.A, "Restore…");
        if (_selected != null && !_busy) hints.Add(PadButton.X, _selected.Pinned ? "Stop keeping" : "Keep forever");
        if (BackUpNow != null && !_busy) hints.Add(PadButton.Y, "Back up now");
        hints.Add(PadButton.LT, "World").Add(PadButton.RT, "World");
    }

    public bool PadAction(PadButton button)
    {
        if (_busy) return button is PadButton.X or PadButton.Y;
        switch (button)
        {
            case PadButton.X when _selected != null:
                TogglePin(_selected, !_selected.Pinned);
                return true;
            case PadButton.Y when BackUpNow != null:
                RunBackUpNow();
                return true;
        }
        return false;
    }

    /// <summary>B (or Esc) on Restore: drop the question and step back to the row, instead of the shell's Back leaving the page.</summary>
    void BackToList(InputEvent e, Button restore)
    {
        if (!e.IsActionPressed("ui_cancel")) return;
        restore.AcceptEvent();
        _confirming = false;
        ShowDetail();
        Callable.From(() => PadFocus?.GrabFocus()).CallDeferred();
    }
}
