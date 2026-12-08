using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

internal static class TftShopReviewer
{
    private const int SampleRate = 2;
    private const int CropX = 320;
    private const int CropY = 880;
    private const int CropWidth = 1260;
    private const int CropHeight = 200;
    private const int FrameBytes = CropWidth * CropHeight;

    // Relative to (CropX=320, CropY=880) at 1920x1080:
    private const int LevelX = 15;
    private const int LevelY = 4;
    private const int LevelW = 110;
    private const int LevelH = 40;

    private const int GoldX = 645;
    private const int GoldY = 4;
    private const int GoldW = 120;
    private const int GoldH = 40;

    private const int FirstSlotX = 224;
    private const int SlotStride = 202;
    private const int SlotWidth = 196;
    private const int PortraitOffsetX = 8;
    private const int PortraitY = 50;
    private const int PortraitW = 180;
    private const int PortraitH = 96;

    private const int NameOffsetX = 4;
    private const int NameY = 148;
    private const int NameW = 188;
    private const int NameH = 46;

    private const int SigW = 16;
    private const int SigH = 8;
    private const int SigLen = SigW * SigH;

    private static readonly Regex StageEventRegex = new(
        @"\bStage\s+([1-8]-[1-7])\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex GoldNumberRegex = new(
        @"\b(\d{1,3})\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex LevelNumberRegex = new(
        @"(?:Lv\.?|等級|等级)\s*(\d{1,2})\b|\b(10|[1-9])\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TrailingCostRegex = new(
        @"([1-5])\s*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex StarEventRegex = new(
        @"^(二星升級|三星升級)(?:\s*[·•:\-：]\s*(.+))?$",
        RegexOptions.CultureInvariant);

    internal sealed record ObservedSlot(int Slot, string Name, int Cost, bool Purchased);

    internal sealed record ObservedShopFrame(
        double OffsetSeconds,
        int? Gold,
        int? Level,
        IReadOnlyList<ObservedSlot> Slots);

    private sealed class MutableShopFrame
    {
        public double OffsetSeconds { get; set; }
        public int? Gold { get; set; }
        public int? Level { get; set; }
        public ObservedSlot?[] Slots { get; } = new ObservedSlot?[5];
        public bool[] Occupied { get; } = new bool[5];
        public byte[][] Signatures { get; } = new byte[5][];
    }

    internal static async Task<IReadOnlyList<TftShopRound>> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftChampionInfo> champions,
        CancellationToken ct,
        Action<int>? onPercent = null)
    {
        if (string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath) || champions.Count == 0)
        {
            return [];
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
            return [];
        }

        var championsByLocale = champions
            .GroupBy(c => c.Locale, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        var observed = await ScanVideoShopAsync(
            clip.FilePath,
            clip.DurationSeconds,
            ffmpegPath,
            engines,
            championsByLocale,
            champions,
            onPercent,
            ct);

        var costLookup = BuildCostLookup(champions);
        return BuildShopRounds(observed, clip.Events ?? [], costLookup);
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

    private static async Task<List<ObservedShopFrame>> ScanVideoShopAsync(
        string filePath,
        double durationSeconds,
        string ffmpegPath,
        (string Locale, OcrEngine Engine)[] engines,
        Dictionary<string, TftChampionInfo[]> championsByLocale,
        IReadOnlyList<TftChampionInfo> allChampions,
        Action<int>? onPercent,
        CancellationToken ct)
    {
        var args = string.Join(" ",
            "-nostdin",
            "-hide_banner",
            "-loglevel", "error",
            "-i", $"\"{filePath}\"",
            "-vf", $"\"scale=1920:1080,crop={CropWidth}:{CropHeight}:{CropX}:{CropY},fps={SampleRate},format=gray\"",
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
        var totalDuration = Math.Max(1.0, durationSeconds);

        if (!process.Start())
        {
            return [];
        }

        _ = process.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            var stdout = process.StandardOutput.BaseStream;
            var buffer = new byte[FrameBytes];
            var frameIndex = 0;
            MutableShopFrame? active = null;
            string? preferredLocale = null;
            var lastReportedPct = -1;

            while (!ct.IsCancellationRequested)
            {
                var read = await ReadExactAsync(stdout, buffer, ct);
                if (!read)
                {
                    return FinalizeFrames(frames);
                }

                var offsetSeconds = frameIndex / (double)SampleRate;
                frameIndex++;

                var pct = (int)Math.Clamp(Math.Round(offsetSeconds / totalDuration * 100.0), 0, 99);
                if (pct >= lastReportedPct + 3)
                {
                    lastReportedPct = pct;
                    onPercent?.Invoke(pct);
                }

                if (!IsShopBarLikelyOpen(buffer))
                {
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
                    continue;
                }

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
                            if (diff >= 22.0) changedOccupied++;
                        }
                    }

                    // Case A: Same shop, 1+ slots were purchased (became empty dark slots)
                    if (emptiedSlots > 0 && refilledSlots == 0 && changedOccupied == 0)
                    {
                        for (var s = 0; s < 5; s++)
                        {
                            if (active.Occupied[s] && !occupied[s])
                            {
                                active.Occupied[s] = false;
                                if (active.Slots[s] is { } card)
                                {
                                    active.Slots[s] = card with { Purchased = true };
                                }
                            }
                        }
                        continue;
                    }

                    // Case B: No meaningful change
                    if (refilledSlots == 0 && changedOccupied < 2)
                    {
                        continue;
                    }
                }

                // Stage 2: Selective OCR on newly opened / refreshed shop frame
                var ocrEngine = PickEngine(engines, preferredLocale);
                var gold = await OcrGoldAsync(buffer, ocrEngine.Engine, ct);
                var level = await OcrLevelAsync(buffer, ocrEngine.Engine, ct);

                var parsedSlots = new ObservedSlot?[5];
                var matchedCount = 0;

                // Try preferred locale first; if < 2 matches and other locales exist, probe others once
                var candidateEngines = preferredLocale is not null
                    ? new[] { ocrEngine }.Concat(engines.Where(e => e.Locale != preferredLocale)).ToArray()
                    : engines;

                foreach (var (locale, eng) in candidateEngines)
                {
                    var catalog = championsByLocale.TryGetValue(locale, out var locChamps)
                        ? locChamps
                        : allChampions;
                    if (catalog.Count == 0) continue;

                    var attemptSlots = new ObservedSlot?[5];
                    var attemptMatched = 0;
                    for (var s = 0; s < 5; s++)
                    {
                        if (!occupied[s]) continue;
                        var text = await OcrSlotNameAsync(buffer, s, eng, ct);
                        var (champ, parsedCost) = MatchChampion(text, catalog);
                        if (champ is not null)
                        {
                            attemptSlots[s] = new ObservedSlot(s + 1, champ.Name, champ.Cost > 0 ? champ.Cost : parsedCost, false);
                            attemptMatched++;
                        }
                    }

                    if (attemptMatched > matchedCount)
                    {
                        parsedSlots = attemptSlots;
                        matchedCount = attemptMatched;
                        if (attemptMatched >= 2)
                        {
                            preferredLocale = locale;
                            break;
                        }
                    }

                    if (preferredLocale is not null && attemptMatched >= 1)
                    {
                        break;
                    }
                }

                if (matchedCount == 0 && gold is null)
                {
                    continue;
                }

                // Deduplicate against immediately preceding snapshot if >= 3 slots have the same champion name in the same positions
                if (active is not null && IsDuplicateShop(active, parsedSlots, occupied))
                {
                    if (gold.HasValue) active.Gold = gold;
                    if (level.HasValue) active.Level = level;
                    for (var s = 0; s < 5; s++)
                    {
                        if (active.Occupied[s] && !occupied[s] && active.Slots[s] is { } existing)
                        {
                            active.Occupied[s] = false;
                            active.Slots[s] = existing with { Purchased = true };
                        }
                    }
                    continue;
                }

                var nextFrame = new MutableShopFrame
                {
                    OffsetSeconds = offsetSeconds,
                    Gold = gold,
                    Level = level
                };
                for (var s = 0; s < 5; s++)
                {
                    nextFrame.Slots[s] = parsedSlots[s];
                    nextFrame.Occupied[s] = occupied[s];
                    nextFrame.Signatures[s] = sigs[s];
                }

                frames.Add(nextFrame);
                active = nextFrame;
            }

            return FinalizeFrames(frames);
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

    private static List<ObservedShopFrame> FinalizeFrames(List<MutableShopFrame> frames) =>
        frames
            .Select(f => new ObservedShopFrame(
                Math.Round(f.OffsetSeconds, 1),
                f.Gold,
                f.Level,
                f.Slots.OfType<ObservedSlot>().ToArray()))
            .ToList();

    private static bool IsDuplicateShop(MutableShopFrame prev, ObservedSlot?[] nextSlots, bool[] nextOccupied)
    {
        var sameNamePos = 0;
        var refilled = false;
        for (var s = 0; s < 5; s++)
        {
            if (!prev.Occupied[s] && nextOccupied[s])
            {
                refilled = true;
            }
            if (prev.Slots[s] is { } a && nextSlots[s] is { } b &&
                string.Equals(TftAugmentText.Normalize(a.Name), TftAugmentText.Normalize(b.Name), StringComparison.Ordinal))
            {
                sameNamePos++;
            }
        }
        return !refilled && sameNamePos >= 3;
    }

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

    private static bool IsShopBarLikelyOpen(byte[] frame)
    {
        // Check the 4 narrow dark vertical dividers between the 5 shop cards (y=55..140)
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

        // Also check dark gold header backdrop strip (x=630..780, y=4..12)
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
        return topCount > 0 && (double)topSum / topCount < 75.0;
    }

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

    private static Task<string> OcrSlotNameAsync(byte[] frame, int slotIndex, OcrEngine engine, CancellationToken ct)
    {
        var x = FirstSlotX + slotIndex * SlotStride + NameOffsetX;
        return OcrCropUpscaled2xAsync(frame, x, NameY, NameW, NameH, engine, ct);
    }

    private static async Task<string> OcrCropUpscaled2xAsync(
        byte[] frame,
        int rx,
        int ry,
        int rw,
        int rh,
        OcrEngine engine,
        CancellationToken ct)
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
        string ocrText,
        IReadOnlyList<TftChampionInfo> catalog)
    {
        if (string.IsNullOrWhiteSpace(ocrText) || catalog.Count == 0)
        {
            return (null, 0);
        }

        var parsedCost = 0;
        var cleaned = ocrText.Trim();
        var costMatch = TrailingCostRegex.Match(cleaned);
        if (costMatch.Success && int.TryParse(costMatch.Groups[1].Value, out var c))
        {
            parsedCost = c;
            cleaned = cleaned[..costMatch.Index].Trim();
        }

        var norm = TftAugmentText.Normalize(cleaned);
        if (norm.Length == 0)
        {
            return (null, parsedCost);
        }

        // 1. Exact normalized match (prefer matching cost when parsedCost > 0)
        TftChampionInfo? exactFallback = null;
        foreach (var champ in catalog)
        {
            var cn = TftAugmentText.Normalize(champ.Name);
            if (cn == norm)
            {
                if (parsedCost == 0 || champ.Cost == parsedCost) return (champ, parsedCost);
                exactFallback ??= champ;
            }
        }
        if (exactFallback is not null) return (exactFallback, parsedCost);

        // 2. Fuzzy similarity / containment match
        TftChampionInfo? best = null;
        var bestScore = 0.0;
        foreach (var champ in catalog)
        {
            var cn = TftAugmentText.Normalize(champ.Name);
            if (cn.Length == 0) continue;

            double score;
            if (norm.Contains(cn, StringComparison.Ordinal) || cn.Contains(norm, StringComparison.Ordinal))
            {
                var shorter = Math.Min(norm.Length, cn.Length);
                var longer = Math.Max(norm.Length, cn.Length);
                if (shorter < 2 && longer > 2) continue;
                score = 0.72 + 0.25 * ((double)shorter / longer);
            }
            else
            {
                var dist = Levenshtein(norm, cn);
                var maxLen = Math.Max(norm.Length, cn.Length);
                score = 1.0 - (double)dist / maxLen;
            }

            if (parsedCost > 0 && champ.Cost == parsedCost)
            {
                score += 0.06;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = champ;
            }
        }

        return bestScore >= 0.62 ? (best, parsedCost) : (null, parsedCost);
    }

    internal static IReadOnlyList<TftShopRound> BuildShopRounds(
        IReadOnlyList<ObservedShopFrame> frames,
        IReadOnlyList<TimelineEvent> events,
        IReadOnlyDictionary<string, int>? championCosts = null)
    {
        var stageMarkers = events
            .Select(ev => (Event: ev, Match: StageEventRegex.Match(ev.Label ?? string.Empty)))
            .Where(x => x.Match.Success)
            .Select(x => (Stage: x.Match.Groups[1].Value, Offset: x.Event.OffsetSeconds))
            .OrderBy(x => x.Offset)
            .GroupBy(x => x.Stage, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(x => x.Offset)
            .ToList();

        var starEvents = events
            .Select(ev => (Event: ev, Match: StarEventRegex.Match((ev.Label ?? string.Empty).Trim())))
            .Where(x => x.Match.Success)
            .Select(x => (
                StarLevel: x.Match.Groups[1].Value.StartsWith("三", StringComparison.Ordinal) ? 3 : 2,
                UnitName: x.Match.Groups[2].Success ? x.Match.Groups[2].Value.Trim() : string.Empty,
                Offset: x.Event.OffsetSeconds))
            .OrderBy(x => x.Offset)
            .ToList();

        // Build round buckets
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
                for (var i = 0; i < buckets.Count; i++)
                {
                    if (frame.OffsetSeconds >= buckets[i].StartOffset - 2.0)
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

        // Track cumulative purchases across the match for 2-star / 3-star hit detection
        var purchaseCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rounds = new List<TftShopRound>();

        foreach (var bucket in buckets)
        {
            var roundStarHits = new List<TftStarHit>();

            // Attribute live/event star upgrades that occurred inside this round
            foreach (var se in starEvents)
            {
                if (se.Offset >= bucket.StartOffset - 1.0 && se.Offset < bucket.EndOffset)
                {
                    var cost = 0;
                    if (!string.IsNullOrWhiteSpace(se.UnitName) && championCosts is not null)
                    {
                        championCosts.TryGetValue(TftAugmentText.Normalize(se.UnitName), out cost);
                    }
                    roundStarHits.Add(new TftStarHit(
                        string.IsNullOrWhiteSpace(se.UnitName) ? (se.StarLevel == 3 ? "三星英雄" : "二星英雄") : se.UnitName,
                        se.StarLevel,
                        cost,
                        Math.Round(se.Offset, 1),
                        "event"));
                }
            }

            if (bucket.Frames.Count == 0 && roundStarHits.Count == 0)
            {
                continue;
            }

            var snapshots = new List<TftShopSnapshot>();
            var rollCount = 0;
            var rollGoldSpent = 0;
            var boughtGoldTotal = 0;
            int? startGold = null;
            int? endGold = null;
            int? roundLevel = null;

            for (var i = 0; i < bucket.Frames.Count; i++)
            {
                var frame = bucket.Frames[i];
                if (frame.Gold.HasValue)
                {
                    startGold ??= frame.Gold;
                    endGold = frame.Gold;
                }
                if (frame.Level.HasValue)
                {
                    roundLevel = frame.Level;
                }

                var isFreeRoll = false;
                if (i > 0)
                {
                    rollCount++;
                    var prevFrame = bucket.Frames[i - 1];
                    var prevBoughtCost = prevFrame.Slots.Where(s => s.Purchased).Sum(s => Math.Max(0, s.Cost));
                    if (prevFrame.Gold.HasValue && frame.Gold.HasValue)
                    {
                        var goldDrop = prevFrame.Gold.Value - frame.Gold.Value;
                        var rerollDelta = goldDrop - prevBoughtCost;
                        if (rerollDelta <= 0)
                        {
                            isFreeRoll = true;
                        }
                        else if (rerollDelta is >= 1 and <= 2)
                        {
                            rollGoldSpent += rerollDelta;
                        }
                        else
                        {
                            rollGoldSpent += 2;
                        }
                    }
                    else
                    {
                        rollGoldSpent += 2;
                    }
                }

                // Count purchased cards in this snapshot toward cumulative 2★ / 3★ hits
                foreach (var card in frame.Slots)
                {
                    if (!card.Purchased) continue;
                    boughtGoldTotal += Math.Max(0, card.Cost);
                    var key = TftAugmentText.Normalize(card.Name);
                    if (key.Length == 0) continue;

                    var prevCount = purchaseCounts.GetValueOrDefault(key, 0);
                    var nextCount = prevCount + 1;
                    purchaseCounts[key] = nextCount;

                    if (nextCount == 3 || nextCount == 6)
                    {
                        roundStarHits.Add(new TftStarHit(card.Name, 2, card.Cost, frame.OffsetSeconds, "shop"));
                    }
                    else if (nextCount == 9)
                    {
                        roundStarHits.Add(new TftStarHit(card.Name, 3, card.Cost, frame.OffsetSeconds, "shop"));
                    }
                }

                snapshots.Add(new TftShopSnapshot(
                    frame.OffsetSeconds,
                    frame.Gold,
                    i,
                    isFreeRoll,
                    frame.Slots.Select(s => new TftShopCard(s.Slot, s.Name, s.Cost, s.Purchased)).ToArray()));
            }

            var dedupedHits = DeduplicateStarHits(roundStarHits);
            var totalGoldSpent = startGold.HasValue && endGold.HasValue && startGold.Value > endGold.Value
                ? Math.Max(rollGoldSpent, startGold.Value - endGold.Value)
                : rollGoldSpent + boughtGoldTotal;
            var isRollDown = rollCount >= 3 || rollGoldSpent >= 6;
            var roundOffset = snapshots.Count > 0
                ? snapshots[0].OffsetSeconds
                : Math.Round(bucket.StartOffset, 1);

            rounds.Add(new TftShopRound(
                bucket.Stage,
                roundOffset,
                roundLevel,
                startGold,
                endGold,
                rollCount,
                rollGoldSpent,
                totalGoldSpent,
                isRollDown,
                snapshots,
                dedupedHits));
        }

        return rounds;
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
        foreach (var hit in hits.OrderByDescending(h => h.Source == "event" && h.UnitName is not ("二星英雄" or "三星英雄"))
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

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read <= 0) return false;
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

    private static int Levenshtein(string a, string b)
    {
        var n = a.Length;
        var m = b.Length;
        if (n == 0) return m;
        if (m == 0) return n;

        var prev = new int[m + 1];
        var curr = new int[m + 1];
        for (var j = 0; j <= m; j++) prev[j] = j;

        for (var i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }

        return prev[m];
    }
}
