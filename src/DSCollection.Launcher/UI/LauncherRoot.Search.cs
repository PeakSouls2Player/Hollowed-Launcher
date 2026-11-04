using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Search;
using DSCollection.Launcher.UI.Search;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Search over every page (<see cref="SearchPanel"/>): Ctrl+K or "/" on the keyboard, View on a pad (outside a game; in
/// a game View goes back to it), R3 where the page does not use it, or the magnifier on the top bar. A result goes to
/// its page in its world: a lord's page on Bosses, an item's or spell's description and an NPC's questline in the Codex,
/// a bonfire's area and a pin on the Map, a page by name; the last row searches the wiki.
/// </summary>
public partial class LauncherRoot
{
    SearchPanel _search = null!;

    /// <summary>Called once from _Ready, after SetUpPad.</summary>
    void SetUpSearch()
    {
        _search = new SearchPanel { Pages = Pages, Settings = _settings, World = () => _world };
        AddChild(_search);
        MoveChild(_search, _curtain.GetIndex()); // over the pages and the nav, under the travel curtain
        _search.Chosen += GoToResult;
        _search.FocusLost += () => _pad.FocusDefault();
        _search.WikiRequested += q => { GoToPage("Codex"); _codex.Open(q); };
        _nav.SearchPressed += () => OpenSearch();

        // The pad, the prompts and the shell's own keys stand aside while the panel is up.
        var blocked = _pad.Blocked;
        _pad.Blocked = () => blocked() || _search.Visible;
        var prompts = _prompts.Source;
        _prompts.Source = hints =>
        {
            if (_search.Visible) { _search.AddPadHints(hints); return; }
            prompts(hints);
            // On a pad, View opens Search (in a game it goes back to the game); keys and mouse have Ctrl+K and the magnifier.
            if (PadInput.Device == InputDevice.Pad && !_inGame && !_chooser.Visible && !hints.Has(PadButton.View)) hints.Add(PadButton.View, "Search");
        };

        // The keys that open it: a node first in the tree, so pages that use R3 or "/" themselves get them first.
        var keys = new SearchKeys(this);
        AddChild(keys);
        MoveChild(keys, 0);

        // DSC_SEARCH=<words> opens the panel with those words (screenshots).
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_SEARCH") is { } shot)
            GetTree().CreateTimer(2.5).Timeout += () => OpenSearch(shot);
    }

    bool CanSearch => !_titleShowing && !_curtain.Visible && !_chooser.Visible && !PadBindings.Capturing;

    public void OpenSearch(string? text = null)
    {
        if (!CanSearch) return;
        _search.ReduceMotion = _ui.ReduceMotion;
        _search.Open(text);
        _audio.Move();
    }

    void GoToResult(SearchEntry e)
    {
        if (e.Game is { } g && g != _world && e.Kind != SearchKind.Page) SetWorld(g);
        switch (e.Kind)
        {
            case SearchKind.Page:
                GoToPage(e.Key);
                break;
            case SearchKind.Boss:
                GoToPage("Bosses");
                _bosses.OpenBoss(e.Game ?? _world, e.Key);
                break;
            case SearchKind.Npc:
                GoToPage("Codex");
                _codex.OpenNpc(e.Title);
                break;
            case SearchKind.Bonfire or SearchKind.Area:
                GoToPage("Map");
                _map.OpenArea(e.Game ?? _world, e.Key);
                break;
            case SearchKind.Pin:
                GoToPage("Map");
                _map.OpenPin(e.Key);
                break;
            default: // items, gear and spells: their own words in the Codex
                GoToPage("Codex");
                _codex.OpenLore(e.Key);
                break;
        }
    }

    /// <summary>Opens Search from anywhere: Ctrl+K always; "/", View (outside a game) and R3 when nothing else took them.</summary>
    sealed partial class SearchKeys(LauncherRoot root) : Node
    {
        public SearchKeys() : this(null!) { }

        public override void _Input(InputEvent e)
        {
            if (root._search.Visible || !root.CanSearch) return;
            if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.K, CtrlPressed: true }
                || e is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.Back } && !root._inGame)
            {
                root.OpenSearch();
                GetViewport().SetInputAsHandled();
            }
        }

        public override void _UnhandledInput(InputEvent e)
        {
            if (root._search.Visible || !root.CanSearch) return;
            bool slash = e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Slash } && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit);
            bool r3 = e is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.RightStick };
            if (!slash && !r3) return;
            root.OpenSearch();
            GetViewport().SetInputAsHandled();
        }
    }
}
