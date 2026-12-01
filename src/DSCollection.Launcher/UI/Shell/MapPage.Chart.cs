using DSCollection.Core.Difficulty;
using DSCollection.Core.Maps;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Map;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

public partial class MapPage
{
    /// <summary>
    /// The Routes view: one world as a road chart (<see cref="RouteChart"/>). The starting area on the left, each area one
    /// column to the right of the area it is reached from, every branch on its own rows, so no road crosses another. An
    /// area is a diamond in its tier colour (hollow until reached, framed in gold when nothing is left there) with its
    /// name beside it; the counts, bonfires and lords are in the side panel. Mouse, keys and pad pick areas.
    /// </summary>
    sealed partial class MapCanvas : Control
    {
        const float PadX = 30, PadTop = 60, PadBottom = 22, Mark = 6.5f, NameGap = 12, InsetW = 204, MinGap = 18, MaxGap = 76, MaxRow = 46, StackStep = 44;
        static readonly Color Ember = new("ffad55");
        static readonly Color Road = new("4a4132"), RoadWalked = new("b3935a");

        sealed record Placed(MapNode Node, ChartStop Stop, Vector2 At, string[] Lines, float NameWidth, Rect2 Hit)
        {
            /// <summary>Where this area's road onwards starts: just past its name.</summary>
            public float NameEnd => At.X + Mark + NameGap + NameWidth;
        }

        readonly MapPage _page;
        string? _hover;
        float _time;
        // The layout, made again when the world, the save's view or the size changes.
        WorldMapView? _laidView;
        Vector2 _laidSize;
        bool _laidPicture;
        RouteChart? _chart;
        Dictionary<string, Placed> _placed = new();
        int _fontSize = 17;
        Rect2 _inset;
        (string Over, string Under)? _stacked;
        readonly AreaPicture _picture;

        public MapCanvas(MapPage page)
        {
            _page = page;
            FocusMode = FocusModeEnum.All;
            MouseFilter = MouseFilterEnum.Stop;
            ClipContents = true;
            _picture = new AreaPicture(page) { Visible = false };
            AddChild(_picture);
        }

        public override void _Process(double delta)
        {
            if (!IsVisibleInTree()) return;
            EnsureLayout();
            _picture.Place(_inset);
            if (_page.ReduceMotion && _page.BuildProgress == null) return;
            _time += (float)delta;
            QueueRedraw();
        }

        /// <summary>A name wider than <paramref name="wrapAt"/> on two lines, split at the space nearest its middle.</summary>
        static string[] Wrap(string name, Font font, int size, float wrapAt)
        {
            if (font.GetStringSize(name, fontSize: size).X <= wrapAt) return [name];
            int best = -1;
            for (int i = name.IndexOf(' '); i > 0; i = name.IndexOf(' ', i + 1))
                if (best < 0 || Math.Abs(i - name.Length / 2f) < Math.Abs(best - name.Length / 2f)) best = i;
            return best < 0 ? [name] : [name[..best], name[(best + 1)..]];
        }

        void EnsureLayout()
        {
            var view = _page.View;
            bool picture = _page._atlasView != null; // room is kept for the selected area's real drawing
            if (view == _laidView && Size == _laidSize && picture == _laidPicture) return;
            _laidView = view;
            _laidSize = Size;
            _laidPicture = picture;
            _placed = new();
            _chart = null;
            _inset = default;
            _stacked = null;
            if (view == null || view.Nodes.Count == 0 || Size.X < 50) return;
            var chart = _chart = RouteChart.Layout(view.Nodes.Select(n => n.Area).ToList(), view.Routes);
            var font = LauncherTheme.Serif;
            float availW = Size.X - PadX * 2, availH = Size.Y - PadTop - PadBottom;
            float rowH = Mathf.Min(MaxRow, availH / Math.Max(1, chart.Rows));
            float top = PadTop + (availH - rowH * chart.Rows) / 2;
            float RowY(ChartStop s) => top + (s.Row + 0.5f) * rowH;

            // A start with one road out (Things Betwixt to Majula) stands over the area it leads to instead of beside it:
            // one column saved, where the worlds are longest. Only where there is room above.
            var starts = chart.Stops.Where(s => s.Parent == null).ToList();
            ChartStop? over = null, under = null;
            if (starts.Count == 1 && chart.ChildrenOf(starts[0].Area).ToList() is { Count: 1 } only && RowY(only[0]) - StackStep > PadTop + 12)
                (over, under) = (starts[0], only[0]);

            // Each area starts just past the name of the area it is reached from (the areas one road leads to line up),
            // so a row is only as long as its own names. Tried from the best look down: the largest type, then the widest
            // gaps. Names stay on one line until the chart is too wide; then the widest name on the longest row that has
            // room for a second line is split, again and again, until the chart fits.
            // Where the real map is drawn, the start's column is kept wide enough for the area's drawing; a world too
            // long for that gives the column back (the drawing then takes a free corner).
            var tries = from keep in picture && over != null ? new[] { true, false } : new[] { false } from size in new[] { 17, 16, 15, 14, 13 }
                        from gap in new[] { MaxGap, 60f, 48f, 38f, 30f, 24f, MinGap } select (keep, size, gap);
            bool kept = false;
            foreach (var (keep, size, gap) in tries)
            {
                kept = keep;
                _fontSize = size;
                float lineH = size + 1;
                var lines = chart.Stops.ToDictionary(s => s.Area, s => new[] { s.Area });
                var fixedLines = new HashSet<string>(); // names that cannot be split (no space, no room, no gain)
                bool fits = false;
                while (true)
                {
                    var nameW = lines.ToDictionary(l => l.Key, l => l.Value.Max(t => font.GetStringSize(t, fontSize: size).X));
                    var left = new Dictionary<string, float>();
                    foreach (var s in chart.Stops.OrderBy(s => s.Column))
                    {
                        if (s.Parent == null || s == under) { left[s.Area] = 0; continue; }
                        // Past the name it follows; under a stacked start, past the wider of the two names and the
                        // real drawing that sits above or below them.
                        float name = s.Parent != under?.Area ? nameW[s.Parent]
                            : Mathf.Max(Mathf.Max(nameW[under!.Area], nameW[over!.Area]), keep ? InsetW - Mark * 2 - NameGap : 0);
                        left[s.Area] = left[s.Parent] + Mark * 2 + NameGap + name + gap;
                    }
                    float total = chart.Stops.Max(s => left[s.Area] + Mark * 2 + NameGap + nameW[s.Area]);
                    float x0 = PadX + Mathf.Max(0, (availW - total) / 2);
                    _placed = new();
                    foreach (var s in chart.Stops)
                    {
                        var at = new Vector2(x0 + left[s.Area] + Mark, s == over ? RowY(under!) - StackStep : RowY(s));
                        float h = Mathf.Max(lines[s.Area].Length * lineH, Mark * 2) + 8;
                        _placed[s.Area] = new Placed(view.Node(s.Area)!, s, at, lines[s.Area], nameW[s.Area],
                            new Rect2(at.X - Mark - 8, at.Y - h / 2, Mark * 2 + 8 + NameGap + nameW[s.Area] + 8, h));
                    }
                    if (total <= availW) { fits = true; break; }

                    // Too wide: split the widest name on the row that sticks out furthest, if a second line has room.
                    var path = new List<Placed>();
                    for (var at = _placed.Values.MaxBy(n => n.NameEnd); at != null; at = at.Stop.Parent is { } p ? _placed[p] : null) path.Add(at);
                    Placed? pick = null;
                    string[]? split = null;
                    foreach (var n in path.Where(n => n.Lines.Length == 1 && !fixedLines.Contains(n.Node.Area)).OrderByDescending(n => n.NameWidth))
                    {
                        var two = Wrap(n.Node.Area, font, size, 0);
                        var tall = new Rect2(n.Hit.Position.X, n.At.Y - lineH - 2, n.Hit.Size.X, lineH * 2 + 4);
                        if (two.Length == 1 || two.Max(t => font.GetStringSize(t, fontSize: size).X) > n.NameWidth - 12
                            || _placed.Values.Any(o => o != n && o.Hit.Grow(-3).Intersects(tall))) { fixedLines.Add(n.Node.Area); continue; }
                        (pick, split) = (n, two);
                        break;
                    }
                    if (pick == null) break;
                    lines[pick.Node.Area] = split!;
                }
                var boxes = _placed.Values.Select(n => n.Hit.Grow(-4)).ToList();
                if (fits && !boxes.Where((a, i) => boxes.Skip(i + 1).Any(b => a.Intersects(b))).Any()) break;
            }
            if (over != null) _stacked = (over.Area, under!.Area);

            // The selected area's real drawing: over or under a stacked start (its column was made wide enough), whichever
            // has more room; without one, in the chart's largest empty corner.
            if (!picture) return;
            if (_stacked != null && kept)
            {
                Placed a = _placed[over!.Area], b = _placed[under!.Area];
                float above = a.Hit.Position.Y - 12 - (PadTop - 4), below = Size.Y - PadBottom - (b.Hit.End.Y + 12);
                float h = Mathf.Min(250, Mathf.Max(above, below));
                if (h >= 120)
                {
                    _inset = new Rect2(a.Hit.Position.X, above >= below ? a.Hit.Position.Y - 12 - h : b.Hit.End.Y + 12, InsetW, h);
                    return;
                }
            }
            var taken = _placed.Values.Select(n => n.Hit).ToList();
            foreach (var parent in _placed.Values)
            {
                var kids = _placed.Values.Where(k => k.Stop.Parent == parent.Node.Area).ToList();
                if (kids.Count == 0) continue;
                float y0 = Mathf.Min(parent.At.Y, kids.Min(k => k.At.Y)), y1 = Mathf.Max(parent.At.Y, kids.Max(k => k.At.Y));
                float xa = Mathf.Min(parent.At.X, kids.Min(k => k.At.X)), xb = kids.Max(k => k.At.X);
                taken.Add(new Rect2(xa, y0, xb - xa, y1 - y0));
            }
            var frame = new Rect2(PadX - 10, PadTop - 6, Size.X - PadX * 2 + 20, Size.Y - PadTop - PadBottom + 12);
            var full = new Vector2(310, 250);
            float bestScale = 0;
            // Bottom corners first (the views and tools run along the top), left before right.
            foreach (var (rightSide, bottom) in new[] { (false, true), (true, true), (false, false), (true, false) })
            {
                float lo = 0, hi = 1;
                for (int i = 0; i < 12; i++)
                {
                    float mid = (lo + hi) / 2;
                    if (taken.Any(t => t.Intersects(Corner(mid).Grow(12)))) hi = mid; else lo = mid;
                }
                if (lo > bestScale + 0.04f) { bestScale = lo; _inset = Corner(lo); }
                Rect2 Corner(float scale)
                {
                    var size = full * scale;
                    return new Rect2(rightSide ? frame.End.X - size.X : frame.Position.X, bottom ? frame.End.Y - size.Y : frame.Position.Y, size.X, size.Y);
                }
            }
            if (_inset.Size.X < 165 || _inset.Size.Y < 130) _inset = default;
        }

        Placed? NodeAt(Vector2 p)
        {
            EnsureLayout();
            return _placed.Values.FirstOrDefault(n => n.Hit.HasPoint(p));
        }

        public override void _GuiInput(InputEvent e)
        {
            if (e is InputEventMouseMotion m)
            {
                var hover = NodeAt(m.Position)?.Node.Area;
                if (hover != _hover) { _hover = hover; QueueRedraw(); }
                MouseDefaultCursorShape = hover != null ? CursorShape.PointingHand : CursorShape.Arrow;
            }
            else if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } b && NodeAt(b.Position) is { } hit)
            {
                GrabFocus();
                // A second click on the chosen area opens its real drawing (Travel is the panel's button).
                if (b.DoubleClick && hit.Node.Area == _page.SelectedArea) _page.OpenAreaOnMap();
                else _page.Select(hit.Node.Area);
                AcceptEvent();
            }
            else if (e.IsActionPressed("ui_accept") && _page.SelectedArea != null) { _page.Travel(); AcceptEvent(); }
            else if (Step(e) is Vector2 dir) { MoveSelection(dir); AcceptEvent(); }
        }

        static Vector2? Step(InputEvent e) =>
            e.IsActionPressed("ui_left") ? Vector2.Left : e.IsActionPressed("ui_right") ? Vector2.Right
            : e.IsActionPressed("ui_up") ? Vector2.Up : e.IsActionPressed("ui_down") ? Vector2.Down : null;

        /// <summary>
        /// Left and right walk the road (back to where the area is reached from, on to the nearest area beyond it); up and
        /// down go to the nearest area above or below, keeping to the column where they can.
        /// </summary>
        void MoveSelection(Vector2 dir)
        {
            EnsureLayout();
            if (_chart == null || !_placed.TryGetValue(_page.SelectedArea ?? "", out var from)) return;
            Placed? next;
            if (dir == Vector2.Left) next = from.Stop.Parent is { } p ? _placed.GetValueOrDefault(p) : null;
            else if (dir == Vector2.Right)
                next = _placed.Values.Where(n => n.Stop.Parent == from.Node.Area).MinBy(n => Mathf.Abs(n.At.Y - from.At.Y));
            else
                next = _placed.Values.Where(n => (n.At.Y - from.At.Y) * dir.Y > 2)
                    .MinBy(n => Mathf.Abs(n.At.Y - from.At.Y) + 2.5f * Mathf.Abs(n.At.X - from.At.X));
            if (next != null) _page.Select(next.Node.Area);
        }

        public override void _Draw()
        {
            EnsureLayout();
            var view = _page.View;
            DrawRect(new Rect2(Vector2.Zero, Size), new Color(LauncherTheme.Background, 0.45f));
            DrawRect(new Rect2(Vector2.Zero, Size), LauncherTheme.Border, filled: false, width: 1);
            if (view == null || _chart == null) return;

            // The few second ways into an area, faint and dotted behind everything.
            foreach (var l in _chart.Links)
                if (_placed.TryGetValue(l.From, out var a) && _placed.TryGetValue(l.To, out var b))
                    DrawLink(a, b, new[] { _page.SelectedArea, _hover }.Any(x => x != null && (x == l.From || x == l.To)));

            // Roads: every one first, then the walked ones over them, so a walked road is never cut by an unwalked branch.
            foreach (bool walked in new[] { false, true })
                foreach (var parent in _placed.Values)
                {
                    var kids = _placed.Values.Where(k => k.Stop.Parent == parent.Node.Area).ToList();
                    if (kids.Count == 0) continue;
                    if (_stacked?.Over == parent.Node.Area)
                    {
                        if ((parent.Node.Reached && kids[0].Node.Reached) == walked)
                            DrawLine(parent.At + new Vector2(0, Mark + 6), kids[0].At - new Vector2(0, Mark + 6), walked ? RoadWalked : Road, walked ? 2f : 1.5f, true);
                        continue;
                    }
                    float xj = kids[0].At.X - Mark - 15;
                    // Under a stacked start the road leaves past the wider of the two names.
                    float nameEnd = _stacked?.Under == parent.Node.Area ? Mathf.Max(parent.NameEnd, _placed[_stacked.Value.Over].NameEnd) : parent.NameEnd;
                    float x0 = Mathf.Min(nameEnd + 9, xj);
                    var mine = kids.Where(k => (parent.Node.Reached && k.Node.Reached) == walked).ToList();
                    if (mine.Count == 0) continue;
                    var colour = walked ? RoadWalked : Road;
                    float width = walked ? 2f : 1.5f;
                    if (x0 < xj) DrawLine(new Vector2(x0, parent.At.Y), new Vector2(xj, parent.At.Y), colour, width, true);
                    foreach (var k in mine) DrawPolyline(Branch(new Vector2(xj, parent.At.Y), k.At.Y, k.At.X - Mark - 5), colour, width, true);
                }

            var font = LauncherTheme.Serif;
            float lineH = _fontSize + 1;
            int? here = _page._roster?.Of(_page.World)?.Character.LastBonfire;
            foreach (var n in _placed.Values)
            {
                var node = n.Node;
                var p = n.At;
                var colour = new Color(TierStyle.Colour(node.EffectiveTier));
                bool selected = node.Area == _page.SelectedArea, hovered = node.Area == _hover;
                if (selected)
                {
                    // The games' menu cursor: a warm bar that fades out to the right.
                    var bar = new Rect2(n.Hit.Position.X - 6, n.Hit.Position.Y, n.Hit.Size.X + 34, n.Hit.Size.Y);
                    Color warm = new(LauncherTheme.Accent, 0.26f), none = new(LauncherTheme.Accent, 0f);
                    DrawPolygon([bar.Position, new Vector2(bar.End.X, bar.Position.Y), bar.End, new Vector2(bar.Position.X, bar.End.Y)], [warm, none, none, warm]);
                    DrawLine(bar.Position, new Vector2(bar.Position.X, bar.End.Y), LauncherTheme.Accent, 2);
                    float pulse = _page.ReduceMotion ? 0.5f : 0.5f + 0.5f * Mathf.Sin(_time * 2.4f);
                    DrawCircle(p, Mark + 8 + 2 * pulse, new Color(colour, 0.10f + 0.08f * pulse));
                }

                bool rested = here is int id && node.Bonfires.Any(b => b.Bonfire.Id == id);
                if (node.Done) DiamondOutline(p, Mark + 4.5f, LauncherTheme.Accent, 1.3f);
                if (node.Reached) Diamond(p, Mark, colour);
                else
                {
                    Diamond(p, Mark, new Color(LauncherTheme.Background, 0.95f));
                    DiamondOutline(p, Mark, new Color(colour, 0.8f), 1.4f);
                }
                // Where the character last rested: an ember ring round the area.
                if (rested)
                {
                    float flick = _page.ReduceMotion ? 0.5f : 0.5f + 0.5f * Mathf.Sin(_time * 4f);
                    DrawCircle(p, Mark + 7.5f, new Color(Ember, 0.10f + 0.06f * flick));
                    DrawArc(p, Mark + 7.5f, 0, Mathf.Tau, 40, new Color(Ember, 0.75f + 0.25f * flick), 1.4f, true);
                }
                _page.DrawAreaPins(this, node, p, Mark);

                var nameColour = selected || hovered ? LauncherTheme.Bone : node.Reached ? LauncherTheme.Text : new Color(LauncherTheme.TextDim, 0.95f);
                float baseline = p.Y - (n.Lines.Length - 1) * lineH / 2 + _fontSize * 0.31f;
                for (int i = 0; i < n.Lines.Length; i++)
                    DrawString(font, new Vector2(p.X + Mark + NameGap, baseline + i * lineH), n.Lines[i], fontSize: _fontSize, modulate: nameColour);
            }

            // While the real map is being drawn: a thin line along the bottom that fills as the map files are read.
            if (_page.BuildProgress is float done)
            {
                DrawRect(new Rect2(0, Size.Y - 3, Size.X, 3), new Color(LauncherTheme.AccentDim, 0.35f));
                DrawRect(new Rect2(0, Size.Y - 3, Size.X * Mathf.Clamp(done, 0.02f, 1), 3), new Color(LauncherTheme.Accent, 0.75f + 0.2f * Mathf.Sin(_time * 3f)));
            }
        }

        /// <summary>From the fork at <paramref name="from"/> up or down to the row <paramref name="y"/>, round the corner, then along to <paramref name="toX"/>.</summary>
        static Vector2[] Branch(Vector2 from, float y, float toX)
        {
            if (Mathf.Abs(y - from.Y) < 0.5f) return [from, new Vector2(toX, y)];
            float r = Mathf.Min(9, Mathf.Abs(y - from.Y)), sign = Mathf.Sign(y - from.Y);
            var pts = new List<Vector2> { from };
            var centre = new Vector2(from.X + r, y - sign * r);
            for (int i = 0; i <= 6; i++)
            {
                float a = Mathf.Pi / 2 * i / 6;
                pts.Add(centre + new Vector2(-Mathf.Cos(a) * r, sign * Mathf.Sin(a) * r));
            }
            pts.Add(new Vector2(toX, y));
            return pts.ToArray();
        }

        /// <summary>A second way between two areas: a dotted bow from one mark to the other.</summary>
        void DrawLink(Placed a, Placed b, bool lit)
        {
            Vector2 from = a.At, to = b.At, mid = (from + to) / 2;
            var along = (to - from).Normalized();
            // Bowed to the left of the marks (their names are on the right).
            var normal = new Vector2(-along.Y, along.X);
            if (normal.X > 0) normal = -normal;
            var control = mid + normal * Mathf.Clamp(from.DistanceTo(to) * 0.35f, 18, 46);
            var colour = lit ? new Color(LauncherTheme.Bone, 0.8f) : new Color(LauncherTheme.TextDim, 0.3f);
            const int steps = 40;
            for (int i = 2; i < steps - 2; i += 2)
            {
                float t0 = i / (float)steps, t1 = (i + 1) / (float)steps;
                DrawLine(Bezier(from, control, to, t0), Bezier(from, control, to, t1), colour, 1.3f, true);
            }
        }

        static Vector2 Bezier(Vector2 a, Vector2 c, Vector2 b, float t) => a.Lerp(c, t).Lerp(c.Lerp(b, t), t);

        void Diamond(Vector2 c, float r, Color colour) =>
            DrawColoredPolygon([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0)], colour);

        void DiamondOutline(Vector2 c, float r, Color colour, float width = 1) =>
            DrawPolyline([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0), c + new Vector2(0, -r)], colour, width, true);
    }

    /// <summary>
    /// The selected area's real drawing, set in the road chart's empty corner: the picture the launcher drew from the
    /// game's level files (the same files the in-game minimap reads), fitted to the frame, with the area's bonfires. A
    /// click opens the real map there. Bonfires only, like every map here: no items, enemies or secrets.
    /// </summary>
    sealed partial class AreaPicture : Control
    {
        static readonly Color Ember = new("ffad55");
        static readonly Dictionary<string, (ImageTexture Texture, Rect2I Used)?> Cache = new();
        readonly MapPage _page;
        bool _hover;
        string? _shown;

        public AreaPicture(MapPage page)
        {
            _page = page;
            MouseDefaultCursorShape = CursorShape.PointingHand;
            ClipContents = true;
        }

        /// <summary>The selected area's map file in the atlas, when the world's real map is drawn.</summary>
        (MapAtlas Atlas, AtlasMap Map, MapNode Node)? Current =>
            _page._atlasView?.Atlas is { } atlas && _page.SelectedArea is { } area && _page.View?.Node(area) is { } node
            && atlas.Maps.FirstOrDefault(m => m.Areas.Contains(area)) is { } map ? (atlas, map, node) : null;

        /// <summary>Called every frame by the chart: the corner to sit in (none: hidden), following the selection.</summary>
        public void Place(Rect2 corner)
        {
            var now = Current;
            bool show = now != null && corner.Size.X > 0;
            if (Visible != show) Visible = show;
            if (!show) return;
            if (Position != corner.Position) Position = corner.Position;
            if (Size != corner.Size) Size = corner.Size;
            string key = Key(now!.Value.Map) + "|" + now.Value.Node.Area;
            if (key != _shown)
            {
                _shown = key;
                TooltipText = $"Open {now.Value.Map.Name} on the map";
                Load(Key(now.Value.Map), Path.Combine(AtlasDir(now.Value.Node.Game), now.Value.Map.Image));
                QueueRedraw();
            }
        }

        /// <summary>One entry per picture of one loaded atlas (a redrawn map is a new atlas view, so its pictures are read again).</summary>
        string Key(AtlasMap map) => Path.Combine(AtlasDir(_page.World), map.Image) + "|" + _page._atlasView?.GetInstanceId();

        /// <summary>Read and decoded off the main thread: the largest drawings are a few megapixels.</summary>
        void Load(string key, string path)
        {
            if (Cache.ContainsKey(key)) return;
            Task.Run(() =>
            {
                var img = new Image();
                bool ok = File.Exists(path) && img.Load(path) == Error.Ok;
                Callable.From(() =>
                {
                    if (ok) { img.GenerateMipmaps(); Cache[key] = (ImageTexture.CreateFromImage(img), img.GetUsedRect()); }
                    else Cache[key] = null;
                    if (IsInstanceValid(this)) QueueRedraw();
                }).CallDeferred();
            });
        }

        public override void _Notification(int what)
        {
            if (what == NotificationMouseEnter) { _hover = true; QueueRedraw(); }
            else if (what == NotificationMouseExit) { _hover = false; QueueRedraw(); }
        }

        public override void _GuiInput(InputEvent e)
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) { _page.OpenAreaOnMap(); AcceptEvent(); }
        }

        public override void _Draw()
        {
            if (Current is not var (atlas, map, node)) return;
            if (_hover) DrawRect(new Rect2(Vector2.Zero, Size), new Color(LauncherTheme.Background, 0.5f));
            var italic = LauncherTheme.SerifItalic;
            // Whose drawing this is: a map file often holds several areas ("The Lost Bastille" has both belfry and rise).
            // A title too long for the frame breaks at its "&" ("Firelink Shrine & / Cemetery of Ash").
            string[] title = [map.Name];
            if (italic.GetStringSize(map.Name, fontSize: 15).X > Size.X - 20 && map.Name.IndexOf(" & ", StringComparison.Ordinal) is int amp and > 0)
                title = [map.Name[..(amp + 2)], map.Name[(amp + 3)..]];
            for (int i = 0; i < title.Length; i++)
                DrawString(italic, new Vector2(10, 18 + i * 17), title[i], HorizontalAlignment.Left, Size.X - 20, 15, new Color(LauncherTheme.Text, 0.9f));
            float head = 7 + title.Length * 17;
            const float foot = 24;
            if (Cache.TryGetValue(Key(map), out var entry) && entry is { } e && e.Used.Size.X > 0 && e.Used.Size.Y > 0)
            {
                var room = new Rect2(10, head + 4, Size.X - 20, Size.Y - head - foot - 8);
                float scale = Mathf.Min(room.Size.X / e.Used.Size.X, room.Size.Y / e.Used.Size.Y);
                var size = new Vector2(e.Used.Size.X, e.Used.Size.Y) * scale;
                var at = room.Position + (room.Size - size) / 2;
                DrawTextureRectRegion(e.Texture, new Rect2(at, size), new Rect2(e.Used.Position, e.Used.Size), new Color(1, 1, 1, _hover ? 1f : 0.92f));
                // This area's bonfires in full; the drawing's other bonfires (another area's) faint.
                var mine = node.Bonfires.Select(b => b.Bonfire.Id).ToHashSet();
                var fires = atlas.Bonfires.Where(b => b.Map == map.Id).ToList();
                bool known = fires.Any(b => mine.Contains(b.Id));
                foreach (var b in fires)
                {
                    var px = new Vector2((b.X - map.MinX) / map.MetresPerPixel, (map.MaxZ - b.Z) / map.MetresPerPixel);
                    var p = at + (px - (Vector2)e.Used.Position) * scale;
                    if (!room.Grow(6).HasPoint(p)) continue;
                    float alpha = !known || mine.Contains(b.Id) ? 1f : 0.35f;
                    Diamond(p, 5, new Color(0, 0, 0, 0.6f * alpha));
                    if (_page.AtlasBonfireLit(b.Id) == false)
                    {
                        Diamond(p, 3.6f, new Color(0.08f, 0.07f, 0.06f, alpha));
                        DrawPolyline([p + new Vector2(0, -4), p + new Vector2(4, 0), p + new Vector2(0, 4), p + new Vector2(-4, 0), p + new Vector2(0, -4)], new Color(Ember, alpha), 1.2f, true);
                    }
                    else Diamond(p, 4, new Color(Ember, alpha));
                }
            }
            else if (!Cache.ContainsKey(Key(map)))
                DrawString(italic, new Vector2(10, Size.Y / 2), "Unrolling the map…", fontSize: 15, modulate: LauncherTheme.TextDim);
            const string open = "View on the map  ›";
            float w = LauncherTheme.Serif.GetStringSize(open, fontSize: 15).X;
            DrawString(LauncherTheme.Serif, new Vector2(Size.X - w - 10, Size.Y - 8), open, fontSize: 15, modulate: _hover ? LauncherTheme.Bone : new Color(LauncherTheme.TextDim, 0.95f));
            if (_hover) DrawRect(new Rect2(Vector2.Zero, Size), LauncherTheme.AccentDim, filled: false, width: 1);
        }

        void Diamond(Vector2 c, float r, Color colour) =>
            DrawColoredPolygon([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0)], colour);
    }
}
