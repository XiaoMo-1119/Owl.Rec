using System.Collections.Frozen;

namespace OwlRec.Core.Games;

internal static class TftShopSet19Reference
{
    internal const int SetNumber = 19;
    internal const string CatalogVersion = "16.24.1";

    // Riot Data Dragon, pinned snapshots, exact join by champion ID minus every
    // entry in tft-unlockable.json. Tier 5 is the Legendary shop tier.
    // https://ddragon.leagueoflegends.com/cdn/16.24.1/data/en_US/tft-champion.json
    // SHA256: 66C547D619290D5306D767FDF8C266873D1359FEA9EC6C01C337AA313F29BF4F
    // https://ddragon.leagueoflegends.com/cdn/16.24.1/data/en_US/tft-unlockable.json
    // SHA256: 407BD303D40F78991858A0A29AC5D015763559B12D27581A4B7207D0379B28E6
    private static readonly string[][] OrdinaryByTier =
    [
        ["DA_Elise19", "DA_Gnar19", "DA_Katarina19", "DA_Kayn19", "DA_Kennen19", "DA_Lillia19", "DA_Neeko19", "DA_Olaf19", "DA_Sett19", "DA_Taric19", "DA_Varus19", "DA_Yunara19", "DA_Ziggs19", "DA_Zoe19"],
        ["DA_Annie19", "DA_Camille19", "DA_Ezreal19", "DA_Gragas19", "DA_Illaoi19", "DA_Jax19", "DA_Karthus19", "DA_Lucian19", "DA_Lux19", "DA_Nasus19", "DA_Qiyana19", "DA_RenataGlasc19", "DA_Renekton19"],
        ["DA_Amumu19", "DA_Bard19", "DA_Braum19", "DA_Briar19", "DA_Draven19", "DA_Ekko19", "DA_Galio19", "DA_Kaisa19", "DA_KSante19", "DA_Malzahar19", "DA_Senna19", "DA_Swain19", "DA_Syndra19", "DA_Viego19"],
        ["DA_19_Ahri", "DA_Aurora19", "DA_Garen19", "DA_Graves19", "DA_Jhin19", "DA_Leona19", "DA_Locke19", "DA_Mel19", "DA_Shyvana19", "DA_Xayah19", "DA_Yone19", "DA_Yorick19", "DA_Yuumi19"],
        ["DA_DrMundo19", "DA_MissFortune19", "DA_Nidalee19", "DA_Nunu19", "DA_Rell19", "DA_TwistedFate19", "DA_Vi19", "DA_Zeri19"],
    ];

    private static readonly FrozenDictionary<string, int> OrdinaryTierById = OrdinaryByTier
        .SelectMany((ids, tierIndex) => ids.Select(id => (id, Tier: tierIndex + 1)))
        .ToFrozenDictionary(pair => pair.id, pair => pair.Tier, StringComparer.OrdinalIgnoreCase);

    internal static int OrdinaryTier(string id) => OrdinaryTierById.GetValueOrDefault(id);

    internal static int OrdinaryChampionCount(int tier) =>
        tier is >= 1 and <= 5 ? OrdinaryByTier[tier - 1].Length : 0;
}
