extern alias server;

using System.Net.Http.Json;
using DSCollection.Core.Online;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using ServerProgram = server::Program;
using PlayerCounter = server::DSCollection.Server.PlayerCounter;
using ServerHeartbeat = server::DSCollection.Core.Online.PlayerHeartbeat;

namespace DSCollection.Core.Tests.Online;

/// <summary>The live player count: the real server in memory, driven by the launcher's reporter.</summary>
public sealed class PlayerCountTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dsc-server-{Guid.NewGuid():N}.db");
    private readonly Clock _clock = new();
    private readonly WebApplicationFactory<ServerProgram> _factory;

    public PlayerCountTests()
    {
        _factory = new WebApplicationFactory<ServerProgram>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Collection:DatabasePath", _db);
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton<TimeProvider>(_clock)));
        });
    }

    public void Dispose() => _factory.Dispose();

    private PlayerCountReporter Reporter(Func<string?> game) =>
        new(_factory.Server.BaseAddress, Guid.NewGuid().ToString("N"), "test", game, _factory.CreateClient());

    [Fact]
    public async Task CountsLaunchersAndTheGameEachIsIn()
    {
        string? bobGame = null;
        using var alice = Reporter(() => "Ds3");
        using var bob = Reporter(() => bobGame);
        using var carol = Reporter(() => "Dsr");

        await alice.BeatAsync();
        await bob.BeatAsync();
        var count = await carol.BeatAsync();

        Assert.NotNull(count);
        Assert.Equal(3, count.Online);
        Assert.Equal(1, count.InLauncher);
        Assert.Equal(1, count.Playing("Ds3"));
        Assert.Equal(0, count.Playing("Ds2"));
        Assert.Equal(1, count.Playing("Dsr"));

        // Bob travels to Drangleic: his next beat moves him, he is not counted twice.
        bobGame = "Ds2";
        count = await bob.BeatAsync();
        Assert.Equal(3, count!.Online);
        Assert.Equal(0, count.InLauncher);
        Assert.Equal(1, count.Playing("Ds2"));
    }

    [Fact]
    public async Task LeavingDropsAtOnce_SilenceDropsAfterExpiry()
    {
        using var alice = Reporter(() => null);
        using var bob = Reporter(() => "Ds3");
        await alice.BeatAsync();
        await bob.BeatAsync();

        await alice.LeaveAsync(TimeSpan.FromSeconds(5));
        var count = await _factory.CreateClient().GetFromJsonAsync<PlayerCount>("players", ServerJson.Options);
        Assert.Equal(1, count!.Online);

        // Bob's launcher crashed: no leave, no beats. He drops out once the expiry passes.
        _clock.Now += PlayerCounter.Expiry + TimeSpan.FromSeconds(1);
        count = await _factory.CreateClient().GetFromJsonAsync<PlayerCount>("players", ServerJson.Options);
        Assert.Equal(0, count!.Online);
    }

    [Fact]
    public void RefusesBadIdsUnknownGamesAndFloodsFromOneAddress()
    {
        var counter = new PlayerCounter(_clock);
        Assert.False(counter.Beat(new ServerHeartbeat("not-a-guid", null, "v"), "1.2.3.4"));
        Assert.False(counter.Beat(new ServerHeartbeat(Guid.NewGuid().ToString("N"), "Er", "v"), "1.2.3.4"));
        for (int i = 0; i < PlayerCounter.PerAddress; i++)
            Assert.True(counter.Beat(new ServerHeartbeat(Guid.NewGuid().ToString("N"), null, "v"), "1.2.3.4"));
        Assert.False(counter.Beat(new ServerHeartbeat(Guid.NewGuid().ToString("N"), null, "v"), "1.2.3.4"));
        Assert.True(counter.Beat(new ServerHeartbeat(Guid.NewGuid().ToString("N"), null, "v"), "5.6.7.8"));
        Assert.Equal(PlayerCounter.PerAddress + 1, counter.Snapshot().Online);
    }

    [Fact]
    public async Task UnreachableServer_ReportsNull()
    {
        using var reporter = new PlayerCountReporter(new Uri("http://127.0.0.1:1/"), Guid.NewGuid().ToString("N"), "test", () => null);
        PlayerCount? seen = new(1, 1, new Dictionary<string, int>(), DateTimeOffset.UtcNow);
        reporter.Updated += c => seen = c;
        Assert.Null(await reporter.BeatAsync());
        Assert.Null(seen);
    }

    [Fact]
    public void InstallId_IsMadeOnceAndKept()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dsc-install-{Guid.NewGuid():N}", "install-id");
        var first = PlayerCountReporter.InstallIdAt(path);
        Assert.True(Guid.TryParseExact(first, "N", out _));
        Assert.Equal(first, PlayerCountReporter.InstallIdAt(path));
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }
}
