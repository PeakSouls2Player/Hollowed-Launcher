using Godot;

namespace DSCollection.Launcher.UI.Codex;

public partial class CodexPage
{
    /// <summary>From Search: an item's or spell's own description on the Lore tab.</summary>
    public void OpenLore(string name) => WhenLoaded(() => { ShowTab(1); _lore.Open(name); });

    /// <summary>From Search: an NPC's questline on the NPC Quests tab.</summary>
    public void OpenNpc(string name) => WhenLoaded(() => { ShowTab(2); _npcs.Open(name); });

    /// <summary>Runs <paramref name="then"/> once the Codex's data is read (at once when it already is).</summary>
    void WhenLoaded(Action then, int tries = 120)
    {
        if (_data != null) { then(); return; }
        EnsureLoaded();
        if (tries <= 0 || !IsInsideTree()) return;
        GetTree().CreateTimer(0.25).Timeout += () => { if (IsInstanceValid(this)) WhenLoaded(then, tries - 1); };
    }
}
