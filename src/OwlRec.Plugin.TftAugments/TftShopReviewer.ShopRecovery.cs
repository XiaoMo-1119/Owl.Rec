using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Windows.Media.Ocr;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    private const int MaxRecoveryWindows = 40;
    internal const int MaxRecoveryFrames = 7;
    internal const double RecoveryFrameInterval = 0.10;
    private const double RecoverySettleSeconds = 0.12;
    private const double RecoveryMinWindowSeconds = 0.24;
    private const double RecoverySignatureTolerance = 8.0;

    internal readonly record struct ShopRecoveryWindow(double Start, double End);

    // Triggers are hints, not proof of a refresh. They bound one short search
    // around an accepted 2 fps snapshot, and are never sent to accounting again.
    internal static ShopRecoveryWindow? PlanRecoveryWindow(
        double anchor, double duration, IReadOnlyList<double> sortedBoundaries,
        double? previousSnapshot = null, double? nextSnapshot = null)
    {
        if (!double.IsFinite(anchor) || !double.IsFinite(duration) || anchor < 0 || anchor >= duration)
            return null;

        double? trigger = null;
        var end = Math.Min(duration, anchor + 0.40);
        foreach (var boundary in sortedBoundaries)
        {
            if (boundary <= anchor)
                trigger = boundary;
            else
            {
                end = Math.Min(end, boundary - RecoverySettleSeconds);
                break;
            }
        }

        if (trigger is not double after ||
            anchor - after < RecoverySettleSeconds || anchor - after > ActionObservationWindow)
            return null;

        var start = Math.Max(after + RecoverySettleSeconds, anchor - 0.24);
        if (previousSnapshot is double prev) start = Math.Max(start, (prev + anchor) / 2);
        if (nextSnapshot is double next) end = Math.Min(end, (anchor + next) / 2);
        return start <= anchor && end >= anchor && end - start >= RecoveryMinWindowSeconds
            ? new(start, end)
            : null;
    }

    private static async Task RecoverShopSlotsAsync(
        ClipRecord clip,
        string ffmpegPath,
        List<MutableShopFrame> baseline,
        (string Locale, OcrEngine Engine)[] engines,
        TftShopChampionCatalogs catalogs,
        bool collectLuck, bool deep,
        CancellationToken ct)
    {
        var boundaries = (clip.Metadata?.TftShopActionHints ?? [])
            .Where(h => string.Equals(h.Action, "reroll", StringComparison.OrdinalIgnoreCase))
            .Select(h => h.OffsetSeconds)
            .Concat((clip.Events ?? [])
                .Where(IsShopStageEvent)
                .Select(e => e.OffsetSeconds))
            .Where(t => double.IsFinite(t) && t >= 0 && t < clip.DurationSeconds)
            .Distinct().OrderBy(t => t).ToArray();
        if (boundaries.Length == 0) return;
        var cuts = ShopRereadBoundaries(clip, includeTriggers: false);

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(deep ? 60 : 30));
        var shops = baseline.Where(f => !f.IsXpOnlyUpdate).ToArray();
        var triggers = (clip.Metadata?.TftShopActionHints ?? []).Where(h => h.Action == "reroll")
            .Select(h => h.OffsetSeconds).Order().ToArray();
        var priority = Enumerable.Range(0, shops.Length)
            .OrderByDescending(i => triggers.Count(t => Math.Abs(t - shops[i].OffsetSeconds) <= 4))
            .ThenBy(i => StillMissingShopSlots(shops[i], collectLuck).Count());
        var attempts = 0;
        foreach (var i in priority)
        {
            ct.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested || attempts >= MaxRecoveryWindows) break;
            var shop = shops[i];
            if (shop.InitialOccupancy is not { } original ||
                shop.ShopLocale is not { } locale ||
                catalogs.Find(locale) is not { } matcher)
                continue;

            // A missing card known to have disappeared is not promoted to a
            // displayed unpurchased card (and is not inferred as a purchase).
            var missing = StillMissingShopSlots(shop, collectLuck).ToArray();
            if (missing.Length == 0) continue;
            var window = PlanRecoveryWindow(shop.OffsetSeconds, clip.DurationSeconds, boundaries,
                i > 0 ? shops[i - 1].OffsetSeconds : null,
                i + 1 < shops.Length ? shops[i + 1].OffsetSeconds : null);
            if (window is not { } search || cuts.Any(cut => cut >= search.Start && cut <= search.End)) continue;

            var engine = engines.First(e => e.Locale == locale).Engine;
            attempts++;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                var evidence = new RecoverySlotEvidence[5];
                var seenLabels = new HashSet<ulong>[5];
                foreach (var slot in missing)
                {
                    evidence[slot] = new();
                    seenLabels[slot] = new();
                }
                var retryContrast = collectLuck && original.All(present => present);
                var run = new RecoveryShopRun();

                var cleanDecode = await ReadShopRecoveryFramesAsync(clip.FilePath, ffmpegPath, search,
                    async (number, bytes, rgb, token) =>
                    {
                        if (run.Ended || !run.Accept(MatchesRecoverySnapshot(bytes, original, shop.Signatures, shop.UsesBrightShopBar)))
                            return;
                        foreach (var s in missing)
                        {
                            // A duplicate source label, or two treatments of one frame,
                            // must not count as two corroborating OCR observations.
                            if (evidence[s].HasConflict || !seenLabels[s].Add(HashShopLabel(bytes, s))) continue;
                            var text = await OcrSlotNameAsync(bytes, s, engine, token);
                            var match = matcher.MatchRecovery(TftShopChampionMatcher.Parse(text));
                            if (match is null && retryContrast)
                            {
                                text = await OcrSlotNameAsync(bytes, s, engine, token, enhanceContrast: true);
                                match = matcher.MatchRecovery(TftShopChampionMatcher.Parse(text));
                            }
                            if (rgb is not null)
                            {
                                // In a deep pass a tight label crop can remove the coin
                                // and price. Colour may veto a tier, never identify a unit.
                                var tier = LabelTier(rgb, s);
                                if (match is null && tier.HasValue)
                                {
                                    text = await OcrCropUpscaled2xAsync(bytes, FirstSlotX + SlotStride * s + NameOffsetX,
                                        NameY + 8, 145, 32, engine, token, enhanceContrast: true);
                                    match = matcher.MatchRecovery(TftShopChampionMatcher.Parse(text));
                                }
                                if (tier.HasValue && match is not null && match.Cost != tier) continue;
                            }
                            evidence[s].Observe(number, match);
                        }
                    }, timeout.Token, deep);

                // Failed/truncated decode leaves the baseline untouched.
                if (cleanDecode)
                    shop.RecoveredDisplaySlots = (shop.RecoveredDisplaySlots ?? [])
                        .Concat(missing.Select(s => evidence[s].ToSlot(s + 1)).OfType<ObservedSlot>()).ToArray();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The optional scan ran out of time. The baseline is still valid.
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or ExternalException or
                UnauthorizedAccessException or ArgumentException)
            {
                // Failure to open this window or run optional OCR must not
                // discard the completed review. No need to retry a broken reader.
                Debug.WriteLine($"TFT optional shop slot recovery failed ({error.GetType().Name}).");
                break;
            }
        }
        ct.ThrowIfCancellationRequested();
    }

    internal static int? LabelTier(byte[] rgb, int slot)
    {
        if (rgb.Length != FrameBytes * 3 || slot is < 0 or > 4) return null;
        Span<int> votes = stackalloc int[6];
        votes.Clear();
        for (var y = NameY + 14; y < NameY + 34; y += 2)
        for (var x = 104; x < 154; x += 2)
        {
            var index = (y * CropWidth + FirstSlotX + SlotStride * slot + x) * 3;
            int r = rgb[index], g = rgb[index + 1], b = rgb[index + 2];
            if (g > r + 24 && g > b + 9) votes[2]++;
            else if (b > g + 23 && b > r + 35 && g >= r) votes[3]++;
            else if (r > g + 35 && b > g + 35) votes[4]++;
            else if (r > g + 38 && g > b + 26) votes[5]++;
        }
        for (var tier = 2; tier <= 5; tier++) if (votes[tier] >= 190) return tier;
        return null;
    }

    internal static ProcessStartInfo CreateShopRecoveryStartInfo(
        string filePath, string ffmpegPath, ShopRecoveryWindow window, bool deep = false)
    {
        static string Seconds(double value) => value.ToString("F6", CultureInfo.InvariantCulture);
        var duration = Seconds(window.End - window.Start);
        var sampleInterval = Seconds(RecoveryFrameInterval);
        // Select from decoded timestamps; using fps=10 here would create
        // duplicates in lower-rate input that falsely corroborate OCR.
        var filter = $"trim=duration={duration}," +
            $"select='isnan(prev_selected_t)+gte(t-prev_selected_t,{sampleInterval})',{ShopCropFilter}";
        if (deep) filter = filter.Replace("format=gray", "format=rgb24", StringComparison.Ordinal);
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        string[] args =
        [
            "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror",
            "-threads", "1", "-ss", Seconds(window.Start), "-i", filePath, "-map", "0:v:0",
            "-filter_threads", "1", "-vf", filter, "-an", "-sn", "-t", duration,
            "-threads", "1", "-frames:v", MaxRecoveryFrames.ToString(CultureInfo.InvariantCulture),
            "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", deep ? "rgb24" : "gray", "pipe:1"
        ];
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        return startInfo;
    }

    internal static async Task<bool> ReadShopRecoveryFramesAsync(
        string filePath, string ffmpegPath, ShopRecoveryWindow window,
        Func<int, byte[], byte[]?, CancellationToken, Task> consume, CancellationToken ct, bool deep = false)
    {
        ct.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = CreateShopRecoveryStartInfo(filePath, ffmpegPath, window, deep) };
        if (!process.Start()) return false;
        using var stop = ct.Register(() => StopRecoveryProcess(process));
        try
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }

            // Drain stderr without recording file names or metadata in logs.
            var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            var stdout = process.StandardOutput.BaseStream;
            var buffer = new byte[FrameBytes];
            var rgb = deep ? new byte[FrameBytes * 3] : null;
            for (var number = 0; number < MaxRecoveryFrames; number++)
            {
                if (!await ReadExactAsync(stdout, rgb ?? buffer, ct, requireCompleteFrame: true)) break;
                if (rgb is not null)
                    for (int i = 0, j = 0; i < buffer.Length; i++, j += 3)
                        buffer[i] = (byte)((77 * rgb[j] + 150 * rgb[j + 1] + 29 * rgb[j + 2] + 128) >> 8);
                await consume(number, buffer, rgb, ct);
            }

            await process.WaitForExitAsync(ct);
            await drain;
            ct.ThrowIfCancellationRequested();
            return process.ExitCode == 0;
        }
        finally
        {
            StopRecoveryProcess(process);
        }
    }

    private static void StopRecoveryProcess(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or
            AggregateException or NotSupportedException) { }
    }

    internal static bool MatchesRecoverySnapshot(byte[] crop, bool[] occupied, byte[][] signatures, bool brightAnchor = false)
    {
        if (!IsShopBarLikelyOpen(crop, allowBrightOpeningHud: brightAnchor)) return false;
        for (var s = 0; s < 5; s++)
        {
            var (isOccupied, signature) = InspectSlotPortrait(crop, s);
            // Require every portrait (including the unreadable target) to
            // resemble the existing snapshot, not just some matching names.
            if (isOccupied != occupied[s] ||
                (isOccupied && ComputeL1Diff(signature, signatures[s]) > RecoverySignatureTolerance))
                return false;
        }
        return true;
    }

    // An animation, obscured panel, purchase, or video cut separates evidence.
    // Once a matching run ends, don't combine later frames from the same window.
    internal sealed class RecoveryShopRun
    {
        private bool _started;
        public bool Ended { get; private set; }

        public bool Accept(bool matchesSnapshot)
        {
            if (Ended) return false;
            if (!matchesSnapshot)
            {
                Ended = _started;
                return false;
            }
            _started = true;
            return true;
        }
    }

    internal static TftChampionInfo? MatchRecoveryChampion(string text, IReadOnlyList<TftChampionInfo> catalog) =>
        new TftShopChampionMatcher(catalog).MatchRecovery(TftShopChampionMatcher.Parse(text));

    internal sealed class RecoverySlotEvidence
    {
        private int _lastFrame = -1;
        private TftChampionInfo? _champion;
        private int _matches;
        private bool _conflict;
        internal bool HasConflict => _conflict;

        public void Observe(int nativeFrame, TftChampionInfo? champion)
        {
            if (nativeFrame <= _lastFrame) return;
            _lastFrame = nativeFrame;
            if (champion is null) return;
            if (_champion is not null && _champion.Id != champion.Id)
            {
                _conflict = true;
                return;
            }
            _champion = champion;
            _matches++;
        }

        public ObservedSlot? ToSlot(int slot) =>
            !_conflict && _matches >= 2 && _champion is { } accepted
                ? new(slot, accepted.Name, accepted.Cost, false, accepted.ImageFile,
                    ExactChampionId: accepted.Id, SameShopOcrConfirmed: true)
                : null;
    }

    private static IEnumerable<ObservedSlot> GetDisplayedSlots(ObservedShopFrame frame)
    {
        if (frame.RecoveredDisplaySlots is not { Count: > 0 } extra) return frame.Slots;
        var originalSlots = frame.Slots.Select(s => s.Slot).ToHashSet();
        return frame.Slots.Concat(extra.Where(s => !s.Purchased && s.Slot is >= 1 and <= 5 &&
            originalSlots.Add(s.Slot))).OrderBy(s => s.Slot);
    }
}
