using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Online;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>
/// The launch wiring of the one-character flow in one place, UI-free, so the Godot launcher's call site is a few lines
/// (round 4; docs/round4-results.md, "Call site"). It registers, in this order, after whatever the launcher already has
/// (<see cref="PendingLoadoutStep"/>):
///  0. with mods, <see cref="ModMountWiring.Step"/> (mount for the session; start-up recovery runs in <see cref="Install"/>);
///  1. <see cref="OfflineGuardStep"/> (offline-guard.md): judges the starter that will really run and Steam's real state;
///  2. <see cref="OnlineGuardStep"/>, fed from the guard's decision (offline-guard.md 5c; one-character.md section 9);
///  3. <see cref="SaveWriteStep"/> in the one-character mode, with Core's slot provisioners (<see cref="CoreSlotProvisioner"/>);
/// and sets <c>GameLauncher.StarterOverride</c> to the guard's (the checked start is the start that runs, and a retail start
/// of a launcher-written character is checked again right before it). The boot DLL gets
/// <see cref="BootSettingsFor"/>: <c>AutoBootSettings.DefaultFor(game) with { OfflineConfirmed = guard.OfflineConfirmedFor(game) }</c>
/// (offline-guard.md 5d), through <see cref="UseBooter"/>.
/// </summary>
public sealed class LauncherWiring
{
    LauncherWiring(OfflineGuardStep guard, OneCharacterService oneCharacter, SaveWriteStep saveWrite, ReadBackStep readBack, ModMountWiring? mods,
        IReadOnlyList<string> recovered)
    {
        Guard = guard;
        OneCharacter = oneCharacter;
        SaveWrite = saveWrite;
        ReadBack = readBack;
        Mods = mods;
        Recovered = recovered;
    }

    /// <summary>The mod mount (null when <see cref="Install"/> got none): its <see cref="ModMountWiring.Step"/> is registered
    /// before the guard and the save write; pass <see cref="PostExitSteps"/> and use <see cref="RunAfterExitAsync"/> after a launch.</summary>
    public ModMountWiring? Mods { get; }

    /// <summary>What the start-up recovery of leftover mounts did (one line per game that had something to undo).</summary>
    public IReadOnlyList<string> Recovered { get; }

    /// <summary>The post-exit steps of a launch: Collection = the unmount (when mods are wired), then the read-back.</summary>
    public IReadOnlyList<IPostExitStep> PostExitSteps(LaunchRequest request) =>
        request.Mode == Launch.Classic.PlayMode.Classic ? [] : Mods is { } m ? [m.UnmountStep, ReadBack] : [ReadBack];

    /// <summary>
    /// After <see cref="GameLauncher.LaunchAsync"/>: waits for the game to exit and runs <see cref="PostExitSteps"/> plus
    /// <paramref name="extra"/> (e.g. the Classic switch back); with mods wired, the game is recovered afterwards in every
    /// case (a game never seen, a launch that did not start).
    /// </summary>
    public Task<IReadOnlyList<string>> RunAfterExitAsync(LaunchRequest request, LaunchOutcome outcome, DateTime launchedUtc,
        IEnumerable<IPostExitStep>? extra = null, CancellationToken cancel = default)
    {
        var steps = PostExitSteps(request).Concat(extra ?? []).ToList();
        return Mods is { } m
            ? m.RunAfterExitAsync(request, outcome, steps, launchedUtc, cancel)
            : PostExit.RunAfterExitAsync(request, outcome, steps, launchedUtc, cancel);
    }

    public OfflineGuardStep Guard { get; }
    public OneCharacterService OneCharacter { get; }
    /// <summary>The save write step (its LastReport has the detail, and <see cref="SaveWriteReport.ProvisionQuestion"/>).</summary>
    public SaveWriteStep SaveWrite { get; }
    /// <summary>The read-back after the game exits: pass it to <see cref="PostExit.RunAfterExitAsync"/>.</summary>
    public ReadBackStep ReadBack { get; }

    /// <summary>
    /// Wires <paramref name="launcher"/> for the one-character flow.
    /// </summary>
    /// <param name="steam">The Steam probe, e.g. <c>() =&gt; SteamOnlineState.Probe(settings.SteamRoot)</c>.</param>
    /// <param name="offServer">The co-op / private-server start (null: retail only). <see cref="OffServerStarterFrom"/> builds it
    /// from the Multiplayer hub; any off-server start must come back as <see cref="IOffServerStarter"/>.</param>
    /// <param name="mods">The mod mount ("mount for the session", docs/research/mod-mount.md). When given, leftover mounts of
    /// a crash are recovered now (start-up), and its <see cref="ModMountWiring.Step"/> is registered first, before the guard
    /// and the save write, so a refused mount writes nothing; it checks the mount again right before the start, so a step
    /// registered after it (the difficulty writer) may still edit the sources. The <see cref="Launch.Classic.PlayModeStep"/>
    /// (registered before this) must get the same <paramref name="mods"/>, so a Classic launch recovers first.</param>
    public static LauncherWiring Install(GameLauncher launcher, OneCharacterService oneCharacter, Func<SteamOnlineState> steam,
        Func<Game, CancellationToken, Task<IGameStarter?>>? offServer = null, ModMountWiring? mods = null)
    {
        IReadOnlyList<string> recovered = mods?.RecoverAll() ?? [];
        if (mods != null) launcher.AddStep(mods.Step);
        var guard = new OfflineGuardStep(steam, WrittenOrModded(OfflineGuardStep.LauncherWrittenFrom(oneCharacter.Store), mods), offServer);
        launcher.AddStep(guard);
        var write = oneCharacter.AddLaunchSteps(launcher, route: g => RouteOf(guard.LastResult(g)), offlineConfirmed: guard.OfflineConfirmedFor);
        launcher.StarterOverride = guard.StarterOverride;
        return new LauncherWiring(guard, oneCharacter, write, oneCharacter.ReadStep(), mods, recovered);
    }

    /// <summary>
    /// The guard's "launcher-written" question, widened for the session mount (round 5): with mods wired, every Collection
    /// launch counts, because the mod is mounted for it (DSR: GearPort's params, DS2: Echoes' loader, DS3: me3's packages).
    /// So a Collection launch never starts on FromSoftware's servers even without a character, a loadout or a sync record.
    /// Classic launches keep the plain rule (their folder is checked clean before the start).
    /// </summary>
    public static Func<LaunchRequest, string?> WrittenOrModded(Func<LaunchRequest, string?> written, ModMountWiring? mods) =>
        mods == null ? written : request =>
        {
            if (request.Mode == Launch.Classic.PlayMode.Collection)
                return written(request) is { } why ? why : $"the Collection's mod for {GameInfo.Of(request.Game).Short} is mounted for this launch";
            return written(request);
        };

    /// <summary>The one-character steps' route from the guard's decision: only a start the guard saw as off-server counts as one.</summary>
    public static LaunchRoute RouteOf(OfflineGuardResult? r) => r?.Basis switch
    {
        OfflineBasis.SeamlessCoop => LaunchRoute.SeamlessCoop,
        OfflineBasis.PrivateServer => LaunchRoute.PrivateServer,
        _ => LaunchRoute.Retail,
    };

    /// <summary>
    /// The co-op / private-server starter from the Multiplayer hub (<c>hub.ModeFor</c>, <c>hub.PrepareLaunchAsync</c>),
    /// offline-guard.md 5a: Offline mode is a retail start (null); a mode whose start cannot be prepared is a retail start
    /// too (and guarded); a mode this code does not know is an unmarked starter, which the guard treats as retail.
    /// </summary>
    public static Func<Game, CancellationToken, Task<IGameStarter?>> OffServerStarterFrom(Func<Game, OnlineMode> modeFor,
        Func<Game, CancellationToken, Task<Func<Process>?>> prepare) => async (game, ct) =>
    {
        var mode = modeFor(game);
        if (mode == OnlineMode.Offline) return null;
        var start = await prepare(game, ct).ConfigureAwait(false);
        if (start == null) return null;
        return mode switch
        {
            OnlineMode.SeamlessCoop => new OffServerStarter(OffServerRoute.SeamlessCoop, "Seamless Co-op launch", () => start()),
            OnlineMode.PrivateServer => new OffServerStarter(OffServerRoute.PrivateServer, "private server launch", () => start()),
            _ => new PlainStarter($"{mode} launch", () => start()),
        };
    };

    /// <summary>The boot DLL's settings for this launch: <c>OfflineConfirmed</c> only from a fresh confirmed guard decision.</summary>
    public AutoBootSettings BootSettingsFor(Game game) => AutoBootSettings.DefaultFor(game) with { OfflineConfirmed = Guard.OfflineConfirmedFor(game) };

    /// <summary>
    /// Sets <c>launcher.Booter</c> so the boot function gets <see cref="BootSettingsFor"/> of the game being started, e.g.
    /// <c>(game, start, boot, ct) =&gt; booter.BootAsync(game, start, boot, ct)</c>. The settings are taken when the start
    /// happens, after the guard's last check (StarterOverride runs before the Booter).
    /// </summary>
    public void UseBooter(GameLauncher launcher, Func<Game, Func<Process?>, AutoBootSettings, CancellationToken, Task<string>> boot) =>
        launcher.Booter = (game, start, ct) => boot(game, start, BootSettingsFor(game), ct);
}

/// <summary>A starter from a plain start function (no route mark: the guard treats it as retail).</summary>
public sealed class PlainStarter(string description, Func<Process?> start) : IGameStarter
{
    public string Describe(Game game) => description;
    public Process? Start(Game game) => start();
}
