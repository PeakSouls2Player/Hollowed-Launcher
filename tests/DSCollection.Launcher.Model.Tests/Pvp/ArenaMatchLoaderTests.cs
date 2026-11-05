using DSCollection.Launcher.Model.Pvp;

namespace DSCollection.Launcher.Model.Tests.Pvp;

public sealed class ArenaMatchLoaderTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"dsc-arena-loader-{Guid.NewGuid():N}");
    readonly List<MatchLoadStep> _steps = [];
    readonly List<ArenaBootPlan> _started = [];

    public ArenaMatchLoaderTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "build", "ds3-high-wall"));
        Directory.CreateDirectory(Path.Combine(_dir, "saves"));
        File.WriteAllText(Path.Combine(_dir, "saves", "BonfireCollection.sl2"), "live");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    string LiveSave => Path.Combine(_dir, "saves", "BonfireCollection.sl2");
    string Placeholder => Path.Combine(_dir, "saves", ArenaBoot.Savefile);

    ArenaMatchLoader Loader(IEnumerable<IMatchCharacter>? characters = null, Func<MatchPlan, CancellationToken, Task>? join = null) =>
        new(new ArenaLoaderPaths([Path.Combine(_dir, "nowhere"), Path.Combine(_dir, "build")], Path.Combine(_dir, "matches"),
                LiveSave, Path.Combine(_dir, "saves"), Path.Combine(_dir, "trash")),
            characters ?? [], (boot, _) => { _started.Add(boot); return Task.CompletedTask; }, join);

    static MatchPlan Plan(bool host = true, Loadout? loadout = null, string arena = "ds3-high-wall", LobbySettings? rules = null) =>
        new("m1", new Arena(arena, "High Wall", "", "DS3", 'M', "", "m30_00_00_00", arena,
            [new ArenaSpawn(3001990, 29, -9.1f, 110, 0), new ArenaSpawn(3001991, 29, -11.8f, 87, -180)], null),
            new ArenaSpawn(3001990, 29, -9.1f, 110, 0), "host", host, 0, loadout ?? Loadout.Own, rules ?? new LobbySettings());

    Progress Steps => new(_steps);

    sealed class Progress(List<MatchLoadStep> steps) : IProgress<MatchLoadStep>
    {
        public void Report(MatchLoadStep value) => steps.Add(value);
    }

    [Fact]
    public async Task Host_with_own_character_boots_a_copy_and_reaches_the_arena()
    {
        var loader = Loader();
        await loader.RunAsync(Plan(), Steps, default);

        Assert.Equal([MatchLoadStep.Mounting, MatchLoadStep.Character, MatchLoadStep.Starting, MatchLoadStep.Entering, MatchLoadStep.Done], _steps);
        var boot = Assert.Single(_started);
        Assert.Equal(Path.Combine(_dir, "build", "ds3-high-wall"), boot.ArenaPackage);
        Assert.True(File.Exists(boot.SaveCopy));
        Assert.Equal(3001990, boot.Boot.WarpBonfire);
        Assert.Equal("live", File.ReadAllText(LiveSave));
        Assert.True(File.Exists(Placeholder));

        loader.Finish();
        Assert.False(File.Exists(Placeholder));
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, "trash")));
        Assert.True(File.Exists(LiveSave));
    }

    [Fact]
    public async Task A_missing_arena_package_stops_at_mounting()
    {
        var e = await Assert.ThrowsAsync<MatchLoadException>(() => Loader().RunAsync(Plan(arena: "ds3-pontiff"), Steps, default));
        Assert.Equal(MatchLoadStep.Mounting, e.Step);
        Assert.Empty(_started);
    }

    [Fact]
    public async Task A_guest_stops_at_joining_until_joining_exists()
    {
        var e = await Assert.ThrowsAsync<MatchLoadException>(() => Loader().RunAsync(Plan(host: false), Steps, default));
        Assert.Equal(MatchLoadStep.Joining, e.Step);

        bool joined = false;
        _steps.Clear();
        await Loader(join: (_, _) => { joined = true; return Task.CompletedTask; }).RunAsync(Plan(host: false), Steps, default);
        Assert.True(joined);
        Assert.Contains(MatchLoadStep.Joining, _steps);
    }

    [Fact]
    public async Task Presets_are_refused_before_anything_is_copied()
    {
        var preset = PresetClasses.All[0];
        var e = await Assert.ThrowsAsync<MatchLoadException>(() => Loader().RunAsync(Plan(loadout: new Loadout(preset.Id)), Steps, default));
        Assert.Equal(MatchLoadStep.Character, e.Step);
        Assert.False(File.Exists(Placeholder));
        Assert.Empty(_started);
    }

    sealed class Recording(Func<Loadout, bool> handles) : IMatchCharacter
    {
        public int Calls;
        public bool Handles(Loadout loadout) => handles(loadout);
        public Task PrepareAsync(MatchPlan plan, CancellationToken ct) { Calls++; return Task.CompletedTask; }
    }

    [Fact]
    public async Task Only_the_character_that_handles_the_loadout_prepares()
    {
        var own = new Recording(l => l.IsOwn);
        var boss = new Recording(l => l.IsBoss);
        await Loader([own, boss]).RunAsync(Plan(), Steps, default);
        Assert.Equal(1, own.Calls);
        Assert.Equal(0, boss.Calls);
    }
}
