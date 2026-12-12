using System.Diagnostics;
using System.Windows.Threading;
using NAudio.Wave;

namespace OwlRec.App.Services;

/// <summary>Plays decoded video audio in the Owl.Rec process's Windows audio session.</summary>
internal sealed class PlayerAudioOutput(Dispatcher dispatcher) : IDisposable
{
    private const int PacketBytes = 960 * 2 * sizeof(short);
    private static readonly WaveFormat Format = new(48000, 16, 2);
    private readonly byte[] _packet = new byte[PacketBytes];
    private readonly BufferedWaveProvider _buffer = new(Format)
    {
        BufferDuration = TimeSpan.FromMilliseconds(120),
        ReadFully = true,
    };
    private WaveOutEvent? _output;
    private Guid _session;

    public event Action<Guid>? Failed;

    public bool Open(Guid session)
    {
        Dispose();
        var output = new WaveOutEvent { DesiredLatency = 40, NumberOfBuffers = 2 };
        try
        {
            output.Init(_buffer);
            _session = session;
            _output = output;
            output.PlaybackStopped += OnPlaybackStopped;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not start player audio: {ex.Message}");
            if (_output is null) output.Dispose();
            else Dispose();
            return false;
        }
    }

    public void Write(Guid session, string? pcm)
    {
        if (_output is not { } output || _session != session || pcm?.Length != (PacketBytes / 3) * 4 ||
            !Convert.TryFromBase64String(pcm, _packet, out int bytes) || bytes != PacketBytes) return;

        // Recover from scheduling stalls without leaving sound behind the video.
        if (_buffer.BufferedBytes + bytes > _buffer.BufferLength) _buffer.ClearBuffer();
        _buffer.AddSamples(_packet, 0, bytes);
        if (output.PlaybackState != PlaybackState.Stopped || _buffer.BufferedBytes < 2 * PacketBytes) return;
        try { output.Play(); }
        catch (Exception ex) { HandleFailure(output, ex); }
    }

    public void Flush(Guid session)
    {
        if (_session == session) _buffer.ClearBuffer();
    }

    public void Close(Guid session)
    {
        if (_session == session) Dispose();
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs args) =>
        _ = dispatcher.BeginInvoke(() => HandleFailure(sender, args.Exception));

    private void HandleFailure(object? sender, Exception? error)
    {
        if (!ReferenceEquals(sender, _output)) return;
        var session = _session;
        if (error is not null) Debug.WriteLine($"Player audio stopped: {error.Message}");
        Dispose();
        Failed?.Invoke(session);
    }

    public void Dispose()
    {
        if (_output is { } output)
        {
            _output = null;
            output.PlaybackStopped -= OnPlaybackStopped;
            output.Dispose();
        }
        _buffer.ClearBuffer();
        _session = Guid.Empty;
    }
}
