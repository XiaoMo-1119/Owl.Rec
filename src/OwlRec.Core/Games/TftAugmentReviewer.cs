using System.Diagnostics;
using System.Globalization;
using OwlRec.Core.Models;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace OwlRec.Core.Games;

internal static class TftAugmentReviewer
{
    internal const int PreRollSeconds = 25;
    internal const int PostRollSeconds = 70;
    private const int SampleRate = 6;
    private const int CropX = 224;
    private const int CropY = 102;
    private const int CropWidth = 832;
    private const int CropHeight = 300;
    private static readonly string[] Stages = ["2-1", "3-2", "4-2"];

    internal static string? StageOf(string label) =>
        Stages.FirstOrDefault(stage => label == $"增幅裝置 (Stage {stage})");

    internal static async Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip, string ffmpeg, TftAugmentCatalog.Card[] cards, CancellationToken ct)
    {
        var anchors = clip.Events
            .Where(e => e.EventType == TimelineEventType.Objective)
            .Select(e => (Stage: StageOf(e.Label), e.OffsetSeconds))
            .Where(e => e.Stage is not null)
            .OrderBy(e => e.OffsetSeconds)
            .DistinctBy(e => e.Stage)
            .ToArray();
        if (anchors.Length == 0) return new("Ready", []);

        var engines = OcrEngine.AvailableRecognizerLanguages
            .Select(language => (Language: language, Key: LanguageKey(language.LanguageTag)))
            .Where(entry => entry.Key is not null)
            .GroupBy(entry => entry.Key!)
            .Select(group => (Locale: group.Key, Engine: OcrEngine.TryCreateFromLanguage(group.First().Language)))
            .Where(entry => entry.Engine is not null)
            .Select(entry => (entry.Locale, Engine: entry.Engine!)).ToArray();
        if (engines.Length == 0) return new("OcrUnavailable", []);

        var names = cards.GroupBy(card => card.Locale).ToDictionary(group => group.Key,
            group => group.Select(card => (Key: TftAugmentCatalog.Normalize(card.Name), Card: card))
                .Where(item => item.Key.Length > 0)
                .GroupBy(item => item.Key)
                .Where(items => items.Select(item => item.Card.Name).Distinct().Count() == 1)
                .ToDictionary(items => items.Key, items =>
                {
                    var first = items.First().Card;
                    if (items.Select(item => item.Card.Id).Distinct().Count() == 1) return first;
                    // Different tiers can have the same localized title and different effects.
                    return first with { Id = $"name:{items.Key}", Description = null };
                }));
        var rounds = new List<TftAugmentRound>();
        foreach (var (stage, offset) in anchors)
        {
            ct.ThrowIfCancellationRequested();
            var chapter = clip.Metadata?.Chapters.FirstOrDefault(ch => ch.StartSeconds <= offset && offset < ch.EndSeconds);
            var start = Math.Max(chapter?.StartSeconds ?? 0, offset - PreRollSeconds);
            var end = Math.Min(chapter?.EndSeconds ?? clip.DurationSeconds, offset + PostRollSeconds);
            var tracker = new TftAugmentRoundTracker(stage!, offset);
            if (end > start)
            {
                await ReadFramesAsync(clip.FilePath, ffmpeg, start, end, engines, names, tracker, ct);
            }
            rounds.Add(tracker.GetResult());
        }
        return new("Ready", rounds);
    }

    private static string? LanguageKey(string tag)
    {
        if (tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return "en_US";
        if (tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return tag.Contains("Hant", StringComparison.OrdinalIgnoreCase) ||
                tag.EndsWith("-TW", StringComparison.OrdinalIgnoreCase) ||
                tag.EndsWith("-HK", StringComparison.OrdinalIgnoreCase) ||
                tag.EndsWith("-MO", StringComparison.OrdinalIgnoreCase)
                    ? "zh_TW" : "zh_CN";
        return null;
    }

    private static async Task ReadFramesAsync(string file, string ffmpeg, double start, double end,
        (string Locale, OcrEngine Engine)[] engines, Dictionary<string, Dictionary<string, TftAugmentCatalog.Card>> names,
        TftAugmentRoundTracker tracker, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] {
            "-nostdin", "-hide_banner", "-loglevel", "error", "-threads", "2",
            "-ss", start.ToString(CultureInfo.InvariantCulture), "-i", file,
            "-t", (end - start).ToString(CultureInfo.InvariantCulture),
            "-map", "0:v:0", "-filter_threads", "1",
            "-vf", $"fps={SampleRate},scale=1280:720:force_original_aspect_ratio=decrease,pad=1280:720:(ow-iw)/2:(oh-ih)/2,crop={CropWidth}:{CropHeight}:{CropX}:{CropY},format=gray",
            "-an", "-sn", "-threads", "1", "-f", "rawvideo", "pipe:1" })
        {
            psi.ArgumentList.Add(arg);
        }
        using var process = Process.Start(psi) ?? throw new IOException("Could not start FFmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            var frame = new byte[CropWidth * CropHeight];
            var frameIndex = 0;
            (string Locale, OcrEngine Engine)? selectedEngine = null;
            var icons = new (TftAugmentCatalog.Card Card, float[] Pixels)?[3];
            while (await ReadFrameAsync(process.StandardOutput.BaseStream, frame, ct))
            {
                var offset = start + (double)frameIndex++ / SampleRate;
                var visible = false;
                if (selectedEngine is { } current)
                {
                    visible = IsHeading(await RecognizeAsync(current.Engine, frame, 541, 108, 198, 51, ct));
                }
                else
                {
                    foreach (var engine in engines)
                    {
                        if (!IsHeading(await RecognizeAsync(engine.Engine, frame, 541, 108, 198, 51, ct))) continue;
                        selectedEngine = engine;
                        visible = true;
                        break;
                    }
                }

                if (selectedEngine is not { } active || !names.TryGetValue(active.Locale, out var catalog)) continue;
                if (!visible && tracker.SelectionSettled(offset)) return;
                if (visible)
                {
                    var slots = new TftAugmentCatalog.Card?[3];
                    for (var slot = 0; slot < slots.Length; slot++)
                    {
                        var text = await RecognizeAsync(active.Engine, frame, 251 + slot * 288, 346, 202, 38, ct);
                        slots[slot] = MatchCard(text, catalog);
                        if (slots[slot] is { } card && icons[slot]?.Card.Id != card.Id)
                            icons[slot] = (card, ReadIcon(frame, 352 + slot * 288, 278, 82));
                    }
                    tracker.ObserveOptions(slots, offset);
                }
                else if (tracker.CanObserveSelection(offset))
                {
                    // The chosen card moves to the center and remains visible while the other cards fade.
                    var left = MatchCard(await RecognizeAsync(active.Engine, frame, 251, 346, 202, 38, ct), catalog);
                    var right = MatchCard(await RecognizeAsync(active.Engine, frame, 827, 346, 202, 38, ct), catalog);
                    if (left is null && right is null)
                    {
                        var center = MatchCard(await RecognizeAsync(active.Engine, frame, 513, 335, 254, 59, ct), catalog);
                        tracker.TrySelect(center ?? FindRemainingIcon(frame, icons), offset);
                    }
                }
            }
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new IOException(await stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
            }
            await stderr;
        }
    }

    private static async Task<bool> ReadFrameAsync(Stream stream, byte[] frame, CancellationToken ct) =>
        await stream.ReadAtLeastAsync(frame, frame.Length, false, ct) == frame.Length;

    private static bool IsHeading(string text) =>
        TftAugmentCatalog.Normalize(text) is "選一個" or "选一个" or "chooseone" or "chooseanaugment" or "selectanaugment";

    private static async Task<string> RecognizeAsync(OcrEngine engine, byte[] frame, int x, int y, int width, int height,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var pixels = new byte[width * height * 4];
        var pitch = width * 2;
        for (var row = 0; row < height; row++)
        {
            var sourceOffset = (y - CropY + row) * CropWidth + x - CropX;
            var destOffset = row * pitch * 2;
            for (var column = 0; column < width; column++)
            {
                var value = frame[sourceOffset + column];
                var index = destOffset + column * 2;
                pixels[index] = pixels[index + 1] = value;
            }
            pixels.AsSpan(destOffset, pitch).CopyTo(pixels.AsSpan(destOffset + pitch, pitch));
        }
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
            CryptographicBuffer.CreateFromByteArray(pixels), BitmapPixelFormat.Gray8, width * 2, height * 2);
        return (await engine.RecognizeAsync(bitmap).AsTask(ct)).Text;
    }

    private static TftAugmentCatalog.Card? MatchCard(string text, Dictionary<string, TftAugmentCatalog.Card> catalog)
    {
        var key = TftAugmentCatalog.Normalize(text);
        if (catalog.TryGetValue(key, out var exact)) return exact;
        if (key.Length < 4) return null;
        // Accept one substituted OCR character only when it identifies a unique card.
        TftAugmentCatalog.Card? match = null;
        foreach (var (candidate, card) in catalog)
        {
            if (candidate.Length != key.Length) continue;
            var differences = 0;
            for (var i = 0; i < key.Length && differences <= 1; i++)
                if (candidate[i] != key[i]) differences++;
            if (differences != 1) continue;
            if (match is not null && match.Id != card.Id) return null;
            match = card;
        }
        return match;
    }

    private static TftAugmentCatalog.Card? FindRemainingIcon(byte[] frame, (TftAugmentCatalog.Card Card, float[] Pixels)?[] icons)
    {
        if (icons.Count(icon => icon is not null) < 2) return null;
        var scores = new double[3];
        for (var position = 0; position < 3; position++)
        {
            // The confirming card grows briefly as the other cards disappear.
            foreach (var y in new[] { 264, 272, 280, 288 })
            {
                foreach (var size in new[] { 82, 92, 102 })
                {
                    var observed = ReadIcon(frame, 352 + position * 288, y, size);
                    for (var slot = 0; slot < icons.Length; slot++)
                    {
                        if ((slot != position && position != 1) || icons[slot] is not { } registered) continue;
                        var template = registered.Pixels;
                        var correlation = 0.0;
                        for (var i = 0; i < template.Length; i++) correlation += template[i] * observed[i];
                        scores[slot] = Math.Max(scores[slot], correlation);
                    }
                }
            }
        }
        var rank = Enumerable.Range(0, 3).OrderByDescending(i => scores[i]).ToArray();
        return scores[rank[0]] >= 0.31 && scores[rank[0]] - scores[rank[1]] >= 0.08
            ? icons[rank[0]]?.Card
            : null;
    }

    private static float[] ReadIcon(byte[] frame, int centerX, int centerY, int size)
    {
        const int grid = 18;
        var pixels = new float[grid * grid];
        for (var y = 0; y < grid; y++)
        {
            for (var x = 0; x < grid; x++)
            {
                var ix = centerX - size / 2 + x * size / grid - CropX;
                var iy = centerY - size / 2 + y * size / grid - CropY;
                pixels[y * grid + x] = frame[iy * CropWidth + ix];
            }
        }
        var mean = pixels.Average();
        var sumSquares = 0f;
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] -= mean;
            sumSquares += pixels[i] * pixels[i];
        }
        var norm = Math.Max(MathF.Sqrt(sumSquares), 1);
        for (var i = 0; i < pixels.Length; i++) pixels[i] /= norm;
        return pixels;
    }
}

internal sealed class TftAugmentRoundTracker(string stage, double offsetSeconds)
{
    private readonly List<(string Id, TftAugmentChoice Choice)>[] _slots = [[], [], []];
    private readonly (string? Id, int Confirmations, double Time)[] _pending = new (string?, int, double)[3];
    private TftAugmentChoice? _selected;
    private double? _lastOfferFrame;

    internal void ObserveOptions(IReadOnlyList<TftAugmentCatalog.Card?> slots, double time)
    {
        _lastOfferFrame = time;
        if (slots.Count(slot => slot is not null) >= 2) _selected = null;
        for (var i = 0; i < _slots.Length; i++)
        {
            var card = slots[i];
            if (card is null)
            {
                _pending[i] = default;
                continue;
            }
            var pending = _pending[i];
            _pending[i] = pending.Id == card.Id ? (card.Id, pending.Confirmations + 1, pending.Time) : (card.Id, 1, time);
            var choices = _slots[i];
            if (_pending[i].Confirmations == 2 && (choices.Count == 0 || choices[^1].Id != card.Id))
                choices.Add((card.Id, new(card.Name, card.Description, _pending[i].Time)));
        }
    }

    internal bool CanObserveSelection(double time) => _selected is null && time - _lastOfferFrame is > 0 and <= 0.7;

    internal bool SelectionSettled(double time) => time - _selected?.OffsetSeconds >= 0.8;

    internal bool TrySelect(TftAugmentCatalog.Card? card, double time)
    {
        if (card is null || !CanObserveSelection(time) ||
            !_slots.Any(choices => choices.Count > 0 && choices[^1].Id == card.Id)) return false;
        _selected = new(card.Name, card.Description, time);
        return true;
    }

    internal TftAugmentRound GetResult() => new(stage, offsetSeconds,
        _slots.Select((choices, i) => new TftAugmentSlot(i + 1,
            choices.Count > 0 ? choices[0].Choice : null, choices.Skip(1).Select(item => item.Choice).ToArray())).ToArray(),
        _selected);
}
