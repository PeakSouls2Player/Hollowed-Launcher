using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Online;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.SaveSync;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.Round4;

/// <summary>
/// Round 4: the whole one-character flow as the launcher runs it. <see cref="LauncherWiring"/> on a real
/// <see cref="GameLauncher"/> (offline guard, online guard, save write with Core's slot provisioners, the guard's starter
/// override and the boot settings), a fake Steam and a fake game start. "Playing" is a writer edit of the master's slot.
/// </summary>
public sealed class OneCharacterLoopTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();

    public void Dispose() => _f.Dispose();

    static readonly SteamOnlineState Offline = new(SteamMode.Offline, "Steam runs in offline mode for player", []);
    static readonly SteamOnlineState Online = new(SteamMode.Online, "Steam runs online for player (offline mode is off)", []);

    sealed class FakeStarter(string what) : IGameStarter
    {
        public List<Game> Started { get; } = [];
        public string Describe(Game game) => what;
        public Process? Start(Game game) { Started.Add(game); return null; }
    }

    sealed record Rig(GameLauncher Launcher, LauncherWiring Wiring, FakeStarter Retail, List<(Game Game, AutoBootSettings Boot)> Boots);

    Rig Wire(Func<SteamOnlineState> steam, Func<Game, string?> findSave, Func<Game, CancellationToken, Task<IGameStarter?>>? offServer = null)
    {
        var launcher = new GameLauncher(new LauncherSettings());
        var retail = new FakeStarter("steam://rungameid (fake)");
        var svc = new OneCharacterService(_f.Store, null, _f.M) { IsGameRunning = _ => false, UtcNow = _f.Now, FindSave = findSave };
        // The retail start is the fake one: an unmarked starter, which the guard treats as a Steam start.
        var w = LauncherWiring.Install(launcher, svc, steam, offServer ?? ((_, _) => Task.FromResult<IGameStarter?>(retail)));
        var boots = new List<(Game, AutoBootSettings)>();
        w.UseBooter(launcher, (game, start, boot, ct) => { boots.Add((game, boot)); start(); return Task.FromResult("Boot: fake"); });
        return new Rig(launcher, w, retail, boots);
    }

    [Fact]
    public void The_wiring_registers_the_guard_first_then_the_online_guard_then_the_save_write()
    {
        var rig = Wire(() => Offline, _ => null);
        Assert.Collection(rig.Launcher.Steps,
            s => Assert.IsType<OfflineGuardStep>(s),
            s => Assert.IsType<OnlineGuardStep>(s),
            s => Assert.IsType<SaveWriteStep>(s));
        Assert.Same(rig.Wiring.SaveWrite, rig.Launcher.Steps[2]);
        Assert.NotNull(rig.Launcher.StarterOverride);
        Assert.IsType<CoreSlotProvisioner>(rig.Wiring.OneCharacter.Provisioner);
    }

    [Fact]
    public async Task Off_server_starts_come_from_the_hub_mode_and_unknown_or_unprepared_modes_are_retail()
    {
        var modes = new Dictionary<Game, OnlineMode> { [Game.Dsr] = OnlineMode.Offline, [Game.Ds2] = OnlineMode.PrivateServer, [Game.Ds3] = OnlineMode.SeamlessCoop };
        bool prepared = true;
        var f = LauncherWiring.OffServerStarterFrom(g => modes[g], (_, _) => Task.FromResult<Func<Process>?>(prepared ? () => null! : null));
        Assert.Null(await f(Game.Dsr, default));
        Assert.Equal(OffServerRoute.PrivateServer, Assert.IsAssignableFrom<IOffServerStarter>(await f(Game.Ds2, default)).Route);
        Assert.Equal(OffServerRoute.SeamlessCoop, Assert.IsAssignableFrom<IOffServerStarter>(await f(Game.Ds3, default)).Route);
        modes[Game.Ds3] = (OnlineMode)99;                                       // a mode added later
        Assert.IsNotAssignableFrom<IOffServerStarter>(await f(Game.Ds3, default));
        prepared = false;                                                       // co-op not installed
        Assert.Null(await f(Game.Ds2, default));
        Assert.Equal(LaunchRoute.Retail, LauncherWiring.RouteOf(null));
    }

    [Fact]
    public async Task Without_a_character_ds3_starts_as_it_is_and_the_boot_dll_is_told_offline_only_when_it_is()
    {
        var steam = Online;
        var rig = Wire(() => steam, _ => null);
        var r = await rig.Launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null));
        Assert.True(r.Started, string.Join("\n", r.Log));
        Assert.False(rig.Boots.Single().Boot.OfflineConfirmed);                // vanilla, Steam online: may start, not offline
        Assert.False(rig.Boots.Single().Boot.PatchLogos);
        steam = Offline;
        r = await rig.Launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null));
        Assert.True(r.Started);
        Assert.True(rig.Boots[1].Boot.OfflineConfirmed);
        Assert.True(rig.Boots[1].Boot.PatchLogos);
        // DSR with no character: refused by the save write (create it in DS3 first); nothing starts.
        r = await rig.Launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null));
        Assert.False(r.Started);
        Assert.Contains(r.Log, l => l.Contains("create it in DS3 first", StringComparison.Ordinal));
        Assert.Equal([Game.Ds3, Game.Ds3], rig.Retail.Started);
    }

    // ================================================================== the whole loop on copies of Michael's saves

    readonly List<string> _t = [];

    void T(string line)
    {
        _t.Add(line);
        output.WriteLine(line);
    }

    void LogLaunch(string what, LaunchOutcome o, SaveWriteReport? rep)
    {
        T($"## {what}: {(o.Started ? "STARTED" : "NOT STARTED")}");
        foreach (var l in o.Log) T($"   {l}");
        if (rep == null) return;
        foreach (var n in rep.Notes) T($"   note: {n}");
        foreach (var c in rep.Checks.Where(c => c.Contains("FAIL", StringComparison.Ordinal))) T($"   check: {c}");
        if (rep.ProvisionQuestion is { } q) T($"   ask ({q.Ask}): {q.Text}");
    }

    string Save(Game g) => g switch { Game.Dsr => _f.Dsr, Game.Ds2 => _f.Ds2, _ => _f.Ds3 };

    static readonly string[] PickUps = ["dagger", "club", "mace", "hand-axe", "spear", "rapier", "scimitar", "shortsword", "broadsword", "longsword", "halberd", "whip", "morning-star", "winged-spear", "falchion", "bandit-s-knife", "reinforced-club"];

    /// <summary>A weapon that exists in all three games and that the master does not hold yet.</summary>
    CatalogItem PickNew(LauncherCharacter master, ISet<string> used)
    {
        var games = ItemCatalog.AllGames;
        bool Everywhere(CatalogItem i) => games.All(g => i.For(g).Id is int);
        var item = PickUps.Select(k => _f.M.Catalog[k]).OfType<CatalogItem>()
            .Concat(_f.M.Catalog.Items.Where(i => i.Category == CatalogCategory.Weapon))
            .FirstOrDefault(i => Everywhere(i) && !used.Contains(i.Key) && master.Inventory.All(e => e.Key != i.Key));
        Assert.NotNull(item);
        used.Add(item!.Key);
        return item;
    }

    /// <summary>"Plays" the master's slot as the game would leave it: souls +<paramref name="gain"/>, STR +1 / SL +1 (one
    /// level), and <paramref name="picked"/> picked up; written into the save with the game's writer.</summary>
    void Play(Game game, long gain, CatalogItem picked)
    {
        string save = Save(game);
        var master = _f.Store.Load()!;
        int slot = master.Links[game].Slot;
        var now = _f.Slot(game, save, slot);
        var (plan, rep) = _f.M.Plan(master, game, slot, now, new MigrationOptions { MakeLastPlayed = false, AllowModItems = game != Game.Ds3 });
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        int str = StatTranslator.StatNames(game).ToList().IndexOf("STR");
        var st = plan.Stats!.ToArray(); st[str]++;
        var items = plan.Items!.ToList();
        items.Add(new PlannedItem(ItemCategory.Weapon, picked.For(game).Id!.Value, 1, 0, null, picked.Key));
        var played = plan with { Stats = st, SoulLevel = plan.SoulLevel + 1, Souls = now.Souls + gain, Items = items };
        string tmp = Path.Combine(_f.Root, $"played-{game}.sl2");
        var wr = SaveWriteStep.DefaultWriter(game, game != Game.Ds3).Write(save, tmp, played);
        Assert.True(wr.Ok, string.Join("; ", wr.Problems));
        File.Copy(tmp, save, overwrite: true);
        File.Delete(tmp);
        var after = _f.Slot(game, save, slot);
        T($"## play {GameInfo.Of(game).Short} slot {slot}: souls {now.Souls} -> {after.Souls}, SL {now.SoulLevel} -> {after.SoulLevel}, picked up {picked.Name} ({picked.Key}, {game} id {picked.For(game).Id})");
    }

    async Task ReadBack(Rig rig, Game game)
    {
        var r = await rig.Wiring.ReadBack.RunAsync(new LaunchRequest(game, null, null, null), default);
        var m = _f.Store.Load()!;
        T($"## read back {GameInfo.Of(game).Short}: {(r.Ok ? "OK" : "REFUSED")} {r.Message}");
        T($"   master: {m.Souls} souls, launcher points {m.Points.Sum()}, revision {m.Revision}, {m.Inventory.Count} items");
        Assert.True(r.Ok, r.Message);
    }

    async Task<LaunchOutcome> Travel(Rig rig, Game game, string what)
    {
        var before = rig.Wiring.SaveWrite.LastReport;
        var o = await rig.Launcher.LaunchAsync(new LaunchRequest(game, null, null, null));
        var rep = rig.Wiring.SaveWrite.LastReport;
        LogLaunch(what, o, ReferenceEquals(rep, before) ? null : rep);   // the save write did not run (an earlier step refused)
        return o;
    }

    [SavesFact]
    public async Task Whole_loop_ds3_to_dsr_to_ds2_and_home_with_core_provisioning_keeps_everything()
    {
        var steam = Offline;
        var rig = Wire(() => steam, g => Save(g));                               // FindSave: the games' save folders
        var svc = rig.Wiring.OneCharacter;
        var used = new HashSet<string>();
        var real0 = new[] { _f.Dsr, _f.Ds2, _f.Ds3 }.ToDictionary(p => p, SaveSyncFixture.Sha);
        var others0 = ItemCatalog.AllGames.ToDictionary(g => g, g => MigrationSaves.Read(g, Save(g)).ToDictionary(c => c.Slot, c => c.Name));

        // 0. Michael made MWP in DS3 (slot 2 on the load screen) and picks it.
        var created = svc.Create(_f.Ds3, 1);
        T($"## create: {created.Message}");
        Assert.True(created.Ok);
        var m0 = _f.Store.Load()!;
        int p0 = m0.Points.Sum(), sl0 = _f.Slot(Game.Ds3, _f.Ds3, 1).SoulLevel;
        long s0 = m0.Souls;
        Assert.Equal(real0[_f.Ds3], SaveSyncFixture.Sha(_f.Ds3));  // create only reads

        // 1. DS3, the home game.
        Assert.True((await Travel(rig, Game.Ds3, "travel to DS3")).Started);
        var a = PickNew(_f.Store.Load()!, used);
        Play(Game.Ds3, 1000, a);
        await ReadBack(rig, Game.Ds3);

        // 2. DSR: the first launch asks once for the starting point (HAVAL), nothing is written; yes; then the copy is made.
        string dsrSha = SaveSyncFixture.Sha(_f.Dsr);
        var first = await Travel(rig, Game.Dsr, "travel to DSR (first time)");
        Assert.False(first.Started);
        Assert.Equal(Core.Games.ProvisionAsk.ConfirmTemplate, rig.Wiring.SaveWrite.LastReport!.ProvisionQuestion!.Ask);
        Assert.Equal(dsrSha, SaveSyncFixture.Sha(_f.Dsr));
        var yes = svc.ConfirmTemplate(Game.Dsr);
        T($"## Michael answers yes: {yes.Message}");
        Assert.True(yes.Ok);
        Assert.True((await Travel(rig, Game.Dsr, "travel to DSR")).Started);
        Assert.True(rig.Wiring.SaveWrite.LastReport!.Provisioned);
        Assert.Equal(6, _f.Store.Load()!.Links[Game.Dsr].Slot);
        var inDsr = _f.Slot(Game.Dsr, _f.Dsr, 6);
        Assert.Equal("MWP", inDsr.Name);
        Assert.True(inDsr.Souls >= s0 + 1000);
        Assert.Contains(inDsr.Inventory, i => i.Category == ItemCategory.Weapon && i.Id == a.For(Game.Dsr).Id);   // the DS3 pick-up arrived
        var b = PickNew(_f.Store.Load()!, used);
        Play(Game.Dsr, 2000, b);
        await ReadBack(rig, Game.Dsr);

        // 3. DS2: slot 5 from "test". Round 6: "test" is DS2's only fresh character, so the template auto-confirm
        // (LauncherWiring.Install, TemplateAutoConfirm.OnlyFreshCharacter) takes it without asking and the first launch starts.
        string ds2Sha = SaveSyncFixture.Sha(_f.Ds2);
        var ds2First = await Travel(rig, Game.Ds2, "travel to DS2 (first time, auto-confirmed)");
        Assert.True(ds2First.Started);
        Assert.Null(rig.Wiring.SaveWrite.LastReport!.ProvisionQuestion);
        Assert.True(rig.Wiring.SaveWrite.LastReport.Provisioned);
        Assert.NotEqual(ds2Sha, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Equal(5, _f.Store.Load()!.Links[Game.Ds2].Slot);
        var inDs2 = _f.Slot(Game.Ds2, _f.Ds2, 5);
        Assert.Equal("MWP", inDs2.Name);
        Assert.True(inDs2.Souls >= s0 + 3000);
        foreach (var x in new[] { a, b }) Assert.Contains(inDs2.Inventory, i => i.Category == ItemCategory.Weapon && i.Id == x.For(Game.Ds2).Id);
        var c = PickNew(_f.Store.Load()!, used);
        Play(Game.Ds2, 4000, c);
        await ReadBack(rig, Game.Ds2);

        // 4. Michael forgets to go offline: the launch is refused before anything is written.
        steam = Online;
        string ds3Sha = SaveSyncFixture.Sha(_f.Ds3);
        var refused = await Travel(rig, Game.Ds3, "travel to DS3 with Steam online");
        Assert.False(refused.Started);
        Assert.Contains(refused.Log, l => l.StartsWith("Offline guard:", StringComparison.Ordinal) && l.Contains("Go Offline", StringComparison.Ordinal));
        Assert.Equal(ds3Sha, SaveSyncFixture.Sha(_f.Ds3));
        steam = Offline;

        // 5. Home to DS3: the slot is stale and written over with everything earned elsewhere.
        Assert.True((await Travel(rig, Game.Ds3, "travel to DS3 (home again)")).Started);
        var master = _f.Store.Load()!;
        var home = _f.Slot(Game.Ds3, _f.Ds3, 1);
        T($"## DS3 slot 1 now: {home.Name} SL {home.SoulLevel}, {home.Souls} souls");
        Assert.Equal("MWP", home.Name);
        Assert.Equal(master.Souls, home.Souls);
        Assert.Equal(sl0 + 3, home.SoulLevel);
        foreach (var x in new[] { a, b, c }) Assert.Contains(home.Inventory, i => i.Category == ItemCategory.Weapon && i.Id == x.For(Game.Ds3).Id);

        // 6. DSR again: the same slot 6 is written over, nothing is provisioned, the DS2 pick-up is there.
        Assert.True((await Travel(rig, Game.Dsr, "travel to DSR again")).Started);
        Assert.False(rig.Wiring.SaveWrite.LastReport!.Provisioned);
        Assert.Equal(6, rig.Wiring.SaveWrite.LastReport.Slot);
        Assert.Contains(_f.Slot(Game.Dsr, _f.Dsr, 6).Inventory, i => i.Category == ItemCategory.Weapon && i.Id == c.For(Game.Dsr).Id);
        await ReadBack(rig, Game.Dsr);

        // The master after the whole loop.
        master = _f.Store.Load()!;
        T($"## master at the end: {master.Name}, {master.Souls} souls (start {s0}), launcher points {master.Points.Sum()} (start {p0}), revision {master.Revision}");
        foreach (var (g, l) in master.Links) T($"   link {GameInfo.Of(g).Short}: slot {l.Slot}, at revision {l.AtRevision}");
        Assert.Equal(s0 + 7000, master.Souls);
        Assert.Equal(p0 + 3, master.Points.Sum());
        foreach (var x in new[] { a, b, c }) Assert.Single(master.Inventory, e => e.Key == x.Key);
        Assert.Equal(6, master.Links[Game.Dsr].Slot);
        Assert.Equal(5, master.Links[Game.Ds2].Slot);
        Assert.Equal(1, master.Links[Game.Ds3].Slot);
        var st = svc.Status();
        foreach (var g in st.Games) T($"   status: {g.Line}");
        Assert.Equal(OneCharacterState.Ready, st.State);

        // Every other character of the three saves is as it was; no temp file is left; the boot DLL was told "offline"
        // on every start, and the game started 5 times (the DSR first-time ask and the online attempt never started; DS2's
        // first launch is auto-confirmed, round 6).
        foreach (var g in ItemCatalog.AllGames)
        {
            var now = MigrationSaves.Read(g, Save(g)).ToDictionary(x => x.Slot, x => x.Name);
            foreach (var (s, n) in others0[g]) Assert.Equal(n, now[s]);
            Assert.Empty(SaveSyncFixture.Strays(Save(g)));
        }
        Assert.Equal([Game.Ds3, Game.Dsr, Game.Ds2, Game.Ds3, Game.Dsr], rig.Retail.Started);
        Assert.All(rig.Boots, x => Assert.True(x.Boot.OfflineConfirmed));
        _f.AssertRealSavesUnchanged();

        if (ItemCatalog.FindUp("scratch") is { } scratch)
        {
            string dir = Path.Combine(scratch, "round4", "scenario");
            Directory.CreateDirectory(dir);
            File.WriteAllLines(Path.Combine(dir, "transcript.txt"), _t);
            File.Copy(_f.Store.Path, Path.Combine(dir, "character.json"), overwrite: true);
            foreach (var g in ItemCatalog.AllGames) File.Copy(Save(g), Path.Combine(dir, $"final-{Path.GetFileName(Save(g))}"), overwrite: true);
        }
    }
}
