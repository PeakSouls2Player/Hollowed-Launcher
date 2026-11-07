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
///  0b. with frame gen, <see cref="FrameGenLaunchStep"/> around the frame-gen thread's <see cref="FrameGenStep"/> (round 6):
///     Collection only, never fails a boot; its start-up restore (<see cref="FrameGenStep.RecoverAtStartup"/>) starts in
///     <see cref="Install"/> next to the mount recovery, and its restore runs after the unmount (<see cref="PostExitSteps"/>);
///  1. <see cref="OfflineGuardStep"/> (offline-guard.md): judges the starter that will really run and Steam's real state;
///  2. <see cref="OnlineGuardStep"/>, fed from the guard's decision (offline-guard.md 5c; one-character.md section 9);
///  3. <see cref="SaveWriteStep"/> in the one-character mode, with Core's slot provisioners (<see cref="CoreSlotProvisioner"/>),
///     which answer the first DSR / DS2 copy's "starting point" question themselves when the player's own save holds exactly
///     one fresh character (round 6, <see cref="CoreSlotProvisioner.AutoConfirm"/>; off with <c>autoConfirmTemplates: TemplateAutoConfirm.Off</c>);
/// and sets <c>GameLauncher.StarterOverride</c> to the guard's (the checked start is the start that runs, and a retail start
/// of a launcher-written character is checked again right before it). The boot DLL gets
/// <see cref="BootSettingsFor"/>: <c>AutoBootSettings.DefaultFor(game) with { OfflineConfirmed = guard.OfflineConfirmedFor(game) }</c>
/// (offline-guard.md 5d), through <see cref="UseBooter"/>.
/// </summary>
public sealed class LauncherWiring
{
    LauncherWiring(OfflineGuardStep guard, OneCharacterService oneCharacter, SaveWriteStep saveWrite, ReadBackStep readBack, ModMountWiring? mods,
        IReadOnlyList<string> recovered, FrameGenLaunchStep? frameGen, Task<string>? frameGenRecovery)
    {
        Guard = guard;
        OneCharacter = oneCharacter;
        SaveWrite = saveWrite;
        ReadBack = readBack;
        Mods = mods;
        Recovered = recovered;
        FrameGen = frameGen;
        FrameGenRecovery = frameGenRecovery;
    }

    /// <summary>The frame-gen step as registered (null when <see cref="Install"/> got none).</summary>
    public FrameGenLaunchStep? FrameGen { get; }

    /// <summary>The start-up restore of a session's leftover Smooth Motion values (<see cref="FrameGenStep.RecoverAtStartup"/>),
    /// started by <see cref="Install"/> in the background (it may wait for the elevated task); its line, e.g. "nothing to
    /// restore". Never faults. The first frame-gen launch waits for it. Null without frame gen.</summary>
    public Task<string>? FrameGenRecovery { get; }

    /// <summary>The mod mount (null when <see cref="Install"/> got none): its <see cref="ModMountWiring.Step"/> is registered
    /// before the guard and the save write; pass <see cref="PostExitSteps"/> and use <see cref="RunAfterExitAsync"/> after a launch.</summary>
    public ModMountWiring? Mods { get; }

    /// <summary>What the start-up recovery of leftover mounts did (one line per game that had something to undo).</summary>
    public IReadOnlyList<string> Recovered { get; }

    GameLauncher? _launcher;

    /// <summary>The post-exit steps of a launch: Collection = the unmount (when mods are wired), the frame-gen restore (when
    /// frame gen is wired), the read-back, then (when the launcher has a <see cref="TravelBackupStep"/>) the "After playing"
    /// backup (<see cref="AfterPlayBackupStep"/>). Classic: none.</summary>
    public IReadOnlyList<IPostExitStep> PostExitSteps(LaunchRequest request)
    {
        if (request.Mode == Launch.Classic.PlayMode.Classic) return [];
        var steps = new List<IPostExitStep>(3);
        if (Mods is { } m) steps.Add(m.UnmountStep);
        if (FrameGen is { } f) steps.Add(f);
        steps.Add(ReadBack);
        // The launcher's own pre-launch backups (TravelBackupStep) also make the "After playing" restore point.
        if (_launcher?.Steps.OfType<TravelBackupStep>().FirstOrDefault() is { } backups) steps.Add(new AfterPlayBackupStep(backups));
        return steps;
    }

    /// <summary>
    /// After <see cref="GameLauncher.LaunchAsync"/>: waits for the game to exit and runs <see cref="PostExitSteps"/> plus
    /// <paramref name="extra"/> (e.g. the Classic switch back); with mods wired, the game is recovered afterwards in every
    /// case (a game never seen, a launch that did not start), and so are frame gen's values (unless a newer launch applied
    /// them meanwhile). <paramref name="findTimeout"/>: how long the game's process is looked for (default 3 minutes).
    /// </summary>
    public async Task<IReadOnlyList<string>> RunAfterExitAsync(LaunchRequest request, LaunchOutcome outcome, DateTime launchedUtc,
        IEnumerable<IPostExitStep>? extra = null, CancellationToken cancel = default, TimeSpan? findTimeout = null)
    {
        var steps = PostExitSteps(request).Concat(extra ?? []).ToList();
        long? session = FrameGen?.Session;
        var log = new List<string>();
        try
        {
            log.AddRange(Mods is { } m
                ? await m.RunAfterExitAsync(request, outcome, steps, launchedUtc, cancel, findTimeout).ConfigureAwait(false)
                : await PostExit.RunAfterExitAsync(request, outcome, steps, launchedUtc, cancel, findTimeout).ConfigureAwait(false));
        }
        finally
        {
            // The game was never seen (or did not start): the steps did not run, so the values go back now.
            if (FrameGen is { } f && request.Mode == Launch.Classic.PlayMode.Collection && f.Session == session
                && await f.RestoreLeftoverAsync(request).ConfigureAwait(false) is { } line)
                log.Add($"{f.Name}: {line}");
        }
        return log;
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
    /// <param name="frameGen">NVIDIA Smooth Motion for a Collection boot (the frame-gen thread's step; null: none). Registered
    /// right after the mount step, wrapped in <see cref="FrameGenLaunchStep"/> so it never fails a boot and is undone when the
    /// launch does not start; its restore is in <see cref="PostExitSteps"/> after the unmount. Do not also register it or
    /// pass it as an extra post-exit step.</param>
    /// <param name="recoverFrameGen">The start-up restore (null: <see cref="FrameGenStep.RecoverAtStartup"/>), started here in
    /// the background when <paramref name="frameGen"/> is given (<see cref="FrameGenRecovery"/>). Tests pass their own, so
    /// nothing reads the real %LocalAppData%.</param>
    /// <param name="autoConfirmTemplates">Round 6: whether Core's provisioner answers the first DSR / DS2 copy's "starting
    /// point" question itself for the player's own save of that game (<see cref="OwnSaveOf"/>): default
    /// <see cref="TemplateAutoConfirm.OnlyFreshCharacter"/> (exactly one fresh character in it); <see cref="TemplateAutoConfirm.Off"/>
    /// asks as before; <see cref="TemplateAutoConfirm.YoungestFreshCharacter"/> also takes the youngest of several.</param>
    /// <param name="recoverAtStartup">false: the start-up recoveries (leftover mounts, frame gen) do not run. A screenshot or
    /// scripted-input run passes false: it runs beside the player's own launcher and games, and must not unmount a game that
    /// another launcher started.</param>
    public static LauncherWiring Install(GameLauncher launcher, OneCharacterService oneCharacter, Func<SteamOnlineState> steam,
        Func<Game, CancellationToken, Task<IGameStarter?>>? offServer = null, ModMountWiring? mods = null,
        FrameGenStep? frameGen = null, Func<string>? recoverFrameGen = null, TemplateAutoConfirm autoConfirmTemplates = TemplateAutoConfirm.OnlyFreshCharacter,
        bool recoverAtStartup = true)
    {
        IReadOnlyList<string> recovered = recoverAtStartup ? mods?.RecoverAll() ?? [] : [];
        Task<string>? frameGenRecovery = null;
        FrameGenLaunchStep? fg = null;
        if (frameGen != null)
        {
            var recover = !recoverAtStartup ? () => "start-up restore skipped (screenshot or scripted run)"
                : recoverFrameGen ?? FrameGenStep.RecoverAtStartup;
            frameGenRecovery = Task.Run(() =>
            {
                try { return recover(); }
                catch (Exception ex) { return $"the start-up restore failed ({ex.GetType().Name}: {ex.Message}); it is tried again at the next start"; }
            });
            fg = new FrameGenLaunchStep(frameGen, frameGenRecovery);
        }
        if (mods != null) launcher.AddStep(mods.Step);
        if (fg != null) launcher.AddStep(fg);
        if (oneCharacter.Provisioner is CoreSlotProvisioner core)
        {
            core.AutoConfirmChoice = autoConfirmTemplates;
            core.AutoConfirm = autoConfirmTemplates == TemplateAutoConfirm.Off ? null : core.AutoConfirm ?? OwnSaveOf(oneCharacter);
        }
        var guard = new OfflineGuardStep(steam, WrittenOrModded(OfflineGuardStep.LauncherWrittenFrom(oneCharacter.Store), mods), offServer);
        launcher.AddStep(guard);
        var write = oneCharacter.AddLaunchSteps(launcher, route: g => RouteOf(guard.LastResult(g)), offlineConfirmed: guard.OfflineConfirmedFor);
        launcher.StarterOverride = guard.StarterOverride;
        return new LauncherWiring(guard, oneCharacter, write, oneCharacter.ReadStep(), mods, recovered, fg, frameGenRecovery) { _launcher = launcher };
    }

    /// <summary>
    /// "The player's own save of that game" for the template auto-confirm: the save the launcher itself resolves for the
    /// game (<see cref="OneCharacterService.SaveFor"/>: the sync record's, else the one found in the game's save folders,
    /// the save <c>dsc character template --accept</c> reads when no --save is given). A save named only by the launch
    /// request (another file) is not taken: the question is asked.
    /// </summary>
    public static Func<Game, string, bool> OwnSaveOf(OneCharacterService oneCharacter) => (game, savePath) =>
        oneCharacter.SaveFor(game) is { } own && SaveWriteStep.SamePath(own, savePath);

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

    /// <summary>
    /// The boot DLL's settings for this launch: <c>OfflineConfirmed</c> only from a fresh confirmed guard decision; the
    /// server block always required, refusing everything for a retail start and FromSoftware's names for Seamless Co-op and
    /// the private server (which carry their own traffic).
    /// </summary>
    public AutoBootSettings BootSettingsFor(Game game) => AutoBootSettings.DefaultFor(game) with
    {
        OfflineConfirmed = Guard.OfflineConfirmedFor(game),
        RequireServerBlock = true,
        ServerBlock = RouteOf(Guard.LastResult(game)) == LaunchRoute.Retail ? ServerBlockMode.All : ServerBlockMode.FromSoftware,
    };

    /// <summary>
    /// Sets <c>launcher.Booter</c> so the boot function gets <see cref="BootSettingsFor"/> of the game being started, e.g.
    /// <c>(game, start, boot, ct) =&gt; booter.BootAsync(game, start, boot, ct)</c>. The settings are taken when the start
    /// happens, after the guard's last check (StarterOverride runs before the Booter).
    /// <paramref name="blocksServers"/>: the boot function always hands the settings to <c>GameBooter</c>, which proves the
    /// in-game server block or closes the game. Then the guard no longer needs Steam offline for a Collection start
    /// (<see cref="OfflineGuardStep.ServerBlock"/>). A boot function that may start the game without it must pass false.
    /// </summary>
    public void UseBooter(GameLauncher launcher, Func<Game, Func<Process?>, AutoBootSettings, CancellationToken, Task<string>> boot,
        bool blocksServers = false)
    {
        launcher.Booter = (game, start, ct) => boot(game, start, BootSettingsFor(game), ct);
        Guard.ServerBlock = blocksServers ? _ => true : null;
    }
}

/// <summary>
/// The frame-gen thread's <see cref="FrameGenStep"/> as <see cref="LauncherWiring"/> registers it (round 6): Collection
/// launches only; never fails a boot (a refusal or an exception of the step becomes a Done line, "booting without it");
/// waits (at most <see cref="StartupWait"/>) for the start-up restore so the two never talk to the elevated task at the same
/// time; restores the values when the launch does not start (<see cref="ILaunchAbortStep"/>), and as a post-exit step.
/// Every call of the wrapped step goes through one gate, so the elevated task (one request file, FrameGenTask.Request) is
/// never asked two things at once (verified round 6: a post-exit restore and the next launch's apply overlapped). The
/// wrapped step keeps the applied values per game (driver profiles are per exe, f108979), so on travel the first game's
/// late post-exit restores only its own game; this step adds that a late post-exit or recovery of an older launch of the
/// SAME game never restores a newer launch's values.
/// </summary>
public sealed class FrameGenLaunchStep : IPreLaunchStep, IPostExitStep, ILaunchAbortStep
{
    readonly Task? _startup;
    readonly SemaphoreSlim _gate = new(1, 1);
    // The pre-launch run (session) of each request object, so a post-exit of an older request of the same game is known.
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<LaunchRequest, System.Runtime.CompilerServices.StrongBox<long>> _sessionOf = new();
    long _session;
    // Per game, the session whose values the wrapped step may hold applied (under _gate).
    readonly Dictionary<Game, long> _onSession = [];

    internal FrameGenLaunchStep(FrameGenStep inner, Task? startupRecovery)
    {
        Inner = inner;
        _startup = startupRecovery;
    }

    /// <summary>The wrapped step (the frame-gen thread's).</summary>
    public FrameGenStep Inner { get; }

    /// <summary>How long a launch waits for the start-up restore before it boots without frame gen (default 6 s: the task's 5 s and a margin).</summary>
    public TimeSpan StartupWait { get; init; } = TimeSpan.FromSeconds(6);

    public string Name => Inner.Name;

    /// <summary>Counts the pre-launch runs, so a late post-exit recovery never restores a newer launch's values.</summary>
    public long Session => Interlocked.Read(ref _session);

    public bool RunsIn(Launch.Classic.PlayMode mode) => mode == Launch.Classic.PlayMode.Collection;

    async Task<StepResult> IPreLaunchStep.RunAsync(LaunchRequest request, CancellationToken cancel)
    {
        if (request.Mode != Launch.Classic.PlayMode.Collection) return StepResult.Done("Classic: no frame generation");
        long session = Interlocked.Increment(ref _session);
        _sessionOf.AddOrUpdate(request, new System.Runtime.CompilerServices.StrongBox<long>(session));
        if (_startup is { IsCompleted: false } startup)
        {
            try { await startup.WaitAsync(StartupWait, cancel).ConfigureAwait(false); }
            catch (TimeoutException) { return StepResult.Done("Smooth Motion not applied: the start-up restore is still running; booting without it"); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // From here this game's values on (if any) are this launch's; a same-game launch takes over the earlier one's.
            _onSession[request.Game] = session;
            StepResult r;
            try
            {
                r = await ((IPreLaunchStep)Inner).RunAsync(request, cancel).ConfigureAwait(false);
                if (!r.Ok) r = StepResult.Done($"{r.Message} (booting without frame generation)");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception ex) { r = StepResult.Done($"Smooth Motion not applied ({ex.GetType().Name}: {ex.Message}); booting without it"); }
            return r;
        }
        finally { _gate.Release(); }
    }

    Task<StepResult> IPostExitStep.RunAsync(LaunchRequest request, CancellationToken cancel) => RestoreForAsync(request, cancel);

    async Task<string?> ILaunchAbortStep.OnLaunchAbortedAsync(LaunchRequest request, CancellationToken cancel) =>
        await RestoreLeftoverAsync(request).ConfigureAwait(false);

    /// <summary>Puts back values this step applied for <paramref name="request"/>'s launch and has not restored yet; null
    /// when there were none (or they belong to a newer launch). Never throws.</summary>
    public async Task<string?> RestoreLeftoverAsync(LaunchRequest request)
    {
        StepResult r;
        try { r = await RestoreForAsync(request, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { return $"Smooth Motion: the restore failed ({ex.GetType().Name}: {ex.Message}); restored at the next launcher start"; }
        return r.Message.EndsWith("nothing to restore", StringComparison.Ordinal) ? null : r.Message;
    }

    async Task<StepResult> RestoreForAsync(LaunchRequest request, CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (_onSession.TryGetValue(request.Game, out long on) && _sessionOf.TryGetValue(request, out var s) && s.Value != on)
                return StepResult.Done($"Smooth Motion: a newer {GameInfo.Of(request.Game).Short} launch has its values on (restored after its game exits); nothing to restore");
            var r = await RestoreInnerAsync(request, cancel).ConfigureAwait(false);
            _onSession.Remove(request.Game);
            return r;
        }
        finally { _gate.Release(); }
    }

    /// <summary>The wrapped step's restore of the game it applied (the caller holds the gate).</summary>
    async Task<StepResult> RestoreInnerAsync(LaunchRequest request, CancellationToken cancel)
    {
        try { return await ((IPostExitStep)Inner).RunAsync(request, cancel).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (Exception ex) { return StepResult.Done($"Smooth Motion: the restore failed ({ex.GetType().Name}: {ex.Message}); restored at the next launcher start"); }
    }
}

/// <summary>A starter from a plain start function (no route mark: the guard treats it as retail).</summary>
public sealed class PlainStarter(string description, Func<Process?> start) : IGameStarter
{
    public string Describe(Game game) => description;
    public Process? Start(Game game) => start();
}
