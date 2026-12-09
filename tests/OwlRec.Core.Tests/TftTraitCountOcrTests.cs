using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Xunit;
using Bounds = OwlRec.Core.Games.TftTraitOverflowReader.Bounds;

namespace OwlRec.Core.Tests;

public sealed class TftTraitCountOcrTests
{
    private const int CropWidth = 225;
    private const int CropHeight = TftTraitsReviewer.CropHeight;
    private static readonly Bounds Label = new(72, 100, 165, 114);
    private static readonly Bounds NextLabel = new(72, 127, 170, 141);
    private static readonly TftTraitCatalogItem[] Traits =
    [new("Jazz", "爵士樂", "zh_TW", null, null, [new(2, 1), new(4, 3)], ["Jazz"] )];

    [Fact]
    public void RowRelativePillFindsFaintGlyphButIgnoresBrighterNeighborAndLabel()
    {
        var frame = Enumerable.Repeat((byte)85, CropWidth * CropHeight).ToArray();
        Paint(frame, 38, 127, 51, 138, 255); // Adjacent row's brighter digit.
        Paint(frame, 74, 103, 86, 113, 230); // The label sits outside the digit lane.
        Assert.Null(TftTraitsReviewer.LocateCountPillGlyph(frame, Label, null, NextLabel, []));

        // Synthetic muted, connected numeral: none of these pixels passes the former 145 floor.
        Paint(frame, 44, 101, 48, 103, 122);
        Paint(frame, 47, 104, 48, 110, 122);
        Paint(frame, 44, 106, 48, 107, 122);
        Paint(frame, 44, 111, 48, 112, 122);
        var glyph = Assert.IsType<TftTraitsReviewer.PillGlyph>(TftTraitsReviewer.LocateCountPillGlyph(frame, Label, null, NextLabel, []));
        Assert.Equal((44, 101, 5, 12, 1), (glyph.Left, glyph.Top, glyph.Width, glyph.Height, glyph.DigitCount));
        Assert.InRange(glyph.Threshold, 86, 122);
        Assert.Null(TftTraitsReviewer.LocateCountPillGlyph(frame, Label, null, NextLabel, [new(42, 100, 56, 114)]));
    }

    [Fact]
    public void DetachedTokensNeedTheSameRowAndDigitLaneAndCannotBeFoldMarkers()
    {
        var digitBox = new Bounds(40, 102, 48, 112);
        Assert.Equal(3, TftTraitsReviewer.ReadAnchoredRowToken(Label, null, NextLabel, [("３", digitBox)], Traits[0]).Count);
        Assert.Equal(1, TftTraitsReviewer.ReadAnchoredRowToken(Label, null, NextLabel, [("1 / 2", digitBox)], Traits[0]).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(Label, null, NextLabel, [("2+", digitBox)], Traits[0]).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(Label, null, NextLabel, [("2 > 4", digitBox)], Traits[0]).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(Label, null, NextLabel, [("3", digitBox with { Top = 126, Bottom = 138 })], Traits[0]).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(Label, null, NextLabel, [("3", digitBox with { Left = 88, Right = 96 })], Traits[0]).Count);
        Assert.True(TftTraitsReviewer.ReadAnchoredRowToken(Label, null, NextLabel, [("3", digitBox), ("4", digitBox)], Traits[0]).Conflicted);
        Assert.DoesNotContain(TftTraitsReviewer.ParseLeftBarOcrText("2 + 爵士樂", Traits, 50), o => o.Count.HasValue);
    }

    [Fact]
    public void AContradictoryContrastPassOrOnePhysicalFrameNeverPromotesTheTrait()
    {
        Assert.Equal(4, TftTraitsReviewer.MergePillReads(4, 4).Count);
        Assert.True(TftTraitsReviewer.MergePillReads(4, 2).Conflicted);
        Assert.Null(TftTraitsReviewer.MergePillReads(4, 2).Count);
        Assert.Equal(1, TftTraitsReviewer.DecodeRepeatedPillDigits("1111", 13, digitCount: 1));
        Assert.Equal(11, TftTraitsReviewer.DecodeRepeatedPillDigits("11 11 11 11", 13, digitCount: 2));
        Assert.Null(TftTraitsReviewer.DecodeRepeatedPillDigits("2+ 2+ 2+ 2+", 14, digitCount: 2));

        var crop = new TftTraitsReviewer.LeftBarTraitObservation("爵士樂", 4, 50, "Jazz", ExactNameConfirmed: true,
            NeedsTemporalConfirmation: true);
        var sameFrame = TftTraitsReviewer.MergeFrameObservations([crop, crop, crop]);
        var unconfirmed = Assert.Single(TftTraitsReviewer.CombineFinalTraits(sameFrame, Traits));
        Assert.Equal((0, 0, "left_bar_name"), (unconfirmed.Count, unconfirmed.ActiveStyle, unconfirmed.Source));
        var confirmed = Assert.Single(TftTraitsReviewer.CombineFinalTraits([sameFrame[0], crop with { OffsetSeconds = 53 }], Traits));
        Assert.Equal((4, 3, "left_bar"), (confirmed.Count, confirmed.ActiveStyle, confirmed.Source));

        var disagreeingFrame = crop with { Count = null, CountConflicted = true, OffsetSeconds = 53 };
        var disagreement = Assert.Single(TftTraitsReviewer.CombineFinalTraits([crop, disagreeingFrame], Traits));
        Assert.Equal((0, 0), (disagreement.Count, disagreement.ActiveStyle));
        var sameLine = Assert.Single(TftTraitsReviewer.CombineFinalTraits(
            TftTraitsReviewer.ParseLeftBarOcrText("2 爵士樂", Traits, 50), Traits));
        Assert.Equal((2, 1), (sameLine.Count, sameLine.ActiveStyle));
    }

    [Fact]
    public void RatiosBelowTwoVisibleLabelsUseOnlyTheirOwnNumeratorsAndExactThreshold()
    {
        var first = new Bounds(74, 98, 126, 112);
        var second = new Bounds(74, 157, 138, 172);
        var firstRatio = new Bounds(76, 116, 102, 126);
        var secondRatio = new Bounds(76, 177, 102, 188);
        (string, Bounds)[] tokens = [("1 / 2", firstRatio), ("２／４", secondRatio)];
        Assert.Equal(1, TftTraitsReviewer.ReadAnchoredRowToken(first, null, second, tokens, Traits[0]).Count);
        Assert.Equal(2, TftTraitsReviewer.ReadAnchoredRowToken(second, first, null, tokens, Traits[0]).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(first, null, second, [("1/3", firstRatio)], Traits[0]).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(first, null, second, [("1/2/4", firstRatio)], Traits[0]).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(first, null, second, [("1/2", firstRatio with { Left = 161, Right = 185 })], Traits[0]).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(first, null, second, [("1/2", firstRatio with { Top = 151, Bottom = 165 })], Traits[0]).Count);
        Assert.Null(TftTraitsReviewer.ReadAnchoredRowToken(first, null, second, [("+9", firstRatio)], Traits[0]).Count);
        var inline = Assert.Single(TftTraitsReviewer.ParseLeftBarOcrText("Jazz 1 / 2", Traits, 60));
        Assert.Equal(1, inline.Count);
        var invalidInline = Assert.Single(TftTraitsReviewer.ParseLeftBarOcrText("Jazz 1 / 3", Traits, 60));
        Assert.Null(invalidInline.Count);
    }

    [Fact]
    public void EarlierReadsCanCorroborateAStillVisibleNumberButCannotSubstituteOldRows()
    {
        static TftTraitsReviewer.LeftBarTraitObservation Row(string id, int? count, double at, bool weak = false) =>
            new(id, count, at, id, ExactNameConfirmed: true, NeedsTemporalConfirmation: weak);
        List<TftTraitsReviewer.LeftBarTraitObservation> earlier = [Row("A", 1, 47), Row("B", 2, 47), Row("Old", 4, 47)];
        List<TftTraitsReviewer.LeftBarTraitObservation> current = [Row("A", 1, 66, weak: true), Row("B", 2, 66), Row("New", null, 66)];
        Assert.Empty(TftTraitsReviewer.SelectFinalFrames([earlier], 75)); // obscured final HUD
        var final = TftTraitsReviewer.SelectFinalFrames([earlier, current], 75);
        Assert.False(Assert.Single(final, r => r.ApiName == "A").NeedsTemporalConfirmation);
        Assert.DoesNotContain(final, r => r.ApiName == "Old");
        Assert.Null(Assert.Single(final, r => r.ApiName == "New").Count);
        var changed = TftTraitsReviewer.SelectFinalFrames([[earlier[0], earlier[1] with { Count = 3 }], current], 75);
        Assert.True(Assert.Single(changed, r => r.ApiName == "A").NeedsTemporalConfirmation);
    }

    [Fact]
    public void IsolatedBadgeFallbackRequiresPlusInkImmediatelyBesideDigits()
    {
        const int stride = 301;
        var region = Enumerable.Repeat((byte)38, stride * CropHeight).ToArray();
        void Ink(int x0, int y0, int x1, int y1)
        {
            for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++) region[y * stride + x] = 230;
        }

        Ink(57, 369, 66, 370); Ink(57, 375, 66, 376);
        Ink(57, 370, 58, 374); Ink(65, 370, 66, 382);
        Assert.Empty(TftTraitsReviewer.FindIconBadgeGlyphs(region, 200, 240)); // a naked digit is not a marker

        Ink(34, 375, 44, 376); Ink(39, 370, 40, 381);
        Assert.Empty(TftTraitsReviewer.FindIconBadgeGlyphs(region, 200, 240)); // too much gap to be one badge

        // Remove the first cross and replace it with a size-valid, centered one.
        Array.Fill(region, (byte)38);
        Ink(57, 369, 66, 370); Ink(57, 375, 66, 376);
        Ink(57, 370, 58, 374); Ink(65, 370, 66, 382);
        Ink(40, 375, 50, 376); Ink(45, 370, 46, 381);
        var glyph = Assert.Single(TftTraitsReviewer.FindIconBadgeGlyphs(region, 200, 240));
        Assert.Equal((57, 369, 10, 14, 1), (glyph.Digits.Left, glyph.Digits.Top, glyph.Digits.Width, glyph.Digits.Height, glyph.Digits.DigitCount));
        Assert.Empty(TftTraitsReviewer.FindIconBadgeGlyphs(region, 200, 160)); // below this exact ROI
    }

    [Fact]
    public void PresentationShowsDeclaredBreakpointsWithoutGuessingTheCountOrCrossingSets()
    {
        TftFinalTrait[] rows =
        [new("Jazz", "爵士樂", 0, 0, null, 50, "left_bar_name"), new("OldJazz", "爵士樂", 0, 0, null, 50, "left_bar_name")];
        var catalog = new[] { Traits[0], Traits[0] with { Locale = "en_US", Breakpoints = [new(3, 1), new(5, 3)] } };
        var tw = TftTraitPresentation.WithCatalogBreakpoints(rows, catalog, "zh-TW");
        Assert.Equal(new[] { 2, 4 }, tw[0].Breakpoints);
        Assert.Equal((0, 0, (int?)null), (tw[0].Count, tw[0].ActiveStyle, tw[0].NextBreakpoint));
        Assert.Null(tw[1].Breakpoints);
        Assert.Equal(new[] { 3, 5 }, TftTraitPresentation.WithCatalogBreakpoints(rows, catalog, "en")[0].Breakpoints);
        Assert.Null(TftTraitPresentation.WithCatalogBreakpoints(rows, catalog, "zh-CN")[0].Breakpoints);
    }

    private static void Paint(byte[] frame, int x0, int y0, int x1, int y1, byte value)
    {
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++) frame[y * CropWidth + x] = value;
    }
}
