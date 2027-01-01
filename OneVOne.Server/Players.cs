using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;

namespace OneVOne;

/// <summary>Accounts, stored in SQLite as the same JSON document the game client expects back.</summary>
class Players : IDisposable
{
    readonly SqliteConnection _db;
    readonly ILogger<Players> _log;
    // shortcut: one lock and one connection for every save, split per player if requests start queueing.
    readonly Lock _lock = new();

    /// <summary>Where each player last logged in from. The chat client sends no proof of who it is, so this stands in for one.</summary>
    public ConcurrentDictionary<string, IPAddress> LastAddress { get; } = [];

    public Players(IConfiguration config, ILogger<Players> log)
    {
        _log = log;
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = config["Database"] ?? "1v1.db" }.ToString());
        _db.Open();
        Run("CREATE TABLE IF NOT EXISTS players (id TEXT PRIMARY KEY, steam_id TEXT NOT NULL UNIQUE, data TEXT NOT NULL)");
    }

    public void Dispose() => _db.Dispose();

    SqliteCommand Command(string sql, params object[] args)
    {
        var command = _db.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < args.Length; i++) command.Parameters.AddWithValue($"${i + 1}", args[i]);
        return command;
    }

    void Run(string sql, params object[] args) { using var command = Command(sql, args); command.ExecuteNonQuery(); }
    string? Text(string sql, params object[] args) { using var command = Command(sql, args); return command.ExecuteScalar() as string; }

    /// <summary>Returns the player's public id, creating the account on first login. Null when the ticket is no good.</summary>
    public string? FromToken(string? token)
    {
        var steamId = VerifySteamId(token, out var problem);
        if (steamId == null)
        {
            _log.LogWarning("Rejected a login: {Problem}", problem);
            return null;
        }
        lock (_lock)
        {
            if (Text("SELECT id FROM players WHERE steam_id = $1", steamId) is { } known) return known;
            // The public id goes to other players, so it can't be the Steam ID.
            var id = Guid.NewGuid().ToString("N")[..20];
            Run("INSERT INTO players VALUES ($1, $2, $3)", id, steamId, NewPlayer.Create(id).ToJsonString());
            _log.LogInformation("New player {Id}", id);
            return id;
        }
    }

    protected virtual string? VerifySteamId(string? token, out string? problem) => SteamTicket.VerifiedSteamId(token, out problem);

    public string? FromPhotonAuth(string? query) => FromToken(QueryHelpers.ParseQuery(query).GetValueOrDefault("auth-token"));

    public JsonObject? Find(string id)
    {
        lock (_lock) return Text("SELECT data FROM players WHERE id = $1", id) is { } data ? JsonNode.Parse(data)!.AsObject() : null;
    }

    /// <summary>Loads a player, lets <paramref name="change"/> edit it, and saves. Nothing is saved if it throws.</summary>
    public T Update<T>(string id, Func<JsonObject, T> change)
    {
        lock (_lock)
        {
            var player = Find(id) ?? throw new ApiError(404, "No such player");
            var result = change(player);
            Run("UPDATE players SET data = $1 WHERE id = $2", player.ToJsonString(), id);
            return result;
        }
    }

    public List<JsonObject> All()
    {
        lock (_lock)
        {
            using var command = Command("SELECT data FROM players");
            using var reader = command.ExecuteReader();
            var all = new List<JsonObject>();
            while (reader.Read()) all.Add(JsonNode.Parse(reader.GetString(0))!.AsObject());
            return all;
        }
    }
}

sealed class ApiError(int status, string message) : Exception(message)
{
    public int Status => status;
}
