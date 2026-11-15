using DSCollection.Core.Model;
using DSCollection.Core.Photos;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Gallery;

/// <summary>
/// Journey > Gallery: the shots taken with photo mode in the games (F9 in the world, or Photo mode in the launcher over
/// the game; native/AutoBoot/src/photo.h), newest first, filtered by world. A tile opens the viewer: the photo large, with
/// the world, the time and the filter, Previous / Next, Show in folder and Delete (asked once more). Thumbnails are made
/// off the main thread and cached beside the photos (<see cref="PhotoGallery.ThumbnailPath"/>). The page reads the folder
/// again each time it comes into view, so a shot taken a moment ago is there when the player opens it.
/// Pad: the d-pad walks the tiles, A opens, LT/RT step the worlds; in the viewer LB/RB or the d-pad step, X deletes, B closes.
/// </summary>
public partial class GalleryPage : Control, IPadPage, IPadHints, IPadActions, IPadOwnTabs
{
    const int ThumbWidth = 384, ThumbHeight = 216, Columns = 4;

    readonly PhotoGallery _gallery;
    readonly List<Button> _tabs = [];
    readonly List<Button> _tiles = [];
    readonly Dictionary<string, Texture2D> _thumbs = new();
    // Tiles waiting for a thumbnail being made (a refresh while it loads makes new tiles: they wait too).
    readonly Dictionary<string, List<Action<Texture2D>>> _loading = new();
    IReadOnlyList<Photo> _shown = [];
    Game? _filter;
    int _selected = -1;

    Label _count = null!, _empty = null!;
    GridContainer _grid = null!;
    ScrollContainer _scroll = null!;

    // The viewer.
    Control _viewer = null!;
    TextureRect _big = null!;
    Label _bigTitle = null!, _bigInfo = null!;
    Button _prev = null!, _next = null!, _delete = null!, _close = null!;
    bool _confirmDelete;
    int _viewing = -1;
    ulong _bigToken;

    public GalleryPage(PhotoGallery gallery) => _gallery = gallery;

    public GalleryPage() : this(new PhotoGallery(PhotoGallery.DefaultRoot)) { }

    static bool Steering => PadInput.Device != InputDevice.Mouse;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(18);
        var margin = Ui.Margin(col, 96, 36, 96, 28);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("PHOTO GALLERY", "Caption"));
        _count = Ui.Label("", "TitleLabel");
        titles.AddChild(_count);
        var about = Ui.Label("Press F9 in any world for photo mode, or choose Photo mode in the launcher over the game. Pick a filter, hide the bar and take the shot: it lands here. The world keeps moving while you frame it, so choose a quiet moment.", "ItalicLabel");
        about.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        about.CustomMinimumSize = new Vector2(760, 0);
        titles.AddChild(about);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var folder = new Button { Text = "Open photos folder", SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseDefaultCursorShape = CursorShape.PointingHand };
        folder.Pressed += () =>
        {
            Directory.CreateDirectory(_gallery.Root);
            OS.ShellOpen(_gallery.Root);
        };
        head.AddChild(folder);
        col.AddChild(head);

        var tabs = Ui.HBox(28);
        var group = new ButtonGroup();
        AddTab(tabs, group, null, "All worlds");
        foreach (var style in WorldStyle.All) AddTab(tabs, group, style.Game, style.Title);
        col.AddChild(tabs);
        col.AddChild(Ui.Rule(1400));
        _tabs[0].SetPressedNoSignal(true);

        _scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var inner = Ui.VBox(12);
        inner.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _empty = Ui.Label("", "DimLabel");
        _empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        inner.AddChild(_empty);
        _grid = new GridContainer { Columns = Columns, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        _grid.AddThemeConstantOverride("h_separation", 18);
        _grid.AddThemeConstantOverride("v_separation", 18);
        inner.AddChild(_grid);
        _scroll.AddChild(inner);
        col.AddChild(_scroll);

        BuildViewer();
        VisibilityChanged += () => { if (IsVisibleInTree()) Refresh(); };
        Refresh();
    }

    void AddTab(HBoxContainer tabs, ButtonGroup group, Game? game, string title)
    {
        var b = new Button { Text = title, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand };
        b.Pressed += () => { _filter = game; _selected = -1; Refresh(); };
        _tabs.Add(b);
        tabs.AddChild(b);
    }

    /// <summary>Reads the folder again and rebuilds the tiles (kept thumbnails are reused).</summary>
    public void Refresh()
    {
        if (_grid == null) return;
        var all = _gallery.List();
        _shown = _filter is Game g ? all.Where(p => p.Game == g).ToList() : all;
        _count.Text = all.Count == 0 ? "No photos yet" : all.Count == 1 ? "1 photo" : $"{all.Count} photos";
        _grid.QueueFreeChildren();
        _tiles.Clear();
        // With no photos at all the heading and the lines under it already say so, and how to take one.
        _empty.Visible = _shown.Count == 0 && all.Count > 0;
        _empty.Text = all.Count == 0
            ? "No photos yet. In any world, press F9 (or open the launcher over the game and choose Photo mode), then Space or A to take one."
            : "No photos from this world yet.";
        for (int i = 0; i < _shown.Count; i++) _grid.AddChild(Tile(_shown[i], i));
        if (_selected >= _shown.Count) _selected = _shown.Count - 1;
        if (_viewing >= 0)
        {
            if (_shown.Count == 0) CloseViewer();
            else ShowPhoto(Math.Min(_viewing, _shown.Count - 1));
        }
        Ui.EnterPage(_grid, reduceMotion: true);
    }

    Button Tile(Photo photo, int index)
    {
        var tile = new Button { CustomMinimumSize = new Vector2(ThumbWidth + 12, ThumbHeight + 52), MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All };
        tile.AddThemeStyleboxOverride("normal", LauncherTheme.Box(LauncherTheme.Panel, LauncherTheme.Border, 1, 2, 6));
        tile.AddThemeStyleboxOverride("hover", LauncherTheme.Box(LauncherTheme.PanelRaised, LauncherTheme.Accent, 1, 2, 6));
        tile.AddThemeStyleboxOverride("focus", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.Accent, 2, 2, 6));
        tile.AddThemeStyleboxOverride("pressed", LauncherTheme.Box(LauncherTheme.PanelRaised, LauncherTheme.Accent, 2, 2, 6));
        var box = Ui.VBox(6);
        box.MouseFilter = MouseFilterEnum.Ignore;
        var pic = new TextureRect
        {
            CustomMinimumSize = new Vector2(ThumbWidth, ThumbHeight),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            MouseFilter = MouseFilterEnum.Ignore,
            ClipContents = true,
        };
        var placeholder = new ColorRect { Color = new Color(0, 0, 0, 0.35f), MouseFilter = MouseFilterEnum.Ignore };
        placeholder.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        pic.AddChild(placeholder);
        box.AddChild(pic);
        var caption = Ui.HBox(8);
        caption.MouseFilter = MouseFilterEnum.Ignore;
        var world = Ui.Label(WorldStyle.For(photo.Game).Title, "Caption");
        world.MouseFilter = MouseFilterEnum.Ignore;
        caption.AddChild(world);
        caption.AddChild(Ui.Spacer());
        var when = Ui.Label(When(photo.Taken), "DimLabel");
        when.MouseFilter = MouseFilterEnum.Ignore;
        caption.AddChild(when);
        box.AddChild(caption);
        var pad = Ui.Margin(box, 6, 6, 6, 6);
        pad.MouseFilter = MouseFilterEnum.Ignore;
        pad.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        tile.AddChild(pad);
        tile.Pressed += () => OpenViewer(index);
        tile.FocusEntered += () => _selected = index;
        _tiles.Add(tile);
        LoadThumb(photo, tex =>
        {
            if (!IsInstanceValid(pic)) return;
            pic.Texture = tex;
            if (IsInstanceValid(placeholder)) placeholder.QueueFree();
        });
        return tile;
    }

    static string When(DateTime t)
    {
        var today = DateTime.Now.Date;
        if (t.Date == today) return "Today " + t.ToString("HH:mm");
        if (t.Date == today.AddDays(-1)) return "Yesterday " + t.ToString("HH:mm");
        return t.ToString(t.Year == today.Year ? "d MMM, HH:mm" : "d MMM yyyy");
    }

    /// <summary>The thumbnail from the cache, else made from the photo off the main thread and cached for next time.</summary>
    void LoadThumb(Photo photo, Action<Texture2D> done)
    {
        if (_thumbs.TryGetValue(photo.Path, out var have))
        {
            done(have);
            return;
        }
        if (_loading.TryGetValue(photo.Path, out var waiting))
        {
            waiting.Add(done);
            return;
        }
        _loading[photo.Path] = [done];
        string thumbPath = _gallery.ThumbnailPath(photo);
        Task.Run(() =>
        {
            Image? image = null;
            try
            {
                if (File.Exists(thumbPath) && File.GetLastWriteTimeUtc(thumbPath) >= File.GetLastWriteTimeUtc(photo.Path))
                    image = Image.LoadFromFile(thumbPath);
                if (image == null || image.IsEmpty())
                {
                    image = Image.LoadFromFile(photo.Path);
                    if (image == null || image.IsEmpty()) return null;
                    int h = Math.Max(1, image.GetHeight() * ThumbWidth * 2 / Math.Max(1, image.GetWidth()));
                    image.Resize(ThumbWidth * 2, h, Image.Interpolation.Lanczos);
                    Directory.CreateDirectory(Path.GetDirectoryName(thumbPath)!);
                    image.SaveJpg(thumbPath, 0.88f);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return image;
        }).ContinueWith(t => Callable.From(() =>
        {
            if (!IsInstanceValid(this)) return;
            _loading.Remove(photo.Path, out var callbacks);
            if (!t.IsCompletedSuccessfully || t.Result is not { } img) return;
            var tex = ImageTexture.CreateFromImage(img);
            _thumbs[photo.Path] = tex;
            foreach (var callback in callbacks ?? []) callback(tex);
        }).CallDeferred());
    }

    // ---- The viewer -------------------------------------------------------------------------------------------------

    void BuildViewer()
    {
        _viewer = new Control { Visible = false, MouseFilter = MouseFilterEnum.Stop };
        _viewer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var shade = new ColorRect { Color = new Color(0.02f, 0.018f, 0.015f, 0.94f) };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _viewer.AddChild(shade);
        var col = Ui.VBox(14);
        var margin = Ui.Margin(col, 72, 28, 72, 24);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _viewer.AddChild(margin);

        var top = Ui.HBox(18);
        var titles = Ui.VBox(0);
        _bigTitle = Ui.Label("", "Caption");
        _bigInfo = Ui.Label("", "HeaderMedium");
        titles.AddChild(_bigTitle);
        titles.AddChild(_bigInfo);
        top.AddChild(titles);
        top.AddChild(Ui.Spacer());
        var show = new Button { Text = "Show in folder", SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseDefaultCursorShape = CursorShape.PointingHand };
        show.Pressed += ShowInFolder;
        top.AddChild(show);
        _delete = new Button { Text = "Delete", SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseDefaultCursorShape = CursorShape.PointingHand };
        _delete.Pressed += DeletePressed;
        _delete.FocusExited += () => { if (_confirmDelete) { _confirmDelete = false; _delete.Text = "Delete"; } };
        top.AddChild(_delete);
        _close = new Button { Text = "Close", SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseDefaultCursorShape = CursorShape.PointingHand };
        _close.Pressed += CloseViewer;
        top.AddChild(_close);
        col.AddChild(top);

        var mid = Ui.HBox(14);
        mid.SizeFlagsVertical = SizeFlags.ExpandFill;
        _prev = new Button { Text = "‹", CustomMinimumSize = new Vector2(56, 0), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Previous (Left, LB)" };
        _prev.AddThemeFontSizeOverride("font_size", 34);
        _prev.Pressed += () => Step(-1);
        mid.AddChild(_prev);
        _big = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        mid.AddChild(_big);
        _next = new Button { Text = "›", CustomMinimumSize = new Vector2(56, 0), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Next (Right, RB)" };
        _next.AddThemeFontSizeOverride("font_size", 34);
        _next.Pressed += () => Step(1);
        mid.AddChild(_next);
        col.AddChild(mid);

        _viewer.GuiInput += e =>
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }) { Step(1); _viewer.AcceptEvent(); }
            else if (e is InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }) { Step(-1); _viewer.AcceptEvent(); }
        };
        AddChild(_viewer);
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!_viewer.Visible || !IsVisibleInTree()) return;
        if (e.IsActionPressed("ui_cancel")) { CloseViewer(); AcceptEvent(); }
        else if (e is InputEventKey { Pressed: true, Keycode: Key.Left } || e.IsActionPressed("nav_prev")) { Step(-1); AcceptEvent(); }
        else if (e is InputEventKey { Pressed: true, Keycode: Key.Right } || e.IsActionPressed("nav_next")) { Step(1); AcceptEvent(); }
        else if (e is InputEventKey { Pressed: true, Keycode: Key.Delete }) { DeletePressed(); AcceptEvent(); }
    }

    void OpenViewer(int index)
    {
        if (index < 0 || index >= _shown.Count) return;
        _viewer.Visible = true;
        ShowPhoto(index);
        if (Steering) Callable.From(() => _close.GrabFocus()).CallDeferred();
    }

    void CloseViewer()
    {
        int back = _viewing;
        _viewing = -1;
        _viewer.Visible = false;
        _big.Texture = null;
        _confirmDelete = false;
        _delete.Text = "Delete";
        if (back >= 0 && back < _tiles.Count)
        {
            _selected = back;
            if (Steering) Callable.From(() => { if (IsInstanceValid(_tiles[back])) _tiles[back].GrabFocus(); }).CallDeferred();
            _scroll.EnsureControlVisible(_tiles[back]);
        }
    }

    void Step(int dir)
    {
        if (_viewing < 0 || _shown.Count == 0) return;
        ShowPhoto(((_viewing + dir) % _shown.Count + _shown.Count) % _shown.Count);
    }

    void ShowPhoto(int index)
    {
        _viewing = index;
        _confirmDelete = false;
        _delete.Text = "Delete";
        var photo = _shown[index];
        _bigTitle.Text = $"{WorldStyle.For(photo.Game).Title}  ·  {index + 1} OF {_shown.Count}";
        _bigInfo.Text = photo.Taken.ToString("dddd d MMMM yyyy, HH:mm") + (photo.Filter is "Natural" ? "" : $"  ·  {photo.Filter}");
        _prev.Disabled = _next.Disabled = _shown.Count < 2;
        // The thumbnail at once, the full picture when it is read.
        if (_thumbs.TryGetValue(photo.Path, out var thumb)) _big.Texture = thumb;
        ulong token = ++_bigToken;
        string path = photo.Path;
        Task.Run(() =>
        {
            try { return Image.LoadFromFile(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }).ContinueWith(t => Callable.From(() =>
        {
            if (!IsInstanceValid(this) || token != _bigToken || !t.IsCompletedSuccessfully || t.Result is not { } img || img.IsEmpty()) return;
            _big.Texture = ImageTexture.CreateFromImage(img);
        }).CallDeferred());
    }

    void ShowInFolder()
    {
        if (_viewing < 0) return;
        string path = _shown[_viewing].Path;
        if (OperatingSystem.IsWindows())
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
        else OS.ShellOpen(Path.GetDirectoryName(path)!);
    }

    void DeletePressed()
    {
        if (_viewing < 0) return;
        if (!_confirmDelete)
        {
            _confirmDelete = true;
            _delete.Text = "Yes, delete";
            return;
        }
        var photo = _shown[_viewing];
        _confirmDelete = false;
        _delete.Text = "Delete";
        if (!_gallery.Delete(photo)) return;
        _thumbs.Remove(photo.Path);
        Refresh();
    }

    // ---- Pad -------------------------------------------------------------------------------------------------------

    public Control? PadFocus =>
        _viewer.Visible ? _close
        : _selected >= 0 && _selected < _tiles.Count && IsInstanceValid(_tiles[_selected]) ? _tiles[_selected]
        : _tiles.FirstOrDefault(t => IsInstanceValid(t));

    public bool OwnsTabs => IsVisibleInTree() && !_viewer.Visible;

    public void StepTab(int dir)
    {
        if (_viewer.Visible) { Step(dir); return; }
        Game?[] order = [null, .. WorldStyle.All.Select(w => (Game?)w.Game)];
        int i = ((Array.IndexOf(order, _filter) + dir) % order.Length + order.Length) % order.Length;
        _filter = order[i];
        _tabs[i].SetPressedNoSignal(true);
        _selected = -1;
        Refresh();
        Callable.From(() => PadFocus?.GrabFocus()).CallDeferred();
    }

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (_viewer.Visible)
        {
            hints.Add(PadButton.LT, "Previous").Add(PadButton.RT, "Next").Add(PadButton.X, _confirmDelete ? "Yes, delete" : "Delete").Add(PadButton.B, "Close");
            return;
        }
        if (focus is Button b && _tiles.Contains(b)) hints.Add(PadButton.A, "View");
        hints.Add(PadButton.LT, "World").Add(PadButton.RT, "World");
    }

    public bool PadAction(PadButton button)
    {
        if (_viewer.Visible && button == PadButton.X)
        {
            DeletePressed();
            return true;
        }
        return false;
    }
}
