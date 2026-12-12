using OwlRec.App.Overlay;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftCandidateMarkersTests
{
    [Fact]
    public void CountsSwordsAcrossLocalPortraitButIgnoresPlainBackground()
    {
        var pixels = new bool[TftCandidateMarkers.Width, TftCandidateMarkers.Height];
        foreach (var y in new[] { 12, 12 + 80 * 3, 23 + 80 * 7 })
        for (int i = -4; i <= 4; i++)
        {
            pixels[9 + i, y + i] = true;
            pixels[9 + i, y - i] = true;
        }
        Assert.Equal(new[] {12, 252, 583}, TftCandidateMarkers.FindCenters((x, y) => pixels[x, y]));
        Assert.Empty(TftCandidateMarkers.FindCenters((_, _) => true));
        Assert.Empty(TftCandidateMarkers.FindCenters((_, _) => false));
    }

    [Fact]
    public void OnlyReportsStablePlausibleCounts()
    {
        int[] rows = [12, 252, 583];
        Assert.Empty(TftCandidateMarkers.Caption([], rows));
        Assert.Empty(TftCandidateMarkers.Caption([12, 332, 583], rows));
        Assert.Empty(TftCandidateMarkers.Caption([12, 583], [12, 583]));
        Assert.Empty(TftCandidateMarkers.Caption(new int[8], new int[8]));
        Assert.StartsWith("≈33", TftCandidateMarkers.Caption(rows, rows));
        Assert.Equal("≈25%", TftCandidateMarkers.Caption([12, 92, 252, 583], [12, 92, 252, 583]));
    }
}
