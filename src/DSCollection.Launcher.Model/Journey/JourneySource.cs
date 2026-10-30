using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Journey;

/// <summary>
/// Which character the journey follows in each world: the slot the launcher last wrote the one character into (its sync
/// record), otherwise the save and slot the launcher shows (settings, then the first character). Read-only.
/// </summary>
public static class JourneySource
{
    public static GameCharacter? Read(Game game, LauncherSettings settings, string? storeDirectory = null)
    {
        var record = SaveSyncRecord.Load(storeDirectory ?? LauncherSettings.DefaultDirectory, game);
        if (record != null && File.Exists(record.SavePath))
        {
            var synced = new CharacterLoader().Load(game, record.SavePath).Characters.FirstOrDefault(c => c.Character.Slot == record.Slot);
            if (synced != null) return synced.Character;
        }
        var save = SaveLocator.Pick(game, settings.For(game).SavePath, SaveLocator.Find(game));
        if (save == null) return null;
        var chars = new CharacterLoader().Load(game, save.Path).Characters;
        var slot = settings.For(game).Slot;
        return (chars.FirstOrDefault(c => c.Character.Slot == slot) ?? chars.FirstOrDefault())?.Character;
    }
}

/// <summary>
/// Pre-launch step, after <see cref="SaveWriteStep"/>: reads the save it just wrote and records it in the journey as a
/// sync (souls and levels the sync changed are not counted as earned; anything played outside the launcher since the
/// last read still is). Never aborts a launch: the journey is only a record.
/// </summary>
public sealed class JourneyBaselineStep(JourneyBook book, Func<Game, GameCharacter?> read) : IPreLaunchStep
{
    public string Name => "Journey";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            try
            {
                if (read(request.Game) is not { } c) return StepResult.Done("no character to record");
                var events = book.Observe(c, ObserveMode.AfterSync);
                book.Save();
                return StepResult.Done(events.Count == 0 ? "recorded the synced save" : $"recorded the synced save ({events.Count} new entries)");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return StepResult.Done($"not recorded ({ex.Message}); the next read catches up");
            }
        }, cancel);
}
