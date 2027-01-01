using System.Text.Json.Nodes;

namespace OneVOne;

/// <summary>Battle passes, weapon events and sticker albums. The real schedule ended, so the captured ones take turns forever.</summary>
sealed class Seasons(GameConfig config)
{
    static readonly DateTime Epoch = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    // JsonNode isn't safe to read from two requests at once.
    readonly Lock _lock = new();
    readonly JsonArray _passes = config.Active("BattlePassV4", "BattlePassID")["pass_list"]!.AsArray();
    readonly JsonObject _events = config.Active("ProgressionEventsConfigV2", "ProgressionEventsID")["events"]!.AsObject();
    readonly JsonObject _albums = config.Active("AlbumsV3", "AlbumSettingsID");

    static (int Number, DateTime Start, DateTime End) Turn(int days)
    {
        var number = (int)((DateTime.UtcNow - Epoch).TotalDays / days);
        return (number, Epoch.AddDays(number * days), Epoch.AddDays((number + 1) * days));
    }

    static JsonObject Dated(JsonNode source, (int, DateTime Start, DateTime End) turn)
    {
        var copy = source.DeepClone().AsObject();
        copy["start_date"] = turn.Start;
        copy["end_date"] = turn.End;
        return copy;
    }

    public JsonObject Pass()
    {
        using var _ = _lock.EnterScope();
        var turn = Turn(45);
        var pass = Dated(_passes[turn.Number % _passes.Count]!, turn);
        // The client picks the newest season by comparing these as text, so they all need three digits.
        pass["current_season"] = (100 + turn.Number).ToString();
        return pass;
    }

    public JsonObject Event()
    {
        using var _ = _lock.EnterScope();
        var turn = Turn(7);
        var (id, source) = _events.ElementAt(turn.Number % _events.Count);
        var current = Dated(source!, turn);
        current["event_id"] = id;
        current["occurence_id"] = turn.Number.ToString();
        return current;
    }

    public JsonObject Album()
    {
        using var _ = _lock.EnterScope();
        var turn = Turn(30);
        var ids = _albums["albums_list"]!.AsArray();
        var id = (string)ids[turn.Number % ids.Count]!;
        var album = Dated(_albums["albums"]![id]!, turn);
        album["album_id"] = id;
        album["occurence_id"] = turn.Number.ToString();
        return album;
    }

    public JsonObject? Set(string id)
    {
        lock (_lock) return _albums["sets"]![id]?["set_data"]?.DeepClone().AsObject();
    }

    /// <summary>Coins for a sticker the player already has.</summary>
    public int DuplicateSticker(string id, int level)
    {
        lock (_lock) return _albums["collectibles"]![id] is { } sticker ? Formula.Evaluate(_albums.Str("duplications_compensation_formula")!, level, sticker.Int("rarity")) : 0;
    }
}
