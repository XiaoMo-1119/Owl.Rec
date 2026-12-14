using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

public readonly record struct NormalizedRect(double X, double Y, double Width, double Height)
{
    public bool PreserveLines { get; init; }
    public bool EnhanceHudText { get; init; }
    internal bool RetryDimTftStageBadge { get; init; }
    public bool DetectOverwatchEliminationBadge { get; init; }
}

/// <summary>
/// Captures small foreground HUD regions via Win32 GDI BitBlt (with DXGI Desktop Duplication
/// fallback for exclusive-fullscreen / MPO surfaces) and recognizes text with Windows native OCR.
/// Performs zero memory reading or DLL injection.
/// </summary>
internal sealed class ScreenHudOcrScanner : IDisposable
{
    private const uint SRCCOPY = 0x00CC0020;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private static readonly Regex OverwatchBadgeText = new(
        @"^(?:(?<name>[\p{L}\p{N}_#-]{2,32})\s+(?:100|\d{1,2})%?|(?:100|\d{1,2})%?\s+(?<name>[\p{L}\p{N}_#-]{2,32}))$",
        RegexOptions.CultureInvariant);

    private readonly ulong[] _lastRegionHashes;
    private readonly string[] _lastRegionTexts;
    private readonly bool _preferNativeResolution;
    private readonly DxgiMonitorGrabber _dxgi = new();
    private bool _enginesInitialized;
    private OcrEngine? _primaryEngine;
    private OcrEngine? _englishEngine;

    public ScreenHudOcrScanner(int regionCount = 4, bool preferNativeResolution = false)
    {
        var count = Math.Max(1, regionCount);
        _lastRegionHashes = new ulong[count];
        _lastRegionTexts = new string[count];
        _preferNativeResolution = preferNativeResolution;
    }

    public void Reset()
    {
        Array.Clear(_lastRegionHashes);
        Array.Clear(_lastRegionTexts);
    }

    public void ReleaseCaptureResources()
    {
        Array.Clear(_lastRegionHashes);
        Array.Clear(_lastRegionTexts);
        _dxgi.Dispose();
    }

    public async Task<IReadOnlyList<string>> ScanProcessRegionsAsync(
        int processId,
        IReadOnlyList<NormalizedRect> regions,
        CancellationToken ct)
    {
        var indexed = await ScanProcessRegionsIndexedAsync(processId, regions, ct);
        if (indexed.Count == 0) return [];
        var texts = new List<string>(indexed.Count);
        foreach (var item in indexed)
        {
            if (!item.Unchanged && !string.IsNullOrWhiteSpace(item.Text))
            {
                texts.Add(item.Text);
            }
        }
        return texts;
    }

    public async Task<IReadOnlyList<(int RegionIndex, string Text, bool Unchanged)>> ScanProcessRegionsIndexedAsync(
        int processId,
        IReadOnlyList<NormalizedRect> regions,
        CancellationToken ct,
        NormalizedRect? visualRegion = null,
        Action<byte[], int, int, int>? onVisualRegion = null)
    {
        if (processId <= 0 || regions.Count == 0) return [];

        EnsureEngines();
        if (_primaryEngine is null && _englishEngine is null) return [];

        if (!TryGetForegroundClientRect(processId, out var fgHwnd, out var clientRect))
        {
            return [];
        }

        var clientWidth = clientRect.Right - clientRect.Left;
        var clientHeight = clientRect.Bottom - clientRect.Top;
        if (clientWidth < 320 || clientHeight < 200)
        {
            return [];
        }

        var results = new List<(int RegionIndex, string Text, bool Unchanged)>(regions.Count);
        var count = Math.Min(regions.Count, _lastRegionHashes.Length);
        var acquiredDxgiForFrame = false;

        for (var i = visualRegion.HasValue && onVisualRegion is not null ? -1 : 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();

            // Re-validate foreground ownership before each ROI capture so Alt-Tab during an async OCR await
            // can never capture and parse a non-game desktop window.
            if (!TryGetForegroundClientRect(processId, out var currentFg, out clientRect) || currentFg != fgHwnd)
            {
                return [];
            }

            clientWidth = clientRect.Right - clientRect.Left;
            clientHeight = clientRect.Bottom - clientRect.Top;
            if (clientWidth < 320 || clientHeight < 200)
            {
                return [];
            }

            var region = i < 0 ? visualRegion!.Value : regions[i];
            var x = clientRect.Left + (int)Math.Round(region.X * clientWidth);
            var y = clientRect.Top + (int)Math.Round(region.Y * clientHeight);
            var w = Math.Clamp((int)Math.Round(region.Width * clientWidth), 32, 3840);
            var h = Math.Clamp((int)Math.Round(region.Height * clientHeight), 24, 2160);

            var captured = TryCaptureRegionBgra(x, y, w, h, out var bgra);
            ulong activeHash = 0;
            var nonUniform = captured && TryComputeHashIfNonUniform(bgra, w, h, out activeHash);

            if (!nonUniform)
            {
                if (!acquiredDxgiForFrame)
                {
                    acquiredDxgiForFrame = _dxgi.TryAcquireDesktopForWindow(fgHwnd);
                }

                if (acquiredDxgiForFrame &&
                    _dxgi.TryCopyScreenRegionBgra(x, y, w, h, out var dxgiBgra) &&
                    TryComputeHashIfNonUniform(dxgiBgra, w, h, out activeHash))
                {
                    bgra = dxgiBgra;
                    nonUniform = true;
                }
            }

            // Re-verify foreground ownership right after capture to discard frames torn by an Alt-Tab.
            if (!TryGetForegroundClientRect(processId, out var postFg, out _) || postFg != fgHwnd)
            {
                return [];
            }

            if (!nonUniform)
            {
                continue;
            }

            if (i < 0)
            {
                onVisualRegion!(bgra, w, h, clientHeight);
                continue;
            }

            if (_lastRegionHashes[i] == activeHash)
            {
                if (!string.IsNullOrWhiteSpace(_lastRegionTexts[i]))
                {
                    results.Add((i, _lastRegionTexts[i], true));
                }
                continue;
            }

            _lastRegionHashes[i] = activeHash;
            var recognized = await RecognizeWithEnhancementAsync(bgra, w, h, clientHeight, region, ct);
            _lastRegionTexts[i] = recognized;
            if (!string.IsNullOrWhiteSpace(recognized))
            {
                results.Add((i, recognized, false));
            }
        }

        return results;
    }

    private static ulong TryGetLastHashSafe(byte[] bgra, int w, int h) =>
        TryComputeHashIfNonUniform(bgra, w, h, out var hash) ? hash : 0;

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

    private async Task<string> RecognizeWithEnhancementAsync(byte[] bgra, int width, int height, int clientHeight, NormalizedRect region, CancellationToken ct)
    {
        var ocrBgra = bgra;
        var ocrW = width;
        var ocrH = height;
        var resScale = Math.Max(0.5, clientHeight / 1080.0);
        var allowUpscale = !_preferNativeResolution || clientHeight < 1080;

        if (resScale >= 1.75)
        {
            // 4K (2160p): large HUD regions downscale 2x to 1080p-equivalent text height for faster, crisper Windows OCR;
            // compact HUD pills already have 2x native pixels so skip blind 3x blowup.
            if (width > 1200 || height > 420)
            {
                ocrBgra = Downscale2xBgra(bgra, width, height, out ocrW, out ocrH);
            }
        }
        else if (allowUpscale && resScale >= 1.20)
        {
            // 2K (1440p): upscale only compact HUD pills by 2x; larger regions already have ideal OCR pixel density.
            if (height < 130 && width < 720)
            {
                ocrW = width * 2;
                ocrH = height * 2;
                ocrBgra = Upscale2xBgra(bgra, width, height);
            }
        }
        else if (allowUpscale)
        {
            // 1080p & below: 3x upscale very compact HUD pills (e.g. 14px TFT stage/level tags); 2x upscale medium regions.
            if (height < 120 && width < 640)
            {
                ocrW = width * 3;
                ocrH = height * 3;
                ocrBgra = UpscaleNxBgra(bgra, width, height, 3);
            }
            else if (width < 1100 || height < 360)
            {
                ocrW = width * 2;
                ocrH = height * 2;
                ocrBgra = Upscale2xBgra(bgra, width, height);
            }
        }

        var text = await RecognizeBgraAsync(ocrBgra, ocrW, ocrH, region.PreserveLines, ct, region.DetectOverwatchEliminationBadge);
        if (!region.EnhanceHudText && CountNonWhitespace(text) >= 2 && (ocrH >= 120 || ContainsDigitOrLetter(text)))
        {
            return text;
        }

        // Fallback high-contrast pass for translucent bright/gold/red HUD text over complex scenes.
        var contrastBgra = BuildHighContrastHudBgra(ocrBgra);
        var contrastText = await RecognizeBgraAsync(contrastBgra, ocrW, ocrH, region.PreserveLines, ct);
        if (region.RetryDimTftStageBadge && TryIncompleteTftStage(text, contrastText, out var fragment) &&
            IsDimTftStageBadge(bgra, width, height))
        {
            // A dim augment selection can erase the stage badge on both ordinary
            // passes, sometimes leaving just one digit. Retry only this
            // small crop once; never replace a complete or contradictory badge.
            var brighter = (byte[])ocrBgra.Clone();
            for (var i = 0; i < brighter.Length; i += 4)
                for (var c = 0; c < 3; c++)
                    brighter[i + c] = (byte)Math.Min(255, brighter[i + c] * 9 / 5);
            var retry = await RecognizeBgraAsync(brighter, ocrW, ocrH, region.PreserveLines, ct);
            if (TftEventParser.ReadUnambiguousHudStage(retry) is { } stage &&
                (fragment == 0 || stage.Stage == fragment || stage.Round == fragment)) return retry;
        }
        if (string.IsNullOrWhiteSpace(contrastText) || contrastText == text) return text;
        if (string.IsNullOrWhiteSpace(text)) return contrastText;
        return $"{text}\n{contrastText}";
    }

    internal static bool TryIncompleteTftStage(string normal, string enhanced, out int fragment)
    {
        fragment = 0;
        return ReadFragment(normal, ref fragment) && ReadFragment(enhanced, ref fragment);

        static bool ReadFragment(string input, ref int value)
        {
            var s = input.AsSpan().Trim();
            if (s.IsEmpty) return true;
            if (s.Length != 1 || s[0] is < '1' or > '8') return false;
            var digit = s[0] - '0';
            if (value != 0 && value != digit) return false;
            value = digit;
            return true;
        }
    }

    internal static bool IsDimTftStageBadge(byte[] pixels, int width, int height)
    {
        // Tiny stage ROIs only. Sample around the actual number, avoiding
        // scenery at the bottom/right. Require visible midtones but very few
        // bright pixels; solid black and ordinary bright badges don't qualify.
        if (width is < 32 or > 720 || height is < 24 or > 144 || pixels.Length != width * height * 4) return false;
        int count = 0, mid = 0, bright = 0;
        for (int y = 2; y < height * 2 / 3; y += 2)
        for (int x = width / 10; x < width * 3 / 5; x += 2)
        {
            var i = (y * width + x) * 4;
            var peak = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]));
            count++;
            if (peak >= 60) mid++;
            if (peak > 128) bright++;
        }
        return mid * 50 >= count && mid * 2 <= count && bright * 50 < count;
    }

    private static byte[] Downscale2xBgra(byte[] src, int srcW, int srcH, out int dstW, out int dstH)
    {
        dstW = Math.Max(2, srcW / 2);
        dstH = Math.Max(2, srcH / 2);
        var dst = new byte[dstW * dstH * 4];
        var srcStride = srcW * 4;
        var dstStride = dstW * 4;

        for (var y = 0; y < dstH; y++)
        {
            var sy0 = Math.Min(srcH - 1, y * 2) * srcStride;
            var sy1 = Math.Min(srcH - 1, y * 2 + 1) * srcStride;
            var dy = y * dstStride;
            for (var x = 0; x < dstW; x++)
            {
                var sx0 = Math.Min(srcW - 1, x * 2) * 4;
                var sx1 = Math.Min(srcW - 1, x * 2 + 1) * 4;
                var d = dy + x * 4;
                for (var c = 0; c < 4; c++)
                {
                    dst[d + c] = (byte)((src[sy0 + sx0 + c] + src[sy0 + sx1 + c] + src[sy1 + sx0 + c] + src[sy1 + sx1 + c]) >> 2);
                }
            }
        }
        return dst;
    }

    private static bool ContainsDigitOrLetter(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(char.IsLetterOrDigit);

    private static byte[] UpscaleNxBgra(byte[] src, int srcW, int srcH, int factor)
    {
        var dstW = srcW * factor;
        var dstH = srcH * factor;
        var dst = new byte[dstW * dstH * 4];
        var srcStride = srcW * 4;
        var dstStride = dstW * 4;

        for (var y = 0; y < srcH; y++)
        {
            var srcRow = y * srcStride;
            for (var x = 0; x < srcW; x++)
            {
                var si = srcRow + x * 4;
                var b = src[si];
                var g = src[si + 1];
                var r = src[si + 2];
                var a = src[si + 3];

                for (var dy = 0; dy < factor; dy++)
                {
                    var di = (y * factor + dy) * dstStride + x * factor * 4;
                    for (var dx = 0; dx < factor; dx++)
                    {
                        var px = di + dx * 4;
                        dst[px] = b;
                        dst[px + 1] = g;
                        dst[px + 2] = r;
                        dst[px + 3] = a;
                    }
                }
            }
        }

        return dst;
    }

    private async Task<string> RecognizeBgraAsync(byte[] bgra, int width, int height, bool preserveLines, CancellationToken ct,
        bool detectOverwatchBadge = false)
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
                primaryText = GetRecognizedText(result, preserveLines);
                if (!string.IsNullOrWhiteSpace(primaryText))
                {
                    sb.AppendLine(primaryText);
                    if (detectOverwatchBadge) AppendOverwatchEliminations(sb, result, bgra, width, height);
                }
            }

            if (_englishEngine is not null && !HasStrongAsciiWords(primaryText))
            {
                var enResult = await _englishEngine.RecognizeAsync(bitmap).AsTask(ct);
                var enText = GetRecognizedText(enResult, preserveLines);
                if (!string.IsNullOrWhiteSpace(enText) &&
                    !string.Equals(enText, primaryText, StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine(enText);
                    if (detectOverwatchBadge) AppendOverwatchEliminations(sb, enResult, bgra, width, height);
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

    private static void AppendOverwatchEliminations(StringBuilder text, OcrResult result, byte[] bgra, int width, int height)
    {
        foreach (var line in result.Lines)
        {
            var badge = OverwatchBadgeText.Match(line.Text.Trim());
            if (!badge.Success || line.Words.Count < 2) continue;
            var numbers = line.Words.Where(word => word.Text.TrimEnd('%').All(char.IsDigit)).ToArray();
            if (numbers.Length != 1) continue;
            var box = numbers[0].BoundingRect;

            // The damage percentage is rendered on a red plate. Require red backing
            // under the number, so name/percentage text elsewhere is not a kill.
            var left = Math.Clamp((int)Math.Floor(box.X), 0, width);
            var right = Math.Clamp((int)Math.Ceiling(box.Right), 0, width);
            var top = Math.Clamp((int)Math.Floor(box.Y), 0, height);
            var bottom = Math.Clamp((int)Math.Ceiling(box.Bottom), 0, height);
            var total = (right - left) * (bottom - top);
            if (total == 0) continue;

            var red = 0;
            for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
            {
                var offset = (y * width + x) * 4;
                var r = bgra[offset + 2];
                if (r >= 110 && r - bgra[offset + 1] >= 40 && r - bgra[offset] >= 26) red++;
            }
            if (red >= total * 0.30)
                text.Append("ELIMINATED ").AppendLine(badge.Groups["name"].Value);
        }
    }

    private static string? GetRecognizedText(OcrResult? result, bool preserveLines) =>
        preserveLines && result is not null ? string.Join('\n', result.Lines.Select(line => line.Text)) : result?.Text?.Trim();

    private static byte[] Upscale2xBgra(byte[] src, int srcW, int srcH)
    {
        var dstW = srcW * 2;
        var dstH = srcH * 2;
        var dst = new byte[dstW * dstH * 4];
        var srcStride = srcW * 4;
        var dstStride = dstW * 4;

        for (var y = 0; y < srcH; y++)
        {
            var srcRow = y * srcStride;
            var dstRow0 = y * 2 * dstStride;
            var dstRow1 = dstRow0 + dstStride;
            for (var x = 0; x < srcW; x++)
            {
                var sIdx = srcRow + x * 4;
                var b = src[sIdx];
                var g = src[sIdx + 1];
                var r = src[sIdx + 2];
                var a = src[sIdx + 3];

                var d0 = dstRow0 + x * 8;
                var d1 = dstRow1 + x * 8;
                dst[d0] = b; dst[d0 + 1] = g; dst[d0 + 2] = r; dst[d0 + 3] = a;
                dst[d0 + 4] = b; dst[d0 + 5] = g; dst[d0 + 6] = r; dst[d0 + 7] = a;
                dst[d1] = b; dst[d1 + 1] = g; dst[d1 + 2] = r; dst[d1 + 3] = a;
                dst[d1 + 4] = b; dst[d1 + 5] = g; dst[d1 + 6] = r; dst[d1 + 7] = a;
            }
        }

        return dst;
    }

    private static byte[] BuildHighContrastHudBgra(byte[] src)
    {
        var dst = new byte[src.Length];
        for (var i = 0; i < src.Length; i += 4)
        {
            var b = src[i];
            var g = src[i + 1];
            var r = src[i + 2];
            var luma = (r * 77 + g * 150 + b * 29) >> 8;
            var isBrightText = luma >= 180 || (r >= 185 && r - Math.Min(g, b) >= 65);
            byte v = isBrightText ? (byte)0 : (byte)255;
            dst[i] = v;
            dst[i + 1] = v;
            dst[i + 2] = v;
            dst[i + 3] = 255;
        }
        return dst;
    }

    private static int CountNonWhitespace(string text)
    {
        var count = 0;
        foreach (var ch in text)
        {
            if (!char.IsWhiteSpace(ch)) count++;
        }
        return count;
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

                var q = (uint)(((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3));
                hash ^= q;
                hash *= 1099511628211UL;
            }
        }

        return maxLuma - minLuma >= 18;
    }

    private static bool TryGetForegroundClientRect(int processId, out IntPtr fgHwnd, out RECT screenRect)
    {
        screenRect = default;
        fgHwnd = GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero || IsIconic(fgHwnd)) return false;

        _ = GetWindowThreadProcessId(fgHwnd, out var fgPid);
        if ((int)fgPid != processId) return false;

        if (!GetClientRect(fgHwnd, out var client) || client.Right <= client.Left || client.Bottom <= client.Top)
        {
            return false;
        }

        var topLeft = new POINT { X = client.Left, Y = client.Top };
        var bottomRight = new POINT { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(fgHwnd, ref topLeft) || !ClientToScreen(fgHwnd, ref bottomRight))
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
                    biHeight = -height,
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

    public void Dispose() => _dxgi.Dispose();

    private sealed class DxgiMonitorGrabber : IDisposable
    {
        private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
        private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
        private const uint MONITOR_DEFAULTTONEAREST = 2;

        private ID3D11Device? _device;
        private ID3D11DeviceContext? _context;
        private IDXGIOutputDuplication? _duplication;
        private ID3D11Texture2D? _stagingTexture;
        private RECT _monitorBounds;
        private int _width;
        private int _height;
        private bool _hasValidFrame;

        public bool TryAcquireDesktopForWindow(IntPtr hwnd)
        {
            try
            {
                var hMonitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (hMonitor == IntPtr.Zero) return false;

                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(hMonitor, ref info)) return false;

                var targetBounds = info.rcMonitor;
                if (_duplication is null ||
                    targetBounds.Left != _monitorBounds.Left ||
                    targetBounds.Top != _monitorBounds.Top ||
                    targetBounds.Right != _monitorBounds.Right ||
                    targetBounds.Bottom != _monitorBounds.Bottom)
                {
                    if (!InitializeForMonitor(targetBounds))
                    {
                        return false;
                    }
                }

                if (_duplication is null || _device is null || _context is null || _stagingTexture is null)
                {
                    return false;
                }

                IDXGIResource? resource = null;
                var hr = _duplication.AcquireNextFrame(25, out _, out resource);
                if (hr.Success && resource is not null)
                {
                    try
                    {
                        using var desktopTex = resource.QueryInterface<ID3D11Texture2D>();
                        var desc = desktopTex.Description;
                        if (desc.Format == Format.B8G8R8A8_UNorm)
                        {
                            if (_stagingTexture is null || desc.Width != (uint)_width || desc.Height != (uint)_height)
                            {
                                _stagingTexture?.Dispose();
                                _width = (int)desc.Width;
                                _height = (int)desc.Height;
                                _stagingTexture = _device.CreateTexture2D(new Texture2DDescription
                                {
                                    Width = desc.Width,
                                    Height = desc.Height,
                                    MipLevels = 1,
                                    ArraySize = 1,
                                    Format = Format.B8G8R8A8_UNorm,
                                    SampleDescription = new SampleDescription(1, 0),
                                    Usage = ResourceUsage.Staging,
                                    BindFlags = BindFlags.None,
                                    CPUAccessFlags = CpuAccessFlags.Read
                                });
                            }
                            _context.CopyResource(_stagingTexture, desktopTex);
                            _hasValidFrame = true;
                        }
                    }
                    finally
                    {
                        resource.Dispose();
                        try { _duplication.ReleaseFrame(); } catch { }
                    }
                    return _hasValidFrame;
                }

                if (hr.Code == DXGI_ERROR_WAIT_TIMEOUT)
                {
                    return _hasValidFrame;
                }

                if (hr.Code == DXGI_ERROR_ACCESS_LOST)
                {
                    Dispose();
                }

                return false;
            }
            catch
            {
                Dispose();
                return false;
            }
        }

        public unsafe bool TryCopyScreenRegionBgra(int screenX, int screenY, int width, int height, out byte[] bgra)
        {
            bgra = [];
            if (!_hasValidFrame || _context is null || _stagingTexture is null) return false;

            var relX = Math.Clamp(screenX - _monitorBounds.Left, 0, Math.Max(0, _width - 1));
            var relY = Math.Clamp(screenY - _monitorBounds.Top, 0, Math.Max(0, _height - 1));
            var copyW = Math.Min(width, _width - relX);
            var copyH = Math.Min(height, _height - relY);
            if (copyW < 16 || copyH < 16 || copyW != width || copyH != height)
            {
                // Clamp back inside monitor dimensions cleanly when width/height slightly overhang.
                if (copyW < 16 || copyH < 16) return false;
            }

            try
            {
                var mapped = _context.Map(_stagingTexture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    bgra = new byte[width * height * 4];
                    var srcBase = (byte*)mapped.DataPointer;
                    var rowCopyBytes = copyW * 4;
                    var dstStride = width * 4;
                    for (var y = 0; y < copyH; y++)
                    {
                        var srcPtr = srcBase + (long)(relY + y) * mapped.RowPitch + relX * 4;
                        Marshal.Copy((IntPtr)srcPtr, bgra, y * dstStride, rowCopyBytes);
                    }
                    return true;
                }
                finally
                {
                    _context.Unmap(_stagingTexture, 0);
                }
            }
            catch
            {
                return false;
            }
        }

        private bool InitializeForMonitor(RECT targetBounds)
        {
            Dispose();
            try
            {
                using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
                for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
                {
                    using (adapter)
                    {
                        for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                        {
                            using (output)
                            {
                                var outDesc = output.Description;
                                var coords = outDesc.DesktopCoordinates;
                                if (coords.Left == targetBounds.Left &&
                                    coords.Top == targetBounds.Top &&
                                    coords.Right == targetBounds.Right &&
                                    coords.Bottom == targetBounds.Bottom)
                                {
                                    // Skip DXGI duplication on non-identity rotated displays so CopyResource / ROI coords never mismatch.
                                    if (outDesc.Rotation != ModeRotation.Identity && outDesc.Rotation != ModeRotation.Unspecified)
                                    {
                                        return false;
                                    }

                                    D3D11.D3D11CreateDevice(
                                        adapter,
                                        DriverType.Unknown,
                                        DeviceCreationFlags.BgraSupport,
                                        [FeatureLevel.Level_11_0],
                                        out _device,
                                        out _,
                                        out _context);
                                    if (_device is null || _context is null)
                                    {
                                        Dispose();
                                        return false;
                                    }

                                    using var output1 = output.QueryInterface<IDXGIOutput1>();
                                    _duplication = output1.DuplicateOutput(_device);
                                    _monitorBounds = targetBounds;
                                    _width = targetBounds.Right - targetBounds.Left;
                                    _height = targetBounds.Bottom - targetBounds.Top;
                                    _stagingTexture = _device.CreateTexture2D(new Texture2DDescription
                                    {
                                        Width = (uint)_width,
                                        Height = (uint)_height,
                                        MipLevels = 1,
                                        ArraySize = 1,
                                        Format = Format.B8G8R8A8_UNorm,
                                        SampleDescription = new SampleDescription(1, 0),
                                        Usage = ResourceUsage.Staging,
                                        BindFlags = BindFlags.None,
                                        CPUAccessFlags = CpuAccessFlags.Read
                                    });
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                Dispose();
            }

            return false;
        }

        public void Dispose()
        {
            _hasValidFrame = false;
            _duplication?.Dispose();
            _duplication = null;
            _stagingTexture?.Dispose();
            _stagingTexture = null;
            _context?.Dispose();
            _context = null;
            _device?.Dispose();
            _device = null;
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
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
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
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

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
