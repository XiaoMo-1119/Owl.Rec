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

    internal sealed record LeftBarTraitObservation(string TraitName, int? Count, double OffsetSeconds,
        string? ApiName = null, bool ExactNameConfirmed = false, bool CountConflicted = false);

    private sealed record SidebarPass(List<LeftBarTraitObservation> Observations,
        List<TftTraitOverflowReader.Trait> Rows, List<TftTraitOverflowReader.Marker> Markers);

    internal static async Task<(List<LeftBarTraitObservation> Observations, int? OverflowCount)> ScanFinalLeftBarAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftTraitCatalogItem> traits,
        CancellationToken ct)
    {
        var endAnchor = PluginTraitEvidence.FinalBoardAnchor(clip);
        if (traits.Count == 0 || string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath) || endAnchor < 8.0)
        {
            return ([], null);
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
            return ([], null);
        }

        return await ScanFinalLeftTraitBarAsync(
            clip.FilePath,
            ffmpegPath,
            Math.Max(0, endAnchor - 75.0),
            Math.Max(3.0, endAnchor - 1.5),
            engines,
            traits,
            ct);
    }

    private static async Task<(List<LeftBarTraitObservation> Observations, int? OverflowCount)> ScanFinalLeftTraitBarAsync(
        string filePath,
        string ffmpegPath,
        double startSeconds,
        double endSeconds,
        (string Locale, OcrEngine Engine)[] engines,
        IReadOnlyList<TftTraitCatalogItem> traits,
        CancellationToken ct)
    {
        if (endSeconds <= startSeconds + 1.0) return ([], null);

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

        if (!process.Start()) return ([], null);
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        _ = process.StandardError.ReadToEndAsync(CancellationToken.None);

        var frameBuckets = new List<List<LeftBarTraitObservation>>();
        var markerFrames = new List<TftTraitOverflowReader.Frame>();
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

                var candidates = new List<LeftBarTraitObservation>();
                var markerCandidates = new List<TftTraitOverflowReader.Marker>();
                var sidebarRows = new List<TftTraitOverflowReader.Trait>();
                void AddPass(SidebarPass pass)
                {
                    candidates.AddRange(pass.Observations);
                    markerCandidates.AddRange(pass.Markers);
                    sidebarRows.AddRange(pass.Rows);
                }
                var digitEngine = engines.FirstOrDefault(e => e.Locale == "en_US").Engine ?? engines[0].Engine;
                foreach (var (locale, engine) in engines)
                {
                    var localeTraits = traits.Where(t => string.Equals(t.Locale, locale, StringComparison.OrdinalIgnoreCase)).ToArray();
                    var pool = localeTraits.Length > 0 ? localeTraits : traits;

                    var parsed = await ScanFrameLeftBar2TilesAsync(buffer, engine, digitEngine, pool, offset, enhanceContrast: false, ct);
                    AddPass(parsed);
                    if (parsed.Observations.Count(o => o.Count.HasValue) < 3 || parsed.Observations.Any(o => !o.Count.HasValue))
                    {
                        var boostedParsed = await ScanFrameLeftBar2TilesAsync(buffer, engine, digitEngine, pool, offset, enhanceContrast: true, ct);
                        AddPass(boostedParsed);
                    }
                }

                var frameObservations = MergeFrameObservations(candidates);
                if (frameObservations.Count > 0)
                {
                    frameBuckets.Add(frameObservations);
                    var confirmedRows = sidebarRows.Where(row => frameObservations.Any(o => o.ExactNameConfirmed &&
                            string.Equals(o.ApiName, row.ApiName, StringComparison.OrdinalIgnoreCase)))
                        .Select(row => row with { HasCount = frameObservations.Any(o => o.Count.HasValue &&
                            string.Equals(o.ApiName, row.ApiName, StringComparison.OrdinalIgnoreCase)) }).ToArray();
                    markerFrames.Add(new(offset, TftTraitOverflowReader.ReadFrame(markerCandidates, confirmedRows)));
                }
            }

            // Keep only the latest up to 3 frames that actually contained trait detections so earlier rounds don't mix into the final board
            var tailStart = Math.Max(0, frameBuckets.Count - 3);
            var observations = new List<LeftBarTraitObservation>();
            for (var b = tailStart; b < frameBuckets.Count; b++)
            {
                observations.AddRange(frameBuckets[b]);
            }
            return (observations, TftTraitOverflowReader.ConfirmFinalMarker(markerFrames, endSeconds));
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

            var count = TryExtractExplicitCountNearLine(lines, i, matched);
            var exactName = IsExactTraitName(line, matched, traits, count.HasValue);
            if (count is >= 1 and <= 15 || exactName)
            {
                results.Add(new(matched.Name, count is >= 1 and <= 15 ? count : null,
                    Math.Round(offsetSeconds, 1), matched.ApiName, exactName));
            }
        }

        return results;
    }

    private static int? TryExtractExplicitCountNearLine(string[] lines, int index, TftTraitCatalogItem trait)
    {
        var line = lines[index];

        // Remove the matched trait name from the line first so digit-prefixed traits (e.g. "8位元", "8-bit")
        // don't accidentally contribute their own name's digit as the unit count.
        // Keep digit-bearing aliases intact (e.g. "8-Bit" on a localized catalog entry).
        // Spacing between CJK characters is a common OCR artifact.
        var compact = Regex.Replace(line, @"(?<=[\p{IsCJKUnifiedIdeographs}])\s+(?=[\p{IsCJKUnifiedIdeographs}])", string.Empty);
        var matchedTraitName = EnumerateTraitNames(trait).OrderByDescending(n => n.Length)
            .FirstOrDefault(n => compact.Contains(n, StringComparison.OrdinalIgnoreCase)) ?? trait.Name;
        var remainder = compact;
        var nameAt = compact.IndexOf(matchedTraitName, StringComparison.OrdinalIgnoreCase);
        if (nameAt >= 0)
            remainder = string.Concat(compact.AsSpan(0, nameAt), " ", compact.AsSpan(nameAt + matchedTraitName.Length)).Trim();
        else if (EnumerateTraitNames(trait).Any(n => n.Any(char.IsDigit)))
            return null; // A fuzzy digit-bearing name is not itself a count.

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

        if (remainder.Contains('>') || remainder.Contains('›') || remainder.Contains('»') || remainder.Contains('❯') || remainder.Contains('/')) return null;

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

        // A single-unit name is useful by itself. Never color it active based on an
        // adjacent line that can be the count or breakpoint of a different trait.
        if (IsSingleUnitTrait(trait)) return null;

        // A floating digit/fraction between two name lines is not reliably attached
        // to either one. Do not assign the very same OCR token to both traits.
        if (index > 0 && (index < 2 || !lines[index - 2].Any(char.IsLetter)))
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

        if (index + 1 < lines.Length && (index + 2 >= lines.Length || !lines[index + 2].Any(char.IsLetter)))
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

    private static async Task<SidebarPass> ScanFrameLeftBar2TilesAsync(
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

        var candidates = new List<LeftBarTraitObservation>();
        var rows = new List<TftTraitOverflowReader.Trait>();
        var markers = new List<TftTraitOverflowReader.Marker>();

        foreach (var (srcY, srcH) in tiles)
        {
            var ocrResult = await OcrTile3xPaddedAsync(frame, 0, srcY, CropWidth, srcH, TileScale, TilePad, textEngine, enhanceContrast, ct);
            if (ocrResult?.Lines is not { Count: > 0 }) continue;

            var lineInfos = new List<(string Text, double RawTopY, TftTraitOverflowReader.Bounds? Box)>(ocrResult.Lines.Count);
            foreach (var l in ocrResult.Lines)
            {
                var text = l.Text?.Trim();
                if (string.IsNullOrWhiteSpace(text)) continue;

                double minY = double.MaxValue;
                double maxY = 0;
                double minX = double.MaxValue;
                double maxX = 0;
                foreach (var w in l.Words)
                {
                    var rect = w.BoundingRect;
                    minX = Math.Min(minX, rect.X);
                    maxX = Math.Max(maxX, rect.X + rect.Width);
                    minY = Math.Min(minY, rect.Y);
                    maxY = Math.Max(maxY, rect.Y + rect.Height);
                }
                if (minY == double.MaxValue)
                {
                    lineInfos.Add((text, srcY, null));
                    continue;
                }

                var rawTop = srcY + (minY - TilePad) / TileScale;
                var rawBottom = srcY + (maxY - TilePad) / TileScale;
                var box = new TftTraitOverflowReader.Bounds((minX - TilePad) / TileScale, rawTop,
                    (maxX - TilePad) / TileScale, rawBottom);
                lineInfos.Add((text, rawTop, box));
                if (TftTraitOverflowReader.ParseMarker(text, box) is { } marker) markers.Add(marker);
            }

            // Sort top-to-bottom so neighbor-line checks (fraction / breakpoint track) are accurate
            lineInfos.Sort((a, b) => a.RawTopY.CompareTo(b.RawTopY));
            var texts = lineInfos.Select(x => x.Text).ToArray();

            for (var i = 0; i < lineInfos.Count; i++)
            {
                var matched = MatchTrait(texts[i], traits);
                if (matched is null) continue;

                // 1. Check explicit count on same/neighbor lines (e.g. "2 要不要來首安可曲" or "1 / 2")
                var explicitCount = TryExtractExplicitCountNearLine(texts, i, matched);

                // 2. If not explicitly on the line, OCR the dark rounded count pill directly to the left of this trait
                int? pillCount = null;
                if (!explicitCount.HasValue)
                {
                    var pillY = (int)Math.Round(lineInfos[i].RawTopY - 4);
                    pillCount = await TryReadCountPillAsync(frame, pillY, digitEngine, ct);
                }

                var count = explicitCount ?? pillCount;
                var exactName = IsExactTraitName(texts[i], matched, traits, count.HasValue);
                if (count is not (>= 1 and <= 15) && !exactName) continue;
                // Delay reconciliation until all tiles, contrast passes and languages have
                // contributed. Otherwise a later pass can silently overwrite a disagreement.
                candidates.Add(new(matched.Name, count is >= 1 and <= 15 ? count : null,
                    Math.Round(offsetSeconds, 1), matched.ApiName, exactName));
                if (exactName && lineInfos[i].Box is { } box) rows.Add(new(matched.ApiName, box, count.HasValue));
            }
        }

        return new(candidates, rows, markers);
    }

    internal static List<LeftBarTraitObservation> MergeFrameObservations(IEnumerable<LeftBarTraitObservation> candidates)
    {
        var merged = new List<LeftBarTraitObservation>();
        foreach (var group in candidates.GroupBy(o => o.ApiName ?? TftAugmentText.Normalize(o.TraitName),
                     StringComparer.OrdinalIgnoreCase))
        {
            var exact = group.FirstOrDefault(o => o.ExactNameConfirmed);
            var measured = group.Where(o => o.Count is >= 1 and <= 15).DistinctBy(o => o.Count).Take(2).ToArray();
            if (measured.Length == 1)
                merged.Add(measured[0] with { ExactNameConfirmed = exact is not null });
            else if (exact is not null)
                merged.Add(exact with { Count = null, CountConflicted = measured.Length > 1 });
        }
        return merged;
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
        return DecodeRepeatedPillDigits(res?.Text, rawGlyphW);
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

        if (cleaned.Any(c => !char.IsAsciiDigit(c) && !char.IsWhiteSpace(c))) return null;
        var digitsOnly = new string(cleaned.Where(char.IsAsciiDigit).ToArray());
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
                return digitsOnly.Length % 2 == 0 && top2.Value >= 2 && top2.Value * 2 > digitsOnly.Length / 2
                    ? top2.Key : null;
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
            if (top1.Value >= 2 && top1.Value * 2 > digitsOnly.Length) return top1.Key;
        }

        return null;
    }

    /// <summary>
    /// Prefer explicit sidebar counts. A missing number or equally supported conflicting
    /// readings are unknown, not the first breakpoint or the larger number.
    /// </summary>
    internal static IReadOnlyList<TftFinalTrait> CombineFinalTraits(
        IReadOnlyList<LeftBarTraitObservation> leftBarObservations,
        IReadOnlyList<TftTraitCatalogItem> traits)
    {
        var byName = new Dictionary<string, TftTraitCatalogItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in traits)
        {
            byName.TryAdd(TftAugmentText.Normalize(t.ApiName), t);
            foreach (var alias in EnumerateTraitNames(t)) byName.TryAdd(TftAugmentText.Normalize(alias), t);
        }

        var reliable = new List<TftFinalTrait>();
        var rows = leftBarObservations.Where(o => o.Count is >= 1 and <= 15 || o.ExactNameConfirmed)
            .Select(o => (Row: o, Trait: byName.GetValueOrDefault(TftAugmentText.Normalize(o.ApiName ?? o.TraitName))))
            .Where(x => x.Trait is not null).GroupBy(x => x.Trait!.ApiName, StringComparer.OrdinalIgnoreCase);
        foreach (var group in rows)
        {
            // Vote once per frame; overlapping tiles or language passes must not inflate support.
            var decisiveFrames = group.Select(x => x.Row).Where(o => o.Count is >= 1 and <= 15 || o.CountConflicted)
                .GroupBy(o => o.OffsetSeconds).ToArray();
            var votes = decisiveFrames.Where(frame => !frame.Any(o => o.CountConflicted) &&
                    frame.Select(o => o.Count).Distinct().Count() == 1)
                .Select(frame => frame.First()).ToArray();
            var best = votes.GroupBy(o => o.Count).OrderByDescending(g => g.Count()).FirstOrDefault();
            var trait = group.First().Trait!;
            if (best is not null && best.Count() * 2 > decisiveFrames.Length && best.Key is int count)
            {
                var (style, next) = PluginTraitEvidence.Breakpoint(trait, count);
                reliable.Add(new(trait.ApiName, trait.Name, count, style, next,
                    best.Max(o => o.OffsetSeconds), "left_bar", trait.IconFile));
            }
            else if (group.Any(x => x.Row.ExactNameConfirmed))
            {
                reliable.Add(new(trait.ApiName, trait.Name, 0, 0, null,
                    group.Where(x => x.Row.ExactNameConfirmed).Max(x => x.Row.OffsetSeconds),
                    "left_bar_name", trait.IconFile));
            }
        }

        return reliable.OrderByDescending(t => t.ActiveStyle).ThenByDescending(t => t.Count)
            .ThenBy(t => t.Name, StringComparer.Ordinal).ToArray();
    }

    private static bool IsSingleUnitTrait(TftTraitCatalogItem trait) =>
        trait.Breakpoints is [ { MinUnits: 1 } ];

    private static bool IsExactTraitName(string text, TftTraitCatalogItem matched,
        IReadOnlyList<TftTraitCatalogItem> traits, bool numberRead)
    {
        var normalized = TftAugmentText.Normalize(text);
        var withoutDigits = numberRead ? TftAugmentText.Normalize(Regex.Replace(text, @"\d+", string.Empty)) : normalized;
        bool NameMatches(string name)
        {
            var candidate = TftAugmentText.Normalize(name);
            return candidate == normalized || (!name.Any(char.IsDigit) && candidate == withoutDigits);
        }
        return normalized.Length >= 2 &&
            (EnumerateTraitNames(matched).Any(NameMatches) ||
                // The reported one-character OCR variant of the localized Hype Man name.
                (string.Equals(matched.ApiName, "DA_Teemo19_UniqueTrait", StringComparison.OrdinalIgnoreCase) &&
                    withoutDigits == "熱潮製作者")) &&
            !traits.Any(t => !string.Equals(t.ApiName, matched.ApiName, StringComparison.OrdinalIgnoreCase) &&
                EnumerateTraitNames(t).Any(NameMatches));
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
        var runnerUp = 0.0;
        foreach (var t in traits)
        {
            var traitScore = 0.0;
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

                traitScore = Math.Max(traitScore, score);
            }
            if (best is not null && string.Equals(best.ApiName, t.ApiName, StringComparison.OrdinalIgnoreCase))
            {
                bestScore = Math.Max(bestScore, traitScore);
            }
            else if (traitScore > bestScore)
            {
                runnerUp = bestScore;
                bestScore = traitScore;
                best = t;
            }
            else runnerUp = Math.Max(runnerUp, traitScore);
        }

        return bestScore >= 0.80 && bestScore - runnerUp >= 0.08 ? best : null;
    }

    private static IEnumerable<string> EnumerateTraitNames(TftTraitCatalogItem trait)
    {
        if (!string.IsNullOrWhiteSpace(trait.Name)) yield return trait.Name;
        if (PluginTraitEvidence.Aliases(trait) is { } aliases)
        {
            foreach (var alias in aliases)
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
