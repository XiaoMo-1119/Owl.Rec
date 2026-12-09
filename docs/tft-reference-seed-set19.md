# Set 19 / PC client 19.1: unsigned reference data

Revision 1 is an authoring input for the [reference-pack protocol](tft-reference-packs.md). It is not a release or a client observation. No private recording or game account is needed.

| Contents | Source and limits |
| --- | --- |
| 50 traits | Existing reviewed Owl.Rec descriptions, breakpoints, effect tables and notes in all three locales. Keep launch and Dec 8 adjustments as written. Data Dragon verifies the exact ID inventory, not the effect values. |
| 94 champions | Riot localized names, shop cost and tier. These are distinct fields: Smeech costs 7 gold but is tier 5. No champion ability is invented or inferred. |
| 32 unlockable champions | The extra localized conditions from Riot are joined to the 94 champions by **exact ID**. Includes a positive required player level and a post-combat check when specified. If Riot lists multiple condition texts without a logical operator, the display does not invent “all” or “any.” |
| 345 augments | Static names and descriptions from the normal live-set augment export, not the retired hero-augments file. All published IDs are preserved, even a returning augment whose name contains 18, or a separate ID ending in a literal plus. This list is not proof that any augment was offered or selected during a recording. |

Locales: en_US → en, zh_TW → zh-TW, zh_CN → zh-CN. The images in the unlock source are decorative tags next to localized text; neither markup nor asset URLs are distributed. No machine translation is used for Riot content.

## Why the catalog targets 19.1, not 16.24

* The [Riot PC TW2 Windows-client channel](https://sieve.services.riotcdn.net/api/v1/products/teamfighttactics/version-sets/live-TW2?q%5Bplatform%5D=windows&q%5Bartifact_type_id%5D=client) explicitly contains Set19 Shipping client builds **19.1.0.6056524** (Dec 1) and **19.1.0.6110175** (Dec 8). The [NA1 channel](https://sieve.services.riotcdn.net/api/v1/products/teamfighttactics/version-sets/live-NA1?q%5Bplatform%5D=windows&q%5Bartifact_type_id%5D=client) independently lists the same Dec 8 build. Dated public response bytes are archived under scripts/tft-reference-source/set19-19.1; changing live-channel listings are not build inputs.
* [Riot's 19.1 notes](https://teamfighttactics.leagueoflegends.com/en-us/news/game-updates/teamfight-tactics-patch-19-1/) describe the 94-champion set and distinguish the Dec 8 hotfix. A recording that supplies only family 19.1 cannot establish whether it predates that hotfix.
* Riot's separate Data Dragon archive is **16.24.1**. The [Developer Portal](https://developer.riotgames.com/docs/tft) describes the public assets. This archive's own [stage data](https://ddragon.leagueoflegends.com/cdn/16.24.1/data/en_US/tft-stage-round-data.json) names Standard19. Its versioned [champions](https://ddragon.leagueoflegends.com/cdn/16.24.1/data/en_US/tft-champion.json), [unlocks](https://ddragon.leagueoflegends.com/cdn/16.24.1/data/en_US/tft-unlockable.json), [augments](https://ddragon.leagueoflegends.com/cdn/16.24.1/data/en_US/tft-augments.json), and [traits](https://ddragon.leagueoflegends.com/cdn/16.24.1/data/en_US/tft-trait.json) are pinned by byte size and SHA-256 in all required locales. The recipe never maps a recording labeled 16.24 to this pack.

## Reproduce without signing

Run from the repository root with Node 22.6+ and the .NET 8 SDK; all output paths below must be new. The committed reviewed-input.json and archived patch evidence can be used offline. To independently reproduce the input from public files:

~~~sh
node scripts/tft-reference-source/build-set19-19.1.mjs --download riot-source-cache
node scripts/tft-reference-source/build-set19-19.1.mjs --build riot-source-cache fresh-input.json
node --test scripts/tft-reference-source/build-set19-19.1.test.mjs
~~~

Set OWL_TFT_REFERENCE_SOURCE_CACHE to the cache directory when running that test for the additional offline byte-for-byte reimport check. A changed download or unsupported format fails; the tool does not substitute another version or locale.

~~~sh
node --experimental-strip-types scripts/export-tft19-reference-traits.mjs stock-traits.json
dotnet run --project scripts/TftReferenceStage -- assemble fresh-input.json stock-traits.json unsigned-catalog.json
dotnet run --project scripts/TftReferenceStage -- prepare unsigned-catalog.json unsigned-preparation
~~~

| Artifact | SHA-256 |
| --- | --- |
| Reviewed input | 4C9F275440C509285A5F8F1B50264A7C56A2275B35C4E8CE30D72907EC49714C |
| Complete curated trait export | 1E5C0EF15BC99B9FDEBC02ECCA4799C0A051C523FA2E7642DC9C19ABF3A2A2FA |
| Unsigned catalog (287,260 bytes) | EB56ED4A2FD9142B5F4EF8DA4F4EFED3303AC63623A1D283C7B44DFF42006161 |

The prepared manifest is unsigned. These commands do not push, sign, install, or activate a feed.
