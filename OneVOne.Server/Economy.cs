using System.Text.Json.Nodes;

namespace OneVOne;

/// <summary>Everything that gives, sells or upgrades something. Each method edits the player it's given; the caller saves it.</summary>
sealed class Economy
{
    const int RememberedBoxes = 30;
    public const int Rich = 9_999_999;
    readonly JsonObject _boxes, _spins, _xpGain;
    readonly JsonArray _road;
    readonly Dictionary<string, JsonObject> _products = [];
    readonly JsonObject _upgradeCosts;
    readonly Seasons _seasons;
    readonly Random _random;

    public Economy(GameConfig config, Seasons seasons, Random? random = null)
    {
        _seasons = seasons;
        _random = random ?? Random.Shared;
        _boxes = config.Active("LootBoxesGachaV2", "LootBoxesGachaId");
        _spins = config.Active("LootBoxesDataV2", "LootBoxesId");
        _xpGain = config.Active("RankXPGainPerGameMode", "RankXPGainPerGameModeId");
        _road = config.Active("RankRoadV3", "RankRoadID")["account_road_data"]!["tiers"]!.AsArray();
        _upgradeCosts = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "UpgradeCosts.json")))!.AsObject();
        var groups = config.Active("ProductsV9", "ProductsID").Where(g => g.Key.EndsWith("_data")).Select(g => g.Value).OfType<JsonObject>()
            .Append(config.Active("ChampionsConfig", "ChampionsID")["products"]!.AsObject());
        foreach (var (id, product) in groups.SelectMany(g => g))
            if (product is JsonObject details) _products[id] = details;
    }

    static JsonObject Reward(string type, string? id, int amount, string tx) =>
        new() { ["RewardType"] = type, ["ProductID"] = id, ["Amount"] = amount, ["RewardInfo"] = "", ["TransactionID"] = tx };

    public static string NewId() => Guid.NewGuid().ToString();
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static bool IsBox(string id) => id.StartsWith("lol.1v1.lolbox.");
    static bool IsSpin(string id) => id.StartsWith("lol.1v1.lootbox.");

    static JsonObject Money(JsonObject player) => player.Obj("GeneralData");
    static string Wallet(string currency) => currency == "LC" ? "HardCurrency" : "LoLTokens";

    static void Charge(JsonObject player, string currency, long amount)
    {
        if (amount < 0 || Money(player).Int(Wallet(currency)) < amount) throw new ApiError(400, "Not enough currency");
        Money(player).Change(Wallet(currency), (int)-amount);
    }

    // ---- Ownership and rewards ----

    public bool Owns(JsonObject player, string id)
    {
        var skins = player.Obj("Skins");
        return id.Split('.') switch
        {
            // A champion's default skin comes with the champion.
            [_, _, "playerskins", ..] => skins.List("CharacterSkins").Has(id)
                || player.Obj("Champions").Obj("OwnedChampions").Any(c => _products.GetValueOrDefault(c.Key)?.Str("default_skin") == id),
            [_, _, "weaponskins", ..] => skins.List("WeaponSkins").Has(id),
            [_, _, "playeremotes" or "playerstickers", ..] => skins.List("OwnedEmotes").Has(id),
            [_, _, "champions", ..] => player.Obj("Champions").Obj("OwnedChampions").ContainsKey(id),
            [_, _, "weapons" or "armors", ..] => player.Obj("Equipment").Obj("Equipment").ContainsKey(id),
            [_, _, "bundlepacks", ..] => player.Obj("GeneralData").List("NonconsumablePacks").Has(id),
            _ => false
        };
    }

    /// <summary>Everyone on 4.630 has Neko Nova. Opening a newer version takes her off, because it can't draw her.</summary>
    public static void ShowNekoNova(JsonObject player, bool show)
    {
        var skins = player.Obj("Skins");
        if (show) { skins.List("CharacterSkins").AddOnce(GameConfig.NekoNova); return; }
        skins.List("CharacterSkins").RemoveAll(id => (string?)id == GameConfig.NekoNova);
        if (skins.Str("EquippedCharacterSkin") == GameConfig.NekoNova) skins["EquippedCharacterSkin"] = "lol.1v1.playerskins.pack.quick.default";
    }

    /// <summary>Applies one reward. Boxes are opened on the spot, and their contents are remembered because the client asks for them afterwards.</summary>
    public void Give(JsonObject player, JsonNode reward, string tx)
    {
        var id = reward.Str("ProductID") ?? "";
        var amount = reward.Int("Amount");
        switch (reward.Str("RewardType"))
        {
            case "LOLCoins": Money(player).Change("HardCurrency", amount); break;
            case "LOLTokens": Money(player).Change("LoLTokens", amount); break;
            case "BPExp": AddPassXp(player, amount); break;
            case "EventXP": AddEventXp(player, id, amount); break;
            case "RemoveAds": Money(player).Obj("Premium")["AdsDisabled"] = true; break;
            case "Blueprints":
                (id.StartsWith("lol.1v1.champions.") ? player.Obj("Champions").Obj("ChampionShards") : player.Obj("Equipment").Obj("UpgradeCards")).Change(id, amount);
                break;
            case "Spin": AddSpin(player, id, Math.Max(1, amount), tx); break;
            case "Product" or "Equipment":
                for (var i = 0; i < Math.Max(1, amount); i++) GiveProduct(player, id, tx, reward);
                break;
        }
    }

    void GiveProduct(JsonObject player, string id, string tx, JsonNode? reward = null)
    {
        var product = _products.GetValueOrDefault(id);
        var skins = player.Obj("Skins");
        switch (id.Split('.'))
        {
            case [_, _, "playerskins", ..]: skins.List("CharacterSkins").AddOnce(id); break;
            case [_, _, "weaponskins", ..]: skins.List("WeaponSkins").AddOnce(id); break;
            case [_, _, "playeremotes" or "playerstickers", ..]: skins.List("OwnedEmotes").AddOnce(id); break;
            case [_, _, "coins", ..]: Money(player).Change("HardCurrency", product?.Int("Amount") ?? 0); break;
            case [_, _, "tokens", ..]: Money(player).Change("LoLTokens", product?.Int("Amount") ?? 0); break;
            case [_, _, "weapons" or "armors", ..]:
                player.Obj("Equipment").Obj("Equipment").TryAdd(id, new JsonObject { ["Level"] = product?.Int("BaseLevel", 1) ?? 1 });
                break;
            case [_, _, "champions", ..]:
                player.Obj("Champions").Obj("OwnedChampions").TryAdd(id, new JsonObject { ["Level"] = 0 });
                break;
            case [_, _, "album", ..]: AddSticker(player, id); break;
            case [_, _, "lolbox", ..]:
                var contents = OpenBox(player, id, RankLevel(player), tx);
                if (reward != null) reward["ExtraData"] = contents.DeepClone();
                break;
            case [_, _, "lootbox", ..]: AddSpin(player, id, 1, tx); break;
            case [_, _, "bundlepacks", ..] when product != null:
                if (product.Flag("IsNonconsumable")) Money(player).List("NonconsumablePacks").AddOnce(id);
                foreach (var item in product.List("BundlePackRewards")) Give(player, item!.DeepClone(), tx);
                break;
            case [_, _, "battle", "pass", "premium"]: PassSeason(player)["IsPremium"] = true; AddPassXp(player, 0); break;
            case [_, _, "battle", "pass", "tier", ..]: RaiseTiers(player, product?.Int("Amount") ?? 1); break;
            default: throw new ApiError(400, $"Don't know how to give out '{id}'");
        }
    }

    // ---- Admin ----

    static string? Shelf(string id) => id.Split('.') is not [_, _, var kind, ..] ? null : kind switch
    {
        "champions" => "Champions",
        "playerskins" => "Skins",
        "weapons" => "Weapons",
        "weaponskins" => "Weapon skins",
        "armors" => "Armor",
        "playeremotes" or "playerstickers" => "Emotes",
        _ => null
    };

    /// <summary>How much of everything that can be kept this player has.</summary>
    public IEnumerable<(string Shelf, int Owned, int Total)> Collection(JsonObject player) =>
        _products.Keys.GroupBy(Shelf).Where(g => g.Key != null).Select(g => (g.Key!, g.Count(id => Owns(player, id)), g.Count()));

    /// <summary>Every item at max level, the premium pass, and plenty of money. Trophies and album stickers stay as they are.</summary>
    public void GiveEverything(JsonObject player)
    {
        foreach (var id in _products.Keys.Where(id => Shelf(id) != null)) GiveProduct(player, id, "admin");
        foreach (var (_, item) in player.Obj("Equipment").Obj("Equipment")) item!["Level"] = _upgradeCosts["equipment"]!.AsArray().Count + 1;
        foreach (var (_, champion) in player.Obj("Champions").Obj("OwnedChampions")) champion!["Level"] = _upgradeCosts["champions"]!.AsArray().Count;
        GiveProduct(player, "lol.1v1.battle.pass.premium", "admin");
        foreach (var wallet in new[] { Wallet("LC"), Wallet("LT") }) Money(player)[wallet] = Math.Max(Rich, Money(player).Int(wallet));
    }

    public static int Trophies(JsonObject player) => Road(player).Int("XP");

    // ---- Loot boxes ----

    T Pick<T>(IReadOnlyList<T> options, Func<T, double> weight)
    {
        var roll = _random.NextDouble() * options.Sum(weight);
        foreach (var option in options)
            if ((roll -= weight(option)) < 0) return option;
        return options[^1];
    }

    bool Chance(JsonNode source) => _random.NextDouble() * 100 < source.Number("Probability", 100);

    JsonNode Configuration(JsonNode distribution, int level)
    {
        if (distribution["Configuration"] is { } direct) return direct;
        var byRank = _boxes["ConfigurationsByRank"]![distribution.Str("ConfigurationID") ?? ""]?.AsArray() ?? throw new ApiError(500, "The box config is missing a part");
        return byRank[Math.Min(level, byRank.Count - 1)]!;
    }

    JsonObject BoxConfig(string id) =>
        (_seasons.Album()["capsules_overrides"]?[id] ?? _boxes["LootBoxes"]![id])?.AsObject() ?? throw new ApiError(404, $"No box called '{id}'");

    /// <summary>What a pool can still give this player.</summary>
    List<string> PoolItems(JsonObject player, JsonObject box, JsonNode entry, HashSet<string> locked)
    {
        var pool = entry["Pool"]?.AsArray();
        if (pool == null && entry.Str("PoolID") is { } name)
            pool = _boxes["Pools"]![name]?.AsArray()
                ?? (_boxes["PoolsWithWeights"]![name]?.AsArray() is { } weighted ? Pick([.. weighted.Nodes], p => p!.Number("Weight"))!["Pool"]!.AsArray() : null);
        var allowLocked = box.Flag("IncludeLockedItems") || box.Flag("IncludeLockedItemsInPools");
        return [.. (pool ?? []).Select(item => (string)item!).Where(id => !(player.Flag("NoChampions") && id.StartsWith("lol.1v1.champions.")) && (allowLocked || !locked.Contains(id)) && (box.Flag("IncludeOwnedItemsInPools") || !Owns(player, id)))];
    }

    JsonArray OpenBox(JsonObject player, string id, int level, string tx)
    {
        var noChampions = player.Flag("NoChampions");
        // This one holds nothing but champions, so it gives a Supreme Box's contents instead.
        var box = BoxConfig(noChampions && id == "lol.1v1.lolbox.mystery_champion" ? "lol.1v1.lolbox.supreme" : id);
        var locked = LockedEquipment(player);
        var rewards = new JsonArray();
        foreach (var content in box.List("Contents"))
        {
            if (!Chance(content!)) continue;
            var config = Configuration(Pick([.. content!.List("Distribution").Nodes], d => d!.Number("Weight"))!, level);
            if (!Chance(config)) continue;
            var options = config.List("Distribution").Nodes.Select(entry => (Entry: entry, Items: entry.Str("RewardType") == "Product" ? PoolItems(player, box, entry, locked) : []))
                .Where(o => o.Entry.Str("RewardType") != "Product" || o.Items.Count > 0)
                .Where(o => !noChampions || o.Entry.Str("BlueprintsType") != "Champions").ToList();
            if (options.Count == 0) continue;
            var (chosen, items) = Pick(options, o => o.Entry.Number("Weight"));
            int Amount(string kind) => box.Str($"Min{kind}Formula") is { } min && box.Str($"Max{kind}Formula") is { } max
                ? _random.Next(Formula.Evaluate(min, level), Formula.Evaluate(max, level) + 1)
                : _random.Next(config.Int("Min"), config.Int("Max") + 1);

            switch (chosen.Str("RewardType"))
            {
                case "LOLCoins":
                    rewards.Add(Reward("LOLCoins", null, Amount("LolCoins"), tx));
                    break;
                case "Blueprints":
                    var champions = chosen.Str("BlueprintsType") == "Champions";
                    AddUpgradeCards(player, rewards, chosen, champions, Amount(champions ? "ChampionsBlueprints" : "Blueprints"), tx);
                    break;
                case "Product":
                    for (var i = Math.Max(1, config.Int("Max", 1)); i > 0 && items.Count > 0; i--)
                    {
                        var item = items[_random.Next(items.Count)];
                        if (!box.Flag("IncludeOwnedItemsInPools")) items.Remove(item);
                        rewards.Add(Reward("Product", item, 1, tx));
                    }
                    break;
            }
        }
        foreach (var reward in rewards) Give(player, reward!, tx);
        var remembered = player.List("OpenedBoxes");
        remembered.Add(new JsonObject { ["Tx"] = tx, ["Box"] = id, ["Rewards"] = rewards.DeepClone() });
        while (remembered.Count > RememberedBoxes) remembered.RemoveAt(0);
        return rewards;
    }

    void AddUpgradeCards(JsonObject player, JsonArray rewards, JsonNode entry, bool champions, int total, string tx)
    {
        var owned = champions ? player.Obj("Champions").Obj("OwnedChampions") : player.Obj("Equipment").Obj("Equipment");
        var candidates = entry["BlueprintIds"]?.AsArray().Select(id => (string)id!).ToArray()
            ?? [.. owned.Where(item => CostOf(item.Key, item.Value!.Int("Level")) != null).Select(item => item.Key)];
        if (candidates.Length == 0 || total <= 0) return;
        _random.Shuffle(candidates);
        var kinds = Math.Min(Math.Min(candidates.Length, total), _random.Next(entry.Int("ItemAmountMin", 1), entry.Int("ItemAmountMax", 1) + 1));
        for (var i = 0; i < kinds; i++) rewards.Add(Reward("Blueprints", candidates[i], total / kinds + (i < total % kinds ? 1 : 0), tx));
    }

    public JsonArray RememberedBox(JsonObject player, string tx, string boxId)
    {
        var opened = player.List("OpenedBoxes");
        var found = opened.Nodes.FirstOrDefault(o => o.Str("Tx") == tx && o.Str("Box") == boxId) ?? throw new ApiError(404, "That box wasn't opened");
        // A bundle can hold two of the same box, so the next question gets the other one.
        opened.Remove(found);
        opened.Add(found);
        return found["Rewards"]!.DeepClone().AsArray();
    }

    static JsonObject Slot(JsonObject player, int index)
    {
        var slots = player.Obj("Inventory").List("LootBoxes");
        return index >= 0 && index < slots.Count && slots[index] is JsonObject box ? box : throw new ApiError(400, "That box slot is empty");
    }

    JsonNode? ByRank(string? name, int level) =>
        name != null && _boxes["ConfigurationsByRank"]![name]?.AsArray() is { } list ? list[Math.Min(level, list.Count - 1)] : null;

    double UnlockMilliseconds(JsonNode slot)
    {
        var box = BoxConfig(slot.Str("LootboxId")!);
        var level = slot.Int("LootboxLevel");
        var hours = ByRank(box.Str("UnlockTimeID"), level)?.Number("UnlockTimeHours")
            ?? (box.Str("UnlockTimeHoursFormula") is { } formula ? Formula.Evaluate(formula, level) : box.Number("UnlockTimeHours", 5));
        return hours * 3_600_000;
    }

    double MillisecondsLeft(JsonNode slot) =>
        slot.Number("StartUnlockTimestamp") is > 0 and var start ? Math.Max(0, start + UnlockMilliseconds(slot) - Now) : UnlockMilliseconds(slot);

    /// <summary>Starts queued boxes whose turn came while nobody was looking.</summary>
    public void RefreshQueue(JsonObject player)
    {
        var inventory = player.Obj("Inventory");
        var queue = inventory.List("LootBoxesQueue");
        var slots = inventory.List("LootBoxes");
        while (queue.Count > 0)
        {
            var free = slots.OfType<JsonObject>().Where(s => s.Number("StartUnlockTimestamp") > 0).Select(s => s.Number("StartUnlockTimestamp") + UnlockMilliseconds(s)).DefaultIfEmpty(Now).Max();
            if (free > Now) return;
            var index = (int)queue[0]!;
            queue.RemoveAt(0);
            if (slots[index] is JsonObject next) next["StartUnlockTimestamp"] = (long)free;
        }
    }

    public void StartUnlock(JsonObject player, int index)
    {
        RefreshQueue(player);
        if (player.Obj("Inventory").List("LootBoxes").Any(s => s?.Number("StartUnlockTimestamp") > 0 && MillisecondsLeft(s) > 0)) throw new ApiError(400, "Another box is already unlocking");
        var slot = Slot(player, index);
        if (slot.Number("StartUnlockTimestamp") > 0) throw new ApiError(400, "That box is already unlocked");
        slot["StartUnlockTimestamp"] = Now;
    }

    public void QueueUnlock(JsonObject player, int index)
    {
        RefreshQueue(player);
        var queue = player.Obj("Inventory").List("LootBoxesQueue");
        if (Slot(player, index).Number("StartUnlockTimestamp") > 0 || queue.Any(q => (int)q! == index)) throw new ApiError(400, "That box is already on its way");
        if (queue.Count >= player.Obj("Inventory").Int("MaxLootBoxesQueues")) throw new ApiError(400, "The queue is full");
        queue.Add(index);
        RefreshQueue(player);
    }

    public JsonArray OpenSlot(JsonObject player, int index, int? tokens)
    {
        RefreshQueue(player);
        var slot = Slot(player, index);
        var left = MillisecondsLeft(slot);
        if (tokens is { } offered)
        {
            var box = BoxConfig(slot.Str("LootboxId")!);
            var full = ByRank(box.Str("GemsToOpenID"), slot.Int("LootboxLevel"))?.Int("GemsToOpen") ?? box.Int("GemsToOpen", 100);
            // The client works the price out a moment before we do, and takes what it worked out off its own balance.
            var price = (int)Math.Ceiling(full * left / UnlockMilliseconds(slot));
            if (offered < price - 1) throw new ApiError(400, $"That costs {price}");
            Charge(player, "LT", Math.Max(0, offered));
        }
        else if (left > 0) throw new ApiError(400, "That box is still locked");

        var inventory = player.Obj("Inventory");
        inventory.List("LootBoxes")[index] = null;
        foreach (var queued in inventory.List("LootBoxesQueue").Where(q => (int)q! == index).ToList()) inventory.List("LootBoxesQueue").Remove(queued);
        return OpenBox(player, slot.Str("LootboxId")!, slot.Int("LootboxLevel"), NewId());
    }

    public void EarnMatchBox(JsonObject player, int placement)
    {
        RefreshQueue(player);
        var slots = player.Obj("Inventory").List("LootBoxes");
        var free = slots.IndexOf(null);
        var chances = _boxes["EndOfMatchConfig"]!["DefaultLootBoxEarnChances"]!.AsArray();
        if (free < 0 || placement < 1 || placement > chances.Count || _random.NextDouble() * 100 >= (double)chances[placement - 1]!) return;
        var drop = Pick([.. _boxes["EndOfMatchConfig"]!["BoxRewardPoolsByRank"]![0]!["Distribution"]!.AsArray().Nodes], d => d!.Number("Weight"))!;
        slots[free] = new JsonObject
        {
            ["LootboxId"] = drop.Str("ProductID"), ["LootboxLevel"] = RankLevel(player), ["LootBoxGuid"] = NewId(), ["StartUnlockTimestamp"] = 0, ["TimeCutAmount"] = 0
        };
    }

    // ---- Spins ----

    void AddSpin(JsonObject player, string id, int amount, string tx)
    {
        if (_spins["LootBoxes"]![id] == null) throw new ApiError(404, $"No spin called '{id}'");
        player.Obj("Inventory").List("Spins").Add(new JsonObject { ["TransactionId"] = tx, ["LootBoxId"] = id, ["Amount"] = amount });
    }

    public JsonArray ClaimSpins(JsonObject player, string tx, string id)
    {
        var spins = player.Obj("Inventory").List("Spins");
        var spin = spins.Nodes.FirstOrDefault(s => s.Str("TransactionId") == tx && s.Str("LootBoxId") == id) ?? throw new ApiError(404, "No spins to claim");
        spins.Remove(spin);
        return [.. Enumerable.Range(0, Math.Max(1, spin.Int("Amount"))).Select(_ => RollSpin(player, id, tx))];
    }

    JsonObject RollSpin(JsonObject player, string id, string tx)
    {
        var spin = _spins["LootBoxes"]![id] ?? throw new ApiError(404, $"No spin called '{id}'");
        var options = spin.List("LootBoxProductsPools").Nodes.Where(p => _spins["Pools"]![p.Str("Pool")!] is JsonArray { Count: > 0 }).ToList();
        var pool = Pick(options, p => p!.Number("Weight"))!;
        var items = _spins["Pools"]![pool.Str("Pool")!]!.AsArray().Select(i => (string)i!).ToList();
        var fresh = items.Where(i => !Owns(player, i)).ToList();
        var won = fresh.Count > 0 ? fresh[_random.Next(fresh.Count)] : items[_random.Next(items.Count)];
        var refund = pool.Str("RefundId");
        GiveProduct(player, fresh.Count > 0 || refund == null ? won : refund, tx);
        return new JsonObject
        {
            ["upgradeCardsLoot"] = new JsonObject(),
            ["productsLoot"] = new JsonObject { [won] = new JsonObject { ["count"] = 1, ["isOwned"] = fresh.Count == 0, ["refundId"] = refund } },
            ["lootboxRewards"] = new JsonArray(), ["lootboxId"] = id, ["lolCredits"] = 0
        };
    }

    // ---- Shop ----

    public JsonObject Buy(JsonObject player, string id, string currency)
    {
        var tx = NewId();
        return new JsonObject { ["PurchaseData"] = BuyOne(player, id, currency, 1, tx).FirstOrDefault()?.DeepClone(), ["TransactionId"] = tx };
    }

    public JsonObject BuyMany(JsonObject player, JsonArray wanted, string currency)
    {
        var tx = NewId();
        if (wanted.Count is 0 or > 20) throw new ApiError(400, "Pick between 1 and 20 products");
        var bought = new JsonArray();
        foreach (var item in wanted)
        {
            var id = item?.Str("id") ?? throw new ApiError(400, "A product is missing its id");
            bought.Add(new JsonObject { ["productId"] = id, ["data"] = BuyOne(player, id, currency, item.Int("count", 1), tx) });
        }
        return new JsonObject { ["PurchaseData"] = bought, ["TransactionId"] = tx };
    }

    /// <summary>Charges the config's price, never the one the client sends. Returns what came out of each box or spin.</summary>
    JsonArray BuyOne(JsonObject player, string id, string currency, int count, string tx)
    {
        var product = _products.GetValueOrDefault(id) ?? throw new ApiError(404, $"No product called '{id}'");
        if (currency is not ("LC" or "LT") || product.Str("Currency") != currency) throw new ApiError(400, "That can't be bought with in-game currency");
        var price = product["Prices"]?.Int(currency) ?? 0;
        if (price <= 0) throw new ApiError(400, "That isn't for sale");
        if (count is < 1 or > 50) throw new ApiError(400, "Pick between 1 and 50");
        if (Owns(player, id)) throw new ApiError(400, "You already own that");
        Charge(player, currency, (long)price * count);

        var results = new JsonArray();
        for (var i = 0; i < count; i++)
        {
            if (IsSpin(id)) results.Add(RollSpin(player, id, tx));
            else if (!IsBox(id)) GiveProduct(player, id, tx);
            // Throwing undoes the charge. Happens when you own everything inside, or the captured config lost its contents.
            else if (OpenBox(player, id, RankLevel(player), tx) is { Count: > 0 } contents) results.Add(contents);
            else throw new ApiError(400, "There's nothing in that box for you");
        }
        return results;
    }

    // ---- Upgrades ----

    (int Coins, int Cards)? CostOf(string id, int level)
    {
        var champion = id.StartsWith("lol.1v1.champions.");
        var costs = _upgradeCosts[champion ? "champions" : "equipment"]!.AsArray();
        var step = champion ? level : level - 1;
        return step >= 0 && step < costs.Count ? ((int)costs[step]![0]!, (int)costs[step]![1]!) : null;
    }

    public void Upgrade(JsonObject player, string id, int levels)
    {
        var champion = id.StartsWith("lol.1v1.champions.");
        var owned = champion ? player.Obj("Champions").Obj("OwnedChampions") : player.Obj("Equipment").Obj("Equipment");
        var cards = champion ? player.Obj("Champions").Obj("ChampionShards") : player.Obj("Equipment").Obj("UpgradeCards");
        var item = owned[id] ?? throw new ApiError(400, "You don't own that");
        if (levels is < 1 or > 50) throw new ApiError(400, "Pick between 1 and 50 levels");
        for (; levels > 0; levels--)
        {
            var (coins, needed) = CostOf(id, item.Int("Level")) ?? throw new ApiError(400, "That's already at max level");
            if (cards.Int(id) < needed) throw new ApiError(400, "Not enough upgrade cards");
            Charge(player, "LC", coins);
            cards.Change(id, -needed);
            item.Change("Level", 1);
        }
    }

    // ---- Trophy road ----

    static JsonObject Road(JsonObject player) => player.Obj("RankRoad").Obj("AccountRoad");

    /// <summary>How many named ranks the player has passed. Box contents and timers scale with it.</summary>
    public int RankLevel(JsonObject player) => Math.Max(0, _road.Nodes.Count(t => t.Str("rank_id") != null && t.Int("xp") <= Road(player).Int("XP")) - 1);

    string RankId(JsonObject player) => _road.Nodes.Last(t => t.Str("rank_id") != null && t.Int("xp") <= Road(player).Int("XP")).Str("rank_id")!;

    HashSet<string> LockedEquipment(JsonObject player) =>
        [.. _road.Where(t => t!.Int("xp") > Road(player).Int("HighestXP")).SelectMany(t => t!.List("rewards"))
            .Where(r => r!.Str("RewardType") == "EquipmentUnlock").Select(r => r!.Str("ProductID")!)];

    /// <summary>Road rewards with the id the client uses: products get the rank they belong to on the end.</summary>
    IEnumerable<(int Xp, string Id, JsonNode Reward)> RoadRewards()
    {
        var rank = "";
        foreach (var tier in _road.Nodes)
        {
            rank = tier.Str("rank_id") ?? rank;
            foreach (var reward in tier.List("rewards").Nodes)
                if (reward.Str("RewardType") is not ("EquipmentUnlock" or "ModeUnlock"))
                    yield return (tier.Int("xp"), reward.Str("RewardType") == "Product" ? $"{reward.Str("ProductID")}_{rank}" : reward.Str("ProductID")!, reward);
        }
    }

    public void AddTrophies(JsonObject player, int amount)
    {
        var road = Road(player);
        var before = road.Int("HighestXP");
        road.Change("XP", amount);
        if (road.Int("XP") <= before) return;
        road["HighestXP"] = road.Int("XP");
        foreach (var (xp, id, reward) in RoadRewards().Where(r => r.Xp > before && r.Xp <= road.Int("XP")))
        {
            var available = reward.DeepClone();
            available["ProductID"] = id;
            road.List("AvailableRewards").Add(available);
        }
    }

    public JsonArray ClaimRoad(JsonObject player, string id)
    {
        var road = Road(player);
        var available = road.List("AvailableRewards").FirstOrDefault(r => r!.Str("ProductID") == id) ?? throw new ApiError(400, "That reward isn't ready");
        road.List("AvailableRewards").Remove(available);
        road.List("ClaimedRewards").Add(available);
        var reward = available.DeepClone();
        if (reward.Str("RewardType") == "Product") reward["ProductID"] = id[..id.LastIndexOf("_rank")];
        return GiveAll(player, [reward], NewId());
    }

    /// <summary>A lone box is answered with its contents, because that's what the client shows.</summary>
    JsonArray GiveAll(JsonObject player, JsonArray rewards, string tx)
    {
        foreach (var reward in rewards) Give(player, reward!, tx);
        return rewards is [{ } only] && only["ExtraData"] is JsonArray contents ? contents.DeepClone().AsArray() : rewards;
    }

    // ---- Battle pass ----

    JsonObject PassSeason(JsonObject player)
    {
        var season = player.Obj("BattlePass").Obj("Seasons").Obj(_seasons.Pass().Str("current_season")!);
        if (season.Count == 0)
        {
            season["IsFirstEngagement"] = true;
            season["XP"] = 0;
            season.List("ClaimedRewards");
            AddPassXp(player, 0);
        }
        return season;
    }

    public JsonObject RefreshPass(JsonObject player) { PassSeason(player); return player.Obj("BattlePass"); }
    public void EngagePass(JsonObject player) => PassSeason(player)["IsFirstEngagement"] = false;

    void AddPassXp(JsonObject player, int amount)
    {
        var tiers = _seasons.Pass()["battle_pass"]!["tiers"]!.AsArray();
        var season = PassSeason(player);
        season["XP"] = Math.Clamp(season.Int("XP") + amount, 0, tiers[^1]!.Int("xp"));
        var earned = new JsonArray();
        for (var tier = 0; tier < tiers.Count && tiers[tier]!.Int("xp") <= season.Int("XP"); tier++)
            foreach (var premium in season.Flag("IsPremium") ? new[] { false, true } : [false])
                if (tiers[tier]![premium ? "premium_rewards" : "free_rewards"] is JsonArray { Count: > 0 } rewards)
                    earned.Add(new JsonObject { ["Tier"] = tier, ["IsRewardPremium"] = premium, ["ProductId"] = (string)rewards[0]! });
        season["EarnedRewards"] = earned;
    }

    void RaiseTiers(JsonObject player, int count)
    {
        var tiers = _seasons.Pass()["battle_pass"]!["tiers"]!.AsArray();
        var xp = PassSeason(player).Int("XP");
        var next = tiers.Select(t => t!.Int("xp")).Where(t => t > xp).Take(count).DefaultIfEmpty(xp).Last();
        if (next == xp) throw new ApiError(400, "The pass is already finished");
        AddPassXp(player, next - xp);
    }

    public JsonObject ClaimPass(JsonObject player, string seasonId, int tier, bool premium, string id)
    {
        var season = player.Obj("BattlePass").Obj("Seasons")[seasonId] as JsonObject ?? throw new ApiError(400, "No such season");
        bool Same(JsonNode r) => r.Int("Tier") == tier && r.Flag("IsRewardPremium") == premium && r.Str("ProductId") == id;
        var earned = season.List("EarnedRewards").Nodes.FirstOrDefault(Same) ?? throw new ApiError(400, "That reward isn't ready");
        if (season.List("ClaimedRewards").Nodes.Any(Same)) throw new ApiError(400, "Already claimed");
        season.List("ClaimedRewards").Add(earned.DeepClone());

        var tx = NewId();
        JsonNode? shown = null;
        if (IsBox(id)) shown = OpenBox(player, id, RankLevel(player), tx);
        else if (IsSpin(id)) shown = RollSpin(player, id, tx);
        else GiveProduct(player, id, tx);
        return new JsonObject { ["userBattlePass"] = player.Obj("BattlePass").DeepClone(), ["reward"] = shown };
    }

    public JsonObject BuyPass(JsonObject player, string productId)
    {
        if (productId == "lol.1v1.battle.pass.premium" && PassSeason(player).Flag("IsPremium")) throw new ApiError(400, "You already own that");
        var product = _products.GetValueOrDefault(productId);
        if (product == null || !productId.StartsWith("lol.1v1.battle.pass.")) throw new ApiError(404, "No such pass product");
        var bought = Buy(player, productId, product.Str("Currency")!);
        bought["PurchaseData"] = player.Obj("BattlePass").DeepClone();
        return bought;
    }

    // ---- Weapon events ----

    static JsonObject Turn(JsonObject all, JsonObject current, string id) => all.Obj(current.Str(id)!).Obj("Occurences").Obj(current.Str("occurence_id")!);

    public void AddEventXp(JsonObject player, string id, int amount)
    {
        var current = _seasons.Event();
        // Finished events and bundles for other weeks give nothing, same as in the client.
        if (current.Str("event_id") != id || amount <= 0) return;
        var tiers = current.List("tiers");
        var progress = Turn(player.Obj("ProgressionEvents").Obj("Events"), current, "event_id");
        var before = progress.Int("XP");
        progress["XP"] = (int)Math.Min((long)before + amount, tiers[^1]!.Int("xp"));
        progress.List("ClaimedTiers");
        for (var i = 0; i < tiers.Count; i++)
            if (tiers[i]!.Int("xp") > before && tiers[i]!.Int("xp") <= progress.Int("XP"))
                progress.List("EarnedTiers").Add(new JsonObject { ["Tier"] = i, ["Rewards"] = tiers[i]!["rewards"]!.DeepClone() });
    }

    public JsonArray ClaimEvent(JsonObject player, string id, int tier, string tx)
    {
        var current = _seasons.Event();
        if (current.Str("event_id") != id) throw new ApiError(400, "That event is over");
        var progress = Turn(player.Obj("ProgressionEvents").Obj("Events"), current, "event_id");
        var earned = progress.List("EarnedTiers").FirstOrDefault(t => t!.Int("Tier") == tier) ?? throw new ApiError(400, "That tier isn't ready");
        progress.List("EarnedTiers").Remove(earned);
        progress.List("ClaimedTiers").Add(earned);
        return GiveAll(player, earned["Rewards"]!.DeepClone().AsArray(), tx);
    }

    // ---- Sticker albums ----

    void AddSticker(JsonObject player, string id)
    {
        var album = _seasons.Album();
        var set = album["album_data"]!["sets"]!.AsArray().Select(s => (string)s!).FirstOrDefault(s => _seasons.Set(s)?.List("collectibles").Has(id) == true);
        var owned = set == null ? null : Turn(player.Obj("UserAlbumsData").Obj("UserAlbums"), album, "album_id").Obj("UserSets").Obj(set).List("UserCollectibles");
        if (owned != null && !owned.Has(id)) owned.Add(id);
        else Money(player).Change("HardCurrency", _seasons.DuplicateSticker(id, RankLevel(player)));
    }

    public JsonArray ClaimStickers(JsonObject player, string? setId)
    {
        var album = _seasons.Album();
        var progress = Turn(player.Obj("UserAlbumsData").Obj("UserAlbums"), album, "album_id");
        var sets = album["album_data"]!["sets"]!.AsArray().Select(s => (string)s!).ToList();
        if (setId != null && !sets.Contains(setId)) throw new ApiError(404, "No such set");
        bool Done(string id) => _seasons.Set(id)!.List("collectibles").All(c => progress.Obj("UserSets").Obj(id).List("UserCollectibles").Has((string)c!));
        var claimed = setId == null ? progress : progress.Obj("UserSets").Obj(setId);
        if (claimed.Flag("ClaimedPrize")) throw new ApiError(400, "Already claimed");
        if (!(setId == null ? sets.All(Done) : Done(setId))) throw new ApiError(400, "It isn't complete yet");
        claimed["ClaimedPrize"] = true;
        var prizes = setId == null ? album["album_data"]!["album_rewards"]! : _seasons.Set(setId)!["set_rewards"]!;
        JsonArray rewards = [.. prizes.AsArray().Select(p => p!["reward_data"]!.DeepClone())];
        foreach (var reward in rewards) Give(player, reward!, NewId());
        return rewards;
    }

    // ---- Matches ----

    /// <summary>The same placement lookup the client does for its results screen.</summary>
    static int ByPlacement(JsonArray amounts, bool won, int placement, int players, int maxPlayers)
    {
        if (won || amounts.Count < 2) return (int)amounts[0]!;
        var spot = (int)Math.Round((double)placement / Math.Max(1, players) * maxPlayers);
        return (int)amounts[Math.Max(Math.Min(spot, amounts.Count), 2) - 1]!;
    }

    // shortcut: match results come from the players' own games, since there's no server simulation. Fine with friends, check both sides agree before opening it to strangers.
    public void FinishMatch(JsonObject player, JsonObject match)
    {
        var mode = match.Str("ModeName") ?? throw new ApiError(400, "The match has no mode");
        var won = match.Str("MatchResult") == "win";
        int placement = Math.Clamp(match.Int("Placement", 1), 1, 100), players = Math.Clamp(match.Int("PlayerCount", 2), 1, 100), max = Math.Clamp(match.Int("GameModeMaxPlayers", 2), 1, 100);
        int kills = Math.Clamp(match.Int("KillCount"), 0, 100), teamKills = Math.Clamp(match.Int("TeamKills"), 0, 100);

        var stats = Money(player).Obj("Stats");
        stats.Change("TotalGamesPlayed", 1);
        stats.Change("TotalKills", kills);
        stats.Change("TotalDeaths", Math.Clamp(match.Int("DeathCount"), 0, 100));
        stats["ConsecutiveWins"] = won ? stats.Int("ConsecutiveWins") + 1 : 0;
        stats.Obj(won ? "Victories" : match.Str("MatchResult") == "tie" ? "Ties" : "Defeats").Change(mode, 1);

        var left = match.Flag("LeftMidGame");
        var table = (_xpGain["gamemode_xp_per_rank_overrides"]?[mode] ?? _xpGain["default_xp_per_rank"])![RankId(player)]?.AsArray();
        if (match.Flag("IsComp") && table != null)
        {
            var trophies = ByPlacement(table, won, placement, players, Math.Min(max, table.Count));
            if (match.Flag("ShouldGetTrophiesForKills")) trophies += kills + teamKills;
            AddTrophies(player, left ? Math.Min(0, trophies) : trophies);
        }
        if (match.Flag("ShouldUpdateBattlePass") && !left)
            AddPassXp(player, ByPlacement(_seasons.Pass()["battle_pass"]!["placement_xp"]!.AsArray(), won, placement, players, max));
    }
}
