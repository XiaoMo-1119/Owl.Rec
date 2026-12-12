using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

// Confirm a red anchor with a settled VS pair or a complete eight-player result.
internal static class TftReplayLossReviewer
{
    private const int W = 200, H = 760, Fps = 2;
    private const string Filter = "fps=2,scale=1920:1080,crop=200:760:1720:150";
    private static readonly double[] Angles = [0.36,.62,.88,1.13,1.4,1.7,1.95,2.22,2.5,2.73,3.1,3.38,3.65,3.9,4.17,4.45,4.72,5,5.26,5.5,5.8];
    private static readonly (int X, int Y)[][] GoldSamples = RingSamples(147, 38);
    private static readonly (int X, int Y)[][] RedSamples = RingSamples(159, 29);
    private sealed record Row(int Y, int Red, int Green, int Vs, byte[] Sig);
    private sealed record Scan(int Index, Row Local, Row[] Rivals);

    internal static async Task<TftReplayLoss[]> AnalyzeAsync(ClipRecord clip, string ffmpeg, CancellationToken ct)
    {
        if (clip.GameId != "tft" || clip.Metadata?.TftQueueMode is not ("ranked" or "normal") ||
            clip.Metadata?.TftFinalBoard is not { SetNumber: 19, GamePatch: null or "19.1" or "16.24" } ||
            clip.ClipType == ClipType.TrimmedExport || !File.Exists(clip.FilePath)) return [];
        var hits = new List<TftReplayLoss>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(42));
        var retries = new List<(double Start, double End, string Stage)>();
        try
        {
            foreach (var anchor in clip.Events.Where(e => e.EventType == TimelineEventType.TftRoundNonWin).Take(30))
            {
                if (anchor.Label is not { Length: 9 } label || !label.StartsWith("Stage ", StringComparison.Ordinal) ||
                    label[6] is < '2' or > '8' || label[7] != '-' || label[8] is not ('1' or '2' or '3' or '5' or '6') ||
                    !double.IsFinite(anchor.OffsetSeconds) || anchor.OffsetSeconds < 6 || anchor.OffsetSeconds >= clip.DurationSeconds ||
                    clip.Events.Any(e => e.Label == label && e.EventType is TimelineEventType.TftRoundWin or TimelineEventType.TftRoundHudWin or TimelineEventType.TftRoundDraw or TimelineEventType.TftRoundLoss))
                    continue;
                var end = anchor.OffsetSeconds;
                var start = Math.Max(0, end - 34);
                if (clip.Metadata?.Chapters is { Count: > 0 } chapters)
                {
                    // Never pair across a cut, even if there is no gap in the stitched MP4.
                    var containing = chapters.Where(c => end >= c.StartSeconds && end < c.EndSeconds).Take(2).ToArray();
                    if (containing.Length != 1) continue;
                    start = Math.Max(start, containing[0].StartSeconds + 0.15);
                }
                if (end - start < 6) continue;
                // Give every round a settlement pass before spending the
                // remaining decode budget on long opponent tracking windows.
                var tail = Math.Max(start, end - 11);
                if (await ReadWindowAsync(clip.FilePath, ffmpeg, tail, end, limit.Token))
                    hits.Add(new(label[6..], end));
                else if (tail > start)
                    retries.Add((start, end, label[6..]));
            }
            foreach (var retry in retries)
            {
                if (await ReadWindowAsync(clip.FilePath, ffmpeg, retry.Start, retry.End, limit.Token))
                    hits.Add(new(retry.Stage, retry.End));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
        { Debug.WriteLine($"TFT optional loss review: {ex.GetType().Name}"); }
        ct.ThrowIfCancellationRequested();
        return hits.DistinctBy(h => h.Stage).OrderBy(h => h.OffsetSeconds).ToArray();
    }

    internal static async Task<bool> ReadWindowAsync(string file, string ffmpeg, double start, double end, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-threads", "1",
            "-ss", start.ToString("F6", CultureInfo.InvariantCulture), "-i", file,
            "-t", (end-start).ToString("F6", CultureInfo.InvariantCulture), "-filter_threads", "1", "-vf", Filter,
            "-an", "-sn", "-frames:v", "68", "-threads", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1" })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi);
        if (process is null) return false;
        using var stop = ct.Register(() => Stop(process));
        try
        {
            var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            var frames = new List<Scan>(68);
            var buffer = new byte[W * H * 3];
            var boards = new Dictionary<int,int>();
            var priorPixels = new byte[buffer.Length];
            var stdout = process.StandardOutput.BaseStream;
            for (int n = 0; n < 68; ++n)
            {
                var read = await stdout.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
                if (read != buffer.Length) break;
                if (n > 0 && buffer.AsSpan().SequenceEqual(priorPixels)) continue;
                buffer.CopyTo(priorPixels, 0);
                var mask = start + n / (double)Fps >= end - 11 ? SettledBoard(buffer) : 0;
                if (mask != 0)
                {
                    if (boards.TryGetValue(mask, out var prior) && n - prior >= Fps)
                    {
                        Stop(process);
                        await process.WaitForExitAsync(ct);
                        await drain;
                        return true;
                    }
                    boards.TryAdd(mask, n);
                }
                if (ReadFrame(buffer, n) is { } frame) frames.Add(frame);
            }
            await process.WaitForExitAsync(ct);
            await drain;
            return process.ExitCode == 0 && Confirm(frames);
        }
        finally { Stop(process); }
    }

    // Standard 1080p leaderboard. The local row is taller and shifts every
    // row below it. Only a full board with four wins and four losses rules
    // out a tied pair without a VS tag. Never guess from the local X alone.
    internal static int SettledBoard(byte[] pixels)
    {
        if (pixels.Length != W * H * 3) return 0;
        int result = 0;
        for (int local = 0; local < 8; local++)
        {
            int y = 55 + 80 * local;
            if (Count(pixels, 96, y + 24, 13, 13, 1) < 25 ||
                Count(pixels, 96, y + 24, 13, 13, 2) >= 6) continue;
            int dark = 0;
            for (int dy = -14; dy <= 14; dy++)
            for (int x = 65; x < 108; x++)
            {
                int offset = ((y + dy) * W + x) * 3;
                if (pixels[offset] < 65 && pixels[offset+1] < 65 && pixels[offset+2] < 75) dark++;
            }
            if (dark < 800 || Count(pixels, 115, y + 7, 13, 13, 2) >= 10 ||
                Count(pixels, 115, y + 7, 13, 13, 1) >= 10) continue;
            int wins = 0, losses = 0;
            for (int row = 0; row < 8; row++)
            {
                if (row == local) continue;
                int top = (row < local ? 68 : 80) + row * 80 - 6;
                int red = Count(pixels, 115, top, 13, 13, 1);
                int green = Count(pixels, 115, top, 13, 13, 2);
                if (green is >= 12 and <= 65 && red < 6) wins |= 1 << row;
                else if (red is >= 12 and <= 65 && green < 6) losses++;
                else break;
            }
            if (losses != 3 || System.Numerics.BitOperations.PopCount((uint)wins) != 4) continue;
            if (result != 0) return 0;
            result = ((local + 1) << 8) | wins;
        }
        return result;
    }

    private static bool Confirm(List<Scan> frames)
    {
        var pairs = new List<(int Before, int After, Row Rival)>();
        foreach (var before in frames)
        {
            var vs = before.Rivals.Where(o => o.Vs > 185).Take(2).ToArray();
            if (vs.Length != 1 || before.Local.Vs > 185 || before.Local.Red >= 10 || before.Local.Green >= 10) continue;
            var rival = vs[0];
            if (rival.Red >= 10 || rival.Green >= 10) continue; // Do not carry a previous result into this fight.
            foreach (var after in frames)
            {
                if (after.Index - before.Index is < Fps or > 18 * Fps || Distance(after.Local, before.Local) > 32 ||
                    after.Local.Red < 14 || after.Local.Green >= 7) continue;
                var ranked = after.Rivals.Select(r => (Row: r, Distance: Distance(r, rival))).OrderBy(x => x.Distance).Take(2).ToArray();
                if (ranked.Length == 0 || ranked[0].Distance > 25 ||
                    (ranked.Length == 2 && ranked[1].Distance < ranked[0].Distance + 12)) continue;
                var result = ranked[0].Row;
                if (result.Vs > 160 || result.Green < 10 || result.Red >= 8) continue;
                if (pairs.Exists(p => Math.Abs(p.Before - before.Index) >= 1 && Math.Abs(p.After - after.Index) >= 1 &&
                    Distance(p.Rival, rival) <= 20))
                    return true;
                pairs.Add((before.Index, after.Index, rival));
            }
        }
        return false;
    }

    private static Scan? ReadFrame(byte[] f, int index)
    {
        var locals = Rings(f, GoldSamples, true);
        if (locals.Count != 1) return null;
        var local = ReadRow(f, locals[0], true);
        var rivals = Rings(f, RedSamples, false).Where(y => Math.Abs(y - local.Y) > 40).Select(y => ReadRow(f, y, false)).ToArray();
        return new Scan(index, local, rivals);
    }

    private static List<int> Rings(byte[] f, (int X, int Y)[][] samples, bool gold)
    {
        var found = new List<(int Y, int Votes)>();
        for (var y = 43; y < H - 44; ++y)
        {
            int votes = 0;
            foreach (var angle in samples)
            {
                foreach (var (x, dy) in angle)
                {
                    int i = ((y + dy) * W + x) * 3;
                    if (!Ink(f[i], f[i+1], f[i+2], gold ? 0 : 1)) continue;
                    ++votes; break;
                }
            }
            if (votes >= (gold ? 16 : 12)) found.Add((y, votes));
        }
        var best = new List<int>();
        foreach (var mark in found.OrderByDescending(x => x.Votes))
            if (!best.Exists(y => Math.Abs(y - mark.Y) < 40)) best.Add(mark.Y);
        return best;
    }

    private static Row ReadRow(byte[] f, int y, bool local)
    {
        var upper = y + (local ? 29 : 18) - 7;
        var left = local ? 86 : 104;
        var cx = local ? 147 : 159;
        var sig = new List<byte>(120);
        for (var dy = -12; dy <= 12; dy += 4)
        for (var dx = -12; dx <= 12; dx += 4)
        {
            if (dx*dx + dy*dy >= 180) continue;
            var i = ((y+dy) * W + cx+dx)*3;
            sig.Add(f[i]); sig.Add(f[i+1]); sig.Add(f[i+2]);
        }
        return new Row(y, Count(f,left,upper,22,19,1), Count(f,left,upper,22,19,2), Count(f,51,y+15,47,22,3), sig.ToArray());
    }

    private static int Count(byte[] f, int x, int y, int w, int h, int kind)
    {
        int count = 0;
        for (int yy = y; yy < Math.Min(H, y+h); ++yy)
        for (int xx = x; xx < x+w; ++xx)
        {
            var i = (yy*W+xx)*3;
            if (Ink(f[i], f[i+1], f[i+2], kind)) count++;
        }
        return count;
    }

    private static bool Ink(int r, int g, int b, int kind) => kind switch
    {
        0 => r >= 135 && g >= 102 && r >= g && g*10 >= b*16 && r-b > 65,
        1 => r >= 125 && r*100 > 195*g && r*100 > 135*b,
        2 => g >= 80 && g*10 > 16*r && g*100 > 105*b && b > 42 && b*10 >= r*9,
        _ => r > 125 && r*100 > 175*g && r*100 > 125*b
    };

    private static double Distance(Row a, Row b)
    {
        int d = 0;
        for (int i = 0; i < a.Sig.Length; ++i) d += Math.Abs((int)a.Sig[i] - b.Sig[i]);
        return (double)d / a.Sig.Length;
    }

    private static (int X, int Y)[][] RingSamples(int x, int r) => Angles.Select(a => Enumerable.Range(-5, 11)
        .Select(dr => ((int)Math.Round(x + Math.Cos(a)*(r+dr)), (int)Math.Round(Math.Sin(a)*(r+dr)))).ToArray()).ToArray();

    private static void Stop(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
    }
}
