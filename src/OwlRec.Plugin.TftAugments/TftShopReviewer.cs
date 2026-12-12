using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    private const int SampleRate = 2;
    private const int CropX = 320;
    private const int CropY = 872;
    private const int CropWidth = 1260;
    private const int CropHeight = 208;
    private const int FrameBytes = CropWidth * CropHeight;
    private static readonly string ShopCropFilter =
        "scale=w='trunc(iw*1080/ih/2)*2':h=1080:flags=lanczos," +
        "crop=w='min(iw,1920)':h=1080:x='(iw-ow)/2':y=0," +
        "pad=w=1920:h=1080:x='(ow-iw)/2':y=0," +
        $"crop={CropWidth}:{CropHeight}:{CropX}:{CropY},format=gray";

    // Relative to (CropX=320, CropY=872) at 1920x1080:
    private const int LevelX = 10;
    private const int LevelY = 6;
    private const int LevelW = 135;
    private const int LevelH = 44;

    // Calibrated XP counter ("2/68") right next to Level HUD (1080p x=448..546, y=878..922)
    private const int XpX = 128;
    private const int XpY = 6;
    private const int XpW = 98;
    private const int XpH = 44;

    private const int GoldX = 640;
    private const int GoldY = 6;
    private const int GoldW = 130;
    private const int GoldH = 44;

    private const int FirstSlotX = 224;
    private const int SlotStride = 202;
    private const int PortraitOffsetX = 8;
    private const int PortraitY = 58;
    private const int PortraitW = 180;
    private const int PortraitH = 96;

    private const int NameOffsetX = 4;
    private const int NameY = 156;
    private const int NameW = 188;
    private const int NameH = 46;

    private const int SigW = 16;
    private const int SigH = 8;
    private const int SigLen = SigW * SigH;

    private static readonly Regex StageEventRegex = new(
        @"\bStage\s+([1-8]-[1-7])\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex LevelEventRegex = new(
        @"Lv\.?\s*(10|[1-9])\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex GoldNumberRegex = new(
        @"\b(\d{1,3})\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex LevelNumberRegex = new(
        @"(?:Lv\.?|等級|等级)\s*(\d{1,2})\b|\b(10|[1-9])\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex XpCounterRegex = new(
        @"(\d{1,3})\s*/\s*(\d{1,3})",
        RegexOptions.CultureInvariant);

    private static readonly Regex StarEventRegex = new(
        @"^(二星升級|三星升級)(?:\s*[·•:\-：]\s*(.+))?$",
        RegexOptions.CultureInvariant);

    internal sealed record ObservedSlot(int Slot, string Name, int Cost, bool Purchased, string? ImageFile = null,
        double? PurchasedAt = null, string? ExactChampionId = null, DateTimeOffset? VerifiedBuyClick = null,
        bool SameShopOcrConfirmed = false, bool PortraitConfirmed = false);

    internal sealed record ObservedShopFrame(
        double OffsetSeconds,
        int? Gold,
        int? Level,
        IReadOnlyList<ObservedSlot> Slots,
        int? XpCur = null,
        int? XpMax = null,
        bool IsXpOnlyUpdate = false,
        bool GoldIsFresh = true,
        bool XpIsFresh = true,
        IReadOnlyList<ObservedSlot>? RecoveredDisplaySlots = null,
        double? LastMatchingVisualOffset = null,
        double? FirstMatchingVisualOffset = null,
        bool StartsNewShopObservation = false,
        bool HasFocusedRerollFrames = false,
        bool HasDistinctBurstPair = false,
        IReadOnlyList<ObservedSlot>? OriginalOffers = null);

    internal sealed record ShopAnalysis(IReadOnlyList<TftShopRound> Rounds, TftShopLuckAnalyzer.Result? Luck);

    private sealed class MutableShopFrame
    {
        public double OffsetSeconds { get; set; }
        public int? Gold { get; set; }
        public int? Level { get; set; }
        public byte[]? LevelGlyph { get; init; }
        public ulong[][]? LabelMasks { get; init; }
        public List<ObservedSlot>? OriginalOffers { get; set; }
        public List<(int Slot, byte[] First, byte[] Second)>? ShortLabels { get; set; }
        public int? XpCur { get; set; }
        public int? XpMax { get; set; }
        public bool IsXpOnlyUpdate { get; set; }
        public bool GoldIsFresh { get; set; }
        public bool XpIsFresh { get; set; }
        public string? ShopLocale { get; init; }
        public double? LastMatchingVisualOffset { get; set; }
        public double? FirstMatchingVisualOffset { get; init; }
        public bool[]? InitialOccupancy { get; init; }
        public bool StartsNewShopObservation { get; init; }
        public bool HasFocusedRerollFrames { get; init; }
        public bool HasDistinctBurstPair { get; init; }
        public bool NeedsOpeningShopConfirmation { get; set; }
        public bool HasVerifiedShopNames { get; init; }
        public bool UsesBrightShopBar { get; init; }
        public IReadOnlyList<ObservedSlot>? RecoveredDisplaySlots { get; set; }
        public HashSet<int>? RereadConflicts { get; set; }
        public ObservedSlot?[] Slots { get; } = new ObservedSlot?[5];
        public bool[] Occupied { get; } = new bool[5];
        public byte[][] Signatures { get; } = new byte[5][];
    }

    internal static async Task<ShopAnalysis> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftChampionInfo> champions,
        CancellationToken ct,
        Action<int>? onPercent = null,
        bool collectLuck = false, TftShopLuckAnalyzer.Result? prior = null, double start = 0, double end = double.MaxValue)
    {
        var priceProbe = collectLuck && clip.Metadata is { HasRebasedChapters: false, TftShopActionHints: { Count: > 0 } hints }
            ? new RerollPriceProbe(hints, clip.DurationSeconds) : null;
        ShopAnalysis BuildAnalysis(IReadOnlyList<ObservedShopFrame> observed)
        {
            var rounds = BuildShopRounds(observed, clip.Events ?? [], BuildCostLookup(champions),
                BuildImageLookup(champions), clip.Metadata?.TftShopActionHints,
                allowOwnedUpgrades: clip.Metadata?.HasRebasedChapters != true);
            return new(rounds, collectLuck ? TftShopLuckAnalyzer.Analyze(clip, observed, champions, priceProbe?.Evidence, prior, start, end) : null);
        }

        if (string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath) || champions.Count == 0 ||
            string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
        {
            if (prior != null) throw new InvalidOperationException("Wave rescan requires a recording, FFmpeg and a champion catalog.");
            return BuildAnalysis([]);
        }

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
            if (prior != null) throw new InvalidOperationException("No supported shop OCR language is available.");
            return BuildAnalysis([]);
        }

        var catalogs = new TftShopChampionCatalogs(champions);

        var from = Math.Max(0, Math.Floor(start - 3));
        var until = Math.Min(clip.DurationSeconds, end + 3);
        var baseline = await ScanVideoShopAsync(
            clip.FilePath,
            clip.DurationSeconds,
            ffmpegPath,
            engines,
            catalogs,
            onPercent,
            ct,
            collectLuck,
            ShopRereadBoundaries(clip, includeTriggers: true),
            new ShopObservationBoundaries(clip),
            new ShopRerollSampling(clip, from, until),
            priceProbe, collectLuck ? ShopBuyProbe.Create(clip) : null, from, until);
        ct.ThrowIfCancellationRequested();
        await RecoverShopSlotsAsync(clip, ffmpegPath, baseline, engines, catalogs, collectLuck, prior != null, ct);

        // Freeze direct OCR observations before the first recovery pass.
        var levelAnchors = baseline.Where(f => f.LevelGlyph != null && f.Level is >= 1 and <= 11 &&
            f.HasVerifiedShopNames).ToArray();
        if (collectLuck)
        {
            RecoverVisualLevels(baseline, levelAnchors);
            RecoverShopPortraits(baseline, ct);
            RecoverOriginalOffers(baseline, ct);
            await RecoverShortLabelsAsync(baseline, engines, catalogs, ct);
        }
        var observed = FinalizeFrames(baseline);
        var result = BuildAnalysis(observed);
        if (prior != null || clip.Metadata?.Fps is not >= 30 || result.Luck?.Draws is not { } draws ||
            clip.Metadata.TftShopActionHints is not { Count: > 0 } actions) return result;

        var inputs = actions.Where(h => h.Action == "reroll" && h.Source is "key" or "click")
            .Select(h => h.OffsetSeconds).Where(t => t >= start && t <= end && t < clip.DurationSeconds)
            .Distinct().Order().Take(192).ToArray();
        var combined = draws.ToDictionary(d => d.Input);
        var improved = false;
        foreach (var (fromSec, toSec) in RetryWindows(inputs, draws, clip.DurationSeconds))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var extra = await ScanVideoShopAsync(clip.FilePath, clip.DurationSeconds, ffmpegPath, engines,
                    catalogs, null, ct, true, ShopRereadBoundaries(clip, includeTriggers: true),
                    new ShopObservationBoundaries(clip), new ShopRerollSampling(clip, fromSec, toSec, retry: true),
                    null, null, fromSec, toSec);
                RecoverVisualLevels(extra, levelAnchors);
                RecoverShopPortraits(extra, ct);
                RecoverOriginalOffers(extra, ct, baseline);
                await RecoverShortLabelsAsync(extra, engines, catalogs, ct);
                var retry = TftShopLuckAnalyzer.Analyze(clip, FinalizeFrames(extra), champions, priceProbe?.Evidence,
                    start: fromSec, end: toSec);
                foreach (var d in retry?.Draws ?? [])
                {
                    if (!inputs.Contains(d.Input)) continue;
                    if (combined.TryGetValue(d.Input, out var saved))
                    {
                        if (saved.Slots.All(s => s != null) || d.Slots.Any(s => s == null) ||
                            Math.Abs(saved.Seen - d.Seen) > .12) continue;
                        var better = TftShopLuckAnalyzer.ImproveDraw(saved, d);
                        if (better == saved) continue;
                        combined[d.Input] = better;
                    }
                    else if (AcceptRetry(d, combined.Values))
                        combined.Add(d.Input, d with { PassedSlots = null, NextInput = null });
                    else continue;
                    improved = true;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                ct.ThrowIfCancellationRequested();
            }
        }
        if (!improved) return result;
        // Keep the original chronology for purchases, upgrades and economy.
        var merged = result.Luck with { Draws = combined.Values.ToArray() };
        return result with { Luck = TftShopLuckAnalyzer.Analyze(clip, observed, champions, priceProbe?.Evidence, merged, start, end) };
    }

    internal static bool AcceptRetry(TftShopLuckAnalyzer.Draw d, IEnumerable<TftShopLuckAnalyzer.Draw> known)
    {
        if (d.Level == null || d.Slots.Length != 5 || d.Slots.Any(string.IsNullOrEmpty)) return false;
        foreach (var old in known)
        {
            if (Math.Abs(old.Input - d.Input) < .25 || old.Input <= d.Seen && d.Input <= old.Seen) return false;
            if (Math.Abs(old.Input - d.Input) < 1.5 &&
                old.Slots.Zip(d.Slots).Count(x => x.First != null && x.First != x.Second) < 2) return false;
        }
        return true;
    }

    internal static IEnumerable<(double Start, double End)> RetryWindows(double[] inputs,
        TftShopLuckAnalyzer.Draw[] draws, double duration)
    {
        var windows = new List<(double Start, double End)>();
        foreach (var t in inputs.Where(t => draws.All(d => Math.Abs(d.Input - t) >= .25 ||
                     d.Input == t && d.Slots.Any(s => s == null))))
        {
            var left = Math.Max(0, Math.Floor(t - .6));
            var right = Math.Min(duration, t + .85);
            if (windows.Count > 0 && windows[^1].End >= left)
                windows[^1] = (windows[^1].Start, right);
            else windows.Add((left, right));
        }
        double budget = 30;
        foreach (var window in windows.OrderByDescending(w => inputs.Count(t => t >= w.Start && t < w.End)))
        {
            if (window.End - window.Start > budget) continue;
            budget -= window.End - window.Start;
            yield return window;
        }
    }

    private static Dictionary<string, int> BuildCostLookup(IReadOnlyList<TftChampionInfo> champions)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var champ in champions)
        {
            var key = TftAugmentText.Normalize(champ.Name);
            if (key.Length > 0 && champ.Cost is >= 1 and <= 7)
            {
                map[key] = champ.Cost;
            }
        }
        return map;
    }

    private static Dictionary<string, string> BuildImageLookup(IReadOnlyList<TftChampionInfo> champions)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var champ in champions)
        {
            var key = TftAugmentText.Normalize(champ.Name);
            if (key.Length > 0 && !string.IsNullOrWhiteSpace(champ.ImageFile) && !map.ContainsKey(key))
            {
                map[key] = champ.ImageFile;
            }
        }
        return map;
    }

    private static async Task<List<MutableShopFrame>> ScanVideoShopAsync(
        string filePath,
        double durationSeconds,
        string ffmpegPath,
        (string Locale, OcrEngine Engine)[] engines,
        TftShopChampionCatalogs catalogs,
        Action<int>? onPercent,
        CancellationToken ct,
        bool collectLuck,
        IReadOnlyList<double> rereadBoundaries,
        ShopObservationBoundaries observationBoundaries,
        ShopRerollSampling sampling,
        RerollPriceProbe? priceProbe, ShopBuyProbe? buyProbe, double from, double until)
    {
        var vf = $"{sampling.Filter},{ShopCropFilter}";

        var args = string.Join(" ",
            "-nostdin",
            "-hide_banner",
            "-loglevel", "error",
            "-threads", TftPostgameDecodePolicy.InputThreads,
            FormattableString.Invariant($"-ss {from} -t {until - from:F4}"),
            "-i", $"\"{filePath}\"",
            "-map", "0:v:0",
            "-filter_threads", "1",
            "-vf", $"\"{vf}\"",
            // FFmpeg must not refill the frames that select intentionally removed.
            "-fps_mode", "passthrough",
            "-an", "-sn",
            "-threads", "1",
            "-f", "rawvideo",
            "-pix_fmt", "gray",
            "pipe:1");

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        var frames = new List<MutableShopFrame>();
        var totalDuration = Math.Max(1.0, until - from);

        if (!process.Start())
        {
            return [];
        }

        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);

        try
        {
            var stdout = process.StandardOutput.BaseStream;
            var buffer = new byte[FrameBytes];
            var pendingCrop = collectLuck && sampling.HasFocusedWindows ? new byte[FrameBytes] : null;
            var frameIndex = 0;
            MutableShopFrame? active = null;
            MutableShopFrame? prevActive = null;
            InlineShopReread? reread = null;
            var rereadBudget = new InlineOcrBudget(InlineRereadBudgetLimit);
            // A long game must not spend every retry on natural/opening shops
            // before the first roll-down. Reserve a separate bounded postgame budget.
            var focusRereadBudget = new InlineOcrBudget(InlineRereadBudgetLimit);
            var hudRecovery = new HudRecoveryBudget(durationSeconds, rereadBoundaries);
            var numericEngine = engines.FirstOrDefault(pair => pair.Locale == "en_US").Engine;
            // Some installed WinRT readers resolve the CJK button and coin
            // more reliably, without advertising a second shop-name locale.
            var alternatePriceLanguage = priceProbe is null ? null : OcrEngine.AvailableRecognizerLanguages
                .FirstOrDefault(language => language.LanguageTag.StartsWith("ja", StringComparison.OrdinalIgnoreCase));
            var alternatePriceEngine = alternatePriceLanguage is null ? null : OcrEngine.TryCreateFromLanguage(alternatePriceLanguage);
            int? lastHudGold = null;
            int? lastHudLevel = null;
            int? lastHudXpCur = null;
            int? lastHudXpMax = null;
            double lastHudPollOffset = -10.0;
            byte[]? lastGoldXpSig = null;
            byte[][]? pendingSigs = null;
            bool[]? pendingOccupied = null;
            double pendingVisualOffset = 0;
            bool pendingFocused = false;
            ulong pendingFocusFingerprint = 0;
            var needShopAnchor = observationBoundaries.HasStartingStage;
            var brightStageProbe = new BrightShopOpeningProbe();
            brightStageProbe.Reset(observationBoundaries.HasStartingStage, 0);
            string? preferredLocale = null;
            var lastReportedPct = -1;

            while (!ct.IsCancellationRequested)
            {
                var read = await ReadExactAsync(stdout, buffer, ct, requireCompleteFrame: true);
                if (!read)
                {
                    await process.WaitForExitAsync(ct);
                    await drain;
                    if (process.ExitCode != 0) throw new InvalidDataException("Shop video decode failed.");
                    reread?.Complete();
                    return frames;
                }

                var (offsetSeconds, focused, crossedInput) = sampling.Next();
                frameIndex++;
                if (crossedInput)
                {
                    // Never use a frame on each side of another D as the two
                    // observations of the same newly rolled shop.
                    pendingSigs = null;
                    pendingOccupied = null;
                }

                // Gentle background CPU yield so OCR/decoding never stutters a live game
                if (frameIndex % 6 == 0)
                {
                    await Task.Delay(12, ct);
                }

                var pct = (int)Math.Clamp(Math.Round((offsetSeconds - from) / totalDuration * 100.0), 0, 99);
                if (pct >= lastReportedPct + 3)
                {
                    lastReportedPct = pct;
                    onPercent?.Invoke(pct);
                }

                var boundary = observationBoundaries.Advance(offsetSeconds);
                if (boundary != ShopBoundary.None)
                {
                    buyProbe?.Break();
                    // A round can begin with the same locked shop. A highlight
                    // cut can also repeat frames from a different game time.
                    // End the old comparison before trying to read this window.
                    reread?.Complete();
                    reread = null;
                    active = null;
                    prevActive = null;
                    pendingSigs = null;
                    pendingOccupied = null;
                    needShopAnchor = true;
                    brightStageProbe.Reset(boundary.HasFlag(ShopBoundary.Stage), offsetSeconds);
                    lastGoldXpSig = null;
                    if (boundary.HasFlag(ShopBoundary.ClipCut))
                    {
                        lastHudGold = lastHudLevel = lastHudXpCur = lastHudXpMax = null;
                        lastHudPollOffset = -10;
                    }
                }

                var regularShopBar = IsShopBarLikelyOpen(buffer);
                var brightOpeningShop = !regularShopBar && needShopAnchor && brightStageProbe.CanRead(offsetSeconds) &&
                    IsShopBarLikelyOpen(buffer, allowBrightOpeningHud: true);
                // The same bright HUD stays visible between rerolls. Do not
                // turn off observation after accepting the first shop.
                var brightTrackedShop = !regularShopBar && brightStageProbe.CanContinue(active?.HasVerifiedShopNames == true) &&
                    IsShopBarLikelyOpen(buffer, allowBrightOpeningHud: true);
                var brightShopBar = brightOpeningShop || brightTrackedShop;
                if (!regularShopBar && !brightShopBar)
                {
                    buyProbe?.Break();
                    reread?.Complete();
                    reread = null;
                    pendingSigs = null;
                    pendingOccupied = null;
                    continue;
                }

                var occupied = new bool[5];
                var sigs = new byte[5][];
                var occupiedCount = 0;
                for (var s = 0; s < 5; s++)
                {
                    var (isOcc, sig) = InspectSlotPortrait(buffer, s);
                    occupied[s] = isOcc;
                    sigs[s] = sig;
                    if (isOcc) occupiedCount++;
                }

                if (occupiedCount == 0 && active is null)
                {
                    pendingSigs = null;
                    pendingOccupied = null;
                    continue;
                }

                // Only a candidate pre-reroll frame can need this memo. It is never
                // retained when stdout overwrites the buffer for the next frame.
                PerFrameEconomyRead<OcrEngine>? economy = null;
                Task<FrameEconomy> ReadHud(OcrEngine engine, CancellationToken token) =>
                    ReadFrameEconomyAsync(buffer, engine, token, hudRecovery, offsetSeconds, numericEngine);
                var verifiedPreRollShop = regularShopBar || brightTrackedShop && active is { } bound &&
                    MatchesRereadAnchor(bound.Occupied, bound.Signatures, occupied, sigs);
                if (verifiedPreRollShop && occupiedCount >= 2 && priceProbe?.FindCandidate(offsetSeconds) is double priceButton)
                {
                    economy = new(ReadHud);
                    await priceProbe.TryReadAsync(offsetSeconds, priceButton, buffer,
                        PickEngine(engines, preferredLocale).Engine, alternatePriceEngine, economy, ct);
                }

                if (reread is not null && !await reread.ObserveAsync(offsetSeconds, buffer, occupied, sigs, ct))
                {
                    reread.Complete();
                    reread = null;
                }

                if (buyProbe is not null && active is { NeedsOpeningShopConfirmation: false, HasVerifiedShopNames: true })
                {
                    try
                    {
                        var confirmation = await buyProbe.ObserveAsync(offsetSeconds, active, active.Slots, active.Occupied,
                            active.Signatures, occupied, sigs, () =>
                                (economy ??= new(ReadHud)).ReadAsync(PickEngine(engines, preferredLocale).Engine, ct),
                            async slot =>
                            {
                                var lang = PickEngine(engines, active.ShopLocale);
                                var label = TftShopChampionMatcher.Parse(await OcrSlotNameAsync(buffer, slot, lang.Engine, ct));
                                return catalogs.ForBaseline(lang.Locale).MatchRecovery(label)?.Id;
                            });
                        if (confirmation is { } buy && active.Slots[buy.Index] is { } card)
                            active.Slots[buy.Index] = card with { VerifiedBuyClick = buy.Click };
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
                    {
                        buyProbe.Break(); // Optional evidence must not discard the ordinary scan.
                    }
                }
                else buyProbe?.Break();

                var goldXpSig = SampleGoldXpSignature(buffer);

                if (active is not null)
                {
                    var emptiedSlots = 0;
                    var refilledSlots = 0;
                    var changedOccupied = 0;

                    for (var s = 0; s < 5; s++)
                    {
                        if (active.Occupied[s] && !occupied[s])
                        {
                            emptiedSlots++;
                        }
                        else if (!active.Occupied[s] && occupied[s])
                        {
                            refilledSlots++;
                        }
                        else if (active.Occupied[s] && occupied[s])
                        {
                            var diff = ComputeL1Diff(active.Signatures[s], sigs[s]);
                            if (diff >= 24.0) changedOccupied++;
                        }
                    }

                    // Case A: Same shop, 1+ slots were purchased (became empty dark slots)
                    if (emptiedSlots > 0 && refilledSlots == 0 && changedOccupied == 0)
                    {
                        pendingSigs = null;
                        pendingOccupied = null;
                        if (active.NeedsOpeningShopConfirmation) continue;
                        if (collectLuck) active.LastMatchingVisualOffset = offsetSeconds;
                        for (var s = 0; s < 5; s++)
                        {
                            if (active.Occupied[s] && !occupied[s])
                            {
                                active.Occupied[s] = false;
                                if (active.Slots[s] is { } card)
                                {
                                    active.Slots[s] = card with { Purchased = true, PurchasedAt = offsetSeconds };
                                }
                            }
                        }
                        lastGoldXpSig = goldXpSig;
                        continue;
                    }

                    // Case B: Shop cards unchanged — check if Gold / Level / XP changed (e.g. Buy XP!)
                    if (refilledSlots == 0 && changedOccupied < 2)
                    {
                        if ((collectLuck || active.NeedsOpeningShopConfirmation) && changedOccupied == 0 &&
                            AreShopVisualsStable(active.Occupied, active.Signatures, occupied, sigs))
                        {
                            active.NeedsOpeningShopConfirmation = false;
                            if (collectLuck) active.LastMatchingVisualOffset = offsetSeconds;
                        }
                        pendingSigs = null;
                        pendingOccupied = null;

                        var sigChanged = lastGoldXpSig is not null && ComputeL1Diff(lastGoldXpSig, goldXpSig) >= 3.5;
                        var periodicHudPoll = offsetSeconds - lastHudPollOffset >= 3.0;
                        if (sigChanged || periodicHudPoll)
                        {
                            lastGoldXpSig = goldXpSig;
                            lastHudPollOffset = offsetSeconds;
                            var hudEngine = PickEngine(engines, preferredLocale).Engine;
                            var (hudGold, hudLevel, hudXp) = economy is null
                                ? await ReadHud(hudEngine, ct)
                                : await economy.ReadAsync(hudEngine, ct);
                            await Task.Delay(12, ct);

                            var goldChanged = hudGold.HasValue && hudGold != lastHudGold;
                            var levelChanged = hudLevel.HasValue && hudLevel != lastHudLevel;
                            var xpChanged = hudXp.HasValue && (hudXp.Value.Cur != lastHudXpCur || hudXp.Value.Max != lastHudXpMax);

                            if (goldChanged || levelChanged || xpChanged)
                            {
                                // IMPORTANT: Do NOT mutate `active` (already in `frames`), or prevObserved and curr will be identical!
                                var nextGold = hudGold ?? lastHudGold;
                                var nextLevel = hudLevel ?? lastHudLevel;
                                var nextXpCur = hudXp?.Cur ?? lastHudXpCur;
                                var nextXpMax = hudXp?.Max ?? lastHudXpMax;

                                frames.Add(new MutableShopFrame
                                {
                                    OffsetSeconds = offsetSeconds,
                                    Gold = nextGold,
                                    Level = nextLevel,
                                    XpCur = nextXpCur,
                                    XpMax = nextXpMax,
                                    IsXpOnlyUpdate = true,
                                    GoldIsFresh = hudGold.HasValue,
                                    XpIsFresh = hudXp.HasValue
                                });

                                lastHudGold = nextGold;
                                lastHudLevel = nextLevel;
                                lastHudXpCur = nextXpCur;
                                lastHudXpMax = nextXpMax;
                            }
                        }
                        continue;
                    }

                    // Case C: Potential shop refresh — require 2-frame visual stability before running OCR
                    // (eliminates transient sell-drag overlays, scouting flickers, and combat transitions)
                    if (pendingSigs is null || pendingOccupied is null ||
                        !AreShopVisualsStable(pendingOccupied, pendingSigs, occupied, sigs))
                    {
                        pendingSigs = sigs;
                        pendingOccupied = occupied;
                        pendingVisualOffset = offsetSeconds;
                        pendingFocused = focused;
                        if (focused && pendingCrop != null) buffer.CopyTo(pendingCrop, 0);
                        if (focused && sampling.HasBurstWindows) pendingFocusFingerprint = ShopRerollSampling.BurstFrameFingerprint(buffer);
                        continue;
                    }
                }

                var quickAnchor = brightOpeningShop && brightStageProbe.IsImmediate(offsetSeconds);
                if (brightOpeningShop && occupiedCount < 2)
                {
                    pendingSigs = null;
                    pendingOccupied = null;
                    continue;
                }
                if (!quickAnchor && active is null && needShopAnchor && (pendingSigs is null || pendingOccupied is null ||
                    !AreShopVisualsStable(pendingOccupied, pendingSigs, occupied, sigs)))
                {
                    pendingSigs = sigs;
                    pendingOccupied = occupied;
                    pendingVisualOffset = offsetSeconds;
                    pendingFocused = focused;
                    if (focused && pendingCrop != null) buffer.CopyTo(pendingCrop, 0);
                    if (focused && sampling.HasBurstWindows) pendingFocusFingerprint = ShopRerollSampling.BurstFrameFingerprint(buffer);
                    continue;
                }

                var firstMatchingVisualOffset = pendingSigs is null ? offsetSeconds : pendingVisualOffset;
                var confirmedWithFocusedFrames = pendingSigs is not null && pendingFocused && focused &&
                    offsetSeconds - pendingVisualOffset is > 0 and <= .21;
                var distinctBurstPair = confirmedWithFocusedFrames && sampling.HasBurstWindows &&
                    offsetSeconds - pendingVisualOffset <= ShopRerollSampling.BurstSpacing &&
                    pendingFocusFingerprint != ShopRerollSampling.BurstFrameFingerprint(buffer);
                pendingSigs = null;
                pendingOccupied = null;

                // Stage 2: Selective OCR on confirmed new/refreshed shop frame
                if (brightOpeningShop) brightStageProbe.RecordAttempt(offsetSeconds);
                var ocrEngine = PickEngine(engines, preferredLocale);
                var (gold, level, xp) = economy is null
                    ? await ReadHud(ocrEngine.Engine, ct)
                    : await economy.ReadAsync(ocrEngine.Engine, ct);

                var parsedSlots = new ObservedSlot?[5];
                var matchedCount = 0;
                string? shopLocale = null;

                var candidateEngines = preferredLocale is not null
                    ? new[] { ocrEngine }.Concat(engines.Where(e => e.Locale != preferredLocale)).ToArray()
                    : engines;

                foreach (var (locale, eng) in candidateEngines)
                {
                    var catalog = catalogs.ForBaseline(locale);
                    if (catalog.Count == 0) continue;

                    var attemptSlots = new ObservedSlot?[5];
                    var attemptMatched = 0;
                    for (var s = 0; s < 5; s++)
                    {
                        if (!occupied[s]) continue;
                        var text = await OcrSlotNameAsync(buffer, s, eng, ct);
                        var label = TftShopChampionMatcher.Parse(text);
                        var (champ, parsedCost) = catalog.Match(label);
                        if (champ is not null)
                        {
                            var exact = collectLuck || brightShopBar || brightStageProbe.HasStage ? catalog.MatchRecovery(label) : null;
                            // A relaxed geometry read can't borrow a fuzzy card match.
                            if (brightShopBar && !string.Equals(exact?.Id, champ.Id, StringComparison.OrdinalIgnoreCase))
                                continue;
                            attemptSlots[s] = new ObservedSlot(
                                s + 1,
                                champ.Name,
                                champ.Cost > 0 ? champ.Cost : parsedCost,
                                false,
                                champ.ImageFile,
                                ExactChampionId: string.Equals(exact?.Id, champ.Id, StringComparison.OrdinalIgnoreCase) ? champ.Id : null);
                            attemptMatched++;
                        }
                    }

                    if (attemptMatched > matchedCount)
                    {
                        parsedSlots = attemptSlots;
                        matchedCount = attemptMatched;
                        shopLocale = locale;
                        if (attemptMatched >= 2)
                        {
                            preferredLocale = locale;
                            break;
                        }
                    }

                    if (!brightShopBar && preferredLocale is not null && attemptMatched >= 1)
                    {
                        break;
                    }
                }

                await Task.Delay(15, ct);

                // Require >= 2 recognized valid champions (or >= 1 when <= 2 slots occupied) to reject sell/combat overlays
                var minRequired = brightShopBar || occupiedCount > 2 ? 2 : 1;
                if (matchedCount < minRequired)
                {
                    continue;
                }

                // Multi-snapshot duplicate guard: reject returning to same shop after scouting/hovering
                if ((active is not null && IsDuplicateShop(active, parsedSlots, occupied)) ||
                    (prevActive is not null && offsetSeconds - prevActive.OffsetSeconds <= 35.0 &&
                     IsDuplicateShop(prevActive, parsedSlots, occupied)))
                {
                    if (active is not null)
                    {
                        var goldChanged = gold.HasValue && gold != lastHudGold;
                        var levelChanged = level.HasValue && level != lastHudLevel;
                        var xpChanged = xp.HasValue && (xp.Value.Cur != lastHudXpCur || xp.Value.Max != lastHudXpMax);
                        if (goldChanged || levelChanged || xpChanged)
                        {
                            var nextGold = gold ?? lastHudGold;
                            var nextLevel = level ?? lastHudLevel;
                            var nextXpCur = xp?.Cur ?? lastHudXpCur;
                            var nextXpMax = xp?.Max ?? lastHudXpMax;
                            frames.Add(new MutableShopFrame
                            {
                                OffsetSeconds = offsetSeconds,
                                Gold = nextGold,
                                Level = nextLevel,
                                XpCur = nextXpCur,
                                XpMax = nextXpMax,
                                IsXpOnlyUpdate = true,
                                GoldIsFresh = gold.HasValue,
                                XpIsFresh = xp.HasValue
                            });
                            lastHudGold = nextGold;
                            lastHudLevel = nextLevel;
                            lastHudXpCur = nextXpCur;
                            lastHudXpMax = nextXpMax;
                        }
                        for (var s = 0; s < 5; s++)
                        {
                            if (!active.NeedsOpeningShopConfirmation &&
                                active.Occupied[s] && !occupied[s] && active.Slots[s] is { } existing)
                            {
                                active.Occupied[s] = false;
                                active.Slots[s] = existing with { Purchased = true, PurchasedAt = offsetSeconds };
                            }
                        }
                    }
                    lastGoldXpSig = goldXpSig;
                    lastHudPollOffset = offsetSeconds;
                    continue;
                }

                var nextFrame = new MutableShopFrame
                {
                    OffsetSeconds = offsetSeconds,
                    Gold = gold,
                    Level = level,
                    LevelGlyph = collectLuck ? ReadLevelGlyph(buffer) : null,
                    LabelMasks = collectLuck && shopLocale != null
                        ? Enumerable.Range(0, 5).Select(s => ReadLabelMask(buffer, s)).ToArray() : null,
                    XpCur = xp?.Cur,
                    XpMax = xp?.Max,
                    IsXpOnlyUpdate = false,
                    GoldIsFresh = !brightOpeningShop && gold.HasValue,
                    XpIsFresh = !brightOpeningShop && xp.HasValue,
                    LastMatchingVisualOffset = collectLuck && !quickAnchor ? offsetSeconds : null,
                    FirstMatchingVisualOffset = collectLuck && !quickAnchor ? firstMatchingVisualOffset : null,
                    ShopLocale = shopLocale,
                    InitialOccupancy = occupied,
                    StartsNewShopObservation = needShopAnchor,
                    HasFocusedRerollFrames = confirmedWithFocusedFrames,
                    HasDistinctBurstPair = distinctBurstPair,
                    NeedsOpeningShopConfirmation = quickAnchor,
                    UsesBrightShopBar = brightShopBar,
                    HasVerifiedShopNames = parsedSlots.Count(card => card?.ExactChampionId is not null) >= 2
                };
                for (var s = 0; s < 5; s++)
                {
                    nextFrame.Slots[s] = parsedSlots[s];
                    nextFrame.Occupied[s] = occupied[s];
                    nextFrame.Signatures[s] = sigs[s];
                    if (pendingCrop != null && confirmedWithFocusedFrames && nextFrame.HasVerifiedShopNames &&
                        shopLocale is "zh_TW" or "zh_CN" && occupied[s] && parsedSlots[s]?.ExactChampionId == null)
                    {
                        var first = ShortLabelCrop(pendingCrop, s);
                        var second = ShortLabelCrop(buffer, s);
                        if (distinctBurstPair || !first.AsSpan().SequenceEqual(second))
                            (nextFrame.ShortLabels ??= []).Add((s, first, second));
                    }
                }

                frames.Add(nextFrame);
                needShopAnchor = false;
                prevActive = active;
                active = nextFrame;
                reread?.Complete();
                reread = null;
                if (shopLocale is { } readLocale &&
                    catalogs.Find(readLocale) is { } readCatalog)
                {
                    var fast = collectLuck && distinctBurstPair;
                    var end = InlineRereadEnd(offsetSeconds, durationSeconds, rereadBoundaries, fast);
                    var missingSlots = StillMissingShopSlots(nextFrame, collectLuck).ToArray();
                    var budget = fast ? focusRereadBudget : rereadBudget;
                    var minWindow = fast ? .10 : 2d / SampleRate;
                    if (missingSlots.Length > 0 && end - offsetSeconds >= minWindow - 1e-9 && budget.TryStartWindow())
                    {
                        var readEngine = engines.First(e => e.Locale == readLocale).Engine;
                        reread = new(nextFrame, missingSlots, readEngine, readCatalog, buffer, end, budget, fast);
                    }
                }
                if (gold.HasValue) lastHudGold = gold;
                if (level.HasValue) lastHudLevel = level;
                if (xp.HasValue)
                {
                    lastHudXpCur = xp.Value.Cur;
                    lastHudXpMax = xp.Value.Max;
                }
                lastGoldXpSig = goldXpSig;
                lastHudPollOffset = offsetSeconds;
            }

            reread?.Complete();
            return frames;
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch { }
        }
    }

    private static bool AreShopVisualsStable(
        bool[] prevOccupied,
        byte[][] prevSigs,
        bool[] currOccupied,
        byte[][] currSigs)
    {
        var compared = 0;
        double diffSum = 0;
        for (var s = 0; s < 5; s++)
        {
            if (prevOccupied[s] != currOccupied[s]) return false;
            if (currOccupied[s])
            {
                diffSum += ComputeL1Diff(prevSigs[s], currSigs[s]);
                compared++;
            }
        }
        return compared == 0 || (diffSum / compared) < 14.0;
    }

    internal static byte[] SampleGoldXpSignature(byte[] frame)
    {
        // Sample within the digits. The old sparse array included padding
        // and could leave a real 8g/8 XP change below the OCR poll threshold.
        var sig = new byte[95]; // Five rows of nine XP and ten gold pixels.
        var idx = 0;
        for (var y = 16; y <= 32; y += 4)
        {
            var row = y * CropWidth;
            for (var x = 146; x <= 187; x += 5)
            {
                sig[idx++] = frame[row + x];
            }
            for (var x = 684; x <= 732; x += 5)
            {
                sig[idx++] = frame[row + x];
            }
        }
        return sig;
    }

    private static List<ObservedShopFrame> FinalizeFrames(List<MutableShopFrame> frames) =>
        frames
            .Select(f => new ObservedShopFrame(
                // Match the dense frame clock before presentation formats a time.
                // Rounding 50 ms samples to tenths can reorder the two visual anchors.
                Math.Round(f.OffsetSeconds, 2),
                f.Gold,
                f.Level,
                f.Slots.OfType<ObservedSlot>().ToArray(),
                f.XpCur,
                f.XpMax,
                f.IsXpOnlyUpdate,
                f.GoldIsFresh,
                f.XpIsFresh,
                f.RecoveredDisplaySlots?.Where(slot => f.Occupied[slot.Slot - 1]).ToArray(),
                f.LastMatchingVisualOffset,
                f.FirstMatchingVisualOffset,
                f.StartsNewShopObservation,
                f.HasFocusedRerollFrames,
                f.HasDistinctBurstPair, f.OriginalOffers))
            .ToList();

    private static bool IsDuplicateShop(MutableShopFrame prev, ObservedSlot?[] nextSlots, bool[] nextOccupied) =>
        HasSameRecognizedShop(prev.Occupied, prev.Slots, nextOccupied, nextSlots);

    private static (string Locale, OcrEngine Engine) PickEngine(
        (string Locale, OcrEngine Engine)[] engines,
        string? preferredLocale)
    {
        if (preferredLocale is not null)
        {
            foreach (var e in engines)
            {
                if (e.Locale == preferredLocale) return e;
            }
        }
        return engines[0];
    }

    private static bool IsShopBarLikelyOpen(byte[] frame, bool allowBrightOpeningHud = false)
    {
        var darkDividers = 0;
        for (var d = 1; d <= 4; d++)
        {
            var divX = FirstSlotX + d * SlotStride - 3;
            long sum = 0;
            var count = 0;
            for (var y = 56; y < 140; y += 6)
            {
                var row = y * CropWidth;
                sum += frame[row + divX] + frame[row + divX + 1] + frame[row + divX + 2];
                count += 3;
            }
            if (count > 0 && (double)sum / count < 52.0)
            {
                darkDividers++;
            }
        }

        if (darkDividers < 3) return false;

        long topSum = 0;
        var topCount = 0;
        for (var y = 4; y <= 10; y += 2)
        {
            var row = y * CropWidth;
            for (var x = 635; x <= 775; x += 5)
            {
                topSum += frame[row + x];
                topCount++;
            }
        }
        var topMean = (double)topSum / topCount;
        if (HasShopBarGeometry(darkDividers, topMean, allowBrightOpeningHud)) return true;

        // Some shop skins expose the bright arena above the sloped gold
        // counter. Check both empty flanks inside the actual HUD instead.
        // This is still the strict-name bright-shop path; never use it in
        // ordinary geometry or when a divider is covered.
        return allowBrightOpeningHud && HasBrightGoldPlate(darkDividers, topMean,
            RegionMean(648, 670), RegionMean(729, 755));

        double RegionMean(int left, int right)
        {
            var sum = 0;
            var count = 0;
            for (var y = 15; y <= 30; y += 2)
            for (var x = left; x <= right; x += 4)
            {
                sum += frame[y * CropWidth + x];
                count++;
            }
            return (double)sum / count;
        }
    }

    // Brighter geometry is only admissible in a verified stage for a bounded
    // opening read or continuation of an exact recognized shop.
    internal static bool HasShopBarGeometry(int darkDividers, double topMean, bool allowBrightOpeningHud) =>
        darkDividers >= 3 && topMean < 75.0 ||
        allowBrightOpeningHud && darkDividers == 4 && topMean < 92.0;

    internal static bool HasBrightGoldPlate(int darkDividers, double topMean, double left, double right) =>
        darkDividers == 4 && topMean is >= 92 and < 125 &&
        left is >= 18 and < 42 && right is >= 18 and < 42 && Math.Abs(left - right) < 12;

    private static (bool IsOccupied, byte[] Signature) InspectSlotPortrait(byte[] frame, int slotIndex)
    {
        var x0 = FirstSlotX + slotIndex * SlotStride + PortraitOffsetX;
        var sig = new byte[SigLen];
        double sum = 0;
        double sumSq = 0;
        var count = 0;

        var cellW = PortraitW / (double)SigW;
        var cellH = PortraitH / (double)SigH;

        for (var gy = 0; gy < SigH; gy++)
        {
            var sy = PortraitY + (int)((gy + 0.5) * cellH);
            var row = sy * CropWidth;
            for (var gx = 0; gx < SigW; gx++)
            {
                var sx = x0 + (int)((gx + 0.5) * cellW);
                var v = frame[row + sx];
                sig[gy * SigW + gx] = v;
                sum += v;
                sumSq += v * v;
                count++;
            }
        }

        var mean = sum / count;
        var variance = Math.Max(0, (sumSq / count) - (mean * mean));
        var stdDev = Math.Sqrt(variance);
        var isOccupied = mean > 25.0 && stdDev > 13.0;
        return (isOccupied, sig);
    }

    private static double ComputeL1Diff(byte[] a, byte[] b)
    {
        if (a is null || b is null || a.Length != b.Length) return 255.0;
        long total = 0;
        for (var i = 0; i < a.Length; i++)
        {
            total += Math.Abs(a[i] - b[i]);
        }
        return (double)total / a.Length;
    }

    private static async Task<int?> OcrGoldAsync(byte[] frame, OcrEngine engine, CancellationToken ct)
    {
        var text = await OcrCropUpscaled2xAsync(frame, GoldX, GoldY, GoldW, GoldH, engine, ct);
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = GoldNumberRegex.Match(text);
        if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) &&
            val is >= 0 and <= 999)
        {
            return val;
        }
        return null;
    }

    // Match only the foreground strokes of the number beside the localized
    // level label. The XP fraction and progress bar are outside this crop.
    private static byte[] ReadLevelGlyph(byte[] frame)
    {
        var glyph = new byte[56 * 24];
        for (var y = 0; y < 24; y++)
            for (var x = 0; x < 56; x++)
                glyph[y * 56 + x] = frame[(y + 10) * CropWidth + x + 65] >= 150 ? (byte)1 : (byte)0;
        return glyph;
    }

    internal static bool SameLevelGlyph(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        int ink = 0, difference = 0;
        for (var i = 0; i < a.Length; i++)
        {
            ink += a[i] | b[i];
            difference += a[i] ^ b[i];
        }
        return ink is >= 45 and <= 290 && difference * 10 <= ink;
    }

    // A portrait can confirm a fuzzy label only when two other shops in
    // this recording read the same exact name and no rival portrait is close.
    // Keep these supplemental observations out of click and purchase evidence.
    private static void RecoverShopPortraits(List<MutableShopFrame> frames, CancellationToken ct)
    {
        var anchors = frames.Where(f => f.HasVerifiedShopNames)
            .SelectMany(f => f.Slots.OfType<ObservedSlot>()
                .Where(c => c.ExactChampionId != null && f.RereadConflicts?.Contains(c.Slot - 1) != true)
                .Select(c => (Shop: f, Card: c, Pixels: f.Signatures[c.Slot - 1]))).ToArray();
        foreach (var shop in frames.Where(f => f.HasVerifiedShopNames && f.HasFocusedRerollFrames))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var s in StillMissingShopSlots(shop, true).ToArray())
            {
                var close = anchors.Where(a => a.Shop != shop && a.Shop.ShopLocale == shop.ShopLocale &&
                    ComputeL1Diff(shop.Signatures[s], a.Pixels) <= RecoverySignatureTolerance).Take(64).ToArray();
                if (close.Length is < 2 or >= 64 || close.All(a => a.Shop == close[0].Shop)) continue;
                var card = close[0].Card;
                if (close.Any(a => a.Card.ExactChampionId != card.ExactChampionId) ||
                    shop.Slots[s] is { } label && (label.Name != card.Name || label.Cost != card.Cost)) continue;
                var receipt = new ObservedSlot(s + 1, card.Name, card.Cost, false, card.ImageFile,
                    ExactChampionId: card.ExactChampionId, PortraitConfirmed: true);
                shop.RecoveredDisplaySlots = [.. shop.RecoveredDisplaySlots ?? [], receipt];
            }
        }
    }

    // Keep only the foreground of the original name strip, excluding the coin
    // and price. One bit per pixel, transient and scoped to this recording.
    internal static ulong[] ReadLabelMask(byte[] frame, int slot)
    {
        var mask = new ulong[56]; // 128 x 28
        var left = FirstSlotX + SlotStride * slot + NameOffsetX;
        for (int y = 0; y < 28; y++)
        {
            int row = (NameY + 10 + y) * CropWidth + left;
            for (int x = 0; x < 128; x++)
                if (frame[row + x] >= 165) mask[2*y + x/64] |= 1UL << (x % 64);
        }
        return mask;
    }

    internal static bool SameLabel(ulong[] a, ulong[] b)
    {
        if (a.Length != 56 || b.Length != 56) return false;
        int union = 0, diff = 0;
        for (int i = 0; i < a.Length; i++)
        {
            union += System.Numerics.BitOperations.PopCount(a[i] | b[i]);
            diff += System.Numerics.BitOperations.PopCount(a[i] ^ b[i]);
        }
        return union is >= 90 and <= 1350 && diff * 5 <= union;
    }

    private static void RecoverOriginalOffers(List<MutableShopFrame> frames, CancellationToken ct,
        List<MutableShopFrame>? reference = null)
    {
        var anchors = frames.Concat(reference ?? []).Where(f => f.HasVerifiedShopNames && f.LabelMasks != null)
            .SelectMany(f => f.Slots.OfType<ObservedSlot>()
                .Where(c => c.ExactChampionId != null && f.RereadConflicts?.Contains(c.Slot - 1) != true)
                .Select(c => (Shop: f, Card: c, Index: c.Slot - 1))).ToArray();
        foreach (var shop in frames)
        {
            ct.ThrowIfCancellationRequested();
            if (!shop.HasFocusedRerollFrames || !shop.HasVerifiedShopNames ||
                shop.LabelMasks == null || shop.InitialOccupancy == null) continue;
            for (int i = 0; i < 5; i++)
            {
                if (!shop.InitialOccupancy[i] || shop.Slots[i]?.ExactChampionId != null ||
                    shop.RereadConflicts?.Contains(i) == true ||
                    shop.RecoveredDisplaySlots?.Any(c => c.Slot == i + 1) == true) continue;
                ObservedSlot? match = null;
                foreach (var anchor in anchors)
                {
                    if (anchor.Shop == shop || anchor.Shop.ShopLocale != shop.ShopLocale ||
                        ComputeL1Diff(shop.Signatures[i], anchor.Shop.Signatures[anchor.Index]) > 16 ||
                        !SameLabel(shop.LabelMasks[i], anchor.Shop.LabelMasks![anchor.Index])) continue;
                    if (match != null && match.ExactChampionId != anchor.Card.ExactChampionId)
                    {
                        match = null;
                        break;
                    }
                    match = anchor.Card;
                }
                if (match == null || shop.Slots[i] is { } fuzzy && fuzzy.Cost != match.Cost) continue;
                // Initial pixels precede any purchase. Do not restore a card to
                // the current shop, or infer a purchase or skip from this match.
                (shop.OriginalOffers ??= []).Add(new(i + 1, match.Name, match.Cost, false,
                    ExactChampionId: match.ExactChampionId, PortraitConfirmed: true));
            }
        }
    }

    private static void RecoverVisualLevels(List<MutableShopFrame> frames, MutableShopFrame[] anchors)
    {
        // Only direct readings may vote. Never propagate a recovered level.
        foreach (var frame in frames.Where(f => f.LevelGlyph != null && f.Level == null && f.HasVerifiedShopNames))
        {
            var matches = anchors.Where(a => a.ShopLocale == frame.ShopLocale &&
                SameLevelGlyph(frame.LevelGlyph!, a.LevelGlyph!)).ToArray();
            if (matches.Length >= 2 && matches.All(a => a.Level == matches[0].Level))
                frame.Level = matches[0].Level;
        }
    }

    private static async Task<int?> OcrLevelAsync(byte[] frame, OcrEngine engine, CancellationToken ct)
    {
        var text = await OcrCropUpscaled2xAsync(frame, LevelX, LevelY, LevelW, LevelH, engine, ct);
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = LevelNumberRegex.Match(text);
        if (!m.Success) return null;
        var raw = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lvl) && lvl is >= 1 and <= 10
            ? lvl
            : null;
    }

    private static async Task<(int Cur, int Max)?> OcrXpAsync(byte[] frame, OcrEngine engine, CancellationToken ct,
        bool skipIsolated = false)
    {
        if (!skipIsolated && TryParseXpCounter(await OcrCropUpscaled2xAsync(frame, XpX, XpY, XpW, XpH, engine, ct), out var parsed))
        {
            return parsed;
        }

        // Fallback: OCR combined Level+XP bar in case the XP text shifted slightly left/right on non-standard aspect ratios
        var combinedText = await OcrCropUpscaled2xAsync(frame, LevelX, LevelY, (XpX + XpW) - LevelX, LevelH, engine, ct);
        return TryParseXpCounter(combinedText, out parsed) ? parsed : null;
    }

    private static bool TryParseXpCounter(string text, out (int Cur, int Max) result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = XpCounterRegex.Match(text);
        if (m.Success &&
            int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cur) &&
            int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) &&
            max is >= 2 and <= 120 && cur >= 0 && cur <= max)
        {
            result = (cur, max);
            return true;
        }
        return false;
    }

    private static Task<string> OcrSlotNameAsync(byte[] frame, int slotIndex, OcrEngine engine, CancellationToken ct,
        bool enhanceContrast = false)
    {
        var x = FirstSlotX + slotIndex * SlotStride + NameOffsetX;
        return OcrCropUpscaled2xAsync(frame, x, NameY, NameW, NameH, engine, ct, enhanceContrast);
    }

    private static async Task<string> OcrCropUpscaled2xAsync(
        byte[] frame,
        int rx,
        int ry,
        int rw,
        int rh,
        OcrEngine engine,
        CancellationToken ct,
        bool enhanceContrast = false)
    {
        var outW = rw * 2;
        var outH = rh * 2;
        var scaled = new byte[outW * outH];
        for (var y = 0; y < rh; y++)
        {
            var srcRow = (ry + y) * CropWidth + rx;
            var dstRow0 = (y * 2) * outW;
            var dstRow1 = dstRow0 + outW;
            for (var x = 0; x < rw; x++)
            {
                var p = frame[srcRow + x];
                if (enhanceContrast) p = (byte)Math.Clamp((p - 40) * 255 / 175, 0, 255);
                var dx = x * 2;
                scaled[dstRow0 + dx] = p;
                scaled[dstRow0 + dx + 1] = p;
                scaled[dstRow1 + dx] = p;
                scaled[dstRow1 + dx + 1] = p;
            }
        }

        var buffer = CryptographicBuffer.CreateFromByteArray(scaled);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Gray8, outW, outH);
        var result = await engine.RecognizeAsync(bitmap).AsTask(ct);
        return result?.Text?.Trim() ?? string.Empty;
    }

    internal static (TftChampionInfo? Champion, int ParsedCost) MatchChampion(
        string ocrText, IReadOnlyList<TftChampionInfo> catalog) =>
        string.IsNullOrWhiteSpace(ocrText) || catalog.Count == 0
            ? (null, 0)
            : new TftShopChampionMatcher(catalog).Match(TftShopChampionMatcher.Parse(ocrText));

    internal static IReadOnlyList<TftShopRound> BuildShopRounds(
        IReadOnlyList<ObservedShopFrame> frames,
        IReadOnlyList<TimelineEvent> events,
        IReadOnlyDictionary<string, int>? championCosts = null,
        IReadOnlyDictionary<string, string>? championImages = null,
        IReadOnlyList<TftShopActionHint>? shopActionHints = null,
        bool allowOwnedUpgrades = true)
    {
        var stageMarkers = events
            .Select(ev => (Stage: ShopStageName(ev), Offset: ev.OffsetSeconds))
            .Where(marker => marker.Stage is not null && double.IsFinite(marker.Offset) && marker.Offset >= 0)
            .Select(marker => (Stage: marker.Stage!, marker.Offset))
            .OrderBy(x => x.Offset)
            .GroupBy(x => x.Stage, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(x => x.Offset)
            .ToList();

        var starEvents = new List<(int StarLevel, string UnitName, double Offset, string Source)>();
        foreach (var ev in events.Where(ev => double.IsFinite(ev.OffsetSeconds) && ev.OffsetSeconds >= 0))
        {
            if (allowOwnedUpgrades && TftOwnedUpgradeInterop.ReadNamedUpgrade(ev) is { } owned)
            {
                starEvents.Add((owned.StarLevel, owned.UnitName, ev.OffsetSeconds, owned.Source));
                continue;
            }
            var match = StarEventRegex.Match((ev.Label ?? string.Empty).Trim());
            if (match.Success)
                starEvents.Add((match.Groups[1].Value.StartsWith("三", StringComparison.Ordinal) ? 3 : 2,
                    match.Groups[2].Success ? match.Groups[2].Value.Trim() : string.Empty, ev.OffsetSeconds, "event"));
        }
        starEvents.Sort((a, b) => a.Offset.CompareTo(b.Offset));

        var levelEvents = events
            .Where(ev => ev.EventType == TimelineEventType.Assist)
            .Select(ev => (Event: ev, Match: LevelEventRegex.Match(ev.Label ?? string.Empty)))
            .Where(x => x.Match.Success && int.TryParse(x.Match.Groups[1].Value, out _))
            .Select(x => (Level: int.Parse(x.Match.Groups[1].Value, CultureInfo.InvariantCulture), Offset: x.Event.OffsetSeconds))
            .OrderBy(x => x.Offset)
            .ToList();

        var buckets = new List<(string Stage, double StartOffset, double EndOffset, List<ObservedShopFrame> Frames)>();
        if (stageMarkers.Count > 0)
        {
            for (var i = 0; i < stageMarkers.Count; i++)
            {
                var start = stageMarkers[i].Offset;
                var end = i + 1 < stageMarkers.Count ? stageMarkers[i + 1].Offset : double.MaxValue;
                buckets.Add((stageMarkers[i].Stage, start, end, []));
            }

            foreach (var frame in frames.OrderBy(f => f.OffsetSeconds))
            {
                var target = buckets[0];
                // The opening shop was read after an exact observed stage
                // or cut. Never project it into a stage that has not begun.
                var lateMarkerAllowance = frame.StartsNewShopObservation ? 0.0 : 2.0;
                for (var i = 0; i < buckets.Count; i++)
                {
                    if (frame.OffsetSeconds >= buckets[i].StartOffset - lateMarkerAllowance)
                    {
                        target = buckets[i];
                    }
                    else
                    {
                        break;
                    }
                }
                target.Frames.Add(frame);
            }
        }
        else if (frames.Count > 0)
        {
            var ordered = frames.OrderBy(f => f.OffsetSeconds).ToList();
            var roundIdx = 1;
            var currentList = new List<ObservedShopFrame> { ordered[0] };
            var bucketStart = ordered[0].OffsetSeconds;

            for (var i = 1; i < ordered.Count; i++)
            {
                var prev = ordered[i - 1];
                var curr = ordered[i];
                if (curr.OffsetSeconds - prev.OffsetSeconds >= 28.0)
                {
                    buckets.Add(($"Round {roundIdx++}", bucketStart, curr.OffsetSeconds, currentList));
                    currentList = [curr];
                    bucketStart = curr.OffsetSeconds;
                }
                else
                {
                    currentList.Add(curr);
                }
            }
            buckets.Add(($"Round {roundIdx}", bucketStart, double.MaxValue, currentList));
        }

        var actionHints = (shopActionHints ?? [])
            .Where(h => double.IsFinite(h.OffsetSeconds) && h.OffsetSeconds >= 0 &&
                        (string.Equals(h.Action, "buy_xp", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(h.Action, "reroll", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(h => h.OffsetSeconds)
            .ToArray();
        if (buckets.Count == 0 && (actionHints.Length > 0 || starEvents.Count > 0))
        {
            var time = Math.Min(actionHints.Length > 0 ? actionHints[0].OffsetSeconds : double.MaxValue,
                starEvents.Count > 0 ? starEvents[0].Offset : double.MaxValue);
            buckets.Add(("Round 1", time, double.MaxValue, []));
        }
        var nextHint = 0;
        var purchaseCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rounds = new List<TftShopRound>();

        for (var bucketIndex = 0; bucketIndex < buckets.Count; bucketIndex++)
        {
            var bucket = buckets[bucketIndex];
            // Use the same early-stage tolerance as the frame assignment. Each input
            // belongs to exactly one bucket, including around delayed stage markers.
            var hintEnd = stageMarkers.Count > 0 && bucketIndex + 1 < buckets.Count
                ? bucket.EndOffset - 2.0
                : bucket.EndOffset;
            var hintLimit = nextHint;
            while (hintLimit < actionHints.Length && actionHints[hintLimit].OffsetSeconds < hintEnd)
                hintLimit++;

            var roundStarHits = new List<TftStarHit>();

            foreach (var se in starEvents)
            {
                var starEnd = stageMarkers.Count > 0 && bucketIndex + 1 < buckets.Count
                    ? bucket.EndOffset - 1.0 : bucket.EndOffset;
                if ((bucketIndex == 0 || se.Offset >= bucket.StartOffset - (stageMarkers.Count > 0 ? 1.0 : 0.0)) && se.Offset < starEnd)
                {
                    var cost = 0;
                    string? img = null;
                    if (!string.IsNullOrWhiteSpace(se.UnitName))
                    {
                        var normUnit = TftAugmentText.Normalize(se.UnitName);
                        championCosts?.TryGetValue(normUnit, out cost);
                        championImages?.TryGetValue(normUnit, out img);
                    }
                    roundStarHits.Add(new TftStarHit(
                        string.IsNullOrWhiteSpace(se.UnitName) ? (se.StarLevel == 3 ? "三星英雄" : "二星英雄") : se.UnitName,
                        se.StarLevel,
                        cost,
                        Math.Round(se.Offset, 1),
                        se.Source,
                        img));
                }
            }

            int? eventMaxLevel = null;
            foreach (var le in levelEvents)
            {
                if (le.Offset >= bucket.StartOffset - 1.0 && le.Offset < bucket.EndOffset)
                {
                    eventMaxLevel = eventMaxLevel.HasValue ? Math.Max(eventMaxLevel.Value, le.Level) : le.Level;
                }
            }

            if (bucket.Frames.Count == 0 && roundStarHits.Count == 0 && eventMaxLevel is null &&
                nextHint == hintLimit)
            {
                continue;
            }

            var accounted = AccountShopActions(bucket.Frames, actionHints[nextHint..hintLimit]);
            nextHint = hintLimit;
            var snapshots = new List<TftShopSnapshot>();
            var (rollCount, rollGoldSpent, xpBuyCount, xpGoldSpent, freeRollFrames) = accounted;
            var boughtGoldTotal = 0;
            int? startGold = null;
            int? endGold = null;
            int? startLevel = null;
            int? endLevel = null;
            var shopSnapshotIdx = 0;

            for (var frameIndex = 0; frameIndex < bucket.Frames.Count; frameIndex++)
            {
                var frame = bucket.Frames[frameIndex];
                if (frame.Gold.HasValue)
                {
                    startGold ??= frame.Gold;
                    endGold = frame.Gold;
                }
                if (frame.Level.HasValue)
                {
                    startLevel ??= frame.Level;
                    endLevel = endLevel.HasValue ? Math.Max(endLevel.Value, frame.Level.Value) : frame.Level.Value;
                }

                if (!frame.IsXpOnlyUpdate)
                {
                    foreach (var card in frame.Slots)
                    {
                        if (!card.Purchased) continue;
                        boughtGoldTotal += Math.Max(0, card.Cost);
                        var key = TftAugmentText.Normalize(card.Name);
                        if (key.Length == 0) continue;

                        var prevCount = purchaseCounts.GetValueOrDefault(key, 0);
                        var nextCount = prevCount + 1;
                        purchaseCounts[key] = nextCount;

                        var cardImg = card.ImageFile;
                        if (string.IsNullOrWhiteSpace(cardImg) && championImages is not null)
                        {
                            championImages.TryGetValue(key, out cardImg);
                        }

                        if (nextCount is 3 or 6 or 9)
                        {
                            // A purchase milestone is a review hint, never evidence
                            // of ownership. A player can sell or obtain extra copies.
                            var at = card.PurchasedAt is double purchase && double.IsFinite(purchase) &&
                                purchase >= frame.OffsetSeconds && purchase < hintEnd
                                ? purchase : frame.OffsetSeconds;
                            roundStarHits.Add(new TftStarHit(card.Name, nextCount == 9 ? 3 : 2,
                                card.Cost, at, "shop", cardImg));
                        }
                    }

                    snapshots.Add(new TftShopSnapshot(
                        frame.OffsetSeconds,
                        frame.Gold,
                        shopSnapshotIdx,
                        freeRollFrames.Contains(frameIndex),
                        GetDisplayedSlots(frame).Select(s =>
                        {
                            var img = s.ImageFile;
                            if (string.IsNullOrWhiteSpace(img) && championImages is not null)
                            {
                                championImages.TryGetValue(TftAugmentText.Normalize(s.Name), out img);
                            }
                            return new TftShopCard(s.Slot, s.Name, s.Cost, s.Purchased, img);
                        }).ToArray()));
                    shopSnapshotIdx++;
                }
            }

            if (eventMaxLevel.HasValue)
            {
                endLevel = endLevel.HasValue ? Math.Max(endLevel.Value, eventMaxLevel.Value) : eventMaxLevel.Value;
                startLevel ??= eventMaxLevel.Value > 1 ? eventMaxLevel.Value - 1 : eventMaxLevel.Value;
            }

            var dedupedHits = DeduplicateStarHits(roundStarHits);
            var totalGoldSpent = rollGoldSpent + xpGoldSpent + boughtGoldTotal;
            var isRollDown = rollCount >= 3 || rollGoldSpent >= 6;
            var roundOffset = snapshots.Count > 0
                ? snapshots[0].OffsetSeconds
                : Math.Round(bucket.StartOffset, 1);

            rounds.Add(new TftShopRound(
                bucket.Stage,
                roundOffset,
                endLevel ?? startLevel,
                startGold,
                endGold,
                rollCount,
                rollGoldSpent,
                totalGoldSpent,
                isRollDown,
                snapshots,
                dedupedHits,
                startLevel,
                endLevel,
                xpBuyCount,
                xpGoldSpent));
        }

        return rounds;
    }

    private sealed class RollEvidence(double offset, bool fromInput = true)
    {
        public double Offset { get; } = offset;
        public bool FromInput { get; } = fromInput;
        public int? VisualIndex { get; set; }
        public double? VisualOffset { get; set; }
        public int ObservedSpend { get; set; }
        public bool PossiblyPaid { get; set; }
        public bool HasZeroDebit { get; set; }
    }

    private sealed class GoldStep(double before, double after, int net, bool xpReadable)
    {
        public double Before { get; } = before;
        public double After { get; } = after;
        public int Net { get; } = net;
        public bool XpReadable { get; } = xpReadable;
        public int Remaining { get; set; } = net;
        public bool Contains(double offset) => offset > Before && offset <= After;
    }

    private sealed record ShopAccounting(
        int RollCount, int RollGold, int XpBuys, int XpGold, HashSet<int> FreeRollFrames);

    // At 2 fps a new shop must survive two samples. Gold or XP may become
    // readable on a different sample from the stable cards (or from each other).
    private const double ActionObservationWindow = 1.5;

    private static ShopAccounting AccountShopActions(
        IReadOnlyList<ObservedShopFrame> frames, TftShopActionHint[] hints)
    {
        var rolls = hints.Where(h => h.Action.Equals("reroll", StringComparison.OrdinalIgnoreCase))
            .Select(h => new RollEvidence(h.OffsetSeconds)).ToList();
        var xpHints = hints.Where(h => h.Action.Equals("buy_xp", StringComparison.OrdinalIgnoreCase))
            .Select(h => h.OffsetSeconds).ToArray();
        var consumedXp = new bool[xpHints.Length];
        var xpActions = new List<(double Confirmed, double? Input)>();
        var gold = new List<GoldStep>();
        var purchased = frames.SelectMany((frame, i) => frame.Slots
            .Where(s => s.Purchased && s.Cost > 0)
            // The scanner timestamps purchases. Old/synthetic frame data without a
            // timestamp places them in the interval after the displayed shop.
            .Select(s => (Offset: s.PurchasedAt ?? (i + 1 < frames.Count ? frames[i + 1].OffsetSeconds : double.PositiveInfinity), s.Cost)))
            .OrderBy(p => p.Offset).ToArray();
        var purchaseIndex = 0;
        var sawShop = false;
        ObservedShopFrame? previousGold = null;
        ObservedShopFrame? previousXp = null;

        for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
        {
            var frame = frames[frameIndex];
            var offset = frame.OffsetSeconds;
            if (!frame.IsXpOnlyUpdate)
            {
                if (sawShop && !frame.StartsNewShopObservation)
                {
                    // Match in chronological order, once per input and once per
                    // stable refresh. Don't consume a hint at the earlier gold sample.
                    var roll = rolls.FirstOrDefault(r => !r.VisualIndex.HasValue &&
                        r.Offset <= offset && offset - r.Offset <= ActionObservationWindow);
                    if (roll is null)
                    {
                        roll = new RollEvidence(offset, fromInput: false);
                        rolls.Add(roll);
                    }
                    roll.VisualIndex = frameIndex;
                    roll.VisualOffset = offset;
                }
                sawShop = true;
            }

            if (frame.XpIsFresh && frame.XpCur.HasValue)
            {
                if (previousXp is not null)
                {
                    var confirmed = ComputeXpDelta(previousXp, frame) / 4;
                    for (var x = 0; x < confirmed; x++)
                    {
                        double? input = null;
                        for (var i = 0; i < xpHints.Length; i++)
                        {
                            var hint = xpHints[i];
                            if (hint > offset) break;
                            if (consumedXp[i] || hint <= previousXp.OffsetSeconds ||
                                offset - hint > ActionObservationWindow) continue;
                            consumedXp[i] = true;
                            input = hint;
                            break;
                        }
                        xpActions.Add((offset, input));
                    }
                }
                previousXp = frame;
            }

            if (frame.GoldIsFresh && frame.Gold is int after)
            {
                var bought = 0;
                while (purchaseIndex < purchased.Length && purchased[purchaseIndex].Offset <= offset)
                {
                    if (previousGold is not null && purchased[purchaseIndex].Offset > previousGold.OffsetSeconds)
                        bought += purchased[purchaseIndex].Cost;
                    purchaseIndex++;
                }
                if (previousGold?.Gold is int before)
                    gold.Add(new(previousGold.OffsetSeconds, offset, before - after - bought,
                        previousGold.XpIsFresh && previousGold.XpCur.HasValue && frame.XpIsFresh && frame.XpCur.HasValue));
                previousGold = frame;
            }
        }

        // Confirm XP by actual HUD progression, never a key/click or a 4g
        // gold decrease alone. Settle XP debits before allocating reroll costs.
        var xpGold = 0;
        foreach (var (confirmed, input) in xpActions)
        {
            var step = gold.Where(g => g.Remaining >= 4 &&
                    (g.Contains(confirmed) || (input.HasValue && g.Contains(input.Value)) ||
                        Math.Abs(g.After - confirmed) <= ActionObservationWindow))
                .OrderBy(g => input.HasValue && g.Contains(input.Value) ? 0 : g.Contains(confirmed) ? 1 : 2)
                .ThenBy(g => Math.Abs(g.After - confirmed))
                .FirstOrDefault();
            if (step is null) continue;
            step.Remaining -= 4;
            xpGold += 4;
        }

        var xpBuys = xpActions.Count;
        foreach (var step in gold)
        {
            // An unmatched F/button input plus an exact 4g debit can confirm XP
            // when the XP counter is unreadable and there are no competing rolls.
            // A visible unchanged XP counter or a click on its own is not a buy.
            if (!step.XpReadable && step.Remaining > 0 && step.Remaining % 4 == 0 &&
                !EligibleRolls(rolls, step).Any())
            {
                var eligible = xpHints.Select((t, i) => (t, i))
                    .Where(h => !consumedXp[h.i] && (step.Contains(h.t) ||
                        (h.t <= step.Before && step.After - h.t <= ActionObservationWindow)))
                    .Select(h => h.i).ToArray();
                var purchasedXp = step.Remaining / 4;
                if (purchasedXp <= eligible.Length)
                {
                    foreach (var i in eligible.Take(purchasedXp)) consumedXp[i] = true;
                    xpGold += step.Remaining;
                    step.Remaining = 0;
                    xpBuys += purchasedXp;
                }
            }

            // Input time or the later visual confirmation can bound the same
            // action. Without an input, allow gold to precede the stable cards
            // by at most the stability window, not another arbitrary interval.
            var candidates = EligibleRolls(rolls, step)
                .OrderBy(r => step.Contains(r.Offset) ? 0 : 1)
                .ThenBy(r => Math.Abs(r.Offset - step.After))
                .ToArray();
            if (step.Net >= 0 && step.Remaining == 0)
            {
                foreach (var roll in candidates.Where(r => r.Offset <= step.After)) roll.HasZeroDebit = true;
            }
            else
            {
                // Gold increases mask possible spending; ambiguous or unexplained
                // drops are not free rolls and are never clamped into a 2g charge.
                foreach (var roll in candidates) roll.PossiblyPaid = true;
            }
            if (step.Remaining <= 0 || step.Remaining > candidates.Sum(r => 2 - r.ObservedSpend))
                continue;
            var remaining = step.Remaining;
            foreach (var roll in candidates)
            {
                var cost = Math.Min(remaining, 2 - roll.ObservedSpend);
                roll.ObservedSpend += cost;
                remaining -= cost;
                if (remaining == 0) break;
            }
        }

        var free = rolls.Where(r => r.VisualIndex.HasValue && r.HasZeroDebit && !r.PossiblyPaid && r.ObservedSpend == 0)
            .Select(r => r.VisualIndex!.Value).ToHashSet();
        return new(rolls.Count, rolls.Sum(r => r.ObservedSpend), xpBuys, xpGold, free);
    }

    private static IEnumerable<RollEvidence> EligibleRolls(IEnumerable<RollEvidence> rolls, GoldStep step) =>
        rolls.Where(r => step.Contains(r.Offset) ||
            (r.Offset <= step.Before && step.After - r.Offset <= ActionObservationWindow) ||
            (!r.FromInput && r.VisualOffset is double visual && visual > step.After &&
                visual - step.After <= ActionObservationWindow));

    private static int ComputeXpDelta(ObservedShopFrame prev, ObservedShopFrame curr)
    {
        if (!prev.XpCur.HasValue || !curr.XpCur.HasValue) return 0;

        var sameLevel = !prev.Level.HasValue || !curr.Level.HasValue || prev.Level.Value == curr.Level.Value;
        if (sameLevel)
        {
            return Math.Max(0, curr.XpCur.Value - prev.XpCur.Value);
        }

        if (prev.Level.HasValue && curr.Level.HasValue &&
            curr.Level.Value == prev.Level.Value + 1 &&
            prev.XpMax.HasValue && prev.XpMax.Value > 0)
        {
            return Math.Max(0, prev.XpMax.Value - prev.XpCur.Value) + curr.XpCur.Value;
        }

        return 0;
    }

    private static IReadOnlyList<TftStarHit> DeduplicateStarHits(List<TftStarHit> hits)
    {
        if (hits.Count <= 1) return hits;

        var result = new List<TftStarHit>();
        var hasNamedAtLevel = new HashSet<int>();
        foreach (var h in hits)
        {
            if (h.UnitName is not ("二星英雄" or "三星英雄"))
            {
                hasNamedAtLevel.Add(h.StarLevel);
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hit in hits.OrderByDescending(h => h.Source is "ownedLog" or "ownedHudFeed")
                                .ThenByDescending(h => h.Source == "event" && h.UnitName is not ("二星英雄" or "三星英雄"))
                                .ThenBy(h => h.OffsetSeconds))
        {
            if ((hit.UnitName is "二星英雄" or "三星英雄") && hasNamedAtLevel.Contains(hit.StarLevel))
            {
                continue;
            }

            var key = $"{hit.StarLevel}:{TftAugmentText.Normalize(hit.UnitName)}";
            if (seen.Add(key))
            {
                result.Add(hit);
            }
        }

        return result.OrderBy(h => h.OffsetSeconds).ToList();
    }

    private static async Task<bool> ReadExactAsync(
        Stream stream, byte[] buffer, CancellationToken ct, bool requireCompleteFrame = false)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read <= 0)
            {
                if (offset > 0 && requireCompleteFrame)
                    throw new EndOfStreamException("Incomplete shop crop.");
                return false;
            }
            offset += read;
        }
        return true;
    }

    private static string? LanguageKey(string tag)
    {
        if (tag.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
            tag.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase) ||
            tag.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase))
        {
            return "zh_TW";
        }
        if (tag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
            tag.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase) ||
            tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return "zh_CN";
        }
        if (tag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
        {
            return "en_US";
        }
        return null;
    }
}
