using System.Text.RegularExpressions;

namespace OwlRec.Core.Games;

internal static class TftTraitOverflowReader
{
    private static readonly Regex MarkerText = new(@"\A([1-9]|1[0-5])\s*\+\z", RegexOptions.CultureInvariant);

    // FFmpeg's normalized 1080p sidebar crop starts at x=76, y=215. These are
    // physical OCR bounds in that crop after reversing tile scale/padding.
    internal readonly record struct Bounds(double Left, double Top, double Right, double Bottom);
    internal readonly record struct Marker(int Count, Bounds Box);
    internal readonly record struct Trait(string ApiName, Bounds Box, bool HasCount);
    internal readonly record struct Frame(double OffsetSeconds, int? Count);

    internal static Marker? ParseMarker(string text, Bounds box)
    {
        var match = MarkerText.Match(text.Trim());
        if (!match.Success || box.Left is < 0 or > 116 || box.Right > 150 ||
            box.Right - box.Left is < 8 or > 54 || box.Top < 0 || box.Bottom > 620 ||
            box.Bottom - box.Top is < 6 or > 38) return null;
        return int.TryParse(match.Groups[1].Value, out var count) ? new(count, box) : null;
    }

    internal static int? ReadFrame(IEnumerable<Marker> markers, IReadOnlyList<Trait> traits)
    {
        // Establish the sidebar with at least two distinct exact-name HUD rows and
        // a readable numeric row. A nearby digit outside these rows is not evidence.
        if (traits.Select(t => t.ApiName).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() < 2 ||
            !traits.Any(t => t.HasCount)) return null;
        var bottomRow = traits.Max(t => t.Box.Bottom);
        var leftEdge = traits.Min(t => t.Box.Left);
        var valid = markers.Where(m => m.Box.Top - bottomRow is >= 1 and <= 72 &&
            m.Box.Left - leftEdge is >= -88 and <= 32).Select(m => m.Count).Distinct().Take(2).ToArray();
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
