using System.Diagnostics;
using OwlRec.Core.Models;

namespace OwlRec.Core.Capture;

public sealed class EncoderProber
{
    private static readonly string[] H264Candidates =
    [
        "h264_nvenc",
        "h264_amf",
        "h264_qsv",
        "libx264"
    ];

    private static readonly string[] HevcCandidates =
    [
        "hevc_nvenc",
        "hevc_amf",
        "hevc_qsv",
        "libx265"
    ];

    private static readonly string[] CandidateEncoders =
    [
        "h264_nvenc",
        "h264_amf",
        "h264_qsv",
        "libx264",
        "hevc_nvenc",
        "hevc_amf",
        "hevc_qsv",
        "libx265"
    ];

    public async Task<List<string>> ProbeAvailableEncodersAsync(string ffmpegPath, CancellationToken ct = default)
    {
        var available = new List<string>();
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
        {
            return available;
        }

        foreach (var encoder in CandidateEncoders)
        {
            ct.ThrowIfCancellationRequested();
            if (await TestEncoderAsync(ffmpegPath, encoder, ct))
            {
                available.Add(encoder);
            }
        }

        return available;
    }

    public static bool IsHevcEncoder(string? encoder) =>
        !string.IsNullOrWhiteSpace(encoder) &&
        (encoder.Contains("hevc", StringComparison.OrdinalIgnoreCase) ||
         encoder.Contains("265", StringComparison.OrdinalIgnoreCase));

    public static string ResolveEncoder(EncoderPreference preference, IReadOnlyList<string> available) =>
        ResolveEncoder(preference, VideoCodec.H264, available);

    public static string ResolveEncoder(EncoderPreference preference, VideoCodec codec, IReadOnlyList<string> available)
    {
        if (available.Count == 0)
        {
            return codec == VideoCodec.H265 ? "libx265" : "libx264";
        }

        var preferred = codec == VideoCodec.H265
            ? preference switch
            {
                EncoderPreference.Nvenc => "hevc_nvenc",
                EncoderPreference.Amf => "hevc_amf",
                EncoderPreference.Qsv => "hevc_qsv",
                EncoderPreference.X264 => "libx265",
                _ => string.Empty
            }
            : preference switch
            {
                EncoderPreference.Nvenc => "h264_nvenc",
                EncoderPreference.Amf => "h264_amf",
                EncoderPreference.Qsv => "h264_qsv",
                EncoderPreference.X264 => "libx264",
                _ => string.Empty
            };

        if (!string.IsNullOrEmpty(preferred) && available.Contains(preferred, StringComparer.OrdinalIgnoreCase))
        {
            return preferred;
        }

        var ordered = codec == VideoCodec.H265 ? HevcCandidates : H264Candidates;
        foreach (var candidate in ordered)
        {
            if (available.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        foreach (var candidate in CandidateEncoders)
        {
            if (available.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return available[0];
    }

    private static async Task<bool> TestEncoderAsync(string ffmpegPath, string encoder, CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=640x360:d=0.1 -c:v {encoder} -f null -",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null) return false;

            await proc.WaitForExitAsync(timeoutCts.Token);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
