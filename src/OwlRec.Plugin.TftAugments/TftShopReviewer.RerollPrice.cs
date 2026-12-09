using System.Text;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using Windows.Media.Ocr;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    // The same 1920x1080 normalized rectangle used by MapScreenPointToShopAction
    // for the lower reroll button (not Buy XP or the first shop card).
    private const int RerollPriceX = 10, RerollPriceY = 125, RerollPriceW = 202, RerollPriceH = 76;
    private const int MaxRerollPriceReads = 72;
    private const string RefreshText = @"(?:refresh|reroll|刷新商店|刷新|重抽|重新抽牌|重新整理|重骰)";
    private const string HotkeySuffix = @"(?:\s*\([A-Za-z]\)|\s*\[[A-Za-z]\])?";
    private static readonly Regex RerollPriceText = new(
        "^" + RefreshText + HotkeySuffix + @"\s*(?<price>[02]|free|免費|免费)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FreeRerollText = new(
        @"^(?:free\s+|免費\s*|免费\s*)" + RefreshText + HotkeySuffix + "$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // No guessed 0 from an unread price, no bare numeral, no number from Buy XP.
    internal static int? DecodeRerollButtonPrice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 80) return null;
        var normalized = Regex.Replace(text.Normalize(NormalizationForm.FormKC).Trim(), @"\s+", " ");
        if (FreeRerollText.IsMatch(normalized)) return 0;
        var match = RerollPriceText.Match(normalized);
        return match.Success ? match.Groups["price"].Value == "2" ? 2 : 0 : null;
    }

    private sealed class RerollPriceProbe(IReadOnlyList<TftShopActionHint> hints, double beforeUpgrade)
    {
        private readonly double[] _buttons = hints.Where(hint => double.IsFinite(hint.OffsetSeconds) &&
                hint.OffsetSeconds > 0 && hint.OffsetSeconds < beforeUpgrade &&
                string.Equals(hint.Action, "reroll", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(hint.Source, "key", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(hint.Source, "click", StringComparison.OrdinalIgnoreCase)))
            .Select(hint => hint.OffsetSeconds).Distinct().Order().ToArray();
        private int _attempts;
        internal Dictionary<double, TftShopLuckAnalyzer.ButtonPrice> Evidence { get; } = [];

        internal async Task TryReadAsync(double offset, byte[] frame, OcrEngine engine, CancellationToken ct)
        {
            if (_attempts >= MaxRerollPriceReads || _buttons.Length == 0) return;
            var next = Array.BinarySearch(_buttons, offset);
            next = next < 0 ? ~next : next + 1;
            if (next >= _buttons.Length || _buttons[next] - offset > .55 || Evidence.ContainsKey(_buttons[next]))
                return;
            _attempts++;
            try
            {
                var text = await OcrCropUpscaled2xAsync(frame, RerollPriceX, RerollPriceY, RerollPriceW, RerollPriceH, engine, ct);
                if (DecodeRerollButtonPrice(text) is int gold)
                {
                    // Read the economy HUD from the same frame as the exact
                    // button. These optional reads don't alter normal shop OCR.
                    var balance = await OcrGoldAsync(frame, engine, ct);
                    var level = await OcrLevelAsync(frame, engine, ct);
                    var xp = await OcrXpAsync(frame, engine, ct);
                    var reading = new TftShopLuckAnalyzer.ButtonPrice(offset, gold, balance, level, xp?.Cur, xp?.Max);
                    Evidence.Add(_buttons[next], reading);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or
                System.Runtime.InteropServices.ExternalException)
            {
                // The optional cost crop cannot fail the main shop analysis.
            }
        }
    }
}
