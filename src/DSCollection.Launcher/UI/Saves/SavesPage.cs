using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Saves;

/// <summary>
/// Restore points: the save backups the launcher makes before every Travel and game-to-game hand-off (every world's save
/// that changed, Cross Mode and Classic, <see cref="TravelBackupStep"/>), after every session (<see cref="AfterPlayBackupStep"/>)
/// and each time it writes the character into a game, kept as a rolling history (<see cref="BackupRetention"/>), newest
/// first, filtered by world. "Keep forever" pins one. The pad: d-pad walks the list (the detail follows), A goes to Restore,
/// X keeps forever, Y backs up now, LT/RT step the worlds (SavesPage.Pad.cs). "Back up now" makes one by hand. Choosing one shows what a restore would put back (<see cref="RestorePoints.Plan"/>);
/// Restore asks once more inline, then rewinds (<see cref="RestorePoints.Restore"/>). The state before it is kept as a new
/// restore point, so every restore can be undone from this same list.
/// </summary>
public partial class SavesPage : Control
{
    readonly RestorePoints _points;
    readonly Dictionary<string, RestorePointSummary> _summaries = new();
    // Plans read the backup, so they are made off the main thread and kept until the list is rebuilt.
    readonly Dictionary<string, RestorePlan?> _plans = new();
    readonly List<Button> _tabs = [];
    Game? _filter;
    RestorePoint? _selected;
    bool _confirming, _busy;

    Label _count = null!, _status = null!;
    VBoxContainer _list = null!, _detail = null!;
    Button? _backUpButton, _restoreButton, _pinButton;
    readonly Dictionary<string, Button> _rows = new();

    /// <summary>A restore changed saves or the character: the shell re-reads the characters.</summary>
    public event Action? Restored;

    /// <summary>Backs up every world's saves now (<see cref="TravelBackupStep.BackUp"/>); null hides the button.</summary>
    public Func<BackupRun>? BackUpNow { get; set; }

    public SavesPage(RestorePoints points) => _points = points;

    public SavesPage() : this(new RestorePoints()) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(18);
        var margin = Ui.Margin(col, 96, 36, 96, 28);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("RESTORE POINTS", "Caption"));
        _count = Ui.Label("", "TitleLabel");
        titles.AddChild(_count);
        var about = Ui.Label("Before every Travel and after every session the launcher backs up each world's save that changed, Classic saves included. The newest are kept, then one a day for two weeks and one a week for two months. Restoring one rewinds your character in every world to that moment, and what you have now is kept as a restore point of its own.", "ItalicLabel");
        about.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        about.CustomMinimumSize = new Vector2(760, 0);
        titles.AddChild(about);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        if (BackUpNow != null)
        {
            var now = new Button { Text = "Back up now", SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseDefaultCursorShape = CursorShape.PointingHand };
            now.Pressed += RunBackUpNow;
            head.AddChild(now);
            _backUpButton = now;
        }
        var folder = new Button { Text = "Open backups folder", SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseDefaultCursorShape = CursorShape.PointingHand };
        folder.Pressed += () =>
        {
            string dir = Path.Combine(_points.Store.Directory, "backups");
            Directory.CreateDirectory(dir);
            OS.ShellOpen(dir);
        };
        head.AddChild(folder);
        col.AddChild(head);

        var tabs = Ui.HBox(28);
        var group = new ButtonGroup();
        AddTab(tabs, group, null, "All worlds");
        foreach (var style in WorldStyle.All) AddTab(tabs, group, style.Game, style.Title);
        col.AddChild(tabs);
        col.AddChild(Ui.Rule(1400));

        var body = Ui.HBox(28);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.4f, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _list = Ui.VBox(10);
        _list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_list);
        body.AddChild(scroll);

        var side = new PanelContainer { ThemeTypeVariation = "Card", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkBegin };
        _detail = Ui.VBox(12);
        side.AddChild(_detail);
        body.AddChild(side);
        col.AddChild(body);

        _status = Ui.Label("", "DimLabel");
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(_status);

        VisibilityChanged += () => { if (IsVisibleInTree()) Rebuild(); };
        _tabs[0].SetPressedNoSignal(true);
        Rebuild();
    }

    void AddTab(HBoxContainer tabs, ButtonGroup group, Game? game, string title)
    {
        var b = new Button { Text = title, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand };
        b.Pressed += () => { _filter = game; Rebuild(); };
        _tabs.Add(b);
        tabs.AddChild(b);
    }

    void Rebuild()
    {
        if (_list == null) return;
        _list.QueueFreeChildren();
        _rows.Clear();
        _plans.Clear();
        var all = _points.List();
        var shown = _filter is Game g ? all.Where(p => p.Game == g).ToList() : all.ToList();
        _count.Text = all.Count == 0 ? "None yet" : all.Count == 1 ? "1 kept" : $"{all.Count} kept";
        int pinned = all.Count(p => p.Pinned);
        if (pinned > 0) _count.Text += $"  ·  {pinned} forever";
        Task.Run(_points.StorageBytes).ContinueWith(t => Callable.From(() =>
        {
            if (t.IsCompletedSuccessfully && t.Result > 0 && IsInstanceValid(_count) && !_count.Text.Contains(" MB") && !_count.Text.Contains(" GB"))
                _count.Text += $"  ·  {Size(t.Result)}";
        }).CallDeferred());
        if (_selected != null && !shown.Any(p => p.BackupPath == _selected.BackupPath)) _selected = null;
        _selected ??= shown.FirstOrDefault();
        _confirming = false;

        if (shown.Count == 0)
        {
            var none = Ui.Label(all.Count == 0
                ? "The first one is made the next time you travel to a world from the launcher."
                : "No restore points for this world yet.", "DimLabel");
            none.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _list.AddChild(none);
        }

        string? day = null;
        foreach (var p in shown)
        {
            var local = p.Utc.ToLocalTime();
            string d = DayName(local);
            if (d != day)
            {
                day = d;
                _list.AddChild(Ui.Margin(Ui.Label(d.ToUpperInvariant(), "Caption"), 0, _list.GetChildCount() == 0 ? 0 : 10, 0, 0));
            }
            _list.AddChild(Row(p));
        }
        ShowDetail();
        Ui.EnterPage(_list, reduceMotion: true);
    }

    static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, bytes >> 20)} MB";

    static string DayName(DateTime local)
    {
        var today = DateTime.Now.Date;
        if (local.Date == today) return "Today";
        if (local.Date == today.AddDays(-1)) return "Yesterday";
        return local.ToString(local.Year == today.Year ? "dddd, MMMM d" : "MMMM d, yyyy");
    }

    Control Row(RestorePoint p)
    {
        bool selected = _selected?.BackupPath == p.BackupPath;
        var card = new Button { ThemeTypeVariation = "SlotButton", ToggleMode = true, ButtonPressed = selected, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 76), MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All };
        card.Pressed += () =>
        {
            Select(p);
            // The pad's A (or a click) on the row already showing goes on to Restore.
            if (card.HasFocus() && Steering && _restoreButton is { } r && IsInstanceValid(r)) Callable.From(() => r.GrabFocus()).CallDeferred();
        };
        // The detail follows the pad as it walks the list.
        card.FocusEntered += () => { if (Steering && _selected?.BackupPath != p.BackupPath) Select(p); };
        _rows[p.BackupPath] = card;
        var row = Ui.HBox(18);
        row.MouseFilter = MouseFilterEnum.Ignore;
        var inner = Ui.Margin(row, 18, 10, 18, 10);
        inner.MouseFilter = MouseFilterEnum.Ignore;
        card.AddChild(inner);
        inner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var time = Ui.Label(p.Utc.ToLocalTime().ToString("HH:mm"), "HeaderMedium");
        time.CustomMinimumSize = new Vector2(70, 0);
        row.AddChild(time);

        var text = Ui.VBox(0);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.MouseFilter = MouseFilterEnum.Ignore;
        var realm = Ui.Label(WorldStyle.For(p.Game).Realm.ToUpperInvariant(), "Caption");
        realm.AddThemeFontSizeOverride("font_size", 10);
        text.AddChild(realm);
        text.AddChild(Ui.Label(Title(p), "BodyLabel"));
        var who = Ui.Label(SummaryLine(p), "DimLabel");
        who.ClipText = true;
        text.AddChild(who);
        row.AddChild(text);

        var badges = Ui.VBox(2);
        badges.MouseFilter = MouseFilterEnum.Ignore;
        var badge = Ui.Label(p.Classic ? "CLASSIC" : p.HasState ? "FULL" : "SAVE ONLY", "Caption", HorizontalAlignment.Right);
        if (!p.HasState) badge.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.7f));
        badges.AddChild(badge);
        if (p.Pinned)
        {
            var forever = Ui.Label("◆ KEPT FOREVER", "Caption", HorizontalAlignment.Right);
            forever.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            forever.AddThemeFontSizeOverride("font_size", 10);
            forever.MouseFilter = MouseFilterEnum.Ignore;
            badges.AddChild(forever);
        }
        badge.TooltipText = p.Classic ? "This world's Classic characters: only this save file is put back"
            : p.HasState ? "Rewinds your character in every world" : "From before restore points: only this save file is put back";
        badge.MouseFilter = MouseFilterEnum.Pass;
        row.AddChild(badges);
        foreach (var c in new Control[] { time, realm, who }) c.MouseFilter = MouseFilterEnum.Ignore;

        if (!_summaries.ContainsKey(p.BackupPath)) Summarize(p, who);
        return card;
    }

    void Select(RestorePoint p)
    {
        _selected = p;
        _confirming = false;
        foreach (var (path, row) in _rows) if (IsInstanceValid(row)) row.SetPressedNoSignal(path == p.BackupPath);
        ShowDetail();
    }

    static string Title(RestorePoint p) =>
        p.Classic ? $"{GameInfo.Of(p.Game).Name} Classic save" : p.Reason ?? $"{GameInfo.Of(p.Game).Name} save";

    string SummaryLine(RestorePoint p)
    {
        if (!_summaries.TryGetValue(p.BackupPath, out var s)) return "Reading…";
        if (s.Problem != null) return $"Cannot be read: {s.Problem}";
        var parts = new List<string> { s.Name ?? "?" };
        if (s.SoulLevel is int sl) parts.Add($"SL {sl}");
        if (s.Souls is long souls) parts.Add($"{souls:N0} souls");
        if (s.PlayTimeSeconds is int t) parts.Add($"{t / 3600} h {t / 60 % 60:00} m played");
        if (s.Deaths is int d) parts.Add($"{d:N0} deaths");
        return string.Join("  ·  ", parts);
    }

    void Summarize(RestorePoint p, Label into)
    {
        Task.Run(() => _points.Summarize(p)).ContinueWith(t =>
        {
            var s = t.IsCompletedSuccessfully ? t.Result : RestorePointSummary.Unreadable(t.Exception?.GetBaseException().Message ?? "failed");
            Callable.From(() =>
            {
                _summaries[p.BackupPath] = s;
                if (GodotObject.IsInstanceValid(into)) into.Text = SummaryLine(p);
                if (_selected?.BackupPath == p.BackupPath) ShowDetail();
            }).CallDeferred();
        });
    }

    void ShowDetail()
    {
        // A rebuild of the detail keeps the pad on the button it was on.
        bool restoreFocused = _restoreButton is { } rb && IsInstanceValid(rb) && rb.HasFocus();
        bool pinFocused = _pinButton is { } pb && IsInstanceValid(pb) && pb.HasFocus();
        _restoreButton = _pinButton = null;
        _detail.QueueFreeChildren();
        var p = _selected;
        if (p == null)
        {
            _detail.AddChild(Ui.Label("RESTORE", "Caption"));
            _detail.AddChild(Ui.Rule(200));
            _detail.AddChild(Ui.Label("Choose a restore point.", "DimLabel"));
            return;
        }
        var local = p.Utc.ToLocalTime();
        _detail.AddChild(Ui.Label("RESTORE TO", "Caption"));
        _detail.AddChild(Ui.Label(local.ToString("dddd, MMMM d  ·  HH:mm"), "HeaderMedium"));
        _detail.AddChild(Ui.Label(Title(p), "ItalicLabel"));
        // Keep forever works whatever the plan says (even a backup that cannot be restored here can be kept).
        var pin = new Button { Text = p.Pinned ? "◆ Kept forever" : "◇ Keep forever", ToggleMode = true, ButtonPressed = p.Pinned, Disabled = _busy,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin, MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = p.Pinned ? "Let the rolling history prune this one again" : "Never prune this restore point" };
        pin.Toggled += on => TogglePin(p, on);
        _pinButton = pin;
        _detail.AddChild(pin);
        if (pinFocused) Callable.From(() => { if (IsInstanceValid(pin)) pin.GrabFocus(); }).CallDeferred();
        _detail.AddChild(Ui.Rule(200));
        _detail.AddChild(Ui.Label(SummaryLine(p), "BodyLabel"));

        if (!_plans.TryGetValue(p.BackupPath, out var plan))
        {
            _plans[p.BackupPath] = null;
            Task.Run(() => _points.Plan(p)).ContinueWith(t => Callable.From(() =>
            {
                if (!_plans.ContainsKey(p.BackupPath)) return; // list rebuilt since
                _plans[p.BackupPath] = t.IsCompletedSuccessfully ? t.Result : null;
                if (_selected?.BackupPath == p.BackupPath) ShowDetail();
            }).CallDeferred());
        }
        if (plan == null)
        {
            _detail.AddChild(Ui.Label("Reading the backup…", "DimLabel"));
            return;
        }
        if (!plan.Ok)
        {
            foreach (var why in plan.Problems) Wrapped(_detail, why, "DimLabel", LauncherTheme.Danger);
            return;
        }
        _detail.AddChild(Ui.Margin(Ui.Label("WHAT IS PUT BACK", "Caption"), 0, 6, 0, 0));
        foreach (var s in plan.Saves)
            Wrapped(_detail, $"{WorldStyle.For(s.Game).Title}: {Path.GetFileName(s.SavePath)}{(s.Classic ? " (Classic)" : "")} as it was then", "BodyLabel");
        if (p.HasState)
            Wrapped(_detail, plan.RemovesCharacter
                ? "Your character: removed (this is from before the Collection character existed; the next launch imports one again)"
                : $"Your character: {plan.CharacterName ?? "the Collection character"} with the gear, stats and souls of that moment", "BodyLabel");
        foreach (var w in plan.Warnings) Wrapped(_detail, w, "DimLabel", LauncherTheme.Danger);
        Wrapped(_detail, "What you have now is backed up first and appears in this list, so you can undo this.", "DimLabel");

        var buttons = Ui.HBox(12);
        var restore = new Button { Text = _confirming ? "Yes, restore" : "Restore", ThemeTypeVariation = "PrimaryButton", Disabled = _busy, MouseDefaultCursorShape = CursorShape.PointingHand };
        restore.AddThemeFontSizeOverride("font_size", 15);
        restore.Pressed += () =>
        {
            if (!_confirming) { _confirming = true; ShowDetail(); return; }
            RunRestore(p);
        };
        buttons.AddChild(restore);
        _restoreButton = restore;
        restore.GuiInput += e => BackToList(e, restore);
        if (restoreFocused) Callable.From(() => { if (IsInstanceValid(restore)) restore.GrabFocus(); }).CallDeferred();
        if (_confirming)
        {
            var cancel = new Button { Text = "Cancel", MouseDefaultCursorShape = CursorShape.PointingHand };
            cancel.Pressed += () => { _confirming = false; ShowDetail(); };
            buttons.AddChild(cancel);
            buttons.AddChild(Ui.Label("Your saves will change.", "ItalicLabel"));
        }
        _detail.AddChild(Ui.Margin(buttons, 0, 8, 0, 0));
    }

    void TogglePin(RestorePoint p, bool on)
    {
        // The pad stays where it was: on the Keep forever button, or on the row (X from the list).
        bool fromButton = _pinButton is { } pb && IsInstanceValid(pb) && pb.HasFocus();
        try
        {
            var now = _points.SetPinned(p, on);
            _status.Text = on ? "Kept forever: the rolling history will never remove it." : "No longer kept forever.";
            _status.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            _selected = now;
            Rebuild();
            if (Steering) Callable.From(() => { if ((fromButton ? _pinButton : PadFocus) is { } b && IsInstanceValid(b)) b.GrabFocus(); }).CallDeferred();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = $"Could not change it: {ex.Message}";
            _status.AddThemeColorOverride("font_color", LauncherTheme.Danger);
        }
    }

    static void Wrapped(VBoxContainer box, string text, string variation, Color? color = null)
    {
        var l = Ui.Label(text, variation);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.CustomMinimumSize = new Vector2(280, 0);
        if (color is Color c) l.AddThemeColorOverride("font_color", c);
        box.AddChild(l);
    }

    void RunBackUpNow()
    {
        if (_busy || BackUpNow is not { } backUp) return;
        _busy = true;
        _status.Text = "Backing up…";
        _status.RemoveThemeColorOverride("font_color");
        Task.Run(backUp).ContinueWith(t => Callable.From(() =>
        {
            _busy = false;
            bool ok = t.IsCompletedSuccessfully && t.Result.Warnings.Count == 0;
            _status.Text = !t.IsCompletedSuccessfully ? $"Backup failed: {t.Exception?.GetBaseException().Message}"
                : t.Result.Created.Count == 0 && ok ? "Nothing changed since the last backups."
                : char.ToUpperInvariant(t.Result.Summary[0]) + t.Result.Summary[1..] + ".";
            _status.AddThemeColorOverride("font_color", ok ? LauncherTheme.Accent : LauncherTheme.Danger);
            _selected = null;
            Rebuild();
        }).CallDeferred());
    }

    void RunRestore(RestorePoint p)
    {
        _busy = true;
        _status.Text = "Restoring…";
        ShowDetail();
        Task.Run(() => _points.Restore(p)).ContinueWith(t =>
        {
            var r = t.IsCompletedSuccessfully ? t.Result : new RestoreResult { Message = $"restore failed: {t.Exception?.GetBaseException().Message}" };
            Callable.From(() =>
            {
                _busy = false;
                _status.Text = r.Ok
                    ? r.Message + (r.Warnings.Count > 0 ? "  " + string.Join("  ", r.Warnings) : "")
                    : char.ToUpperInvariant(r.Message[0]) + r.Message[1..];
                _status.AddThemeColorOverride("font_color", r.Ok ? LauncherTheme.Accent : LauncherTheme.Danger);
                _selected = null;
                Rebuild();
                if (r.Ok) Restored?.Invoke();
            }).CallDeferred();
        });
    }
}
