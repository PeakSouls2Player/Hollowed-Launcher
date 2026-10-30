using System.Text.RegularExpressions;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>How a game is about to be started.</summary>
public enum LaunchRoute
{
    /// <summary>The game's own executable through Steam: it reaches FromSoftware's servers unless Steam or the game is offline.</summary>
    Retail,
    /// <summary>Seamless Co-op (its own save file and its own matchmaking, not FromSoftware's servers).</summary>
    SeamlessCoop,
    /// <summary>The Collection's private server (ds3os).</summary>
    PrivateServer,
}

/// <summary>
/// Michael's rule (2026-10-30): a character the launcher wrote (modded) never goes onto FromSoftware's servers. It is
/// played offline, or through Seamless Co-op or the private server only. Register this step BEFORE the save write
/// (<see cref="OneCharacterService.AddLaunchSteps"/> does), so a refused launch writes nothing.
///
/// A launch is guarded when a master character exists (in the one-character flow every launch writes it into the save), or
/// when the launcher has ever written this game's save (a sync record whose written hash differs from the original, or a
/// sync record that cannot be read). A
/// guarded launch on the <see cref="LaunchRoute.Retail"/> route is refused unless <c>offlineConfirmed(game)</c> says the
/// run cannot reach FromSoftware's servers (Steam in offline mode, or Michael's explicit "I play offline" setting).
/// The route is the caller's: in the Godot launcher, the Multiplayer tab's mode for the game. The route only counts when
/// the starter really follows it: a co-op or private-server mode whose start cannot be prepared must fail the launch,
/// not fall back to the retail start (docs/research/one-character.md, call site).
/// </summary>
public sealed class OnlineGuardStep(CharacterStore store, Func<Game, LaunchRoute> route, Func<Game, bool> offlineConfirmed) : IPreLaunchStep
{
    public string Name => "Online guard";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel)
    {
        var game = request.Game;
        string gs = GameInfo.Of(game).Short;
        var r = route(game);
        if (r != LaunchRoute.Retail)
            return Task.FromResult(StepResult.Done($"{(r == LaunchRoute.SeamlessCoop ? "Seamless Co-op" : "private server")}: not FromSoftware's servers"));
        string? why = null;
        if (store.Exists) why = "the launcher writes your character into this save";
        else if (File.Exists(SaveSyncRecord.PathFor(store.Directory, game)))
        {
            // A record that cannot be read may stand for a write: it counts as one (as OfflineGuardStep.LauncherWrittenFrom).
            var rec = SaveSyncRecord.Load(store.Directory, game);
            if (rec == null) why = $"the launcher's record of this {gs} save cannot be read, so the save may have been written";
            else if (rec.WrittenSha256.Length > 0 && rec.WrittenSha256 != rec.OriginalSha256) why = $"the launcher has written this {gs} save before";
        }
        if (why == null)
            return Task.FromResult(StepResult.Done("no launcher-written character: a normal start is fine"));
        bool offline;
        try { offline = offlineConfirmed(game); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { offline = false; }
        if (offline) return Task.FromResult(StepResult.Done("offline confirmed: FromSoftware's servers are not reached"));
        return Task.FromResult(StepResult.Abort(
            $"{GameInfo.Of(game).Name} would start online on FromSoftware's servers, and {why}. Modded characters must never go there " +
            "(ban risk): put Steam in offline mode, or start it with Seamless Co-op or the private server in the Multiplayer tab. Nothing was written."));
    }
}

/// <summary>
/// Reads whether Steam starts in offline mode: Steam\config\loginusers.vdf, the most recent user's "WantsOfflineMode" "1".
/// INFERRED from the file Steam writes when "Go Offline..." is chosen (community-documented; not checked on Michael's PC).
/// It says how Steam was last started, not whether it is connected right now, so the launcher shows it to Michael rather than
/// trusting it silently. False when the file is missing or unreadable.
/// </summary>
public static class SteamOfflineMode
{
    public static bool IsOffline(string steamRoot)
    {
        try
        {
            string p = Path.Combine(steamRoot, "config", "loginusers.vdf");
            return File.Exists(p) && Parse(File.ReadAllText(p));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    static readonly Regex User = new("\"(\\d{17})\"\\s*\\{(?<body>[^{}]*)\\}", RegexOptions.CultureInvariant);
    static readonly Regex Pair = new("\"(?<k>[^\"]+)\"\\s+\"(?<v>[^\"]*)\"", RegexOptions.CultureInvariant);

    /// <summary>True when the user marked MostRecent (or the only user) has WantsOfflineMode 1.</summary>
    public static bool Parse(string vdf)
    {
        var users = User.Matches(vdf).Select(m => Pair.Matches(m.Groups["body"].Value)
            .ToDictionary(p => p.Groups["k"].Value, p => p.Groups["v"].Value, StringComparer.OrdinalIgnoreCase)).ToList();
        var u = users.FirstOrDefault(d => d.GetValueOrDefault("MostRecent") == "1") ?? (users.Count == 1 ? users[0] : null);
        return u != null && u.GetValueOrDefault("WantsOfflineMode") == "1";
    }
}
