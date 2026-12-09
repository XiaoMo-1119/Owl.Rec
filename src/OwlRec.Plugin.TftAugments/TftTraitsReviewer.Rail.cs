using OwlRec.Core.Plugins;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

internal static partial class TftTraitsReviewer
{
    // A dense trait rail has independently painted dark cards, separated by
    // background gutters. The label and current digit occupy different lanes.
    internal readonly record struct RailBand(int Top, int Bottom)
    {
        internal int Center => (Top + Bottom) / 2;
        internal int Height => Bottom - Top + 1;
    }

    internal static IReadOnlyList<RailBand> FindTraitRailBands(byte[] frame)
    {
        if (frame.Length != FrameBytes) return [];
        RailBand[] best = [];
        var profile = new byte[CropHeight];
        Span<byte> taps = stackalloc byte[5];
        // Confirm the rail across several likely columns; do not segment the
        // saturated scenery on the right or the left icon lane.
        for (var x = 24; x <= 60; x += 3)
        {
            for (var y = 0; y < CropHeight; y++)
            {
                for (var k = 0; k < taps.Length; k++) taps[k] = frame[y * CropWidth + x - 4 + 2 * k];
                taps.Sort();
                profile[y] = taps[2];
            }
            var runs = new List<RailBand>();
            for (var y = 0; y < profile.Length;)
            {
                if (profile[y] > 118) { y++; continue; }
                var start = y++;
                while (y < profile.Length && profile[y] <= 118) y++;
                var dark = new RailBand(start, y - 1);
                if (dark.Height is < 17 or > 45 || start < 3 || y + 2 >= profile.Length) continue;
                var before = Math.Max(profile[start - 1], Math.Max(profile[start - 2], profile[start - 3]));
                var after = Math.Max(profile[y], Math.Max(profile[y + 1], profile[y + 2]));
                if (Math.Min(before, after) < Math.Max(126, profile[dark.Center] + 32) ||
                    MedianRail(frame, x + 13, dark.Center - 4, x + 24, dark.Center + 4) > 128) continue;
                runs.Add(dark);
            }
            for (var i = 0; i < runs.Count; i++)
            {
                var j = i + 1;
                while (j < runs.Count && runs[j].Center - runs[j - 1].Center is >= 25 and <= 60 &&
                       Math.Abs(runs[j].Height - runs[i].Height) <= 12 &&
                       (j == i + 1 || Math.Abs((runs[j].Center - runs[j - 1].Center) -
                           (runs[i + 1].Center - runs[i].Center)) <= 7))
                    j++;
                if (j - i > best.Length) best = runs.Skip(i).Take(Math.Min(12, j - i)).ToArray();
            }
        }
        return best.Length >= 3 ? best : [];
    }

    private static IReadOnlyList<PillGlyph> RailDigitGlyphs(byte[] frame, RailBand band)
    {
        const int left = 19, right = 73;
        var y0 = Math.Max(band.Top + 2, band.Center - 12);
        var y1 = Math.Min(band.Bottom - 2, band.Center + 12);
        var first = new int[right + 1];
        Array.Fill(first, int.MaxValue);
        var last = new int[right + 1];
        var background = MedianRail(frame, left, y0, right, y1);
        var threshold = Math.Max(108, background + 53);
        for (var y = y0; y <= y1; y++)
        for (var x = left; x <= right; x++)
        {
            if (frame[y * CropWidth + x] < threshold) continue;
            first[x] = Math.Min(first[x], y);
            last[x] = y;
        }
        var runs = new List<PillGlyph>();
        for (var x = left; x <= right;)
        {
            if (first[x] == int.MaxValue) { x++; continue; }
            var a = x;
            var minY = first[x];
            var maxY = last[x++];
            while (x <= right && first[x] != int.MaxValue)
            {
                minY = Math.Min(minY, first[x]);
                maxY = Math.Max(maxY, last[x++]);
            }
            var width = x - a;
            var height = maxY - minY + 1;
            if (a <= left || x > right || minY <= y0 || maxY >= y1 || width is < 1 or > 12 ||
                height is < 7 or > 20 || Math.Abs((minY + maxY) / 2.0 - band.Center) > 4.5)
                continue;
            // A one-pixel bar alone is not independent evidence of a numeral.
            if (width > 1) runs.Add(new(a, minY, width, height, background, threshold, 1));
        }
        if (runs.Count < 2) return runs;
        var merged = new List<PillGlyph>();
        for (var i = 0; i < runs.Count; i++)
        {
            var firstGlyph = runs[i];
            if (i + 1 < runs.Count)
            {
                var next = runs[i + 1];
                var gap = next.Left - firstGlyph.Left - firstGlyph.Width;
                if (gap is >= 1 and <= 3 && Math.Abs(next.Top - firstGlyph.Top) <= 3 &&
                    Math.Abs(next.Height - firstGlyph.Height) <= 3)
                {
                    var top = Math.Min(firstGlyph.Top, next.Top);
                    var bottom = Math.Max(firstGlyph.Top + firstGlyph.Height, next.Top + next.Height);
                    merged.Add(firstGlyph with
                    {
                        Top = top, Height = bottom - top, Width = next.Left + next.Width - firstGlyph.Left, DigitCount = 2
                    });
                    i++;
                    continue;
                }
            }
            merged.Add(firstGlyph);
        }
        return merged;
    }

    private static async Task<SidebarPass> ScanAlignedTraitRailAsync(byte[] frame, IReadOnlyList<RailBand> bands,
        OcrEngine textEngine, OcrEngine digitEngine, IReadOnlyList<TftTraitCatalogItem> catalog,
        double offset, CancellationToken ct)
    {
        List<LeftBarTraitObservation> found = [];
        List<TftTraitOverflowReader.Trait> rows = [];
        if (bands.Count < 3) return new(found, rows, []);
        var byBand = bands.Select(band => RailDigitGlyphs(frame, band)).ToArray();
        static double X(PillGlyph glyph) => glyph.Left + (glyph.Width - 1) / 2.0;
        // Select a repeated center digit axis, not a neighboring name character
        // or sparkle. Keep the first independently supported lane.
        var axis = byBand.SelectMany(g => g).Select(X).Distinct().Order()
            .Select(x => (X: x, Support: byBand.Count(g => g.Any(p => Math.Abs(X(p) - x) <= 4))))
            .Where(v => v.Support >= Math.Max(3, (bands.Count + 1) / 2)).OrderByDescending(v => v.Support)
            .ThenBy(v => v.X).Select(v => (double?)v.X).FirstOrDefault();
        if (!axis.HasValue) return new(found, rows, []);

        for (var i = 0; i < bands.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var band = bands[i];
            var candidates = byBand[i].Where(g => Math.Abs(X(g) - axis.Value) <= 5).Take(2).ToArray();
            if (candidates.Length != 1) continue;
            var glyph = candidates[0];
            var start = Math.Max(glyph.Left + glyph.Width + 3, (int)Math.Floor(axis.Value) + 8);
            var end = RailLabelEnd(frame, start, band);
            var top = band.Top + 2;
            var bottom = Math.Min(band.Center + 2, top + 18);
            if (end - start < 13 || bottom - top < 8) continue;
            var hardName = await ReadRailNameAsync(frame, start, top, end, bottom, textEngine, catalog, ct);
            var softName = await ReadRailNameAsync(frame, start, top, end, bottom, textEngine, catalog, ct, highContrast: false);
            if (hardName is not null && softName is not null && hardName.ApiName != softName.ApiName) continue;
            var label = hardName ?? softName;
            if (label is null)
                label = await ReadRailNameAsync(frame, start + 3, top, Math.Min(end, start + 41), bottom - 1,
                    textEngine, catalog, ct, locallyBinarized: true);
            if (label is null) continue;

            var soft = await ReadPillContrastAsync(frame, glyph, digitEngine, false, ct);
            var hard = await ReadPillContrastAsync(frame, glyph, digitEngine, true, ct);
            var count = MergePillReads(soft, hard);
            if (!count.Count.HasValue && !count.Conflicted && glyph is { Width: <= 3, DigitCount: 1 })
            {
                var stretchedSoft = await ReadPillContrastAsync(frame, glyph, digitEngine, false, ct, widthScale: 6);
                var stretchedHard = await ReadPillContrastAsync(frame, glyph, digitEngine, true, ct, widthScale: 6);
                count = MergePillReads(stretchedSoft, stretchedHard);
            }
            found.Add(new(label.Name, count.Count, Math.Round(offset, 1), label.ApiName, true,
                count.Conflicted, NeedsTemporalConfirmation: count.Count.HasValue));
            rows.Add(new(label.ApiName, new(start, band.Top, end, band.Bottom), count.Count.HasValue));
        }
        return new(found, rows, []);
    }

    private static int RailLabelEnd(byte[] frame, int start, RailBand band)
    {
        var right = Math.Min(CropWidth - 1, start + 144);
        var background = MedianRail(frame, start, band.Center - 6, Math.Min(right, start + 10), band.Center + 6);
        var series = 0;
        for (var x = start + 14; x <= right; x++)
        {
            var median = MedianRail(frame, x, band.Top + 5, x, band.Bottom - 5);
            series = median >= Math.Max(126, background + 40) ? series + 1 : 0;
            if (series == 3) return x - 3;
        }
        return right;
    }

    private static async Task<TftTraitCatalogItem?> ReadRailNameAsync(byte[] frame,
        int left, int top, int right, int bottom, OcrEngine engine,
        IReadOnlyList<TftTraitCatalogItem> catalog, CancellationToken ct, bool highContrast = true, bool locallyBinarized = false)
    {
        var scale = locallyBinarized ? 4 : highContrast ? 5 : 7;
        const int pad = 30;
        var width = (right - left + 1) * scale + 2 * pad;
        var height = (bottom - top + 1) * scale + 2 * pad;
        var background = MedianRail(frame, left, top, right, bottom);
        var image = new byte[width * height];
        Array.Fill(image, (byte)255);
        if (locallyBinarized)
        {
            for (var y = 0; y < (bottom - top + 1) * scale; y++)
            for (var x = 0; x < (right - left + 1) * scale; x++)
            {
                var sx = left + (x + .5) / scale - .5;
                var sy = top + (y + .5) / scale - .5;
                var ix = (int)Math.Floor(sx);
                var iy = (int)Math.Floor(sy);
                var u = sx - ix;
                var v = sy - iy;
                var first = iy * CropWidth + ix;
                var p = (1 - v) * ((1 - u) * frame[first] + u * frame[first + 1]) +
                    v * ((1 - u) * frame[first + CropWidth] + u * frame[first + CropWidth + 1]);
                if (p >= background + 18) image[(y + pad) * width + x + pad] = 0;
            }
        }
        else
        {
            for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
            {
                var p = frame[y * CropWidth + x];
                var value = (byte)(255 - Math.Clamp((p - background - (highContrast ? 8 : 0)) *
                    (highContrast ? 6 : 4), 0, 255));
                var target = (pad + (y - top) * scale) * width + pad + (x - left) * scale;
                for (var k = 0; k < scale; k++) image.AsSpan(target + k * width, scale).Fill(value);
            }
        }

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(image),
            BitmapPixelFormat.Gray8, width, height);
        var read = await engine.RecognizeAsync(bitmap).AsTask(ct);
        return MatchExactRailName(read?.Text, catalog);
    }

    internal static TftTraitCatalogItem? MatchExactRailName(string? raw, IReadOnlyList<TftTraitCatalogItem> catalog)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.IndexOfAny(['+', '＋', '★', '☆', '>']) >= 0) return null;
        var norm = TftAugmentText.Normalize(raw);
        if (norm.Length < 2) return null;
        // The active Windows engine already selected this locale's catalog.
        // Do not let a clipped Traditional “編舞者” match the shorter cross-locale
        // “舞者” alias of Slayer, or quietly map a character-looking suffix.
        var distinct = catalog.Where(t => TftAugmentText.Normalize(t.Name) == norm ||
                (t is { Locale: "zh_TW", ApiName: "DA_Bodyguard19" } && norm == "保鏢"))
            .DistinctBy(t => t.ApiName, StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return distinct.Length == 1 ? distinct[0] : null;
    }

    private static int MedianRail(byte[] frame, int left, int top, int right, int bottom)
    {
        Span<int> bins = stackalloc int[256];
        bins.Clear();
        for (var y = top; y <= bottom; y++)
        for (var x = left; x <= right; x++) bins[frame[y * CropWidth + x]]++;
        var half = ((right - left + 1) * (bottom - top + 1) + 1) / 2;
        for (var val = 0; val < bins.Length; val++)
        {
            half -= bins[val];
            if (half <= 0) return val;
        }
        return 255;
    }
}
