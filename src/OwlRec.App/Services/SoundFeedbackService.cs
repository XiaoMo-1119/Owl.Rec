using System.IO;
using System.Media;

namespace OwlRec.App.Services;

/// <summary>
/// Synthesizes soft harmonic frosted-glass UI chime cues matched to Owl.Rec's visual palette.
/// </summary>
public sealed class SoundFeedbackService
{
    private const int SampleRate = 44100;

    // Ascending glass maj7/9 chime for saved clips (G5 -> B5 -> D6 -> F#6)
    private readonly double[] _saveSamples = BuildGlassChimeSamples(
        [(783.99, 0.00, 0.22, 0.14), (987.77, 0.045, 0.24, 0.13), (1174.66, 0.09, 0.28, 0.12), (1479.98, 0.135, 0.36, 0.10)]);

    // Crisp airy double crystal ping for bookmarks/highlights (A5 -> E6)
    private readonly double[] _bookmarkSamples = BuildGlassChimeSamples(
        [(880.00, 0.00, 0.16, 0.12), (1318.51, 0.05, 0.24, 0.11)]);

    // Sleek indigo status chime for buffer / manual start (E5 -> B5)
    private readonly double[] _infoSamples = BuildGlassChimeSamples(
        [(659.25, 0.00, 0.15, 0.10), (987.77, 0.055, 0.22, 0.09)]);

    // Muted warm descending tone for warnings/errors
    private readonly double[] _errorSamples = BuildGlassChimeSamples(
        [(392.00, 0.00, 0.15, 0.13), (293.66, 0.09, 0.24, 0.13)],
        harmonicRatio: 0.12);

    public void PlaySaved(double volume = 1.0) => PlaySamples(_saveSamples, volume);
    public void PlayBookmark(double volume = 1.0) => PlaySamples(_bookmarkSamples, volume);
    public void PlayInfo(double volume = 1.0) => PlaySamples(_infoSamples, volume);
    public void PlayError(double volume = 1.0) => PlaySamples(_errorSamples, volume);

    private static void PlaySamples(double[] samples, double volume)
    {
        var gain = double.IsFinite(volume) ? Math.Clamp(volume, 0.0, 1.0) : 0.8;
        if (gain <= 0.001) return;

        try
        {
            var wavData = EncodeWav(samples, gain);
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

    private static double[] BuildGlassChimeSamples(
        (double FreqHz, double StartSec, double DurationSec, double Gain)[] notes,
        double harmonicRatio = 0.28)
    {
        var totalSeconds = notes.Max(n => n.StartSec + n.DurationSec) + 0.04;
        var totalSamples = (int)Math.Ceiling(totalSeconds * SampleRate);
        var samples = new double[totalSamples];

        for (var i = 0; i < totalSamples; i++)
        {
            var t = (double)i / SampleRate;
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
            samples[i] = Math.Tanh(mix * 1.15) * 0.85;
        }

        return samples;
    }

    private static byte[] EncodeWav(double[] samples, double volume)
    {
        var dataBytes = samples.Length * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        for (var i = 0; i < samples.Length; i++)
        {
            var scaled = Math.Clamp(samples[i] * volume, -1.0, 1.0);
            bw.Write((short)(scaled * short.MaxValue));
        }

        return ms.ToArray();
    }
}
