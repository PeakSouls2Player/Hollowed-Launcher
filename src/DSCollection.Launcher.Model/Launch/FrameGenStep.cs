using System.Text.Json;
using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>Which games get NVIDIA Smooth Motion on a Collection boot, in %LocalAppData%\DSCollection\framegen.json (keys dsr, ds2, ds3). All off by default.</summary>
public sealed class FrameGenSettings
{
    public Dictionary<string, bool> Games { get; set; } = new() { ["dsr"] = false, ["ds2"] = false, ["ds3"] = false };

    public static string DefaultPath => Path.Combine(LauncherSettings.DefaultDirectory, "framegen.json");

    public bool IsOn(Game game) => Games.TryGetValue(GameNames.Arg(game), out bool on) && on;

    public void Set(Game game, bool on) => Games[GameNames.Arg(game)] = on;

    public static FrameGenSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            var games = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(path)) : null;
            var s = new FrameGenSettings();
            foreach (var (k, v) in games ?? []) s.Games[k.ToLowerInvariant()] = v;
            return s;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return new FrameGenSettings(); }
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(Games, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>
/// Before a Collection boot: NVIDIA Smooth Motion on in the game's driver profile when <see cref="FrameGenSettings"/> has
/// the game on (<see cref="FrameGen.ApplyForBoot"/>); after it exits, the profile's previous values back. Never aborts a
/// launch: without an NVIDIA driver the game starts as it would have. Classic launches never run it.
/// </summary>
public sealed class FrameGenStep(Func<FrameGenSettings>? settings = null) : IPreLaunchStep, IPostExitStep
{
    readonly Func<FrameGenSettings> _settings = settings ?? (() => FrameGenSettings.Load());
    FrameGen.Token? _token;

    public string Name => "Frame generation";

    /// <summary>For launcher startup: values a session that never reached its post-exit step left in the driver go back.</summary>
    public static string RecoverAtStartup() => FrameGen.RestoreLeftovers();

    Task<StepResult> IPreLaunchStep.RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            _token = FrameGen.ApplyForBoot(request.Game, _settings().IsOn(request.Game));
            return StepResult.Done($"Smooth Motion {_token.Message}");
        }, cancel);

    Task<StepResult> IPostExitStep.RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            var token = Interlocked.Exchange(ref _token, null);
            return StepResult.Done($"Smooth Motion: {token?.Restore() ?? "nothing to restore"}");
        }, cancel);
}
