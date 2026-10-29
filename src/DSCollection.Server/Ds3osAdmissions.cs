using Microsoft.Data.Sqlite;

namespace DSCollection.Server;

/// <summary>
/// Which SteamIDs may log in to which private ds3os server, and with which Collection build.
/// Kept in SQLite so a server restart doesn't lock out players who are already in game.
/// </summary>
public sealed class Ds3osAdmissions
{
    private readonly string _connectionString;

    public Ds3osAdmissions(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = true }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS ds3os_admissions (
                steam_id   TEXT NOT NULL,
                game       TEXT NOT NULL,
                build      TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                PRIMARY KEY (steam_id, game)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public void Admit(string steamId, string game, string build, DateTimeOffset until)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ds3os_admissions VALUES ($id, $game, $build, $exp)
            ON CONFLICT (steam_id, game) DO UPDATE SET build = $build, expires_at = $exp
            """;
        cmd.Parameters.AddWithValue("$id", steamId);
        cmd.Parameters.AddWithValue("$game", game);
        cmd.Parameters.AddWithValue("$build", build);
        cmd.Parameters.AddWithValue("$exp", until.UtcDateTime.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>The build this player was admitted with, or null if they aren't admitted right now.</summary>
    public string? BuildOf(string steamId, string game)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT build FROM ds3os_admissions WHERE steam_id = $id AND game = $game AND expires_at > $now";
        cmd.Parameters.AddWithValue("$id", steamId);
        cmd.Parameters.AddWithValue("$game", game);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
        return cmd.ExecuteScalar() as string;
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        return db;
    }
}
