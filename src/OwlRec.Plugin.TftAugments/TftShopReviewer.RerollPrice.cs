using System.Text;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using Windows.Media.Ocr;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    // Exclude the arrow and the independent counter on the right of the button.
    private const int PriceLabelX = 26, PriceLabelY = 134, PriceLabelW = 105, PriceLabelH = 63;
    private const int MaxRerollPriceReads = 72;
    private const string RefreshText = @"(?:refresh|reroll|刷新商店|刷新|重抽|重新抽牌|重新整理|重骰)";
    private const string HotkeySuffix = @"(?:\s*\([A-Za-z]\)|\s*\[[A-Za-z]\])?";
    // WinRT separates Chinese OCR words (e.g. "重 抽") and can emit a
    // comma or middle dot for the coin next to the amount. Accept it only at that
    // exact position; never strip arbitrary characters from a numeric price.
    private static readonly Regex BetweenHan = new(@"(?<=[\u3400-\u9fff])\s+(?=[\u3400-\u9fff])",
        RegexOptions.CultureInvariant);
    private static readonly Regex RerollPriceText = new(
        "^" + RefreshText + HotkeySuffix + @"\s*[,·・]?\s*(?<price>[02]|free|免費|免费)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FreeRerollText = new(
        @"^(?:free\s+|免費\s*|免费\s*)" + RefreshText + HotkeySuffix + "$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // No guessed 0 from an unread price, no bare numeral, no number from Buy XP.
    internal static int? DecodeRerollButtonPrice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 80) return null;
        var normalized = BetweenHan.Replace(text.Normalize(NormalizationForm.FormKC).Trim(), string.Empty);
        if (FreeRerollText.IsMatch(normalized)) return 0;
        var match = RerollPriceText.Match(normalized);
        return match.Success ? match.Groups["price"].Value == "2" ? 2 : 0 : null;
    }

    // Normalized 1080p shop. Only accept the coin + price below the refresh
    // label, never the number of charges beside the refresh arrow. An exact
    // before/after HUD and an isolated input are still required by VerifyPrice.
    internal static int? ReadRerollCoinPrice(byte[] frame)
    {
        if (frame.Length != FrameBytes) return null;
        int Ink(int x, int y, int w, int h, int threshold = 150)
        {
            int n = 0;
            for (int j = y; j < y+h; j++)
            for (int i = x; i < x+w; i++)
                if (frame[j * CropWidth + i] >= threshold) n++;
            return n;
        }

        if (Ink(40, 143, 40, 21) is < 74 or > 530 || Ink(42, 174, 10, 9, 110) is < 23 or > 84 ||
            Ink(53, 172, 5, 14) > 5 || Ink(70, 172, 5, 14) > 5 ||
            Ink(59, 172, 10, 3) < 9 || Ink(59, 183, 10, 3) < 10) return null;
        int left = Ink(59, 178, 3, 5), right = Ink(66, 178, 3, 5);
        int center = Ink(62, 178, 4, 5);
        if (left >= 8 && right >= 8 && center <= 3 && Ink(62, 175, 3, 3) <= 3) return 0;
        if (left <= 3 && right <= 6 && center >= 6 && Ink(60, 184, 9, 2) >= 14) return 2;
        return null;
    }

    internal readonly record struct FrameEconomy(int? Gold, int? Level, (int Cur, int Max)? Xp);

    private static async Task<FrameEconomy> ReadFrameEconomyAsync(byte[] frame, OcrEngine engine, CancellationToken ct,
        HudRecoveryBudget budget, double offset, OcrEngine? numericEngine)
    {
        var gold = await OcrGoldAsync(frame, engine, ct);
        var level = await OcrLevelAsync(frame, engine, ct);
        // The XP counter is digits and a slash in every locale. The localized
        // shop-name recognizer often turns that slash into a CJK character.
        // Read the isolated numeric field with the installed English engine
        // before falling back to the localized or wider HUD reading.
        var xp = numericEngine is not null
            ? ParseStandaloneXp(await OcrCropUpscaled2xAsync(frame, XpX, XpY, XpW, XpH, numericEngine, ct)) : null;
        xp ??= await OcrXpAsync(frame, engine, ct, skipIsolated: ReferenceEquals(engine, numericEngine));
        // Do not borrow the last known balance or guess a missing slash. Retry only
        // the exact same decoded frame; successful first-pass readings are untouched.
        try
        {
            if (gold is null && budget.Spend(offset))
                gold = ParseStandaloneGold(await OcrGoldLargeAsync(frame, engine, ct));
            if (xp is null && numericEngine is not null && !ReferenceEquals(engine, numericEngine) && budget.Spend(offset))
            {
                var text = await OcrCropUpscaled2xAsync(frame, LevelX, LevelY, XpX + XpW - LevelX, LevelH, numericEngine, ct);
                xp = ParseStandaloneXp(text);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            // An optional retry cannot fail the ordinary HUD analysis.
        }
        return new(gold, level, xp);
    }

    // A single decoded frame is held by the scanner until all its consumers
    // finish. Match the engine by instance and memoize only completed reads.
    internal sealed class PerFrameEconomyRead<TEngine>(Func<TEngine, CancellationToken, Task<FrameEconomy>> read)
        where TEngine : class
    {
        private readonly Dictionary<TEngine, FrameEconomy> _observed = new(ReferenceEqualityComparer.Instance);

        internal async ValueTask<FrameEconomy> ReadAsync(TEngine engine, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (_observed.TryGetValue(engine, out var cached)) return cached;
            var reading = await read(engine, ct);
            ct.ThrowIfCancellationRequested();
            _observed.Add(engine, reading);
            return reading;
        }
    }

    private sealed class RerollPriceProbe(IReadOnlyList<TftShopActionHint> hints, double clipEnd)
    {
        private readonly double[] _buttons = hints.Where(hint => double.IsFinite(hint.OffsetSeconds) &&
                hint.OffsetSeconds > 0 && hint.OffsetSeconds < clipEnd &&
                string.Equals(hint.Action, "reroll", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(hint.Source, "key", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(hint.Source, "click", StringComparison.OrdinalIgnoreCase)))
            .Select(hint => hint.OffsetSeconds).Distinct().Order().ToArray();
        private int _attempts;
        private readonly HashSet<double> _ocrAttempts = [];
        internal Dictionary<double, TftShopLuckAnalyzer.ButtonPrice> Evidence { get; } = [];

        internal double? FindCandidate(double offset)
        {
            if (_buttons.Length == 0) return null;
            var next = Array.BinarySearch(_buttons, offset);
            next = next < 0 ? ~next : next + 1;
            // The next price can change with every reroll. The prior shop's
            // stale button is especially common during a burst of key presses.
            return next >= _buttons.Length || _buttons[next] - offset > .22 ||
                (next > 0 && offset - _buttons[next - 1] < .30) || Evidence.ContainsKey(_buttons[next])
                ? null : _buttons[next];
        }

        internal async Task TryReadAsync(double offset, double button, byte[] frame, OcrEngine engine,
            OcrEngine? alternate, PerFrameEconomyRead<OcrEngine> economy, CancellationToken ct)
        {
            try
            {
                async Task<int?> ReadPriceAsync(OcrEngine reader) => DecodeRerollButtonPrice(
                    await OcrCropUpscaled2xAsync(frame, PriceLabelX, PriceLabelY, PriceLabelW, PriceLabelH, reader, ct));
                var price = ReadRerollCoinPrice(frame);
                if (price is null)
                {
                    // Spend at most one OCR retry per action. Later frames can
                    // still recover the price visually after the OCR budget runs out.
                    if (_attempts >= MaxRerollPriceReads || !_ocrAttempts.Add(button)) return;
                    _attempts++;
                    price = await ReadPriceAsync(engine);
                }
                if (price is null && alternate is not null && !ReferenceEquals(alternate, engine))
                    price = await ReadPriceAsync(alternate);
                if (price is int gold)
                {
                    // Read the economy HUD from the same frame as the exact button.
                    // An ordinary HUD poll here can reuse it without borrowing data from another frame.
                    var (balance, level, xp) = await economy.ReadAsync(engine, ct);
                    var reading = new TftShopLuckAnalyzer.ButtonPrice(offset, gold, balance, level, xp?.Cur, xp?.Max);
                    Evidence.Add(button, reading);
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
