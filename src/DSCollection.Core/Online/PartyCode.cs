using System.Security.Cryptography;

namespace DSCollection.Core.Online;

/// <summary>
/// Short code a group shares in the launcher ("Join with code"). It is folded into the
/// Seamless Co-op password, so a party only sees its own sessions. No code means the
/// open Collection pool, where every Collection player on the same build can meet.
/// </summary>
public static class PartyCode
{
    public const int Length = 6;

    // No 0/O or 1/I/L, so codes survive being read out on voice chat.
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public static string New() =>
        string.Create(Length, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        });

    /// <summary>Upper-cases and strips spaces and dashes; returns null when the code is not valid.</summary>
    public static string? Normalize(string? input)
    {
        if (input is null)
            return null;
        var code = new string(input.Where(c => c != ' ' && c != '-').Select(char.ToUpperInvariant).ToArray());
        return code.Length == Length && code.All(Alphabet.Contains) ? code : null;
    }

    /// <summary>Collection password for a party, or the open pool when <paramref name="code"/> is null.</summary>
    public static string Apply(string collectionPassword, string? code)
    {
        if (code is null)
            return collectionPassword;
        var normalized = Normalize(code) ?? throw new ArgumentException($"Not a valid party code: {code}", nameof(code));
        return $"{collectionPassword}-{normalized}";
    }
}
