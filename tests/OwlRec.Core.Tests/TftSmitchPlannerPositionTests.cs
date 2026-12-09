using System.Windows;
using OwlRec.App.Overlay;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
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
    public void LegacyRecallStillUsesTheLeftEdgeWhileSettingsKeepsItsRightEdge(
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
    [InlineData("topLeft", -1586, 54)]
    [InlineData("bottomLeft", -1586, 586)]
    [InlineData("bottomRight", -809, 586)]
    public void OpensInSelectedCornerUsingMeasuredHeight(string setting, int x, int y)
    {
        var position = TftSmitchPlannerWindow.CalculateRecallPlacement(new(-1600, 40, 1600, 860), 144, setting);
        Assert.Equal(x, position.Left);
        Assert.Equal(y, position.TopForHeight(300));
        Assert.False(position.HideUntilClear);
    }

    [Theory]
    [InlineData(96, 100, 1)]
    [InlineData(120, 150, 2)]
    [InlineData(144, 200, 2)]
    public void DefaultMovesBelowTheConfiguredToastOrStackAtThatMonitorDpi(int dpi, int toastScale, int lanes)
    {
        var work = new Int32Rect(50, 20, 3000, 1480);
        var reservation = RecorderOsdGeometry.ToastReservation(work, (uint)dpi, toastScale, lanes, sameMonitor: true);
        var actual = RecorderOsdGeometry.Intersect(work, reservation);
        var layout = TftSmitchPlannerWindow.CalculateRecallPlacement(work, (uint)dpi, "underOsd", reservation, actual);
        Assert.False(layout.HideUntilClear);
        Assert.Equal(reservation.Y + reservation.Height + (int)Math.Ceiling(dpi / 96d * 10), layout.Top);
        Assert.Equal(work.X + work.Width - 14, layout.Left + layout.Width);
        Assert.True(layout.Top + layout.HeightLimit <= work.Y + work.Height);
        Assert.True(reservation.Height > 0);
    }

    [Fact]
    public void IgnoresPrimaryReservationWhenTheGameUsesAnotherMonitor()
    {
        var leftMonitor = new Int32Rect(-1600, 40, 1600, 860);
        var predicted = RecorderOsdGeometry.ToastReservation(leftMonitor, 144, 200, 2, sameMonitor: false);
        var actual = RecorderOsdGeometry.Intersect(leftMonitor, new Int32Rect(900, 16, 520, 330));
        Assert.True(predicted.IsEmpty);
        Assert.True(actual.IsEmpty);
        var layout = TftSmitchPlannerWindow.CalculateRecallPlacement(leftMonitor, 144, "underOsd", predicted, actual);
        Assert.Equal(54, layout.Top);
        Assert.Equal(-809, layout.Left);
    }

    [Fact]
    public void SmallScreenSkipsInfeasibleReservationAndUsesActualToastInstead()
    {
        var work = new Int32Rect(0, 0, 1152, 630);
        var predicted = RecorderOsdGeometry.ToastReservation(work, 192, 300, 2, sameMonitor: true);
        var oneVisibleToast = RecorderOsdGeometry.ToastReservation(work, 192, 300, 1, sameMonitor: true);
        var one = TftSmitchPlannerWindow.CalculateRecallPlacement(work, 192, "underOsd", predicted, oneVisibleToast);
        var two = TftSmitchPlannerWindow.CalculateRecallPlacement(work, 192, "underOsd", predicted, predicted);
        var clear = TftSmitchPlannerWindow.CalculateRecallPlacement(work, 192, "underOsd", predicted);
        Assert.Equal(oneVisibleToast.Y + oneVisibleToast.Height + 20, one.Top);
        Assert.False(one.HideUntilClear);
        Assert.Equal(14, clear.Top);
        Assert.False(clear.HideUntilClear);
        Assert.True(two.HideUntilClear);
    }

    [Fact]
    public void AVisibleStackCanFallBackToANonoverlappingScrollableLeftLane()
    {
        var work = new Int32Rect(-1600, 40, 1600, 860);
        var toast = new Int32Rect(-840, 60, 830, 780);
        var mode = new Int32Rect(-870, 45, 800, 160);
        var visible = RecorderOsdGeometry.Union(toast, mode);
        var layout = TftSmitchPlannerWindow.CalculateRecallPlacement(work, 144, "underOsd", visible, visible);
        Assert.False(layout.HideUntilClear);
        Assert.Equal(-1586, layout.Left);
        Assert.True(layout.Left + layout.Width <= visible.X - 15);
        Assert.Equal(832, layout.HeightLimit);
    }

    [Theory]
    [InlineData("underOsd", "underOsd")]
    [InlineData("topLeft", "topLeft")]
    [InlineData("bottomLeft", "bottomLeft")]
    [InlineData("bottomRight", "bottomRight")]
    [InlineData("fullScreen", "underOsd")]
    [InlineData(null, "underOsd")]
    public void PlacementPersistsAcrossStoreReloadAndInvalidValuesFallBack(string? stored, string expected)
    {
        using var root = new TemporarySettingsDirectory();
        var store = new SettingsStore(root.Paths);
        var settings = store.Load();
        Assert.Equal("underOsd", settings.TftPlannerPosition);
        settings.TftPlannerPosition = stored!;
        var saved = store.Save(settings);
        Assert.Equal(expected, saved.TftPlannerPosition);
        Assert.Equal(expected, new SettingsStore(root.Paths).Load().TftPlannerPosition);
    }

    private sealed class TemporarySettingsDirectory : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("owlrec-planner-pos-");
        internal AppPaths Paths => new(_dir.FullName);
        public void Dispose() => _dir.Delete(recursive: true);
    }

    [Theory]
    [InlineData(1920, 100)]
    [InlineData(1920, 150)]
    [InlineData(2560, 200)]
    public void UserCanSelectTopLeftAwayFromRecorderOsd(int workWidth, int dpiPercent)
    {
        var scale = dpiPercent / 100d;
        const int displayLeft = -2560;
        var right = displayLeft + workWidth;
        var recall = TftSmitchPlannerWindow.CalculateRecallPlacement(new(displayLeft, 0, workWidth, 1040),
            (uint)(96 * scale), "topLeft");

        // The normal recording toast and mode picker are 436 and 460 DIPs,
        // respectively, sharing the same 16-DIP offset from the right edge.
        var leftmostRightOsdEdge = right - (16 + 460) * scale;
        Assert.True(recall.Left + recall.Width < leftmostRightOsdEdge);
    }
}
