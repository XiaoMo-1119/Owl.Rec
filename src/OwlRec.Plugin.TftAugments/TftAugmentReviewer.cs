using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

internal static class TftAugmentReviewer
{
    internal const int PreRollSeconds = TftAugmentEvents.PreRollSeconds;
    internal const int PostRollSeconds = TftAugmentEvents.PostRollSeconds;
    private const int ScanPostRollSeconds = 180;
    private const int SampleRate = 6;
    private const int SelectionSampleRate = 20;
    private const int LeftBarSampleRate = 2;
    private const int LeftBarCropX = 360;
    private const int LeftBarCropY = 170;
    private const int LeftBarCropWidth = 320;
    private const int LeftBarCropHeight = 160;
    internal const double ReopenGraceSeconds = 55.0;
    private const int CropX = 300;
    private const int CropY = 132;
    private const int CropWidth = 1320;
    private const int CropHeight = 492;
    private const int SelCropX = 300;
    private const int SelCropY = 220;
    private const int SelCropWidth = 1320;
    private const int SelCropHeight = 580;
    private static readonly (int Stage, int Round)[] StandardStageTuples = [(2, 1), (3, 2), (4, 2)];
    private static readonly Regex StageMarkerRegex = new(@"\bStage\s+([1-8])-([1-7])\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal sealed record Anchor(string Stage, double EventOffsetSeconds, double ScanStart, double ScanEnd, bool IsExplicit);

    internal sealed class CardCatalog
    {
        private readonly HashSet<string> _allKeys;
        private readonly HashSet<string> _hasHigherTierIds;

        internal CardCatalog(
            Dictionary<string, TftAugmentCatalog.Card> exact,
            Dictionary<string, int> baseNameCounts,
            HashSet<string> allKeys,
            HashSet<string> hasHigherTierIds)
        {
            Exact = exact;
            BaseNameCounts = baseNameCounts;
            _allKeys = allKeys;
            _hasHigherTierIds = hasHigherTierIds;
        }

        internal Dictionary<string, TftAugmentCatalog.Card> Exact { get; }
        internal Dictionary<string, int> BaseNameCounts { get; }

        internal bool HasHigherTierSibling(TftAugmentCatalog.Card card) => _hasHigherTierIds.Contains(card.Id);

        internal string StripTierSuffix(string key) => StripTierSuffix(key, _allKeys);

        internal static string StripTierSuffix(string key, HashSet<string> allKeys)
        {
            var trimmed = key.TrimEnd('+');
            foreach (var suffix in new[] { "iii", "ii", "i" })
            {
                if (trimmed.Length - suffix.Length >= 2 &&
                    trimmed.EndsWith(suffix, StringComparison.Ordinal))
                {
                    var stem = trimmed[..^suffix.Length];
                    if (HasTierSibling(stem, allKeys))
                    {
                        return stem;
                    }
                }
            }
            return trimmed;
        }

        private static bool HasTierSibling(string stem, HashSet<string> allKeys)
        {
            if (allKeys.Contains(stem)) return true;
            var variants = 0;
            foreach (var suffix in new[] { "i", "ii", "iii" })
            {
                if (allKeys.Contains(stem + suffix)) variants++;
            }
            return variants >= 2;
        }
    }

    internal static string? StageOf(string label) => TftAugmentEvents.StageOf(label);

    internal static bool IsAugmentEvent(string label) => TftAugmentEvents.IsAugmentEvent(label);

    internal static bool AreSameAugmentFamily(string nameA, string nameB)
    {
        var a = TftAugmentCatalog.Normalize(nameA);
        var b = TftAugmentCatalog.Normalize(nameB);
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;

        var minLen = Math.Min(a.Length, b.Length);
        var prefixLen = 0;
        while (prefixLen < minLen && a[prefixLen] == b[prefixLen])
        {
            prefixLen++;
        }

        if (prefixLen < 2) return false;
        return IsOnlyTierChars(a.AsSpan(prefixLen)) && IsOnlyTierChars(b.AsSpan(prefixLen));
    }

    internal static int TierSpecificity(string name)
    {
        var n = TftAugmentCatalog.Normalize(name);
        var count = 0;
        for (var i = n.Length - 1; i >= 0 && n[i] is 'i' or '+'; i--)
        {
            count++;
        }
        return count;
    }

    private static bool IsOnlyTierChars(ReadOnlySpan<char> span)
    {
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] is not ('i' or '+')) return false;
        }
        return true;
    }

    internal static async Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpeg,
        TftAugmentCatalog.Card[] cards,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null,
        string? iconsDirectory = null)
    {
        var anchors = BuildAnchors(clip);
        if (anchors.Count == 0)
        {
            onProgress?.Invoke(new(clip.Id, "Done", 100, null, 0, 0));
            return new("Ready", []);
        }

        onProgress?.Invoke(new(clip.Id, "Preparing", 5, anchors[0].Stage, 0, anchors.Count));

        var engines = OcrEngine.AvailableRecognizerLanguages
            .Select(language => (Language: language, Key: LanguageKey(language.LanguageTag)))
            .Where(entry => entry.Key is not null)
            .GroupBy(entry => entry.Key!)
            .Select(group => (Locale: group.Key, Engine: OcrEngine.TryCreateFromLanguage(group.First().Language)))
            .Where(entry => entry.Engine is not null)
            .Select(entry => (entry.Locale, Engine: entry.Engine!))
            .ToArray();
        if (engines.Length == 0)
        {
            onProgress?.Invoke(new(clip.Id, "Done", 100, null, 0, anchors.Count));
            return new("OcrUnavailable", []);
        }

        var catalogs = cards
            .GroupBy(card => card.Locale)
            .ToDictionary(group => group.Key, group => BuildCatalog(group));

        var rounds = new List<TftAugmentRound>();
        for (var i = 0; i < anchors.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var anchor = anchors[i];
            var basePct = 10 + (int)Math.Round(85.0 * i / anchors.Count);
            var spanPct = 85.0 / anchors.Count;
            onProgress?.Invoke(new(clip.Id, "Analyzing", basePct, anchor.Stage, i, anchors.Count));

            var tracker = new TftAugmentRoundTracker(anchor.Stage, anchor.EventOffsetSeconds);
            if (anchor.ScanEnd > anchor.ScanStart)
            {
                var frameSpan = anchor.ScanEnd - anchor.ScanStart;
                var lastReportedPct = basePct;
                var session = await ReadFramesAsync(
                    clip.FilePath,
                    ffmpeg,
                    anchor.ScanStart,
                    anchor.ScanEnd,
                    engines,
                    catalogs,
                    tracker,
                    clip.Metadata?.TftClickHints,
                    offset =>
                    {
                        var pct = basePct + (int)Math.Round(spanPct * 0.80 * Math.Clamp((offset - anchor.ScanStart) / frameSpan, 0, 1));
                        if (pct >= lastReportedPct + 2)
                        {
                            lastReportedPct = pct;
                            onProgress?.Invoke(new(clip.Id, "Analyzing", pct, anchor.Stage, i, anchors.Count));
                        }
                    },
                    () =>
                    {
                        var refinePct = Math.Min(98, basePct + (int)Math.Round(spanPct * 0.85));
                        onProgress?.Invoke(new(clip.Id, "RefiningSelection", refinePct, anchor.Stage, i, anchors.Count));
                    },
                    ct);

                if (tracker.HasAnyObservedOffers && tracker.LastOfferTime is { } lastOffer)
                {
                    var refinePct = Math.Min(98, basePct + (int)Math.Round(spanPct * 0.88));
                    onProgress?.Invoke(new(clip.Id, "RefiningSelection", refinePct, anchor.Stage, i, anchors.Count));

                    // Layer 1 + Layer 2 cross-verified: Left-side augment totem bar (with before-pick baseline diff)
                    // cross-checked against external Win32 click hint near close time.
                    var totemResult = await AnalyzeLeftTotemBarDetailedAsync(
                        clip.FilePath,
                        ffmpeg,
                        anchor.ScanStart,
                        lastOffer,
                        anchor.ScanEnd,
                        session.IconTemplates,
                        tracker,
                        iconsDirectory,
                        ct);
                    var clickHint = FindMatchingClickHint(clip.Metadata?.TftClickHints, lastOffer, tracker);
                    var resolvedSlot = ResolveFinalSelectionSlot(totemResult, clickHint);
                    if (resolvedSlot is int winnerSlot)
                    {
                        var pickTime = clickHint is not null && clickHint.Slot == winnerSlot
                            ? clickHint.OffsetSeconds
                            : lastOffer + 2.0;
                        tracker.ForceSelectSlot(winnerSlot, pickTime);
                    }

                    if (tracker.GetResult().Selected is null)
                    {
                        // Layer 3: Vote aggregation from post-close confirming frames.
                        tracker.FinalizeSelection();
                    }

                    if (tracker.GetResult().Selected is null &&
                        session.LastRefinedOfferTime != lastOffer &&
                        session.ActiveEngine is { } activeEngine &&
                        session.ActiveCatalog is { } activeCatalog)
                    {
                        // Layer 4: 20fps selection window + hover/cursor/flash analysis.
                        var microStart = Math.Max(anchor.ScanStart, lastOffer - 3.0);
                        var microEnd = Math.Min(anchor.ScanEnd, lastOffer + 4.0);
                        if (microEnd > microStart + 0.15)
                        {
                            await AnalyzeSelectionWindowAsync(
                                clip.FilePath,
                                ffmpeg,
                                microStart,
                                microEnd,
                                activeEngine,
                                activeCatalog,
                                session.IconTemplates,
                                session.PanelTemplates,
                                tracker,
                                clip.Metadata?.TftClickHints,
                                ct);
                        }
                    }

                    if (tracker.GetResult().Selected is null)
                    {
                        TryMatchClickHint(clip.Metadata?.TftClickHints, lastOffer, tracker);
                    }
                }
                else
                {
                    tracker.FinalizeSelection();
                }
            }
            else
            {
                tracker.FinalizeSelection();
            }

            var result = tracker.GetResult();
            if (anchor.IsExplicit ||
                result.Selected is not null ||
                result.Slots.Any(slot => slot.Initial is not null || slot.Replacements.Count > 0))
            {
                rounds.Add(result);
            }
        }

        onProgress?.Invoke(new(clip.Id, "Done", 100, null, anchors.Count, anchors.Count));
        return new("Ready", rounds);
    }

    internal static IReadOnlyList<Anchor> BuildAnchors(ClipRecord clip)
    {
        var anchors = new List<Anchor>();
        var seenStages = new HashSet<string>(StringComparer.Ordinal);
        var chapters = clip.Metadata?.Chapters ?? [];

        (double Start, double End) GetBounds(double offset)
        {
            var chapter = chapters.FirstOrDefault(ch => ch.StartSeconds <= offset && offset < ch.EndSeconds);
            return (chapter?.StartSeconds ?? 0, chapter?.EndSeconds ?? clip.DurationSeconds);
        }

        // Pass 1: explicit augment stage markers (2-1, 3-2, 4-2).
        foreach (var ev in clip.Events
                     .Where(e => e.EventType == TimelineEventType.Objective && StageOf(e.Label) is not null)
                     .OrderBy(e => e.OffsetSeconds))
        {
            var stage = StageOf(ev.Label)!;
            if (!seenStages.Add(stage)) continue;
            var (chStart, chEnd) = GetBounds(ev.OffsetSeconds);
            anchors.Add(new Anchor(
                stage,
                ev.OffsetSeconds,
                Math.Max(chStart, ev.OffsetSeconds - PreRollSeconds),
                Math.Min(chEnd, ev.OffsetSeconds + ScanPostRollSeconds),
                IsExplicit: true));
        }

        var stageMarkers = clip.Events
            .Select(e =>
            {
                var m = StageMarkerRegex.Match(e.Label);
                return m.Success
                    ? (Stage: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                       Round: int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                       e.OffsetSeconds)
                    : ((int Stage, int Round, double OffsetSeconds)?)null;
            })
            .Where(item => item.HasValue)
            .Select(item => item!.Value)
            .OrderBy(item => item.OffsetSeconds)
            .ToArray();

        // Pass 2: generic "增幅裝置" events not already covered by an explicit anchor.
        foreach (var ev in clip.Events
                     .Where(e => e.EventType == TimelineEventType.Objective && e.Label == "增幅裝置")
                     .OrderBy(e => e.OffsetSeconds))
        {
            if (anchors.Any(a => Math.Abs(a.EventOffsetSeconds - ev.OffsetSeconds) <= 45)) continue;

            var prevStage = stageMarkers
                .Select(m => ((int Stage, int Round, double OffsetSeconds)?)m)
                .LastOrDefault(m => m!.Value.OffsetSeconds <= ev.OffsetSeconds);
            var nextStage = stageMarkers
                .Select(m => ((int Stage, int Round, double OffsetSeconds)?)m)
                .FirstOrDefault(m => m!.Value.OffsetSeconds > ev.OffsetSeconds);
            var matchingStandard = StandardStageTuples
                .Where(tuple => !seenStages.Contains($"{tuple.Stage}-{tuple.Round}"))
                .Where(tuple =>
                    (prevStage is null || CompareStage((prevStage.Value.Stage, prevStage.Value.Round), tuple) < 0) &&
                    (nextStage is null || CompareStage(tuple, (nextStage.Value.Stage, nextStage.Value.Round)) < 0))
                .ToArray();

            var stageLabel = matchingStandard.Length == 1
                ? $"{matchingStandard[0].Stage}-{matchingStandard[0].Round}"
                : "增幅裝置";
            if (matchingStandard.Length == 1)
            {
                seenStages.Add(stageLabel);
            }

            var (chStart, chEnd) = GetBounds(ev.OffsetSeconds);
            anchors.Add(new Anchor(
                stageLabel,
                ev.OffsetSeconds,
                Math.Max(chStart, ev.OffsetSeconds - PreRollSeconds),
                Math.Min(chEnd, ev.OffsetSeconds + ScanPostRollSeconds),
                IsExplicit: false));
        }

        // Pass 3: recover missing standard augment rounds using neighboring stage markers.
        for (var i = 0; i < StandardStageTuples.Length; i++)
        {
            var target = StandardStageTuples[i];
            var stageName = $"{target.Stage}-{target.Round}";
            if (seenStages.Contains(stageName)) continue;

            var prev = stageMarkers.LastOrDefault(m => CompareStage((m.Stage, m.Round), target) < 0);
            var next = stageMarkers.FirstOrDefault(m => CompareStage((m.Stage, m.Round), target) > 0);
            var expectedPrev = i switch { 0 => (1, 4), 1 => (3, 1), _ => (4, 1) };
            var expectedNext = i switch { 0 => (2, 2), 1 => (3, 3), _ => (4, 3) };

            if (prev != default && next != default && next.OffsetSeconds > prev.OffsetSeconds)
            {
                var (prevStart, prevEnd) = GetBounds(prev.OffsetSeconds);
                var (nextStart, _) = GetBounds(next.OffsetSeconds);
                if (Math.Abs(prevStart - nextStart) < 0.01 && next.OffsetSeconds - prev.OffsetSeconds <= 240)
                {
                    var center = (prev.OffsetSeconds + next.OffsetSeconds) / 2.0;
                    if (!anchors.Any(a => Math.Abs(a.EventOffsetSeconds - center) <= 45))
                    {
                        seenStages.Add(stageName);
                        anchors.Add(new Anchor(
                            stageName,
                            prev.OffsetSeconds,
                            Math.Max(prevStart, prev.OffsetSeconds),
                            Math.Min(prevEnd, next.OffsetSeconds),
                            IsExplicit: false));
                        continue;
                    }
                }
            }

            if (prev != default && (prev.Stage, prev.Round) == expectedPrev)
            {
                var (chStart, chEnd) = GetBounds(prev.OffsetSeconds);
                if (chEnd - prev.OffsetSeconds >= 30)
                {
                    var scanStart = Math.Max(chStart, prev.OffsetSeconds + 10);
                    var scanEnd = Math.Min(chEnd, prev.OffsetSeconds + 140);
                    if (scanEnd > scanStart && !anchors.Any(a => a.ScanStart < scanEnd && scanStart < a.ScanEnd))
                    {
                        seenStages.Add(stageName);
                        anchors.Add(new Anchor(stageName, prev.OffsetSeconds + 25, scanStart, scanEnd, IsExplicit: false));
                        continue;
                    }
                }
            }

            if (next != default && (next.Stage, next.Round) == expectedNext)
            {
                var (chStart, chEnd) = GetBounds(next.OffsetSeconds);
                if (next.OffsetSeconds - chStart >= 20)
                {
                    var scanStart = Math.Max(chStart, next.OffsetSeconds - 120);
                    var scanEnd = Math.Min(chEnd, next.OffsetSeconds + 15);
                    if (scanEnd > scanStart && !anchors.Any(a => a.ScanStart < scanEnd && scanStart < a.ScanEnd))
                    {
                        seenStages.Add(stageName);
                        anchors.Add(new Anchor(stageName, Math.Max(chStart, next.OffsetSeconds - 45), scanStart, scanEnd, IsExplicit: false));
                    }
                }
            }
        }

        return anchors.OrderBy(a => a.ScanStart).ThenBy(a => a.EventOffsetSeconds).ToArray();
    }

    private static int CompareStage((int Stage, int Round) a, (int Stage, int Round) b) =>
        a.Stage != b.Stage ? a.Stage.CompareTo(b.Stage) : a.Round.CompareTo(b.Round);

    internal static CardCatalog BuildCatalog(IEnumerable<TftAugmentCatalog.Card> cards)
    {
        var exact = new Dictionary<string, TftAugmentCatalog.Card>(StringComparer.Ordinal);
        foreach (var group in cards
                     .Select(card => (Key: TftAugmentCatalog.Normalize(card.Name), Card: card))
                     .Where(item => item.Key.Length > 0)
                     .GroupBy(item => item.Key))
        {
            var distinctIds = group.Select(item => item.Card.Id).Distinct().Count();
            if (distinctIds == 1)
            {
                exact[group.Key] = group.First().Card;
            }
            else
            {
                var representative = group
                    .Select(item => item.Card)
                    .OrderBy(card => card.Name.Length)
                    .ThenBy(card => card.Name, StringComparer.Ordinal)
                    .First();
                exact[group.Key] = representative with { Id = $"name:{group.Key}", Description = null };
            }
        }

        var allKeys = exact.Keys.ToHashSet(StringComparer.Ordinal);
        var baseIdSets = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var hasHigherTierIds = new HashSet<string>(StringComparer.Ordinal);
        var entries = exact.Values.ToArray();

        foreach (var (key, card) in exact)
        {
            var stem = CardCatalog.StripTierSuffix(key, allKeys);
            if (!baseIdSets.TryGetValue(stem, out var ids))
            {
                ids = new HashSet<string>(StringComparer.Ordinal);
                baseIdSets[stem] = ids;
            }
            ids.Add(card.Id);
        }

        for (var i = 0; i < entries.Length; i++)
        {
            var a = entries[i];
            var specA = TierSpecificity(a.Name);
            for (var j = 0; j < entries.Length; j++)
            {
                if (i == j) continue;
                var b = entries[j];
                if (a.Id != b.Id &&
                    AreSameAugmentFamily(a.Name, b.Name) &&
                    TierSpecificity(b.Name) > specA)
                {
                    hasHigherTierIds.Add(a.Id);
                    break;
                }
            }
        }

        var baseNameCounts = baseIdSets.ToDictionary(pair => pair.Key, pair => pair.Value.Count, StringComparer.Ordinal);
        return new CardCatalog(exact, baseNameCounts, allKeys, hasHigherTierIds);
    }

    private static string? LanguageKey(string tag)
    {
        if (tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return "en_US";
        if (tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return tag.Contains("Hant", StringComparison.OrdinalIgnoreCase) ||
                tag.EndsWith("-TW", StringComparison.OrdinalIgnoreCase) ||
                tag.EndsWith("-HK", StringComparison.OrdinalIgnoreCase) ||
                tag.EndsWith("-MO", StringComparison.OrdinalIgnoreCase)
                    ? "zh_TW" : "zh_CN";
        }
        return null;
    }

    private static string? SiblingChineseLocale(string locale) => locale switch
    {
        "zh_TW" => "zh_CN",
        "zh_CN" => "zh_TW",
        _ => null
    };

    private sealed record FrameScanSession(
        (string Locale, OcrEngine Engine)? ActiveEngine,
        CardCatalog? ActiveCatalog,
        float[]?[] IconTemplates,
        float[]?[] PanelTemplates,
        double? LastRefinedOfferTime);

    private static Process StartCropFfmpeg(
        string file,
        string ffmpeg,
        double start,
        double end,
        int fps,
        int cropX = CropX,
        int cropY = CropY,
        int cropWidth = CropWidth,
        int cropHeight = CropHeight)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        var vf =
            $"fps={fps},scale=w='trunc(iw*1080/ih/2)*2':h=1080:flags=lanczos," +
            "crop=w='min(iw,1920)':h=1080:x='(iw-ow)/2':y=0," +
            "pad=w=1920:h=1080:x='(ow-iw)/2':y=0," +
            $"crop={cropWidth}:{cropHeight}:{cropX}:{cropY},format=gray";

        foreach (var arg in new[]
        {
            "-nostdin", "-hide_banner", "-loglevel", "error", "-threads",
            end - start >= 8.0 ? TftPostgameDecodePolicy.InputThreads : "1",
            "-ss", start.ToString(CultureInfo.InvariantCulture), "-i", file,
            "-t", (end - start).ToString(CultureInfo.InvariantCulture),
            "-map", "0:v:0", "-filter_threads", "1",
            "-vf", vf,
            "-an", "-sn", "-threads", "1", "-f", "rawvideo", "pipe:1"
        })
        {
            psi.ArgumentList.Add(arg);
        }

        var process = Process.Start(psi) ?? throw new IOException("Could not start FFmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return process;
    }

    private static async Task<FrameScanSession> ReadFramesAsync(
        string file,
        string ffmpeg,
        double start,
        double end,
        (string Locale, OcrEngine Engine)[] engines,
        Dictionary<string, CardCatalog> catalogs,
        TftAugmentRoundTracker tracker,
        IReadOnlyList<TftAugmentClickHint>? clickHints,
        Action<double>? onOffset,
        Action? onRefine,
        CancellationToken ct)
    {
        using var process = StartCropFfmpeg(file, ffmpeg, start, end, SampleRate);
        var stderr = process.StandardError.ReadToEndAsync();
        (string Locale, OcrEngine Engine)? selectedEngine = null;
        string? selectedCatalogLocale = null;
        CardCatalog? activeCatalog = null;
        var icons = new (TftAugmentCatalog.Card Card, float[] Pixels)?[3];
        var slotCommittedIcons = new float[]?[3];
        var slotCommittedIconFrames = new int[3];
        var slotCommittedCardIds = new string?[3];
        var preClickIcons = new float[]?[3];
        var preClickPanels = new float[]?[3];
        double? lastRefinedOfferTime = null;

        try
        {
            var frame = new byte[CropWidth * CropHeight];
            var frameIndex = 0;

            while (await ReadFrameAsync(process.StandardOutput.BaseStream, frame, ct))
            {
                var offset = start + (double)frameIndex / SampleRate;
                var currentFrameIndex = frameIndex++;
                if (currentFrameIndex % 5 == 4)
                {
                    await Task.Delay(12, ct);
                }
                onOffset?.Invoke(offset);

                // After offers were seen, stop waiting once ReopenGraceSeconds elapses after the last visible offer.
                // Return directly (do not break into WaitForExitAsync) so finally kills FFmpeg immediately instead of deadlocking on stdout.
                if (tracker.HasAnyObservedOffers && ShouldStopWaitingForReopen(tracker.LastOfferTime, offset))
                {
                    return new FrameScanSession(selectedEngine, activeCatalog, preClickIcons, preClickPanels, lastRefinedOfferTime);
                }

                // While waiting outside the immediate post-close selection window for a potential Hide -> Show reopen,
                // throttle OCR checks cleanly (3 fps up to 25s, 2 fps up to 55s) instead of returning prematurely.
                if (tracker.HasAnyObservedOffers &&
                    !tracker.CanObserveSelection(offset) &&
                    ShouldSkipIdleReopenCheck(tracker.LastOfferTime, offset, currentFrameIndex))
                {
                    continue;
                }

                var visible = false;
                if (selectedEngine is { } current)
                {
                    visible = await IsHeadingVisibleAsync(current.Engine, frame, ct);
                }
                else
                {
                    foreach (var engine in engines)
                    {
                        if (!await IsHeadingVisibleAsync(engine.Engine, frame, ct)) continue;
                        selectedEngine = engine;
                        selectedCatalogLocale = engine.Locale;
                        visible = true;
                        break;
                    }
                }

                // Fallback probe when heading OCR misses (e.g. shimmer/overlay) before an offer is active.
                if (!visible &&
                    !tracker.CanObserveSelection(offset) &&
                    currentFrameIndex % (tracker.HasAnyObservedOffers ? 6 : 3) == 0)
                {
                    var probeResult = await ProbeVisibleCardsAsync(
                        frame, engines, selectedEngine, selectedCatalogLocale, catalogs, ct);
                    if (probeResult is { } hit)
                    {
                        selectedEngine = hit.Engine;
                        selectedCatalogLocale = hit.CatalogLocale;
                        activeCatalog = catalogs.GetValueOrDefault(hit.CatalogLocale);
                        ObserveAndSnapshotTemplates(
                            frame, hit.Slots, offset, tracker,
                            icons, slotCommittedIcons, slotCommittedIconFrames, slotCommittedCardIds,
                            preClickIcons, preClickPanels);
                        continue;
                    }
                }

                if (selectedEngine is not { } active) continue;

                var activeCatalogLocale = selectedCatalogLocale ?? active.Locale;
                if (!catalogs.TryGetValue(activeCatalogLocale, out var catalog))
                {
                    if (SiblingChineseLocale(activeCatalogLocale) is not { } sibling ||
                        !catalogs.TryGetValue(sibling, out catalog))
                    {
                        continue;
                    }
                    activeCatalogLocale = sibling;
                    selectedCatalogLocale = sibling;
                }
                activeCatalog = catalog;

                if (visible)
                {
                    var slotLines = new IReadOnlyList<string>[3];
                    var slots = new TftAugmentCatalog.Card?[3];
                    for (var slot = 0; slot < slots.Length; slot++)
                    {
                        var lines = await RecognizeLinesAsync(
                            active.Engine, frame, 354 + slot * 432, 504, 348, 84, highContrast: false, ct);
                        var card = MatchCardLines(lines, catalog);
                        if (card is null || catalog.HasHigherTierSibling(card))
                        {
                            var hcLines = await RecognizeLinesAsync(
                                active.Engine, frame, 354 + slot * 432, 504, 348, 84, highContrast: true, ct);
                            if (hcLines.Count > 0)
                            {
                                var hcCard = MatchCardLines(hcLines, catalog);
                                if (card is null && hcCard is not null)
                                {
                                    lines = hcLines;
                                    card = hcCard;
                                }
                                else if (card is not null &&
                                         hcCard is not null &&
                                         hcCard.Id != card.Id &&
                                         AreSameAugmentFamily(card.Name, hcCard.Name) &&
                                         TierSpecificity(hcCard.Name) > TierSpecificity(card.Name))
                                {
                                    lines = hcLines;
                                    card = hcCard;
                                }
                            }
                        }
                        slotLines[slot] = lines;
                        slots[slot] = card;
                    }

                    // Cross-locale Chinese fallback (e.g. Windows OCR is zh-CN while game client is zh-TW or vice versa).
                    if (slots.All(s => s is null) &&
                        SiblingChineseLocale(activeCatalogLocale) is { } altLocale &&
                        catalogs.TryGetValue(altLocale, out var altCatalog))
                    {
                        var altSlots = new TftAugmentCatalog.Card?[3];
                        for (var slot = 0; slot < 3; slot++)
                        {
                            altSlots[slot] = MatchCardLines(slotLines[slot], altCatalog);
                        }
                        if (altSlots.Count(s => s is not null) > 0)
                        {
                            slots = altSlots;
                            selectedCatalogLocale = altLocale;
                            activeCatalog = altCatalog;
                        }
                    }

                    ObserveAndSnapshotTemplates(
                        frame, slots, offset, tracker,
                        icons, slotCommittedIcons, slotCommittedIconFrames, slotCommittedCardIds,
                        preClickIcons, preClickPanels);
                }
                else if (tracker.CanObserveSelection(offset))
                {
                    var confirmingSlots = new TftAugmentCatalog.Card?[3];
                    for (var slot = 0; slot < confirmingSlots.Length; slot++)
                    {
                        var lines = await RecognizeLinesAsync(
                            active.Engine, frame, 336 + slot * 432, 492, 384, 104, highContrast: false, ct);
                        var card = MatchCardLines(lines, catalog);
                        if (card is null || catalog.HasHigherTierSibling(card))
                        {
                            var hcLines = await RecognizeLinesAsync(
                                active.Engine, frame, 336 + slot * 432, 492, 384, 104, highContrast: true, ct);
                            var hcCard = MatchCardLines(hcLines, catalog);
                            if (card is null && hcCard is not null)
                            {
                                card = hcCard;
                            }
                            else if (card is not null &&
                                     hcCard is not null &&
                                     hcCard.Id != card.Id &&
                                     AreSameAugmentFamily(card.Name, hcCard.Name) &&
                                     TierSpecificity(hcCard.Name) > TierSpecificity(card.Name))
                            {
                                card = hcCard;
                            }
                        }
                        confirmingSlots[slot] = card;
                    }

                    var matchedCount = confirmingSlots.Count(c => c is not null);
                    if (matchedCount >= 2)
                    {
                        ObserveAndSnapshotTemplates(
                            frame, confirmingSlots, offset, tracker,
                            icons, slotCommittedIcons, slotCommittedIconFrames, slotCommittedCardIds,
                            preClickIcons, preClickPanels);
                    }
                    else if (matchedCount == 1)
                    {
                        var slotIdx = Array.FindIndex(confirmingSlots, c => c is not null);
                        var card = confirmingSlots[slotIdx]!;
                        if (tracker.IsActiveCandidate(card, slotIdx, offset))
                        {
                            tracker.ObserveSelectionEvidence(card, offset, fromText: true, score: 1.0);
                        }
                    }
                    else
                    {
                        var iconHit = FindRemainingIcon(frame, icons);
                        if (iconHit is { } hit)
                        {
                            tracker.ObserveSelectionEvidence(hit.Card, offset, fromText: false, score: hit.Score);
                        }
                    }
                }
            }
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new IOException(await stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
            }
            await stderr;
        }

        return new FrameScanSession(selectedEngine, activeCatalog, preClickIcons, preClickPanels, lastRefinedOfferTime);
    }

    private static void ObserveAndSnapshotTemplates(
        byte[] frame,
        TftAugmentCatalog.Card?[] slots,
        double offset,
        TftAugmentRoundTracker tracker,
        (TftAugmentCatalog.Card Card, float[] Pixels)?[] icons,
        float[]?[] slotCommittedIcons,
        int[] slotCommittedIconFrames,
        string?[] slotCommittedCardIds,
        float[]?[] preClickIcons,
        float[]?[] preClickPanels)
    {
        var currentIcons = new float[3][];
        var sameVisual = new bool[3];
        for (var slot = 0; slot < 3; slot++)
        {
            currentIcons[slot] = ReadIcon(frame, 528 + slot * 432, 417, 123);
            if (slotCommittedIcons[slot] is { } committed &&
                DotProduct(currentIcons[slot], committed) >= 0.72)
            {
                sameVisual[slot] = true;
            }
        }

        tracker.ObserveOptions(slots, offset, sameVisual);

        var hasAnyMatch = slots.Any(s => s is not null);
        for (var slot = 0; slot < 3; slot++)
        {
            var committedId = tracker.CurrentSlotCardId(slot);
            if (committedId != slotCommittedCardIds[slot])
            {
                slotCommittedCardIds[slot] = committedId;
                slotCommittedIconFrames[slot] = 0;
                slotCommittedIcons[slot] = null;
            }

            if (committedId is not null && (slotCommittedIcons[slot] is null || slotCommittedIconFrames[slot] < 3))
            {
                slotCommittedIcons[slot] = currentIcons[slot];
                slotCommittedIconFrames[slot]++;
            }

            if (slots[slot] is { } card && (icons[slot]?.Card.Id != card.Id || slotCommittedIconFrames[slot] <= 3))
            {
                icons[slot] = (card, slotCommittedIcons[slot] ?? currentIcons[slot]);
            }

            // Never overwrite templates on empty [null, null, null] frames (e.g. post-augment Item Anvils).
            if (hasAnyMatch && committedId is not null)
            {
                preClickIcons[slot] = slotCommittedIcons[slot] ?? currentIcons[slot];
                preClickPanels[slot] = ReadCardPanel(frame, 528 + slot * 432, 420, 300, 350);
            }
        }
    }

    internal sealed record OpenFrameSample(
        double Offset,
        double[] BorderLuma,
        double[] BodyLuma,
        double[] LocalMotion,
        bool[] RerollTransition);

    internal static bool ShouldStopWaitingForReopen(double? lastOfferTime, double offset) =>
        lastOfferTime is { } lo && offset - lo > ReopenGraceSeconds;

    internal static bool ShouldSkipIdleReopenCheck(double? lastOfferTime, double offset, int frameIndex)
    {
        if (lastOfferTime is not { } lo) return false;
        var elapsed = offset - lo;
        if (elapsed <= 4.5) return false;
        if (elapsed <= 25.0) return frameIndex % 2 != 0;
        return frameIndex % 3 != 0;
    }

    internal sealed record LeftTotemMatchResult(int Slot, int Votes, double PeakScore, double PeakMargin);

    internal static TftAugmentClickHint? FindMatchingClickHint(
        IReadOnlyList<TftAugmentClickHint>? hints,
        double closeTime,
        TftAugmentRoundTracker tracker)
    {
        if (hints is null || hints.Count == 0) return null;

        return hints
            .Where(h => h.OffsetSeconds >= closeTime - 1.25 &&
                        h.OffsetSeconds <= closeTime + 0.20 &&
                        tracker.CurrentSlotCardId(h.Slot) is not null)
            .OrderBy(h => Math.Abs(h.OffsetSeconds - (closeTime - 0.10)))
            .ThenByDescending(h => h.OffsetSeconds)
            .FirstOrDefault();
    }

    internal static int? ResolveFinalSelectionSlot(
        LeftTotemMatchResult? totem,
        TftAugmentClickHint? clickHint)
    {
        if (clickHint is not null)
        {
            if (totem is not null &&
                totem.Slot != clickHint.Slot &&
                totem.Votes >= 3 &&
                totem.PeakScore >= 0.72 &&
                totem.PeakMargin >= 0.18)
            {
                return totem.Slot;
            }
            return clickHint.Slot;
        }

        return totem?.Slot;
    }

    internal static bool TryMatchClickHint(
        IReadOnlyList<TftAugmentClickHint>? hints,
        double closeTime,
        TftAugmentRoundTracker tracker)
    {
        var match = FindMatchingClickHint(hints, closeTime, tracker);
        return match is not null && tracker.TrySelectSlot(match.Slot, match.OffsetSeconds);
    }

    internal static int? EvaluatePreClickHoverAndFlash(
        IReadOnlyList<OpenFrameSample> openHistory,
        double[] closingPeakFlash,
        bool[] validSlots,
        int consecutiveClosedFrames)
    {
        if (openHistory.Count < 4 || consecutiveClosedFrames < 3) return null;

        var finalBorder = new double[3];
        var temporalLift = new double[3];
        var motionScore = new double[3];
        var evaluated = new bool[3];

        for (var slot = 0; slot < 3; slot++)
        {
            if (!validSlots[slot]) continue;

            var startIdx = 0;
            for (var i = openHistory.Count - 1; i >= 0; i--)
            {
                if (openHistory[i].RerollTransition[slot])
                {
                    startIdx = i + 1;
                    break;
                }
            }

            var sliceCount = openHistory.Count - startIdx;
            if (sliceCount < 2) continue;
            evaluated[slot] = true;

            var finalLen = Math.Min(10, sliceCount);
            var finalStart = openHistory.Count - finalLen;
            double finalBorderSum = 0;
            double finalBodySum = 0;
            var borders = new List<double>(sliceCount);
            var bodies = new List<double>(sliceCount);

            for (var i = startIdx; i < openHistory.Count; i++)
            {
                var sample = openHistory[i];
                borders.Add(sample.BorderLuma[slot]);
                bodies.Add(sample.BodyLuma[slot]);
                if (i >= finalStart)
                {
                    finalBorderSum += sample.BorderLuma[slot];
                    finalBodySum += sample.BodyLuma[slot];
                }
            }

            finalBorder[slot] = finalBorderSum / finalLen;
            var finalBody = finalBodySum / finalLen;
            borders.Sort();
            bodies.Sort();
            var p20Idx = Math.Clamp((int)Math.Floor((sliceCount - 1) * 0.20), 0, sliceCount - 1);
            var baseBorder = borders[p20Idx];
            var baseBody = bodies[p20Idx];

            temporalLift[slot] = Math.Max(0, 0.65 * (finalBorder[slot] - baseBorder) + 0.35 * (finalBody - baseBody));

            var motionLen = Math.Min(24, sliceCount);
            var motionStart = openHistory.Count - motionLen;
            double motionWeightedSum = 0;
            double motionWeightTotal = 0;
            for (var i = motionStart; i < openHistory.Count; i++)
            {
                var weight = i >= finalStart ? 2.0 : 1.0;
                motionWeightedSum += openHistory[i].LocalMotion[slot] * weight;
                motionWeightTotal += weight;
            }
            motionScore[slot] = motionWeightTotal > 0 ? motionWeightedSum / motionWeightTotal : 0;
        }

        if (!evaluated.Any(v => v)) return null;

        var motionSum = 0.0;
        for (var slot = 0; slot < 3; slot++)
        {
            if (evaluated[slot]) motionSum += motionScore[slot];
        }

        var scores = new double[3];
        var motionNorm = new double[3];
        for (var slot = 0; slot < 3; slot++)
        {
            if (!evaluated[slot])
            {
                scores[slot] = double.NegativeInfinity;
                continue;
            }

            var otherMaxBorder = double.NegativeInfinity;
            for (var other = 0; other < 3; other++)
            {
                if (other != slot && evaluated[other])
                {
                    otherMaxBorder = Math.Max(otherMaxBorder, finalBorder[other]);
                }
            }

            var crossBorderAdv = double.IsFinite(otherMaxBorder)
                ? Math.Max(0, finalBorder[slot] - otherMaxBorder)
                : 0;
            motionNorm[slot] = motionSum > 0.01 ? motionScore[slot] / motionSum : 0;
            var motionBonus = motionNorm[slot] > 0.45 ? (motionNorm[slot] - 0.33) * 18.0 : 0.0;
            var flashBonus = Math.Max(0, closingPeakFlash[slot]) * 0.55;

            scores[slot] = temporalLift[slot] + crossBorderAdv * 0.75 + motionBonus + flashBonus;
        }

        var rank = Enumerable.Range(0, 3)
            .Where(i => evaluated[i])
            .OrderByDescending(i => scores[i])
            .ToArray();
        if (rank.Length == 0) return null;

        var best = rank[0];
        var second = rank.Length > 1 ? rank[1] : -1;
        var secondScore = second >= 0 ? scores[second] : 0;

        if (scores[best] >= 4.0 &&
            (scores[best] - secondScore) >= 2.2 &&
            scores[best] >= secondScore * 1.35)
        {
            return best;
        }

        var motionRank = Enumerable.Range(0, 3)
            .Where(i => evaluated[i])
            .OrderByDescending(i => motionScore[i])
            .ToArray();
        var motionBest = motionRank[0];
        var motionSecond = motionRank.Length > 1 ? motionRank[1] : -1;
        if (motionScore[motionBest] >= 1.2 &&
            motionNorm[motionBest] >= 0.58 &&
            (motionSecond < 0 || motionScore[motionBest] >= motionScore[motionSecond] * 1.8))
        {
            return motionBest;
        }

        return null;
    }

    private static (double[] BorderLuma, double[] BodyLuma) MeasureCardLuminance(
        byte[] frame,
        int cropX,
        int cropY,
        int cropWidth,
        int cropHeight)
    {
        var borderLuma = new double[3];
        var bodyLuma = new double[3];
        const int cardTop = 260;
        const int cardBottom = 765;
        const int innerTop = 276;
        const int innerBottom = 749;

        for (var slot = 0; slot < 3; slot++)
        {
            var cx = 528 + slot * 432;
            var left = cx - 188;
            var right = cx + 188;
            var innerLeft = cx - 172;
            var innerRight = cx + 172;

            var yMin = Math.Clamp(cardTop - cropY, 0, cropHeight - 1);
            var yMax = Math.Clamp(cardBottom - cropY, yMin + 1, cropHeight);
            var xMin = Math.Clamp(left - cropX, 0, cropWidth - 1);
            var xMax = Math.Clamp(right - cropX, xMin + 1, cropWidth);

            double borderSum = 0;
            var borderCount = 0;
            double bodySum = 0;
            var bodyCount = 0;

            for (var py = yMin; py < yMax; py += 4)
            {
                var screenY = cropY + py;
                var rowOffset = py * cropWidth;
                var isVerticalBorder = screenY < innerTop || screenY > innerBottom;
                for (var px = xMin; px < xMax; px += 4)
                {
                    var screenX = cropX + px;
                    var v = frame[rowOffset + px];
                    if (isVerticalBorder || screenX < innerLeft || screenX > innerRight)
                    {
                        borderSum += v;
                        borderCount++;
                    }
                    else
                    {
                        bodySum += v;
                        bodyCount++;
                    }
                }
            }

            borderLuma[slot] = borderCount > 0 ? borderSum / borderCount : 0;
            bodyLuma[slot] = bodyCount > 0 ? bodySum / bodyCount : 0;
        }

        return (borderLuma, bodyLuma);
    }

    private static (double[] Motion, bool[] RerollTransition) MeasureCardMotion(
        byte[]? prevFrame,
        byte[] frame,
        int cropX,
        int cropY,
        int cropWidth,
        int cropHeight)
    {
        var motion = new double[3];
        var reroll = new bool[3];
        if (prevFrame is null) return (motion, reroll);

        const int yTop = 270;
        const int yBottom = 755;

        for (var slot = 0; slot < 3; slot++)
        {
            var cx = 528 + slot * 432;
            var yMin = Math.Clamp(yTop - cropY, 0, cropHeight - 1);
            var yMax = Math.Clamp(yBottom - cropY, yMin + 1, cropHeight);
            var xMin = Math.Clamp(cx - 175 - cropX, 0, cropWidth - 1);
            var xMax = Math.Clamp(cx + 175 - cropX, xMin + 1, cropWidth);

            double excessSum = 0;
            double rawSum = 0;
            var count = 0;

            for (var py = yMin; py < yMax; py += 4)
            {
                var rowOffset = py * cropWidth;
                for (var px = xMin; px < xMax; px += 4)
                {
                    var idx = rowOffset + px;
                    var diff = Math.Abs(frame[idx] - prevFrame[idx]);
                    rawSum += diff;
                    if (diff >= 8)
                    {
                        excessSum += Math.Min(diff - 6, 90);
                    }
                    count++;
                }
            }

            if (count > 0)
            {
                motion[slot] = excessSum / count;
                reroll[slot] = rawSum / count >= 14.0;
            }
        }

        return (motion, reroll);
    }

    private static async Task AnalyzeSelectionWindowAsync(
        string file,
        string ffmpeg,
        double microStart,
        double microEnd,
        (string Locale, OcrEngine Engine) activeEngine,
        CardCatalog catalog,
        float[]?[] iconTemplates,
        float[]?[] panelTemplates,
        TftAugmentRoundTracker tracker,
        IReadOnlyList<TftAugmentClickHint>? clickHints,
        CancellationToken ct)
    {
        if (iconTemplates.Count(t => t is not null) < 2 && panelTemplates.Count(t => t is not null) < 2)
        {
            return;
        }

        using var process = StartCropFfmpeg(
            file,
            ffmpeg,
            microStart,
            microEnd,
            SelectionSampleRate,
            SelCropX,
            SelCropY,
            SelCropWidth,
            SelCropHeight);
        var stderr = process.StandardError.ReadToEndAsync();
        var dominanceFrames = new int[3];
        var dominanceMarginSum = new double[3];
        var peakScore = new double[3];
        var peakMargin = new double[3];
        var lastStandingFrame = new int[3];
        var firstDominantTime = new double?[3];
        var closingFrameCount = 0;
        double? closeTime = null;

        var openHistory = new List<OpenFrameSample>(64);
        byte[]? prevOpenFrame = null;
        var validSlots = Enumerable.Range(0, 3).Select(i => tracker.CurrentSlotCardId(i) is not null).ToArray();
        var earlyMaxBorderLuma = new double[3];
        var earlyMaxBodyLuma = new double[3];
        var settledBorderSum = new double[3];
        var settledBodySum = new double[3];
        var settledCount = 0;
        var preCloseBorderLuma = new double[3];
        var preCloseBodyLuma = new double[3];

        try
        {
            var frame = new byte[SelCropWidth * SelCropHeight];
            var frameIndex = 0;

            while (await ReadFrameAsync(process.StandardOutput.BaseStream, frame, ct))
            {
                var offset = microStart + (double)frameIndex++ / SelectionSampleRate;

                var currentPanels = new float[3][];
                var openCount = 0;
                for (var slot = 0; slot < 3; slot++)
                {
                    currentPanels[slot] = ReadCardPanel(
                        frame, 528 + slot * 432, 420, 300, 350,
                        SelCropX, SelCropY, SelCropWidth, SelCropHeight);
                    if (panelTemplates[slot] is { } tpl && DotProduct(currentPanels[slot], tpl) >= 0.72)
                    {
                        openCount++;
                    }
                }

                if (openCount >= 2)
                {
                    var (borderLuma, bodyLuma) = MeasureCardLuminance(frame, SelCropX, SelCropY, SelCropWidth, SelCropHeight);
                    var (motion, reroll) = MeasureCardMotion(prevOpenFrame, frame, SelCropX, SelCropY, SelCropWidth, SelCropHeight);
                    if (openHistory.Count >= 60) openHistory.RemoveAt(0);
                    openHistory.Add(new OpenFrameSample(offset, borderLuma, bodyLuma, motion, reroll));
                    prevOpenFrame ??= new byte[frame.Length];
                    Buffer.BlockCopy(frame, 0, prevOpenFrame, 0, frame.Length);

                    // Cards are still solidly open before the click: refresh baseline templates and reset closing streak.
                    for (var slot = 0; slot < 3; slot++)
                    {
                        if (panelTemplates[slot] is not null)
                        {
                            panelTemplates[slot] = currentPanels[slot];
                            iconTemplates[slot] = ReadIcon(
                                frame, 528 + slot * 432, 417, 123,
                                SelCropX, SelCropY, SelCropWidth, SelCropHeight);
                        }
                    }
                    closingFrameCount = 0;
                    closeTime = null;
                    settledCount = 0;
                    Array.Clear(earlyMaxBorderLuma);
                    Array.Clear(earlyMaxBodyLuma);
                    Array.Clear(settledBorderSum);
                    Array.Clear(settledBodySum);
                    Array.Clear(dominanceFrames);
                    Array.Clear(dominanceMarginSum);
                    Array.Clear(peakScore);
                    Array.Clear(peakMargin);
                    Array.Clear(lastStandingFrame);
                    Array.Clear(firstDominantTime);
                    continue;
                }

                closingFrameCount++;
                closeTime ??= offset;

                if (closingFrameCount == 1 && openHistory.Count > 0)
                {
                    var lastOpen = openHistory[^1];
                    Array.Copy(lastOpen.BorderLuma, preCloseBorderLuma, 3);
                    Array.Copy(lastOpen.BodyLuma, preCloseBodyLuma, 3);
                }

                if (closingFrameCount >= 2 && TryMatchClickHint(clickHints, closeTime.Value, tracker))
                {
                    return;
                }

                if (closingFrameCount <= 4)
                {
                    var (cb, cbody) = MeasureCardLuminance(frame, SelCropX, SelCropY, SelCropWidth, SelCropHeight);
                    for (var slot = 0; slot < 3; slot++)
                    {
                        earlyMaxBorderLuma[slot] = Math.Max(earlyMaxBorderLuma[slot], cb[slot]);
                        earlyMaxBodyLuma[slot] = Math.Max(earlyMaxBodyLuma[slot], cbody[slot]);
                    }
                }
                else if (closingFrameCount is >= 8 and <= 14)
                {
                    var (sb, sbody) = MeasureCardLuminance(frame, SelCropX, SelCropY, SelCropWidth, SelCropHeight);
                    settledCount++;
                    for (var slot = 0; slot < 3; slot++)
                    {
                        settledBorderSum[slot] += sb[slot];
                        settledBodySum[slot] += sbody[slot];
                    }
                }

                var scores = new double[3];
                for (var slot = 0; slot < 3; slot++)
                {
                    double iconScore = 0;
                    if (iconTemplates[slot] is { } iconTpl)
                    {
                        var slideXs = slot switch
                        {
                            0 => new[] { 528, 672, 816, 960 },
                            1 => new[] { 960 },
                            _ => new[] { 1392, 1248, 1104, 960 }
                        };
                        foreach (var cx in slideXs)
                        {
                            foreach (var cy in new[] { 368, 392, 416, 440 })
                            {
                                foreach (var sz in new[] { 96, 110, 123, 138, 156, 174 })
                                {
                                    var obs = ReadIcon(
                                        frame, cx, cy, sz,
                                        SelCropX, SelCropY, SelCropWidth, SelCropHeight);
                                    iconScore = Math.Max(iconScore, DotProduct(iconTpl, obs));
                                }
                            }
                        }
                    }

                    double panelScore = 0;
                    if (panelTemplates[slot] is { } panelTpl)
                    {
                        panelScore = DotProduct(currentPanels[slot], panelTpl);
                        if (slot != 1)
                        {
                            panelScore = Math.Max(panelScore, DotProduct(currentPanels[1], panelTpl));
                        }
                    }

                    scores[slot] = Math.Max(iconScore, panelScore * 0.95);
                    if (scores[slot] >= 0.42)
                    {
                        lastStandingFrame[slot] = closingFrameCount;
                    }
                }

                var rank = Enumerable.Range(0, 3).OrderByDescending(i => scores[i]).ToArray();
                var best = rank[0];
                var second = rank[1];
                var margin = scores[best] - scores[second];
                if (scores[best] >= 0.25 && margin >= 0.08)
                {
                    dominanceFrames[best]++;
                    dominanceMarginSum[best] += margin;
                    peakScore[best] = Math.Max(peakScore[best], scores[best]);
                    peakMargin[best] = Math.Max(peakMargin[best], margin);
                    firstDominantTime[best] ??= offset;
                }

                // On early closing frames, OCR all 3 expanded card slots to catch any single remaining card.
                if (closingFrameCount <= 12 && closingFrameCount % 2 == 1)
                {
                    var matchedCandidates = new List<(int Pos, TftAugmentCatalog.Card Card)>(3);
                    for (var pos = 0; pos < 3; pos++)
                    {
                        var lines = await RecognizeLinesAsync(
                            activeEngine.Engine, frame, 336 + pos * 432, 492, 384, 104, highContrast: false, ct,
                            SelCropX, SelCropY, SelCropWidth, SelCropHeight);
                        var card = MatchCardLines(lines, catalog);
                        if (card is null || catalog.HasHigherTierSibling(card))
                        {
                            var hcLines = await RecognizeLinesAsync(
                                activeEngine.Engine, frame, 336 + pos * 432, 492, 384, 104, highContrast: true, ct,
                                SelCropX, SelCropY, SelCropWidth, SelCropHeight);
                            var hcCard = MatchCardLines(hcLines, catalog);
                            if (card is null && hcCard is not null)
                            {
                                card = hcCard;
                            }
                            else if (card is not null &&
                                     hcCard is not null &&
                                     hcCard.Id != card.Id &&
                                     AreSameAugmentFamily(card.Name, hcCard.Name) &&
                                     TierSpecificity(hcCard.Name) > TierSpecificity(card.Name))
                            {
                                card = hcCard;
                            }
                        }

                        if (card is not null && tracker.IsActiveCandidate(card, pos == 1 ? null : pos, offset))
                        {
                            matchedCandidates.Add((pos, card));
                        }
                    }

                    if (matchedCandidates.Count == 1 &&
                        tracker.TrySelectInWindow(matchedCandidates[0].Card, offset))
                    {
                        return;
                    }
                }
            }

            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new IOException(await stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
            }
            await stderr;
        }

        if (tracker.GetResult().Selected is not null) return;

        if (closeTime is { } ctTime && TryMatchClickHint(clickHints, ctTime, tracker))
        {
            return;
        }

        var finalRank = Enumerable.Range(0, 3)
            .OrderByDescending(i => dominanceFrames[i])
            .ThenByDescending(i => dominanceMarginSum[i])
            .ThenByDescending(i => lastStandingFrame[i])
            .ToArray();
        var winner = finalRank[0];
        var runnerUp = finalRank[1];

        var multiFrameDominance = dominanceFrames[winner] >= 2 &&
            dominanceMarginSum[winner] >= 0.22 &&
            (dominanceFrames[winner] >= dominanceFrames[runnerUp] + 1 ||
             dominanceMarginSum[winner] >= dominanceMarginSum[runnerUp] * 1.4);

        var singleStrongPeak = dominanceFrames[winner] == 1 &&
            peakScore[winner] >= 0.45 &&
            peakMargin[winner] >= 0.16 &&
            dominanceFrames[runnerUp] == 0;

        var standingRank = Enumerable.Range(0, 3).OrderByDescending(i => lastStandingFrame[i]).ToArray();
        var standingWinner = standingRank[0];
        var standingRunnerUp = standingRank[1];
        var persistedLonger = lastStandingFrame[standingWinner] >= 2 &&
            lastStandingFrame[standingWinner] >= lastStandingFrame[standingRunnerUp] + 2;

        if (multiFrameDominance || singleStrongPeak)
        {
            tracker.TrySelectSlot(winner, firstDominantTime[winner] ?? microStart);
            return;
        }
        if (persistedLonger)
        {
            tracker.TrySelectSlot(standingWinner, firstDominantTime[standingWinner] ?? microStart);
            return;
        }

        var closingPeakFlash = new double[3];
        if (settledCount > 0 && openHistory.Count > 0)
        {
            for (var slot = 0; slot < 3; slot++)
            {
                var settledBorder = settledBorderSum[slot] / settledCount;
                var settledBody = settledBodySum[slot] / settledCount;
                var borderFlash = Math.Max(0, earlyMaxBorderLuma[slot] - Math.Max(preCloseBorderLuma[slot], settledBorder));
                var bodyFlash = Math.Max(0, earlyMaxBodyLuma[slot] - Math.Max(preCloseBodyLuma[slot], settledBody));
                closingPeakFlash[slot] = Math.Max(borderFlash, bodyFlash);
            }
        }

        if (EvaluatePreClickHoverAndFlash(openHistory, closingPeakFlash, validSlots, closingFrameCount) is { } hoverWinner)
        {
            tracker.TrySelectSlot(hoverWinner, closeTime ?? openHistory[^1].Offset);
        }
    }

    private static async Task<((string Locale, OcrEngine Engine) Engine, string CatalogLocale, TftAugmentCatalog.Card?[] Slots)?>
        ProbeVisibleCardsAsync(
            byte[] frame,
            (string Locale, OcrEngine Engine)[] engines,
            (string Locale, OcrEngine Engine)? lockedEngine,
            string? lockedCatalogLocale,
            Dictionary<string, CardCatalog> catalogs,
            CancellationToken ct)
    {
        var candidateEngines = lockedEngine is { } current ? new[] { current } : engines;
        foreach (var engine in candidateEngines)
        {
            var candidateLocales = new List<string>(2);
            if (lockedCatalogLocale is not null)
            {
                candidateLocales.Add(lockedCatalogLocale);
            }
            else
            {
                candidateLocales.Add(engine.Locale);
                if (SiblingChineseLocale(engine.Locale) is { } sib)
                {
                    candidateLocales.Add(sib);
                }
            }

            var slotLines = new IReadOnlyList<string>[3];
            for (var slot = 0; slot < 3; slot++)
            {
                slotLines[slot] = await RecognizeLinesAsync(
                    engine.Engine, frame, 354 + slot * 432, 504, 348, 84, highContrast: false, ct);
            }

            foreach (var locale in candidateLocales)
            {
                if (!catalogs.TryGetValue(locale, out var catalog)) continue;
                var slots = new TftAugmentCatalog.Card?[3];
                for (var slot = 0; slot < 3; slot++)
                {
                    slots[slot] = MatchCardLines(slotLines[slot], catalog);
                }
                if (slots.Count(s => s is not null) >= 1)
                {
                    for (var slot = 0; slot < 3; slot++)
                    {
                        var existing = slots[slot];
                        if (existing is not null && !catalog.HasHigherTierSibling(existing)) continue;
                        var hcLines = await RecognizeLinesAsync(
                            engine.Engine, frame, 354 + slot * 432, 504, 348, 84, highContrast: true, ct);
                        var hcCard = MatchCardLines(hcLines, catalog);
                        if (existing is null && hcCard is not null)
                        {
                            slots[slot] = hcCard;
                        }
                        else if (existing is not null &&
                                 hcCard is not null &&
                                 hcCard.Id != existing.Id &&
                                 AreSameAugmentFamily(existing.Name, hcCard.Name) &&
                                 TierSpecificity(hcCard.Name) > TierSpecificity(existing.Name))
                        {
                            slots[slot] = hcCard;
                        }
                    }
                }
                if (slots.Count(s => s is not null) >= 2)
                {
                    return (engine, locale, slots);
                }
            }
        }
        return null;
    }

    private static async Task<bool> ReadFrameAsync(Stream stream, byte[] frame, CancellationToken ct) =>
        await stream.ReadAtLeastAsync(frame, frame.Length, false, ct) == frame.Length;

    private static async Task<bool> IsHeadingVisibleAsync(OcrEngine engine, byte[] frame, CancellationToken ct)
    {
        var lines = await RecognizeLinesAsync(engine, frame, 690, 148, 540, 96, highContrast: false, ct);
        if (MatchesHeadingLines(lines)) return true;

        var hcLines = await RecognizeLinesAsync(engine, frame, 690, 148, 540, 96, highContrast: true, ct);
        return MatchesHeadingLines(hcLines);
    }

    private static bool MatchesHeadingLines(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return false;
        if (IsHeading(string.Concat(lines))) return true;
        foreach (var line in lines)
        {
            if (IsHeading(line)) return true;
        }
        return false;
    }

    internal static bool IsHeading(string text)
    {
        var normalized = TftAugmentCatalog.Normalize(text);
        if (normalized.Length == 0) return false;

        string[] exactOrSubstring =
        [
            "選一個", "选一个", "選擇一個", "选择一个", "選擇增幅", "选择强化",
            "chooseone", "chooseanaugment", "selectanaugment", "chooseaugment"
        ];
        foreach (var token in exactOrSubstring)
        {
            if (normalized.Contains(token, StringComparison.Ordinal)) return true;
        }

        string[] fuzzyTargets = ["選一個", "选一个", "chooseone"];
        foreach (var target in fuzzyTargets)
        {
            if (Math.Abs(normalized.Length - target.Length) <= 1 &&
                BoundedLevenshtein(normalized, target, 1) <= 1)
            {
                return true;
            }
        }
        return false;
    }

    private static async Task<IReadOnlyList<string>> RecognizeLinesAsync(
        OcrEngine engine,
        byte[] frame,
        int x,
        int y,
        int width,
        int height,
        bool highContrast,
        CancellationToken ct,
        int cropX = CropX,
        int cropY = CropY,
        int cropWidth = CropWidth,
        int cropHeight = CropHeight)
    {
        ct.ThrowIfCancellationRequested();
        var dstW = width * 2;
        var dstH = height * 2;
        var pixels = new byte[dstW * dstH];

        for (var dy = 0; dy < dstH; dy++)
        {
            var fy = Math.Clamp((dy + 0.5) * 0.5 - 0.5, 0, height - 1);
            var y0 = Math.Clamp((int)Math.Floor(fy) + y - cropY, 0, cropHeight - 1);
            var y1 = Math.Clamp(y0 + 1, 0, cropHeight - 1);
            var wy = fy - Math.Floor(fy);

            var srcRow0 = y0 * cropWidth;
            var srcRow1 = y1 * cropWidth;
            var dstRow = dy * dstW;

            for (var dx = 0; dx < dstW; dx++)
            {
                var fx = Math.Clamp((dx + 0.5) * 0.5 - 0.5, 0, width - 1);
                var x0 = Math.Clamp((int)Math.Floor(fx) + x - cropX, 0, cropWidth - 1);
                var x1 = Math.Clamp(x0 + 1, 0, cropWidth - 1);
                var wx = fx - Math.Floor(fx);

                var p00 = frame[srcRow0 + x0];
                var p10 = frame[srcRow0 + x1];
                var p01 = frame[srcRow1 + x0];
                var p11 = frame[srcRow1 + x1];

                var top = p00 + (p10 - p00) * wx;
                var bottom = p01 + (p11 - p01) * wx;
                pixels[dstRow + dx] = (byte)Math.Clamp(Math.Round(top + (bottom - top) * wy), 0, 255);
            }
        }

        if (highContrast)
        {
            ApplyInvertedHighContrast(pixels);
        }

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
            CryptographicBuffer.CreateFromByteArray(pixels), BitmapPixelFormat.Gray8, dstW, dstH);
        var result = await engine.RecognizeAsync(bitmap).AsTask(ct);
        if (result.Lines.Count == 0) return [];

        var lines = new List<string>(result.Lines.Count);
        foreach (var line in result.Lines)
        {
            if (!string.IsNullOrWhiteSpace(line.Text))
            {
                lines.Add(line.Text);
            }
        }
        return lines;
    }

    private static void ApplyInvertedHighContrast(byte[] pixels)
    {
        var histogram = new int[256];
        double sum = 0;
        for (var i = 0; i < pixels.Length; i++)
        {
            var v = pixels[i];
            histogram[v]++;
            sum += v;
        }

        var count = pixels.Length;
        var mean = sum / count;
        double variance = 0;
        for (var i = 0; i < count; i++)
        {
            var diff = pixels[i] - mean;
            variance += diff * diff;
        }
        var std = Math.Sqrt(variance / count);

        var p95Target = (int)(count * 0.95);
        var cumulative = 0;
        var p95 = 255;
        for (var v = 0; v < 256; v++)
        {
            cumulative += histogram[v];
            if (cumulative >= p95Target)
            {
                p95 = v;
                break;
            }
        }

        var low = Math.Clamp(mean + 0.35 * std, 85, 168);
        var high = Math.Clamp(Math.Max(low + 42, p95), low + 42, 255);
        var range = high - low;

        for (var i = 0; i < count; i++)
        {
            var t = Math.Clamp((pixels[i] - low) / range, 0.0, 1.0);
            pixels[i] = (byte)Math.Clamp(Math.Round(255.0 * (1.0 - t)), 0, 255);
        }
    }

    internal static TftAugmentCatalog.Card? MatchCardLines(IReadOnlyList<string> lines, CardCatalog catalog)
    {
        if (lines.Count == 0) return null;

        var candidates = new List<string>(lines.Count + 2);
        void AddCandidate(string raw)
        {
            var key = TftAugmentCatalog.Normalize(raw);
            if (key.Length > 0 && !candidates.Contains(key, StringComparer.Ordinal))
            {
                candidates.Add(key);
            }
        }

        AddCandidate(string.Concat(lines));
        if (lines.Count >= 2)
        {
            AddCandidate($"{lines[0]} {lines[1]}");
        }
        AddCandidate(lines[0]);
        for (var i = 1; i < lines.Count; i++)
        {
            AddCandidate(lines[i]);
        }

        if (candidates.Count == 0) return null;

        // 1. Exact matches across all candidate lines first.
        foreach (var key in candidates)
        {
            if (catalog.Exact.TryGetValue(key, out var exact)) return exact;
        }

        // 2. Trailing Roman numeral / digit confusables (e.g. "11"/"ll" -> "ii", "111" -> "iii").
        foreach (var key in candidates)
        {
            if (NormalizeTrailingTierConfusables(key) is { } fixedKey &&
                fixedKey != key &&
                catalog.Exact.TryGetValue(fixedKey, out var tierCard))
            {
                return tierCard;
            }
        }

        // 3. Bounded Levenshtein matching.
        foreach (var key in candidates)
        {
            var maxDist = key.Length switch
            {
                <= 2 => 0,
                <= 7 => 1,
                _ => 2
            };
            if (maxDist == 0) continue;

            var keyStem = catalog.StripTierSuffix(key);
            var bestDist = int.MaxValue;
            TftAugmentCatalog.Card? bestCard = null;
            var ambiguous = false;

            foreach (var (candidate, card) in catalog.Exact)
            {
                if (Math.Abs(candidate.Length - key.Length) > maxDist) continue;
                var dist = BoundedLevenshtein(key, candidate, maxDist);
                if (dist > maxDist) continue;
                if (dist == 2 && (candidate.Length < 8 || dist * 4 > candidate.Length)) continue;

                var candidateStem = catalog.StripTierSuffix(candidate);
                if (dist > 0 &&
                    candidateStem == keyStem &&
                    catalog.BaseNameCounts.GetValueOrDefault(candidateStem) > 1)
                {
                    continue;
                }

                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestCard = card;
                    ambiguous = false;
                }
                else if (dist == bestDist && bestCard is not null && bestCard.Id != card.Id)
                {
                    ambiguous = true;
                }
            }

            if (!ambiguous && bestCard is not null)
            {
                return bestCard;
            }
        }

        return null;
    }

    private static string? NormalizeTrailingTierConfusables(string key)
    {
        if (key.Length < 4) return null;
        var suffixStart = key.Length;
        while (suffixStart > 0 && key.Length - suffixStart < 3 && key[suffixStart - 1] is '1' or 'l' or 'i')
        {
            suffixStart--;
        }
        var suffixLen = key.Length - suffixStart;
        if (suffixLen == 0 || suffixStart < 3) return null;

        var suffix = key[suffixStart..];
        if (!suffix.Contains('1') && !suffix.Contains('l')) return null;

        return string.Concat(key.AsSpan(0, suffixStart), new string('i', suffixLen));
    }

    private static int BoundedLevenshtein(string a, string b, int maxDist)
    {
        var n = a.Length;
        var m = b.Length;
        if (Math.Abs(n - m) > maxDist) return maxDist + 1;
        if (n == 0) return m;
        if (m == 0) return n;

        var prev = new int[m + 1];
        var curr = new int[m + 1];
        for (var j = 0; j <= m; j++) prev[j] = j;

        for (var i = 1; i <= n; i++)
        {
            curr[0] = i;
            var rowMin = curr[0];
            var ca = a[i - 1];
            for (var j = 1; j <= m; j++)
            {
                var cost = ca == b[j - 1] ? 0 : 1;
                var val = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                curr[j] = val;
                if (val < rowMin) rowMin = val;
            }
            if (rowMin > maxDist) return maxDist + 1;
            (prev, curr) = (curr, prev);
        }

        return prev[m];
    }

    private static (TftAugmentCatalog.Card Card, double Score)? FindRemainingIcon(
        byte[] frame, (TftAugmentCatalog.Card Card, float[] Pixels)?[] icons)
    {
        if (icons.Count(icon => icon is not null) < 2) return null;
        var scores = new double[3];
        for (var position = 0; position < 3; position++)
        {
            foreach (var y in new[] { 396, 408, 420, 432 })
            {
                foreach (var size in new[] { 123, 138, 153 })
                {
                    var observed = ReadIcon(frame, 528 + position * 432, y, size);
                    for (var slot = 0; slot < icons.Length; slot++)
                    {
                        if ((slot != position && position != 1) || icons[slot] is not { } registered) continue;
                        scores[slot] = Math.Max(scores[slot], DotProduct(registered.Pixels, observed));
                    }
                }
            }
        }
        var rank = Enumerable.Range(0, 3).OrderByDescending(i => scores[i]).ToArray();
        return scores[rank[0]] >= 0.34 && scores[rank[0]] - scores[rank[1]] >= 0.08 && icons[rank[0]] is { } winner
            ? (winner.Card, scores[rank[0]])
            : null;
    }

    private static double DotProduct(float[] a, float[] b)
    {
        var len = Math.Min(a.Length, b.Length);
        var sum = 0.0;
        for (var i = 0; i < len; i++) sum += a[i] * b[i];
        return sum;
    }

    internal static float[] ReadIcon(
        byte[] frame,
        int centerX,
        int centerY,
        int size,
        int cropX = CropX,
        int cropY = CropY,
        int cropWidth = CropWidth,
        int cropHeight = CropHeight) =>
        ReadNormalizedGrid(frame, centerX, centerY, size, size, 18, 18, cropX, cropY, cropWidth, cropHeight);

    private static float[] ReadCardPanel(
        byte[] frame,
        int centerX,
        int centerY,
        int width,
        int height,
        int cropX = CropX,
        int cropY = CropY,
        int cropWidth = CropWidth,
        int cropHeight = CropHeight) =>
        ReadNormalizedGrid(frame, centerX, centerY, width, height, 16, 18, cropX, cropY, cropWidth, cropHeight);

    private static float[] ReadNormalizedGrid(
        byte[] frame,
        int centerX,
        int centerY,
        int width,
        int height,
        int gridX,
        int gridY,
        int cropX = CropX,
        int cropY = CropY,
        int cropWidth = CropWidth,
        int cropHeight = CropHeight)
    {
        var pixels = new float[gridX * gridY];
        var left = centerX - width / 2;
        var top = centerY - height / 2;

        for (var gy = 0; gy < gridY; gy++)
        {
            var yStart = Math.Clamp(top + gy * height / gridY - cropY, 0, cropHeight - 1);
            var yEnd = Math.Clamp(top + (gy + 1) * height / gridY - cropY, yStart + 1, cropHeight);
            for (var gx = 0; gx < gridX; gx++)
            {
                var xStart = Math.Clamp(left + gx * width / gridX - cropX, 0, cropWidth - 1);
                var xEnd = Math.Clamp(left + (gx + 1) * width / gridX - cropX, xStart + 1, cropWidth);
                var sum = 0;
                var samples = 0;
                for (var py = yStart; py < yEnd; py++)
                {
                    var rowOffset = py * cropWidth;
                    for (var px = xStart; px < xEnd; px++)
                    {
                        sum += frame[rowOffset + px];
                        samples++;
                    }
                }
                pixels[gy * gridX + gx] = samples > 0 ? (float)sum / samples : 0f;
            }
        }

        var mean = pixels.Average();
        var sumSquares = 0f;
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] -= mean;
            sumSquares += pixels[i] * pixels[i];
        }
        var norm = Math.Max(MathF.Sqrt(sumSquares), 1);
        for (var i = 0; i < pixels.Length; i++) pixels[i] /= norm;
        return pixels;
    }

    internal static Task<int?> AnalyzeLeftTotemBarAsync(
        string file,
        string ffmpeg,
        double lastOfferTime,
        double scanEnd,
        float[]?[] preClickIcons,
        TftAugmentRoundTracker tracker,
        string? iconsDirectory,
        CancellationToken ct) =>
        AnalyzeLeftTotemBarDetailedAsync(
            file, ffmpeg, Math.Max(0, lastOfferTime - 25.0), lastOfferTime, scanEnd,
            preClickIcons, tracker, iconsDirectory, ct)
            .ContinueWith(t => t.Result?.Slot, ct, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    internal static async Task<LeftTotemMatchResult?> AnalyzeLeftTotemBarDetailedAsync(
        string file,
        string ffmpeg,
        double scanStart,
        double lastOfferTime,
        double scanEnd,
        float[]?[] preClickIcons,
        TftAugmentRoundTracker tracker,
        string? iconsDirectory,
        CancellationToken ct)
    {
        var validSlots = new bool[3];
        var catalogIcons = new float[]?[3];
        for (var slot = 0; slot < 3; slot++)
        {
            validSlots[slot] = tracker.CurrentSlotCardId(slot) is not null;
            if (validSlots[slot] && tracker.CurrentSlotImageFile(slot) is { } imgFile)
            {
                catalogIcons[slot] = await TryLoadCatalogIconTemplateAsync(iconsDirectory, imgFile, ct);
            }
        }

        var availableTemplates = Enumerable.Range(0, 3)
            .Count(i => validSlots[i] && (preClickIcons[i] is not null || catalogIcons[i] is not null));
        if (availableTemplates < 2) return null;

        var start = Math.Max(0, lastOfferTime + 1.8);
        var end = Math.Min(scanEnd, lastOfferTime + 11.8);
        if (end - start < 1.0) return null;

        // Capture a pre-pick baseline frame so previously chosen Stage 2-1/3-2 totem icons and static arena patches are ignored.
        byte[]? baselineFrame = null;
        var baselineTime = Math.Max(0, Math.Min(lastOfferTime - 15.0, scanStart + 2.0));
        if (baselineTime < lastOfferTime - 3.0)
        {
            baselineFrame = await ReadSingleCropFrameAsync(
                file, ffmpeg, baselineTime,
                LeftBarCropX, LeftBarCropY, LeftBarCropWidth, LeftBarCropHeight, ct);
        }

        using var process = StartCropFfmpeg(
            file,
            ffmpeg,
            start,
            end,
            LeftBarSampleRate,
            LeftBarCropX,
            LeftBarCropY,
            LeftBarCropWidth,
            LeftBarCropHeight);
        var stderr = process.StandardError.ReadToEndAsync();
        var frameScores = new List<double[]>(24);

        try
        {
            var frame = new byte[LeftBarCropWidth * LeftBarCropHeight];
            var idx = 0;
            while (await ReadFrameAsync(process.StandardOutput.BaseStream, frame, ct))
            {
                if (++idx % 4 == 0) await Task.Delay(12, ct);
                var scores = MatchLeftTotemFrame(
                    frame,
                    LeftBarCropWidth,
                    LeftBarCropHeight,
                    preClickIcons,
                    catalogIcons,
                    baselineFrame);
                frameScores.Add(scores);
            }
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException)
        {
            return null;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
            }
            await stderr;
        }

        return EvaluateLeftTotemVotesDetailed(frameScores, validSlots);
    }

    private static async Task<byte[]?> ReadSingleCropFrameAsync(
        string file,
        string ffmpeg,
        double offsetSeconds,
        int cropX,
        int cropY,
        int cropWidth,
        int cropHeight,
        CancellationToken ct)
    {
        using var process = StartCropFfmpeg(
            file, ffmpeg, offsetSeconds, offsetSeconds + 1.0, 1, cropX, cropY, cropWidth, cropHeight);
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            var frame = new byte[cropWidth * cropHeight];
            var ok = await ReadFrameAsync(process.StandardOutput.BaseStream, frame, ct);
            return ok ? frame : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException)
        {
            return null;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
            }
            await stderr;
        }
    }

    internal static double[] MatchLeftTotemFrame(
        byte[] frame,
        int cropWidth,
        int cropHeight,
        float[]?[] primaryTemplates,
        float[]?[]? secondaryTemplates = null,
        byte[]? baselineFrame = null)
    {
        var bestScores = new double[3];
        var bestCoords = new (int Cx, int Cy, int Size)[3];

        // Coarse search across candidate left-bar icon scales (calibrated to 1920x1080 where icon size is ~35px)
        foreach (var sz in new[] { 28, 32, 36, 40 })
        {
            var half = sz / 2;
            var minCx = half + 2;
            var maxCx = cropWidth - half - 3;
            var minCy = half + 2;
            var maxCy = cropHeight - half - 3;

            for (var cy = minCy; cy <= maxCy; cy += 2)
            {
                for (var cx = minCx; cx <= maxCx; cx += 2)
                {
                    if (!PassesLeftTotemDarkBarGate(frame, cropWidth, cx, cy, sz)) continue;
                    if (baselineFrame is not null &&
                        ComputePatchMeanDiff(frame, baselineFrame, cropWidth, cx, cy, sz) < 14.0)
                    {
                        continue;
                    }

                    var patch = ReadNormalizedGrid(frame, cx, cy, sz, sz, 18, 18, 0, 0, cropWidth, cropHeight);
                    for (var slot = 0; slot < 3; slot++)
                    {
                        var score = BestTemplateDot(patch, primaryTemplates[slot], secondaryTemplates?[slot]);
                        if (score > bestScores[slot])
                        {
                            bestScores[slot] = score;
                            bestCoords[slot] = (cx, cy, sz);
                        }
                    }
                }
            }
        }

        // Local 1px refinement around each slot's coarse best hit
        for (var slot = 0; slot < 3; slot++)
        {
            if (bestScores[slot] <= 0.20) continue;
            var (bcx, bcy, bsz) = bestCoords[slot];
            var half = bsz / 2;
            for (var dy = -2; dy <= 2; dy++)
            {
                var cy = bcy + dy;
                if (cy < half + 1 || cy > cropHeight - half - 2) continue;
                for (var dx = -2; dx <= 2; dx++)
                {
                    var cx = bcx + dx;
                    if (cx < half + 1 || cx > cropWidth - half - 2) continue;
                    if (baselineFrame is not null &&
                        ComputePatchMeanDiff(frame, baselineFrame, cropWidth, cx, cy, bsz) < 14.0)
                    {
                        continue;
                    }
                    var patch = ReadNormalizedGrid(frame, cx, cy, bsz, bsz, 18, 18, 0, 0, cropWidth, cropHeight);
                    var score = BestTemplateDot(patch, primaryTemplates[slot], secondaryTemplates?[slot]);
                    if (score > bestScores[slot]) bestScores[slot] = score;
                }
            }
        }

        return bestScores;
    }

    private static double ComputePatchMeanDiff(byte[] a, byte[] b, int cropWidth, int cx, int cy, int sz)
    {
        if (a.Length != b.Length) return 255.0;
        var half = sz / 2;
        var left = cx - half;
        var top = cy - half;
        long sum = 0;
        var count = 0;
        for (var y = top + 3; y < top + sz - 2; y += 4)
        {
            var row = y * cropWidth;
            for (var x = left + 3; x < left + sz - 2; x += 4)
            {
                sum += Math.Abs(a[row + x] - b[row + x]);
                count++;
            }
        }
        return count > 0 ? (double)sum / count : 0;
    }

    private static bool PassesLeftTotemDarkBarGate(byte[] frame, int cropWidth, int cx, int cy, int sz)
    {
        var half = sz / 2;
        var left = cx - half;
        var right = cx + half - 1;
        var top = cy - half;
        var bottom = cy + half - 1;

        var darkCorners = 0;
        if (frame[top * cropWidth + left] <= 60) darkCorners++;
        if (frame[top * cropWidth + right] <= 60) darkCorners++;
        if (frame[bottom * cropWidth + left] <= 60) darkCorners++;
        if (frame[bottom * cropWidth + right] <= 60) darkCorners++;
        if (darkCorners < 3) return false;

        var borderAvg = (frame[top * cropWidth + left] + frame[top * cropWidth + right] +
                         frame[bottom * cropWidth + left] + frame[bottom * cropWidth + right] +
                         frame[top * cropWidth + cx] + frame[bottom * cropWidth + cx] +
                         frame[cy * cropWidth + left] + frame[cy * cropWidth + right]) / 8.0;
        if (borderAvg > 72.0) return false;

        var min = 255;
        var max = 0;
        for (var y = top + 4; y < bottom - 3; y += 5)
        {
            var row = y * cropWidth;
            for (var x = left + 4; x < right - 3; x += 5)
            {
                var v = frame[row + x];
                if (v < min) min = v;
                if (v > max) max = v;
            }
        }
        return max - min >= 22;
    }

    private static double BestTemplateDot(float[] patch, float[]? primary, float[]? secondary)
    {
        var best = 0.0;
        if (primary is not null) best = DotProduct(patch, primary);
        if (secondary is not null) best = Math.Max(best, DotProduct(patch, secondary));
        return best;
    }

    internal static int? EvaluateLeftTotemVotes(IReadOnlyList<double[]> frameScores, bool[] validSlots) =>
        EvaluateLeftTotemVotesDetailed(frameScores, validSlots)?.Slot;

    internal static LeftTotemMatchResult? EvaluateLeftTotemVotesDetailed(IReadOnlyList<double[]> frameScores, bool[] validSlots)
    {
        if (frameScores.Count == 0) return null;

        var validCount = validSlots.Count(v => v);
        if (validCount < 2) return null;

        var votes = new int[3];
        var marginSum = new double[3];
        var peakScore = new double[3];
        var peakMargin = new double[3];

        foreach (var scores in frameScores)
        {
            if (scores.Length < 3) continue;
            var best = -1;
            var bestScore = double.NegativeInfinity;
            var secondScore = double.NegativeInfinity;
            for (var s = 0; s < 3; s++)
            {
                if (!validSlots[s]) continue;
                var val = scores[s];
                if (val > bestScore)
                {
                    secondScore = bestScore;
                    bestScore = val;
                    best = s;
                }
                else if (val > secondScore)
                {
                    secondScore = val;
                }
            }

            if (best < 0 || !double.IsFinite(secondScore)) continue;
            var margin = bestScore - secondScore;
            if (bestScore >= 0.54 && margin >= 0.11)
            {
                votes[best]++;
                marginSum[best] += margin;
                peakScore[best] = Math.Max(peakScore[best], bestScore);
                peakMargin[best] = Math.Max(peakMargin[best], margin);
            }
        }

        var rank = Enumerable.Range(0, 3)
            .Where(s => validSlots[s])
            .OrderByDescending(s => votes[s])
            .ThenByDescending(s => marginSum[s])
            .ThenByDescending(s => peakScore[s])
            .ToArray();
        if (rank.Length == 0) return null;

        var winner = rank[0];
        var runnerUp = rank.Length > 1 ? rank[1] : -1;
        var runnerVotes = runnerUp >= 0 ? votes[runnerUp] : 0;
        var runnerMargin = runnerUp >= 0 ? marginSum[runnerUp] : 0.0;

        if (votes[winner] >= 2 &&
            (votes[winner] >= runnerVotes + 2 ||
             (votes[winner] > runnerVotes && marginSum[winner] >= runnerMargin * 1.5 && peakScore[winner] >= 0.58)))
        {
            return new LeftTotemMatchResult(winner, votes[winner], peakScore[winner], peakMargin[winner]);
        }

        if (votes[winner] == 1 && runnerVotes == 0 && peakScore[winner] >= 0.68 && peakMargin[winner] >= 0.16)
        {
            return new LeftTotemMatchResult(winner, votes[winner], peakScore[winner], peakMargin[winner]);
        }

        return null;
    }

    private static async Task<float[]?> TryLoadCatalogIconTemplateAsync(
        string? iconsDirectory,
        string imageFile,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(iconsDirectory) || string.IsNullOrWhiteSpace(imageFile))
        {
            return null;
        }
        var fullPath = Path.Combine(iconsDirectory, imageFile);
        if (!File.Exists(fullPath)) return null;

        try
        {
            var bytes = await File.ReadAllBytesAsync(fullPath, ct);
            using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await ras.WriteAsync(bytes.AsBuffer());
            ras.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(ras).AsTask(ct);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct);

            var w = bitmap.PixelWidth;
            var h = bitmap.PixelHeight;
            if (w <= 0 || h <= 0) return null;
            var raw = new byte[w * h * 4];
            bitmap.CopyToBuffer(raw.AsBuffer());

            var luma = new byte[w * h];
            for (var i = 0; i < luma.Length; i++)
            {
                var bi = i * 4;
                var b = raw[bi];
                var g = raw[bi + 1];
                var r = raw[bi + 2];
                var a = raw[bi + 3] / 255.0;
                // Blend over dark HUD container background (~18 luma) to match in-game left totem appearance.
                var y = 0.114 * b + 0.587 * g + 0.299 * r + (1.0 - a) * 18.0;
                luma[i] = (byte)Math.Clamp(Math.Round(y), 0, 255);
            }

            // Inner 82% matches the core glyph inside Data Dragon's 64x64 frame.
            var innerW = Math.Max(8, (int)Math.Round(w * 0.82));
            var innerH = Math.Max(8, (int)Math.Round(h * 0.82));
            return ReadNormalizedGrid(luma, w / 2, h / 2, innerW, innerH, 18, 18, 0, 0, w, h);
        }
        catch
        {
            return null;
        }
    }
}

internal sealed class TftAugmentRoundTracker(string stage, double offsetSeconds)
{
    private readonly List<(string Id, TftAugmentChoice Choice)>[] _slots = [[], [], []];
    private readonly (TftAugmentCatalog.Card? Card, int Confirmations, double FirstSeen, double LastSeen, int Misses)[] _pending =
        new (TftAugmentCatalog.Card?, int, double, double, int)[3];
    private readonly Dictionary<string, (TftAugmentCatalog.Card Card, int Count, double BestScore, double FirstTime)> _iconVotes =
        new(StringComparer.Ordinal);
    private TftAugmentChoice? _selected;
    private double? _lastOfferFrame;

    internal double? LastOfferTime => _lastOfferFrame;
    internal bool HasAnyObservedOffers => _slots.Any(slot => slot.Count > 0);
    internal string? CurrentSlotCardId(int slot) => _slots[slot].Count > 0 ? _slots[slot][^1].Id : null;
    internal string? CurrentSlotImageFile(int slot) => _slots[slot].Count > 0 ? _slots[slot][^1].Choice.ImageFile : null;

    internal bool ForceSelectSlot(int slotIndex, double time)
    {
        if (slotIndex is < 0 or >= 3 || _slots[slotIndex].Count == 0) return false;
        var choice = _slots[slotIndex][^1].Choice;
        _selected = choice with { OffsetSeconds = time };
        return true;
    }

    internal void ObserveOptions(
        IReadOnlyList<TftAugmentCatalog.Card?> slots,
        double time,
        IReadOnlyList<bool>? sameVisual = null)
    {
        if (slots.Any(slot => slot is not null))
        {
            _lastOfferFrame = time;
        }
        if (slots.Count(slot => slot is not null) >= 2)
        {
            _selected = null;
            _iconVotes.Clear();
        }

        for (var i = 0; i < _slots.Length; i++)
        {
            var card = slots[i];
            var pending = _pending[i];
            if (card is null)
            {
                if (pending.Card is not null)
                {
                    var misses = pending.Misses + 1;
                    _pending[i] = misses > 2 || time - pending.LastSeen > 0.65
                        ? default
                        : pending with { Misses = misses };
                }
                continue;
            }

            var choices = _slots[i];

            // 1. Never treat the same card or same augment family (e.g. 治癒靈球 <-> 治癒靈球II) as a reroll.
            if (choices.Count > 0)
            {
                var current = choices[^1];
                if (current.Id == card.Id ||
                    TftAugmentReviewer.AreSameAugmentFamily(current.Choice.Name, card.Name))
                {
                    if (TftAugmentReviewer.TierSpecificity(card.Name) >
                        TftAugmentReviewer.TierSpecificity(current.Choice.Name))
                    {
                        choices[^1] = (card.Id, new(
                            card.Name,
                            card.Description ?? current.Choice.Description,
                            current.Choice.OffsetSeconds,
                            card.ImageFile ?? current.Choice.ImageFile,
                            card.Category ?? current.Choice.Category) { CatalogId = card.Id });
                    }
                    _pending[i] = default;
                    continue;
                }

                // 2. Visual stability gate: if icon pixels did not change, reject OCR misread rerolls.
                if (sameVisual is not null && sameVisual[i])
                {
                    _pending[i] = default;
                    continue;
                }

                // 3. No-revisit guard: an earlier card reappearing in the same slot is OCR oscillation, not a reroll.
                if (choices.Any(c => c.Id == card.Id || TftAugmentReviewer.AreSameAugmentFamily(c.Choice.Name, card.Name)))
                {
                    _pending[i] = default;
                    continue;
                }
            }

            if (pending.Card?.Id == card.Id ||
                (pending.Card is not null && TftAugmentReviewer.AreSameAugmentFamily(pending.Card.Name, card.Name)))
            {
                var chosenCard = pending.Card is not null &&
                    TftAugmentReviewer.TierSpecificity(pending.Card.Name) > TftAugmentReviewer.TierSpecificity(card.Name)
                        ? pending.Card
                        : card;
                _pending[i] = (chosenCard, pending.Confirmations + 1, pending.FirstSeen, time, 0);
            }
            else
            {
                _pending[i] = (card, 1, time, time, 0);
            }

            var updatedPending = _pending[i];
            if (updatedPending.Confirmations >= 2 && updatedPending.Card is { } confirmedCard &&
                (choices.Count == 0 ||
                 (choices[^1].Id != confirmedCard.Id &&
                  !TftAugmentReviewer.AreSameAugmentFamily(choices[^1].Choice.Name, confirmedCard.Name))))
            {
                choices.Add((confirmedCard.Id, new(
                    confirmedCard.Name,
                    confirmedCard.Description,
                    updatedPending.FirstSeen,
                    confirmedCard.ImageFile,
                    confirmedCard.Category) { CatalogId = confirmedCard.Id }));
            }
        }
    }

    internal bool CanObserveSelection(double time) =>
        _selected is null && _lastOfferFrame is { } last && time - last is > 0 and <= 4.5;

    internal bool SelectionSettled(double time) =>
        _selected is { } picked && time - picked.OffsetSeconds >= 1.8;

    internal bool IsActiveCandidate(TftAugmentCatalog.Card card, int? slotIndex, double time)
    {
        for (var i = 0; i < _slots.Length; i++)
        {
            if (slotIndex is 0 or 2 && i != slotIndex.Value) continue;
            var choices = _slots[i];
            if (choices.Count > 0 &&
                (choices[^1].Id == card.Id || TftAugmentReviewer.AreSameAugmentFamily(choices[^1].Choice.Name, card.Name)))
            {
                return true;
            }
            var pending = _pending[i];
            if (pending.Card is not null &&
                pending.Confirmations >= 1 &&
                time - pending.LastSeen <= 4.5 &&
                (pending.Card.Id == card.Id || TftAugmentReviewer.AreSameAugmentFamily(pending.Card.Name, card.Name)))
            {
                return true;
            }
        }
        return false;
    }

    internal bool TrySelect(TftAugmentCatalog.Card? card, double time)
    {
        if (card is null || !CanObserveSelection(time)) return false;
        return CommitSelectedCard(card, time);
    }

    internal bool TrySelectInWindow(TftAugmentCatalog.Card? card, double time)
    {
        if (card is null || _selected is not null) return false;
        return CommitSelectedCard(card, time);
    }

    private bool CommitSelectedCard(TftAugmentCatalog.Card card, double time)
    {
        var matchedSlot = -1;
        for (var i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].Count > 0 &&
                (_slots[i][^1].Id == card.Id ||
                 TftAugmentReviewer.AreSameAugmentFamily(_slots[i][^1].Choice.Name, card.Name)))
            {
                matchedSlot = i;
                break;
            }
        }

        if (matchedSlot < 0)
        {
            for (var i = 0; i < _slots.Length; i++)
            {
                var pending = _pending[i];
                if (pending.Card is not null &&
                    pending.Confirmations >= 1 &&
                    time - pending.LastSeen <= 4.5 &&
                    (pending.Card.Id == card.Id ||
                     TftAugmentReviewer.AreSameAugmentFamily(pending.Card.Name, card.Name)))
                {
                    var promoted = TftAugmentReviewer.TierSpecificity(pending.Card.Name) > TftAugmentReviewer.TierSpecificity(card.Name)
                        ? pending.Card
                        : card;
                    if (_slots[i].Count == 0 ||
                        (_slots[i][^1].Id != promoted.Id &&
                         !TftAugmentReviewer.AreSameAugmentFamily(_slots[i][^1].Choice.Name, promoted.Name)))
                    {
                        _slots[i].Add((promoted.Id, new(
                            promoted.Name,
                            promoted.Description,
                            pending.FirstSeen,
                            promoted.ImageFile,
                            promoted.Category) { CatalogId = promoted.Id }));
                    }
                    matchedSlot = i;
                    break;
                }
            }
        }

        if (matchedSlot < 0) return false;
        var currentChoice = _slots[matchedSlot][^1].Choice;
        if (TftAugmentReviewer.TierSpecificity(card.Name) > TftAugmentReviewer.TierSpecificity(currentChoice.Name))
        {
            _slots[matchedSlot][^1] = (card.Id, new(
                card.Name,
                card.Description ?? currentChoice.Description,
                currentChoice.OffsetSeconds,
                card.ImageFile ?? currentChoice.ImageFile,
                card.Category ?? currentChoice.Category) { CatalogId = card.Id });
            _selected = new(
                card.Name,
                card.Description ?? currentChoice.Description,
                time,
                card.ImageFile ?? currentChoice.ImageFile,
                card.Category ?? currentChoice.Category) { CatalogId = card.Id };
        }
        else
        {
            _selected = new(
                currentChoice.Name,
                currentChoice.Description ?? card.Description,
                time,
                currentChoice.ImageFile ?? card.ImageFile,
                currentChoice.Category ?? card.Category) { CatalogId = currentChoice.CatalogId };
        }
        return true;
    }

    internal bool TrySelectSlot(int slotIndex, double time)
    {
        if (slotIndex is < 0 or >= 3 || _selected is not null) return false;
        if (_slots[slotIndex].Count == 0) return false;
        var choice = _slots[slotIndex][^1].Choice;
        _selected = choice with { OffsetSeconds = time };
        return true;
    }

    internal bool ObserveSelectionEvidence(TftAugmentCatalog.Card? card, double time, bool fromText, double score)
    {
        if (card is null || !CanObserveSelection(time)) return false;
        if (fromText) return TrySelect(card, time);
        if (!IsActiveCandidate(card, slotIndex: null, time)) return false;

        if (_iconVotes.TryGetValue(card.Id, out var existing))
        {
            var updated = (
                Card: card,
                Count: existing.Count + 1,
                BestScore: Math.Max(existing.BestScore, score),
                FirstTime: existing.FirstTime);
            _iconVotes[card.Id] = updated;
            if (score >= 0.44 || (updated.Count >= 2 && updated.BestScore >= 0.34))
            {
                return TrySelect(card, updated.FirstTime);
            }
        }
        else
        {
            _iconVotes[card.Id] = (card, 1, score, time);
            if (score >= 0.44)
            {
                return TrySelect(card, time);
            }
        }

        return false;
    }

    internal void FinalizeSelection()
    {
        if (_selected is not null || _iconVotes.Count == 0) return;
        var ranked = _iconVotes.Values
            .OrderByDescending(v => v.Count)
            .ThenByDescending(v => v.BestScore)
            .ToArray();
        var top = ranked[0];
        if (top.BestScore < 0.36) return;
        if (ranked.Length >= 2 && top.BestScore - ranked[1].BestScore < 0.06) return;

        var commitTime = Math.Min(top.FirstTime, (_lastOfferFrame ?? top.FirstTime) + 1.6);
        TrySelect(top.Card, commitTime);
    }

    internal TftAugmentRound GetResult() => new(stage, offsetSeconds,
        _slots.Select((choices, i) => new TftAugmentSlot(i + 1,
            choices.Count > 0 ? choices[0].Choice : null, choices.Skip(1).Select(item => item.Choice).ToArray())).ToArray(),
        _selected);
}
