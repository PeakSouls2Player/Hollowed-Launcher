using DSCollection.Core.Maps;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Explore: the toolbar's button opens the area in view as a level to fly through (<see cref="ExploreView"/>). The
/// level model is read from the player's install the first time (a few seconds) and kept beside the atlas after that.
/// Lordran only for now.
/// </summary>
public partial class MapPage
{
    Button _exploreButton = null!;
    ExploreView? _explore;
    bool _exploreLoading;

    static bool CanExplore(Game game) => game == Game.Dsr;

    void AddExploreToolbar(Container row)
    {
        _exploreButton = new Button { Text = "Explore", ThemeTypeVariation = "NavButton", ToggleMode = true, Visible = false, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Fly freely through this area" };
        _exploreButton.Toggled += on => { if (on) OpenExplore(); else CloseExplore(); };
        row.AddChild(_exploreButton);
    }

    /// <summary>The button shows while the real map has an area in view (or Explore is open); the map hides under Explore.</summary>
    void UpdateExploreButton()
    {
        if (_exploreButton == null) return;
        bool real = _atlasView != null && !_schematic;
        if (_explore != null && (!real || _atlasGame != _game)) _exploreButton.ButtonPressed = false; // the world or the view changed
        if (_explore != null && _atlasView != null) _atlasView.Visible = false;
        bool show = real && !_building && CanExplore(_game) && (_explore != null || _exploreLoading || _atlasView!.MapInView != null);
        if (_exploreButton.Visible != show) _exploreButton.Visible = show;
    }

    void OpenExplore()
    {
        if (_explore != null || _exploreLoading) return;
        if (_atlasView is not { } view || view.MapInView is not { } map || !CanExplore(_game))
        {
            _exploreButton.SetPressedNoSignal(false);
            return;
        }
        var game = _game;
        string cache = Path.Combine(AtlasDir(game), MapSolid.FileFor(map.Id));
        string? dataDir = System.Environment.GetEnvironmentVariable("DSC_MAP_DATA") is { Length: > 0 } hook ? hook : _settings.ResolveMapData(game);
        string? tsv = DataFiles.FindUp(Path.Combine("data", "map", $"{game.ToString().ToLowerInvariant()}-maps.tsv"));
        _exploreLoading = true;
        _atlasStatus.Text = $"Raising {map.Name}…";
        Task.Run(() =>
        {
            if (MapSolid.Load(cache) is { } kept) return kept;
            if (dataDir == null) throw new InvalidDataException("the game's map folder was not found; check the game folder in Settings");
            float? clip = tsv == null ? null : MapAtlas.Entries(tsv).FirstOrDefault(e => e.Id == map.Id)?.ClipMaxX;
            var solid = MapPieces.ReadDsrSolid(dataDir, map.Id, clip);
            if (solid.TriangleCount == 0) throw new InvalidDataException("no level model was found for this area");
            try { solid.Save(cache); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // read again next time
            return solid;
        }).ContinueWith(t => Callable.From(() =>
        {
            if (!IsInstanceValid(this)) return;
            _exploreLoading = false;
            if (!_exploreButton.ButtonPressed || _atlasView != view) return; // closed, or another world, while it was read
            if (t.IsFaulted)
            {
                _exploreButton.SetPressedNoSignal(false);
                _atlasStatus.Text = $"Could not open {map.Name}: {t.Exception?.GetBaseException().Message}";
                return;
            }
            var fires = view.Atlas.Bonfires.Where(b => b.Map == map.Id).Select(b => new System.Numerics.Vector3(b.X, b.Y, b.Z)).ToList();
            var start = view.Player is { } p && view.Atlas.MapAt(p.X, p.Y, p.Z)?.Id == map.Id ? p
                : fires.Count > 0 ? fires[0]
                : new System.Numerics.Vector3(map.MinX + map.Width * map.MetresPerPixel / 2, (map.MinY + map.MaxY) / 2, map.MaxZ - map.Height * map.MetresPerPixel / 2);
            _explore = new ExploreView(t.Result, map.MinY, map.MaxY, fires, start);
            _explore.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            _explore.CloseRequested += () => _exploreButton.ButtonPressed = false;
            _mapHost.AddChild(_explore);
            view.Visible = false;
            _explore.GrabFocus();
            _atlasStatus.Text = map.Name;
            // Screenshot hook: DSC_MAP_EXPLORE_CAM="x,y,z,yaw,pitch" (game position, degrees).
            if (System.Environment.GetEnvironmentVariable("DSC_MAP_EXPLORE_CAM")?.Split(',') is { Length: 5 } cam
                && cam.Select(c => float.TryParse(c, System.Globalization.CultureInfo.InvariantCulture, out float v) ? v : float.NaN).ToArray() is var f && f.All(float.IsFinite))
                _explore.SetCamera(new System.Numerics.Vector3(f[0], f[1], f[2]), f[3], f[4]);
        }).CallDeferred());
    }

    void CloseExplore()
    {
        if (_explore == null) return;
        _explore.QueueFree();
        _explore = null;
        ShowAtlas();
        _atlasView?.GrabFocus();
    }
}
