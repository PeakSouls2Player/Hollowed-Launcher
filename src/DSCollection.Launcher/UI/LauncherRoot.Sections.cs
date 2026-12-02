using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The launcher's navigation (the overhaul of 2026-11-16, <see cref="Sections"/>): Home is the bonfire with one menu;
/// an entry opens a section, one window with one header whose tabs are the section's pages (LB / RB, Q / E). The quick
/// menu (Start, Tab, the header's sun emblem) jumps between sections from anywhere, and is the way in over a running
/// game. The flat page list and GoToPage(name) are unchanged underneath.
/// </summary>
public partial class LauncherRoot
{
    QuickMenu _quick = null!;

    /// <summary>Called once from _Ready, after the pages, the pad and the search exist.</summary>
    void SetUpSections()
    {
        _nav.TabChosen += OpenTab;
        _nav.QuickPressed += () => ToggleQuickMenu();
        _home.SectionRequested += OpenSection;
        _home.ExitRequested += OpenQuitPrompt;
        _home.BonfiresRequested += () => GoToPage("Bonfires");
        _home.MenuMoved += () => _audio.Move();
        _home.ModalChanged += on => { _nav.Dim(on); _prompts.Dim(on); };
        // A page that changes its own view (a wiki link opening from the lore, DSC_JOURNEY_VIEW): the lit tab follows.
        foreach (var page in _pages)
            if (page is ISectionViews views)
            {
                var p = page;
                views.SectionViewChanged += () => { if (_page >= 0 && _pages[_page] == p) _nav.SetView(views.SectionView); };
            }
        // Status is two pages under one tab (Attributes: the respec; Covenants): each carries the switch between them.
        StatusSwitch.Chosen += name => GoToPage(name);

        _quick = new QuickMenu();
        AddChild(_quick);
        MoveChild(_quick, _curtain.GetIndex()); // over the pages and the header, under the travel curtain
        _quick.Moved += () => _audio.Move();
        _quick.Cancelled += () => { _audio.Back(); if (PadInput.Device != InputDevice.Mouse) _pad.FocusDefault(); };
        _quick.Chosen += key =>
        {
            _audio.Confirm();
            if (key == "Search") { OpenSearch(); return; }
            if (key == "Exit") { OpenQuitPrompt(); return; }
            if (key == "Home") GoTo(0);
            else if (Sections.Named(key) is { } section) OpenSection(section);
            if (PadInput.Device != InputDevice.Mouse) Callable.From(() => _pad.FocusDefault()).CallDeferred();
        };

        // The pad, the prompts and the shell's own keys stand aside while the menu is up.
        var blocked = _pad.Blocked;
        _pad.Blocked = () => blocked() || _quick.Visible;
        var prompts = _prompts.Source;
        _prompts.Source = hints =>
        {
            if (_quick.Visible) { hints.Add(PadButton.A, "Open").Add(PadButton.B, "Close").Add(PadButton.DPadH, "Choose"); return; }
            prompts(hints);
        };

        var keys = new QuickKeys(this);
        AddChild(keys);

        // DSC_PREVIEW_QUICK=1 (or a section's name, or Exit) opens the quick menu for screenshots.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_QUICK") is { Length: > 0 } quick)
            GetTree().CreateTimer(3).Timeout += () => OpenQuickMenu(quick == "Exit" ? "Exit" : Sections.Named(quick)?.Name);
    }

    /// <summary>Nothing modal is up: the quick menu may open.</summary>
    bool CanOpenQuick => !_titleShowing && !_curtain.Visible && !_chooser.Visible && !_quitPrompt.Visible && !_search.Visible && !PadBindings.Capturing && !SetupShowing;

    void ToggleQuickMenu()
    {
        if (_quick.Visible) { _quick.Close(); _audio.Back(); }
        else OpenQuickMenu();
    }

    void OpenQuickMenu(string? on = null)
    {
        if (!CanOpenQuick) return;
        _quick.ReduceMotion = _ui.ReduceMotion;
        _profileMenu?.Close();
        _quick.Open(on ?? _nav.Current?.Name ?? "Home", _inGame);
        _audio.Move();
    }

    /// <summary>Opens a section where the player last was in it (its first page the first time).</summary>
    void OpenSection(Section section)
    {
        if (_nav.Entry(section) is { } tab) OpenTab(tab);
    }

    /// <summary>Opens a header tab: its page, at its view when it names one.</summary>
    void OpenTab(SectionTab tab)
    {
        if (tab.Quit) { OpenQuitPrompt(); return; }
        int index = Array.IndexOf(Pages, tab.Page);
        if (index < 0) return;
        // The view first, so the page comes up already on it.
        if (tab.View >= 0 && _pages[index] is ISectionViews views && views.SectionView != tab.View)
        {
            views.ShowSectionView(tab.View);
            if (index == _page) _audio.Move();
        }
        GoTo(index);
        _nav.Select(_page, (_pages[_page] as ISectionViews)?.SectionView ?? -1);
    }

    /// <summary>LB / RB (Q / E): the next tab of the header.</summary>
    void StepHeader(int dir)
    {
        if (_nav.StepTab(dir) is not { } tab) return;
        OpenTab(tab);
        if (PadInput.Device != InputDevice.Mouse && !tab.Quit) Callable.From(() => _pad.FocusDefault()).CallDeferred();
    }

    /// <summary>Tab opens and closes the quick menu from anywhere but a text box.</summary>
    sealed partial class QuickKeys(LauncherRoot root) : Node
    {
        public QuickKeys() : this(null!) { }

        public override void _Input(InputEvent e)
        {
            if (e is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Tab, CtrlPressed: false, AltPressed: false }) return;
            if (root._quick.Visible) return; // the menu closes itself
            if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit || !root.CanOpenQuick) return;
            root.OpenQuickMenu();
            GetViewport().SetInputAsHandled();
        }
    }
}
