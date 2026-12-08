using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

internal static class TftTraitsReviewer
{
    private const int SampleRate = 1;
    // Left-side trait text column at 1920x1080, starting past the hex icons (x=76..301, y=215..835).
    // Skipping the hex icon strip + splitting into 2 horizontal tiles with 3x upscale & dark padding
    // prevents Windows zh-Hant OCR from switching to vertical column reading mode.
    private const int CropX = 76;
    private const int CropY = 215;
    private const int CropWidth = 225;
    private const int CropHeight = 620;
    private const int FrameBytes = CropWidth * CropHeight;
    private const int TileScale = 3;
    private const int TilePad = 36;
    // Count pill digits sit at 1080p x=111..132 -> relative to CropX=76: x=35..56
    private const int PillRelX = 35;
    private const int PillWidth = 22;
    private const int PillHeight = 40;

    private static readonly Regex CountAndNameRegex = new(
        @"(?<!\d)(\d{1,2})\s+([\p{L}\p{N}''\-\s]{2,24})",
        RegexOptions.CultureInvariant);

    private static readonly Regex NameAndCountRegex = new(
        @"([\p{L}\p{N}''\-]{2,20})\s+(\d{1,2})\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex FractionCountRegex = new(
        @"(?<!\d)(\d{1,2})\s*/\s*(\d{1,2})(?!\s*/)(?!\d)",
        RegexOptions.CultureInvariant);

    private static readonly Regex StandaloneCountRegex = new(
        @"(?<!\d)(\d{1,2})(?!\d)",
        RegexOptions.CultureInvariant);

    private static readonly Regex EmblemKeywordRegex = new(
        @"徽章|紋章|纹章|之徽|之冕|轉職|转职|\b(?:Emblem|Crest|Crown)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal sealed record LeftBarTraitObservation(string TraitName, int Count, double OffsetSeconds);

    internal static async Task<(List<LeftBarTraitObservation> Observations, double EndAnchor)> ScanFinalLeftBarAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftTraitCatalogItem> traits,
        CancellationToken ct)
    {
        var endAnchor = ResolveFinalBoardAnchor(clip);
        if (traits.Count == 0 || string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath) || endAnchor < 8.0)
        {
            return ([], endAnchor);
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
            return ([], endAnchor);
        }

        var leftBarObs = await ScanFinalLeftTraitBarAsync(
            clip.FilePath,
            ffmpegPath,
            Math.Max(0, endAnchor - 75.0),
            Math.Max(3.0, endAnchor - 1.5),
            engines,
            traits,
            ct);
        return (leftBarObs, endAnchor);
    }

    internal static async Task<IReadOnlyList<TftFinalTrait>> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits,
        IReadOnlyList<TftAugmentRound> augmentRounds,
        IReadOnlyList<TftShopRound> shopRounds,
        CancellationToken ct)
    {
        if (traits.Count == 0)
        {
            return [];
        }

        var (leftBarObs, endAnchor) = await ScanFinalLeftBarAsync(clip, ffmpegPath, traits, ct);
        return CombineFinalTraits(leftBarObs, augmentRounds, shopRounds, champions, traits, endAnchor);
    }

    private static double ResolveFinalBoardAnchor(ClipRecord clip)
    {
        var missionEnd = clip.Events?
            .Where(e => e.EventType == TimelineEventType.MissionEnd && e.OffsetSeconds > 15.0)
            .OrderByDescending(e => e.OffsetSeconds)
            .FirstOrDefault();

        if (missionEnd is not null)
        {
            return Math.Min(clip.DurationSeconds, missionEnd.OffsetSeconds);
        }

        return Math.Max(0, clip.DurationSeconds);
    }

    private static async Task<List<LeftBarTraitObservation>> ScanFinalLeftTraitBarAsync(
        string filePath,
        string ffmpegPath,
        double startSeconds,
        double endSeconds,
        (string Locale, OcrEngine Engine)[] engines,
        IReadOnlyList<TftTraitCatalogItem> traits,
        CancellationToken ct)
    {
        if (endSeconds <= startSeconds + 1.0) return [];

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
            "-ss", startSeconds.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", $"\"{filePath}\"",
            "-t", (endSeconds - startSeconds).ToString("0.###", CultureInfo.InvariantCulture),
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

        if (!process.Start()) return [];
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        _ = process.StandardError.ReadToEndAsync(CancellationToken.None);

        var frameBuckets = new List<List<LeftBarTraitObservation>>();
        try
        {
            var stdout = process.StandardOutput.BaseStream;
            var buffer = new byte[FrameBytes];
            var frameIndex = 0;
            var ocrRuns = 0;

            while (!ct.IsCancellationRequested)
            {
                var read = await ReadExactAsync(stdout, buffer, ct);
                if (!read) break;

                var offset = startSeconds + frameIndex / (double)SampleRate;
                frameIndex++;

                // Sample every 6 seconds across the final 75s (~12 frames max) so lingering on victory/defeat overlays still finds the final board
                if (frameIndex % 6 != 1) continue;
                if (++ocrRuns > 12) break;

                await Task.Delay(15, ct);

                var bestFrameObs = new List<LeftBarTraitObservation>();
                var digitEngine = engines.FirstOrDefault(e => e.Locale == "en_US").Engine ?? engines[0].Engine;
                foreach (var (locale, engine) in engines)
                {
                    var localeTraits = traits.Where(t => string.Equals(t.Locale, locale, StringComparison.OrdinalIgnoreCase)).ToArray();
                    var pool = localeTraits.Length > 0 ? localeTraits : traits;

                    var parsed = await ScanFrameLeftBar2TilesAsync(buffer, engine, digitEngine, pool, offset, enhanceContrast: false, ct);
                    if (parsed.Count < 3)
                    {
                        var boostedParsed = await ScanFrameLeftBar2TilesAsync(buffer, engine, digitEngine, pool, offset, enhanceContrast: true, ct);
                        if (boostedParsed.Count > parsed.Count)
                        {
                            parsed = boostedParsed;
                        }
                    }

                    if (parsed.Count > bestFrameObs.Count)
                    {
                        bestFrameObs = parsed;
                        if (parsed.Count >= 4) break;
                    }
                }

                if (bestFrameObs.Count > 0)
                {
                    frameBuckets.Add(bestFrameObs);
                }
            }

            // Keep only the latest up to 3 frames that actually contained trait detections so earlier rounds don't mix into the final board
            var tailStart = Math.Max(0, frameBuckets.Count - 3);
            var observations = new List<LeftBarTraitObservation>();
            for (var b = tailStart; b < frameBuckets.Count; b++)
            {
                observations.AddRange(frameBuckets[b]);
            }
            return observations;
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

    internal static List<LeftBarTraitObservation> ParseLeftBarOcrText(
        string ocrText,
        IReadOnlyList<TftTraitCatalogItem> traits,
        double offsetSeconds)
    {
        var results = new List<LeftBarTraitObservation>();
        var lines = ocrText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var matched = MatchTrait(line, traits);
            if (matched is null) continue;

            var count = TryExtractExplicitCountNearLine(lines, i, matched.Name)
                ?? InferFallbackCountFromNeighborLine(lines, i, matched);
            if (count is >= 1 and <= 15)
            {
                results.Add(new LeftBarTraitObservation(matched.Name, count, Math.Round(offsetSeconds, 1)));
            }
        }

        return results;
    }

    private static int? TryExtractExplicitCountNearLine(string[] lines, int index, string matchedTraitName)
    {
        var line = lines[index];

        // Remove the matched trait name from the line first so digit-prefixed traits (e.g. "8位元", "8-bit")
        // don't accidentally contribute their own name's digit as the unit count.
        var remainder = line;
        if (!string.IsNullOrWhiteSpace(matchedTraitName))
        {
            var idx = remainder.IndexOf(matchedTraitName, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                remainder = string.Concat(remainder.AsSpan(0, idx), " ", remainder.AsSpan(idx + matchedTraitName.Length)).Trim();
            }
            else
            {
                // Handle Windows zh-Hant OCR spacing between CJK characters (e.g. "2 要 不 要 來 首 安 可 曲")
                var compactLine = Regex.Replace(line, @"(?<=[\p{IsCJKUnifiedIdeographs}])\s+(?=[\p{IsCJKUnifiedIdeographs}])", string.Empty);
                var cIdx = compactLine.IndexOf(matchedTraitName, StringComparison.OrdinalIgnoreCase);
                if (cIdx >= 0)
                {
                    remainder = string.Concat(compactLine.AsSpan(0, cIdx), " ", compactLine.AsSpan(cIdx + matchedTraitName.Length)).Trim();
                }
            }
        }

        // Match inactive trait fraction format like "主唱 1/2" (excluding multi-slash breakpoint lists like "2/4/6")
        if (remainder.Count(c => c == '/') == 1)
        {
            var mf = FractionCountRegex.Match(remainder);
            if (mf.Success && int.TryParse(mf.Groups[1].Value, out var cf) && cf is >= 1 and <= 15)
            {
                return cf;
            }
        }

        var m1 = CountAndNameRegex.Match(line);
        if (m1.Success && int.TryParse(m1.Groups[1].Value, out var c1) && c1 is >= 1 and <= 15 &&
            !matchedTraitName.StartsWith(m1.Groups[1].Value, StringComparison.Ordinal))
        {
            return c1;
        }

        var m2 = NameAndCountRegex.Match(line);
        if (m2.Success && int.TryParse(m2.Groups[2].Value, out var c2) && c2 is >= 1 and <= 15)
        {
            return c2;
        }

        // Handle CJK digit-glued OCR lines like "3爵士樂", "4心鋼之聲", or "爵士樂3"
        if (!string.IsNullOrWhiteSpace(remainder) && !remainder.Contains('/') && !remainder.Contains('>'))
        {
            var mRem = StandaloneCountRegex.Match(remainder);
            if (mRem.Success && int.TryParse(mRem.Groups[1].Value, out var cRem) && cRem is >= 1 and <= 15)
            {
                return cRem;
            }
        }

        if (index > 0)
        {
            var prev = lines[index - 1].Trim();
            if (int.TryParse(prev, out var cp) && cp is >= 1 and <= 15)
            {
                return cp;
            }
            if (prev.Count(c => c == '/') == 1)
            {
                var prevFrac = FractionCountRegex.Match(prev);
                if (prevFrac.Success && prevFrac.Value.Trim().Length == prev.Length &&
                    int.TryParse(prevFrac.Groups[1].Value, out var cpf) && cpf is >= 1 and <= 15)
                {
                    return cpf;
                }
            }
        }

        if (index + 1 < lines.Length)
        {
            var next = lines[index + 1].Trim();
            if (next.Count(c => c == '/') == 1)
            {
                var nextFrac = FractionCountRegex.Match(next);
                if (nextFrac.Success && nextFrac.Value.Trim().Length == next.Length &&
                    int.TryParse(nextFrac.Groups[1].Value, out var cnf) && cnf is >= 1 and <= 15)
                {
                    return cnf;
                }
            }
        }

        return null;
    }

    private static int InferFallbackCountFromNeighborLine(string[] lines, int index, TftTraitCatalogItem trait)
    {
        // Active traits display a breakpoint track like "2 > 4 > 6" on the line right below the name;
        // if the pill OCR missed, floor to the first breakpoint so active traits aren't misread as inactive "1".
        if (index + 1 < lines.Length)
        {
            var next = lines[index + 1];
            if (next.Contains('>') || next.Contains('›') || next.Contains('»'))
            {
                var minBp = trait.Breakpoints?.OrderBy(b => b.MinUnits).FirstOrDefault()?.MinUnits;
                if (minBp is >= 1 and <= 15)
                {
                    return minBp.Value;
                }
            }
        }
        return 1;
    }

    private static async Task<List<LeftBarTraitObservation>> ScanFrameLeftBar2TilesAsync(
        byte[] frame,
        OcrEngine textEngine,
        OcrEngine digitEngine,
        IReadOnlyList<TftTraitCatalogItem> traits,
        double offsetSeconds,
        bool enhanceContrast,
        CancellationToken ct)
    {
        (int SrcY, int SrcH)[] tiles =
        [
            (0, 315),
            (300, CropHeight - 300)
        ];

        var byTraitApi = new Dictionary<string, LeftBarTraitObservation>(StringComparer.OrdinalIgnoreCase);

        foreach (var (srcY, srcH) in tiles)
        {
            var ocrResult = await OcrTile3xPaddedAsync(frame, 0, srcY, CropWidth, srcH, TileScale, TilePad, textEngine, enhanceContrast, ct);
            if (ocrResult?.Lines is not { Count: > 0 }) continue;

            var lineInfos = new List<(string Text, double RawTopY, double RawBottomY)>(ocrResult.Lines.Count);
            foreach (var l in ocrResult.Lines)
            {
                var text = l.Text?.Trim();
                if (string.IsNullOrWhiteSpace(text)) continue;

                double minY = double.MaxValue;
                double maxY = 0;
                foreach (var w in l.Words)
                {
                    if (w.BoundingRect.Y < minY) minY = w.BoundingRect.Y;
                    var b = w.BoundingRect.Y + w.BoundingRect.Height;
                    if (b > maxY) maxY = b;
                }
                if (minY == double.MaxValue)
                {
                    minY = TilePad;
                    maxY = TilePad + 24;
                }

                var rawTop = srcY + (minY - TilePad) / TileScale;
                var rawBottom = srcY + (maxY - TilePad) / TileScale;
                lineInfos.Add((text, rawTop, rawBottom));
            }

            // Sort top-to-bottom so neighbor-line checks (fraction / breakpoint track) are accurate
            lineInfos.Sort((a, b) => a.RawTopY.CompareTo(b.RawTopY));
            var texts = lineInfos.Select(x => x.Text).ToArray();

            for (var i = 0; i < lineInfos.Count; i++)
            {
                var matched = MatchTrait(texts[i], traits);
                if (matched is null) continue;

                // 1. Check explicit count on same/neighbor lines (e.g. "2 要不要來首安可曲" or "1 / 2")
                var explicitCount = TryExtractExplicitCountNearLine(texts, i, matched.Name);

                // 2. If not explicitly on the line, OCR the dark rounded count pill directly to the left of this trait
                int? pillCount = null;
                if (!explicitCount.HasValue)
                {
                    var pillY = (int)Math.Round(lineInfos[i].RawTopY - 4);
                    pillCount = await TryReadCountPillAsync(frame, pillY, digitEngine, ct);
                }

                var count = explicitCount ?? pillCount ?? InferFallbackCountFromNeighborLine(texts, i, matched);
                if (count is < 1 or > 15) continue;

                // Deduplicate across the 15px tile overlap, preferring higher/non-fallback count
                if (!byTraitApi.TryGetValue(matched.ApiName, out var existing) || count > existing.Count)
                {
                    byTraitApi[matched.ApiName] = new LeftBarTraitObservation(
                        matched.Name,
                        count,
                        Math.Round(offsetSeconds, 1));
                }
            }
        }

        return byTraitApi.Values.ToList();
    }

    private static async Task<int?> TryReadCountPillAsync(
        byte[] frame,
        int rawTopY,
        OcrEngine digitEngine,
        CancellationToken ct)
    {
        var y0 = Math.Clamp(rawTopY, 0, Math.Max(0, CropHeight - PillHeight));
        var y1 = Math.Min(CropHeight - 1, y0 + PillHeight - 1);
        var x0 = Math.Clamp(PillRelX, 0, Math.Max(0, CropWidth - PillWidth));
        var x1 = Math.Min(CropWidth - 1, x0 + PillWidth - 1);

        // Locate tight bounding box of bright white digit pixels inside the count pill
        var minX = int.MaxValue;
        var maxX = -1;
        var minY = int.MaxValue;
        var maxY = -1;
        var brightPixels = 0;

        for (var ry = y0; ry <= y1; ry++)
        {
            var row = ry * CropWidth;
            for (var rx = x0; rx <= x1; rx++)
            {
                if (frame[row + rx] >= 145)
                {
                    brightPixels++;
                    if (rx < minX) minX = rx;
                    if (rx > maxX) maxX = rx;
                    if (ry < minY) minY = ry;
                    if (ry > maxY) maxY = ry;
                }
            }
        }

        if (brightPixels < 6 || maxX < minX || maxY < minY) return null;

        var rawGlyphW = maxX - minX + 1;
        var rawGlyphH = maxY - minY + 1;
        if (rawGlyphH < 7 || rawGlyphH > 24 || rawGlyphW > 20) return null;

        // Crop tight bbox + 2px margin, invert to black-on-white, and repeat 4x horizontally.
        // Windows OcrEngine refuses single isolated digits (""), but recognizes "4444" / "2222" / "10 10 10 10" reliably.
        var bx = Math.Max(0, minX - 2);
        var by = Math.Max(0, minY - 2);
        var bw = Math.Min(CropWidth - bx, rawGlyphW + 4);
        var bh = Math.Min(CropHeight - by, rawGlyphH + 4);

        const int scale = 3;
        const int pad = 24;
        const int gap = 6;
        const int reps = 4;

        var cellW = bw * scale;
        var outW = pad * 2 + reps * cellW + (reps - 1) * gap;
        var outH = pad * 2 + bh * scale;
        var canvas = new byte[outW * outH];
        Array.Fill(canvas, (byte)255); // pure white background for black-on-white digit recognition

        for (var ry = 0; ry < bh; ry++)
        {
            var srcRow = (by + ry) * CropWidth + bx;
            var dstY0 = pad + ry * scale;
            for (var rx = 0; rx < bw; rx++)
            {
                var lum = frame[srcRow + rx];
                var v = lum <= 115 ? (byte)0 : (byte)Math.Min(255, (lum - 115) * 255 / 110);
                var inv = (byte)(255 - v);
                for (var r = 0; r < reps; r++)
                {
                    var dstX0 = pad + r * (cellW + gap) + rx * scale;
                    for (var sy = 0; sy < scale; sy++)
                    {
                        var rowOff = (dstY0 + sy) * outW + dstX0;
                        for (var sx = 0; sx < scale; sx++)
                        {
                            canvas[rowOff + sx] = inv;
                        }
                    }
                }
            }
        }

        var buffer = CryptographicBuffer.CreateFromByteArray(canvas);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Gray8, outW, outH);
        var res = await digitEngine.RecognizeAsync(bitmap).AsTask(ct);
        var decoded = DecodeRepeatedPillDigits(res?.Text, rawGlyphW);
        if (decoded.HasValue) return decoded.Value;

        // A very narrow vertical stroke (<= 4px wide, >= 9px tall) inside the active pill is unambiguously the digit '1'
        if (rawGlyphW <= 4 && rawGlyphH >= 9) return 1;

        return null;
    }

    internal static int? DecodeRepeatedPillDigits(string? rawText, int rawGlyphWidth)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return null;

        var cleaned = rawText
            .Replace("l", "1", StringComparison.Ordinal)
            .Replace("I", "1", StringComparison.Ordinal)
            .Replace("|", "1", StringComparison.Ordinal)
            .Replace("O", "0", StringComparison.Ordinal)
            .Replace("o", "0", StringComparison.Ordinal)
            .Replace("S", "5", StringComparison.Ordinal)
            .Replace("Z", "2", StringComparison.Ordinal);

        var digitsOnly = new string(cleaned.Where(char.IsDigit).ToArray());
        if (digitsOnly.Length == 0) return null;

        // Two-digit count (10..15) is wider than a single digit (>= 10px at 1080p)
        if (rawGlyphWidth >= 10 && digitsOnly.Length >= 4)
        {
            var twoDigitCounts = new Dictionary<int, int>();
            for (var i = 0; i + 1 < digitsOnly.Length; i += 2)
            {
                if (int.TryParse(digitsOnly.AsSpan(i, 2), out var v2) && v2 is >= 10 and <= 15)
                {
                    twoDigitCounts[v2] = twoDigitCounts.GetValueOrDefault(v2, 0) + 1;
                }
            }
            if (twoDigitCounts.Count > 0)
            {
                var top2 = twoDigitCounts.OrderByDescending(kv => kv.Value).First();
                if (top2.Value >= 2) return top2.Key;
            }
        }

        // Single-digit count (1..9): majority vote across the 4 repeated glyphs (e.g. "44 4 4" -> 4, "2222" -> 2)
        var singleDigitCounts = new Dictionary<int, int>();
        foreach (var ch in digitsOnly)
        {
            var d = ch - '0';
            if (d is >= 1 and <= 9)
            {
                singleDigitCounts[d] = singleDigitCounts.GetValueOrDefault(d, 0) + 1;
            }
        }
        if (singleDigitCounts.Count > 0)
        {
            var top1 = singleDigitCounts.OrderByDescending(kv => kv.Value).First();
            if (top1.Value >= 2 || digitsOnly.Length == 1) return top1.Key;
        }

        return null;
    }

    /// <summary>
    /// Combines left-side trait bar OCR observations with deterministic CommunityDragon
    /// mathematical deduction (distinct late-game champions + emblem augments) so collapsed
    /// traits past the left bar's vertical height limit are still captured accurately.
    /// </summary>
    internal static IReadOnlyList<TftFinalTrait> CombineFinalTraits(
        IReadOnlyList<LeftBarTraitObservation> leftBarObservations,
        IReadOnlyList<TftAugmentRound> augmentRounds,
        IReadOnlyList<TftShopRound> shopRounds,
        IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits,
        double fallbackOffsetSeconds)
    {
        if (traits.Count == 0) return [];

        // Index traits by normalized Name and ApiName (preferring first locale or zh_TW if present)
        var traitByApi = new Dictionary<string, TftTraitCatalogItem>(StringComparer.OrdinalIgnoreCase);
        var traitByNormName = new Dictionary<string, TftTraitCatalogItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in traits)
        {
            if (!traitByApi.ContainsKey(t.ApiName))
            {
                traitByApi[t.ApiName] = t;
            }
            var norm = TftAugmentText.Normalize(t.Name);
            if (norm.Length > 0 && !traitByNormName.ContainsKey(norm))
            {
                traitByNormName[norm] = t;
            }
            if (t.Aliases is not null)
            {
                foreach (var alias in t.Aliases)
                {
                    var an = TftAugmentText.Normalize(alias);
                    if (an.Length > 0 && !traitByNormName.ContainsKey(an))
                    {
                        traitByNormName[an] = t;
                    }
                }
            }
        }

        TftTraitCatalogItem? ResolveTrait(string nameOrApi)
        {
            if (string.IsNullOrWhiteSpace(nameOrApi)) return null;
            if (traitByApi.TryGetValue(nameOrApi.Trim(), out var byApi)) return byApi;
            var norm = TftAugmentText.Normalize(nameOrApi);
            if (norm.Length > 0 && traitByNormName.TryGetValue(norm, out var byName)) return byName;
            return MatchTrait(nameOrApi, traits);
        }

        // Layer A: Aggregate Left-Bar OCR observations (mode / max count across sampled frames)
        var leftBarByApi = new Dictionary<string, (TftTraitCatalogItem Trait, int Count, double Offset)>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in leftBarObservations.GroupBy(o => ResolveTrait(o.TraitName)?.ApiName, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(group.Key) || !traitByApi.TryGetValue(group.Key, out var trait)) continue;
            // Pick most frequent count (tie-break by higher count)
            var bestCount = group
                .GroupBy(x => x.Count)
                .OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.Key)
                .First().Key;
            var bestOffset = group.Max(x => x.OffsetSeconds);
            leftBarByApi[trait.ApiName] = (trait, bestCount, bestOffset);
        }

        // Layer B: Deterministic Mathematical Deduction (champion->traits + emblem augments)
        var champLookup = new Dictionary<string, TftChampionInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in champions)
        {
            if (c.Traits is not { Count: > 0 }) continue;
            var key = TftAugmentText.Normalize(c.Name);
            if (key.Length > 0 && !champLookup.ContainsKey(key))
            {
                champLookup[key] = c;
            }
            var idKey = TftAugmentText.Normalize(c.Id);
            if (idKey.Length > 0 && !champLookup.ContainsKey(idKey))
            {
                champLookup[idKey] = c;
            }
        }

        // Collect distinct late-game champions (2★/3★ hits + champions bought in the second half of the match)
        var distinctUnits = new Dictionary<string, TftChampionInfo>(StringComparer.OrdinalIgnoreCase);
        var lateStartIdx = shopRounds.Count > 4 ? shopRounds.Count / 2 : 0;
        for (var i = 0; i < shopRounds.Count; i++)
        {
            var r = shopRounds[i];
            foreach (var hit in r.StarHits)
            {
                var norm = TftAugmentText.Normalize(hit.UnitName);
                if (champLookup.TryGetValue(norm, out var champ))
                {
                    distinctUnits[champ.Id] = champ;
                }
            }
            if (i >= lateStartIdx)
            {
                foreach (var snap in r.Snapshots)
                {
                    foreach (var card in snap.Cards)
                    {
                        if (!card.Purchased) continue;
                        var norm = TftAugmentText.Normalize(card.Name);
                        if (champLookup.TryGetValue(norm, out var champ))
                        {
                            distinctUnits[champ.Id] = champ;
                        }
                    }
                }
            }
        }

        var deducedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var champ in distinctUnits.Values)
        {
            if (champ.Traits is null) continue;
            foreach (var rawTrait in champ.Traits)
            {
                var t = ResolveTrait(rawTrait);
                if (t is null) continue;
                deducedCounts[t.ApiName] = deducedCounts.GetValueOrDefault(t.ApiName, 0) + 1;
            }
        }

        // Add +1 for any selected Emblem / Crest / Crown augment matching a trait name
        foreach (var augRound in augmentRounds)
        {
            var sel = augRound.Selected;
            if (sel is null) continue;
            var isEmblem = string.Equals(sel.Category, "emblem", StringComparison.OrdinalIgnoreCase) ||
                           EmblemKeywordRegex.IsMatch(sel.Name) ||
                           (!string.IsNullOrWhiteSpace(sel.Description) && EmblemKeywordRegex.IsMatch(sel.Description));
            if (!isEmblem) continue;

            var matchedTrait = MatchTraitInAugmentText(sel.Name, traits)
                ?? (!string.IsNullOrWhiteSpace(sel.Description) ? MatchTraitInAugmentText(sel.Description, traits) : null);
            if (matchedTrait is not null)
            {
                deducedCounts[matchedTrait.ApiName] = deducedCounts.GetValueOrDefault(matchedTrait.ApiName, 0) + 1;
            }
        }

        // Merge Layer A (Left Bar) + Layer B (Deduced)
        var allApis = new HashSet<string>(leftBarByApi.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var api in deducedCounts.Keys) allApis.Add(api);

        var finalList = new List<TftFinalTrait>();
        foreach (var api in allApis)
        {
            if (!traitByApi.TryGetValue(api, out var trait)) continue;

            var inLeft = leftBarByApi.TryGetValue(api, out var leftInfo);
            var inDeduced = deducedCounts.TryGetValue(api, out var deducedCount);

            int count;
            string source;
            double offset;

            if (inLeft && inDeduced)
            {
                // Left bar shows the exact active HUD count (already includes emblems/headliners/tactician crowns)
                count = Math.Max(leftInfo.Count, deducedCount);
                source = "both";
                offset = leftInfo.Offset;
            }
            else if (inLeft)
            {
                count = leftInfo.Count;
                source = "left_bar";
                offset = leftInfo.Offset;
            }
            else
            {
                count = deducedCount;
                source = "deduced";
                offset = Math.Round(fallbackOffsetSeconds, 1);
            }

            var (style, nextBp) = EvaluateBreakpoint(trait, count);

            // For deduced-only traits when left bar also had data, include active traits (style > 0) or count >= 2
            if (!inLeft && leftBarByApi.Count > 0 && style == 0 && count < 2)
            {
                continue;
            }

            finalList.Add(new TftFinalTrait(
                trait.ApiName,
                trait.Name,
                count,
                style,
                nextBp,
                offset,
                source,
                trait.IconFile));
        }

        return finalList
            .OrderByDescending(t => t.ActiveStyle)
            .ThenByDescending(t => t.Count)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();
    }

    internal static (int ActiveStyle, int? NextBreakpoint) EvaluateBreakpoint(TftTraitCatalogItem trait, int count)
    {
        var bps = trait.Breakpoints;
        if (bps is null || bps.Count == 0) return (count >= 2 ? 1 : 0, null);

        var activeStyle = 0;
        int? nextBp = null;
        foreach (var bp in bps.OrderBy(b => b.MinUnits))
        {
            if (count >= bp.MinUnits)
            {
                activeStyle = Math.Max(1, bp.Style);
            }
            else
            {
                nextBp ??= bp.MinUnits;
            }
        }
        return (activeStyle, nextBp);
    }

    private static TftTraitCatalogItem? MatchTraitInAugmentText(string text, IReadOnlyList<TftTraitCatalogItem> traits)
    {
        var norm = TftAugmentText.Normalize(text);
        if (norm.Length < 2) return null;

        TftTraitCatalogItem? best = null;
        var bestLen = 0;
        foreach (var t in traits)
        {
            foreach (var candidate in EnumerateTraitNames(t))
            {
                var tn = TftAugmentText.Normalize(candidate);
                if (tn.Length < 2) continue;
                if (norm.Contains(tn, StringComparison.Ordinal) && tn.Length > bestLen)
                {
                    bestLen = tn.Length;
                    best = t;
                }
            }
        }
        return best;
    }

    internal static TftTraitCatalogItem? MatchTrait(string text, IReadOnlyList<TftTraitCatalogItem> traits)
    {
        var norm = TftAugmentText.Normalize(Regex.Replace(text, @"\d+", " "));
        if (norm.Length < 2) return null;

        foreach (var t in traits)
        {
            foreach (var candidate in EnumerateTraitNames(t))
            {
                if (TftAugmentText.Normalize(candidate) == norm) return t;
            }
        }

        TftTraitCatalogItem? best = null;
        var bestScore = 0.0;
        foreach (var t in traits)
        {
            foreach (var candidate in EnumerateTraitNames(t))
            {
                var tn = TftAugmentText.Normalize(candidate);
                if (tn.Length < 2) continue;

                double score;
                if (norm.Contains(tn, StringComparison.Ordinal) || tn.Contains(norm, StringComparison.Ordinal))
                {
                    var shorter = Math.Min(norm.Length, tn.Length);
                    var longer = Math.Max(norm.Length, tn.Length);
                    if (shorter < 2) continue;
                    score = 0.72 + 0.25 * ((double)shorter / longer);
                }
                else
                {
                    var dist = Levenshtein(norm, tn);
                    var maxLen = Math.Max(norm.Length, tn.Length);
                    score = 1.0 - (double)dist / maxLen;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = t;
                }
            }
        }

        return bestScore >= 0.68 ? best : null;
    }

    private static IEnumerable<string> EnumerateTraitNames(TftTraitCatalogItem trait)
    {
        if (!string.IsNullOrWhiteSpace(trait.Name)) yield return trait.Name;
        if (trait.Aliases is not null)
        {
            foreach (var alias in trait.Aliases)
            {
                if (!string.IsNullOrWhiteSpace(alias)) yield return alias;
            }
        }
    }

    private static async Task<OcrResult?> OcrTile3xPaddedAsync(
        byte[] frame,
        int srcX,
        int srcY,
        int srcW,
        int srcH,
        int scale,
        int pad,
        OcrEngine engine,
        bool enhanceContrast,
        CancellationToken ct)
    {
        var outW = srcW * scale + pad * 2;
        var outH = srcH * scale + pad * 2;
        var scaled = new byte[outW * outH]; // zero-initialized = clean black border padding

        for (var y = 0; y < srcH; y++)
        {
            var srcRow = (srcY + y) * CropWidth + srcX;
            var dstY0 = pad + y * scale;
            for (var x = 0; x < srcW; x++)
            {
                var p = frame[srcRow + x];
                if (enhanceContrast)
                {
                    // Stretch bright white HUD text against dark semi-transparent left sidebar
                    p = p <= 105 ? (byte)0 : (byte)Math.Min(255, (p - 105) * 255 / 120);
                }
                var dstX0 = pad + x * scale;
                for (var sy = 0; sy < scale; sy++)
                {
                    var rowOff = (dstY0 + sy) * outW + dstX0;
                    for (var sx = 0; sx < scale; sx++)
                    {
                        scaled[rowOff + sx] = p;
                    }
                }
            }
        }

        var buffer = CryptographicBuffer.CreateFromByteArray(scaled);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Gray8, outW, outH);
        return await engine.RecognizeAsync(bitmap).AsTask(ct);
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
