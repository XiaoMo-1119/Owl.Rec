using System.Windows;

namespace OwlRec.App.Overlay;

// Generic recorder OSD geometry, shared by the toaster and optional companions.
internal static class RecorderOsdGeometry
{
    internal const double ToastWidth = 360;
    internal const double ToastMinWidth = 208;
    internal const double ToastHeight = 84;
    internal const int RightDip = 12;
    internal const int TopDip = 12;

    internal static double ResolveToastScale(double workWidthDip, double workHeightDip, int scalePercent)
    {
        var requested = Math.Clamp((int)(Math.Round(scalePercent / 25.0) * 25), 50, 300) / 100d;
        var maxX = Math.Max(0.5, (workWidthDip - 24) / ToastWidth);
        var maxY = Math.Max(0.5, (workHeightDip - 24) / ToastHeight);
        return Math.Min(requested, Math.Min(maxX, maxY));
    }

    internal static Int32Rect ToastReservation(Int32Rect work, uint dpi, int scalePercent, int enabledLanes, bool sameMonitor)
    {
        if (!sameMonitor || enabledLanes <= 0 || work.Width <= 0 || work.Height <= 0) return default;
        var deviceScale = dpi >= 24 ? dpi / 96d : 1;
        var nativeScale = ResolveToastScale(work.Width / deviceScale, work.Height / deviceScale, scalePercent);
        var widthDip = Math.Round(ToastWidth * nativeScale);
        var heightDip = Math.Round(ToastHeight * nativeScale);
        var width = (int)Math.Ceiling(widthDip * deviceScale);
        var height = (int)Math.Ceiling(heightDip * Math.Min(2, enabledLanes) * deviceScale);
        return Intersect(work, new Int32Rect(
            Math.Max(work.X, work.X + work.Width - width - (int)Math.Ceiling(RightDip * deviceScale)),
            work.Y + (int)Math.Floor(TopDip * deviceScale), width, height));
    }

    internal static Int32Rect Intersect(Int32Rect first, Int32Rect second)
    {
        var left = Math.Max(first.X, second.X);
        var top = Math.Max(first.Y, second.Y);
        var right = Math.Min(first.X + first.Width, second.X + second.Width);
        var bottom = Math.Min(first.Y + first.Height, second.Y + second.Height);
        return left < right && top < bottom ? new(left, top, right - left, bottom - top) : default;
    }

    internal static Int32Rect Union(Int32Rect first, Int32Rect second)
    {
        if (first.IsEmpty) return second;
        if (second.IsEmpty) return first;
        var left = Math.Min(first.X, second.X);
        var top = Math.Min(first.Y, second.Y);
        var right = Math.Max(first.X + first.Width, second.X + second.Width);
        var bottom = Math.Max(first.Y + first.Height, second.Y + second.Height);
        return new(left, top, right - left, bottom - top);
    }
}
