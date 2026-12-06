using System.Runtime.InteropServices;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

public readonly record struct NormalizedRect(double X, double Y, double Width, double Height);

/// <summary>
/// Captures small foreground HUD regions via Win32 GDI BitBlt and recognizes
/// text with Windows native OCR. Performs zero memory reading or DLL injection.
/// </summary>
internal sealed class ScreenHudOcrScanner
{
    private const uint SRCCOPY = 0x00CC0020;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    private readonly ulong[] _lastRegionHashes;
    private bool _enginesInitialized;
    private OcrEngine? _primaryEngine;
    private OcrEngine? _englishEngine;

    public ScreenHudOcrScanner(int regionCount = 4)
    {
        _lastRegionHashes = new ulong[Math.Max(1, regionCount)];
    }

    public void Reset() => Array.Clear(_lastRegionHashes);

    public async Task<IReadOnlyList<string>> ScanProcessRegionsAsync(
        int processId,
        IReadOnlyList<NormalizedRect> regions,
        CancellationToken ct)
    {
        if (processId <= 0 || regions.Count == 0) return [];

        EnsureEngines();
        if (_primaryEngine is null && _englishEngine is null) return [];

        if (!TryGetForegroundClientRect(processId, out var clientRect))
        {
            return [];
        }

        var clientWidth = clientRect.Right - clientRect.Left;
        var clientHeight = clientRect.Bottom - clientRect.Top;
        if (clientWidth < 320 || clientHeight < 200)
        {
            return [];
        }

        var texts = new List<string>(regions.Count);
        var count = Math.Min(regions.Count, _lastRegionHashes.Length);

        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var region = regions[i];
            var x = clientRect.Left + (int)Math.Round(region.X * clientWidth);
            var y = clientRect.Top + (int)Math.Round(region.Y * clientHeight);
            var w = Math.Clamp((int)Math.Round(region.Width * clientWidth), 32, 1920);
            var h = Math.Clamp((int)Math.Round(region.Height * clientHeight), 24, 1080);

            if (!TryCaptureRegionBgra(x, y, w, h, out var bgra))
            {
                continue;
            }

            if (!TryComputeHashIfNonUniform(bgra, w, h, out var hash) || _lastRegionHashes[i] == hash)
            {
                continue;
            }

            _lastRegionHashes[i] = hash;
            var recognized = await RecognizeBgraAsync(bgra, w, h, ct);
            if (!string.IsNullOrWhiteSpace(recognized))
            {
                texts.Add(recognized);
            }
        }

        return texts;
    }

    private void EnsureEngines()
    {
        if (_enginesInitialized) return;
        _enginesInitialized = true;

        IReadOnlyList<Language> available = [];
        try
        {
            available = OcrEngine.AvailableRecognizerLanguages;
        }
        catch
        {
            available = [];
        }

        try
        {
            _primaryEngine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (_primaryEngine is null && available.Count > 0)
            {
                _primaryEngine = OcrEngine.TryCreateFromLanguage(available[0]);
            }
        }
        catch
        {
            _primaryEngine = null;
        }

        try
        {
            var isPrimaryEnglish = _primaryEngine?.RecognizerLanguage.LanguageTag
                .StartsWith("en", StringComparison.OrdinalIgnoreCase) == true;
            if (!isPrimaryEnglish)
            {
                var enLang = available.FirstOrDefault(l =>
                    l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase));
                if (enLang is not null)
                {
                    _englishEngine = OcrEngine.TryCreateFromLanguage(enLang);
                }
            }
        }
        catch
        {
            _englishEngine = null;
        }
    }

    private async Task<string> RecognizeBgraAsync(byte[] bgra, int width, int height, CancellationToken ct)
    {
        try
        {
            var buffer = CryptographicBuffer.CreateFromByteArray(bgra);
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                width,
                height,
                BitmapAlphaMode.Ignore);

            var sb = new StringBuilder();
            string? primaryText = null;
            if (_primaryEngine is not null)
            {
                var result = await _primaryEngine.RecognizeAsync(bitmap).AsTask(ct);
                primaryText = result?.Text?.Trim();
                if (!string.IsNullOrWhiteSpace(primaryText))
                {
                    sb.AppendLine(primaryText);
                }
            }

            if (_englishEngine is not null && !HasStrongAsciiWords(primaryText))
            {
                var enResult = await _englishEngine.RecognizeAsync(bitmap).AsTask(ct);
                var enText = enResult?.Text?.Trim();
                if (!string.IsNullOrWhiteSpace(enText) &&
                    !string.Equals(enText, primaryText, StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine(enText);
                }
            }

            return sb.ToString().Trim();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool HasStrongAsciiWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var asciiLetters = 0;
        foreach (var ch in text)
        {
            if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
            {
                asciiLetters++;
                if (asciiLetters >= 4) return true;
            }
        }
        return false;
    }

    private static bool TryComputeHashIfNonUniform(byte[] bgra, int width, int height, out ulong hash)
    {
        hash = 14695981039346656037UL;
        var minLuma = 255;
        var maxLuma = 0;
        var stepX = Math.Max(1, width / 48);
        var stepY = Math.Max(1, height / 24);

        for (var y = 0; y < height; y += stepY)
        {
            var rowOffset = y * width * 4;
            for (var x = 0; x < width; x += stepX)
            {
                var idx = rowOffset + x * 4;
                var b = bgra[idx];
                var g = bgra[idx + 1];
                var r = bgra[idx + 2];
                var luma = (r * 77 + g * 150 + b * 29) >> 8;

                if (luma < minLuma) minLuma = luma;
                if (luma > maxLuma) maxLuma = luma;

                // Quantize slightly so subtle film-grain jitter doesn't re-trigger OCR.
                var q = (uint)(((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3));
                hash ^= q;
                hash *= 1099511628211UL;
            }
        }

        // Skip uniform / black frames (e.g. exclusive fullscreen or empty screen regions).
        return maxLuma - minLuma >= 18;
    }

    private static bool TryGetForegroundClientRect(int processId, out RECT screenRect)
    {
        screenRect = default;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || IsIconic(fg)) return false;

        _ = GetWindowThreadProcessId(fg, out var fgPid);
        if ((int)fgPid != processId) return false;

        if (!GetClientRect(fg, out var client) || client.Right <= client.Left || client.Bottom <= client.Top)
        {
            return false;
        }

        var topLeft = new POINT { X = client.Left, Y = client.Top };
        var bottomRight = new POINT { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(fg, ref topLeft) || !ClientToScreen(fg, ref bottomRight))
        {
            return false;
        }

        screenRect = new RECT
        {
            Left = topLeft.X,
            Top = topLeft.Y,
            Right = bottomRight.X,
            Bottom = bottomRight.Y
        };
        return true;
    }

    private static bool TryCaptureRegionBgra(int x, int y, int width, int height, out byte[] bgra)
    {
        bgra = [];
        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return false;

            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return false;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // Top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB
                }
            };

            hBitmap = CreateDIBSection(memDc, ref bmi, DIB_RGB_COLORS, out var bitsPtr, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero) return false;

            oldObj = SelectObject(memDc, hBitmap);
            if (!BitBlt(memDc, 0, 0, width, height, screenDc, x, y, SRCCOPY))
            {
                return false;
            }

            var byteCount = checked(width * height * 4);
            bgra = new byte[byteCount];
            Marshal.Copy(bitsPtr, bgra, 0, byteCount);
            return true;
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(
        IntPtr hdcDest, int xDest, int yDest, int width, int height,
        IntPtr hdcSrc, int xSrc, int ySrc, uint rop);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);
}
