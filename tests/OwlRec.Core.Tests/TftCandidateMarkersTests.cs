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
        Assert.Equal(3, TftCandidateMarkers.Count((x, y) => pixels[x, y]));
        Assert.Equal(0, TftCandidateMarkers.Count((_, _) => true));
        Assert.Equal(0, TftCandidateMarkers.Count((_, _) => false));
    }

    [Fact]
    public void OnlyReportsStablePlausibleCounts()
    {
        Assert.Empty(TftCandidateMarkers.Caption(4, 3));
        Assert.Empty(TftCandidateMarkers.Caption(2, 2));
        Assert.Empty(TftCandidateMarkers.Caption(8, 8));
        Assert.Contains("25%", TftCandidateMarkers.Caption(4, 4));
    }
}
