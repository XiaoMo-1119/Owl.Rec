namespace OwlRec.App.Overlay;

// Narrow strip centered on the crossed swords below each opponent's HP.
// Never identify players or carry evidence from one round into another.
internal static class TftCandidateMarkers
{
    internal const int Width = 18, Height = 660;

    internal static int Count(Func<int, int, bool> bright)
    {
        int count = 0;
        for (int row = 0; row < 8; row++)
        {
            // Rows below the local player's larger portrait shift down by 11px.
            int top = 12 + 80 * row;
            if (Match(top) || Match(top + 11)) count++;
        }
        return count;

        bool Match(int y)
        {
            for (int cy = y - 2; cy <= y + 2; cy++)
            for (int cx = 8; cx <= 10; cx++)
            {
                if (!bright(cx, cy) || bright(cx, cy - 4) || bright(cx, cy + 4)) continue;
                int corners = 0;
                for (int dx = -1; dx <= 1; dx += 2)
                for (int dy = -1; dy <= 1; dy += 2)
                {
                    int ink = 0;
                    for (int i = 3; i <= 4; i++)
                    for (int j = 3; j <= 4; j++)
                        if (bright(cx + dx * i, cy + dy * j)) ink++;
                    if (ink >= 2) corners++;
                }
                if (corners == 4 && bright(cx - 2, cy + 2) && bright(cx + 2, cy - 2)) return true;
            }
            return false;
        }
    }

    internal static string Caption(int previous, int current) =>
        current == previous && current is >= 3 and <= 7
            ? $"1 / {current}  ≈  {100d / current:0.#}%" : "";
}
