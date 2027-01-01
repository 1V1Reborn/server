using System.Text.Json.Nodes;

namespace OneVOne;

/// <summary>
/// The remote config the live game last served: prices, drop rates, modes, everything. The client has no built-in fallback for it.
/// Each entry is a JSON string holding several variants, and a matching "...ID" entry says which one is active.
/// </summary>
sealed class GameConfig
{
    /// <summary>A skin made for the 4.630 project. Newer versions have no model for her, so they never hear about her.</summary>
    public const string NekoNova = "lol.1v1.playerskins.pack.nekonova";

    readonly JsonObject _all;

    readonly string _json;

    public GameConfig()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "RemoteConfig.json"));
        _all = JsonNode.Parse(text)!.AsObject();

        // 1v1 and Clash were matched by Unity's cloud service. Photon rooms do the same job and run here.
        Edit("GeneralConfigV6", config => config["matchmaker_settings"]!["unity_matchmaker_enabled"] = false);
        Edit("GameModesV5", config =>
        {
            foreach (var (_, mode) in config["modes_info"]!.AsObject())
                if ((string?)mode!["MatchmakingType"] == "UnityMatchmaker") mode["MatchmakingType"] = "PhotonRanked";
        });
        // The capture has an empty shop layout. The version before it still fits the product list.
        _all["StoreSettingsV13"] = _all["StoreSettingsV12"]!.DeepClone();
        // 4.630 reads these two, which were emptied once everyone had moved to newer versions.
        _all["StoreSettingsV11"] = _all["StoreSettingsV12"]!.DeepClone();
        _all["ProductsV8"] = _all["ProductsV9"]!.DeepClone();
        Edit("ProductsV8", config => config["skins_data"]![NekoNova] = new JsonObject { ["Name"] = "Neko Nova", ["Rarity"] = "Legendary" });
        // It's also from before champions, so its shop leaves out champions and the bundles that contain one.
        var bundles = Active("ProductsV8", "ProductsID")["bundle_packs_data"]!;
        Edit("StoreSettingsV11", config =>
        {
            foreach (var group in config["store_products"]!.AsArray())
                foreach (var day in group!["DailyProducts"]!.AsArray())
                    day!.AsArray().RemoveAll(item => (string?)item!["product_id"] is { } id && (id + bundles[id]?.ToJsonString()).Contains("lol.1v1.champions."));
        });
        // These need things that are gone: quest files, video ads, and a tournament from 2023.
        Edit("ChallengesV2", config => config["are_challenges_enabled"] = false);
        Edit("DailySpinsConfig", config => config["is_enabled"] = false);
        Edit("Leaderboards", config => config["are_events_enabled"] = false);
        _json = _all.ToJsonString();
    }

    /// <summary>The whole config, ready to send. 4.630 reads the running battle pass from here, newer versions ask for it separately.</summary>
    public string Json(JsonObject pass)
    {
        var all = JsonNode.Parse(_json)!;
        all["BattlePassV3"] = new JsonObject { ["Configs"] = new JsonObject { [(string)all["BattlePassID"]!] = pass } }.ToJsonString();
        return all.ToJsonString();
    }

    void Edit(string key, Action<JsonNode> change)
    {
        var config = JsonNode.Parse((string)_all[key]!)!;
        foreach (var (_, variant) in config["Configs"]!.AsObject()) change(variant!);
        _all[key] = config.ToJsonString();
    }

    /// <summary>The active variant of one config entry.</summary>
    public JsonObject Active(string key, string idKey)
    {
        var variants = JsonNode.Parse((string)_all[key]!)!["Configs"]!.AsObject();
        return (variants[(string?)_all[idKey] ?? "default"] ?? variants.First().Value)!.AsObject();
    }
}
