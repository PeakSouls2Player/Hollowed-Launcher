using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Saves;

/// <summary>A key that was tried on a save and did not fit, and why.</summary>
public sealed record RejectedKey(Game Game, string Reason)
{
    public override string ToString() => $"{GameNames.Short(Game)}: {Reason}";
}

/// <summary>How <see cref="SaveFiles.Detect"/> decided which game a save belongs to.</summary>
/// <param name="Game">The game whose key decrypts the file.</param>
/// <param name="Forced">True when the caller named the game (dsc <c>--game</c>); no other key was tried.</param>
/// <param name="NameGuess">The game the file name suggests (<see cref="SaveFiles.GuessFromName"/>), or null.</param>
/// <param name="RejectedFirst">Keys tried before the one that fits, in order.</param>
public sealed record SaveDetection(Game Game, bool Forced, Game? NameGuess, IReadOnlyList<RejectedKey> RejectedFirst)
{
    /// <summary>
    /// One line, as dsc show prints it after "Detected:", e.g. "decrypts with the DS3 key (file name agrees)" or
    /// "forced with --game ds3". <paramref name="forcedBy"/> names the option that forced the game.
    /// </summary>
    public string Describe(string forcedBy = "--game")
    {
        string how = Forced ? $"forced with {forcedBy} {GameNames.Arg(Game)}" :
            $"decrypts with the {GameNames.Short(Game)} key" +
            (NameGuess == Game ? " (file name agrees)" : NameGuess is Game g ? $" (file name suggested {GameNames.Short(g)})" : " (file name gives no hint)");
        if (RejectedFirst.Count > 0) how += $"; rejected first: {string.Join("; ", RejectedFirst)}";
        return how;
    }

    public override string ToString() => Describe();
}

/// <summary>An opened, decrypted save: exactly one of <see cref="Dsr"/>, <see cref="Ds2"/>, <see cref="Ds3"/> is set. Read-only.</summary>
public sealed record OpenedSave(string Path, Game Game, SaveDetection Detection, DsrSaveFile? Dsr, Ds2SaveFile? Ds2, Ds3SaveFile? Ds3)
{
    /// <summary>Container problems the file's parser reported (bad MD5, impossible length prefix ...).</summary>
    public IReadOnlyList<string> Problems => Dsr?.Problems ?? Ds2?.Problems ?? Ds3?.Problems ?? [];

    /// <summary><see cref="SaveDetection.Describe"/> with dsc's wording.</summary>
    public string HowDetected => Detection.Describe();

    /// <summary>The slot numbers of this game, in load-screen order (see <see cref="SaveSlots"/>).</summary>
    public IReadOnlyList<int> SlotNumbers => SaveSlots.Numbers(Game);
}

/// <summary>
/// Slot numbering. Each reader numbers slots its own way and dsc prints that number: DSR and DS2 1-10 (load-screen order),
/// DS3 0-9 (USER_DATA00N; load-screen position N+1).
/// </summary>
public static class SaveSlots
{
    static readonly int[] OneToTen = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
    static readonly int[] ZeroToNine = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];

    /// <summary>Every slot number of the game, in load-screen order.</summary>
    public static IReadOnlyList<int> Numbers(Game game) => game == Game.Ds3 ? ZeroToNine : OneToTen;

    /// <summary>The 1-based position on the game's load screen.</summary>
    public static int MenuPosition(Game game, int slot) => game == Game.Ds3 ? slot + 1 : slot;

    public static bool IsValid(Game game, int slot) => game == Game.Ds3 ? slot is >= 0 and < Ds3SaveFile.SlotCount : slot is >= 1 and <= 10;
}

/// <summary>
/// Opens a .sl2 and works out which game it belongs to. The file name gives a first guess (DRAKS0005 = DSR, DS2SOFS = DS2
/// SotFS, DS3 = DS3), but the decision is made by the encryption key: each game's key is tried, the name's guess first,
/// and the first one whose entries decrypt to a sane length prefix wins. The MD5 in each entry does not depend on the
/// key, so only the length prefix tells a right key from a wrong one. Every file is opened read-only
/// (<see cref="Common.Sl2Io.ReadAllShared"/>), so a save the game has open can be read too.
/// This is the logic that was dsc's SaveDetector (moved here unchanged, so dsc and the launcher detect the same way).
/// </summary>
public static class SaveFiles
{
    /// <summary>The game a save's file name suggests, or null (a mod save such as BonfireCollection.sl2 gives no hint).</summary>
    public static Game? GuessFromName(string path)
    {
        string n = System.IO.Path.GetFileName(path).ToUpperInvariant();
        if (n.StartsWith("DRAKS")) return Game.Dsr;
        if (n.StartsWith("DS2SOFS")) return Game.Ds2;
        if (n.StartsWith("DS3") || n.StartsWith("DARKSOULSIII")) return Game.Ds3;
        return null;
    }

    /// <summary>
    /// Opens and decrypts <paramref name="path"/>. With <paramref name="forced"/> only that game's key is tried.
    /// Throws InvalidDataException when no key fits (the message lists why each was rejected); IOException and
    /// UnauthorizedAccessException pass through.
    /// </summary>
    public static OpenedSave Detect(string path, Game? forced = null)
    {
        var guess = GuessFromName(path);
        var order = new List<Game>();
        if (forced is Game f) order.Add(f);
        else
        {
            if (guess is Game g) order.Add(g);
            foreach (var x in new[] { Game.Ds3, Game.Ds2, Game.Dsr }) if (!order.Contains(x)) order.Add(x);
        }

        var tried = new List<RejectedKey>();
        foreach (var game in order)
        {
            try
            {
                var opened = TryOpen(path, game, out string? rejection);
                if (opened != null)
                {
                    var detection = new SaveDetection(game, forced != null, guess, tried.ToArray());
                    return opened with { Detection = detection };
                }
                tried.Add(new RejectedKey(game, rejection!));
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Security.Cryptography.CryptographicException or ArgumentException or IndexOutOfRangeException or EndOfStreamException or NotSupportedException or InvalidOperationException)
            {
                tried.Add(new RejectedKey(game, FirstLine(ex.Message)));
            }
        }
        throw new InvalidDataException($"{path}: not recognised as a DSR, DS2 SotFS or DS3 save ({string.Join("; ", tried)})");
    }

    /// <summary><see cref="Detect"/> without exceptions: false and the reason when the file cannot be opened as a save.</summary>
    public static bool TryDetect(string path, out OpenedSave? save, out string? error, Game? forced = null)
    {
        save = null;
        error = null;
        try
        {
            save = Detect(path, forced);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    static readonly SaveDetection Pending = new(Game.Ds3, false, null, []);

    static OpenedSave? TryOpen(string path, Game game, out string? rejection)
    {
        rejection = null;
        switch (game)
        {
            case Game.Ds2:
                // Ds2SaveFile.Parse already throws when USER_DATA000 does not decrypt with the SotFS key.
                return new OpenedSave(path, game, Pending, null, Ds2SaveFile.Open(path), null);
            case Game.Ds3:
            {
                var f = Ds3SaveFile.Open(path);
                int bad = f.Problems.Count(p => p.Contains("does not fit"));
                if (bad > 0) { rejection = $"{bad} entries have an impossible length prefix (wrong key)"; return null; }
                return new OpenedSave(path, game, Pending, null, null, f);
            }
            case Game.Dsr:
            {
                var f = DsrSaveFile.Open(path);
                int bad = f.Problems.Count(p => p.Contains("does not fit"));
                if (bad > 0) { rejection = $"{bad} entries have an impossible length prefix (wrong key)"; return null; }
                return new OpenedSave(path, game, Pending, f, null, null);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(game));
        }
    }

    static string FirstLine(string s)
    {
        int i = s.IndexOf('\n');
        return i < 0 ? s : s[..i];
    }
}
