using System.Text.RegularExpressions;
using System.Text;

namespace OwlRec.Core.Games;

internal static class TftTraitOverflowReader
{
    private static readonly Regex MarkerText = new(@"\A(?:\+\s*([1-9]|1[0-5])|([1-9]|1[0-5])\s*\+)\z", RegexOptions.CultureInvariant);

    // FFmpeg's normalized 1080p sidebar crop starts at x=76, y=215. These are
    // physical OCR bounds in that crop after reversing tile scale/padding.
    internal readonly record struct Bounds(double Left, double Top, double Right, double Bottom);
    internal readonly record struct Marker(int Count, Bounds Box, bool IconLane = false);
    internal readonly record struct Trait(string ApiName, Bounds Box, bool HasCount);
    internal readonly record struct Frame(double OffsetSeconds, int? Count);

    internal static Marker? ParseMarker(string text, Bounds box, bool iconLane = false)
    {
        var match = MarkerText.Match(text.Trim().Normalize(NormalizationForm.FormKC));
        var iconCenter = (box.Left + box.Right) / 2;
        if (!match.Success || !double.IsFinite(box.Left) || !double.IsFinite(box.Right) ||
            !double.IsFinite(box.Top) || !double.IsFinite(box.Bottom) ||
            (iconLane ? iconCenter is < -66 or > 28 : box.Left is < 0 or > 116 || box.Right > 150) ||
            box.Right - box.Left is < 8 or > 54 || box.Top < 0 || box.Bottom > 740 ||
            box.Bottom - box.Top is < 6 or > 38) return null;
        var digits = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return int.TryParse(digits, out var count) ? new(count, box, iconLane) : null;
    }

    internal static int? ReadFrame(IEnumerable<Marker> markers, IReadOnlyList<Trait> traits)
    {
        // A below-list icon-column badge can be separated from visible labels by
        // empty icon rows; two exact labels establish the HUD even when counts fail OCR.
        if (traits.Select(t => t.ApiName).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() < 2) return null;
        var bottomRow = traits.Max(t => t.Box.Bottom);
        var leftEdge = traits.Min(t => t.Box.Left);
        var hasMeasuredRow = traits.Any(t => t.HasCount);
        var hasAlignedRows = traits.Any(a => traits.Any(b =>
            !string.Equals(a.ApiName, b.ApiName, StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(a.Box.Left - b.Box.Left) <= 44 && Math.Abs(a.Box.Top - b.Box.Top) is >= 18 and <= 164));
        var valid = markers.Where(m => m.IconLane
                ? hasAlignedRows && m.Box.Top - bottomRow is >= 10 and <= 420 && (m.Box.Left + m.Box.Right) / 2 <= leftEdge - 8
                : hasMeasuredRow && m.Box.Top - bottomRow is >= 1 and <= 72 && m.Box.Left - leftEdge is >= -88 and <= 32)
            .Select(m => m.Count).Distinct().Take(2).ToArray();
        return valid.Length == 1 ? valid[0] : null;
    }

    internal static int? ConfirmFinalMarker(IReadOnlyList<Frame> finalReadableFrames, double scanEnd)
    {
        // Contrast/language/tile repeats in one frame are not corroboration. Require
        // the same exact value on the last two readable images close to each other.
        if (finalReadableFrames.Count < 2 || !double.IsFinite(scanEnd)) return null;
        var last = finalReadableFrames[^1];
        var prior = finalReadableFrames[^2];
        return last.Count is >= 1 and <= 15 && last.Count == prior.Count &&
            last.OffsetSeconds - prior.OffsetSeconds is > 0 and <= 12 &&
            scanEnd - last.OffsetSeconds is >= 0 and <= 24 ? last.Count : null;
    }
}
