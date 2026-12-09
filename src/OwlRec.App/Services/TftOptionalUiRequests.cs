using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;
using OwlRec.Core.Plugins;

namespace OwlRec.App.Services;

internal sealed class TftOptionalUiRequests(string installedBaseRoot, Func<string, TftOptionalUiAsset?> resolve)
{
    private const string Prefix = TftOptionalUiRequestPolicy.Prefix;
    private const string Filter = TftOptionalUiRequestPolicy.Origin + "/*";
    private const string ProtectedHeaders = "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nCross-Origin-Resource-Policy: same-origin";
    private readonly Dictionary<string, byte[]> _baseCache = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<CoreWebView2, object> _attached = new();

    public bool CanServe(CoreWebView2 view) => _attached.TryGetValue(view, out _);

    public bool Attach(CoreWebView2 view)
    {
        try
        {
            view.AddWebResourceRequestedFilter(Filter, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            view.WebResourceRequested += OnRequest;
            _attached.AddOrUpdate(view, new object());
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Optional TFT UI resource filter unavailable: {ex.Message}");
            return false;
        }
    }

    public void Detach(CoreWebView2 view)
    {
        if (!_attached.Remove(view)) return;
        try
        {
            view.WebResourceRequested -= OnRequest;
            view.RemoveWebResourceRequestedFilter(Filter, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        }
        catch (Exception ex) { Debug.WriteLine($"Optional TFT UI resource filter could not be removed: {ex.Message}"); }
    }

    private void OnRequest(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (sender is not CoreWebView2 view || !e.Request.Uri.StartsWith(TftOptionalUiRequestPolicy.Origin + "/", StringComparison.OrdinalIgnoreCase)) return;
        Stream? content = null;
        int length = 0;
        string? mime = null;
        try
        {
            if (e.Request.Uri.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                var headers = e.Request.Headers;
                string? Header(string name) => headers.Contains(name) ? headers.GetHeader(name) : null;
                var context = e.ResourceContext switch
                {
                    CoreWebView2WebResourceContext.Script => TftOptionalUiRequestPolicy.Context.Script,
                    CoreWebView2WebResourceContext.Stylesheet => TftOptionalUiRequestPolicy.Context.Stylesheet,
                    _ => TftOptionalUiRequestPolicy.Context.Other,
                };
                if (e.RequestedSourceKind == CoreWebView2WebResourceRequestSourceKinds.Document &&
                    TftOptionalUiRequestPolicy.GetAllowedPath(e.Request.Uri, e.Request.Method, view.Source, context,
                        Header("Origin"), Header("Referer"), Header("Sec-Fetch-Site")) is { } path && resolve(path) is { } asset)
                    (content, length, mime) = (asset.OpenRead(), asset.Length, asset.ContentType);
            }
            else if (TftOptionalUiRequestPolicy.GetBasePath(e.Request.Uri, e.Request.Method) is { } basePath &&
                ReadBaseBytes(basePath) is { } bytes)
            {
                content = new MemoryStream(bytes, writable: false);
                length = bytes.Length;
                mime = Path.GetExtension(basePath) switch
                {
                    ".html" => "text/html; charset=utf-8",
                    ".js" => "text/javascript; charset=utf-8",
                    ".css" => "text/css; charset=utf-8",
                    ".png" => "image/png",
                    _ => throw new InvalidOperationException(),
                };
            }
        }
        catch (Exception ex) { Debug.WriteLine($"Local UI request failed: {ex.Message}"); }

        e.Response = content is null || mime is null
            ? view.Environment.CreateWebResourceResponse(null, 404, "Not Found", ProtectedHeaders)
            : view.Environment.CreateWebResourceResponse(content, 200, "OK",
                $"{ProtectedHeaders}\r\nContent-Type: {mime}\r\nContent-Length: {length}");
    }

    // Base files are the first-party shipped static bundle only. The route policy
    // never accepts caller-selected directories, markup, or the optional manifest.
    private byte[]? ReadBaseBytes(string path)
    {
        if (_baseCache.TryGetValue(path, out var cached)) return cached;
        var file = new FileInfo(Path.Combine(installedBaseRoot, path));
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length is <= 0 or > 4 * 1024 * 1024) return null;
        using var stream = file.OpenRead();
        if (stream.Length != file.Length) return null;
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() >= 0) return null;
        if (_baseCache.Count < 16) _baseCache[path] = bytes;
        return bytes;
    }
}
