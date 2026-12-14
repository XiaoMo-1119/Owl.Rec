using OwlRec.App.Overlay;
using OwlRec.Core.Models;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class MiniDashboardAndTrayPolicyTests
{
    private static DisplayMonitorBounds MakeMonitor(
        nint handle,
        int left,
        int top,
        int right,
        int bottom,
        bool isPrimary,
        uint dpi = 96,
        int taskbarBottomDip = 40)
    {
        var taskbarPx = (int)Math.Round(taskbarBottomDip * (dpi / 96.0));
        return new DisplayMonitorBounds(
            handle,
            left,
            top,
            right,
            bottom,
            left,
            top,
            right,
            bottom - taskbarPx,
            isPrimary,
            dpi);
    }

    [Fact]
    public async Task AutoHideToTrayOnRecording_DefaultsFalsePersistsAndResetsWithGeneralTab()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_autohide_{Guid.NewGuid():N}");
        try
        {
            await using var orchestrator = new OwlRecOrchestrator(new AppPaths(root));
            Assert.False(orchestrator.CurrentSettings.AutoHideToTrayOnRecording);
            Assert.True(orchestrator.CurrentSettings.EnableMiniDashboard);

            var updated = orchestrator.CurrentSettings;
            updated.AutoHideToTrayOnRecording = true;
            updated.EnableMiniDashboard = false;
            updated.Fps = 120;
            var saved = await orchestrator.SaveSettingsAsync(updated);
            Assert.True(saved.AutoHideToTrayOnRecording);
            Assert.False(saved.EnableMiniDashboard);

            var reloaded = new SettingsStore(new AppPaths(root)).Load();
            Assert.True(reloaded.AutoHideToTrayOnRecording);
            Assert.False(reloaded.EnableMiniDashboard);

            var afterGeneralReset = await orchestrator.ResetSettingsSectionAsync("general");
            Assert.False(afterGeneralReset.AutoHideToTrayOnRecording);
            Assert.True(afterGeneralReset.EnableMiniDashboard);
            Assert.Equal(120, afterGeneralReset.Fps);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SelectSecondaryMonitor_ReturnsNullForSingleMonitor()
    {
        var single = new[]
        {
            MakeMonitor(1, 0, 0, 1920, 1080, isPrimary: true)
        };

        Assert.Null(SecondaryMonitorLayout.SelectSecondaryMonitor(single, activeGameMonitorHandle: 1));
        Assert.Null(SecondaryMonitorLayout.SelectSecondaryMonitor([], activeGameMonitorHandle: 0));
    }

    [Fact]
    public void SelectSecondaryMonitor_AlwaysPicksMonitorWithoutActiveGame()
    {
        var primary = MakeMonitor(1, 0, 0, 2560, 1440, isPrimary: true, dpi: 144);
        var secondary = MakeMonitor(2, 2560, 0, 4480, 1080, isPrimary: false, dpi: 96);
        var monitors = new[] { primary, secondary };

        // Game on primary -> picks secondary
        var whenOnPrimary = SecondaryMonitorLayout.SelectSecondaryMonitor(monitors, activeGameMonitorHandle: 1);
        Assert.NotNull(whenOnPrimary);
        Assert.Equal(secondary.Handle, whenOnPrimary!.Value.Handle);

        // Game on secondary -> falls back to primary so mini dashboard stays off the game screen
        var whenOnSecondary = SecondaryMonitorLayout.SelectSecondaryMonitor(monitors, activeGameMonitorHandle: 2);
        Assert.NotNull(whenOnSecondary);
        Assert.Equal(primary.Handle, whenOnSecondary!.Value.Handle);

        // Unknown window handle with captured MonitorIndex = 1 -> avoids monitor[1]
        var whenCapturedSecondary = SecondaryMonitorLayout.SelectSecondaryMonitor(monitors, activeGameMonitorHandle: 0, capturedMonitorIndex: 1);
        Assert.NotNull(whenCapturedSecondary);
        Assert.Equal(primary.Handle, whenCapturedSecondary!.Value.Handle);
    }

    [Fact]
    public void SelectSecondaryMonitor_TripleMonitors_SkipsGameMonitorAndPrefersNonPrimary()
    {
        var primary = MakeMonitor(1, 0, 0, 1920, 1080, isPrimary: true);
        var sideLeft = MakeMonitor(2, -1920, 0, 0, 1080, isPrimary: false);
        var sideRight = MakeMonitor(3, 1920, 0, 3840, 1080, isPrimary: false);
        var monitors = new[] { primary, sideLeft, sideRight };

        var chosen = SecondaryMonitorLayout.SelectSecondaryMonitor(monitors, activeGameMonitorHandle: 2);
        Assert.NotNull(chosen);
        Assert.Equal(sideRight.Handle, chosen!.Value.Handle);
    }

    [Fact]
    public void ComputeCenteredPlacement_ScalesWithMonitorDpiAndClampsNegativeOrigins()
    {
        var leftHighDpi = MakeMonitor(10, -2560, 0, 0, 1440, isPrimary: false, dpi: 144, taskbarBottomDip: 40);
        var placement = SecondaryMonitorLayout.ComputeCenteredPlacement(leftHighDpi, widthDip: 352, heightDip: 260);

        Assert.NotNull(placement);
        var (x, y, width, height) = placement!.Value;
        Assert.Equal(528, width);  // 352 * 1.5
        Assert.Equal(390, height); // 260 * 1.5
        Assert.Equal(-2560 + (2560 - 528) / 2, x);
        Assert.Equal((1380 - 390) / 2, y);

        var tiny = new DisplayMonitorBounds(11, 0, 0, 300, 200, 0, 0, 300, 200, false, 96);
        var clamped = SecondaryMonitorLayout.ComputeCenteredPlacement(tiny, 352, 260);
        Assert.Equal((0, 0, 300, 200), clamped);
    }

    [Fact]
    public void ShouldShowMiniDashboard_And_FormatElapsed_BehavePredictably()
    {
        Assert.True(SecondaryMonitorLayout.ShouldShowMiniDashboard(
            miniDashboardEnabled: true,
            isHiddenToTray: true,
            isRecordingActive: true,
            dismissedForSession: false,
            hasSecondaryMonitor: true));

        Assert.False(SecondaryMonitorLayout.ShouldShowMiniDashboard(false, true, true, false, true));
        Assert.False(SecondaryMonitorLayout.ShouldShowMiniDashboard(true, false, true, false, true));
        Assert.False(SecondaryMonitorLayout.ShouldShowMiniDashboard(true, true, false, false, true));
        Assert.False(SecondaryMonitorLayout.ShouldShowMiniDashboard(true, true, true, true, true));
        Assert.False(SecondaryMonitorLayout.ShouldShowMiniDashboard(true, true, true, false, false));

        Assert.Equal("00:00:00", SecondaryMonitorLayout.FormatElapsed(-5));
        Assert.Equal("00:00:00", SecondaryMonitorLayout.FormatElapsed(double.NaN));
        Assert.Equal("00:01:05", SecondaryMonitorLayout.FormatElapsed(65.9));
        Assert.Equal("01:01:01", SecondaryMonitorLayout.FormatElapsed(3661));
    }
}
