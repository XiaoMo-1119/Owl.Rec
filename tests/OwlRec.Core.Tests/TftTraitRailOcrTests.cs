using OwlRec.Core.Games;
using OwlRec.Core.Plugins;
using Xunit;
using Bounds = OwlRec.Core.Games.TftTraitOverflowReader.Bounds;

namespace OwlRec.Core.Tests;

public sealed class TftTraitRailOcrTests
{
    private const int Width = 225, Height = TftTraitsReviewer.CropHeight;
    private static readonly TftTraitCatalogItem Kda =
        new("DA_KDA19", "K/DA", "zh_TW", null, null, [new(3, 1), new(5, 2), new(7, 3)], ["KDA"]);
    private static readonly TftTraitCatalogItem Bodyguard =
        new("DA_Bodyguard19", "保鑣", "zh_TW", null, null, [new(2, 1), new(4, 2)], []);

    [Fact]
    public void RepeatingChipBandsNeedRealGuttersAndNeverIncludeTrailingStandaloneBadge()
    {
        var frame = Enumerable.Repeat((byte)176, Width * Height).ToArray();
        int[] tops = [46, 84, 122, 160, 198, 236, 274, 312, 350];
        foreach (var top in tops)
            Paint(frame, 22, top, 118, top + 27, 67);
        Paint(frame, 11, 390, 30, 411, 51); // fold marker lives in icon lane, not a chip.
        Paint(frame, 19, 395, 24, 403, 192);
        var found = TftTraitsReviewer.FindTraitRailBands(frame);
        Assert.Equal(tops, found.Select(r => r.Top));
        Assert.All(found, b => Assert.Equal(28, b.Height));
        Assert.Empty(TftTraitsReviewer.FindTraitRailBands(Enumerable.Repeat((byte)80, Width * Height).ToArray()));
    }

    [Fact]
    public void ProductionReadsLeadingCurrentCountButNeverTierTrackNumerals()
    {
        Assert.Equal(4, TftTraitsReviewer.TryExtractExplicitCountNearLine(["4 K/DA 3★/5"], 0, Kda, false));
        Assert.Null(TftTraitsReviewer.TryExtractExplicitCountNearLine(["K/DA 3/5"], 0, Kda, false));
        Assert.Null(TftTraitsReviewer.TryExtractExplicitCountNearLine(["K/DA 3 5 7"], 0, Kda, false));
        Assert.Null(TftTraitsReviewer.TryExtractExplicitCountNearLine(["2+ K/DA"], 0, Kda, false));
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(new(68, 200, 96, 211), null, new(68, 238, 110, 249),
            [("3/5", new Bounds(68, 213, 88, 224))], Kda, allowLowerTrackRatios: false).Count);
        Assert.Equal(4, TftTraitsReviewer.ReadAnchoredRowToken(new(68, 200, 96, 211), null, new(68, 238, 110, 249),
            [("4", new Bounds(38, 207, 44, 218))], Kda, allowLowerTrackRatios: false).Count);
    }

    [Fact]
    public void ProductionPreservesOnlyTheExactCurrentLaneFraction()
    {
        var label = new Bounds(68, 100, 118, 111);
        var next = new Bounds(68, 137, 128, 148);
        var tracks = new List<(string Text, Bounds Box)>();
        TftTraitsReviewer.AddPositionedFractions(
        [
            ("１", new(32, 106, 37, 115)), ("／", new(39, 106, 43, 115)), ("２", new(45, 106, 50, 115)),
            ("保鑣", label)
        ], tracks);
        Assert.Equal("1/2", Assert.Single(tracks).Text);
        Assert.Equal(1, TftTraitsReviewer.ReadAnchoredRowToken(label, null, next, tracks, Bodyguard,
            allowLowerTrackRatios: false).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(label, null, next,
            [("1/2", new Bounds(69, 114, 94, 125))], Bodyguard, allowLowerTrackRatios: false).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(label, null, next,
            [("1/3", new Bounds(32, 106, 50, 115))], Bodyguard, allowLowerTrackRatios: false).Count);
        tracks.Clear();
        TftTraitsReviewer.AddPositionedFractions(
        [
            ("1", new(32, 106, 37, 115)), ("/", new(39, 106, 43, 115)), ("2", new(45, 106, 49, 115)),
            ("/", new(50, 106, 53, 115)), ("4", new(55, 106, 59, 115))
        ], tracks);
        Assert.Empty(tracks);
    }

    [Fact]
    public void IsolatedLabelOcrRequiresExactUniqueIdAndNeverAcceptsTierOrBadge()
    {
        Assert.Same(Kda, TftTraitsReviewer.MatchExactRailName("K / D A", [Kda, Bodyguard]));
        Assert.Same(Bodyguard, TftTraitsReviewer.MatchExactRailName("保 鏢", [Kda, Bodyguard]));
        Assert.Null(TftTraitsReviewer.MatchExactRailName("保", [Kda, Bodyguard]));
        Assert.Null(TftTraitsReviewer.MatchExactRailName("保鑣 2 / 4", [Kda, Bodyguard]));
        Assert.Null(TftTraitsReviewer.MatchExactRailName("2+", [Kda, Bodyguard]));
        Assert.Null(TftTraitsReviewer.MatchExactRailName("K/DA", [Kda, Kda with { ApiName = "Ambiguous" }]));
        TftTraitCatalogItem[] traditional =
        [
            new("DA_Mosher19", "殺戮者", "zh_TW", null, null, [new(2, 1)], ["舞者"]),
            new("DA_Choreographer19", "編舞者", "zh_TW", null, null, [new(2, 1)], [])
        ];
        Assert.Null(TftTraitsReviewer.MatchExactRailName("舞 者", traditional)); // clipped 編舞者 is not Slayer
        Assert.Equal("DA_Choreographer19", TftTraitsReviewer.MatchExactRailName("編 舞 者", traditional)?.ApiName);
    }

    private static void Paint(byte[] frame, int x0, int y0, int x1, int y1, byte value)
    {
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++) frame[y * Width + x] = value;
    }
}
