using OwlRec.App.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class WindowCenterGeometryTests
{
    [Theory]
    [InlineData(0, 0, 1920, 1040, 1000, 600, 96u, 96u, 460, 220, 1000, 600)]
    [InlineData(-2560, -50, 0, 1310, 1000, 600, 96u, 144u, -2030, 180, 1500, 900)]
    [InlineData(2400, 300, 4000, 1200, 1000, 700, 144u, 192u, 2533, 300, 1333, 900)]
    [InlineData(-1920, 50, 0, 1041, 1300, 700, 144u, 96u, -1394, 312, 867, 467)]
    [InlineData(12, 24, 600, 400, 1600, 1200, 96u, 96u, 12, 24, 588, 376)]
    public void WorksWithTaskbarsNegativeOriginsAndScaleChanges(int left, int top, int right, int bottom,
        int width, int height, uint windowDpi, uint targetDpi, int x, int y, int fittedWidth, int fittedHeight)
    {
        Assert.Equal((x, y, fittedWidth, fittedHeight),
            WindowCenterGeometry.Center(left, top, right, bottom, width, height, windowDpi, targetDpi));
    }

    [Fact]
    public void InvalidMonitorOrWindowNeverMoves()
    {
        Assert.Null(WindowCenterGeometry.Center(100, 0, 100, 750, 400, 300, 96, 96));
        Assert.Null(WindowCenterGeometry.Center(0, 0, 1000, 750, 0, 300, 96, 96));
        Assert.Null(WindowCenterGeometry.Center(0, 0, 1000, 750, 400, 300, 0, 96));
    }
}
