using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace OneVOne;

/// <summary>Friend lists. They live in both players' accounts, so most changes touch two.</summary>
sealed class Friends(Players players)
{
    const int MaxFriends = 200, MaxRecent = 20;
    static readonly string[] Lists = ["Friends", "SentInvites", "PendingInvites"];

    static string Id(JsonObject player) => player.Obj("GeneralData").Str("ID")!;
    static JsonArray List(JsonObject player, string name) => player.Obj("Friends").List(name);
    static JsonNode? Find(JsonObject player, string list, string id) => List(player, list).FirstOrDefault(f => f!.Str("UserId") == id);

    static void Put(JsonObject player, string list, string id)
    {
        if (Find(player, list, id) != null) return;
        if (List(player, list).Count >= MaxFriends) throw new ApiError(400, "That list is full");
        List(player, list).Add(new JsonObject { ["UserId"] = id, ["Timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["Status"] = "" });
    }

    static void Drop(JsonObject player, string id)
    {
        foreach (var list in Lists)
            if (Find(player, list, id) is { } entry) List(player, list).Remove(entry);
    }

    // Runs inside the caller's own save. If anything here throws, neither account changes.
    void Both(JsonObject player, string friendId, Action<JsonObject> change)
    {
        if (friendId == Id(player)) throw new ApiError(400, "That's you");
        players.Update(friendId, friend => { change(friend); return true; });
    }

    static void Link(JsonObject player, JsonObject friend)
    {
        Drop(player, Id(friend));
        Drop(friend, Id(player));
        Put(player, "Friends", Id(friend));
        Put(friend, "Friends", Id(player));
    }

    public void Invite(JsonObject player, string friendId) => Both(player, friendId, friend =>
    {
        if (Find(player, "Friends", friendId) != null) return;
        if (Find(player, "PendingInvites", friendId) != null) { Link(player, friend); return; }
        Put(player, "SentInvites", friendId);
        Put(friend, "PendingInvites", Id(player));
    });

    public void Accept(JsonObject player, string friendId) => Both(player, friendId, friend =>
    {
        if (Find(player, "PendingInvites", friendId) == null) throw new ApiError(400, "They didn't invite you");
        Link(player, friend);
    });

    public void Forget(JsonObject player, string friendId) => Both(player, friendId, friend =>
    {
        Drop(player, friendId);
        Drop(friend, Id(player));
    });

    public static JsonObject InviteLink(JsonObject player)
    {
        var link = player.Obj("GeneralData").Obj("FriendInviteLink");
        if (link.Str("Token") == null)
        {
            link["Token"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            link["Timestamp"] = DateTime.UtcNow;
        }
        return link;
    }

    public void AddByLink(JsonObject player, string friendId, string token) => Both(player, friendId, friend =>
    {
        if (friend.Obj("GeneralData").Obj("FriendInviteLink").Str("Token") != token) throw new ApiError(400, "That invite link doesn't work");
        Link(player, friend);
    });

    public JsonArray Met(JsonObject player, IEnumerable<string> ids)
    {
        var recent = List(player, "RecentlyPlayed");
        foreach (var id in ids.Take(MaxRecent).Where(id => id != Id(player) && players.Find(id) != null))
        {
            if (Find(player, "RecentlyPlayed", id) is { } old) recent.Remove(old);
            Put(player, "RecentlyPlayed", id);
        }
        while (recent.Count > MaxRecent) recent.RemoveAt(0);
        return recent;
    }

    /// <summary>The public bits of other accounts. Without ids, everyone on the player's own lists.</summary>
    public JsonObject Describe(JsonObject player, IEnumerable<string>? ids)
    {
        ids ??= Lists.Append("RecentlyPlayed").SelectMany(list => List(player, list)).Select(f => f!.Str("UserId")!);
        var result = new JsonObject();
        foreach (var id in ids.Distinct().Take(MaxFriends))
        {
            if (players.Find(id) is not { } other) continue;
            var skins = other.Obj("Skins");
            if (!player.Flag("NoChampions")) Economy.ShowNekoNova(other, false);
            result[id] = new JsonObject
            {
                ["Nickname"] = other.Obj("GeneralData").Str("Nickname"),
                ["LastLogin"] = (long)other.Obj("GeneralData").Obj("Logins").Number("CurrentLoginTime"),
                ["EquippedCharacterSkin"] = skins.Obj("EquippedChampionSkins").Str(other.Obj("Champions").Str("SelectedChampion") ?? "") ?? skins.Str("EquippedCharacterSkin"),
                ["IsRandomGeneratedName"] = false
            };
        }
        return result;
    }
}
