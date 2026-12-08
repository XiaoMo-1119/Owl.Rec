using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed record TftCompCatalogEntry(
    string Id,
    string Name,
    string? Tier,
    int SetNumber,
    IReadOnlyList<string> CoreUnits,
    IReadOnlyList<Dictionary<string, int>> BoardTraitMaps,
    IReadOnlyList<IReadOnlyList<string>> BoardUnits,
    bool RequiresEmblem,
    string? RequiredEmblemTrait,
    string Source,
    string? Url = null);

internal static class TftCompMatcher
{
    private static readonly Regex EmblemWordRegex = new(
        @"徽章|紋章|纹章|之徽|之冕|轉職|转职|\b(?:Emblem|Crest|Crown)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex PlacementRankRegex = new(
        @"(?:第\s*([1-8])\s*名|#([1-8])\b|Top\s*([1-8])\b|Place\s*([1-8])\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DefaultTftTitleRegex = new(
        @"^(?:聯盟戰棋|联盟战棋|Teamfight\s+Tactics|TFT)(?:\s*(?:對局|对局|對局精華|对局精华|完整對局|完整对局|Match|Replay|Highlight|·\s*(?:對局結束|对局结束|第\s*[1-8]\s*名(?:\s*·\s*前四勝出)?|#[1-8])))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Never reinterpret a counted HUD row as shop evidence. Old "both" counts may already
    // be inflated: keep their provenance intact; only a fresh trait scan can recover them.
    internal static IReadOnlyList<TftFinalTrait> SupplementDeducedTraits(
        IReadOnlyList<TftFinalTrait>? existingTraits,
        IReadOnlyList<TftAugmentRound>? augmentRounds,
        IReadOnlyList<TftShopRound>? shopRounds,
        IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits,
        double fallbackOffsetSeconds)
    {
        var observed = existingTraits?.Where(t => t.Count is >= 1 and <= 15 &&
            t.Source is "left_bar" or "both").ToArray();
        if (observed is { Length: > 0 }) return observed;
        // Without additional shop data there is nothing new to estimate.
        if (existingTraits is { Count: > 0 } && shopRounds is not { Count: > 0 })
            return existingTraits;
        return HostTraitEvidence.Estimate(shopRounds, champions, traits, fallbackOffsetSeconds);
    }

    internal static TftDetectedComp? MatchBestComp(
        IReadOnlyList<TftFinalTrait>? finalTraits,
        IReadOnlyList<TftShopRound>? shopRounds,
        IReadOnlyList<TftAugmentRound>? augmentRounds,
        IReadOnlyList<TftCompCatalogEntry> comps,
        IReadOnlyList<TftTraitCatalogItem> traits,
        IReadOnlyList<TftChampionInfo> champions)
    {
        if (finalTraits is null || finalTraits.Count == 0)
        {
            return null;
        }

        // Build canonical trait alias lookup so DataDragon apiNames (DA_Jazz19), localized names (爵士樂),
        // and chokomkp keys (Jazz / IonicSpark / ILLBEATS / Encore) all resolve to the same canonical key.
        var aliasToCanonical = BuildTraitAliasMap(traits);
        var champAliasToCanonical = BuildChampionAliasMap(champions);

        var observedVector = new Dictionary<string, (int Count, int ActiveStyle)>(StringComparer.OrdinalIgnoreCase);
        foreach (var ft in finalTraits)
        {
            if (ft.Count <= 0) continue;
            var key = CanonicalizeTrait(ft.ApiName, aliasToCanonical)
                ?? CanonicalizeTrait(ft.Name, aliasToCanonical)
                ?? TftAugmentText.Normalize(ft.Name);
            if (string.IsNullOrWhiteSpace(key)) continue;

            if (!observedVector.TryGetValue(key, out var existing) || ft.Count > existing.Count)
            {
                observedVector[key] = (ft.Count, Math.Max(existing.ActiveStyle, ft.ActiveStyle));
            }
        }

        if (observedVector.Count == 0)
        {
            return null;
        }

        // Collect player's late-game units (2★/3★ hits + late-game purchased cards)
        var playerUnits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (shopRounds is { Count: > 0 })
        {
            var lateStart = shopRounds.Count > 4 ? shopRounds.Count / 2 : 0;
            for (var i = 0; i < shopRounds.Count; i++)
            {
                var r = shopRounds[i];
                foreach (var hit in r.StarHits)
                {
                    AddUnitTokens(playerUnits, hit.UnitName, champAliasToCanonical);
                }
                if (i >= lateStart)
                {
                    foreach (var snap in r.Snapshots)
                    {
                        foreach (var card in snap.Cards)
                        {
                            if (card.Purchased)
                            {
                                AddUnitTokens(playerUnits, card.Name, champAliasToCanonical);
                            }
                        }
                    }
                }
            }
        }

        // Collect player's emblem augment traits
        var playerEmblems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasAnyEmblemAugment = false;
        if (augmentRounds is { Count: > 0 })
        {
            foreach (var round in augmentRounds)
            {
                var sel = round.Selected;
                if (sel is null) continue;
                var isEmblem = string.Equals(sel.Category, "emblem", StringComparison.OrdinalIgnoreCase) ||
                               EmblemWordRegex.IsMatch(sel.Name) ||
                               (!string.IsNullOrWhiteSpace(sel.Description) && EmblemWordRegex.IsMatch(sel.Description));
                if (!isEmblem) continue;
                hasAnyEmblemAugment = true;

                var combined = $"{sel.Name} {sel.Description}";
                var normText = TftAugmentText.Normalize(combined);
                foreach (var (alias, canon) in aliasToCanonical)
                {
                    if (alias.Length >= 2 && normText.Contains(alias, StringComparison.OrdinalIgnoreCase))
                    {
                        playerEmblems.Add(canon);
                    }
                }
            }
        }

        TftCompCatalogEntry? bestComp = null;
        var bestScore = 0.0;

        if (comps.Count > 0)
        {
            foreach (var comp in comps)
            {
                if (comp.BoardTraitMaps.Count == 0) continue;

                var compBestBoardScore = 0.0;
                for (var b = 0; b < comp.BoardTraitMaps.Count; b++)
                {
                    var rawBoardTraits = comp.BoardTraitMaps[b];
                    if (rawBoardTraits.Count == 0) continue;

                    var boardTraits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (rawKey, cnt) in rawBoardTraits)
                    {
                        if (cnt <= 0) continue;
                        var canon = CanonicalizeTrait(rawKey, aliasToCanonical) ?? TftAugmentText.Normalize(rawKey);
                        if (string.IsNullOrWhiteSpace(canon)) continue;
                        boardTraits[canon] = Math.Max(boardTraits.GetValueOrDefault(canon, 0), cnt);
                    }

                    if (boardTraits.Count == 0) continue;

                    var traitSim = ComputeWeightedTraitSimilarity(observedVector, boardTraits);
                    if (traitSim <= 0.25) continue;

                    var score = traitSim;

                    // Core unit overlap bonus (when shop data exists)
                    if (playerUnits.Count > 0 && comp.CoreUnits.Count > 0)
                    {
                        var coreHits = 0;
                        foreach (var cu in comp.CoreUnits)
                        {
                            var canonUnit = CanonicalizeUnit(cu, champAliasToCanonical);
                            if (playerUnits.Contains(canonUnit) || playerUnits.Contains(TftAugmentText.Normalize(cu)))
                            {
                                coreHits++;
                            }
                        }
                        score += 0.22 * ((double)coreHits / comp.CoreUnits.Count);
                    }

                    // Board unit overlap bonus
                    if (playerUnits.Count > 0 && b < comp.BoardUnits.Count && comp.BoardUnits[b].Count > 0)
                    {
                        var boardHits = 0;
                        foreach (var bu in comp.BoardUnits[b])
                        {
                            var canonUnit = CanonicalizeUnit(bu, champAliasToCanonical);
                            if (playerUnits.Contains(canonUnit) || playerUnits.Contains(TftAugmentText.Normalize(bu)))
                            {
                                boardHits++;
                            }
                        }
                        score += 0.10 * ((double)boardHits / comp.BoardUnits[b].Count);
                    }

                    // Emblem variant adjustment: penalize emblem variants when player lacks a matching emblem
                    if (comp.RequiresEmblem)
                    {
                        var reqCanon = !string.IsNullOrWhiteSpace(comp.RequiredEmblemTrait)
                            ? CanonicalizeTrait(comp.RequiredEmblemTrait, aliasToCanonical) ?? TftAugmentText.Normalize(comp.RequiredEmblemTrait)
                            : null;
                        var hasMatchingEmblem = (reqCanon is not null && playerEmblems.Contains(reqCanon)) ||
                                                (reqCanon is null && hasAnyEmblemAugment);
                        score += hasMatchingEmblem ? 0.06 : -0.14;
                    }

                    // Slight meta tier tie-breaker
                    score += comp.Tier?.Trim().ToUpperInvariant() switch
                    {
                        "S" => 0.03,
                        "A" => 0.02,
                        "B" => 0.01,
                        _ => 0.0
                    };

                    if (score > compBestBoardScore)
                    {
                        compBestBoardScore = score;
                    }
                }

                if (compBestBoardScore > bestScore)
                {
                    bestScore = compBestBoardScore;
                    bestComp = comp;
                }
            }
        }

        if (bestComp is not null && bestScore >= 0.52)
        {
            return new TftDetectedComp(
                bestComp.Name,
                bestComp.Tier,
                Math.Round(Math.Clamp(bestScore, 0.0, 0.99), 3),
                bestComp.Source,
                bestComp.Id,
                bestComp.Url);
        }

        // Fallback: synthesize a readable comp label from top 2 active traits
        var topActive = finalTraits
            .Where(t => t.ActiveStyle > 0)
            .OrderByDescending(t => t.ActiveStyle)
            .ThenByDescending(t => t.Count)
            .Take(2)
            .ToArray();

        if (topActive.Length >= 1)
        {
            var label = string.Join(" · ", topActive.Select(t => $"{t.Count} {t.Name}"));
            return new TftDetectedComp(label, null, 0.45, "traits", null, null);
        }

        return null;
    }

    internal static string? TryBuildAutoCompTitle(ClipRecord clip, TftDetectedComp? comp, IReadOnlyList<TftFinalTrait>? evidence)
    {
        if (comp is null || string.IsNullOrWhiteSpace(comp.Name)) return null;
        if (evidence is not { Count: > 0 } || evidence.Any(t => t.Source != "left_bar")) return null;
        if (!string.Equals(clip.GameId, "tft", StringComparison.OrdinalIgnoreCase)) return null;

        var currentTitle = (clip.Title ?? string.Empty).Trim();
        var prevAutoTitle = clip.Metadata?.TftAutoCompTitle?.Trim();

        var isAutoManaged = string.IsNullOrEmpty(currentTitle) ||
                            (!string.IsNullOrEmpty(prevAutoTitle) && string.Equals(currentTitle, prevAutoTitle, StringComparison.Ordinal)) ||
                            DefaultTftTitleRegex.IsMatch(currentTitle);

        if (!isAutoManaged)
        {
            // Never overwrite a custom title manually edited by the user
            return null;
        }

        var rank = ExtractPlacementRank(clip);
        var cleanComp = comp.Name.Trim();
        return rank is >= 1 and <= 8
            ? $"{cleanComp} · 第 {rank} 名"
            : cleanComp;
    }

    internal static int? ExtractPlacementRank(ClipRecord clip)
    {
        static int? TryParseFrom(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var m = PlacementRankRegex.Match(text);
            if (!m.Success) return null;
            for (var g = 1; g <= 4; g++)
            {
                if (m.Groups[g].Success && int.TryParse(m.Groups[g].Value, out var r) && r is >= 1 and <= 8)
                {
                    return r;
                }
            }
            return null;
        }

        if (TryParseFrom(clip.Title) is { } fromTitle) return fromTitle;
        if (TryParseFrom(clip.Metadata?.Result) is { } fromResult) return fromResult;

        if (clip.Events is { Count: > 0 })
        {
            foreach (var ev in clip.Events.Where(e => e.EventType == TimelineEventType.MissionEnd))
            {
                if (TryParseFrom(ev.Label) is { } fromEv) return fromEv;
            }
        }

        return null;
    }

    private static double ComputeWeightedTraitSimilarity(
        Dictionary<string, (int Count, int ActiveStyle)> observed,
        Dictionary<string, int> board)
    {
        var allKeys = new HashSet<string>(observed.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var k in board.Keys) allKeys.Add(k);

        double dot = 0;
        double normObs = 0;
        double normBoard = 0;
        double activeMatched = 0;
        double activeTotal = 0;

        foreach (var key in allKeys)
        {
            var hasObs = observed.TryGetValue(key, out var obs);
            var hasBoard = board.TryGetValue(key, out var bCount);

            var weight = 1.0;
            if (hasObs)
            {
                if (obs.ActiveStyle > 0)
                {
                    weight = obs.Count == 1 ? 2.6 : 2.2;
                    activeTotal += obs.Count;
                    if (hasBoard)
                    {
                        activeMatched += Math.Min(obs.Count, bCount);
                    }
                }
                else
                {
                    weight = 0.45;
                }
            }
            else if (bCount >= 2)
            {
                weight = 1.5;
            }
            else
            {
                weight = 0.4;
            }

            var ov = hasObs ? obs.Count * weight : 0.0;
            var bv = hasBoard ? bCount * weight : 0.0;

            dot += ov * bv;
            normObs += ov * ov;
            normBoard += bv * bv;
        }

        if (normObs <= 0 || normBoard <= 0) return 0;

        var cosine = dot / (Math.Sqrt(normObs) * Math.Sqrt(normBoard));
        var activeRecall = activeTotal > 0 ? activeMatched / activeTotal : cosine;
        return 0.72 * cosine + 0.28 * activeRecall;
    }

    private static Dictionary<string, string> BuildTraitAliasMap(IReadOnlyList<TftTraitCatalogItem> traits)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in traits)
        {
            var canonical = TftAugmentText.Normalize(t.ApiName);
            if (canonical.Length == 0) canonical = TftAugmentText.Normalize(t.Name);
            if (canonical.Length == 0) continue;

            void Register(string? raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                var n = TftAugmentText.Normalize(raw);
                if (n.Length > 0 && !map.ContainsKey(n))
                {
                    map[n] = canonical;
                }
            }

            Register(t.ApiName);
            Register(t.Name);
            if (t.Aliases is not null)
            {
                foreach (var alias in t.Aliases) Register(alias);
            }
        }
        return map;
    }

    private static string? CanonicalizeTrait(string? raw, Dictionary<string, string> aliasMap)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var norm = TftAugmentText.Normalize(raw);
        if (norm.Length == 0) return null;
        if (aliasMap.TryGetValue(norm, out var canon)) return canon;
        return null;
    }

    private static Dictionary<string, string> BuildChampionAliasMap(IReadOnlyList<TftChampionInfo> champions)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in champions)
        {
            var idNorm = TftAugmentText.Normalize(StripChampionPrefix(c.Id));
            var nameNorm = TftAugmentText.Normalize(c.Name);
            var canon = idNorm.Length > 0 ? idNorm : nameNorm;
            if (canon.Length == 0) continue;

            if (idNorm.Length > 0 && !map.ContainsKey(idNorm)) map[idNorm] = canon;
            if (nameNorm.Length > 0 && !map.ContainsKey(nameNorm)) map[nameNorm] = canon;
            var fullIdNorm = TftAugmentText.Normalize(c.Id);
            if (fullIdNorm.Length > 0 && !map.ContainsKey(fullIdNorm)) map[fullIdNorm] = canon;
        }
        return map;
    }

    private static void AddUnitTokens(HashSet<string> target, string rawName, Dictionary<string, string> champMap)
    {
        var norm = TftAugmentText.Normalize(rawName);
        if (norm.Length == 0) return;
        target.Add(norm);
        if (champMap.TryGetValue(norm, out var canon))
        {
            target.Add(canon);
        }
    }

    private static string CanonicalizeUnit(string raw, Dictionary<string, string> champMap)
    {
        var norm = TftAugmentText.Normalize(StripChampionPrefix(raw));
        if (champMap.TryGetValue(norm, out var canon)) return canon;
        var rawNorm = TftAugmentText.Normalize(raw);
        return champMap.TryGetValue(rawNorm, out var canon2) ? canon2 : norm;
    }

    private static string StripChampionPrefix(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return string.Empty;
        var idx = id.IndexOf('_');
        if (idx > 0 && idx < id.Length - 1 &&
            (id.StartsWith("TFT", StringComparison.OrdinalIgnoreCase) || id.StartsWith("DA_", StringComparison.OrdinalIgnoreCase)))
        {
            var stripped = id[(idx + 1)..];
            // Strip trailing set digits like "19" or "18"
            return Regex.Replace(stripped, @"(?:1[0-9]|2[0-9])$", string.Empty);
        }
        return id;
    }
}
