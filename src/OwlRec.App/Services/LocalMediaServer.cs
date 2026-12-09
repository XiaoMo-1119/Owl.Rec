using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OwlRec.Core.Models;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;

namespace OwlRec.App.Services;

public sealed class LocalMediaServer : IAsyncDisposable
{
    private readonly SqliteClipRepository _repo;
    private readonly OwlRecOrchestrator _orchestrator;
    private readonly GameIconExtractor _iconExtractor;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _microphonePreviewGate = new(1, 1);
    private Task? _acceptTask;

    public int Port { get; private set; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public LocalMediaServer(
        SqliteClipRepository repo,
        OwlRecOrchestrator orchestrator,
        GameIconExtractor iconExtractor)
    {
        _repo = repo;
        _orchestrator = orchestrator;
        _iconExtractor = iconExtractor;
    }

    public void Start()
    {
        Port = FindFreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _orchestrator.SetWebhookPort(Port);
        _acceptTask = Task.Run(() => ListenLoopAsync(_cts.Token), CancellationToken.None);
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext? ctx = null;
            try
            {
                ctx = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleRequestAsync(ctx, ct), CancellationToken.None);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                ctx?.Response.Abort();
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var res = ctx.Response;

        try
        {
            res.Headers["Access-Control-Allow-Origin"] = "*";
            res.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
            res.Headers["Access-Control-Allow-Headers"] = "Content-Type, Range";

            if (req.HttpMethod == "OPTIONS")
            {
                res.StatusCode = 204;
                res.Close();
                return;
            }

            var path = req.Url?.AbsolutePath ?? "/";
            if (TftBridgePolicy.RequiresPluginAsset(path) && !_orchestrator.TftPluginFeaturesAvailable)
            {
                res.StatusCode = 404;
                res.Close();
                return;
            }

            if (req.HttpMethod == "GET" && path.StartsWith("/microphone/", StringComparison.OrdinalIgnoreCase))
            {
                var clip = await _repo.GetClipByIdAsync(path["/microphone/".Length..].Trim('/'), ct);
                var audioPath = clip is not null && File.Exists(clip.FilePath)
                    ? await GetMicrophonePreviewAsync(clip, ct) : null;
                if (audioPath is null)
                {
                    res.StatusCode = 404;
                    res.Close();
                    return;
                }
                await StreamVideoWithRangesAsync(req, res, audioPath, ct, "audio/mp4");
                return;
            }

            if (req.HttpMethod == "GET" && path.StartsWith("/media/", StringComparison.OrdinalIgnoreCase))
            {
                var clipId = path["/media/".Length..].Trim('/');
                var clip = await _repo.GetClipByIdAsync(clipId, ct);
                if (clip is null || !File.Exists(clip.FilePath))
                {
                    res.StatusCode = 404;
                    res.Close();
                    return;
                }

                await StreamVideoWithRangesAsync(req, res, clip.FilePath, ct);
                return;
            }

            if (req.HttpMethod == "GET" && path.StartsWith("/thumb/", StringComparison.OrdinalIgnoreCase))
            {
                var clipId = path["/thumb/".Length..].Trim('/');
                var clip = await _repo.GetClipByIdAsync(clipId, ct);
                if (clip is null || string.IsNullOrEmpty(clip.ThumbnailPath) || !File.Exists(clip.ThumbnailPath))
                {
                    res.StatusCode = 404;
                    res.Close();
                    return;
                }

                var bytes = await File.ReadAllBytesAsync(clip.ThumbnailPath, ct);
                res.ContentType = "image/jpeg";
                res.ContentLength64 = bytes.Length;
                res.StatusCode = 200;
                await res.OutputStream.WriteAsync(bytes, ct);
                res.Close();
                return;
            }

            if (req.HttpMethod == "GET" && path.StartsWith("/game-icon/", StringComparison.OrdinalIgnoreCase))
            {
                var rawGameId = path["/game-icon/".Length..].Trim('/');
                var gameId = Uri.UnescapeDataString(rawGameId);
                if (string.IsNullOrWhiteSpace(gameId) || gameId.Contains(".."))
                {
                    res.StatusCode = 400;
                    res.Close();
                    return;
                }

                var profile = _orchestrator.CurrentSettings.GameProfiles
                    .FirstOrDefault(g => string.Equals(g.GameId, gameId, StringComparison.OrdinalIgnoreCase));

                var iconPng = _iconExtractor.EnsureIconForGame(
                    gameId,
                    profile?.ExecutablePath,
                    profile?.ProcessNames);

                if (string.IsNullOrEmpty(iconPng) || !File.Exists(iconPng))
                {
                    res.StatusCode = 404;
                    res.Close();
                    return;
                }

                var bytes = await File.ReadAllBytesAsync(iconPng, ct);
                res.ContentType = "image/png";
                res.Headers["Cache-Control"] = "no-cache";
                res.ContentLength64 = bytes.Length;
                res.StatusCode = 200;
                await res.OutputStream.WriteAsync(bytes, ct);
                res.Close();
                return;
            }

            if (req.HttpMethod == "GET" && path.StartsWith("/tft-augment-icon/", StringComparison.OrdinalIgnoreCase))
            {
                var rawFile = path["/tft-augment-icon/".Length..].Trim('/');
                var fileName = Uri.UnescapeDataString(rawFile);
                if (string.IsNullOrWhiteSpace(fileName) ||
                    fileName.Contains("..") ||
                    fileName.IndexOfAny(['/', '\\']) >= 0 ||
                    !fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    res.StatusCode = 400;
                    res.Close();
                    return;
                }

                var iconPath = await _orchestrator.EnsureTftAugmentIconAsync(fileName, ct);
                if (!_orchestrator.TftPluginFeaturesAvailable || string.IsNullOrEmpty(iconPath) || !File.Exists(iconPath))
                {
                    res.StatusCode = 404;
                    res.Close();
                    return;
                }

                var bytes = await File.ReadAllBytesAsync(iconPath, ct);
                res.ContentType = "image/png";
                res.Headers["Cache-Control"] = "public, max-age=604800";
                res.ContentLength64 = bytes.Length;
                res.StatusCode = 200;
                await res.OutputStream.WriteAsync(bytes, ct);
                res.Close();
                return;
            }

            const string boardIdPrefix = "/tft-champion-icon/by-id/", traitPrefix = "/tft-trait-icon/",
                itemIdPrefix = "/tft-item-icon/by-id/";
            var boardPortrait = path.StartsWith(boardIdPrefix, StringComparison.OrdinalIgnoreCase);
            var boardItem = path.StartsWith(itemIdPrefix, StringComparison.OrdinalIgnoreCase);
            if (req.HttpMethod == "GET" && (boardPortrait || boardItem ||
                (path.StartsWith(traitPrefix, StringComparison.OrdinalIgnoreCase) && req.QueryString["cached"] is not null)))
            {
                var prefix = boardPortrait ? boardIdPrefix : boardItem ? itemIdPrefix : traitPrefix;
                var key = Uri.UnescapeDataString(path[prefix.Length..]);
                var set = req.QueryString["set"] == "19" ? 19 : (int?)null;
                var bytes = boardItem ? await _orchestrator.GetCachedTftBoardItemAsync(key, set, ct) :
                    await _orchestrator.GetCachedTftBoardArtAsync(key, boardPortrait, set, ct);
                if (bytes == null || !_orchestrator.TftPluginFeaturesAvailable)
                {
                    res.StatusCode = 404;
                    res.Headers["Cache-Control"] = "no-store"; // The asset may appear after the next completed review.
                }
                else
                {
                    res.StatusCode = 200;
                    res.ContentType = "image/png";
                    res.Headers["X-Content-Type-Options"] = "nosniff";
                    res.Headers["Cache-Control"] = "private, no-cache";
                    res.ContentLength64 = bytes.Length;
                    await res.OutputStream.WriteAsync(bytes, ct);
                }
                res.Close();
                return;
            }

            if (req.HttpMethod == "GET" && path.StartsWith("/tft-champion-icon/", StringComparison.OrdinalIgnoreCase))
            {
                var rawFile = path["/tft-champion-icon/".Length..].Trim('/');
                var fileName = Uri.UnescapeDataString(rawFile);
                if (string.IsNullOrWhiteSpace(fileName) ||
                    fileName.Contains("..") ||
                    fileName.IndexOfAny(['/', '\\']) >= 0 ||
                    !fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    res.StatusCode = 400;
                    res.Close();
                    return;
                }

                var iconPath = await _orchestrator.EnsureTftChampionIconAsync(fileName, ct);
                if (!_orchestrator.TftPluginFeaturesAvailable || string.IsNullOrEmpty(iconPath) || !File.Exists(iconPath))
                {
                    res.StatusCode = 404;
                    res.Close();
                    return;
                }

                var bytes = await File.ReadAllBytesAsync(iconPath, ct);
                res.ContentType = "image/png";
                res.Headers["Cache-Control"] = "public, max-age=604800";
                res.ContentLength64 = bytes.Length;
                res.StatusCode = 200;
                await res.OutputStream.WriteAsync(bytes, ct);
                res.Close();
                return;
            }

            if (req.HttpMethod == "GET" && path.StartsWith("/tft-trait-icon/", StringComparison.OrdinalIgnoreCase))
            {
                var rawFile = path["/tft-trait-icon/".Length..].Trim('/');
                var fileName = Uri.UnescapeDataString(rawFile);
                if (string.IsNullOrWhiteSpace(fileName) ||
                    fileName.Contains("..") ||
                    fileName.IndexOfAny(['/', '\\']) >= 0 ||
                    !fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    res.StatusCode = 400;
                    res.Close();
                    return;
                }

                var iconPath = await _orchestrator.EnsureTftTraitIconAsync(fileName, ct);
                if (!_orchestrator.TftPluginFeaturesAvailable || string.IsNullOrEmpty(iconPath) || !File.Exists(iconPath))
                {
                    res.StatusCode = 404;
                    res.Close();
                    return;
                }

                var bytes = await File.ReadAllBytesAsync(iconPath, ct);
                res.ContentType = "image/png";
                res.Headers["Cache-Control"] = "public, max-age=604800";
                res.ContentLength64 = bytes.Length;
                res.StatusCode = 200;
                await res.OutputStream.WriteAsync(bytes, ct);
                res.Close();
                return;
            }

            if (req.HttpMethod == "POST" && path.Equals("/api/events/external", StringComparison.OrdinalIgnoreCase))
            {
                using var sr = new StreamReader(req.InputStream, req.ContentEncoding);
                var body = await sr.ReadToEndAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                var gameId = root.TryGetProperty("gameId", out var g) ? g.GetString() ?? "darktide" : "darktide";
                var eventTypeStr = root.TryGetProperty("eventType", out var t) ? t.GetString() ?? "Custom" : "Custom";
                var label = root.TryGetProperty("label", out var l) ? l.GetString() ?? "外部事件" : "外部事件";

                Enum.TryParse<TimelineEventType>(eventTypeStr, true, out var evType);
                _orchestrator.HandleExternalEvent(gameId, evType, label);

                res.StatusCode = 200;
                var ack = "{\"ok\":true}"u8.ToArray();
                res.ContentType = "application/json";
                res.ContentLength64 = ack.Length;
                await res.OutputStream.WriteAsync(ack, ct);
                res.Close();
                return;
            }

            res.StatusCode = 404;
            res.Close();
        }
        catch
        {
            try { res.Abort(); } catch { }
        }
    }

    private async Task<string?> GetMicrophonePreviewAsync(ClipRecord clip, CancellationToken ct)
    {
        if (clip.Metadata?.AudioTrackCount is not >= 2) return null;
        var file = new FileInfo(clip.FilePath);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{file.FullName}\n{file.Length}\n{file.LastWriteTimeUtc.Ticks}")));
        var directory = Path.Combine(_orchestrator.Paths.DataRoot, "microphone-preview");
        var path = Path.Combine(directory, key + ".m4a");

        await _microphonePreviewGate.WaitAsync(ct);
        try
        {
            if (File.Exists(path)) return path;
            Directory.CreateDirectory(directory);
            foreach (var old in new DirectoryInfo(directory).EnumerateFiles("*.m4a"))
            {
                if (old.LastWriteTimeUtc >= DateTime.UtcNow.AddDays(-1)) continue;
                try { old.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            var staging = Path.Combine(directory, key + ".tmp.m4a");
            try
            {
                await _orchestrator.ExtractMicrophonePreviewAsync(clip, staging, ct);
                File.Move(staging, path, overwrite: true);
                return path;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                return null;
            }
            finally { File.Delete(staging); }
        }
        finally
        {
            _microphonePreviewGate.Release();
        }
    }

    private static async Task StreamVideoWithRangesAsync(
        HttpListenerRequest req,
        HttpListenerResponse res,
        string filePath,
        CancellationToken ct,
        string contentType = "video/mp4")
    {
        var fi = new FileInfo(filePath);
        var totalLength = fi.Length;

        res.ContentType = contentType;
        res.Headers["Accept-Ranges"] = "bytes";

        long start = 0;
        long end = totalLength - 1;
        var isRangeRequest = false;

        var rangeHeader = req.Headers["Range"];
        if (!string.IsNullOrWhiteSpace(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var spec = rangeHeader["bytes=".Length..].Split(',')[0].Trim();
            var parts = spec.Split('-');
            if (parts.Length == 2)
            {
                isRangeRequest = true;
                if (string.IsNullOrEmpty(parts[0]) && long.TryParse(parts[1], out var suffixLen))
                {
                    start = Math.Max(0, totalLength - suffixLen);
                    end = totalLength - 1;
                }
                else
                {
                    if (long.TryParse(parts[0], out var s)) start = s;
                    if (!string.IsNullOrEmpty(parts[1]) && long.TryParse(parts[1], out var e)) end = e;
                }
            }
        }

        if (start < 0 || start >= totalLength || end < start)
        {
            res.StatusCode = 416;
            res.Headers["Content-Range"] = $"bytes */{totalLength}";
            res.Close();
            return;
        }

        end = Math.Min(end, totalLength - 1);
        var contentLength = end - start + 1;

        if (isRangeRequest)
        {
            res.StatusCode = 206;
            res.Headers["Content-Range"] = $"bytes {start}-{end}/{totalLength}";
        }
        else
        {
            res.StatusCode = 200;
        }

        res.ContentLength64 = contentLength;

        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
        fs.Seek(start, SeekOrigin.Begin);

        var buffer = new byte[65536];
        long remaining = contentLength;
        while (remaining > 0 && !ct.IsCancellationRequested)
        {
            var toRead = (int)Math.Min(buffer.Length, remaining);
            var read = await fs.ReadAsync(buffer.AsMemory(0, toRead), ct);
            if (read <= 0) break;
            await res.OutputStream.WriteAsync(buffer.AsMemory(0, read), ct);
            remaining -= read;
        }

        await res.OutputStream.FlushAsync(ct);
        res.Close();
    }

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        if (_acceptTask is not null)
        {
            try { await _acceptTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
        _cts.Dispose();
    }
}
