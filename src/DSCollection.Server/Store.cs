using System.Security.Cryptography;
using System.Text;
using DSCollection.Core.Online;
using Microsoft.Data.Sqlite;

namespace DSCollection.Server;

/// <summary>SQLite storage for players, sign-in tokens and friendships. Presence is in memory (see LiveHub).</summary>
public sealed class Store
{
    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(30);

    private readonly string _connectionString;

    public Store(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = true }.ToString();
        using var db = Open();
        Execute(db, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS users (
                steam_id     TEXT PRIMARY KEY,
                display_name TEXT NOT NULL,
                friend_code  TEXT NOT NULL UNIQUE,
                created_at   TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS tokens (
                token_hash TEXT PRIMARY KEY,
                steam_id   TEXT NOT NULL REFERENCES users(steam_id),
                expires_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS friendships (
                requester TEXT NOT NULL REFERENCES users(steam_id),
                addressee TEXT NOT NULL REFERENCES users(steam_id),
                accepted  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (requester, addressee)
            );
            """);
    }

    public Profile GetOrCreateUser(string steamId)
    {
        using var db = Open();
        if (FindUser(db, steamId) is { } existing)
            return existing;

        var name = $"Unkindled {steamId[^4..]}";
        while (true)
        {
            var code = NewFriendCode();
            try
            {
                Execute(db, "INSERT INTO users VALUES ($id, $name, $code, $now)",
                    ("$id", steamId), ("$name", name), ("$code", code), ("$now", DateTimeOffset.UtcNow.ToString("O")));
                return new Profile(steamId, name, code);
            }
            catch (SqliteException e) when (e.SqliteErrorCode == 19 && FindUser(db, steamId) is null)
            {
                // Friend code collision; try another.
            }
            catch (SqliteException e) when (e.SqliteErrorCode == 19)
            {
                return FindUser(db, steamId)!;
            }
        }
    }

    public Profile? GetUser(string steamId)
    {
        using var db = Open();
        return FindUser(db, steamId);
    }

    public Profile? GetUserByFriendCode(string friendCode)
    {
        using var db = Open();
        return QueryProfiles(db, "SELECT steam_id, display_name, friend_code FROM users WHERE friend_code = $c",
            ("$c", friendCode.Trim().ToUpperInvariant())).FirstOrDefault();
    }

    public void SetDisplayName(string steamId, string displayName)
    {
        using var db = Open();
        Execute(db, "UPDATE users SET display_name = $n WHERE steam_id = $id", ("$n", displayName), ("$id", steamId));
    }

    public string IssueToken(string steamId)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        using var db = Open();
        Execute(db, "DELETE FROM tokens WHERE expires_at < $now", ("$now", DateTimeOffset.UtcNow.ToString("O")));
        Execute(db, "INSERT INTO tokens VALUES ($h, $id, $exp)",
            ("$h", Hash(token)), ("$id", steamId), ("$exp", DateTimeOffset.UtcNow.Add(TokenLifetime).ToString("O")));
        return token;
    }

    public string? SteamIdForToken(string token)
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT steam_id FROM tokens WHERE token_hash = $h AND expires_at > $now",
            ("$h", Hash(token)), ("$now", DateTimeOffset.UtcNow.ToString("O")));
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>All friendships and pending requests involving <paramref name="steamId"/>, from their side.</summary>
    public List<(Profile Other, FriendState State)> GetFriends(string steamId)
    {
        using var db = Open();
        using var cmd = Command(db, """
            SELECT u.steam_id, u.display_name, u.friend_code, f.accepted, f.requester = $me
            FROM friendships f
            JOIN users u ON u.steam_id = CASE WHEN f.requester = $me THEN f.addressee ELSE f.requester END
            WHERE f.requester = $me OR f.addressee = $me
            ORDER BY u.display_name
            """, ("$me", steamId));
        using var reader = cmd.ExecuteReader();
        var result = new List<(Profile, FriendState)>();
        while (reader.Read())
        {
            var profile = new Profile(reader.GetString(0), reader.GetString(1), reader.GetString(2));
            var state = reader.GetBoolean(3) ? FriendState.Friends
                : reader.GetBoolean(4) ? FriendState.Outgoing : FriendState.Incoming;
            result.Add((profile, state));
        }
        return result;
    }

    public FriendState? GetFriendState(string steamId, string otherSteamId) =>
        GetFriends(steamId).Where(f => f.Other.SteamId == otherSteamId).Select(f => (FriendState?)f.State).FirstOrDefault();

    /// <summary>Sends a request, or accepts the other player's pending request to us. Returns our side's new state.</summary>
    public FriendState RequestFriend(string steamId, string otherSteamId)
    {
        switch (GetFriendState(steamId, otherSteamId))
        {
            case FriendState.Incoming:
                return Accept(steamId, otherSteamId) ? FriendState.Friends : FriendState.Incoming;
            case { } existing:
                return existing;
        }
        using var db = Open();
        Execute(db, "INSERT INTO friendships (requester, addressee) VALUES ($a, $b)", ("$a", steamId), ("$b", otherSteamId));
        return FriendState.Outgoing;
    }

    /// <summary>Accepts a request <paramref name="requesterSteamId"/> sent to <paramref name="steamId"/>.</summary>
    public bool Accept(string steamId, string requesterSteamId)
    {
        using var db = Open();
        return Execute(db, "UPDATE friendships SET accepted = 1 WHERE requester = $r AND addressee = $me",
            ("$r", requesterSteamId), ("$me", steamId)) > 0;
    }

    /// <summary>Removes a friend, declines an incoming request or cancels an outgoing one.</summary>
    public bool Remove(string steamId, string otherSteamId)
    {
        using var db = Open();
        return Execute(db, """
            DELETE FROM friendships
            WHERE (requester = $me AND addressee = $o) OR (requester = $o AND addressee = $me)
            """, ("$me", steamId), ("$o", otherSteamId)) > 0;
    }

    public List<string> AcceptedFriendIds(string steamId) =>
        GetFriends(steamId).Where(f => f.State == FriendState.Friends).Select(f => f.Other.SteamId).ToList();

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        Execute(db, "PRAGMA foreign_keys = ON;");
        return db;
    }

    private static Profile? FindUser(SqliteConnection db, string steamId) =>
        QueryProfiles(db, "SELECT steam_id, display_name, friend_code FROM users WHERE steam_id = $id", ("$id", steamId))
            .FirstOrDefault();

    private static List<Profile> QueryProfiles(SqliteConnection db, string sql, params (string, object)[] args)
    {
        using var cmd = Command(db, sql, args);
        using var reader = cmd.ExecuteReader();
        var result = new List<Profile>();
        while (reader.Read())
            result.Add(new Profile(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return result;
    }

    private static int Execute(SqliteConnection db, string sql, params (string, object)[] args)
    {
        using var cmd = Command(db, sql, args);
        return cmd.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private static string NewFriendCode() =>
        string.Create(8, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
        });

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
