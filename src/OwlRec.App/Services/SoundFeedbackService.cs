using System.IO;
using System.Media;

namespace OwlRec.App.Services;

public sealed class SoundFeedbackService
{
    private readonly byte[] _saveChimeWav = BuildDualToneWav(784, 1046.5, 95, 130, 0.16);
    private readonly byte[] _bookmarkWav = BuildDualToneWav(880, 1174.6, 55, 70, 0.12);
    private readonly byte[] _errorWav = BuildDualToneWav(330, 260, 110, 140, 0.16);

    public void PlaySaved() => PlayBytes(_saveChimeWav);
    public void PlayBookmark() => PlayBytes(_bookmarkWav);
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

    private static byte[] BuildDualToneWav(double f1, double f2, int ms1, int ms2, double amp)
    {
        const int sampleRate = 22050;
        var n1 = sampleRate * ms1 / 1000;
        var n2 = sampleRate * ms2 / 1000;
        var totalSamples = n1 + n2;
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
            var isFirst = i < n1;
            var freq = isFirst ? f1 : f2;
            var localIdx = isFirst ? i : i - n1;
            var localLen = isFirst ? n1 : n2;

            var env = Math.Sin(Math.PI * localIdx / Math.Max(1, localLen - 1));
            var sample = Math.Sin(2 * Math.PI * freq * localIdx / sampleRate) * amp * env;
            bw.Write((short)(Math.Clamp(sample, -1.0, 1.0) * short.MaxValue));
        }

        return ms.ToArray();
    }
}
