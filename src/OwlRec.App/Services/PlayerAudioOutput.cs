using System.Diagnostics;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OwlRec.App.Services;

/// <summary>Plays decoded video audio in the Owl.Rec process's Windows audio session.</summary>
internal sealed class PlayerAudioOutput(Dispatcher dispatcher) : IDisposable
{
    private const int PacketBytes = PlayerAudioBuffer.PacketBytes;
    private readonly byte[] _packet = new byte[PacketBytes];
    private PlayerAudioBuffer? _buffer;
    private WasapiOut? _output;
    private Guid _session;

    public event Action<Guid>? Failed;

    public bool Open(Guid session)
    {
        Dispose();
        WasapiOut? output = null;
        try
        {
            var device = new WasapiOut(AudioClientShareMode.Shared, useEventSync: true, latency: 40);
            output = device;
            var buffer = new PlayerAudioBuffer(() => dispatcher.BeginInvoke(() => HandleFailure(device, null)));
            device.Init(buffer);
            _session = session;
            _output = device;
            _buffer = buffer;
            device.PlaybackStopped += OnPlaybackStopped;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not start player audio: {ex.Message}");
            if (_output is null) output?.Dispose();
            else Dispose();
            return false;
        }
    }

    public void Write(Guid session, string? pcm)
    {
        if (_output is not { } output || _buffer is not { } buffer || _session != session || pcm?.Length != (PacketBytes / 3) * 4 ||
            !Convert.TryFromBase64String(pcm, _packet, out int bytes) || bytes != PacketBytes) return;

        if (!buffer.WritePacket(_packet) || output.PlaybackState != PlaybackState.Stopped) return;
        try { output.Play(); }
        catch (Exception ex) { HandleFailure(output, ex); }
    }

    public void Flush(Guid session)
    {
        if (_session == session) _buffer?.Flush();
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
        _buffer = null;
        _session = Guid.Empty;
    }
}
