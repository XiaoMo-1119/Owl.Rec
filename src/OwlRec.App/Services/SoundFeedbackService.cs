using System.IO;
using System.Media;

namespace OwlRec.App.Services;

/// <summary>
/// Synthesizes soft harmonic frosted-glass UI chime cues matched to Owl.Rec's visual palette.
/// </summary>
public sealed class SoundFeedbackService
{
    // Ascending glass maj7/9 chime for saved clips (G5 -> B5 -> D6 -> F#6)
    private readonly byte[] _saveChimeWav = BuildGlassChimeWav(
        [(783.99, 0.00, 0.22, 0.14), (987.77, 0.045, 0.24, 0.13), (1174.66, 0.09, 0.28, 0.12), (1479.98, 0.135, 0.36, 0.10)]);

    // Crisp airy double crystal ping for bookmarks/highlights (A5 -> E6)
    private readonly byte[] _bookmarkWav = BuildGlassChimeWav(
        [(880.00, 0.00, 0.16, 0.12), (1318.51, 0.05, 0.24, 0.11)]);

    // Sleek indigo status chime for buffer / manual start (E5 -> B5)
    private readonly byte[] _infoWav = BuildGlassChimeWav(
        [(659.25, 0.00, 0.15, 0.10), (987.77, 0.055, 0.22, 0.09)]);

    // Muted warm descending tone for warnings/errors
    private readonly byte[] _errorWav = BuildGlassChimeWav(
        [(392.00, 0.00, 0.15, 0.13), (293.66, 0.09, 0.24, 0.13)],
        harmonicRatio: 0.12);

    public void PlaySaved() => PlayBytes(_saveChimeWav);
    public void PlayBookmark() => PlayBytes(_bookmarkWav);
    public void PlayInfo() => PlayBytes(_infoWav);
    public void PlayError() => PlayBytes(_errorWav);

    private static void PlayBytes(byte[] wavData)
    {
        try
        {
            Task.Run(() =>
            {
                using var ms = new MemoryStream(wavData, writable: false);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            });
        }
        catch
        {
            // Ignore audio device errors.
        }
    }

    private static byte[] BuildGlassChimeWav(
        (double FreqHz, double StartSec, double DurationSec, double Gain)[] notes,
        double harmonicRatio = 0.28)
    {
        const int sampleRate = 44100;
        var totalSeconds = notes.Max(n => n.StartSec + n.DurationSec) + 0.04;
        var totalSamples = (int)Math.Ceiling(totalSeconds * sampleRate);
        var dataBytes = totalSamples * 2;

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        for (var i = 0; i < totalSamples; i++)
        {
            var t = (double)i / sampleRate;
            var mix = 0.0;

            foreach (var note in notes)
            {
                var dt = t - note.StartSec;
                if (dt < 0 || dt > note.DurationSec) continue;

                // Soft 6ms attack + exponential tail decay for click-free glass resonance
                var attack = Math.Min(1.0, dt / 0.006);
                var tailFade = Math.Min(1.0, (note.DurationSec - dt) / 0.025);
                var decay = Math.Exp(-7.5 * (dt / note.DurationSec));
                var env = attack * decay * tailFade;

                var fundamental = Math.Sin(2 * Math.PI * note.FreqHz * dt);
                var octave = Math.Sin(2 * Math.PI * note.FreqHz * 2.0 * dt) * harmonicRatio;
                var shimmer = Math.Sin(2 * Math.PI * note.FreqHz * 3.0 * dt) * (harmonicRatio * 0.25);

                mix += (fundamental + octave + shimmer) * note.Gain * env;
            }

            // Soft tanh limiter to preserve warmth and prevent clipping
            var limited = Math.Tanh(mix * 1.15) * 0.85;
            bw.Write((short)(Math.Clamp(limited, -1.0, 1.0) * short.MaxValue));
        }

        return ms.ToArray();
    }
}
