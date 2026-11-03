using DSCollection.Core.Launch;
using DSCollection.Core.Update;

namespace DSCollection.Launcher.Model.Update;

/// <summary>What the launcher shows about updates.</summary>
public sealed record UpdateStatus(UpdateOffer? Launcher, UpdatePlan? LauncherPlan, UpdateOffer? Mods, UpdatePlan? ModsPlan, string? Error)
{
    public bool Any => LauncherPlan is { IsEmpty: false } || ModsPlan is { IsEmpty: false };
    public long DownloadBytes => (LauncherPlan?.DownloadBytes ?? 0) + (ModsPlan?.DownloadBytes ?? 0);
}

/// <summary>
/// The launcher's side of auto-update (docs/research/auto-update.md): the launcher (its own folder, without mods\) and
/// the mods pack (mods\ beside it) are two products in one signed channel. Check asks the feed; Download stages the
/// changed files in the background (the game can keep running meanwhile); Install swaps them in only while no game
/// runs. The launcher's own files are swapped by the helper after the launcher quits (<see cref="LauncherSelfUpdate"/>);
/// mods are swapped in place. A mods version that needs a newer launcher waits for the launcher update.
/// </summary>
public sealed class UpdateService(LauncherSettings settings, string currentLauncherVersion, string? installRoot = null, string? modsRoot = null)
{
    /// <summary>The built-in feed: none until Michael picks the host (docs/research/auto-update.md, "Hosting").</summary>
    public const string? DefaultFeed = null;
    public const string FeedVariable = "DSC_UPDATE_FEED";

    public string? InstallRoot { get; } = installRoot ?? LauncherSelfUpdate.InstallRoot;

    /// <summary>mods\ beside the exe (created by the first download if it is not there yet).</summary>
    public string? ModsRoot { get; } = modsRoot ?? ((installRoot ?? LauncherSelfUpdate.InstallRoot) is { } r ? Path.Combine(r, "mods") : null);

    public string? Feed => Environment.GetEnvironmentVariable(FeedVariable) is { Length: > 0 } env ? env
        : settings.UpdateFeed is { Length: > 0 } s ? s : DefaultFeed;

    /// <summary>Updates work in an exported launcher with a feed set; never in the editor or a dev run.</summary>
    public bool Available => Feed != null && InstallRoot != null;

    /// <summary>The trusted release keys (tests replace them).</summary>
    public IReadOnlyList<string>? TrustedKeys { get; init; }

    /// <summary>The mods version to assume before any update recorded one: the zip's mods match the launcher's version.</summary>
    string ModsFallback => Directory.Exists(ModsRoot) ? currentLauncherVersion : "0.0.0-none";

    UpdateClient Client(UpdateSource src, string product, string root) => new(src, settings.UpdateChannel, product, root, TrustedKeys);

    /// <summary>Finishes or undoes an interrupted mods swap and returns the helper's notice, if any. Run at start-up.</summary>
    public string? Recover()
    {
        if (ModsRoot != null && Directory.Exists(Path.Combine(ModsRoot, UpdateFormat.StateFolder)))
            try { UpdateTransaction.Recover(new UpdateFolder(ModsRoot)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return InstallRoot is { } r ? LauncherSelfUpdate.TakeNotice(r) : null;
    }

    public async Task<UpdateStatus> CheckAsync(CancellationToken ct = default)
    {
        if (!Available) return new UpdateStatus(null, null, null, null, Feed == null ? "No update feed is set." : "Updates work only in the installed launcher.");
        try
        {
            using var src = UpdateSource.Open(Feed!);
            var lc = Client(src, UpdateFormat.Launcher, InstallRoot!);
            var lo = await lc.CheckAsync(currentLauncherVersion, ct).ConfigureAwait(false);
            var lp = lo is null ? null : lc.Plan(lo.Manifest);
            UpdateOffer? mo = null; UpdatePlan? mp = null;
            if (ModsRoot != null)
            {
                var mc = Client(src, UpdateFormat.Mods, ModsRoot);
                mo = await mc.CheckAsync(ModsFallback, ct).ConfigureAwait(false);
                mp = mo is null ? null : mc.Plan(mo.Manifest);
                if (mo != null && mp is { IsEmpty: true }) { mc.Adopt(mo.Manifest); mo = null; mp = null; }
            }
            return new UpdateStatus(lo, lp, mo, mp, null);
        }
        catch (Exception e) when (e is UpdateException or IOException or HttpRequestException or UnauthorizedAccessException or TaskCanceledException)
        {
            return new UpdateStatus(null, null, null, null, e.Message);
        }
    }

    /// <summary>Downloads everything the status lists into staging (resumable). Safe while a game runs: nothing live changes.</summary>
    public async Task DownloadAsync(UpdateStatus status, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        using var src = UpdateSource.Open(Feed!);
        if (status.LauncherPlan is { IsEmpty: false } lp)
        {
            var c = Client(src, UpdateFormat.Launcher, InstallRoot!);
            using (c.Folder.Lock()) { await c.StageAsync(lp, progress, ct).ConfigureAwait(false); LauncherSelfUpdate.SavePending(c.Folder, lp); }
        }
        if (status.ModsPlan is { IsEmpty: false } mp)
        {
            Directory.CreateDirectory(ModsRoot!);
            var c = Client(src, UpdateFormat.Mods, ModsRoot!);
            using (c.Folder.Lock()) await c.StageAsync(mp, progress, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Why the mods update cannot be installed now (a game runs, or it needs the launcher update first), or null.</summary>
    public string? ModsBlocker(UpdateStatus status)
    {
        if (status.Mods?.Manifest.MinLauncher is { } min && UpdateVersion.Compare(currentLauncherVersion, min) < 0)
            return $"This mods update needs launcher {min}; install the launcher update first.";
        return UpdateGuard.Blocker();
    }

    /// <summary>Swaps the downloaded mods in. Throws <see cref="UpdateException"/> when it may not run now.</summary>
    public void InstallMods(UpdateStatus status)
    {
        if (status.ModsPlan is not { IsEmpty: false } mp) return;
        if (ModsBlocker(status) is { } why) throw new UpdateException(why);
        var f = new UpdateFolder(ModsRoot!);
        using (f.Lock()) UpdateTransaction.Commit(f, mp);
        BundledMods.Reset();
    }

    /// <summary>Starts the helper that swaps the launcher's own files. The caller quits the launcher right after (the helper starts it again).</summary>
    public void InstallLauncherAndRestart()
    {
        if (UpdateGuard.Blocker() is { } why) throw new UpdateException(why);
        if (!File.Exists(Path.Combine(InstallRoot!, UpdateFormat.StateFolder, LauncherSelfUpdate.PendingFile))) throw new UpdateException("the launcher update is not downloaded yet");
        LauncherSelfUpdate.StartHelper(InstallRoot!, Environment.ProcessId).Dispose();
    }

    /// <summary>Goes back to the previous version of a product (one step is kept).</summary>
    public SwapJournal RollBack(string product)
    {
        if (UpdateGuard.Blocker() is { } why) throw new UpdateException(why);
        if (product == UpdateFormat.Launcher) throw new UpdateException("the launcher rolls itself back when a new version fails to start; reinstall to go back by hand");
        var f = new UpdateFolder(ModsRoot ?? throw new UpdateException("no mods folder"));
        using (f.Lock()) { var j = UpdateTransaction.RollBack(f); BundledMods.Reset(); return j; }
    }

    public bool CanRollBackMods => ModsRoot != null && File.Exists(new UpdateFolder(ModsRoot).LastCommitPath);
}
