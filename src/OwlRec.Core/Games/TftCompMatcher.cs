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

    // Existing inferred rows are never evidence. Only a newly corroborated sidebar
    // fold marker can unlock bounded, separately labelled hidden-trait estimates.
    internal static IReadOnlyList<TftFinalTrait> SupplementDeducedTraits(
        IReadOnlyList<TftFinalTrait>? existingTraits,
        IReadOnlyList<TftAugmentRound>? augmentRounds,
        IReadOnlyList<TftShopRound>? shopRounds,
        IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits,
        double fallbackOffsetSeconds,
        int? traitOverflowCount = null,
        TftFinalBoard? finalBoard = null)
    {
        var observed = HostTraitEvidence.VisibleTraits(existingTraits);
        var hidden = HostTraitEvidence.EstimateHidden(shopRounds, champions, traits, fallbackOffsetSeconds,
            finalBoard, observed, traitOverflowCount);
        return hidden.Count > 0 ? [.. observed, .. hidden] : observed;
    }

    internal static TftDetectedComp? MatchBestComp(
        IReadOnlyList<TftFinalTrait>? finalTraits,
        IReadOnlyList<TftShopRound>? shopRounds,
        IReadOnlyList<TftAugmentRound>? augmentRounds,
        IReadOnlyList<TftCompCatalogEntry> comps,
        IReadOnlyList<TftTraitCatalogItem> traits,
        IReadOnlyList<TftChampionInfo> champions,
        TftFinalBoard? finalBoard = null)
    {
        var hasFinalBoard = finalBoard?.Units is { Count: > 0 };
        var boardSet = hasFinalBoard ? TftCompBoardEvidence.SetNumber(finalBoard!) : null;
        var aliases = BuildTraitAliasMap(traits);
        var championAliases = TftCompBoardEvidence.BuildAliases(champions);
        var played = TftCompBoardEvidence.UnitSet(hasFinalBoard ? finalBoard!.Units.Select(u => u.ChampionId) : [], championAliases);
        if (!hasFinalBoard && finalTraits is not { Count: > 0 }) return null;

        var observedVector = new Dictionary<string, (int Count, int ActiveStyle)>(StringComparer.OrdinalIgnoreCase);
        foreach (var ft in finalTraits ?? [])
        {
            if (hasFinalBoard && ft.Source != "left_bar") continue;
            if (ft.Count <= 0) continue;
            var key = CanonicalizeTrait(ft.ApiName, aliases)
                ?? CanonicalizeTrait(ft.Name, aliases)
                ?? TftAugmentText.Normalize(ft.Name);
            if (string.IsNullOrWhiteSpace(key)) continue;

            if (!observedVector.TryGetValue(key, out var existing) || ft.Count > existing.Count)
            {
                observedVector[key] = (ft.Count, Math.Max(existing.ActiveStyle, ft.ActiveStyle));
            }
        }

        // In the absence of Riot's recorded final roster, unit names from purchases,
        // chat or upgrade pop-ups are not proof that a champion was fielded at the end.
        var playerEmblems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasAnyEmblem = false;
        var equipmentKnown = hasFinalBoard && finalBoard!.Units.All(u => u.ItemIds is not null);
        if (hasFinalBoard)
        {
            foreach (var item in finalBoard!.Units.SelectMany(u => u.ItemIds ?? []))
            {
                if (TftCompBoardEvidence.ReadEmblemTrait(item) is not { } trait) continue;
                playerEmblems.Add(CanonicalizeTrait(trait, aliases) ?? TftAugmentText.Normalize(trait));
            }
            hasAnyEmblem = playerEmblems.Count > 0;
        }
        else if (augmentRounds is { Count: > 0 })
        {
            foreach (var round in augmentRounds)
            {
                var sel = round.Selected;
                if (sel is null) continue;
                var isEmblem = string.Equals(sel.Category, "emblem", StringComparison.OrdinalIgnoreCase) ||
                               EmblemWordRegex.IsMatch(sel.Name) ||
                               (!string.IsNullOrWhiteSpace(sel.Description) && EmblemWordRegex.IsMatch(sel.Description));
                if (!isEmblem) continue;
                hasAnyEmblem = true;

                var combined = TftAugmentText.Normalize($"{sel.Name} {sel.Description}");
                foreach (var (alias, canon) in aliases)
                {
                    if (alias.Length >= 2 && combined.Contains(alias, StringComparison.OrdinalIgnoreCase))
                        playerEmblems.Add(canon);
                }
            }
        }

        TftCompCatalogEntry? bestComp = null;
        var bestScore = 0.0;

        if (comps.Count > 0)
        {
            foreach (var comp in comps)
            {
                if (comp.BoardTraitMaps.Count == 0 || boardSet is not null && boardSet != comp.SetNumber) continue;
                if (hasFinalBoard && played.Count < 2) continue;
                var coreUnits = hasFinalBoard ? TftCompBoardEvidence.UnitSet(comp.CoreUnits, championAliases) : [];
                var coreFraction = coreUnits.Count == 0 ? 0d : coreUnits.Count(played.Contains) / (double)coreUnits.Count;

                var compBestBoardScore = 0.0;
                for (var b = 0; b < comp.BoardTraitMaps.Count; b++)
                {
                    var rawBoardTraits = comp.BoardTraitMaps[b];
                    if (rawBoardTraits.Count == 0) continue;

                    var boardTraits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (rawKey, cnt) in rawBoardTraits)
                    {
                        if (cnt <= 0) continue;
                        var canon = CanonicalizeTrait(rawKey, aliases) ?? TftAugmentText.Normalize(rawKey);
                        if (string.IsNullOrWhiteSpace(canon)) continue;
                        boardTraits[canon] = Math.Max(boardTraits.GetValueOrDefault(canon, 0), cnt);
                    }

                    var traitSim = ComputeWeightedTraitSimilarity(observedVector, boardTraits);
                    double score;
                    if (hasFinalBoard)
                    {
                        if (b >= comp.BoardUnits.Count) continue;
                        var guideUnits = TftCompBoardEvidence.UnitSet(comp.BoardUnits[b], championAliases);
                        var overlap = guideUnits.Count(played.Contains);
                        if (overlap < 2) continue;
                        // Bidirectional overlap: avoid a partial or unrelated board winning just
                        // because all two of its guide units happen to be on a much larger board.
                        var unitSim = 2d * overlap / (played.Count + guideUnits.Count);
                        if (unitSim < 0.35) continue;
                        score = observedVector.Count > 0
                            ? 0.74 * unitSim + 0.22 * traitSim + 0.04 * coreFraction
                            : 0.94 * unitSim + 0.06 * coreFraction;
                    }
                    else
                    {
                        if (traitSim <= 0.25) continue;
                        score = traitSim;
                    }

                    // Emblem variant adjustment: penalize emblem variants when player lacks a matching emblem
                    if (comp.RequiresEmblem)
                    {
                        var reqCanon = !string.IsNullOrWhiteSpace(comp.RequiredEmblemTrait)
                            ? CanonicalizeTrait(comp.RequiredEmblemTrait, aliases) ?? TftAugmentText.Normalize(comp.RequiredEmblemTrait)
                            : null;
                        var hasMatchingEmblem = (reqCanon is not null && playerEmblems.Contains(reqCanon)) ||
                                                (reqCanon is null && hasAnyEmblem);
                        if (hasFinalBoard)
                        {
                            // Only an actually equipped emblem is positive board evidence.
                            if (hasMatchingEmblem) score += 0.025;
                            else if (equipmentKnown) score -= 0.08;
                        }
                        else score += hasMatchingEmblem ? 0.06 : -0.14;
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
        var topActive = (finalTraits ?? [])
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


}
