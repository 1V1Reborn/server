using System.Text.Json.Nodes;

namespace OneVOne;

/// <summary>A fresh account. Anything left out falls back to the defaults in the game's own classes.</summary>
static class NewPlayer
{
    public static JsonObject Create(string id) => new()
    {
        ["GeneralData"] = new JsonObject
        {
            ["ID"] = id,
            ["Nickname"] = $"Player{Random.Shared.Next(1000, 10000)}",
            ["CreatedAt"] = DateTime.UtcNow,
            ["Elo"] = 1000,
            ["HardCurrency"] = 0,
            ["LoLTokens"] = 0,
            ["OpenskillModel"] = new JsonObject { ["Ranking"] = 0, ["RatingData"] = new JsonObject { ["mu"] = 25, ["sigma"] = 8.333 } },
            ["Logins"] = new JsonObject { ["TotalLogins"] = 0, ["DailyConsecutiveLogins"] = 1, ["LastLoginTime"] = 0, ["CurrentLoginTime"] = 0 },
            ["Stats"] = new JsonObject
            {
                ["TotalGamesPlayed"] = 0, ["TotalKills"] = 0, ["TotalDeaths"] = 0, ["ConsecutiveWins"] = 0,
                ["Victories"] = new JsonObject(), ["Defeats"] = new JsonObject(), ["Ties"] = new JsonObject()
            },
            ["PrivacySettings"] = new JsonObject { ["HasSeenTailoredAdsPopup"] = true, ["HasAcceptedTailoredAds"] = false },
            ["Premium"] = new JsonObject { ["AdsDisabled"] = true, ["LTV"] = 0, ["DidMigrateAdsDisabled"] = true },
            ["NonconsumablePacks"] = new JsonArray(),
            ["AgeGate"] = new JsonObject { ["IsUnderage"] = false, ["GuardianPermissionGranted"] = new JsonArray(), ["ShouldShowUpdatedPermissionsPopup"] = false }
        },
        ["Settings"] = new JsonObject { ["Controls"] = new JsonObject(), ["SettingsVersion"] = 2 },
        ["Skins"] = new JsonObject
        {
            ["CharacterSkins"] = new JsonArray("lol.1v1.playerskins.pack.quick.default", "lol.1v1.playerskins.pack.61", "lol.1v1.playerskins.pack.62", "lol.1v1.playerskins.pack.63", "lol.1v1.playerskins.pack.64"),
            ["EquippedCharacterSkin"] = "lol.1v1.playerskins.pack.quick.default",
            ["EquippedChampionSkins"] = new JsonObject(),
            ["WeaponSkins"] = new JsonArray("lol.1v1.weaponskins.melee.pickaxe.default"),
            ["EquippedWeaponSkins"] = new JsonArray("lol.1v1.weaponskins.melee.pickaxe.default"),
            ["OwnedEmotes"] = new JsonArray("lol.1v1.playeremotes.pack.5", "lol.1v1.playeremotes.pack.3"),
            ["EquippedEmotes"] = new JsonArray("lol.1v1.playeremotes.pack.5", "lol.1v1.playeremotes.pack.3", null, null, null, null, null, null),
            ["CompensationVersion"] = 1
        },
        // Challenges are off. Both bonuses count as claimed so the lobby doesn't advertise them.
        ["Challenges"] = new JsonObject
        {
            ["DailyChallengesData"] = new JsonObject(), ["SeasonalChallengesData"] = new JsonObject(), ["ClaimReceipts"] = new JsonArray(),
            ["DidClaimDailyBonus"] = true, ["DidClaimStreakBonus"] = true
        },
        ["BattlePass"] = new JsonObject { ["Seasons"] = new JsonObject(), ["XPBankData"] = new JsonObject() },
        ["TrophyRoad"] = new JsonObject { ["Seasons"] = new JsonObject() },
        ["RankRoad"] = new JsonObject
        {
            ["Seasons"] = new JsonObject(),
            ["AccountRoad"] = new JsonObject { ["XP"] = 0, ["HighestXP"] = 0, ["AvailableRewards"] = new JsonArray(), ["ClaimedRewards"] = new JsonArray() }
        },
        ["Equipment"] = new JsonObject
        {
            ["Equipment"] = new JsonObject
            {
                ["lol.1v1.weapons.scar"] = new JsonObject { ["Level"] = 1 },
                ["lol.1v1.weapons.pump_shotgun"] = new JsonObject { ["Level"] = 1 }
            },
            ["UpgradeCards"] = new JsonObject(),
            ["EquippedLoadout"] = 0,
            ["AvailableLoadouts"] = 1,
            ["AvailableArmorSlots"] = 1,
            ["AvailableWeaponSlots"] = 3,
            ["Loadouts"] = new JsonArray(new JsonObject
            {
                ["LoadoutName"] = "",
                ["EquippedArmor"] = new JsonArray(""),
                ["EquippedWeapons"] = new JsonArray("lol.1v1.weapons.scar", "lol.1v1.weapons.pump_shotgun", ""),
                ["EquippedBuildsMaterial"] = new JsonArray("")
            })
        },
        ["Inventory"] = new JsonObject
        {
            ["LootBoxes"] = new JsonArray(null, null, null), ["Spins"] = new JsonArray(), ["LootBoxesQueue"] = new JsonArray(), ["MaxLootBoxesQueues"] = 1
        },
        ["Champions"] = new JsonObject
        {
            ["OwnedChampions"] = new JsonObject { ["lol.1v1.champions.quick"] = new JsonObject { ["Level"] = 0 } },
            ["SelectedChampion"] = "lol.1v1.champions.quick",
            ["ChampionShards"] = new JsonObject()
        },
        ["Friends"] = new JsonObject { ["Friends"] = new JsonArray(), ["SentInvites"] = new JsonArray(), ["PendingInvites"] = new JsonArray(), ["RecentlyPlayed"] = new JsonArray() }
    };
}
