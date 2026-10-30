using System.Diagnostics;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>A way of starting a game that never signs in to FromSoftware's servers.</summary>
public enum OffServerRoute
{
    /// <summary>Seamless Co-op (Core/Online SeamlessCoopSession): its own Steam lobbies and its own save file.</summary>
    SeamlessCoop,
    /// <summary>The Collection's ds3os private server (Core/Online Ds3osLauncher): the game is redirected to it.</summary>
    PrivateServer,
}

/// <summary>
/// Marks a starter that never reaches FromSoftware's servers. Only a starter of this type lets
/// <see cref="OfflineGuardStep"/> pass a launcher-written character without Steam offline; every other starter,
/// including the default Steam start and a "Launch program" set in Settings, counts as retail (online).
/// </summary>
public interface IOffServerStarter : IGameStarter
{
    OffServerRoute Route { get; }
}

/// <summary>The starter the launcher's StarterOverride returns for a Seamless Co-op or private-server start.</summary>
public sealed class OffServerStarter(OffServerRoute route, string description, Func<Process?> start) : IOffServerStarter
{
    public OffServerRoute Route => route;
    public string Describe(Game game) => description;
    public Process? Start(Game game) => start();
}

/// <summary>Why a run counts as not touching FromSoftware's servers.</summary>
public enum OfflineBasis
{
    /// <summary>Not confirmed: Steam is online, or its state is unknown.</summary>
    None,
    SteamOffline,
    SeamlessCoop,
    PrivateServer,
    /// <summary>
    /// The boot puts dscboot.dll's in-game server block in and proves it before the game plays, or closes the game
    /// (GameBooter, AutoBootSettings.RequireServerBlock): FromSoftware's servers cannot be reached whatever Steam's state.
    /// </summary>
    ServerBlock,
}

/// <summary>What <see cref="OfflineGuardStep"/> decided for one launch.</summary>
public sealed record OfflineGuardResult(
    Game Game,
    bool OfflineConfirmed,
    OfflineBasis Basis,
    string? LauncherWritten,
    bool Allowed,
    string Message,
    SteamOnlineState? Steam,
    DateTime CheckedUtc);

/// <summary>
/// Michael's rule (2026-10-30): a character the launcher wrote never goes onto FromSoftware's servers. This step refuses
/// the launch of a launcher-written character unless the run is known not to touch them:
/// <list type="bullet">
/// <item>the starter is an <see cref="IOffServerStarter"/> (Seamless Co-op or the private server), or</item>
/// <item>Steam is in offline mode (<see cref="SteamOnlineState"/>: running client, signed-in user, WantsOfflineMode 1).</item>
/// </list>
/// Anything unknown counts as online (fail closed). Register it before the save write, so a refused launch writes nothing.
///
/// The step resolves the starter itself (the launcher only asks for it after the steps ran), keeps it, and hands that same
/// starter back through <see cref="StarterOverride"/>, which must be what <c>GameLauncher.StarterOverride</c> is set to:
/// the starter that was checked is the one that starts the game, and a private-server admission is asked for once. That
/// override also checks a retail start again right before it (the save write may have run since, and Steam may have gone
/// online), so a launcher-written character never starts online even when this step saw the state before the write.
/// <see cref="OfflineConfirmedFor"/> gives the boot DLL's <c>AutoBootSettings.OfflineConfirmed</c>.
/// Call sites: docs/research/offline-guard.md.
///
/// It runs in Classic too (audit, round 7): Classic's first DSR / DS2 save is a copy of the Collection's, so it can still
/// hold the launcher-written slot. A Classic start is always retail (steam://, no override is asked), and
/// <see cref="LauncherWrittenFrom"/> answers for Classic only when the save in place still holds that slot, so a Classic
/// save without it starts online as usual.
/// </summary>
public sealed class OfflineGuardStep : IPreLaunchStep
{
    readonly Func<SteamOnlineState> _steam;
    readonly Func<LaunchRequest, string?> _launcherWritten;
    readonly Func<Game, CancellationToken, Task<IGameStarter?>>? _inner;
    readonly object _lock = new();
    readonly Dictionary<Game, OfflineGuardResult> _results = new();
    readonly Dictionary<Game, (IGameStarter? Starter, DateTime At)> _resolved = new();

    /// <param name="steam">The Steam probe, e.g. <c>() =&gt; SteamOnlineState.Probe(settings.SteamRoot)</c>.</param>
    /// <param name="launcherWritten">Why this launch carries a launcher-written character (null: it does not). Throwing counts as written.
    /// <see cref="LauncherWrittenFrom"/> is the usual one.</param>
    /// <param name="starterOverride">The launcher's own co-op / private-server override (null: always the default Steam start).
    /// Off-server starts must come back as <see cref="IOffServerStarter"/>.</param>
    public OfflineGuardStep(Func<SteamOnlineState> steam, Func<LaunchRequest, string?> launcherWritten,
        Func<Game, CancellationToken, Task<IGameStarter?>>? starterOverride = null)
    {
        _steam = steam;
        _launcherWritten = launcherWritten;
        _inner = starterOverride;
    }

    public string Name => "Offline guard";

    /// <summary>Both modes: a Classic launch is checked too (its save may be a copy holding the launcher-written slot).</summary>
    public bool RunsIn(PlayMode mode) => true;

    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>
    /// Whether a retail (Collection) start of this game goes through the boot with the in-game server block required: then
    /// the game is closed unless the block is proven, so Steam's state no longer matters (Michael, 2026-10-30: Steam only
    /// checks the files). Null or false: Steam must be offline, as before. Set by <c>LauncherWiring.UseBooter</c>.
    /// </summary>
    public Func<Game, bool>? ServerBlock { get; set; }

    bool Blocks(Game game)
    {
        try { return ServerBlock?.Invoke(game) == true; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }

    const string BlockedMessage = "the boot blocks FromSoftware's servers inside the game and closes it unless the block is confirmed";

    /// <summary>How long a decision is good for the boot DLL and for the kept starter. Older ones count as not offline.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>The last decision for a game (also when it is stale).</summary>
    public OfflineGuardResult? LastResult(Game game)
    {
        lock (_lock) return _results.GetValueOrDefault(game);
    }

    public async Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel)
    {
        var game = request.Game;
        string name = GameInfo.Of(game).Name;
        bool classic = request.Mode == PlayMode.Classic;
        lock (_lock) { _results.Remove(game); _resolved.Remove(game); }

        string? written;
        try { written = _launcherWritten(request); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { written = $"it could not be checked whether the launcher wrote this character ({ex.Message})"; }

        // ---- the starter: an off-server one is enough on its own
        // Classic always starts through Steam (GameLauncher's SteamStarter): no co-op / private-server override is asked,
        // and nothing is kept for StarterOverride, which a Classic launch does not use.
        IGameStarter? starter = null;
        if (_inner != null && !classic)
        {
            try { starter = await _inner(game, cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Record(new OfflineGuardResult(game, false, OfflineBasis.None, written, false, ex.Message, null, UtcNow()));
                return StepResult.Abort($"the {name} online start could not be prepared: {ex.Message}");
            }
        }
        if (!classic) lock (_lock) _resolved[game] = (starter, UtcNow());
        if (starter is IOffServerStarter off)
        {
            var basis = off.Route == OffServerRoute.SeamlessCoop ? OfflineBasis.SeamlessCoop : OfflineBasis.PrivateServer;
            string via = off.Route == OffServerRoute.SeamlessCoop ? "Seamless Co-op" : "the private server";
            return Pass(new OfflineGuardResult(game, true, basis, written, true, $"starts through {via}: FromSoftware's servers are not used", null, UtcNow()));
        }

        // ---- a retail start through the boot with the server block: Steam's state does not matter
        if (!classic && Blocks(game))
            return Pass(new OfflineGuardResult(game, true, OfflineBasis.ServerBlock, written, true, BlockedMessage, null, UtcNow()));

        // ---- any other retail start (Classic, no boot DLL): Steam must be offline
        SteamOnlineState steam;
        try { steam = _steam(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { steam = SteamOnlineState.Failed($"{ex.GetType().Name}: {ex.Message}"); }
        if (steam.IsOffline)
            return Pass(new OfflineGuardResult(game, true, OfflineBasis.SteamOffline, written, true, $"{steam.Summary}: FromSoftware's servers cannot be reached", steam, UtcNow()));

        if (written == null)
            return Pass(new OfflineGuardResult(game, false, OfflineBasis.None, null, true,
                $"not confirmed offline ({steam.Summary}); fine, this save holds no launcher-written character", steam, UtcNow()));

        string msg = RefusalMessage(game, written, steam, classic);
        Record(new OfflineGuardResult(game, false, OfflineBasis.None, written, false, msg, steam, UtcNow()));
        lock (_lock) _resolved.Remove(game);
        return StepResult.Abort(msg);
    }

    StepResult Pass(OfflineGuardResult r)
    {
        Record(r);
        return StepResult.Done(r.Message);
    }

    void Record(OfflineGuardResult r)
    {
        lock (_lock) _results[r.Game] = r;
    }

    static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>
    /// Set <c>GameLauncher.StarterOverride</c> to this. It returns the starter this step resolved and checked for the launch
    /// (once); without a fresh one (the step did not run, or its decision is older than <see cref="MaxAge"/>) it asks the inner
    /// override. It refuses a start that is not off-server when the last decision relied on an off-server route: never a
    /// silent fall back to retail. And it checks a retail start again right before it, because the steps after this one ran in
    /// between: the save write may have just written the save (its sync record, character.json), and Steam may have gone
    /// online. A launcher-written character with Steam not offline throws, which makes <c>GameLauncher</c> refuse the start.
    /// </summary>
    public Func<Game, CancellationToken, Task<IGameStarter?>> StarterOverride => async (game, cancel) =>
    {
        IGameStarter? starter = null;
        bool kept = false;
        lock (_lock)
        {
            if (_resolved.Remove(game, out var k) && UtcNow() - k.At <= MaxAge)
                (starter, kept) = (k.Starter, true);
        }
        if (!kept && _inner != null) starter = await _inner(game, cancel).ConfigureAwait(false);
        if (starter is IOffServerStarter) return starter;

        var last = LastResult(game);
        string name = GameInfo.Of(game).Name;
        if (last is { Basis: OfflineBasis.SeamlessCoop or OfflineBasis.PrivateServer, LauncherWritten: not null })
            throw new InvalidOperationException(
                $"{name} was checked for {(last.Basis == OfflineBasis.SeamlessCoop ? "Seamless Co-op" : "the private server")}, " +
                "but that start is no longer available; a normal start would go onto FromSoftware's servers with a launcher-written character");

        // ---- a retail start: check again now, after the steps (a save write may have happened since the step ran)
        string? written;
        try { written = _launcherWritten(new LaunchRequest(game, null, null, null)); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { written = $"it could not be checked whether the launcher wrote this character ({ex.Message})"; }
        written ??= kept ? last?.LauncherWritten : null; // the step's own answer for this launch (e.g. its loadout)
        if (written == null) return starter;
        if (Blocks(game))
        {
            if (last is not { Basis: OfflineBasis.ServerBlock, LauncherWritten: not null })
                Record(new OfflineGuardResult(game, true, OfflineBasis.ServerBlock, written, true, BlockedMessage, null, UtcNow()));
            return starter;
        }

        SteamOnlineState steam;
        try { steam = _steam(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { steam = SteamOnlineState.Failed($"{ex.GetType().Name}: {ex.Message}"); }
        if (steam.IsOffline)
        {
            if (last is not { Basis: OfflineBasis.SteamOffline, LauncherWritten: not null })
                Record(new OfflineGuardResult(game, true, OfflineBasis.SteamOffline, written, true, $"{steam.Summary}: FromSoftware's servers cannot be reached", steam, UtcNow()));
            return starter;
        }
        string msg = RefusalMessage(game, written, steam) + (kept ? " (checked again right before the start)" : "");
        Record(new OfflineGuardResult(game, false, OfflineBasis.None, written, false, msg, steam, UtcNow()));
        throw new InvalidOperationException(msg);
    };

    static string RefusalMessage(Game game, string written, SteamOnlineState steam, bool classic = false) =>
        $"{GameInfo.Of(game).Name} would start on FromSoftware's servers with a launcher-written character ({written}). " +
        $"{Capital(steam.Summary)}. A modded character must never go online there (ban risk). " +
        $"{SteamOnlineState.HowToGoOffline} " +
        (classic
            ? "Or play Classic offline once and delete that character in the game's load menu; then Classic starts online as usual. "
            : $"Or set {GameInfo.Of(game).Short} to Seamless Co-op or Private server in the Online tab. ") +
        "The game was not started.";

    /// <summary>
    /// For the Booter: <c>AutoBootSettings.DefaultFor(game) with { OfflineConfirmed = guard.OfflineConfirmedFor(game) }</c>.
    /// True only for a fresh decision that confirmed offline; a Steam-offline decision is checked again now (Steam could
    /// have gone online since the step ran). Anything else is false.
    /// </summary>
    public bool OfflineConfirmedFor(Game game)
    {
        var r = LastResult(game);
        if (r is not { OfflineConfirmed: true } || UtcNow() - r.CheckedUtc > MaxAge) return false;
        if (r.Basis != OfflineBasis.SteamOffline) return true;
        try { return _steam().IsOffline; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }

    /// <summary>
    /// The usual "launcher-written" test: the launcher keeps a character (character.json: every launch writes it into the
    /// save), a loadout from the inventory screen is about to be written, or the launcher has written this game's save
    /// before (its sync record, also a broken one). Null when none of these holds.
    /// </summary>
    public static Func<LaunchRequest, string?> LauncherWrittenFrom(CharacterStore store) => request =>
    {
        string gs = GameInfo.Of(request.Game).Short;
        if (request.Mode == PlayMode.Classic) return ClassicWritten(store.Directory, request.Game);
        if (store.Exists) return "the launcher keeps your character and writes it into the save before the start";
        // No SavePath needed: the save write falls back to the sync record's save (and, one-character flow, a found save).
        if (request.Loadout != null) return $"a loadout from the inventory screen is written into the {gs} save first";
        string rec = SaveSyncRecord.PathFor(store.Directory, request.Game);
        if (File.Exists(rec))
        {
            var r = SaveSyncRecord.Load(store.Directory, request.Game);
            if (r == null) return $"the launcher's record of this {gs} save ({rec}) cannot be read, so it may have been written";
            if (r.WrittenSha256.Length > 0) return $"the launcher has written this {gs} save before";
        }
        return null;
    };

    /// <summary>
    /// Classic's "launcher-written" test: whether the save Classic plays still holds the slot the launcher wrote. Classic
    /// plays the game's own save file (DRAKS0005.sl2, DS2SOFS0000.sl2, DS30000.sl2), and its first copy is the Collection's
    /// (<see cref="ClassicFiles"/>, <c>ClassicSeed.CopyOfLive</c>), launcher-written slot included. So when the sync record's save
    /// is that file, the file in place (Classic's, once <see cref="PlayModeStep"/> switched it) is read, and the record's slot
    /// counts while it holds a character of the record's name. A record or save that cannot be read counts as written (fail
    /// closed). Null when the launcher never wrote this game's own save file, the save is gone, or the slot no longer holds
    /// that character (deleted in the game's load menu).
    /// </summary>
    public static string? ClassicWritten(string storeDirectory, Game game)
    {
        string gs = GameInfo.Of(game).Short;
        string rec = SaveSyncRecord.PathFor(storeDirectory, game);
        if (!File.Exists(rec)) return null;
        var r = SaveSyncRecord.Load(storeDirectory, game);
        if (r == null) return $"the launcher's record of the {gs} save ({rec}) cannot be read, so Classic's save may hold a launcher-written character";
        if (r.WrittenSha256.Length == 0 && r.Provisioned != true) return null;
        if (!string.Equals(Path.GetFileName(r.SavePath), SaveLocations.GameFileName(game), StringComparison.OrdinalIgnoreCase)) return null;
        if (!File.Exists(r.SavePath)) return null;
        CharacterSummary? slot;
        try { slot = CharacterIndex.Read(r.SavePath, game)[r.Slot]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or NotSupportedException or IndexOutOfRangeException)
        {
            return $"Classic's {gs} save {r.SavePath} could not be read ({ex.Message}), and the launcher once wrote slot {r.Slot} of it";
        }
        if (slot == null) return null;
        if (r.CharacterName.Length > 0 && !string.Equals(slot.Name, r.CharacterName, StringComparison.Ordinal)) return null;
        return $"Classic's {gs} save still holds the launcher-written copy '{slot.Name}' in slot {slot.MenuPosition}: " +
            "Classic's first save was a copy of the Collection's";
    }
}
