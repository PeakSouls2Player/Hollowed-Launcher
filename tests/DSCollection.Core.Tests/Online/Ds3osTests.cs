extern alias server;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DSCollection.Core.Model;
using DSCollection.Core.Online;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ServerProgram = server::Program;
using ServerSettings = server::ServerSettings;

namespace DSCollection.Core.Tests.Online;

/// <summary>Join and admission for the private ds3os servers, through the real server in memory.</summary>
public sealed class Ds3osTests : IDisposable
{
    private const string Alice = "76561198000000001";
    private const string Bob = "76561198000000002";
    private const string Build = "DSCollection-100-0123456789ab";
    private const string OldBuild = "DSCollection-090-ba9876543210";
    private const string Key = "internal-secret";
    private const string PublicKey = "-----BEGIN RSA PUBLIC KEY-----\nMIIBCgKCAQEA\n-----END RSA PUBLIC KEY-----\n";

    private readonly string _dir = Directory.CreateTempSubdirectory("dsc-ds3os-").FullName;
    private readonly WebApplicationFactory<ServerProgram> _factory;

    public Ds3osTests()
    {
        File.WriteAllText(Path.Combine(_dir, "ds3.public.key"), PublicKey);
        _factory = new WebApplicationFactory<ServerProgram>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Collection:DatabasePath", Path.Combine(_dir, "test.db"));
            b.UseSetting("Collection:DevSignIn", "true");
            b.UseSetting("Collection:Ds3os:InternalKey", Key);
            b.UseSetting("Collection:Ds3os:TrustForwardedFor", "true");
            b.UseSetting("Collection:Ds3os:AcceptedBuilds:0", Build);
            b.UseSetting("Collection:Ds3os:AcceptedBuilds:1", OldBuild);
            b.UseSetting("Collection:Ds3os:AcceptedBuilds:2", ""); // an unset optional build in compose
            b.UseSetting("Collection:Ds3os:Servers:Ds3:Name", "DSCollection DS3");
            b.UseSetting("Collection:Ds3os:Servers:Ds3:GameType", "DarkSouls3");
            b.UseSetting("Collection:Ds3os:Servers:Ds3:Hostname", "play.example.com");
            b.UseSetting("Collection:Ds3os:Servers:Ds3:LanHostname", "192.168.1.20");
            b.UseSetting("Collection:Ds3os:Servers:Ds3:PublicIp", "203.0.113.7");
            b.UseSetting("Collection:Ds3os:Servers:Ds3:PublicKeyPath", Path.Combine(_dir, "ds3.public.key"));
            b.UseSetting("Collection:Ds3os:Servers:Ds2:GameType", "DarkSouls2");
            b.UseSetting("Collection:Ds3os:Servers:Ds2:Hostname", "play.example.com");
            b.UseSetting("Collection:Ds3os:Servers:Ds2:Port", "50150");
            b.UseSetting("Collection:Ds3os:Servers:Ds2:PublicKeyPath", Path.Combine(_dir, "missing.key"));
        });
    }

    public void Dispose()
    {
        _factory.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<CollectionServerClient> SignedIn(string steamId)
    {
        var client = new CollectionServerClient(_factory.Server.BaseAddress, _factory.CreateClient());
        await client.DevSignInAsync(steamId);
        return client;
    }

    private async Task<HttpStatusCode> Admission(string steamId, string game = "DarkSouls3", string? key = Key)
    {
        using var http = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"internal/ds3os/admission?steamId={steamId}&game={game}");
        if (key is not null)
            request.Headers.Add("X-Collection-Key", key);
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task Join_ReturnsServerAndAdmitsOnlyThatPlayer()
    {
        using var alice = await SignedIn(Alice);
        await SignedIn(Bob);

        var join = await alice.JoinDs3osAsync(Game.Ds3, Build);

        Assert.Equal("play.example.com", join.Hostname);
        Assert.Equal(50050, join.Port);
        Assert.Equal("DarkSouls3", join.GameType);
        Assert.Equal(PublicKey, join.PublicKey);
        Assert.True(join.AdmittedUntil > DateTimeOffset.UtcNow.AddHours(11));

        Assert.Equal(HttpStatusCode.NoContent, await Admission(Alice));
        Assert.Equal(HttpStatusCode.Forbidden, await Admission(Bob));
        Assert.Equal(HttpStatusCode.Forbidden, await Admission(Alice, game: "DarkSouls2"));
    }

    [Fact]
    public async Task Join_RefusesUnknownBuild()
    {
        using var alice = await SignedIn(Alice);

        var e = await Assert.ThrowsAsync<CollectionServerException>(() => alice.JoinDs3osAsync(Game.Ds3, "DSCollection-100-ffffffffffff"));
        var blank = await Assert.ThrowsAsync<CollectionServerException>(() => alice.JoinDs3osAsync(Game.Ds3, ""));

        Assert.Equal(HttpStatusCode.Forbidden, e.Status);
        Assert.Contains("Update the Collection", e.Message);
        Assert.Equal(HttpStatusCode.Forbidden, blank.Status);
        Assert.Equal(HttpStatusCode.Forbidden, await Admission(Alice));
    }

    [Fact]
    public async Task Admission_EndsWhenBuildIsRetired()
    {
        using var alice = await SignedIn(Alice);
        await alice.JoinDs3osAsync(Game.Ds3, OldBuild);
        Assert.Equal(HttpStatusCode.NoContent, await Admission(Alice));

        _factory.Services.GetRequiredService<ServerSettings>().Ds3os.AcceptedBuilds.Remove(OldBuild);

        Assert.Equal(HttpStatusCode.Forbidden, await Admission(Alice));
    }

    [Fact]
    public async Task Admission_NeedsTheInternalKey()
    {
        using var alice = await SignedIn(Alice);
        await alice.JoinDs3osAsync(Game.Ds3, Build);

        Assert.Equal(HttpStatusCode.Unauthorized, await Admission(Alice, key: null));
        Assert.Equal(HttpStatusCode.Unauthorized, await Admission(Alice, key: "wrong"));
    }

    [Fact]
    public async Task Join_ExplainsMissingServerAndMissingKey()
    {
        using var alice = await SignedIn(Alice);

        var noServer = await Assert.ThrowsAsync<CollectionServerException>(() => alice.JoinDs3osAsync(Game.Dsr, Build));
        Assert.Equal(HttpStatusCode.NotFound, noServer.Status);

        var starting = await Assert.ThrowsAsync<CollectionServerException>(() => alice.JoinDs3osAsync(Game.Ds2, Build));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, starting.Status);
        Assert.Contains("starting up", starting.Message);
    }

    [Theory]
    [InlineData("192.168.1.30", "192.168.1.20")] // same LAN as the host
    [InlineData("203.0.113.7", "192.168.1.20")]  // behind the host's router, via its public IP
    [InlineData("198.51.100.9", "play.example.com")]
    public async Task Join_GivesLanAddressToPlayersOnTheHostNetwork(string playerIp, string expectedHostname)
    {
        var token = (await SignedIn(Alice)).Token;
        using var http = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "ds3os/join")
        {
            Content = JsonContent.Create(new Ds3osJoinRequest("Ds3", Build), options: ServerJson.Options),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Forwarded-For", playerIp);

        using var response = await http.SendAsync(request);
        var join = await response.Content.ReadFromJsonAsync<Ds3osJoin>(ServerJson.Options);

        Assert.Equal(expectedHostname, join!.Hostname);
    }

    [Fact]
    public void InjectorConfig_UsesDs3osKeys()
    {
        var launcher = new Ds3osLauncher(Path.Combine(_dir, "Injector.dll"));
        launcher.WriteInjectorConfig(new Ds3osJoin("Ds3", "DSCollection DS3", "play.example.com", 50050, PublicKey, "DarkSouls3", DateTimeOffset.UtcNow));

        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, "Injector.config")));
        var root = json.RootElement;
        Assert.Equal("play.example.com", root.GetProperty("ServerHostname").GetString());
        Assert.Equal(PublicKey, root.GetProperty("ServerPublicKey").GetString());
        Assert.Equal("DarkSouls3", root.GetProperty("ServerGameType").GetString());
        Assert.Equal(50050, root.GetProperty("ServerPort").GetInt32());
        Assert.True(root.GetProperty("EnableSeperateSaveFiles").GetBoolean());
    }

    [Fact]
    public void SavePathAndExeVersions()
    {
        Assert.Equal(Path.Combine("saves", "DS30000.ds3os"), Ds3osLauncher.SavePath(Path.Combine("saves", "DS30000.sl2")));
        Assert.Equal("Dark Souls III 1.15.2.0", Ds3osGame.Ds3.Match("1.15.2.0", 88960032)?.Name);
        Assert.Null(Ds3osGame.Ds3.Match("1.15.2.0", 1));
        Assert.Equal("Dark Souls II SotFS 1.0.3.0", Ds3osGame.Ds2.Match("1,0,3,0", 28200992)?.Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => Ds3osGame.For(Game.Dsr));
    }
}
