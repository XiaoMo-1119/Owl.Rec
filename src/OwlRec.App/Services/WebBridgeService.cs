using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using OwlRec.Core.Capture;
using OwlRec.Core.Models;
using OwlRec.Core.Services;

namespace OwlRec.App.Services;

public sealed class WebBridgeService
{
    private readonly OwlRecOrchestrator _orchestrator;
    private readonly LocalMediaServer _mediaServer;
    private readonly GameIconExtractor _iconExtractor;
    private readonly GitHubUpdateService _updateService;
    private readonly Window _window;
    private readonly Action _applySettingsSideEffects;
    private readonly Action _requestAppExit;
    private readonly Action<double>? _previewSound;
    private readonly Action<int>? _previewToast;
    private readonly Action<string>? _openTftAugmentWindow;
    private readonly Action? _requestHideToTray;
    private readonly object _viewsLock = new();
    private readonly List<(Window Window, CoreWebView2 WebView)> _secondaryViews = [];
    private volatile bool _primaryWindowActive = true;
    private volatile bool _primarySuspended;
    private volatile bool _missedUpdatesWhileSuspended;
    private (string DownloadedPath, bool IsInstaller, bool IsPatch, string Version)? _pendingUpdate;
    private CoreWebView2? _webView;

    public WebBridgeService(
        OwlRecOrchestrator orchestrator,
        LocalMediaServer mediaServer,
        GameIconExtractor iconExtractor,
        GitHubUpdateService updateService,
        Window window,
        Action applySettingsSideEffects,
        Action requestAppExit,
        Action<double>? previewSound = null,
        Action<int>? previewToast = null,
        Action<string>? openTftAugmentWindow = null,
        Action? requestHideToTray = null)
    {
        _orchestrator = orchestrator;
        _mediaServer = mediaServer;
        _iconExtractor = iconExtractor;
        _updateService = updateService;
        _window = window;
        _applySettingsSideEffects = applySettingsSideEffects;
        _requestAppExit = requestAppExit;
        _previewSound = previewSound;
        _previewToast = previewToast;
        _openTftAugmentWindow = openTftAugmentWindow;
        _requestHideToTray = requestHideToTray;

        _orchestrator.StatusChanged += status =>
        {
            PushEvent("status:updated", status);
            if (_pendingUpdate is { } pending &&
                status.State is not (RecorderState.Buffering or RecorderState.RecordingMatch))
            {
                PushEvent("update:pendingReady", new { version = pending.Version });
            }
        };
        _orchestrator.ClipCreated += clip => PushEvent("clip:created", clip);
        _orchestrator.ClipUpdated += clip => PushEvent("clip:updated", clip);
        _orchestrator.TftAugmentReviewUpdated += clipId => PushEvent("tft-augments:updated", new { clipId });
        _orchestrator.TftAugmentReviewProgressChanged += progress => PushEvent("tft-augments:progress", progress);
        _orchestrator.TftPluginInstallProgressChanged += progress => PushEvent("tft-augments:installProgress", progress);
        _orchestrator.TftPluginInstallSuggested += () => PushEvent("tft-plugin:suggestInstall", new { suggested = true });
        _orchestrator.ClipDeleted += id => PushEvent("clip:deleted", new { clipId = id });
        _orchestrator.ToastRequested += toast => PushEvent("toast:event", toast);
        _orchestrator.SettingsUpdated += settings => PushEvent("settings:updated", settings);
    }

    private static ClipRecord PopulateFileMissing(ClipRecord clip)
    {
        clip.FileMissing = string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath);
        return clip;
    }

    public static string GetAppVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            var plusIdx = infoVer.IndexOf('+');
            return plusIdx >= 0 ? infoVer[..plusIdx] : infoVer;
        }

        var v = asm.GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}.{v.Build}" : "2.9.22";
    }

    public void Attach(CoreWebView2 webView)
    {
        DetachPrimary();
        _webView = webView;
        _webView.WebMessageReceived += OnWebMessageReceived;
    }

    public void DetachPrimary()
    {
        if (_webView is { } current)
        {
            try { current.WebMessageReceived -= OnWebMessageReceived; } catch { }
            _webView = null;
        }
    }

    public void AttachSecondary(Window window, CoreWebView2 webView)
    {
        lock (_viewsLock)
        {
            _secondaryViews.Add((window, webView));
        }
        webView.WebMessageReceived += OnWebMessageReceived;
    }

    public void DetachSecondary(CoreWebView2 webView)
    {
        webView.WebMessageReceived -= OnWebMessageReceived;
        lock (_viewsLock)
        {
            _secondaryViews.RemoveAll(entry => ReferenceEquals(entry.WebView, webView));
        }
    }

    public void SetPrimaryWindowActive(bool active)
    {
        var wasActive = _primaryWindowActive;
        _primaryWindowActive = active;
        if (active && !wasActive && !_primarySuspended)
        {
            PushEvent("status:updated", _orchestrator.GetStatusSnapshot());
        }
    }

    public void SetPrimarySuspended(bool suspended)
    {
        _primarySuspended = suspended;
        if (!suspended && _webView is not null)
        {
            PushEvent("status:updated", _orchestrator.GetStatusSnapshot());
            if (_missedUpdatesWhileSuspended)
            {
                _missedUpdatesWhileSuspended = false;
                PushEvent("settings:updated", _orchestrator.CurrentSettings);
                PushEvent("window:resumed", new { refreshClips = true });
            }
        }
    }

    public void PushEvent(string eventName, object? payload)
    {
        var skipPrimary = _primarySuspended ||
            (string.Equals(eventName, "status:updated", StringComparison.Ordinal) && !_primaryWindowActive);
        if (_primarySuspended &&
            !string.Equals(eventName, "status:updated", StringComparison.Ordinal) &&
            !string.Equals(eventName, "window:hidden", StringComparison.Ordinal))
        {
            _missedUpdatesWhileSuspended = true;
        }
        (Window Window, CoreWebView2 WebView)[] secondaries;
        lock (_viewsLock)
        {
            secondaries = _secondaryViews.Count > 0 ? _secondaryViews.ToArray() : [];
        }
        if ((skipPrimary || _webView is null) && secondaries.Length == 0)
        {
            return;
        }

        var json = JsonSerializer.Serialize(new { @event = eventName, payload }, OwlJsonOptions.Default);

        if (!skipPrimary && _webView is { } primary)
        {
            _window.Dispatcher.BeginInvoke(() =>
            {
                try { primary.PostWebMessageAsJson(json); } catch { }
            });
        }

        foreach (var (win, view) in secondaries)
        {
            win.Dispatcher.BeginInvoke(() =>
            {
                try { view.PostWebMessageAsJson(json); } catch { }
            });
        }
    }

    private Task CopyFileAsync(string path) => _window.Dispatcher.InvokeAsync(() =>
        System.Windows.Clipboard.SetFileDropList(new StringCollection { path })).Task;

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var targetWebView = sender as CoreWebView2 ?? _webView;
        var senderWindow = ResolveWindowForWebView(targetWebView);
        string? requestId = null;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            requestId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var method = root.TryGetProperty("method", out var mEl) ? mEl.GetString() : null;
            var hasParams = root.TryGetProperty("params", out var paramsEl);

            if (string.IsNullOrWhiteSpace(method) || string.IsNullOrWhiteSpace(requestId))
            {
                return;
            }

            var result = await DispatchAsync(method, hasParams ? paramsEl : default, senderWindow);
            SendResponse(senderWindow, targetWebView, requestId, result, null);
        }
        catch (Exception ex)
        {
            if (requestId is not null)
            {
                SendResponse(senderWindow, targetWebView, requestId, null, ex.Message);
            }
        }
    }

    private Window ResolveWindowForWebView(CoreWebView2? webView)
    {
        if (webView is null || ReferenceEquals(webView, _webView)) return _window;
        lock (_viewsLock)
        {
            foreach (var (win, view) in _secondaryViews)
            {
                if (ReferenceEquals(view, webView)) return win;
            }
        }
        return _window;
    }

    private static void SendResponse(Window targetWindow, CoreWebView2? targetWebView, string id, object? result, string? error)
    {
        if (targetWebView is null) return;
        var json = JsonSerializer.Serialize(new { id, result, error }, OwlJsonOptions.Default);
        targetWindow.Dispatcher.BeginInvoke(() =>
        {
            try { targetWebView.PostWebMessageAsJson(json); } catch { }
        });
    }

    private async Task<object?> DispatchAsync(string method, JsonElement p, Window senderWindow)
    {
        switch (method)
        {
            case "app:getBootstrap":
            {
                var (playback, recording) = WasapiAudioPipeMixer.EnumerateDevices();
                var monitors = _orchestrator.MonitorLocator.EnumerateMonitors();
                var totalBytes = await _orchestrator.Repository.GetTotalStorageBytesAsync();
                return new
                {
                    appVersion = GetAppVersion(),
#if DEBUG
                    isLocalTestBuild = true,
#endif
                    settings = _orchestrator.CurrentSettings,
                    status = _orchestrator.GetStatusSnapshot(),
                    mediaServerBaseUrl = _mediaServer.BaseUrl,
                    monitors,
                    playbackDevices = playback,
                    recordingDevices = recording,
                    usedStorageBytes = totalBytes,
                    darktideDiagnostics = _orchestrator.Darktide.GetRecentDiagnostics(),
                    darktideLogsDir = OwlRec.Core.Games.DarktideIntegration.GetDefaultConsoleLogsDirectory(),
                    darktideActiveLog = _orchestrator.Darktide.ActiveLogFile
                };
            }

            case "clips:list":
            {
                var filter = p.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Deserialize<ClipQueryFilter>(p.GetRawText(), OwlJsonOptions.Default)
                    : null;
                var clips = await _orchestrator.Repository.GetClipsAsync(filter);
                foreach (var c in clips) PopulateFileMissing(c);
                var usedBytes = await _orchestrator.Repository.GetTotalStorageBytesAsync();
                return new { clips, usedStorageBytes = usedBytes };
            }

            case "clips:get":
            {
                var clipId = GetString(p, "clipId");
                var clip = await _orchestrator.Repository.GetClipByIdAsync(clipId);
                return clip is not null ? PopulateFileMissing(clip) : null;
            }

            case "clips:rename":
            {
                var clipId = GetString(p, "clipId");
                var title = GetString(p, "title");
                await _orchestrator.Repository.UpdateClipTitleAsync(clipId, title);
                var clip = await _orchestrator.Repository.GetClipByIdAsync(clipId);
                return clip is not null ? PopulateFileMissing(clip) : null;
            }

            case "clips:toggleFavorite":
            {
                var clipId = GetString(p, "clipId");
                var isFav = p.TryGetProperty("isFavorite", out var f) && f.GetBoolean();
                await _orchestrator.Repository.SetFavoriteAsync(clipId, isFav);
                return new { ok = true };
            }

            case "clips:setFavoriteBatch":
            {
                var ids = p.TryGetProperty("clipIds", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                    : [];
                var isFav = p.TryGetProperty("isFavorite", out var f) && f.GetBoolean();
                var updatedCount = await _orchestrator.SetFavoriteBatchAsync(ids, isFav);
                return new { updatedCount };
            }

            case "clips:delete":
            {
                var clipId = GetString(p, "clipId");
                await _orchestrator.DeleteClipAsync(clipId);
                var usedBytes = await _orchestrator.Repository.GetTotalStorageBytesAsync();
                return new { ok = true, usedStorageBytes = usedBytes };
            }

            case "clips:deleteBatch":
            {
                var ids = p.TryGetProperty("clipIds", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                    : [];
                var deletedCount = await _orchestrator.DeleteClipsBatchAsync(ids);
                var usedBytes = await _orchestrator.Repository.GetTotalStorageBytesAsync();
                return new { deletedCount, usedStorageBytes = usedBytes };
            }

            case "clips:restore":
            {
                var clipId = GetString(p, "clipId");
                var ok = await _orchestrator.RestoreClipAsync(clipId);
                var usedBytes = await _orchestrator.Repository.GetTotalStorageBytesAsync();
                return new { ok, usedStorageBytes = usedBytes };
            }

            case "clips:restoreBatch":
            {
                var ids = p.TryGetProperty("clipIds", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                    : [];
                var restoredCount = await _orchestrator.RestoreClipsBatchAsync(ids);
                var usedBytes = await _orchestrator.Repository.GetTotalStorageBytesAsync();
                return new { restoredCount, usedStorageBytes = usedBytes };
            }

            case "clips:permanentDelete":
            {
                var clipId = GetString(p, "clipId");
                var ok = await _orchestrator.PermanentDeleteClipAsync(clipId);
                var usedBytes = await _orchestrator.Repository.GetTotalStorageBytesAsync();
                return new { ok, usedStorageBytes = usedBytes };
            }

            case "clips:permanentDeleteBatch":
            {
                var ids = p.TryGetProperty("clipIds", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                    : [];
                var deletedCount = await _orchestrator.PermanentDeleteClipsBatchAsync(ids);
                var usedBytes = await _orchestrator.Repository.GetTotalStorageBytesAsync();
                return new { deletedCount, usedStorageBytes = usedBytes };
            }

            case "clips:emptyTrash":
            {
                var deletedCount = await _orchestrator.EmptyTrashAsync();
                var usedBytes = await _orchestrator.Repository.GetTotalStorageBytesAsync();
                return new { deletedCount, usedStorageBytes = usedBytes };
            }

            case "clips:exportSelection":
            {
                var ranges = p.GetProperty("ranges").Deserialize<List<VideoRange>>(OwlJsonOptions.Default)
                    ?? throw new InvalidOperationException("無效的片段範圍。");
                var jobId = GetString(p, "jobId");
                var clipboardOnly = p.GetProperty("clipboardOnly").GetBoolean();
                var names = p.TryGetProperty("names", out var labels)
                    ? labels.Deserialize<SelectionNames>(OwlJsonOptions.Default) : null;
                double? limit = p.TryGetProperty("targetSizeMb", out var mb) ? mb.GetDouble() : null;
                var progress = new Progress<double>(pct => PushEvent("export:progress", new { percent = pct, mode = "selection", jobId }));
                var result = await _orchestrator.ExportSelectionAsync(GetString(p, "clipId"), ranges, limit, clipboardOnly, names, progress);
                if (clipboardOnly) await CopyFileAsync(result.FilePath);
                return result;
            }

            case "editor:listProjects":
                return _orchestrator.EditorProjects.LoadAll();

            case "editor:saveProject":
            {
                var proj = JsonSerializer.Deserialize<EditorProject>(p.GetRawText(), OwlJsonOptions.Default)
                    ?? throw new InvalidOperationException("剪輯專案格式無效");
                return _orchestrator.EditorProjects.SaveProject(proj);
            }

            case "editor:deleteProject":
            {
                var projectId = GetString(p, "projectId");
                return new { ok = _orchestrator.EditorProjects.DeleteProject(projectId) };
            }

            case "editor:exportMontage":
            {
                var req = JsonSerializer.Deserialize<MontageExportRequest>(p.GetRawText(), OwlJsonOptions.Default)
                    ?? throw new InvalidOperationException("合輯匯出參數無效");
                var progress = new Progress<double>(pct => PushEvent("export:progress", new { percent = pct, mode = "montage" }));
                return await _orchestrator.ExportMontageAsync(req, progress);
            }

            case "clips:copyToClipboard":
            {
                var clipId = GetString(p, "clipId");
                var clip = await _orchestrator.Repository.GetClipByIdAsync(clipId);
                if (clip is null || !File.Exists(clip.FilePath))
                {
                    throw new InvalidOperationException("找不到影片檔案。");
                }

                await CopyFileAsync(clip.FilePath);
                return new { ok = true };
            }

            case "clips:openInExplorer":
            {
                var clipId = GetString(p, "clipId");
                var clip = await _orchestrator.Repository.GetClipByIdAsync(clipId);
                if (clip is not null && File.Exists(clip.FilePath))
                {
                    var filePath = clip.FilePath;
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{filePath}\"",
                        UseShellExecute = true
                    });
                }
                return new { ok = true };
            }

            case "recorder:saveReplay":
            case "recorder:triggerReplayOrBookmark":
                return await _orchestrator.TriggerReplayOrBookmarkAsync();

            case "recorder:toggleRecording":
                await _orchestrator.ToggleManualRecordingAsync();
                return _orchestrator.GetStatusSnapshot();

            case "recorder:startBuffer":
                await _orchestrator.StartManualBufferAsync();
                return _orchestrator.GetStatusSnapshot();

            case "recorder:stop":
                await _orchestrator.StopRecorderAsync();
                return _orchestrator.GetStatusSnapshot();

            case "recorder:addBookmark":
            {
                var label = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("label", out var lbl)
                    ? lbl.GetString() ?? "精彩書籤"
                    : "精彩書籤";
                _orchestrator.AddManualBookmark(label);
                return new { ok = true };
            }

            case "settings:get":
                return _orchestrator.CurrentSettings;

            case "tft-augments:status":
                return _orchestrator.TftAugmentCatalogInstalled;

            case "tft-augments:install":
            case "tft-augments:remove":
                try
                {
                    if (method == "tft-augments:install") await _orchestrator.InstallTftAugmentCatalogAsync();
                    else await _orchestrator.RemoveTftAugmentCatalogAsync();
                    return _orchestrator.TftAugmentCatalogInstalled;
                }
                finally
                {
                    PushEvent("tft-augments:statusChanged", new { installed = _orchestrator.TftAugmentCatalogInstalled });
                }

            case "tft-augments:review":
                return await _orchestrator.GetEnrichedTftAugmentReviewAsync(GetString(p, "clipId"));

            case "tft-augments:reanalyzeComps":
                return await _orchestrator.ReanalyzeTftCompsAsync(GetString(p, "clipId"));

            case "tft-augments:reanalyze":
            {
                var includeAugments = !p.TryGetProperty("includeAugments", out var ia) || ia.ValueKind != JsonValueKind.False;
                var includeShop = !p.TryGetProperty("includeShop", out var ish) || ish.ValueKind != JsonValueKind.False;
                var includeTraits = !p.TryGetProperty("includeTraits", out var it) || it.ValueKind != JsonValueKind.False;
                return await _orchestrator.ReanalyzeTftAugmentReviewAsync(
                    GetString(p, "clipId"),
                    new OwlRec.Core.Plugins.TftReviewScope(includeAugments, includeShop, includeTraits));
            }

            case "tft-augments:progress":
                return _orchestrator.GetTftAugmentReviewProgress(GetString(p, "clipId"));

            case "tft-augments:openWindow":
            {
                var clipId = GetString(p, "clipId");
                if (!string.IsNullOrWhiteSpace(clipId))
                {
                    _ = _window.Dispatcher.BeginInvoke(() => _openTftAugmentWindow?.Invoke(clipId));
                }
                return new { ok = true };
            }

            case "tft-augments:seek":
            {
                var clipId = GetString(p, "clipId");
                var offsetSeconds = p.TryGetProperty("offsetSeconds", out var offEl) && offEl.ValueKind == JsonValueKind.Number
                    ? offEl.GetDouble()
                    : 0;
                PushEvent("tft-augments:seek", new { clipId, offsetSeconds });
                return new { ok = true };
            }

            case "settings:save":
            {
                var updated = JsonSerializer.Deserialize<AppSettings>(p.GetRawText(), OwlJsonOptions.Default)
                    ?? throw new InvalidOperationException("設定格式無效");
                var saved = await _orchestrator.SaveSettingsAsync(updated);
                _window.Dispatcher.Invoke(_applySettingsSideEffects);
                _ = Task.Run(() =>
                {
                    _iconExtractor.PrimeProfiles(saved.GameProfiles);
                    PushEvent("game-icons:updated", new { all = true });
                });
                return saved;
            }

            case "settings:resetDefaults":
            {
                var saved = await _orchestrator.ResetSettingsToDefaultsAsync();
                _window.Dispatcher.Invoke(_applySettingsSideEffects);
                _ = Task.Run(() =>
                {
                    _iconExtractor.PrimeProfiles(saved.GameProfiles);
                    PushEvent("game-icons:updated", new { all = true });
                });
                return saved;
            }

            case "settings:resetSection":
            {
                var section = GetString(p, "section");
                var saved = await _orchestrator.ResetSettingsSectionAsync(section);
                _window.Dispatcher.Invoke(_applySettingsSideEffects);
                _ = Task.Run(() =>
                {
                    _iconExtractor.PrimeProfiles(saved.GameProfiles);
                    PushEvent("game-icons:updated", new { all = true });
                });
                return saved;
            }

            case "settings:reprobeEncoders":
                return await _orchestrator.ReprobeEncodersAsync();

            case "settings:previewSound":
            {
                var vol = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("volume", out var v)
                    ? v.GetDouble()
                    : _orchestrator.CurrentSettings.SoundFeedbackVolume;
                _previewSound?.Invoke(vol);
                return new { ok = true };
            }

            case "settings:previewToast":
            {
                var scale = p.ValueKind == JsonValueKind.Object &&
                            p.TryGetProperty("scalePercent", out var sp) &&
                            sp.ValueKind == JsonValueKind.Number &&
                            sp.TryGetInt32(out var parsedScale)
                    ? parsedScale
                    : _orchestrator.CurrentSettings.NotificationScalePercent;
                scale = Math.Clamp((int)(Math.Round(scale / 25.0) * 25), 50, 300);
                _previewToast?.Invoke(scale);
                return new { ok = true };
            }

            case "settings:downloadFfmpeg":
            {
                var progress = new Progress<DownloadProgress>(dp => PushEvent("ffmpeg:downloadProgress", dp));
                var loc = await _orchestrator.DownloadFfmpegAsync(progress);
                return loc;
            }

            case "settings:pickFolder":
            {
                return await _window.Dispatcher.InvokeAsync(() =>
                {
                    var dlg = new Microsoft.Win32.OpenFolderDialog
                    {
                        Title = "選擇 Owl.Rec 錄影儲存資料夾"
                    };
                    return dlg.ShowDialog(_window) == true ? dlg.FolderName : null;
                });
            }

            case "storage:migrateFolder":
            {
                var targetDir = GetString(p, "targetDirectory");
                var deleteOld = p.ValueKind == JsonValueKind.Object &&
                                p.TryGetProperty("deleteOldFolder", out var delProp) &&
                                delProp.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? delProp.GetBoolean()
                    : true;
                var progress = new Progress<StorageMigrationProgress>(prog => PushEvent("storage:migrateProgress", prog));
                return await _orchestrator.MigrateOutputDirectoryAsync(targetDir, deleteOld, progress);
            }

            case "settings:pickExe":
            {
                var filter = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("filter", out var flt)
                    ? flt.GetString() ?? "執行檔 (*.exe)|*.exe|所有檔案 (*.*)|*.*"
                    : "執行檔 (*.exe)|*.exe|所有檔案 (*.*)|*.*";
                return await _window.Dispatcher.InvokeAsync(() =>
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog { Filter = filter };
                    return dlg.ShowDialog(_window) == true ? dlg.FileName : null;
                });
            }

            case "games:getDrives":
                return GameLibraryScanner.GetAvailableDrives();

            case "games:scanLibrary":
            {
                var platform = p.ValueKind == JsonValueKind.Object ? GetString(p, "platform") : "All";
                var drives = p.ValueKind == JsonValueKind.Object &&
                             p.TryGetProperty("drives", out var dArr) &&
                             dArr.ValueKind == JsonValueKind.Array
                    ? dArr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                    : null;
                return GameLibraryScanner.ScanInstalledGames(platform, drives, _orchestrator.CurrentSettings.GameProfiles);
            }

            case "games:scanSteam":
                return GameLibraryScanner.ScanInstalledGames("Steam", null, _orchestrator.CurrentSettings.GameProfiles);

            case "games:getDarktideDiagnostics":
                return new
                {
                    entries = _orchestrator.Darktide.GetRecentDiagnostics(),
                    logsDir = OwlRec.Core.Games.DarktideIntegration.GetDefaultConsoleLogsDirectory(),
                    activeLog = _orchestrator.Darktide.ActiveLogFile
                };

            case "games:testDarktideLog":
            {
                var picked = await _window.Dispatcher.InvokeAsync(() =>
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog
                    {
                        Title = "選擇黑潮 console-*.log 測試解析",
                        Filter = "Log files (*.log)|*.log|All files (*.*)|*.*"
                    };
                    var logsDir = OwlRec.Core.Games.DarktideIntegration.GetDefaultConsoleLogsDirectory();
                    if (Directory.Exists(logsDir)) dlg.InitialDirectory = logsDir;
                    return dlg.ShowDialog(_window) == true ? dlg.FileName : null;
                });

                if (string.IsNullOrEmpty(picked)) return null;
                return new
                {
                    file = picked,
                    entries = _orchestrator.Darktide.TestParseLogFile(picked)
                };
            }

            case "update:check":
                return await _updateService.CheckForUpdatesAsync(
                    GetAppVersion(),
                    _orchestrator.CurrentSettings.GitHubRepo);

            case "update:downloadAndInstall":
            {
                var update = JsonSerializer.Deserialize<UpdateCheckResult>(p.GetRawText(), OwlJsonOptions.Default)
                    ?? throw new InvalidOperationException("更新資訊無效");
                var progress = new Progress<DownloadProgress>(dp => PushEvent("update:downloadProgress", dp));
                var downloadedPath = await _updateService.DownloadUpdateAssetAsync(update, progress);

                var currentState = _orchestrator.GetStatusSnapshot().State;
                if (currentState is RecorderState.RecordingMatch or RecorderState.Buffering)
                {
                    _pendingUpdate = (downloadedPath, update.IsInstallerAsset, update.IsPatchAsset, update.LatestVersion);
                    return new { ok = true, deferred = true, version = update.LatestVersion };
                }

                _updateService.ApplyStagedUpdateAndRestart(
                    downloadedPath,
                    update.IsInstallerAsset,
                    update.IsPatchAsset,
                    Environment.ProcessId);
                _ = _window.Dispatcher.BeginInvoke(_requestAppExit);
                return new { ok = true, deferred = false, version = update.LatestVersion };
            }

            case "update:applyPendingRestart":
            {
                if (_pendingUpdate is not { } pending)
                {
                    return new { ok = false };
                }

                if (_orchestrator.GetStatusSnapshot().State is RecorderState.RecordingMatch or RecorderState.Buffering)
                {
                    await _orchestrator.StopRecorderAsync();
                }

                _pendingUpdate = null;
                _updateService.ApplyStagedUpdateAndRestart(
                    pending.DownloadedPath,
                    pending.IsInstaller,
                    pending.IsPatch,
                    Environment.ProcessId);
                _ = _window.Dispatcher.BeginInvoke(_requestAppExit);
                return new { ok = true };
            }

            case "update:getChangelog":
                return await _updateService.GetReleaseChangelogAsync(_orchestrator.CurrentSettings.GitHubRepo, limit: 1);

            case "update:openReleasePage":
            {
                var url = GetString(p, "url");
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                    uri.Scheme == Uri.UriSchemeHttps &&
                    (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Equals("ko-fi.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Equals("www.ko-fi.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Equals("chokomkp.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Equals("www.chokomkp.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Equals("tftacademy.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Equals("www.tftacademy.com", StringComparison.OrdinalIgnoreCase)))
                {
                    Process.Start(new ProcessStartInfo { FileName = uri.ToString(), UseShellExecute = true });
                }
                return new { ok = true };
            }

            case "window:startDrag":
                senderWindow.Dispatcher.Invoke(() =>
                {
                    if (senderWindow is MainWindow main) main.BeginWindowDrag();
                    else if (senderWindow is Overlay.TftAugmentReviewWindow rev) rev.BeginWindowDrag();
                });
                return new { ok = true };

            case "window:startResize":
            {
                var hitTest = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("hitTest", out var h)
                    ? h.GetInt32()
                    : 0;
                senderWindow.Dispatcher.Invoke(() => (senderWindow as MainWindow)?.BeginWindowResize(hitTest));
                return new { ok = true };
            }

            case "window:minimize":
                senderWindow.Dispatcher.Invoke(() => senderWindow.WindowState = WindowState.Minimized);
                return new { ok = true };

            case "window:maximize":
                senderWindow.Dispatcher.Invoke(() =>
                {
                    senderWindow.WindowState = senderWindow.WindowState == WindowState.Maximized
                        ? WindowState.Normal
                        : WindowState.Maximized;
                });
                return new { ok = true };

            case "window:close":
            case "window:hideToTray":
                if (ReferenceEquals(senderWindow, _window))
                {
                    _ = _window.Dispatcher.BeginInvoke(() =>
                    {
                        if (_requestHideToTray is not null) _requestHideToTray();
                        else _window.Hide();
                    });
                }
                else
                {
                    senderWindow.Dispatcher.Invoke(senderWindow.Close);
                }
                return new { ok = true };

            case "window:exitApp":
                _ = _window.Dispatcher.BeginInvoke(_requestAppExit);
                return new { ok = true };

            default:
                throw new InvalidOperationException($"未知的橋接指令：{method}");
        }
    }

    private static string GetString(JsonElement obj, string key)
    {
        return obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString() ?? string.Empty
            : string.Empty;
    }
}
