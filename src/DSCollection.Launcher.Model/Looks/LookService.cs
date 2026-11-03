using System.Diagnostics;
using DSCollection.Core.Games.Looks;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Looks;

/// <summary>One game's look as read from its save, with where it came from.</summary>
public sealed record GameLook(Game Game, string SavePath, int Slot, Ds3Look? Ds3 = null, DsrLook? Dsr = null, Ds2Look? Ds2 = null)
{
    public GameLook Copy() => this with { Ds3 = Ds3?.Clone(), Dsr = Dsr?.Clone(), Ds2 = Ds2?.Clone() };
    public bool SameAs(GameLook o) => Ds3 != null ? o.Ds3 != null && Ds3.SameAs(o.Ds3)
        : Dsr != null ? o.Dsr != null && Dsr.SameAs(o.Dsr)
        : Ds2 != null && o.Ds2 != null && Ds2.SameAs(o.Ds2);
}

/// <summary>What saving a look did, in the player's words.</summary>
public sealed record LookSaveOutcome(bool Ok, string Message, string? BackupPath, IReadOnlyList<string> Details);

/// <summary>
/// The Appearance page's reads and writes. Each game's character keeps its own look in its own save (the save writers
/// never touch it), so a look is written straight into that save: never while the game runs, always after a timestamped
/// backup (Saves page), through <see cref="LookWriter"/>'s checked new file, then swapped in. The game's sync record learns
/// the new bytes so the next launch does not take the change for play outside the launcher.
/// </summary>
public sealed class LookService
{
    readonly string _launcherDirectory;
    readonly Func<Game, bool> _isRunning;
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
    public int KeepBackups { get; init; } = 20;

    public LookService(string launcherDirectory, Func<Game, bool>? isRunning = null)
    {
        _launcherDirectory = launcherDirectory;
        _isRunning = isRunning ?? SaveWriteStep.IsRunning;
    }

    /// <summary>The look of <paramref name="slot"/> (the reader's numbering: DS3 0-9, DSR/DS2 1-10), or null when it can't be read as mapped.</summary>
    public static GameLook? Read(Game game, string savePath, int slot)
    {
        try
        {
            return game switch
            {
                Game.Ds3 => LookWriter.ReadDs3(savePath, slot) is { } d3 ? new GameLook(game, savePath, slot, Ds3: d3) : null,
                Game.Dsr => LookWriter.ReadDsr(savePath, slot) is { } d1 ? new GameLook(game, savePath, slot, Dsr: d1) : null,
                Game.Ds2 => LookWriter.ReadDs2(savePath, slot) is { } d2 ? new GameLook(game, savePath, slot, Ds2: d2) : null,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public LookSaveOutcome Save(GameLook look)
    {
        string game = GameInfo.Of(look.Game).Name;
        if (_isRunning(look.Game)) return new(false, $"Close {game} first: its save can't change while it runs.", null, []);
        string save = look.SavePath;
        if (!File.Exists(save)) return new(false, $"{Path.GetFileName(save)} is gone.", null, []);
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(save))!, $".dsc-look-{Guid.NewGuid():N}.sl2");
        byte[] original;
        try { original = File.ReadAllBytes(save); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(false, $"The save can't be read: {ex.Message}", null, []); }

        var result = look.Game switch
        {
            Game.Ds3 => LookWriter.WriteDs3(save, temp, look.Slot, look.Ds3!),
            Game.Dsr => LookWriter.WriteDsr(save, temp, look.Slot, look.Dsr!),
            Game.Ds2 => LookWriter.WriteDs2(save, temp, look.Slot, look.Ds2!),
            _ => throw new ArgumentOutOfRangeException(nameof(look)),
        };
        if (!result.Ok)
        {
            TryDelete(temp); TryDelete(temp + ".rejected");
            return new(false, $"{game}'s save was left as it was: {result.Problems.FirstOrDefault() ?? "the change did not check out"}.", null, result.Problems);
        }
        string backup;
        try { backup = SaveBackups.Create(SaveBackups.DirectoryFor(_launcherDirectory, look.Game), save, original, UtcNow(), KeepBackups, _launcherDirectory, $"Before changing {game}'s appearance"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { TryDelete(temp); return new(false, $"No backup could be made, so nothing was changed ({ex.Message}).", null, result.Checks); }
        try
        {
            if (_isRunning(look.Game)) { TryDelete(temp); return new(false, $"{game} started meanwhile: nothing was changed.", backup, result.Checks); }
            // The save must still be the bytes the look was built on (the game or a sync may have written it since).
            if (!File.ReadAllBytes(save).AsSpan().SequenceEqual(original)) { TryDelete(temp); return new(false, "The save changed while saving: nothing was changed. Try again.", backup, result.Checks); }
            File.Move(temp, save, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { TryDelete(temp); return new(false, $"The save could not be replaced ({ex.Message}); it is as it was.", backup, result.Checks); }
        NoteInSyncRecord(look.Game, save, look.Slot, SaveWriteStep.Sha(original), SaveWriteStep.Sha(File.ReadAllBytes(save)));
        return new(true, $"{game} appearance saved.", backup, result.Checks);
    }

    /// <summary>
    /// When the launcher's record of this save had seen exactly the bytes before the change, it now sees the new ones
    /// (a look is not progress: there is nothing to read back). A record waiting for a read-back, or one that already
    /// differs (played outside the launcher), is left as it is.
    /// </summary>
    void NoteInSyncRecord(Game game, string save, int slot, string before, string after)
    {
        try
        {
            var rec = SaveSyncRecord.Load(_launcherDirectory, game);
            if (rec == null || rec.ReadBackPending || rec.Slot != slot || !string.Equals(Path.GetFullPath(rec.SavePath), Path.GetFullPath(save), StringComparison.OrdinalIgnoreCase)) return;
            string? seen = rec.LastReadUtc is { } r && r >= rec.WrittenUtc && rec.LastReadSha256 != null ? rec.LastReadSha256 : rec.WrittenSha256;
            if (!string.Equals(seen, before, StringComparison.OrdinalIgnoreCase)) return;
            (rec with { LastReadUtc = UtcNow(), LastReadSha256 = after }).Save(_launcherDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Debug.WriteLine(ex.Message); }
    }

    static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
