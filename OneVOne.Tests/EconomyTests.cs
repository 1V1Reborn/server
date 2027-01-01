using System.Text.Json.Nodes;
using OneVOne;
using Xunit;

public class EconomyTests
{
    static readonly GameConfig Config = new();
    static readonly Seasons Seasons = new(Config);
    readonly Economy _economy = new(Config, Seasons, new Random(1));
    readonly JsonObject _player = NewPlayer.Create("me");

    int Coins => _player.Obj("GeneralData").Int("HardCurrency");
    int Tokens => _player.Obj("GeneralData").Int("LoLTokens");
    void Pay(int coins, int tokens) { _player.Obj("GeneralData").Change("HardCurrency", coins); _player.Obj("GeneralData").Change("LoLTokens", tokens); }
    static JsonObject Match(string result, int placement = 1) => new()
    {
        ["ModeName"] = "1v1", ["MatchResult"] = result, ["Placement"] = placement, ["PlayerCount"] = 2, ["GameModeMaxPlayers"] = 2,
        ["KillCount"] = 3, ["DeathCount"] = 1, ["IsComp"] = true, ["ShouldUpdateBattlePass"] = true
    };

    [Theory]
    [InlineData("round((floor(({0}+5)/3)*210-180)*0.7)", 0, 21)]
    [InlineData("round(((20*floor(({0}+2)/3)^2+5*floor(({0}+2)/3))-(20*floor(({0}+2)/3)^2+5*floor(({0}+2)/3))*0.2+20)/4)", 4, 23)]
    [InlineData("2^3^2-1", 0, 511)]
    public void Formulas_match_the_games_own_maths(string formula, int level, int expected) => Assert.Equal(expected, Formula.Evaluate(formula, level));

    [Theory]
    [InlineData("ProductsV8", "StoreSettingsV11")] // 4.630
    [InlineData("ProductsV9", "StoreSettingsV13")] // 4.720
    public void Every_game_version_gets_skins_and_a_shop(string products, string store)
    {
        Assert.NotEmpty(Config.Active(products, "ProductsID").Obj("skins_data"));
        Assert.All(Config.Active(store, "StoreSettingsID")["store_products"]!.AsArray(), group => Assert.NotEmpty(group!["DailyProducts"]!.AsArray()));
    }

    [Fact]
    public void Only_the_old_version_has_a_shop_without_champions()
    {
        var bundles = Config.Active("ProductsV9", "ProductsID").Obj("bundle_packs_data");
        JsonArray[] Days(string store) => [.. Config.Active(store, "StoreSettingsID")["store_products"]!.AsArray().SelectMany(group => group!["DailyProducts"]!.AsArray()).Select(day => day!.AsArray())];
        int Champions(JsonArray[] days) => days.Sum(day => day.Count(item => $"{item!["product_id"]} {bundles[(string)item["product_id"]!]?.ToJsonString()}".Contains("lol.1v1.champions.")));

        var (old, current) = (Days("StoreSettingsV11"), Days("StoreSettingsV13"));
        Assert.Equal(0, Champions(old));
        Assert.NotEqual(0, Champions(current));
        // Nothing else went missing, and no day is left empty.
        Assert.Equal(current.Sum(day => day.Count) - Champions(current), old.Sum(day => day.Count));
        Assert.Equal(current.Count(day => day.Count > 0), old.Count(day => day.Count > 0));
    }

    [Theory]
    [InlineData(true)] // 4.630
    [InlineData(false)]
    public void Only_the_old_version_has_boxes_without_champions(bool old)
    {
        // These two have missing contents in every version.
        string[] broken = ["lol.1v1.lolbox.supreme_seeker_chance", "lol.1v1.lolbox.capsule_allcards_new"];
        var champions = 0;
        foreach (var box in Config.Active("LootBoxesGachaV2", "LootBoxesGachaId").Obj("LootBoxes").Select(b => b.Key).Except(broken))
            for (var i = 0; i < 10; i++)
            {
                var player = NewPlayer.Create("me");
                // With one champion owned, boxes can also give cards for it.
                player.Obj("Champions").Obj("OwnedChampions").TryAdd("lol.1v1.champions.quick", new JsonObject { ["Level"] = 0 });
                player["NoChampions"] = old;
                _economy.Give(player, new JsonObject { ["RewardType"] = "Product", ["ProductID"] = box }, "tx");
                var rewards = _economy.RememberedBox(player, "tx", box);
                Assert.True(rewards.Count > 0, $"{box} was empty");
                champions += rewards.Count(r => r!.Str("ProductID")?.StartsWith("lol.1v1.champions.") == true);
            }
        if (old) Assert.Equal(0, champions); else Assert.NotEqual(0, champions);
    }

    [Fact]
    public void Giving_everything_leaves_nothing_to_unlock()
    {
        for (var i = 0; i < 2; i++) _economy.GiveEverything(_player);
        Assert.Equal(6, _economy.Collection(_player).Count());
        Assert.All(_economy.Collection(_player), shelf => Assert.Equal(shelf.Total, shelf.Owned));
        Assert.Equal((Economy.Rich, Economy.Rich), (Coins, Tokens));
        Assert.Contains("max level", Assert.Throws<ApiError>(() => _economy.Upgrade(_player, "lol.1v1.weapons.scar", 1)).Message);
        Assert.Contains("max level", Assert.Throws<ApiError>(() => _economy.Upgrade(_player, "lol.1v1.champions.quick", 1)).Message);
    }

    [Fact]
    public void Every_box_spin_and_reward_in_the_config_can_be_handed_out()
    {
        // These point at parts the captured config doesn't have, so they have to refuse instead of charging for nothing.
        string[] broken = ["lol.1v1.lolbox.supreme_seeker_chance", "lol.1v1.lolbox.capsule_allcards_new"];
        var rich = NewPlayer.Create("me");
        rich.Obj("GeneralData")["LoLTokens"] = 1000;
        foreach (var box in broken) Assert.Throws<ApiError>(() => _economy.Buy(rich, box, "LT"));
        var boxes = Config.Active("LootBoxesGachaV2", "LootBoxesGachaId")["LootBoxes"]!.AsObject().Select(b => b.Key).Where(b => !broken.Contains(b));
        var empty = new List<string>();
        foreach (var box in boxes)
            foreach (var trophies in new[] { 0, 1000, 5000 })
            {
                var player = NewPlayer.Create("me");
                _economy.AddTrophies(player, trophies);
                for (var i = 0; i < 5; i++) _economy.Give(player, new JsonObject { ["RewardType"] = "Product", ["ProductID"] = box }, "tx");
                if (_economy.RememberedBox(player, "tx", box).Count == 0) empty.Add($"{box}@{trophies}");
            }

        Assert.True(empty.Count == 0, "Empty boxes: " + string.Join(" ", empty));

        var rewards = new List<JsonNode>();
        void Collect(JsonNode? node)
        {
            if (node is JsonArray list) foreach (var item in list) Collect(item);
            if (node is not JsonObject found) return;
            if (found.Str("RewardType") is { } type && type is not ("EquipmentUnlock" or "ModeUnlock") && !found.ContainsKey("Weight")) rewards.Add(found);
            foreach (var (_, value) in found) Collect(value);
        }
        Collect(Config.Active("RankRoadV3", "RankRoadID"));
        Collect(Config.Active("ProgressionEventsConfigV2", "ProgressionEventsID"));
        Collect(Config.Active("AlbumsV3", "AlbumSettingsID")["albums"]);
        Collect(Config.Active("AlbumsV3", "AlbumSettingsID")["sets"]);
        Collect(Config.Active("ProductsV9", "ProductsID")["bundle_packs_data"]);
        foreach (var pass in Config.Active("BattlePassV4", "BattlePassID")["pass_list"]!.AsArray())
            foreach (var tier in pass!["battle_pass"]!["tiers"]!.AsArray())
                foreach (var id in tier!.List("free_rewards").Concat(tier!.List("premium_rewards")))
                    rewards.Add(new JsonObject { ["RewardType"] = "Product", ["ProductID"] = (string)id! });
        Assert.True(rewards.Count > 500, $"only found {rewards.Count}");
        var failed = new SortedSet<string>();
        foreach (var reward in rewards)
        {
            var player = NewPlayer.Create("me");
            try
            {
                _economy.Give(player, reward.DeepClone(), "tx");
                foreach (var spin in player.Obj("Inventory").List("Spins").ToList()) Assert.NotEmpty(_economy.ClaimSpins(player, "tx", spin!.Str("LootBoxId")!));
            }
            catch (ApiError) { failed.Add($"{reward.GetPath()} {reward.Str("ProductID")}"); }
        }
        // Only shop bundles may have gaps, and those have to refuse the sale.
        Assert.All(failed, f => Assert.Contains("bundle_packs_data", f));
        var bundles = Config.Active("ProductsV9", "ProductsID")["bundle_packs_data"]!.AsObject().Select(b => b.Key).Where(id => failed.Any(f => f.Contains($"'{id}'"))).ToList();
        Assert.NotEmpty(bundles);
        foreach (var bundle in bundles)
            foreach (var currency in new[] { "LC", "LT" })
                Assert.Throws<ApiError>(() => _economy.Buy(rich, bundle, currency));
    }

    [Fact]
    public void Buying_uses_the_servers_price_and_refuses_what_you_cant_afford()
    {
        Assert.Throws<ApiError>(() => _economy.Buy(_player, "lol.1v1.lolbox.massive", "LT"));
        Pay(0, 10_000);
        var price = Config.Active("ProductsV9", "ProductsID")["lootbox_gacha_data"]!["lol.1v1.lolbox.massive"]!["Prices"]!.Int("LT");
        Assert.True(price > 0);
        var bought = _economy.Buy(_player, "lol.1v1.lolbox.massive", "LT");
        var won = bought["PurchaseData"]!.AsArray().Where(r => r!.Str("RewardType") == "LOLTokens").Sum(r => r!.Int("Amount"));
        Assert.Equal(10_000 - price + won, Tokens);
        Assert.Throws<ApiError>(() => _economy.Buy(_player, "lol.1v1.champions.sentinel", "RM"));
        Assert.Throws<ApiError>(() => _economy.BuyMany(_player, [new JsonObject { ["id"] = "lol.1v1.lolbox.massive", ["count"] = -5 }], "LT"));
    }

    [Fact]
    public void Upgrades_cost_coins_and_cards()
    {
        const string scar = "lol.1v1.weapons.scar";
        Assert.Throws<ApiError>(() => _economy.Upgrade(_player, scar, 1));
        Pay(50, 0);
        _player.Obj("Equipment").Obj("UpgradeCards")[scar] = 13;
        _economy.Upgrade(_player, scar, 2);
        Assert.Equal(3, _player.Obj("Equipment").Obj("Equipment")[scar]!.Int("Level"));
        Assert.Equal((0, 0), (Coins, _player.Obj("Equipment").Obj("UpgradeCards").Int(scar)));
    }

    [Fact]
    public void Winning_gives_trophies_pass_xp_and_a_box_that_opens_after_its_timer()
    {
        _economy.FinishMatch(_player, Match("win"));
        var road = _player.Obj("RankRoad").Obj("AccountRoad");
        Assert.Equal(20, road.Int("XP"));
        Assert.Equal(10, _economy.RefreshPass(_player).Obj("Seasons").Obj(Seasons.Pass().Str("current_season")!).Int("XP"));
        Assert.Equal(1, _player.Obj("GeneralData").Obj("Stats").Obj("Victories").Int("1v1"));

        _economy.EarnMatchBox(_player, 1);
        var slot = _player.Obj("Inventory").List("LootBoxes")[0]!;
        Assert.Throws<ApiError>(() => _economy.OpenSlot(_player, 0, null));
        _economy.StartUnlock(_player, 0);
        Assert.Throws<ApiError>(() => _economy.OpenSlot(_player, 0, null));
        slot["StartUnlockTimestamp"] = DateTimeOffset.UtcNow.AddHours(-13).ToUnixTimeMilliseconds();
        Assert.NotEmpty(_economy.OpenSlot(_player, 0, null));
        Assert.Null(_player.Obj("Inventory").List("LootBoxes")[0]);
    }

    [Fact]
    public void Leaving_or_losing_never_pays_trophies()
    {
        var quit = Match("win");
        quit["LeftMidGame"] = true;
        _economy.FinishMatch(_player, quit);
        _economy.FinishMatch(_player, Match("loss", 2));
        Assert.Equal(0, _player.Obj("RankRoad").Obj("AccountRoad").Int("XP"));
    }

    [Fact]
    public void Rewards_can_only_be_claimed_once()
    {
        _economy.AddTrophies(_player, 10);
        _economy.ClaimRoad(_player, "Tokens1");
        Assert.Equal(15, Tokens);
        Assert.Throws<ApiError>(() => _economy.ClaimRoad(_player, "Tokens1"));

        var pass = Seasons.Pass();
        var first = (string)pass["battle_pass"]!["tiers"]![0]!["free_rewards"]![0]!;
        _economy.RefreshPass(_player);
        _economy.ClaimPass(_player, pass.Str("current_season")!, 0, false, first);
        Assert.Throws<ApiError>(() => _economy.ClaimPass(_player, pass.Str("current_season")!, 0, false, first));
        Assert.Throws<ApiError>(() => _economy.ClaimPass(_player, pass.Str("current_season")!, 1, false, "lol.1v1.tokens.pack.05"));

        var current = Seasons.Event();
        _economy.AddEventXp(_player, current.Str("event_id")!, int.MaxValue);
        _economy.ClaimEvent(_player, current.Str("event_id")!, 0, "tx");
        Assert.Throws<ApiError>(() => _economy.ClaimEvent(_player, current.Str("event_id")!, 0, "tx"));
    }
}
