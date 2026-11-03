using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Update;

namespace DSCollection.Core.Tests.Update;

public sealed class UpdateTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dsc-update-tests-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _key = UpdateSignature.NewPrivateKeyPem();
    string Feed => Path.Combine(_dir, "feed");
    string Root => Path.Combine(_dir, "install");
    IReadOnlyList<string> Keys => [UpdateSignature.PublicKeyOf(_key)];

    public UpdateTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    string Build(string name, Dictionary<string, byte[]> files)
    {
        string d = Path.Combine(_dir, "build-" + name);
        foreach (var (rel, bytes) in files)
        {
            string p = Path.Combine(d, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, bytes);
        }
        return d;
    }

    static byte[] Bytes(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }

    UpdatePublisher.Result Publish(string version, Dictionary<string, byte[]> files, string product = UpdateFormat.Mods) =>
        new UpdatePublisher(Feed, "beta").Publish(product, version, Build(version, files), _key);

    UpdateClient Client(string? key = null) => new(UpdateSource.Open(Feed), "beta", UpdateFormat.Mods, Root, key is null ? Keys : [key]);

    void AssertTree(Dictionary<string, byte[]> files)
    {
        foreach (var (rel, bytes) in files) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(Root, rel)));
    }

    Dictionary<string, byte[]> V1() => new()
    {
        ["dsr/param/a.parambnd"] = Bytes(1000, 1),
        ["dsr/param/b.parambnd"] = Bytes(70_000, 2),
        ["ds3/big.bdt"] = Bytes(20 << 20, 3),        // two pieces: 16 MiB + 4 MiB
        ["ds3/dup.bdt"] = Bytes(20 << 20, 3),        // identical to big.bdt: no new blobs
        ["ds2/old.txt"] = Encoding.UTF8.GetBytes("old"),
        ["empty.txt"] = [],
    };

    Dictionary<string, byte[]> V2()
    {
        var v = V1();
        v["dsr/param/a.parambnd"] = Bytes(1000, 11);
        var big = (byte[])v["ds3/big.bdt"].Clone();
        big[(20 << 20) - 5] ^= 0xFF;                  // only the last piece changes
        v["ds3/big.bdt"] = big;
        v.Remove("ds2/old.txt");
        v["ds2/new.txt"] = Encoding.UTF8.GetBytes("new");
        return v;
    }

    [Fact]
    public async Task Fresh_install_then_delta_update_then_rollback()
    {
        var r1 = Publish("1.0.0", V1());
        Assert.Equal(1, r1.ReusedFiles);   // dup.bdt reuses big.bdt's pieces
        var plan = await Client().UpdateAsync(null);
        Assert.NotNull(plan);
        AssertTree(V1());
        File.WriteAllText(Path.Combine(Root, "user-notes.txt"), "mine");

        var r2 = Publish("1.1.0", V2());
        var c = Client();
        var offer = await c.CheckAsync();
        Assert.Equal("1.1.0", offer!.Version);
        var p2 = c.Plan(offer.Manifest);
        Assert.Equal(new[] { "ds2/new.txt", "ds3/big.bdt", "dsr/param/a.parambnd" }, p2.Changes.Select(f => f.Path).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal(["ds2/old.txt"], p2.Removes);
        // Only the changed 4 MiB tail of big.bdt and the small-file pack are fetched; the first 16 MiB comes from disk.
        Assert.True(p2.DownloadBytes < (5 << 20), $"downloads {p2.DownloadBytes}");
        await c.UpdateAsync(null);
        AssertTree(V2());
        Assert.False(File.Exists(Path.Combine(Root, "ds2/old.txt")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Root, "user-notes.txt")));
        Assert.Equal("1.1.0", c.Folder.ReadInstalled()!.Manifest.Version);

        var j = UpdateTransaction.RollBack(c.Folder);
        Assert.Equal("1.0.0", j.From);
        AssertTree(V1());
        Assert.False(File.Exists(Path.Combine(Root, "ds2/new.txt")));
        Assert.Equal("1.0.0", c.Folder.ReadInstalled()!.Manifest.Version);
        Assert.Null(await Client().CheckAsync());         // 1.1.0 is skipped after a rollback
        Publish("1.2.0", V2());
        Assert.Equal("1.2.0", (await Client().CheckAsync())!.Version);
    }

    [Fact]
    public async Task Unsigned_or_wrong_key_feed_is_refused()
    {
        Publish("1.0.0", V1());
        var other = UpdateSignature.PublicKeyOf(UpdateSignature.NewPrivateKeyPem());
        var e = await Assert.ThrowsAsync<UpdateException>(() => Client(other).CheckAsync());
        Assert.Contains("signature", e.Message);
        // An edited index (a bigger version) with the old signature is refused too.
        string ch = Path.Combine(Feed, "channel-beta.json");
        File.WriteAllText(ch, File.ReadAllText(ch).Replace("1.0.0", "9.0.0"));
        await Assert.ThrowsAsync<UpdateException>(() => Client().CheckAsync());
        Assert.False(Directory.Exists(Root) && Directory.EnumerateFiles(Root).Any());
    }

    [Fact]
    public async Task Tampered_blob_fails_and_changes_nothing()
    {
        Publish("1.0.0", V1());
        await Client().UpdateAsync(null);
        var r = Publish("1.1.0", V2());
        var changed = r.Manifest.Files.First(f => f.Path == "dsr/param/a.parambnd").Parts[0].Blob;
        string blob = Path.Combine(Feed, UpdateFormat.BlobFile(changed));
        var b = File.ReadAllBytes(blob); b[0] ^= 1; File.WriteAllBytes(blob, b);
        var e = await Assert.ThrowsAsync<UpdateException>(() => Client().UpdateAsync(null));
        Assert.Contains("corrupt", e.Message);
        AssertTree(V1());
    }

    [Fact]
    public async Task Replayed_older_channel_is_refused()
    {
        Publish("1.0.0", V1());
        var oldCh = File.ReadAllBytes(Path.Combine(Feed, "channel-beta.json"));
        var oldSig = File.ReadAllBytes(Path.Combine(Feed, "channel-beta.json.sig"));
        Publish("1.1.0", V2());
        await Client().UpdateAsync(null);
        File.WriteAllBytes(Path.Combine(Feed, "channel-beta.json"), oldCh);
        File.WriteAllBytes(Path.Combine(Feed, "channel-beta.json.sig"), oldSig);
        var e = await Assert.ThrowsAsync<UpdateException>(() => Client().CheckAsync());
        Assert.Contains("older", e.Message);
    }

    [Fact]
    public async Task Interrupted_swap_is_undone_at_next_start()
    {
        Publish("1.0.0", V1());
        await Client().UpdateAsync(null);
        Publish("1.1.0", V2());
        var c = Client();
        await c.UpdateAsync(null);
        // Make it look as if the process died during the swap: the journal is there, old files sit in rollback.
        var last = UpdateFolder.Read<SwapJournal>(c.Folder.LastCommitPath)!;
        UpdateFolder.Write(c.Folder.JournalPath, last with { Committed = false });
        File.Copy(c.Folder.PreviousPath, c.Folder.InstalledPath, true);
        Assert.True(UpdateTransaction.Recover(c.Folder));
        AssertTree(V1());
        Assert.False(File.Exists(c.Folder.JournalPath));
    }

    [Fact]
    public async Task Interrupted_download_resumes()
    {
        Publish("1.0.0", V1());
        var c = Client();
        var offer = await c.CheckAsync();
        var plan = c.Plan(offer!.Manifest);
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p => { if (p.Stage == "download" && p.Done > 0) cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.StageAsync(plan, progress, cts.Token));
        Assert.True(Directory.EnumerateFiles(c.Folder.CacheDir).Any());
        await c.StageAsync(plan);
        UpdateTransaction.Commit(c.Folder, plan);
        AssertTree(V1());
    }

    sealed class SyncProgress(Action<UpdateProgress> a) : IProgress<UpdateProgress> { public void Report(UpdateProgress v) => a(v); }

    [Theory]
    [InlineData("../evil.dll")]
    [InlineData("a/../../evil.dll")]
    [InlineData("C:/Windows/evil.dll")]
    [InlineData("/etc/passwd")]
    [InlineData("a\\b")]
    [InlineData(".dsc-update/installed.json")]
    [InlineData("file.txt:stream")]
    public void Unsafe_manifest_paths_are_refused(string path)
    {
        var m = new UpdateManifest(1, "mods", "1.0.0", [new UpdateFile(path, 0, new string('0', 64), [])]);
        Assert.Throws<UpdateException>(() => m.Validate("mods"));
    }

    [Fact]
    public async Task Launcher_helper_swaps_restarts_and_rolls_back_a_launcher_that_dies()
    {
        string product = UpdateFormat.Launcher;
        new UpdatePublisher(Feed, "beta").Publish(product, "1.0.0", Build("l1", new() { ["DSCollection.exe"] = Bytes(100, 1), ["data_x/a.dll"] = Bytes(100, 2) }), _key);
        var c = new UpdateClient(UpdateSource.Open(Feed), "beta", product, Root, Keys);
        await c.UpdateAsync(null);
        new UpdatePublisher(Feed, "beta").Publish(product, "1.1.0", Build("l2", new() { ["DSCollection.exe"] = Bytes(100, 3), ["data_x/a.dll"] = Bytes(100, 4) }), _key);
        async Task Stage()
        {
            var o = await c.CheckAsync();
            var plan = c.Plan(o!.Manifest);
            await c.StageAsync(plan);
            LauncherSelfUpdate.SavePending(c.Folder, plan);
        }

        // A game is running: the helper refuses and restarts the old launcher.
        await Stage();
        int started = 0;
        Assert.Equal(LauncherSelfUpdate.HelperResult.Refused, LauncherSelfUpdate.RunHelper(Root, null, _ => { started++; return null; }, () => "DS3 is running"));
        Assert.Equal(Bytes(100, 1), File.ReadAllBytes(Path.Combine(Root, "DSCollection.exe")));
        Assert.Equal(1, started);

        // The new launcher exits with an error at once: rolled back, old one started again, notice left.
        Assert.Equal(LauncherSelfUpdate.HelperResult.RolledBack, LauncherSelfUpdate.RunHelper(Root, null, _ => Failing(), () => null));
        Assert.Equal(Bytes(100, 1), File.ReadAllBytes(Path.Combine(Root, "DSCollection.exe")));
        Assert.Equal(Bytes(100, 2), File.ReadAllBytes(Path.Combine(Root, "data_x", "a.dll")));
        Assert.Contains("did not start", LauncherSelfUpdate.TakeNotice(Root));

        // A newer version starts fine: updated.
        new UpdatePublisher(Feed, "beta").Publish(product, "1.2.0", Build("l3", new() { ["DSCollection.exe"] = Bytes(100, 5), ["data_x/a.dll"] = Bytes(100, 6) }), _key);
        await Stage();
        Assert.Equal(LauncherSelfUpdate.HelperResult.Updated, LauncherSelfUpdate.RunHelper(Root, null, _ => null, () => null));
        Assert.Equal(Bytes(100, 5), File.ReadAllBytes(Path.Combine(Root, "DSCollection.exe")));
        Assert.Equal("Updated to 1.2.0.", LauncherSelfUpdate.TakeNotice(Root));
    }

    static Process Failing() => OperatingSystem.IsWindows()
        ? Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 3") { UseShellExecute = false, CreateNoWindow = true })!
        : Process.Start(new ProcessStartInfo("/bin/sh", "-c \"exit 3\"") { UseShellExecute = false })!;

    [Fact]
    public async Task Http_feed_works_with_and_without_range_support()
    {
        Publish("1.0.0", V1());
        foreach (bool ranges in new[] { true, false })
        {
            string root = Path.Combine(_dir, "http-" + ranges);
            using var handler = new FolderHandler(Feed, ranges);
            using var src = UpdateSource.Open("https://updates.example/dsc/", handler);
            await new UpdateClient(src, "beta", UpdateFormat.Mods, root, Keys).UpdateAsync(null);
            foreach (var (rel, bytes) in V1()) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(root, rel)));
        }
        Assert.Throws<UpdateException>(() => UpdateSource.Open("http://updates.example/dsc/"));
    }

    sealed class FolderHandler(string root, bool ranges) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            string rel = req.RequestUri!.AbsolutePath["/dsc/".Length..];
            string p = Path.Combine(root, rel);
            if (!File.Exists(p)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var all = File.ReadAllBytes(p);
            if (ranges && req.Headers.Range?.Ranges.FirstOrDefault() is { } r)
            {
                var part = all.AsSpan((int)r.From!.Value, (int)(r.To!.Value - r.From.Value + 1)).ToArray();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(part) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(all) });
        }
    }

    [Theory]
    [InlineData("0.9.0-beta", "0.9.0", -1)]
    [InlineData("0.9.0-beta", "0.9.1-beta", -1)]
    [InlineData("0.9.0-beta.2", "0.9.0-beta.10", -1)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.10.0", "1.9.0", 1)]
    public void Versions_compare(string a, string b, int sign) => Assert.Equal(sign, Math.Sign(UpdateVersion.Compare(a, b)));

    [Fact]
    public void Manifest_round_trips_as_json()
    {
        var r = Publish("1.0.0", V1());
        var back = JsonSerializer.Deserialize<UpdateManifest>(File.ReadAllBytes(Path.Combine(Feed, r.Entry.Manifest)), UpdateFormat.Json)!;
        back.Validate("mods");
        Assert.Equal(r.Manifest.Files.Count, back.Files.Count);
    }
}
