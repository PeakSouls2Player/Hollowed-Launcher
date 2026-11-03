namespace DSCollection.Launcher.UI.Codex;

public partial class NpcView
{
    /// <summary>From Search: lists the NPC (by name) and shows their questline.</summary>
    public void Open(string name)
    {
        _search.Text = name;
        Refresh();
        int i = _rows.FindIndex(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) i = 0;
        if (i >= _rows.Count) return;
        _list.Select(i);
        _list.EnsureCurrentIsVisible();
        ShowNpc(_rows[i]);
    }
}
