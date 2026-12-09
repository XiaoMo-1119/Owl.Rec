using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace OwlRec.Core.Games;

internal static class RiotLocalClient
{
    public static HttpClient CreateHttpClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ServerCertificateCustomValidationCallback = (request, _, _, _) =>
            request.RequestUri is { Scheme: "https", Host: "127.0.0.1" }
    }) { Timeout = TimeSpan.FromSeconds(2) };

    public static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;

    public static string? Text(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } property ? property.GetString() : null;

    public static int? Integer(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.Number } property && property.TryGetInt32(out var number)
            ? number : null;

    public static double? Number(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.Number } property && property.TryGetDouble(out var number) &&
        double.IsFinite(number) ? number : null;
}

internal sealed class RiotMonitoringTask
{
    private CancellationTokenSource? _cts;
    private Task? _task;

    public void Start(Func<CancellationToken, Task> monitor, CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _cts.Token;
        _task = Task.Run(() => monitor(token), CancellationToken.None);
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        var cts = _cts;
        var task = _task!;
        _cts = null;
        _task = null;
        using (cts)
        {
            cts.Cancel();
            try { await task; }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        }
    }
}

internal sealed class RiotLogTail
{
    private readonly DateTime _processStartUtc;
    private readonly byte[] _buffer = new byte[16384];
    private readonly byte[] _line = new byte[65536];
    private string? _path;
    private DateTime _creationTimeUtc;
    private long _offset;
    private int _lineLength;
    private bool _skipLine;

    internal DateTimeOffset ProcessStartUtc => new(_processStartUtc, TimeSpan.Zero);

    public RiotLogTail(int processId)
    {
        _processStartUtc = DateTime.UtcNow;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            _processStartUtc = process.StartTime.ToUniversalTime();
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public async Task ReadNewLinesAsync(FileInfo? file, Action<string> onLine, CancellationToken ct, bool readExistingFile = false)
    {
        if (file is null) return;
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, useAsync: true);
            if (!file.FullName.Equals(_path, StringComparison.OrdinalIgnoreCase) || file.CreationTimeUtc != _creationTimeUtc)
            {
                _path = file.FullName;
                _creationTimeUtc = file.CreationTimeUtc;
                _offset = readExistingFile || _creationTimeUtc >= _processStartUtc.AddSeconds(-2) ? 0 : stream.Length;
                _lineLength = 0;
                _skipLine = false;
            }
            if (stream.Length < _offset)
            {
                _offset = 0;
                _lineLength = 0;
                _skipLine = false;
            }

            stream.Position = _offset;
            var remaining = stream.Length - _offset;
            while (remaining > 0)
            {
                var count = await stream.ReadAsync(_buffer.AsMemory(0, (int)Math.Min(_buffer.Length, remaining)), ct);
                if (count == 0) break;
                _offset += count;
                remaining -= count;
                for (var index = 0; index < count; index++)
                {
                    if (_buffer[index] == '\n')
                    {
                        if (!_skipLine && _lineLength > 0)
                            onLine(Encoding.UTF8.GetString(_line, 0, _lineLength).TrimEnd('\r'));
                        _lineLength = 0;
                        _skipLine = false;
                    }
                    else if (!_skipLine)
                    {
                        if (_lineLength < _line.Length) _line[_lineLength++] = _buffer[index];
                        else _skipLine = true;
                    }
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
