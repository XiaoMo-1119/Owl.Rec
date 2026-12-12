using System.Diagnostics;
using NAudio.Wave;

namespace OwlRec.App.Services;

internal sealed class PlayerAudioBuffer(Action onDiscontinuity) : IWaveProvider
{
    internal const int PacketBytes = 960 * 2 * sizeof(short);
    // Prefill beyond the device's first read to absorb short message dispatch stalls.
    private const int StartBytes = 6 * PacketBytes;
    private const int CapacityBytes = 12 * PacketBytes;
    private static readonly WaveFormat Format = new(48000, 16, 2);
    private readonly BufferedWaveProvider _queue = new(Format) { BufferLength = CapacityBytes, ReadFully = false };
    private readonly object _gate = new();
    private bool _primed;
    private bool _failed;

    public WaveFormat WaveFormat => Format;

    internal bool WritePacket(byte[] packet)
    {
        lock (_gate)
        {
            if (_failed) return false;
            if (_queue.BufferedBytes <= CapacityBytes - PacketBytes)
            {
                _queue.AddSamples(packet, 0, PacketBytes);
                _primed |= _queue.BufferedBytes >= StartBytes;
                return _primed;
            }

            // A full queue means the native clock has fallen too far behind the video.
            _failed = true;
        }
        Trace.TraceWarning("The native playback queue exceeded its latency limit.");
        onDiscontinuity();
        return false;
    }

    internal void Flush()
    {
        lock (_gate)
        {
            _queue.ClearBuffer();
            _primed = false;
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        int read = 0;
        bool starved = false;
        lock (_gate)
        {
            if (_primed && !_failed)
            {
                read = _queue.Read(buffer, offset, count);
                starved = read < count;
                _failed = starved;
            }
        }

        if (read < count) Array.Clear(buffer, offset + read, count - read);
        if (starved)
        {
            Trace.TraceWarning("The native playback queue ran out of samples ({0} of {1} bytes).", read, count);
            onDiscontinuity();
        }
        return count;
    }
}
