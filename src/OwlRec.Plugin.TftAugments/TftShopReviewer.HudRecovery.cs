using System.Globalization;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    internal sealed class HudRecoveryBudget(double duration, IReadOnlyList<double> boundaries)
    {
        // Reserve a share for D/clicks and stage transitions, even late in the match.
        // Hard cap: four quarters × (four ordinary + twelve priority OCR calls).
        private readonly int[] _general = new int[4], _priority = new int[4];
        private readonly double[] _boundaries = boundaries.Where(double.IsFinite).Order().ToArray();

        internal bool Spend(double offset)
        {
            if (!double.IsFinite(duration) || duration <= 0 || !double.IsFinite(offset) || offset < 0 || offset > duration)
                return false;
            var quarter = Math.Min(3, (int)(offset / duration * 4));
            var n = Array.BinarySearch(_boundaries, offset);
            var pos = n >= 0 ? n : ~n;
            var near = pos < _boundaries.Length && _boundaries[pos] - offset <= 1.5 ||
                pos > 0 && offset - _boundaries[pos - 1] <= 1.5;
            if (near && _priority[quarter] < 12) { _priority[quarter]++; return true; }
            if (_general[quarter] >= 4) return false;
            _general[quarter]++; return true;
        }
    }

    internal static int? ParseStandaloneGold(string? text)
    {
        text = text?.Trim();
        return text?.Length is >= 1 and <= 3 && (text.Length == 1 || text[0] != '0') &&
            text.All(char.IsAsciiDigit) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n : null;
    }

    internal static (int Cur, int Max)? ParseStandaloneXp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 24 ||
            !Regex.IsMatch(text.Trim(), @"^[0-9]{1,3}\s*/\s*[0-9]{1,3}$", RegexOptions.CultureInvariant))
            return null;
        return TryParseXpCounter(text, out var xp) ? xp : null;
    }

    private static async Task<string> OcrGoldLargeAsync(byte[] frame, OcrEngine engine, CancellationToken ct)
    {
        // Keep the complete horizontal balance field, including all possible digits.
        // Slightly different vertical padding and 3× scaling help WinRT read a
        // small isolated digit that the usual 2× HUD crop returns blank for.
        const int y0 = 2, height = 41, scale = 3, width = GoldW * scale;
        var pixels = new byte[width * height * scale];
        for (var y = 0; y < height; y++)
        {
            int src = (y0 + y) * CropWidth + GoldX, dst = y * scale * width;
            for (var x = 0; x < GoldW; x++)
                pixels[dst + x * scale] = pixels[dst + x * scale + 1] = pixels[dst + x * scale + 2] = frame[src + x];
            Buffer.BlockCopy(pixels, dst, pixels, dst + width, width);
            Buffer.BlockCopy(pixels, dst, pixels, dst + 2 * width, width);
        }
        using var bmp = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(pixels),
            BitmapPixelFormat.Gray8, width, height * scale);
        return (await engine.RecognizeAsync(bmp).AsTask(ct))?.Text ?? string.Empty;
    }
}
