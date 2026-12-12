using System.Runtime.InteropServices;
using OwlRec.Core.Plugins;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    private const int StripWidth = 128, StripHeight = 36;

    private static byte[] ShortLabelCrop(byte[] frame, int slot)
    {
        var pixels = new byte[StripWidth * StripHeight];
        var left = FirstSlotX + SlotStride * slot + NameOffsetX + 3;
        for (int y = 0; y < StripHeight; y++)
            Array.Copy(frame, (NameY + 6 + y) * CropWidth + left, pixels, y * StripWidth, StripWidth);
        return pixels;
    }

    // Only try isolated 1–3 character labels. Reject longer words rather
    // than silently cropping a longer name down to another valid unit.
    internal static int ShortLabelWidth(byte[] strip)
    {
        if (strip.Length != StripWidth * StripHeight) return 0;
        int ink = 0, right = 0;
        for (int x = 0; x < StripWidth; x++)
        {
            int count = 0;
            for (int y = 4; y < 28; y++)
                if (strip[y * StripWidth + x] >= 165) count++;
            ink += count;
            if (count >= 2) right = x;
        }
        if (ink < 75 || right < 12 || right > 65) return 0;
        return right <= 44 ? 52 : 72;
    }

    internal static TftChampionInfo? MatchShortLabel(string text, int width, TftShopChampionMatcher catalog)
    {
        var line = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        if (line.Length is not (4 or 8 or 12) || line.Any(c => c is < '\u3400' or > '\u9fff')) return null;
        var word = line[..(line.Length / 4)];
        if ((width == 72) != (word.Length == 3) || string.Concat(Enumerable.Repeat(word, 4)) != line) return null;
        return catalog.MatchRecovery(TftShopChampionMatcher.Parse(word));
    }

    // WinRT often ignores a one-word crop. Tiling makes it a line of text;
    // four tiles still represent just ONE observation of the source frame.
    private static async Task<TftChampionInfo?> ReadShortLabelAsync(byte[] strip, int width,
        OcrEngine engine, TftShopChampionMatcher catalog, CancellationToken ct)
    {
        var w = (width * 4 + 24) * 2;
        var h = StripHeight * 2;
        var pixels = new byte[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 24; x < w - 24; x++)
        {
            var value = strip[(y / 2) * StripWidth + (x / 2 - 12) % width];
            pixels[y * w + x] = (byte)Math.Clamp((value - 110) * 3, 0, 255);
        }
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(pixels),
            BitmapPixelFormat.Gray8, w, h);
        var result = await engine.RecognizeAsync(bitmap).AsTask(ct);
        return MatchShortLabel(result.Text, width, catalog);
    }

    private static async Task RecoverShortLabelsAsync(List<MutableShopFrame> frames,
        (string Locale, OcrEngine Engine)[] engines, TftShopChampionCatalogs catalogs, CancellationToken ct)
    {
        var remaining = 80;
        foreach (var shop in frames)
        {
            if (shop.ShortLabels is null || shop.ShopLocale is not { } locale ||
                catalogs.Find(locale) is not { } catalog) continue;
            var engine = engines.First(e => e.Locale == locale).Engine;
            foreach (var (slot, first, second) in shop.ShortLabels)
            {
                ct.ThrowIfCancellationRequested();
                if (shop.RereadConflicts?.Contains(slot) == true ||
                    shop.OriginalOffers?.Any(c => c.Slot == slot + 1) == true ||
                    shop.RecoveredDisplaySlots?.Any(c => c.Slot == slot + 1) == true) continue;
                var width = ShortLabelWidth(first);
                if (width == 0 || width != ShortLabelWidth(second)) continue;
                if (remaining-- == 0) return;
                try
                {
                    var a = await ReadShortLabelAsync(first, width, engine, catalog, ct);
                    if (a == null) continue;
                    var b = await ReadShortLabelAsync(second, width, engine, catalog, ct);
                    if (a.Id != b?.Id) continue;
                    (shop.OriginalOffers ??= []).Add(new(slot + 1, a.Name, a.Cost, false,
                        ExactChampionId: a.Id, SameShopOcrConfirmed: true));
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ExternalException)
                {
                    // A failed optional read cannot discard the rest of the recording.
                }
            }
        }
    }
}
