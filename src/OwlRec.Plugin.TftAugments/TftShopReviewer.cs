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
    private const int CropY = 872;
    private const int CropWidth = 1260;
    private const int CropHeight = 208;
    private const int FrameBytes = CropWidth * CropHeight;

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

    private static readonly Regex TrailingCostRegex = new(
        @"([1-5])\s*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex StarEventRegex = new(
        @"^(二星升級|三星升級)(?:\s*[·•:\-：]\s*(.+))?$",
        RegexOptions.CultureInvariant);

    internal sealed record ObservedSlot(int Slot, string Name, int Cost, bool Purchased, string? ImageFile = null);

    internal sealed record ObservedShopFrame(
        double OffsetSeconds,
        int? Gold,
        int? Level,
        IReadOnlyList<ObservedSlot> Slots,
        int? XpCur = null,
        int? XpMax = null,
        bool IsXpOnlyUpdate = false);

    private sealed class MutableShopFrame
    {
        public double OffsetSeconds { get; set; }
        public int? Gold { get; set; }
        public int? Level { get; set; }
        public int? XpCur { get; set; }
        public int? XpMax { get; set; }
        public bool IsXpOnlyUpdate { get; set; }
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
        var imageLookup = BuildImageLookup(champions);
        return BuildShopRounds(observed, clip.Events ?? [], costLookup, imageLookup, clip.Metadata?.TftShopActionHints);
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
        var vf =
            $"fps={SampleRate},scale=w='trunc(iw*1080/ih/2)*2':h=1080:flags=lanczos," +
            "crop=w='min(iw,1920)':h=1080:x='(iw-ow)/2':y=0," +
            "pad=w=1920:h=1080:x='(ow-iw)/2':y=0," +
            $"crop={CropWidth}:{CropHeight}:{CropX}:{CropY},format=gray";

        var args = string.Join(" ",
            "-nostdin",
            "-hide_banner",
            "-loglevel", "error",
            "-threads", "1",
            "-i", $"\"{filePath}\"",
            "-map", "0:v:0",
            "-filter_threads", "1",
            "-vf", $"\"{vf}\"",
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
        var totalDuration = Math.Max(1.0, durationSeconds);

        if (!process.Start())
        {
            return [];
        }

        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        _ = process.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            var stdout = process.StandardOutput.BaseStream;
            var buffer = new byte[FrameBytes];
            var frameIndex = 0;
            MutableShopFrame? active = null;
            MutableShopFrame? prevActive = null;
            int? lastHudGold = null;
            int? lastHudLevel = null;
            int? lastHudXpCur = null;
            int? lastHudXpMax = null;
            double lastHudPollOffset = -10.0;
            byte[]? lastGoldXpSig = null;
            byte[][]? pendingSigs = null;
            bool[]? pendingOccupied = null;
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

                // Gentle background CPU yield so OCR/decoding never stutters a live game
                if (frameIndex % 6 == 0)
                {
                    await Task.Delay(12, ct);
                }

                var pct = (int)Math.Clamp(Math.Round(offsetSeconds / totalDuration * 100.0), 0, 99);
                if (pct >= lastReportedPct + 3)
                {
                    lastReportedPct = pct;
                    onPercent?.Invoke(pct);
                }

                if (!IsShopBarLikelyOpen(buffer))
                {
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
                        lastGoldXpSig = goldXpSig;
                        continue;
                    }

                    // Case B: Shop cards unchanged — check if Gold / Level / XP changed (e.g. Buy XP!)
                    if (refilledSlots == 0 && changedOccupied < 2)
                    {
                        pendingSigs = null;
                        pendingOccupied = null;

                        var sigChanged = lastGoldXpSig is not null && ComputeL1Diff(lastGoldXpSig, goldXpSig) >= 3.5;
                        var periodicHudPoll = offsetSeconds - lastHudPollOffset >= 3.0;
                        if (sigChanged || periodicHudPoll)
                        {
                            lastGoldXpSig = goldXpSig;
                            lastHudPollOffset = offsetSeconds;
                            var hudEngine = PickEngine(engines, preferredLocale).Engine;
                            var hudGold = await OcrGoldAsync(buffer, hudEngine, ct);
                            var hudLevel = await OcrLevelAsync(buffer, hudEngine, ct);
                            var hudXp = await OcrXpAsync(buffer, hudEngine, ct);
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
                                    IsXpOnlyUpdate = true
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
                        continue;
                    }
                }

                pendingSigs = null;
                pendingOccupied = null;

                // Stage 2: Selective OCR on confirmed new/refreshed shop frame
                var ocrEngine = PickEngine(engines, preferredLocale);
                var gold = await OcrGoldAsync(buffer, ocrEngine.Engine, ct);
                var level = await OcrLevelAsync(buffer, ocrEngine.Engine, ct);
                var xp = await OcrXpAsync(buffer, ocrEngine.Engine, ct);

                var parsedSlots = new ObservedSlot?[5];
                var matchedCount = 0;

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
                            attemptSlots[s] = new ObservedSlot(
                                s + 1,
                                champ.Name,
                                champ.Cost > 0 ? champ.Cost : parsedCost,
                                false,
                                champ.ImageFile);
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

                await Task.Delay(15, ct);

                // Require >= 2 recognized valid champions (or >= 1 when <= 2 slots occupied) to reject sell/combat overlays
                var minRequired = occupiedCount <= 2 ? 1 : 2;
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
                                IsXpOnlyUpdate = true
                            });
                            lastHudGold = nextGold;
                            lastHudLevel = nextLevel;
                            lastHudXpCur = nextXpCur;
                            lastHudXpMax = nextXpMax;
                        }
                        for (var s = 0; s < 5; s++)
                        {
                            if (active.Occupied[s] && !occupied[s] && active.Slots[s] is { } existing)
                            {
                                active.Occupied[s] = false;
                                active.Slots[s] = existing with { Purchased = true };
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
                    XpCur = xp?.Cur,
                    XpMax = xp?.Max,
                    IsXpOnlyUpdate = false
                };
                for (var s = 0; s < 5; s++)
                {
                    nextFrame.Slots[s] = parsedSlots[s];
                    nextFrame.Occupied[s] = occupied[s];
                    nextFrame.Signatures[s] = sigs[s];
                }

                frames.Add(nextFrame);
                prevActive = active;
                active = nextFrame;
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

    private static byte[] SampleGoldXpSignature(byte[] frame)
    {
        // Sample 48-byte signature densely across Level/XP (x=20..222) and Gold (x=645..765) at y=16..40
        var sig = new byte[48];
        var idx = 0;
        for (var y = 16; y <= 38; y += 7)
        {
            var row = y * CropWidth;
            for (var x = 132; x <= 218 && idx < 32; x += 12)
            {
                sig[idx++] = frame[row + x];
            }
            for (var x = 655; x <= 755 && idx < 48; x += 24)
            {
                sig[idx++] = frame[row + x];
            }
        }
        return sig;
    }

    private static List<ObservedShopFrame> FinalizeFrames(List<MutableShopFrame> frames) =>
        frames
            .Select(f => new ObservedShopFrame(
                Math.Round(f.OffsetSeconds, 1),
                f.Gold,
                f.Level,
                f.Slots.OfType<ObservedSlot>().ToArray(),
                f.XpCur,
                f.XpMax,
                f.IsXpOnlyUpdate))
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
        return !refilled && sameNamePos >= 2;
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

    private static async Task<(int Cur, int Max)?> OcrXpAsync(byte[] frame, OcrEngine engine, CancellationToken ct)
    {
        var text = await OcrCropUpscaled2xAsync(frame, XpX, XpY, XpW, XpH, engine, ct);
        if (TryParseXpCounter(text, out var parsed))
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
        IReadOnlyDictionary<string, int>? championCosts = null,
        IReadOnlyDictionary<string, string>? championImages = null,
        IReadOnlyList<TftShopActionHint>? shopActionHints = null)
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

        var purchaseCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rounds = new List<TftShopRound>();

        foreach (var bucket in buckets)
        {
            var roundStarHits = new List<TftStarHit>();

            foreach (var se in starEvents)
            {
                if (se.Offset >= bucket.StartOffset - 1.0 && se.Offset < bucket.EndOffset)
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
                        "event",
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

            var hintBuyXpCount = 0;
            var hintRerollCount = 0;
            if (shopActionHints is { Count: > 0 })
            {
                foreach (var hint in shopActionHints)
                {
                    if (hint.OffsetSeconds >= bucket.StartOffset - 1.0 && hint.OffsetSeconds < bucket.EndOffset)
                    {
                        if (string.Equals(hint.Action, "buy_xp", StringComparison.OrdinalIgnoreCase))
                        {
                            hintBuyXpCount++;
                        }
                        else if (string.Equals(hint.Action, "reroll", StringComparison.OrdinalIgnoreCase))
                        {
                            hintRerollCount++;
                        }
                    }
                }
            }

            if (bucket.Frames.Count == 0 && roundStarHits.Count == 0 && eventMaxLevel is null &&
                hintBuyXpCount == 0 && hintRerollCount == 0)
            {
                continue;
            }

            var snapshots = new List<TftShopSnapshot>();
            var rollCount = 0;
            var rollGoldSpent = 0;
            var xpBuyCount = 0;
            var boughtGoldTotal = 0;
            int? startGold = null;
            int? endGold = null;
            int? startLevel = null;
            int? endLevel = null;
            ObservedShopFrame? prevObserved = null;
            var shopSnapshotIdx = 0;

            foreach (var frame in bucket.Frames)
            {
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

                var stepRollCost = 0;
                var isFreeRoll = false;

                if (prevObserved is not null)
                {
                    var prevBoughtCost = prevObserved.IsXpOnlyUpdate
                        ? 0
                        : prevObserved.Slots.Where(s => s.Purchased).Sum(s => Math.Max(0, s.Cost));

                    // Compute XP delta from HUD XP counter if both frames have valid XP
                    var deltaXp = ComputeXpDelta(prevObserved, frame);
                    var levelIncreased = prevObserved.Level.HasValue && frame.Level.HasValue &&
                                         frame.Level.Value > prevObserved.Level.Value;

                    if (!frame.IsXpOnlyUpdate && shopSnapshotIdx > 0)
                    {
                        rollCount++;
                        if (prevObserved.Gold.HasValue && frame.Gold.HasValue)
                        {
                            var goldDrop = prevObserved.Gold.Value - frame.Gold.Value;
                            var netDelta = goldDrop - prevBoughtCost;
                            if (deltaXp >= 4)
                            {
                                var xpClicks = deltaXp / 4;
                                xpBuyCount += xpClicks;
                                var afterXp = netDelta - xpClicks * 4;
                                if (afterXp <= 0) isFreeRoll = true;
                                else stepRollCost = Math.Clamp(afterXp, 1, 2);
                            }
                            else if (netDelta <= 0)
                            {
                                isFreeRoll = true;
                            }
                            else if (netDelta is >= 1 and <= 2)
                            {
                                stepRollCost = netDelta;
                            }
                            else if (netDelta >= 6 && ((netDelta - 2) % 4 == 0 || levelIncreased))
                            {
                                // Combined 2g roll + k*4g Buy XP between frames
                                var xpClicks = (netDelta - 2) / 4;
                                xpBuyCount += xpClicks;
                                stepRollCost = 2;
                            }
                            else
                            {
                                stepRollCost = 2;
                            }
                        }
                        else
                        {
                            stepRollCost = 2;
                            if (deltaXp >= 4) xpBuyCount += deltaXp / 4;
                        }
                        rollGoldSpent += stepRollCost;
                    }
                    else
                    {
                        // XP-only HUD update (same shop cards, no reroll!)
                        var goldDrop = prevObserved.Gold.HasValue && frame.Gold.HasValue
                            ? Math.Max(0, prevObserved.Gold.Value - frame.Gold.Value - prevBoughtCost)
                            : 0;

                        if (deltaXp >= 4)
                        {
                            xpBuyCount += deltaXp / 4;
                        }
                        else if (goldDrop >= 4 && (goldDrop % 4 == 0 || levelIncreased))
                        {
                            xpBuyCount += goldDrop / 4;
                        }
                    }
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

                        if (nextCount == 3 || nextCount == 6)
                        {
                            roundStarHits.Add(new TftStarHit(card.Name, 2, card.Cost, frame.OffsetSeconds, "shop", cardImg));
                        }
                        else if (nextCount == 9)
                        {
                            roundStarHits.Add(new TftStarHit(card.Name, 3, card.Cost, frame.OffsetSeconds, "shop", cardImg));
                        }
                    }

                    snapshots.Add(new TftShopSnapshot(
                        frame.OffsetSeconds,
                        frame.Gold,
                        shopSnapshotIdx,
                        isFreeRoll,
                        frame.Slots.Select(s =>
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

                prevObserved = frame;
            }

            if (eventMaxLevel.HasValue)
            {
                endLevel = endLevel.HasValue ? Math.Max(endLevel.Value, eventMaxLevel.Value) : eventMaxLevel.Value;
                startLevel ??= eventMaxLevel.Value > 1 ? eventMaxLevel.Value - 1 : eventMaxLevel.Value;
            }

            // Reconcile live D/F & Buy XP / Reroll button action hints with OCR observations:
            // - Buy XP hints directly capture rapid F presses / clicks that OCR may miss between frames.
            // - Reroll hints capture rapid D Roll-Downs faster than 2fps frame stability.
            if (hintBuyXpCount > xpBuyCount)
            {
                xpBuyCount = hintBuyXpCount;
            }
            if (hintRerollCount > rollCount)
            {
                var extraRolls = hintRerollCount - rollCount;
                rollCount = hintRerollCount;
                rollGoldSpent += extraRolls * 2;
            }

            var xpGoldSpent = xpBuyCount * 4;
            var dedupedHits = DeduplicateStarHits(roundStarHits);
            var totalGoldSpent = startGold.HasValue && endGold.HasValue && startGold.Value > endGold.Value
                ? Math.Max(rollGoldSpent + xpGoldSpent, startGold.Value - endGold.Value)
                : rollGoldSpent + xpGoldSpent + boughtGoldTotal;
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
