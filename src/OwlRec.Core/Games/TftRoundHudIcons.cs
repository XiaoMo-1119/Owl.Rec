using System.Numerics;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

// Passive screen pixels only. Stage OCR and the yellow current slot must independently
// agree on where the previous slot is. Red artwork cannot distinguish loss from draw.
internal static class TftRoundHudIcons
{
    // Normalized 12x12 silhouettes of the Set 19 combat and augment glyphs.
    private static readonly int[] Combat = [0x402, 0xE97, 0x7FE, 0x39C, 0x7EE, 0x2E4, 0x070, 0x378, 0x79E, 0xF8F, 0xF0F, 0xE03];
    private static readonly int[] Augment = [0x07E, 0x07F, 0x063, 0x663, 0xF63, 0x77F, 0x77F, 0x77F, 0x37F, 0x300, 0x3F8, 0x180];

    internal readonly record struct Frame(byte[] Bgra, int Width, int Height, int ClientHeight);
    private readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left + 1;
        public int Height => Bottom - Top + 1;
        public double X => (Left + Right) / 2d;
        public double Y => (Top + Bottom) / 2d;
    }
    private enum Ink : byte { Other, Gold, Blue, Red }

    internal static TimelineEventType? ReadPrevious(Frame frame, int stage, int current)
    {
        var (pixels, width, height, clientHeight) = frame;
        if (stage is < 2 or > 8 || current is not (2 or 3 or 4 or 6 or 7) ||
            width is < 100 or > 3840 || height is < 24 or > 120 || clientHeight is < 600 or > 2600 ||
            pixels.Length != width * height * 4) return null;

        var unit = clientHeight / 1080d;
        var middle = (width - 1) / 2d;
        var pitch = 32.2 * unit;
        var halfRail = (int)Math.Ceiling(pitch * 4.3);
        var cap = Math.Min(height, (int)Math.Ceiling(34 * unit));
        var mask = new Ink[width * cap];
        int left = Math.Max(0, (int)middle - halfRail), right = Math.Min(width - 1, (int)middle + halfRail);
        // The augment selection overlay dims the entire round bar. Only adjust
        // brightness floors when the independently located current augment has
        // enough dim gold pixels and no bright core. Chroma, silhouette, slot
        // geometry, uniqueness and temporal confirmation are never relaxed.
        bool dim = (stage, current) is (3, 2) or (4, 2) &&
            HasDimAugmentExposure(pixels, width, cap, middle, unit);
        int goldR = dim ? 67 : 100, goldG = dim ? 49 : 74, redR = dim ? 39 : 58;
        int blueG = dim ? 36 : 54, blueB = dim ? 33 : 50;
        for (var y = 1; y < cap; y++)
        for (var x = left; x <= right; x++)
        {
            var i = (y * width + x) * 4;
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            mask[y * width + x] = r > goldR && g > goldG && r > g && g * 10 > b * 18 ? Ink.Gold :
                r > redR && r * 4 > g * 7 && r * 4 > b * 5 ? Ink.Red :
                g > blueG && b > blueB && g * 20 > r * 31 && b * 20 > r * 31 ? Ink.Blue : Ink.Other;
        }

        var gold = FindBoxes(mask, width, cap, left, right, Ink.Gold, unit)
            .Where(box => IsGlyph(box, unit) && box.Y >= 11 * unit && box.Y <= 23 * unit).ToArray();
        if (gold.Length != 1) return null;
        var active = gold[0];
        if ((current is 2 or 3 or 6) && Score(mask, width, active, Ink.Gold,
            (stage, current) is (3, 2) or (4, 2) ? Augment : Combat) < 0.68) return null;

        var activeOffset = current - 4;
        if (activeOffset == 0)
        {
            if (Math.Abs(active.X - middle) > 4 * unit) return null;
        }
        else
        {
            pitch = (active.X - middle) / activeOffset;
            if (pitch < 25 * unit || pitch > 40 * unit) return null;
        }
        var previousX = active.X - pitch;
        var tolerance = (activeOffset == 0 ? 7 : 4) * unit;
        var localLeft = Math.Max(left, (int)Math.Floor(previousX - tolerance - 13 * unit));
        var localRight = Math.Min(right, (int)Math.Ceiling(previousX + tolerance + 13 * unit));
        if (localLeft >= localRight) return null;
        var template = (stage, current - 1) is (2, 1) or (3, 2) or (4, 2) ? Augment : Combat;
        var blue = Matches(Ink.Blue);
        var red = Matches(Ink.Red);
        if (blue + red != 1) return null;
        return blue == 1 ? TimelineEventType.TftRoundHudWin : TimelineEventType.TftRoundNonWin;

        int Matches(Ink color) => FindBoxes(mask, width, cap, localLeft, localRight, color, unit).Count(box =>
            IsGlyph(box, unit) && Math.Abs(box.X - previousX) <= tolerance && Math.Abs(box.Y - active.Y) <= 3.5 * unit &&
            Score(mask, width, box, color, template) >= 0.69);
    }

    private static bool HasDimAugmentExposure(byte[] pixels, int width, int height, double middle, double unit)
    {
        // Round two is two slots left of center. Allow the same 25–40 px
        // pitch as the full geometry check plus the glyph's half-width.
        int left = Math.Max(0, (int)(middle - 89 * unit)), right = Math.Min(width - 1, (int)(middle - 41 * unit));
        int top = Math.Max(1, (int)(9 * unit)), bottom = Math.Min(height - 1, (int)(24 * unit));
        int dimGold = 0;
        for (var y = top; y <= bottom; y++)
        for (var x = left; x <= right; x++)
        {
            var i = (y * width + x) * 4;
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            if (r < 80 || g < 57 || r <= g || g < 2 * b) continue;
            if (r >= 155) return false;
            dimGold++;
        }
        return dimGold >= 32 * unit * unit;
    }

    private static bool IsGlyph(Box box, double unit) =>
        box.Width >= 9 * unit && box.Width <= 23 * unit && box.Height >= 9 * unit && box.Height <= 24 * unit &&
        box.Width >= box.Height * 0.64 && box.Width <= box.Height * 1.45;

    // Join the small disconnected pieces of the same glyph, but separate a
    // timer underline/active arrow on a different row and any neighboring cell.
    private static IEnumerable<Box> FindBoxes(Ink[] mask, int width, int height, int left, int right, Ink color, double unit)
    {
        var columns = new bool[right - left + 1];
        for (var y = 0; y < height; y++)
        for (var x = left; x <= right; x++)
            columns[x - left] |= mask[y * width + x] == color;
        var gap = Math.Max(1, (int)Math.Round(2 * unit));
        for (var start = 0; start < columns.Length; start++)
        {
            if (!columns[start]) continue;
            var end = start;
            for (var col = start + 1; col < columns.Length && col - end <= gap + 1; col++)
                if (columns[col]) end = col;
            var columnLeft = left + start;
            var columnRight = left + end;
            start = end;
            var rows = new bool[height];
            for (var y = 0; y < height; y++)
            for (var x = columnLeft; x <= columnRight; x++)
                rows[y] |= mask[y * width + x] == color;
            for (var first = 0; first < height; first++)
            {
                if (!rows[first]) continue;
                var last = first;
                for (var row = first + 1; row < height && row - last <= 2; row++)
                    if (rows[row]) last = row;
                var min = columnRight;
                var max = columnLeft;
                for (var y = first; y <= last; y++)
                for (var x = columnLeft; x <= columnRight; x++)
                {
                    if (mask[y * width + x] != color) continue;
                    min = Math.Min(min, x);
                    max = Math.Max(max, x);
                }
                yield return new Box(min, first, max, last);
                first = last;
            }
        }
    }

    private static double Score(Ink[] mask, int width, Box box, Ink color, int[] template)
    {
        Span<uint> rows = stackalloc uint[12];
        rows.Clear();
        int actualCount = 0, referenceCount = 0;
        var intersection = 0;
        for (var y = 0; y < 12; y++)
        {
            var offset = (box.Top + (2 * y + 1) * box.Height / 24) * width + box.Left;
            for (var x = 0; x < 12; x++)
                if (mask[offset + (2 * x + 1) * box.Width / 24] == color) rows[y] |= 1u << x;
            actualCount += BitOperations.PopCount(rows[y]);
            referenceCount += BitOperations.PopCount((uint)template[y]);
            intersection += BitOperations.PopCount(rows[y] & (uint)template[y]);
        }
        // A filled bright square or text stripe is not a glyph. Give a small
        // allowance for compression/scale moving glyph edges by one grid cell.
        if (actualCount * 10 < referenceCount * 7 || actualCount * 10 > referenceCount * 13) return 0;
        int nearActual = 0, nearReference = 0;
        for (var y = 0; y < 12; y++)
        {
            var actual = rows[y];
            var expected = (uint)template[y];
            uint atEdges = (actual << 1) | (actual >> 1) | actual;
            uint refEdges = (expected << 1) | (expected >> 1) | expected;
            if (y > 0) { atEdges |= rows[y - 1]; refEdges |= (uint)template[y - 1]; }
            if (y < 11) { atEdges |= rows[y + 1]; refEdges |= (uint)template[y + 1]; }
            nearActual += BitOperations.PopCount(actual & refEdges);
            nearReference += BitOperations.PopCount(expected & atEdges);
        }
        var exact = (double)intersection / (actualCount + referenceCount - intersection);
        var tolerant = Math.Min((double)nearActual / actualCount, (double)nearReference / referenceCount);
        return exact >= 0.55 && tolerant >= 0.85 ? 0.65 * exact + 0.35 * tolerant : 0;
    }
}

internal sealed class TftRoundHudOutcomeTracker
{
    private (int Stage, int Current, TimelineEventType Type, DateTimeOffset At)? _pending;
    private readonly HashSet<(int Stage, int Previous, TimelineEventType Type)> _sent = [];

    internal void Reset()
    {
        _pending = null;
        _sent.Clear();
    }

    internal TimelineEventType? Observe(int stage, int current, TimelineEventType? type, DateTimeOffset now)
    {
        if (type is not (TimelineEventType.TftRoundHudWin or TimelineEventType.TftRoundNonWin))
        {
            _pending = null;
            return null;
        }

        if (_pending is { } pending && now <= pending.At) return null;
        var confirmed = _pending is { } prior && prior.Stage == stage && prior.Current == current && prior.Type == type &&
            now - prior.At <= TimeSpan.FromSeconds(5);
        _pending = (stage, current, type.Value, now);
        return confirmed && _sent.Add((stage, current - 1, type.Value)) ? type : null;
    }
}
