namespace OwlRec.App.Services;

internal static class WindowCenterGeometry
{
    // All positions are physical desktop pixels. Sizes preserve device-independent
    // dimensions if restoring the window crossed to a monitor with a different DPI.
    internal static (int X, int Y, int Width, int Height)? Center(
        int left, int top, int right, int bottom, int width, int height, uint windowDpi, uint targetDpi)
    {
        var availableWidth = (long)right - left;
        var availableHeight = (long)bottom - top;
        if (availableWidth is <= 0 or > int.MaxValue || availableHeight is <= 0 or > int.MaxValue ||
            width <= 0 || height <= 0 || windowDpi == 0 || targetDpi == 0)
            return null;

        var scale = (double)targetDpi / windowDpi;
        var fittedWidth = (int)Math.Clamp(Math.Round(width * scale, MidpointRounding.AwayFromZero), 1, availableWidth);
        var fittedHeight = (int)Math.Clamp(Math.Round(height * scale, MidpointRounding.AwayFromZero), 1, availableHeight);
        return (left + (int)(availableWidth - fittedWidth) / 2, top + (int)(availableHeight - fittedHeight) / 2,
            fittedWidth, fittedHeight);
    }
}
