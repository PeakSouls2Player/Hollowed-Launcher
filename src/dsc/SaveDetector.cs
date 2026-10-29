using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Cli;

/// <summary>An opened, decrypted save: exactly one of the three file objects is set.</summary>
public sealed record OpenedSave(Game Game, string HowDetected, DsrSaveFile? Dsr, Ds2SaveFile? Ds2, Ds3SaveFile? Ds3)
{
    public IReadOnlyList<string> Problems => Dsr?.Problems ?? Ds2?.Problems ?? Ds3?.Problems ?? [];
}

/// <summary>
/// Works out which game a .sl2 belongs to. The file name gives a first guess (DRAKS0005 = DSR, DS2SOFS = DS2 SotFS,
/// DS3 = DS3), but the decision is made by the encryption key: each game's key is tried, the name's guess first, and
/// the first one whose entries decrypt to a sane length prefix wins. The MD5 in each entry does not depend on the key,
/// so only the length prefix tells a right key from a wrong one. Every file is opened read-only.
/// </summary>
public static class SaveDetector
{
    public static Game? GuessFromName(string path)
    {
        string n = Path.GetFileName(path).ToUpperInvariant();
        if (n.StartsWith("DRAKS")) return Game.Dsr;
        if (n.StartsWith("DS2SOFS")) return Game.Ds2;
        if (n.StartsWith("DS3") || n.StartsWith("DARKSOULSIII")) return Game.Ds3;
        return null;
    }

    public static OpenedSave Open(string path, Game? forced = null)
    {
        var guess = GuessFromName(path);
        var order = new List<Game>();
        if (forced is Game f) order.Add(f);
        else
        {
            if (guess is Game g) order.Add(g);
            foreach (var x in new[] { Game.Ds3, Game.Ds2, Game.Dsr }) if (!order.Contains(x)) order.Add(x);
        }

        var tried = new List<string>();
        foreach (var game in order)
        {
            try
            {
                var opened = TryOpen(path, game, out string? rejection);
                if (opened != null)
                {
                    string how = forced != null ? $"forced with --game {Program.GameArg(game)}" :
                        $"decrypts with the {Program.GameLabel(game)} key" +
                        (guess == game ? " (file name agrees)" : guess != null ? $" (file name suggested {Program.GameLabel(guess.Value)})" : " (file name gives no hint)");
                    if (tried.Count > 0) how += $"; rejected first: {string.Join("; ", tried)}";
                    return opened with { HowDetected = how };
                }
                tried.Add($"{Program.GameLabel(game)}: {rejection}");
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Security.Cryptography.CryptographicException or ArgumentException or IndexOutOfRangeException or EndOfStreamException or NotSupportedException or InvalidOperationException)
            {
                tried.Add($"{Program.GameLabel(game)}: {FirstLine(ex.Message)}");
            }
        }
        throw new InvalidDataException($"{path}: not recognised as a DSR, DS2 SotFS or DS3 save ({string.Join("; ", tried)})");
    }

    static OpenedSave? TryOpen(string path, Game game, out string? rejection)
    {
        rejection = null;
        switch (game)
        {
            case Game.Ds2:
                // Ds2SaveFile.Parse already throws when USER_DATA000 does not decrypt with the SotFS key.
                return new OpenedSave(game, "", null, Ds2SaveFile.Open(path), null);
            case Game.Ds3:
            {
                var f = Ds3SaveFile.Open(path);
                int bad = f.Problems.Count(p => p.Contains("does not fit"));
                if (bad > 0) { rejection = $"{bad} entries have an impossible length prefix (wrong key)"; return null; }
                return new OpenedSave(game, "", null, null, f);
            }
            case Game.Dsr:
            {
                var f = DsrSaveFile.Open(path);
                int bad = f.Problems.Count(p => p.Contains("does not fit"));
                if (bad > 0) { rejection = $"{bad} entries have an impossible length prefix (wrong key)"; return null; }
                return new OpenedSave(game, "", f, null, null);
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
