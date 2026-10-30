using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Stats;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>Character > Respec on disk: saved under the store's lock, held back while play is not read back yet.</summary>
public sealed class RespecServiceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dsc-respec-" + Guid.NewGuid().ToString("N"));
    readonly CharacterStore _store;

    public RespecServiceTests()
    {
        _store = new CharacterStore(_dir);
        var knight = StatClassTables.Baseline(Game.Ds3, "Knight");
        var master = new LauncherCharacter { Name = "TEST", Points = LauncherPoints.Of((LauncherStat.Str, 10), (LauncherStat.Vgr, 4)).Values.ToArray() };
        master.Links[Game.Ds3] = new GameLink { Slot = 0, ClassName = "Knight", BaselineStats = knight.Stats.ToArray(), BaselineSoulLevel = knight.SoulLevel, AtRevision = 1 };
        _store.Save(master);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    RespecService Service(bool running = false) => new(_store, _ => running);

    static LauncherPoints Target(LauncherPoints p) => p.With(LauncherStat.Str, 4).With(LauncherStat.Adp, 6);

    [Fact]
    public void Apply_saves_the_points_and_a_new_revision()
    {
        var s = Service();
        var state = s.Load();
        Assert.Null(state.Blocked);
        var from = state.Master!.LauncherPoints;
        var (ok, message) = s.Apply(from, state.Master.Revision, Target(from));
        Assert.True(ok, message);
        var saved = _store.Load()!;
        Assert.Equal(Target(from), saved.LauncherPoints);
        Assert.Equal(2, saved.Revision);
        Assert.Single(_store.Backups());   // the version it replaced is kept
    }

    [Fact]
    public void Apply_refuses_when_the_master_moved_on_since_the_preview()
    {
        var s = Service();
        var state = s.Load();
        var from = state.Master!.LauncherPoints;
        var (ok, _) = s.Apply(from, state.Master.Revision + 1, Target(from));
        Assert.False(ok);
        Assert.Equal(from, _store.Load()!.LauncherPoints);
    }

    [Fact]
    public void A_running_game_or_a_session_not_read_back_holds_the_respec()
    {
        Assert.NotNull(Service(running: true).Load().Blocked);
        new SaveSyncRecord { Game = Game.Ds3, SavePath = Path.Combine(_dir, "DS30000.sl2"), OriginalSha256 = "aa", WrittenSha256 = "bb", ReadBackPending = true }.Save(_dir);
        var s = Service();
        var state = s.Load();
        Assert.NotNull(state.Blocked);
        var from = state.Master!.LauncherPoints;
        Assert.False(s.Apply(from, state.Master.Revision, Target(from)).Ok);
        Assert.Equal(from, _store.Load()!.LauncherPoints);
    }
}
