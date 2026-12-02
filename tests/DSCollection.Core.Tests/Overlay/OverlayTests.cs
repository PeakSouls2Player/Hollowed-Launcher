using System.IO.Pipes;
using System.Text;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;

namespace DSCollection.Core.Tests.Overlay;

public sealed class OverlayProtocolTests
{
    [Fact]
    public void Parse_ReadsEveryMessageTheDllSends()
    {
        var hello = Assert.IsType<OverlayEvent.Hello>(OverlayProtocol.Parse("hello\tds3\t4242\ttravel,quit"));
        Assert.Equal(Game.Ds3, hello.Game);
        Assert.Equal(4242, hello.ProcessId);
        Assert.Contains("quit", hello.Calls);

        Assert.Equal(new OverlayEvent.Rest(true, 68010), OverlayProtocol.Parse("rest\t1\t68010"));
        Assert.Equal(new OverlayEvent.Rest(false, -1), OverlayProtocol.Parse("rest\t0"));
        Assert.Equal(new OverlayEvent.SelfTestInput("key", "Escape"), OverlayProtocol.Parse("selftest\tkey\tEscape\n"));
        Assert.Equal(new OverlayEvent.SelfTestInput("action", "back_to_game"), OverlayProtocol.Parse("selftest\taction\tback_to_game"));
        Assert.Null(OverlayProtocol.Parse("selftest\tkey"));
        Assert.Equal(new OverlayEvent.PanelChanged(true), OverlayProtocol.Parse("overlay\topen"));
        Assert.Equal(new OverlayEvent.TravelRequested(Game.Ds2, 10670000), OverlayProtocol.Parse("travel\tds2\t10670000\r"));
        // DS3's Firelink Shrine is bonfire 0.
        Assert.Equal(new OverlayEvent.TravelRequested(Game.Ds3, 0), OverlayProtocol.Parse("travel\tds3\t0"));
        Assert.IsType<OverlayEvent.OpenLauncher>(OverlayProtocol.Parse("open_launcher"));
        Assert.Equal(new OverlayEvent.OpenCodex(""), OverlayProtocol.Parse("open_codex"));
        Assert.Equal(new OverlayEvent.OpenCodex("Siegward of Catarina"), OverlayProtocol.Parse("open_codex\tSiegward of Catarina\r"));
        Assert.IsType<OverlayEvent.AtTitle>(OverlayProtocol.Parse("at_title"));
        Assert.IsType<OverlayEvent.LeftToTitle>(OverlayProtocol.Parse("left_to_title"));
        Assert.IsType<OverlayEvent.QuitFailed>(OverlayProtocol.Parse("quit_failed"));
        Assert.Equal(new OverlayEvent.PanelChanged(false), OverlayProtocol.Parse("overlay\tclosed"));
        Assert.Equal(new OverlayEvent.LauncherOverlayRequested(-8, 12, 2560, 1440, 4588302),
            OverlayProtocol.Parse("overlay\topen\tlauncher\t-8\t12\t2560\t1440\t4588302\r"));
    }

    [Fact]
    public void LauncherLines()
    {
        Assert.Equal("launcher\t9001\ttravel,overlay\n", OverlayProtocol.Launcher(9001, "travel", "overlay"));
        Assert.Equal("overlay_close\n", OverlayProtocol.OverlayClose());
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello\tds4\t1")]
    [InlineData("travel\tds2\tabc")]
    [InlineData("travel\tds2")]
    [InlineData("travel\tds2\t-1")]
    [InlineData("something_new\t1")]
    public void Parse_IgnoresWhatItDoesNotKnow(string line) => Assert.Null(OverlayProtocol.Parse(line));

    [Fact]
    public void Destinations_AreOneBatchWithCleanFields()
    {
        var text = OverlayProtocol.Destinations([
            new OverlayDestination(Game.Ds3, 14000000, "Firelink Shrine", "Firelink Shrine", 1),
            new OverlayDestination(Game.Dsr, 1012960, "Bad\tname\nhere", "Firelink Shrine", 1),
        ]);
        Assert.Equal(
            "dest_begin\n" +
            "dest\tds3\t14000000\tFirelink Shrine\tFirelink Shrine\t1\n" +
            "dest\tdsr\t1012960\tBad name here\tFirelink Shrine\t1\n" +
            "dest_end\n", text);
    }

    [Fact]
    public void Character_PutsSummaryLinesLast()
    {
        var text = OverlayProtocol.Character(new OverlayCharacter("Ashen One", 42, 3, ["Vigor 27", "Strength 18"]));
        Assert.Equal("character\tAshen One\t42\t3\tVigor 27\tStrength 18\n", text);
    }

    [Fact]
    public void AutoBootIni_CarriesTheOverlaySectionOnlyWhenAsked()
    {
        Assert.DoesNotContain("[overlay]", AutoBootSettings.DefaultFor(Game.Ds3).ToIni());
        Assert.Contains("[overlay]\r\nenabled = 0\r\n", new OverlaySettings().ToIniSection());
        var ini = (AutoBootSettings.DefaultFor(Game.Ds3) with { Overlay = new OverlaySettings { Enabled = true } }).ToIni();
        Assert.Contains("[overlay]\r\nenabled = 1\r\n", ini);
        foreach (var key in new[] { "toast", "hotkey", "rest_anims", "log_anims" })
            Assert.Contains($"\r\n{key} = ", ini);
        // No pad chord any more: on a pad the launcher opens from the game's start menu.
        Assert.DoesNotContain("pad_button", ini);
    }
}

public sealed class OverlayHostTests
{
    private static async Task SayHelloAsync(string pipe, int pid, Task? stayUntil = null)
    {
        await using var game = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await game.ConnectAsync(5000);
        await game.WriteAsync(Encoding.UTF8.GetBytes($"hello\tds3\t{pid}\t\n"));
        await game.FlushAsync();
        if (stayUntil is not null) await Task.WhenAny(stayUntil, Task.Delay(1000));
    }

    private static string UniquePipe() => "dsc-overlay-test-" + Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public async Task Hello_GetsCharacterAndDestinations_AndEventsArrive()
    {
        var name = UniquePipe();
        await using var host = new OverlayHost(name)
        {
            CharacterProvider = () => new OverlayCharacter("Ashen One", 42, 3, ["Vigor 27"]),
            DestinationProvider = () => [new OverlayDestination(Game.Ds2, 10670000, "The Far Fire", "Majula", 1)],
        };
        var events = new List<OverlayEvent>();
        var travel = new TaskCompletionSource<OverlayEvent.TravelRequested>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Received += e =>
        {
            lock (events) events.Add(e);
            if (e is OverlayEvent.TravelRequested t) travel.TrySetResult(t);
        };
        host.Start();

        await using var game = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await game.ConnectAsync(5000);
        using var reader = new StreamReader(game, Encoding.UTF8, false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(game, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\n", AutoFlush = true };

        await writer.WriteLineAsync("hello\tds3\t1234\ttravel,quit");
        Assert.Equal("character\tAshen One\t42\t3\tVigor 27", await reader.ReadLineAsync());
        Assert.Equal("dest_begin", await reader.ReadLineAsync());
        Assert.Equal("dest\tds2\t10670000\tThe Far Fire\tMajula\t1", await reader.ReadLineAsync());
        Assert.Equal("dest_end", await reader.ReadLineAsync());
        Assert.Equal(Game.Ds3, host.ConnectedGame);

        await writer.WriteLineAsync("rest\t1\t68010");
        await writer.WriteLineAsync("travel\tds2\t10670000");
        var request = await travel.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new OverlayEvent.TravelRequested(Game.Ds2, 10670000), request);
        lock (events) Assert.Contains(new OverlayEvent.Rest(true, 68010), events);

        // The host's flush waits until the game has read the line, so the read goes first.
        var quitout = reader.ReadLineAsync();
        await host.SendAsync(OverlayProtocol.Quitout());
        Assert.Equal("quitout", await quitout);
    }

    [Fact]
    public async Task ANewGameCanConnectAfterTheFirstOneExits()
    {
        var name = UniquePipe();
        await using var host = new OverlayHost(name);
        var hellos = new List<int>();
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Received += e =>
        {
            if (e is not OverlayEvent.Hello h) return;
            lock (hellos) hellos.Add(h.ProcessId);
            if (h.ProcessId == 2) second.TrySetResult();
        };
        host.Start();

        // The first game says hello and exits; the second retries like dscboot.dll does, because a
        // connect can land while the host is still replacing the dead pipe.
        await SayHelloAsync(name, 1);
        await Task.Delay(200);
        for (var attempt = 0; attempt < 10 && !second.Task.IsCompleted; attempt++)
        {
            try { await SayHelloAsync(name, 2, stayUntil: second.Task); }
            catch (IOException) { await Task.Delay(200); }
        }
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
        lock (hellos) Assert.Equal([1, 2], hellos);
    }

    [Fact]
    public async Task LauncherMode_AnswersHelloWithTheLauncherLine_AndKnowsTheGamePid()
    {
        var name = UniquePipe();
        await using var host = new OverlayHost(name) { AdvertiseLauncherOverlay = true, LauncherProcessId = 777 };
        var opened = new TaskCompletionSource<OverlayEvent.LauncherOverlayRequested>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Received += e => { if (e is OverlayEvent.LauncherOverlayRequested r) opened.TrySetResult(r); };
        host.Start();

        await using var game = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await game.ConnectAsync(5000);
        using var reader = new StreamReader(game, Encoding.UTF8, false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(game, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\n", AutoFlush = true };

        await writer.WriteLineAsync("hello\tds3\t4321\ttravel,quit");
        Assert.Equal("launcher\t777\ttravel,overlay", await reader.ReadLineAsync());
        Assert.Equal(4321, host.GameProcessId);

        await writer.WriteLineAsync("overlay\topen\tlauncher\t0\t0\t1920\t1080\t1312");
        Assert.Equal(new OverlayEvent.LauncherOverlayRequested(0, 0, 1920, 1080, 1312), await opened.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        var close = reader.ReadLineAsync();
        await host.SendAsync(OverlayProtocol.OverlayClose());
        Assert.Equal("overlay_close", await close);
    }

    [Fact]
    public async Task WithoutLauncherMode_HelloGetsNoLauncherLine()
    {
        var name = UniquePipe();
        await using var host = new OverlayHost(name) { CharacterProvider = () => new OverlayCharacter("Ashen One", 1, 1, []) };
        host.Start();

        await using var game = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await game.ConnectAsync(5000);
        using var reader = new StreamReader(game, Encoding.UTF8, false, 4096, leaveOpen: true);
        await game.WriteAsync(Encoding.UTF8.GetBytes("hello\tds3\t1\t\n"));
        await game.FlushAsync();
        Assert.Equal("character\tAshen One\t1\t1", await reader.ReadLineAsync());
    }

    [Fact]
    public async Task ASecondHost_WaitsForThePipe_InsteadOfDying()
    {
        var name = UniquePipe();
        var first = new OverlayHost(name);
        first.Start();
        await Task.Delay(200);
        await using var second = new OverlayHost(name);
        var hello = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Received += e => { if (e is OverlayEvent.Hello) hello.TrySetResult(); };
        second.Start();
        await Task.Delay(300);
        await first.DisposeAsync();

        for (var attempt = 0; attempt < 30 && !hello.Task.IsCompleted; attempt++)
        {
            try { await SayHelloAsync(name, 5, stayUntil: hello.Task); }
            catch (Exception ex) when (ex is IOException or TimeoutException) { await Task.Delay(200); }
        }
        await hello.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}

public sealed class OverlayTravelTests
{
    private sealed class FakeLink : IOverlayLink
    {
        public event Action<OverlayEvent>? Received;
        public Game? ConnectedGame { get; set; } = Game.Ds3;
        public bool CanQuitToTitle { get; set; } = true;
        public List<string> Sent { get; } = [];
        public Action<string>? OnSend { get; set; }

        public Task SendAsync(string text, CancellationToken ct = default)
        {
            lock (Sent) Sent.Add(text);
            OnSend?.Invoke(text);
            return Task.CompletedTask;
        }

        public void Raise(OverlayEvent e) => Received?.Invoke(e);
    }

    private sealed class FakeSteps : ITravelSteps
    {
        public List<string> Calls { get; } = [];
        public string? FailAt { get; init; }

        private Task Step(string name)
        {
            lock (Calls) Calls.Add(name);
            if (name == FailAt) throw new InvalidOperationException("disk full");
            return Task.CompletedTask;
        }

        public Task CloseGameAsync(Game game, CancellationToken ct) => Step($"close {game}");
        public Task SyncFromAsync(Game game, CancellationToken ct) => Step($"sync {game}");
        public Task WriteToAsync(Game game, CancellationToken ct) => Step($"write {game}");
        public Task BootAsync(Game game, int bonfireId, CancellationToken ct) => Step($"boot {game} {bonfireId}");
    }

    private static bool Lit(Game game, int id) => game == Game.Ds2 && id == 10670000;

    [Fact]
    public async Task ATripRunsEveryStepInOrder_AfterTheGameIsAtItsTitle()
    {
        var link = new FakeLink();
        var steps = new FakeSteps();
        link.OnSend = text => { if (text == "quitout\n") Task.Run(() => link.Raise(new OverlayEvent.AtTitle())); };
        using var travel = new OverlayTravel(link, steps, Lit);

        link.Raise(new OverlayEvent.TravelRequested(Game.Ds2, 10670000));
        var result = await travel.Running!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(TravelOutcome.Arrived, result.Outcome);
        Assert.Equal(["close Ds3", "sync Ds3", "write Ds2", "boot Ds2 10670000"], steps.Calls);
    }

    [Fact]
    public async Task AGameWithNoQuitCallIsClosedInTheWorld_WithoutWaitingForATitleThatNeverComes()
    {
        // DS2's overlay hello lists no calls (real run 2026-11-03): a quitout is never answered.
        var link = new FakeLink { ConnectedGame = Game.Ds2, CanQuitToTitle = false };
        var steps = new FakeSteps();
        using var travel = new OverlayTravel(link, steps, (_, _) => true) { TitleTimeout = TimeSpan.FromSeconds(30) };
        var status = new List<string>();
        travel.Status += status.Add;

        var result = await travel.TravelAsync(Game.Ds2, Game.Ds3, 0).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(TravelOutcome.Arrived, result.Outcome);
        Assert.DoesNotContain(OverlayProtocol.Quitout(), link.Sent);
        Assert.Equal(["close Ds2", "sync Ds2", "write Ds3", "boot Ds3 0"], steps.Calls);
        Assert.Contains(status, s => s.Contains("cannot quit to its title"));
    }

    [Fact]
    public async Task ASameGameTripRunsOnlyWhenTheLauncherAsksForIt()
    {
        // The game's own overlay: same-game picks go to the game's own Travel menu. The launcher's Bonfires page over the
        // game: the trip route with the boot's warp (quit, read back, write, boot).
        var link = new FakeLink { ConnectedGame = Game.Ds2 };
        var steps = new FakeSteps();
        link.OnSend = text => { if (text == OverlayProtocol.Quitout()) Task.Run(() => link.Raise(new OverlayEvent.AtTitle())); };
        using var travel = new OverlayTravel(link, steps, (_, _) => true);

        var refused = await travel.TravelAsync(Game.Ds2, Game.Ds2, 4650).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEqual(TravelOutcome.Arrived, refused.Outcome);
        Assert.Empty(steps.Calls);

        var trip = await travel.TravelAsync(Game.Ds2, Game.Ds2, 4650, default, allowSameGame: true).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TravelOutcome.Arrived, trip.Outcome);
        Assert.Equal(["close Ds2", "sync Ds2", "write Ds2", "boot Ds2 4650"], steps.Calls);
    }

    [Fact]
    public async Task AnUnlitBonfireIsRefused_AndNothingIsTouched()
    {
        var link = new FakeLink();
        var steps = new FakeSteps();
        using var travel = new OverlayTravel(link, steps, Lit);

        var result = await travel.TravelAsync(Game.Ds3, Game.Ds2, 999);

        Assert.Equal(TravelOutcome.Rejected, result.Outcome);
        Assert.Empty(steps.Calls);
        Assert.DoesNotContain("quitout\n", link.Sent);
        Assert.StartsWith("toast\t", link.Sent.Single());
    }

    [Fact]
    public async Task AFailedQuitLeavesThePlayerInTheWorld()
    {
        var link = new FakeLink();
        var steps = new FakeSteps();
        link.OnSend = text => { if (text == "quitout\n") Task.Run(() => link.Raise(new OverlayEvent.QuitFailed())); };
        using var travel = new OverlayTravel(link, steps, Lit);

        var result = await travel.TravelAsync(Game.Ds3, Game.Ds2, 10670000).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(TravelOutcome.QuitFailed, result.Outcome);
        Assert.Empty(steps.Calls);
    }

    [Fact]
    public async Task NoTitleInTime_ClosesAndWritesNothing()
    {
        var link = new FakeLink();
        var steps = new FakeSteps();
        using var travel = new OverlayTravel(link, steps, Lit) { TitleTimeout = TimeSpan.FromMilliseconds(100) };

        var result = await travel.TravelAsync(Game.Ds3, Game.Ds2, 10670000);

        Assert.Equal(TravelOutcome.TitleTimeout, result.Outcome);
        Assert.Empty(steps.Calls);
    }

    [Fact]
    public async Task AStepFailure_StopsTheTrip_AndSaysWhere()
    {
        var link = new FakeLink();
        var steps = new FakeSteps { FailAt = "write Ds2" };
        link.OnSend = text => { if (text == "quitout\n") Task.Run(() => link.Raise(new OverlayEvent.AtTitle())); };
        using var travel = new OverlayTravel(link, steps, Lit);

        var result = await travel.TravelAsync(Game.Ds3, Game.Ds2, 10670000).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(TravelOutcome.Failed, result.Outcome);
        Assert.Contains("writing the Ds2 save", result.Message);
        Assert.Equal(["close Ds3", "sync Ds3", "write Ds2"], steps.Calls);
    }

    [Fact]
    public async Task ASecondRequestWhileTravelling_IsTurnedAway()
    {
        var link = new FakeLink();
        var steps = new FakeSteps();
        using var travel = new OverlayTravel(link, steps, Lit) { TitleTimeout = TimeSpan.FromSeconds(5) };

        link.Raise(new OverlayEvent.TravelRequested(Game.Ds2, 10670000));
        var first = travel.Running;
        link.Raise(new OverlayEvent.TravelRequested(Game.Ds2, 10670000));

        Assert.Same(first, travel.Running);
        Assert.Contains("toast\tAlready travelling\n", link.Sent);
        link.Raise(new OverlayEvent.AtTitle());
        Assert.Equal(TravelOutcome.Arrived, (await first!.WaitAsync(TimeSpan.FromSeconds(5))).Outcome);
    }
}
