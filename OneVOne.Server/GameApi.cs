using System.Text.Json;
using System.Text.Json.Nodes;

namespace OneVOne;

/// <summary>Request fields, from the query string on GET and the form body on POST.</summary>
sealed class Fields(HttpRequest request, IFormCollection? form)
{
    public string? Find(string key) => form?[key].FirstOrDefault() ?? request.Query[key].FirstOrDefault();
    public string this[string key] => Find(key) is { Length: > 0 } value ? value : throw new ApiError(400, $"Missing {key}");
    public int Int(string key) => int.TryParse(this[key], out var value) ? value : throw new ApiError(400, $"{key} must be a whole number");
    public bool Bool(string key) => bool.TryParse(Find(key), out var value) && value;
    public T Json<T>(string key) where T : JsonNode
    {
        try { return JsonNode.Parse(this[key]) as T ?? throw new ApiError(400, $"{key} has the wrong shape"); }
        catch (JsonException) { throw new ApiError(400, $"{key} isn't valid JSON"); }
    }
}

static class GameApi
{
    public const int Port = 3551;
    const int MaxSettings = 64 * 1024;

    public static void Map(WebApplication app)
    {
        var players = app.Services.GetRequiredService<Players>();
        var config = app.Services.GetRequiredService<GameConfig>();
        var economy = app.Services.GetRequiredService<Economy>();
        var seasons = app.Services.GetRequiredService<Seasons>();

        void Anyone(string path, Func<string> answer) => app.MapMethods(path, ["GET", "POST"], () => Json(answer()));

        // For calls that read or change the caller's own account.
        void Player(string path, Func<JsonObject, Fields, JsonNode?> handle) => app.MapMethods(path, ["GET", "POST"], async (HttpRequest request) =>
        {
            var id = players.FromToken(request.Headers["auth-token"]) ?? throw new ApiError(401, "Steam login failed");
            if (request.HttpContext.Connection.RemoteIpAddress is { } address) players.LastAddress[id] = address;
            var fields = new Fields(request, request.HasFormContentType ? await request.ReadFormAsync() : null);
            return Json(players.Update(id, player =>
            {
                // 4.630 is from before champions. Set on every call, because both versions share the account.
                var old = request.HttpContext.Items["NoChampions"] is true;
                player["NoChampions"] = old;
                Economy.ShowNekoNova(player, old);
                return handle(player, fields)?.ToJsonString() ?? "null";
            }));
        });

        app.MapGet("/remoteConfig/fetch", () => Json(config.Json(seasons.Pass())));
        app.MapGet("/player/getRegionInfo", () => Json("""{"Country":"","Region":"","AgeGateLimit":0,"IsBlocked":false}"""));
        app.MapGet("/userSettings/time", () => Json($"\"{DateTime.UtcNow:ddd, dd MMM yyyy, HH:mm:ss}\""));
        app.MapPost("/analytics", () => Json("true"));

        // ---- Account ----
        JsonNode Load(JsonObject player, Fields fields)
        {
            economy.RefreshQueue(player);
            economy.RefreshPass(player);
            return player;
        }
        Player("/player/login", Load);
        Player("/player", Load);
        Player("/auth/userId", (player, _) => Id(player));
        Player("/player/nickname", (player, fields) => { Rename(player, fields["nickname"]); return true; });
        Player("/userSettings", (player, _) => player.Obj("Settings"));
        Player("/userSettings/group", (player, fields) =>
        {
            var settings = player.Obj("Settings");
            foreach (var (key, value) in fields.Json<JsonObject>("settings")) settings[key] = value?.DeepClone();
            if (settings.ToJsonString().Length > MaxSettings) throw new ApiError(400, "Those settings are too big");
            return settings;
        });
        Player("/player/updateTailoredAdsPref", (player, _) => player.Obj("GeneralData").Obj("PrivacySettings"));
        Player("/ageGate/setAge", (player, fields) =>
        {
            player.Obj("GeneralData").Obj("AgeGate")["IsUnderage"] = fields.Int("age") < 13;
            return player;
        });
        // The address isn't stored: nothing here sends mail.
        Player("/ageGate/setGuardianEmail", (player, _) => player.Obj("GeneralData").Obj("AgeGate"));
        Player("/ageGate/updateShownPermissionsChangedPopup", (player, _) => { player.Obj("GeneralData").Obj("AgeGate")["ShouldShowUpdatedPermissionsPopup"] = false; return true; });
        Player("/player/setAccountForDeletion", (_, _) => throw new ApiError(400, "Ask whoever runs this server to delete the account"));

        // ---- Matches and progress ----
        Player("/player/updateProgressAndStats", (player, fields) =>
        {
            economy.FinishMatch(player, fields.Json<JsonObject>("matchSummary"));
            return player;
        });
        Player("/lootBox/earnEndOfMatchRewards", (player, fields) =>
        {
            economy.EarnMatchBox(player, fields.Int("placement"));
            return player.Obj("Inventory");
        });
        // shortcut: matchmaking rating never moves, so everyone can meet everyone. Add real ratings once there are enough players to split up.
        Player("/rating/updateMMR", (player, _) => new JsonObject
        {
            ["Elo"] = player.Obj("GeneralData")["Elo"]?.DeepClone(), ["OpenskillModel"] = player.Obj("GeneralData")["OpenskillModel"]?.DeepClone()
        });
        Player("/rankRoad/claimRoadReward", (player, fields) => economy.ClaimRoad(player, fields["rewardID"]));
        foreach (var path in new[] { "/rankRoad/startNewSeason", "/rankRoad/setRank" }) Player(path, (player, _) => player.Obj("RankRoad"));

        Player("/battlePass/refreshBattlePass", (player, _) => economy.RefreshPass(player));
        Player("/battlePass/engageFirstTimeWithBpSeason", (player, _) => { economy.EngagePass(player); return player.Obj("BattlePass"); });
        Player("/battlePass/claimReward", (player, fields) =>
            economy.ClaimPass(player, fields["seasonId"], fields.Int("rewardTier"), fields.Bool("isRewardPremium"), fields["rewardId"]));
        Player("/battlePass/buyPremium", (player, _) => economy.BuyPass(player, "lol.1v1.battle.pass.premium"));
        Player("/battlePass/buyTierUp", (player, fields) => economy.BuyPass(player, fields["tierProductId"]));
        Player("/dailyModes/claimRevealXP", (player, _) => economy.RefreshPass(player));

        Player("/progressionEvents/updateProgress", (player, fields) =>
        {
            var gained = fields.Json<JsonObject>("eventProgression");
            foreach (var (id, _) in gained) economy.AddEventXp(player, id, gained.Int(id));
            return player.Obj("ProgressionEvents");
        });
        Player("/progressionEvents/claimTier", (player, fields) => economy.ClaimEvent(player, fields["eventId"], fields.Int("tier"), fields["transactionId"]));
        Player("/albums/claimAlbumRewards", (player, _) => economy.ClaimStickers(player, null));
        Player("/albums/claimSetRewards", (player, fields) => economy.ClaimStickers(player, fields["setId"]));

        // ---- Boxes and shop ----
        Player("/lootBox/unlockLootBox", (player, fields) => { economy.StartUnlock(player, fields.Int("lootBoxIndex")); return player.Obj("Inventory"); });
        Player("/lootBox/queueBox", (player, fields) => { economy.QueueUnlock(player, fields.Int("lootBoxIndex")); return player.Obj("Inventory"); });
        Player("/lootBox/openGachaLootBox", (player, fields) => economy.OpenSlot(player, fields.Int("lootBoxIndex"), null));
        Player("/lootBox/openGachaLootBoxWithGems", (player, fields) => economy.OpenSlot(player, fields.Int("lootBoxIndex"), fields.Int("cost")));
        Player("/lootBox/getCachedLootBoxReward", (player, fields) => economy.RememberedBox(player, fields["transactionId"], fields["lootBoxId"]));
        Player("/lootBox/claimSpins", (player, fields) => economy.ClaimSpins(player, fields["transactionId"], fields["lootBoxId"]));
        Player("/product/coinPurchase", (player, fields) => economy.Buy(player, fields["id"], fields["currencyType"]));
        Player("/product/multiProductPurchase", (player, fields) => economy.BuyMany(player, fields.Json<JsonArray>("products"), fields["currencyType"]));
        foreach (var path in new[] { "startSteamTransaction", "finalizeSteamTransaction", "validateReceipt", "validateMultipleReceipts", "xsollaToken", "checkTransaction" })
            Player("/product/" + path, (_, _) => throw new ApiError(400, "This server doesn't take real money"));

        foreach (var path in new[] { "/player/highValueAd", "/player/boostBattlePassRewards", "/battlePass/boostXPGain", "/lootBox/rvTimeCut", "/lootBox/openGachaLootBoxWithRV" })
            Player(path, (_, _) => throw new ApiError(400, "There are no ads here, so no ad rewards either"));

        // ---- Loadout ----
        JsonObject Skins(JsonObject player) => player.Obj("Skins");
        string Owned(JsonObject player, string id) => economy.Owns(player, id) ? id : throw new ApiError(400, "You don't own that");
        Player("/player/skins/character/equip/list", (player, fields) => { Skins(player)["EquippedCharacterSkin"] = Owned(player, fields["skinId"]); return Skins(player); });
        Player("/player/skins/character/equip/champion", (player, fields) =>
        {
            Skins(player).Obj("EquippedChampionSkins")[player.Obj("Champions").Str("SelectedChampion")!] = Owned(player, fields["skinId"]);
            return Skins(player);
        });
        Player("/player/skins/character/equip/weapon", (player, fields) =>
        {
            var ids = fields.Json<JsonArray>("ids");
            if (ids.Count > 50) throw new ApiError(400, "Too many skins");
            JsonArray equipped = [.. ids.Select(id => (JsonNode)Owned(player, Text(id)))];
            Skins(player)["EquippedWeaponSkins"] = equipped;
            return equipped;
        });
        Player("/player/emotes/character/update", (player, fields) =>
        {
            var wanted = fields.Json<JsonObject>("emotes").List("data");
            if (wanted.Count > 8) throw new ApiError(400, "There are 8 emote slots");
            Skins(player)["EquippedEmotes"] = new JsonArray([.. wanted.Select(id => Text(id) is { Length: > 0 } emote ? (JsonNode)Owned(player, emote) : null)]);
            return true;
        });
        Player("/player/skins/compensation", (_, _) => new JsonObject { ["gems"] = 0, ["convertedChampions"] = new JsonArray(), ["bonusProducts"] = new JsonArray() });
        Player("/player/skins/compensation/claim", (_, _) => true);
        Player("/champions/equip", (player, fields) => { player.Obj("Champions")["SelectedChampion"] = Owned(player, fields["championId"]); return true; });
        Player("/champions/upgrade", (player, fields) => { economy.Upgrade(player, fields["championId"], fields.Int("levelsToAdd")); return true; });
        Player("/equipment/upgradeItem", (player, fields) => { economy.Upgrade(player, fields["itemId"], fields.Int("levelsToAdd")); return true; });

        void Equip(JsonObject player, JsonObject item)
        {
            var equipment = player.Obj("Equipment");
            var (list, prefix, slots) = item.Int("Type") switch
            {
                0 => ("EquippedWeapons", "lol.1v1.weapons.", equipment.Int("AvailableWeaponSlots")),
                1 => ("EquippedArmor", "lol.1v1.armors.", equipment.Int("AvailableArmorSlots")),
                _ => throw new ApiError(400, "Only weapons and armor can be equipped")
            };
            var slot = item.Int("Slot");
            var id = item.Str("ItemId") ?? "";
            if (slot < 0 || slot >= slots) throw new ApiError(400, "No such slot");
            if (id != "" && !Owned(player, id).StartsWith(prefix)) throw new ApiError(400, "That doesn't go in this slot");
            var equipped = equipment.List("Loadouts")[equipment.Int("EquippedLoadout")]!.List(list);
            while (equipped.Count <= slot) equipped.Add("");
            equipped[slot] = id;
        }
        JsonObject Loadout(JsonObject player, Fields fields) =>
            player.Obj("Equipment").List("Loadouts").ElementAtOrDefault(fields.Int("chosenLoadout")) as JsonObject ?? throw new ApiError(400, "No such loadout");
        Player("/equipment/equipItem", (player, fields) => { Equip(player, fields.Json<JsonObject>("item")); return true; });
        Player("/equipment/updateLoadout", (player, fields) =>
        {
            foreach (var item in fields.Json<JsonArray>("itemProperties").Take(20)) Equip(player, item as JsonObject ?? throw new ApiError(400, "itemProperties has the wrong shape"));
            return true;
        });
        Player("/equipment/changeLoadout", (player, fields) =>
        {
            Loadout(player, fields);
            player.Obj("Equipment")["EquippedLoadout"] = fields.Int("chosenLoadout");
            return "";
        });
        Player("/equipment/changeLoadoutName", (player, fields) =>
        {
            var name = fields["loadoutName"];
            if (name.Length > 30 || name.Contains('<')) throw new ApiError(400, "Loadout names are up to 30 characters, without <");
            Loadout(player, fields)["LoadoutName"] = name;
            return name;
        });

        // ---- Friends ----
        var friends = new Friends(players);
        Player("/friends", (player, _) => player.Obj("Friends"));
        Player("/friends/invite", (player, fields) => { friends.Invite(player, fields["friendId"]); return true; });
        Player("/friends/accept", (player, fields) => { friends.Accept(player, fields["friendId"]); return true; });
        Player("/friends/reject", (player, fields) => { friends.Forget(player, fields["friendId"]); return true; });
        Player("/friends/remove", (player, fields) => { friends.Forget(player, fields["friendId"]); return true; });
        Player("/friends/token", (player, _) => Friends.InviteLink(player));
        Player("/friends/add", (player, fields) => { friends.AddByLink(player, fields["friendId"], fields["token"]); return true; });
        Player("/friends/recentPlayers", (player, fields) => friends.Met(player, fields.Json<JsonArray>("players").Select(Text)));
        Player("/friends/friendData", (player, fields) => friends.Describe(player, fields.Find("ids") == null ? null : fields.Json<JsonArray>("ids").Select(Text)));

        // ---- What's on now, and things that are switched off ----
        Anyone("/battlePass/getActivePassConfig", () => seasons.Pass().ToJsonString());
        Anyone("/progressionEvents/getActiveEventConfig", () => seasons.Event().ToJsonString());
        Anyone("/albums/getActiveAlbumConfig", () => seasons.Album().ToJsonString());
        Anyone("/challenges/getChallengesData", () => """{"DailyChallenges":{},"SeasonalChallenges":{},"SeasonalDropDays":[]}""");
        Anyone("/challenges/getUserChallenges", () => """{"DailyChallengesData":{},"SeasonalChallengesData":{},"ClaimReceipts":[]}""");
        foreach (var path in new[] { "/leaderboards/getLeaderboardsData", "/leaderboards/checkForClaimableRewards", "/dailySpins/getDailySpinData", "/subscription/claimSubscriptionPrizes", "/player/guestLogin" })
            Anyone(path, () => "{}");
        foreach (var path in new[] { "/reports/reportUser", "/reports/autoReportUser" }) Anyone(path, () => "true");
    }

    public static void Rename(JsonObject player, string name)
    {
        name = name.Trim();
        // The game draws names as rich text, so < could restyle everyone's screen.
        if (name.Length is < 1 or > 20 || name.Any(c => char.IsControl(c) || c is '<' or '>')) throw new ApiError(400, "Names are 1 to 20 characters, without < or >");
        player.Obj("GeneralData")["Nickname"] = name;
    }

    static string Id(JsonObject player) => player.Obj("GeneralData").Str("ID")!;
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    static IResult Json(string json) => Results.Content(json, "application/json");
}
