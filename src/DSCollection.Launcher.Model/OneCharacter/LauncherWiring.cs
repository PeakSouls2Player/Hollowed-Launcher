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
    LauncherWiring(OfflineGuardStep guard, OneCharacterService oneCharacter, SaveWriteStep saveWrite, ReadBackStep readBack)
    {
        Guard = guard;
        OneCharacter = oneCharacter;
        SaveWrite = saveWrite;
        ReadBack = readBack;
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
    public static LauncherWiring Install(GameLauncher launcher, OneCharacterService oneCharacter, Func<SteamOnlineState> steam,
        Func<Game, CancellationToken, Task<IGameStarter?>>? offServer = null)
    {
        var guard = new OfflineGuardStep(steam, OfflineGuardStep.LauncherWrittenFrom(oneCharacter.Store), offServer);
        launcher.AddStep(guard);
        var write = oneCharacter.AddLaunchSteps(launcher, route: g => RouteOf(guard.LastResult(g)), offlineConfirmed: guard.OfflineConfirmedFor);
        launcher.StarterOverride = guard.StarterOverride;
        return new LauncherWiring(guard, oneCharacter, write, oneCharacter.ReadStep());
    }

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
