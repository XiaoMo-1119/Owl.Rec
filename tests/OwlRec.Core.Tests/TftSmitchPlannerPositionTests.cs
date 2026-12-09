using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerPositionTests
{
    [Theory]
    [InlineData(0, 0, 1920, 1040, 96, 14, 1376, 14, 530, 1012, 1.0)]
    [InlineData(-1600, 40, 0, 900, 144, -1586, -809, 54, 795, 832, 1.5)]
    [InlineData(1920, -250, 3200, 700, 120, 1934, 2523, -236, 663, 922, 1.25)]
    [InlineData(0, 40, 420, 250, 192, 14, 14, 54, 392, 182, 2.0)]
    [InlineData(100, 120, 104, 123, 0, 100, 100, 120, 4, 3, 1.0)]
    public void F10UsesForegroundWorkAreasLeftEdgeWhileSettingsKeepsItsRightEdge(
        int left, int top, int right, int bottom, int dpi,
        int recallLeft, int settingsLeft, int popupTop, int width, int heightLimit, double scale)
    {
        var recall = TftSmitchPlannerWindow.CalculatePlacement(left, top, right, bottom, (uint)dpi, isRecall: true);
        var settings = TftSmitchPlannerWindow.CalculatePlacement(left, top, right, bottom, (uint)dpi, isRecall: false);

        Assert.Equal(new TftSmitchPlannerWindow.PopupPlacement(recallLeft, popupTop, width, heightLimit, scale), recall);
        Assert.Equal(recall with { Left = settingsLeft }, settings);
        Assert.InRange(recall.Left, left, right - recall.Width);
        Assert.InRange(settings.Left, left, right - settings.Width);
        Assert.InRange(recall.Top, top, bottom - recall.HeightLimit);
    }

    [Theory]
    [InlineData(1920, 100)]
    [InlineData(1920, 150)]
    [InlineData(2560, 200)]
    public void OppositeLanesKeepLivePlannerClearOfRightAnchoredOwlRecOsd(int workWidth, int dpiPercent)
    {
        var scale = dpiPercent / 100d;
        const int displayLeft = -2560;
        var right = displayLeft + workWidth;
        var recall = TftSmitchPlannerWindow.CalculatePlacement(displayLeft, 0, right, 1040,
            (uint)(96 * scale), isRecall: true);

        // The normal recording toast and mode picker are 436 and 460 DIPs,
        // respectively, sharing the same 16-DIP offset from the right edge.
        var leftmostRightOsdEdge = right - (16 + 460) * scale;
        Assert.True(recall.Left + recall.Width < leftmostRightOsdEdge);
    }
}
