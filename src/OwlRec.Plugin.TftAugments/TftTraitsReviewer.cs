using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

internal static partial class TftTraitsReviewer
{
    private const int SampleRate = 1;
    private const int FinalSampleLimit = 13;
    // Left-side trait text at 1920x1080, starting past the hex icons (x=76..301).
    // Skipping the hex icon strip + splitting into 2 horizontal tiles with 3x upscale & dark padding
    // prevents Windows zh-Hant OCR from switching to vertical column reading mode.
    private const int CropX = 76;
    private const int CropY = 215;
    private const int CropWidth = 225;
    internal const int CropHeight = 740;
    private const int FrameBytes = CropWidth * CropHeight;
    private const int SidebarWidth = CropX + CropWidth;
    private const int TileScale = 3;
    private const int TilePad = 36;
    // Count pill digits sit at 1080p x=111..132 -> relative to CropX=76: x=35..56
    private const int PillRelX = 35;
    private const int PillWidth = 22;
    private const int PillLeftAllowance = 6;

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
        string? ApiName = null, bool ExactNameConfirmed = false, bool CountConflicted = false,
        bool NeedsTemporalConfirmation = false);

    internal readonly record struct PillRead(int? Count, bool Conflicted = false);
    internal readonly record struct PillGlyph(int Left, int Top, int Width, int Height,
        int Background, int Threshold, int DigitCount);
    internal readonly record struct BadgeGlyph(TftTraitOverflowReader.Bounds Box, PillGlyph Digits);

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
        ct.ThrowIfCancellationRequested();
        if (endSeconds <= startSeconds + 1.0) return ([], null);

        var ordinaryFrames = FinalSampleFrameIndexes(startSeconds, endSeconds);
        if (ordinaryFrames.Count == 0) return ([], null);
        var finalIndex = ordinaryFrames[^1];
        var confirmationIndex = FinalRailConfirmationFrameIndex(ordinaryFrames, startSeconds, endSeconds);
        IReadOnlyList<int> sampleFrames = confirmationIndex is int extra
            ? ordinaryFrames.Append(extra).Order().ToArray()
            : ordinaryFrames;
        // Keep the exact old frame grid and at most one extra position. Select
        // before resizing/cropping; no second decoder or screenshot files.
        var selection = string.Join("+", sampleFrames.Select(i => $"eq(n,{i.ToString(CultureInfo.InvariantCulture)})"));
        var vf =
            $"fps={SampleRate},select='{selection}',scale=w='trunc(iw*1080/ih/2)*2':h=1080:flags=lanczos," +
            "crop=w='min(iw,1920)':h=1080:x='(iw-ow)/2':y=0," +
            "pad=w=1920:h=1080:x='(ow-iw)/2':y=0," +
            $"crop={SidebarWidth}:{CropHeight}:0:{CropY},format=gray";

        var args = string.Join(" ",
            "-nostdin",
            "-hide_banner",
            "-loglevel", "error",
            "-threads", TftPostgameDecodePolicy.InputThreads,
            "-ss", startSeconds.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", $"\"{filePath}\"",
            "-t", (endSeconds - startSeconds).ToString("0.###", CultureInfo.InvariantCulture),
            "-map", "0:v:0",
            "-filter_threads", "1",
            "-vf", $"\"{vf}\"",
            "-an", "-sn",
            "-threads", "1",
            "-fps_mode", "passthrough",
            "-frames:v", sampleFrames.Count.ToString(CultureInfo.InvariantCulture),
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
        FinalRailEvidence? endingRail = null;
        FinalRailEvidence? neighboringRail = null;
        try
        {
            var stdout = process.StandardOutput.BaseStream;
            var fullSidebar = new byte[SidebarWidth * CropHeight];
            var buffer = new byte[FrameBytes];

            foreach (var frameIndex in sampleFrames)
            {
                ct.ThrowIfCancellationRequested();
                var read = await ReadExactAsync(stdout, fullSidebar, ct);
                if (!read) break;

                var offset = startSeconds + frameIndex / (double)SampleRate;
                for (var y = 0; y < CropHeight; y++)
                    Buffer.BlockCopy(fullSidebar, y * SidebarWidth + CropX, buffer, y * CropWidth, CropWidth);

                var isConfirmation = frameIndex == confirmationIndex;
                if (isConfirmation && endingRail is { } anchor &&
                    !anchor.Observations.Any(row => row.NeedsTemporalConfirmation && row.Count.HasValue))
                    continue;

                await Task.Delay(15, ct);

                var candidates = new List<LeftBarTraitObservation>();
                var digitReads = new Dictionary<(string ApiName, int RowBand), PillRead>();
                var markerCandidates = new List<TftTraitOverflowReader.Marker>();
                var sidebarRows = new List<TftTraitOverflowReader.Trait>();
                void AddPass(SidebarPass pass)
                {
                    candidates.AddRange(pass.Observations);
                    markerCandidates.AddRange(pass.Markers);
                    sidebarRows.AddRange(pass.Rows);
                }
                var digitEngine = engines.FirstOrDefault(e => e.Locale == "en_US").Engine ?? engines[0].Engine;
                IReadOnlyList<RailBand>? rail = null;
                foreach (var (locale, engine) in engines)
                {
                    var localeTraits = traits.Where(t => string.Equals(t.Locale, locale, StringComparison.OrdinalIgnoreCase)).ToArray();
                    var pool = localeTraits.Length > 0 ? localeTraits : traits;

                    if (!isConfirmation)
                    {
                        var parsed = await ScanFrameLeftBar2TilesAsync(buffer, engine, digitEngine, pool, offset, enhanceContrast: false, digitReads, ct);
                        AddPass(parsed);
                        if (parsed.Observations.Count(o => o.Count.HasValue) < 3 || parsed.Observations.Any(o => !o.Count.HasValue))
                        {
                            var boostedParsed = await ScanFrameLeftBar2TilesAsync(buffer, engine, digitEngine, pool, offset, enhanceContrast: true, digitReads, ct);
                            AddPass(boostedParsed);
                        }
                    }

                    // Run the stronger row reader before the final samples.
                    // The supplemental sample is never a new snapshot or overflow vote.
                    if (isConfirmation || endSeconds - offset < 15)
                    {
                        rail ??= FindTraitRailBands(buffer);
                        if (rail.Count >= 3 &&
                            candidates.Where(o => o.ExactNameConfirmed && o.Count.HasValue)
                                .Select(o => o.ApiName).Distinct(StringComparer.OrdinalIgnoreCase).Count() < rail.Count)
                            AddPass(await ScanAlignedTraitRailAsync(buffer, rail, engine, digitEngine, pool, offset, ct));
                    }
                }

                var frameObservations = MergeFrameObservations(candidates);
                if ((isConfirmation || frameIndex == finalIndex) && rail is { Count: >= 3 } && frameObservations.Count > 0)
                {
                    var evidence = new FinalRailEvidence(offset,
                        System.Security.Cryptography.SHA256.HashData(fullSidebar), rail, frameObservations);
                    if (isConfirmation) neighboringRail = evidence;
                    else endingRail = evidence;
                }
                if (isConfirmation) continue;

                if (frameObservations.Count > 0)
                {
                    frameBuckets.Add(frameObservations);
                    var confirmedRows = sidebarRows.Where(row => frameObservations.Any(o => o.ExactNameConfirmed &&
                            string.Equals(o.ApiName, row.ApiName, StringComparison.OrdinalIgnoreCase)))
                        .Select(row => row with { HasCount = frameObservations.Any(o => o.Count.HasValue &&
                            string.Equals(o.ApiName, row.ApiName, StringComparison.OrdinalIgnoreCase)) }).ToArray();
                    if (confirmedRows.Select(r => r.ApiName).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() == 2)
                        markerCandidates.AddRange(await ScanIconLaneOverflowAsync(fullSidebar,
                            (int)Math.Floor(confirmedRows.Max(row => row.Box.Bottom)), digitEngine, ct));
                    markerFrames.Add(new(offset, TftTraitOverflowReader.ReadFrame(markerCandidates, confirmedRows)));
                }
            }

            if (endingRail is not null && neighboringRail is not null)
                CorroborateFinalRail(endingRail, neighboringRail);
            return (SelectFinalFrames(frameBuckets, endSeconds), TftTraitOverflowReader.ConfirmFinalMarker(markerFrames, endSeconds));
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

    internal static IReadOnlyList<int> FinalSampleFrameIndexes(double startSeconds, double endSeconds)
    {
        var frames = new List<int>(FinalSampleLimit);
        if (!double.IsFinite(startSeconds) || !double.IsFinite(endSeconds) ||
            startSeconds < 0 || endSeconds <= startSeconds + 1.0) return frames;
        var span = (endSeconds - startSeconds) * SampleRate;
        for (var frameIndex = 0; frameIndex < span && frames.Count < FinalSampleLimit; frameIndex++)
        {
            var offset = startSeconds + frameIndex / (double)SampleRate;
            // Preserve the old 1-based cadence and end bias: widen temporal
            // corroboration without borrowing counts from earlier rounds.
            var cadence = offset >= endSeconds - 24 ? 3 : 12;
            if ((frameIndex + 1) % cadence == 1) frames.Add(frameIndex);
        }
        return frames;
    }

    private static async Task<List<TftTraitOverflowReader.Marker>> ScanIconLaneOverflowAsync(byte[] sidebar,
        int bottomRow, OcrEngine engine, CancellationToken ct)
    {
        var top = Math.Clamp(bottomRow + 7, 0, CropHeight);
        var height = Math.Min(445, CropHeight - top);
        if (height < 16) return [];
        const int iconWidth = 116;
        var result = await OcrTile3xPaddedAsync(sidebar, 0, top, iconWidth, height,
            TileScale, TilePad, engine, enhanceContrast: true, ct, sourceStride: SidebarWidth);
        var markers = new List<TftTraitOverflowReader.Marker>();
        foreach (var line in result?.Lines ?? [])
        {
            if (line.Words.Count == 0) continue;
            var bounds = new TftTraitOverflowReader.Bounds(
                (line.Words.Min(w => w.BoundingRect.X) - TilePad) / TileScale - CropX,
                top + (line.Words.Min(w => w.BoundingRect.Y) - TilePad) / TileScale,
                (line.Words.Max(w => w.BoundingRect.X + w.BoundingRect.Width) - TilePad) / TileScale - CropX,
                top + (line.Words.Max(w => w.BoundingRect.Y + w.BoundingRect.Height) - TilePad) / TileScale);
            if (TftTraitOverflowReader.ParseMarker(line.Text, bounds, iconLane: true) is { } badge) markers.Add(badge);
        }
        // Windows OCR can return nothing for a single isolated +9, even after a
        // tight crop. Require independent pixel evidence of a literal plus, then
        // repeat its immediately adjacent digits for the existing numeric recognizer.
        if (markers.Count == 0)
        {
            var candidates = FindIconBadgeGlyphs(sidebar, top, height);
            foreach (var glyph in candidates)
            {
                var soft = await ReadPillContrastAsync(sidebar, glyph.Digits, engine, hardThreshold: false, ct, SidebarWidth);
                var hard = await ReadPillContrastAsync(sidebar, glyph.Digits, engine, hardThreshold: true, ct, SidebarWidth);
                if (soft is int count && hard == count &&
                    TftTraitOverflowReader.ParseMarker($"+{count}", glyph.Box, iconLane: true) is { } badge) markers.Add(badge);
            }
        }
        return markers;
    }

    internal static IReadOnlyList<BadgeGlyph> FindIconBadgeGlyphs(byte[] sidebar, int top, int height)
    {
        if (sidebar.Length != SidebarWidth * CropHeight || top < 0 || height <= 0 || top > CropHeight - height) return [];
        const int lit = 155;
        var candidates = new List<BadgeGlyph>();
        bool Bright(int x, int y) => sidebar[y * SidebarWidth + x] >= lit;
        for (var cy = Math.Max(top + 15, 15); cy + 15 < top + height; cy++)
        for (var cx = 15; cx < 96; cx++)
        {
            if (!Bright(cx, cy) || candidates.Any(g => Math.Abs((g.Box.Top + g.Box.Bottom) / 2 - cy) <= 6 &&
                    Math.Abs(g.Box.Left + CropX - cx) <= 15)) continue;
            var left = cx;
            var right = cx;
            var upper = cy;
            var lower = cy;
            while (cx - left < 10 && Bright(left - 1, cy)) left--;
            while (right - cx < 10 && Bright(right + 1, cy)) right++;
            while (cy - upper < 10 && Bright(cx, upper - 1)) upper--;
            while (lower - cy < 10 && Bright(cx, lower + 1)) lower++;
            var w = right - left + 1;
            var h = lower - upper + 1;
            if (w is < 7 or > 18 || h is < 7 or > 18 || Math.Abs(w - h) > 5 ||
                Math.Abs(left + right - 2 * cx) > 3 || Math.Abs(upper + lower - 2 * cy) > 3) continue;
            var xProbe = Math.Max(2, w / 3);
            var yProbe = Math.Max(2, h / 3);
            if (Bright(cx - xProbe, cy - yProbe) || Bright(cx + xProbe, cy - yProbe) ||
                Bright(cx - xProbe, cy + yProbe) || Bright(cx + xProbe, cy + yProbe)) continue;
            if (FindAdjacentBadgeDigits(right, cy, sidebar) is not { } digits) continue;
            var box = new TftTraitOverflowReader.Bounds(left - CropX, Math.Min(upper, digits.Top),
                digits.Left + digits.Width - CropX, Math.Max(lower + 1, digits.Top + digits.Height));
            candidates.Add(new(box, digits));
            if (candidates.Count > 3) return []; // noisy HUD region, never pick an arbitrary plus
        }
        return candidates;
    }

    private static PillGlyph? FindAdjacentBadgeDigits(int plusRight, int cy, byte[] frame)
    {
        const int threshold = 155;
        var start = plusRight + 1;
        var limit = Math.Min(115, plusRight + 35);
        var minX = limit;
        var maxX = -1;
        var minY = cy + 15;
        var maxY = -1;
        var runs = 0;
        var occupied = false;
        Span<int> histogram = stackalloc int[256];
        histogram.Clear();
        for (var x = start; x <= limit; x++)
        {
            var containsInk = false;
            for (var y = cy - 14; y <= cy + 14; y++)
            {
                var lum = frame[y * SidebarWidth + x];
                histogram[lum]++;
                if (lum < threshold) continue;
                containsInk = true;
                minX = Math.Min(minX, x);
                maxX = x;
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
            if (containsInk && !occupied) runs++;
            occupied = containsInk;
        }
        var width = maxX - minX + 1;
        var height = maxY - minY + 1;
        if (runs is < 1 or > 2 || minX <= start || minX > plusRight + 11 || maxX == limit ||
            width is < 3 or > 28 || height is < 8 or > 26 || minY <= cy - 14 || maxY >= cy + 14 ||
            Math.Abs((minY + maxY) / 2.0 - cy) > 6) return null;
        var background = 0;
        var halfway = (limit - start + 1) * 29 / 2;
        for (var pixels = 0; background < 255; background++)
        {
            pixels += histogram[background];
            if (pixels >= halfway) break;
        }
        return background <= 120 ? new(minX, minY, width, height, background, threshold, runs) : null;
    }

    internal static List<LeftBarTraitObservation> SelectFinalFrames(IReadOnlyList<List<LeftBarTraitObservation>> frameBuckets,
        double scanEnd)
    {
        var readable = frameBuckets.Where(frame => frame.Count != 0).ToArray();
        if (readable.Length == 0 || scanEnd - readable[^1][0].OffsetSeconds is < 0 or > 24) return [];
        var anchor = readable[^1];
        var anchorOffset = anchor[0].OffsetSeconds;
        var final = readable.Where(f => anchorOffset - f[0].OffsetSeconds is >= 0 and <= 9).TakeLast(3).SelectMany(f => f).ToList();
        // Older samples can confirm a weak value actually re-read in the final HUD,
        // but do not supply an earlier-only count, absent row, or wholly hidden board.
        if (!final.Any(r => r.NeedsTemporalConfirmation && r.Count.HasValue)) return final;
        static Dictionary<string, int> Counted(IEnumerable<LeftBarTraitObservation> rows) => rows
            .Where(r => r.ExactNameConfirmed && !r.CountConflicted && r.ApiName is not null && r.Count.HasValue)
            .GroupBy(r => r.ApiName!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(r => r.Count).Distinct().Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Count!.Value, StringComparer.OrdinalIgnoreCase);
        var anchorCounts = Counted(anchor);
        if (anchorCounts.Count < 2) return final;
        var materialMatches = readable.Where(f => anchorOffset - f[0].OffsetSeconds is > 9 and <= 36)
            .TakeLast(3).Select(Counted).Where(earlier =>
            {
                var shared = anchorCounts.Where(kv => earlier.ContainsKey(kv.Key)).ToArray();
                return shared.Length >= 2 && shared.All(kv => earlier[kv.Key] == kv.Value);
            }).ToArray();
        for (var i = 0; i < final.Count; i++)
        {
            var row = final[i];
            if (row is { NeedsTemporalConfirmation: true, Count: int number, ApiName: { } id } &&
                anchorCounts.GetValueOrDefault(id) == number && materialMatches.Any(f => f.GetValueOrDefault(id) == number))
                final[i] = row with { NeedsTemporalConfirmation = false };
        }
        return final;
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

    internal static int? TryExtractExplicitCountNearLine(string[] lines, int index, TftTraitCatalogItem trait,
        bool allowUnpositionedNeighbors = true)
    {
        var line = lines[index].Normalize(System.Text.NormalizationForm.FormKC);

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

        // An overflow glyph is evidence about hidden rows, never a row count.
        if (remainder.Contains('+') || remainder.Contains('＋')) return null;

        if (!allowUnpositionedNeighbors)
        {
            // In the live HUD the actual count precedes the name; the row
            // beneath shows breakpoints (sometimes rendered with slash/star).
            // A clipped track to the right is not a current count.
            if (nameAt > 0 && int.TryParse(compact.AsSpan(0, nameAt).Trim(),
                NumberStyles.None, CultureInfo.InvariantCulture, out var leading) && leading is >= 1 and <= 15)
                return leading;
            var cleanLead = CountAndNameRegex.Match(line);
            if (nameAt < 0 && cleanLead.Success && cleanLead.Index == 0 &&
                StandaloneCountRegex.Matches(line).Count == 1 &&
                int.TryParse(cleanLead.Groups[1].Value, out var fuzzyLeading) && fuzzyLeading is >= 1 and <= 15)
                return fuzzyLeading;
            return null;
        }

        // Match inactive trait fraction format like "主唱 1/2" (excluding multi-slash breakpoint lists like "2/4/6")
        if (remainder.Contains('/')) return nameAt >= 0 ? ParseCurrentThreshold(remainder, trait) : null;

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
        if (!allowUnpositionedNeighbors || IsSingleUnitTrait(trait)) return null;

        // A floating digit/fraction between two name lines is not reliably attached
        // to either one. Do not assign the very same OCR token to both traits.
        if (index > 0 && (index < 2 || !lines[index - 2].Any(char.IsLetter)))
        {
            var prev = lines[index - 1].Trim();
            if (int.TryParse(prev, out var cp) && cp is >= 1 and <= 15)
            {
                return cp;
            }
            if (ParseCurrentThreshold(prev, trait) is { } previousCount) return previousCount;
        }

        if (index + 1 < lines.Length && (index + 2 >= lines.Length || !lines[index + 2].Any(char.IsLetter)))
        {
            var next = lines[index + 1].Trim();
            if (ParseCurrentThreshold(next, trait) is { } nextCount) return nextCount;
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
        Dictionary<(string ApiName, int RowBand), PillRead> digitReads,
        CancellationToken ct)
    {
        (int SrcY, int SrcH)[] tiles =
        [
            (0, 385),
            (330, CropHeight - 330)
        ];

        var candidates = new List<LeftBarTraitObservation>();
        var rows = new List<TftTraitOverflowReader.Trait>();
        var markers = new List<TftTraitOverflowReader.Marker>();

        foreach (var (srcY, srcH) in tiles)
        {
            var ocrResult = await OcrTile3xPaddedAsync(frame, 0, srcY, CropWidth, srcH, TileScale, TilePad, textEngine, enhanceContrast, ct);
            if (ocrResult?.Lines is not { Count: > 0 }) continue;

            var lineInfos = new List<(string Text, double RawTopY, TftTraitOverflowReader.Bounds? Box,
                TftTraitOverflowReader.Bounds? Label)>(ocrResult.Lines.Count);
            var positionedFractions = new List<(string Text, TftTraitOverflowReader.Bounds Box)>();
            foreach (var l in ocrResult.Lines)
            {
                var text = l.Text?.Trim();
                if (string.IsNullOrWhiteSpace(text)) continue;

                double minY = double.MaxValue;
                double maxY = 0;
                double minX = double.MaxValue;
                double maxX = 0;
                double labelLeft = double.MaxValue, labelTop = double.MaxValue, labelRight = 0, labelBottom = 0;
                foreach (var w in l.Words)
                {
                    var rect = w.BoundingRect;
                    minX = Math.Min(minX, rect.X);
                    maxX = Math.Max(maxX, rect.X + rect.Width);
                    minY = Math.Min(minY, rect.Y);
                    maxY = Math.Max(maxY, rect.Y + rect.Height);
                    if (w.Text.Any(char.IsLetter))
                    {
                        labelLeft = Math.Min(labelLeft, rect.X);
                        labelTop = Math.Min(labelTop, rect.Y);
                        labelRight = Math.Max(labelRight, rect.X + rect.Width);
                        labelBottom = Math.Max(labelBottom, rect.Y + rect.Height);
                    }
                }
                if (minY == double.MaxValue)
                {
                    lineInfos.Add((text, srcY, null, null));
                    continue;
                }

                var rawTop = srcY + (minY - TilePad) / TileScale;
                var rawBottom = srcY + (maxY - TilePad) / TileScale;
                var box = new TftTraitOverflowReader.Bounds((minX - TilePad) / TileScale, rawTop,
                    (maxX - TilePad) / TileScale, rawBottom);
                TftTraitOverflowReader.Bounds? label = labelLeft == double.MaxValue ? null : new(
                    (labelLeft - TilePad) / TileScale, srcY + (labelTop - TilePad) / TileScale,
                    (labelRight - TilePad) / TileScale, srcY + (labelBottom - TilePad) / TileScale);
                lineInfos.Add((text, rawTop, box, label));
                if (TftTraitOverflowReader.ParseMarker(text, box) is { } marker) markers.Add(marker);
                if (text.Contains('/') || text.Contains('／'))
                    AddPositionedFractions(l.Words.Select(word =>
                    {
                        var r = word.BoundingRect;
                        return (word.Text, new TftTraitOverflowReader.Bounds((r.X - TilePad) / TileScale,
                            srcY + (r.Y - TilePad) / TileScale, (r.X + r.Width - TilePad) / TileScale,
                            srcY + (r.Y + r.Height - TilePad) / TileScale));
                    }).ToArray(), positionedFractions);
            }

            // Sort top-to-bottom so neighbor-line checks (fraction / breakpoint track) are accurate
            lineInfos.Sort((a, b) => a.RawTopY.CompareTo(b.RawTopY));
            var texts = lineInfos.Select(x => x.Text).ToArray();
            var labelRows = lineInfos.Select(x => x.Label).ToArray();
            var boxes = lineInfos.Where(x => x.Box.HasValue).Select(x => (x.Text, x.Box!.Value))
                .Concat(positionedFractions).ToArray();
            var foldBoxes = markers.Select(m => m.Box).ToArray();

            for (var i = 0; i < lineInfos.Count; i++)
            {
                var matched = MatchTrait(texts[i], traits);
                if (matched is null) continue;

                // Never borrow an unpositioned neighboring OCR token in production.
                var explicitCount = TryExtractExplicitCountNearLine(texts, i, matched, allowUnpositionedNeighbors: false);
                var exactBeforePill = IsExactTraitName(texts[i], matched, traits, explicitCount.HasValue);
                PillRead recovered = default;
                if (!explicitCount.HasValue && exactBeforePill && lineInfos[i].Label is { } label)
                {
                    var previous = labelRows.Take(i).LastOrDefault(x => x.HasValue);
                    var following = labelRows.Skip(i + 1).FirstOrDefault(x => x.HasValue);
                    recovered = ReadAnchoredRowToken(label, previous, following, boxes, matched, allowLowerTrackRatios: false);
                    if (!recovered.Count.HasValue && !recovered.Conflicted)
                    {
                        var key = (matched.ApiName, (int)Math.Round(RowCenter(label) / 4));
                        if (!digitReads.TryGetValue(key, out recovered))
                        {
                            recovered = await TryReadCountPillAsync(frame, label, previous, following, foldBoxes, digitEngine, ct);
                            digitReads[key] = recovered;
                        }
                    }
                }

                var count = explicitCount ?? recovered.Count;
                var exactName = IsExactTraitName(texts[i], matched, traits, count.HasValue);
                if (count is not (>= 1 and <= 15) && !exactName) continue;
                // Delay reconciliation until all tiles, contrast passes and languages have
                // contributed. Otherwise a later pass can silently overwrite a disagreement.
                candidates.Add(new(matched.Name, count is >= 1 and <= 15 ? count : null,
                    Math.Round(offsetSeconds, 1), matched.ApiName, exactName, recovered.Conflicted,
                    NeedsTemporalConfirmation: !explicitCount.HasValue && recovered.Count.HasValue));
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
            var counts = group.Where(o => o.Count is >= 1 and <= 15).ToArray();
            var measured = counts.DistinctBy(o => o.Count).Take(2).ToArray();
            var weakOnly = counts.All(o => o.NeedsTemporalConfirmation);
            var conflict = measured.Length > 1 || group.Any(o => o.CountConflicted);
            if (measured.Length == 1 && (!conflict || !weakOnly))
                merged.Add(measured[0] with { ExactNameConfirmed = exact is not null, NeedsTemporalConfirmation = weakOnly });
            else if (exact is not null)
                merged.Add(exact with { Count = null, CountConflicted = conflict });
        }
        return merged;
    }

    private static double RowCenter(TftTraitOverflowReader.Bounds box) => (box.Top + box.Bottom) / 2.0;

    private static (int Left, int Top, int Right, int Bottom)? PillRegion(TftTraitOverflowReader.Bounds label,
        TftTraitOverflowReader.Bounds? previous, TftTraitOverflowReader.Bounds? following)
    {
        if (!double.IsFinite(label.Left) || !double.IsFinite(label.Top) || !double.IsFinite(label.Bottom) ||
            label.Bottom <= label.Top || label.Left < PillRelX + 2) return null;
        var center = RowCenter(label);
        var left = PillRelX - PillLeftAllowance;
        var right = Math.Min(PillRelX + PillWidth - 1 + PillLeftAllowance, (int)Math.Floor(label.Left) - 3);
        var top = Math.Max(0, (int)Math.Floor(Math.Max(label.Top - 5, center - 13)));
        var bottom = Math.Min(CropHeight - 1, (int)Math.Ceiling(Math.Min(label.Bottom + 12, center + 19)));
        if (previous is { } p && RowCenter(p) < center - 3)
            top = Math.Max(top, (int)Math.Ceiling((RowCenter(p) + center) / 2.0) + 1);
        if (following is { } n && RowCenter(n) > center + 3)
            bottom = Math.Min(bottom, (int)Math.Floor((RowCenter(n) + center) / 2.0) - 1);
        return right - left >= 5 && bottom - top >= 7 ? (left, top, right, bottom) : null;
    }

    internal static PillRead ReadAnchoredRowToken(TftTraitOverflowReader.Bounds label,
        TftTraitOverflowReader.Bounds? previous, TftTraitOverflowReader.Bounds? following,
        IReadOnlyList<(string Text, TftTraitOverflowReader.Bounds Box)> lines, TftTraitCatalogItem trait,
        bool allowLowerTrackRatios = true)
    {
        var roi = PillRegion(label, previous, following);
        var counts = new HashSet<int>();
        foreach (var (raw, box) in lines)
        {
            var text = raw.Trim().Normalize(System.Text.NormalizationForm.FormKC);
            var onRow = roi is { } bounds && box.Left >= bounds.Left - 1 && box.Right <= bounds.Right + 1 &&
                box.Top >= bounds.Top - 1 && box.Bottom <= bounds.Bottom + 1 && Math.Abs(RowCenter(label) - RowCenter(box)) <= 11;
            var underLabel = box.Top - label.Bottom is >= -2 and <= 24 && box.Bottom <= label.Bottom + 39 &&
                box.Left - label.Left is >= -18 and <= 36 && box.Right <= label.Left + 90 &&
                box.Right - box.Left is >= 12 and <= 76 && box.Bottom - box.Top is >= 5 and <= 25 &&
                (following is null || box.Bottom <= following.Value.Top - 2);
            if (onRow && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count is >= 1 and <= 15)
                counts.Add(count);
            else if ((onRow || allowLowerTrackRatios && underLabel) && ParseCurrentThreshold(text, trait) is { } numerator)
                counts.Add(numerator);
        }
        return counts.Count switch { 0 => default, 1 => new(counts.Single()), _ => new(null, true) };
    }

    internal static void AddPositionedFractions(IReadOnlyList<(string Text, TftTraitOverflowReader.Bounds Box)> words,
        ICollection<(string Text, TftTraitOverflowReader.Bounds Box)> destination)
    {
        if (words.Count == 0) return;
        // OCR can return the separately painted current fraction as one word,
        // or split 1 / 2 into three adjacent words on an otherwise named line.
        var pieces = words.Select(p => (Text: p.Text.Trim().Normalize(System.Text.NormalizationForm.FormKC), p.Box))
            .OrderBy(p => p.Box.Left).ToArray();
        for (var i = 0; i < pieces.Length; i++)
        {
            var (text, box) = pieces[i];
            var whole = FractionCountRegex.Match(text);
            if (whole.Success && whole.Length == text.Length)
            {
                if ((i == 0 || pieces[i - 1].Text != "/") && (i + 1 == pieces.Length || pieces[i + 1].Text != "/"))
                    destination.Add((text, box));
                continue;
            }
            if (i + 2 >= pieces.Length || pieces[i + 1].Text != "/" ||
                (i > 0 && pieces[i - 1].Text == "/") || (i + 3 < pieces.Length && pieces[i + 3].Text == "/"))
                continue;
            var slash = pieces[i + 1].Box;
            var end = pieces[i + 2].Box;
            var ratio = text + "/" + pieces[i + 2].Text;
            var combined = FractionCountRegex.Match(ratio);
            if (!combined.Success || combined.Length != ratio.Length || slash.Left - box.Right is < -2 or > 5 ||
                end.Left - slash.Right is < -2 or > 5 || Math.Abs(RowCenter(box) - RowCenter(end)) > 3 ||
                Math.Abs(RowCenter(box) - RowCenter(slash)) > 4)
                continue;
            destination.Add((ratio, new(box.Left, Math.Min(box.Top, Math.Min(slash.Top, end.Top)),
                end.Right, Math.Max(box.Bottom, Math.Max(slash.Bottom, end.Bottom)))));
        }
    }

    private static int? ParseCurrentThreshold(string value, TftTraitCatalogItem trait)
    {
        var text = value.Trim().Normalize(System.Text.NormalizationForm.FormKC);
        var fraction = FractionCountRegex.Match(text);
        return fraction.Success && fraction.Length == text.Length &&
            int.TryParse(fraction.Groups[1].Value, out var current) && current is >= 1 and <= 15 &&
            int.TryParse(fraction.Groups[2].Value, out var threshold) && threshold >= current &&
            trait.Breakpoints?.Any(bp => bp.MinUnits == threshold) == true ? current : null;
    }

    internal static PillGlyph? LocateCountPillGlyph(byte[] frame, TftTraitOverflowReader.Bounds label,
        TftTraitOverflowReader.Bounds? previous, TftTraitOverflowReader.Bounds? following,
        IReadOnlyList<TftTraitOverflowReader.Bounds> foldMarkers)
    {
        if (frame.Length != FrameBytes || PillRegion(label, previous, following) is not { } roi) return null;
        Span<int> histogram = stackalloc int[256];
        histogram.Clear();
        for (var y = roi.Top; y <= roi.Bottom; y++)
            for (var x = roi.Left; x <= roi.Right; x++) histogram[frame[y * CropWidth + x]]++;
        var halfway = ((roi.Bottom - roi.Top + 1) * (roi.Right - roi.Left + 1)) / 2;
        var background = 0;
        for (var pixels = 0; background < 255; background++)
        {
            pixels += histogram[background];
            if (pixels >= halfway) break;
        }
        if (background > 180) return null;
        // A real numeral is brighter than its own pill/background. Fixed 145
        // missed muted digits; exact row/pill geometry and repeated OCR still required.
        var threshold = Math.Max(82, background + 26);
        Span<bool> columns = stackalloc bool[PillWidth + 2 * PillLeftAllowance];
        columns.Clear();
        var minX = roi.Right + 1;
        var maxX = -1;
        var minY = roi.Bottom + 1;
        var maxY = -1;
        var brightPixels = 0;
        for (var y = roi.Top; y <= roi.Bottom; y++)
        {
            for (var x = roi.Left; x <= roi.Right; x++)
            {
                if (frame[y * CropWidth + x] < threshold) continue;
                brightPixels++;
                columns[x - roi.Left] = true;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        }
        if (brightPixels < 6 || maxX < minX || maxY < minY) return null;
        var width = maxX - minX + 1;
        var height = maxY - minY + 1;
        if (height is < 7 or > 24 || width is < 2 or > 24 ||
            minX <= roi.Left || maxX >= roi.Right || minY <= roi.Top || maxY >= roi.Bottom ||
            Math.Abs((minY + maxY) / 2.0 - RowCenter(label)) > 11 ||
            foldMarkers.Any(m => m.Left <= maxX && m.Right >= minX && m.Top <= maxY && m.Bottom >= minY)) return null;

        var digitRuns = 0;
        var occupied = false;
        foreach (var col in columns)
        {
            if (col && !occupied) digitRuns++;
            occupied = col;
        }
        if (digitRuns is < 1 or > 2) return null;
        return new(minX, minY, width, height, background, threshold, digitRuns);
    }

    private static async Task<PillRead> TryReadCountPillAsync(
        byte[] frame,
        TftTraitOverflowReader.Bounds label,
        TftTraitOverflowReader.Bounds? previous,
        TftTraitOverflowReader.Bounds? following,
        IReadOnlyList<TftTraitOverflowReader.Bounds> foldMarkers,
        OcrEngine digitEngine,
        CancellationToken ct)
    {
        if (LocateCountPillGlyph(frame, label, previous, following, foldMarkers) is not { } glyph) return default;
        var soft = await ReadPillContrastAsync(frame, glyph, digitEngine, hardThreshold: false, ct);
        var hard = await ReadPillContrastAsync(frame, glyph, digitEngine, hardThreshold: true, ct);
        return MergePillReads(soft, hard);
    }

    internal static PillRead MergePillReads(int? soft, int? hard) =>
        soft.HasValue && hard.HasValue && soft != hard ? new(null, true) : new(soft ?? hard);

    private static async Task<int?> ReadPillContrastAsync(byte[] frame, PillGlyph glyph,
        OcrEngine digitEngine, bool hardThreshold, CancellationToken ct, int sourceStride = CropWidth, int widthScale = 3)
    {

        // Crop the tight glyph bound, invert to black-on-white, and repeat 4x horizontally with padding.
        // Windows OcrEngine refuses single isolated digits (""), but recognizes "4444" / "2222" / "10 10 10 10" reliably.
        var bx = glyph.Left;
        var by = glyph.Top;
        var bw = glyph.Width;
        var bh = glyph.Height;

        const int scale = 3;
        const int pad = 24;
        const int gap = 6;
        const int reps = 4;

        var cellW = bw * widthScale;
        var outW = pad * 2 + reps * cellW + (reps - 1) * gap;
        var outH = pad * 2 + bh * scale;
        var canvas = new byte[outW * outH];
        Array.Fill(canvas, (byte)255); // pure white background for black-on-white digit recognition

        for (var ry = 0; ry < bh; ry++)
        {
            var srcRow = (by + ry) * sourceStride + bx;
            var dstY0 = pad + ry * scale;
            for (var rx = 0; rx < bw; rx++)
            {
                var lum = frame[srcRow + rx];
                var v = hardThreshold ? (lum >= glyph.Threshold ? 255 : 0) :
                    Math.Clamp((lum - glyph.Background - 10) * 255 / 45, 0, 255);
                var inv = (byte)(255 - v);
                for (var r = 0; r < reps; r++)
                {
                    var dstX0 = pad + r * (cellW + gap) + rx * widthScale;
                    for (var sy = 0; sy < scale; sy++)
                    {
                        var rowOff = (dstY0 + sy) * outW + dstX0;
                        for (var sx = 0; sx < widthScale; sx++)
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
        return DecodeRepeatedPillDigits(res?.Text, glyph.Width, glyph.DigitCount);
    }

    internal static int? DecodeRepeatedPillDigits(string? rawText, int rawGlyphWidth, int? digitCount = null)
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
        if ((digitCount == 2 || digitCount is null && rawGlyphWidth >= 10) && digitsOnly.Length >= 4)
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
        if (digitCount == 2) return null;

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
                .Select(frame => frame.First() with { NeedsTemporalConfirmation = frame.All(o => o.NeedsTemporalConfirmation) }).ToArray();
            var best = votes.GroupBy(o => o.Count).OrderByDescending(g => g.Count()).FirstOrDefault();
            var trait = group.First().Trait!;
            if (best is not null && best.Count() * 2 > decisiveFrames.Length && best.Key is int count &&
                (best.Count() >= 2 || best.Any(o => !o.NeedsTemporalConfirmation)))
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
        var normalizedWidth = text.Normalize(System.Text.NormalizationForm.FormKC);
        var fraction = FractionCountRegex.Match(normalizedWidth);
        var withoutFraction = fraction.Success && FractionCountRegex.Matches(normalizedWidth).Count == 1
            ? TftAugmentText.Normalize(normalizedWidth.Remove(fraction.Index, fraction.Length)) : null;
        var withoutDigits = numberRead ? TftAugmentText.Normalize(Regex.Replace(text, @"\d+", string.Empty)) : normalized;
        bool NameMatches(string name)
        {
            var candidate = TftAugmentText.Normalize(name);
            return candidate == normalized || candidate == withoutFraction || (!name.Any(char.IsDigit) && candidate == withoutDigits);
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
        if (string.Equals(trait.ApiName, "DA_Bodyguard19", StringComparison.OrdinalIgnoreCase)) yield return "保鏢";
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
        CancellationToken ct,
        int sourceStride = CropWidth)
    {
        var outW = srcW * scale + pad * 2;
        var outH = srcH * scale + pad * 2;
        var scaled = new byte[outW * outH]; // zero-initialized = clean black border padding

        for (var y = 0; y < srcH; y++)
        {
            var srcRow = (srcY + y) * sourceStride + srcX;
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
