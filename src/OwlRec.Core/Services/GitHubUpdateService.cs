using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;

namespace OwlRec.Core.Services;

public sealed record GitHubReleaseAsset(string Name, string DownloadUrl, long SizeBytes);

public sealed record DeltaFileEntry(string Path, long Size, string Sha256);

public sealed record DeltaManifest(string Version, string BaseUrl, List<DeltaFileEntry> Files);

public sealed record ReleaseChangelogEntry(
    string TagName,
    string Version,
    string Name,
    string Body,
    string HtmlUrl,
    DateTimeOffset PublishedAtUtc
);

public sealed record UpdateCheckResult(
    string CurrentVersion,
    string LatestVersion,
    bool HasUpdate,
    string ReleaseName,
    string ReleaseNotes,
    string ReleaseUrl,
    string? DownloadUrl,
    string? AssetName,
    long AssetSizeBytes,
    bool IsInstallerAsset,
    DateTimeOffset CheckedAtUtc,
    string? Error = null,
    bool IsPatchAsset = false,
    string? DeltaManifestUrl = null,
    int DeltaChangedFileCount = 0,
    string? FallbackInstallerUrl = null
);

public sealed class GitHubUpdateService
{
    private const string StableFeedBranch = "owlrec-stable-updates";
    private static readonly System.Text.RegularExpressions.Regex StableTagPattern = new(@"\Av(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\z");

    private const string DeltaMarkerFileName = "delta-ready.json";
    private const string KeepWwwrootFileName = "keep-wwwroot.txt";

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "raw.githubusercontent.com",
        "github.com",
        "www.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    private readonly AppPaths _paths;
    private int _applyLaunched;

    public GitHubUpdateService(AppPaths paths)
    {
        _paths = paths;
    }

    public static bool IsInstalledViaSetup(string? baseDir = null)
    {
        var dir = baseDir ?? InstallationLayout.InstallRoot;
        return File.Exists(Path.Combine(dir, "unins000.exe"));
    }

    internal static bool ShouldUseLayoutInstaller(string programDirectory, bool isSetupInstall, bool hasSetupAsset) =>
        isSetupInstall && hasSetupAsset && !InstallationLayout.IsProgramSubfolder(programDirectory) &&
        File.Exists(Path.Combine(programDirectory, InstallationLayout.InventoryFileName));

    public static bool IsAllowedUpdateHost(Uri? uri)
    {
        return uri is not null &&
               uri.Scheme == Uri.UriSchemeHttps &&
               AllowedHosts.Contains(uri.Host);
    }

    public static bool IsSafeRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        var normalized = relativePath.Trim().Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':')) return false;

        var segments = normalized.Split('/');
        if (segments.Any(s => string.IsNullOrEmpty(s) || s == "." || s == ".."))
        {
            return false;
        }

        var invalid = Path.GetInvalidFileNameChars();
        return segments.All(seg => seg.IndexOfAny(invalid) < 0);
    }

    public static string ComputeFileSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash);
    }

    public static List<DeltaFileEntry> ComputeChangedDeltaFiles(DeltaManifest manifest, string localBaseDir)
    {
        var changed = new List<DeltaFileEntry>();
        foreach (var entry in manifest.Files)
        {
            if (!IsSafeRelativePath(entry.Path) || string.IsNullOrWhiteSpace(entry.Sha256))
            {
                continue;
            }

            var relOsPath = entry.Path.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            var localFile = Path.Combine(localBaseDir, relOsPath);
            if (!File.Exists(localFile))
            {
                changed.Add(entry);
                continue;
            }

            try
            {
                var localHash = ComputeFileSha256Hex(localFile);
                if (!string.Equals(localHash, entry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    changed.Add(entry);
                }
            }
            catch
            {
                changed.Add(entry);
            }
        }

        return changed;
    }

    public static bool IsSelfContainedInstall(string? baseDir = null)
    {
        var dir = baseDir ?? AppContext.BaseDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        return File.Exists(Path.Combine(dir, "OwlRec.dll")) &&
               File.Exists(Path.Combine(dir, "coreclr.dll"));
    }

    public static bool CanApplyInPlaceDelta(string? baseDir = null)
    {
        var dir = baseDir ?? AppContext.BaseDirectory;
        if (!IsSelfContainedInstall(dir)) return false;

        var probePath = Path.Combine(dir, $".owlrec-write-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(probePath, "ok");
            File.Delete(probePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool RequiresElevationForTargetDir(string? baseDir = null)
    {
        var dir = baseDir ?? AppContext.BaseDirectory;
        return IsSelfContainedInstall(dir) && !CanApplyInPlaceDelta(dir);
    }

    public static string NormalizeVersionString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        var cleaned = raw.Trim();
        if (cleaned.StartsWith("beta", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[4..].TrimStart(' ', '-', '_');
        }
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        var plusIdx = cleaned.IndexOf('+');
        if (plusIdx >= 0) cleaned = cleaned[..plusIdx];

        var dashIdx = cleaned.IndexOf('-');
        if (dashIdx >= 0) cleaned = cleaned[..dashIdx];

        return cleaned.Trim();
    }

    public static bool IsNewerVersion(string currentVersion, string latestTag)
    {
        var curStr = NormalizeVersionString(currentVersion);
        var latStr = NormalizeVersionString(latestTag);

        if (!Version.TryParse(NormalizeFourPart(curStr), out var curVer)) return false;
        if (!Version.TryParse(NormalizeFourPart(latStr), out var latVer)) return false;
        return latVer > curVer;
    }

    private static string NormalizeFourPart(string v)
    {
        var parts = v.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            1 => $"{parts[0]}.0.0.0",
            2 => $"{parts[0]}.{parts[1]}.0.0",
            3 => $"{parts[0]}.{parts[1]}.{parts[2]}.0",
            _ => string.Join('.', parts.Take(4))
        };
    }

    // The old public beta train (including its migration installer) owns these version lines.
    private static bool IsStableTag(string tag) =>
        StableTagPattern.IsMatch(tag) &&
        !tag.StartsWith("v2.9.", StringComparison.Ordinal) &&
        !tag.StartsWith("v2.10.", StringComparison.Ordinal);

    internal static string? GetStableReleaseTag(string? version)
    {
        string tag = $"v{version}";
        return IsStableTag(tag) ? tag : null;
    }

    internal static async Task<string?> ReadStableReleaseTagAsync(HttpClient http, Uri stableManifest, CancellationToken ct)
    {
        using var response = await http.GetAsync(stableManifest, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var manifest = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return manifest.RootElement.ValueKind == JsonValueKind.Object &&
            manifest.RootElement.TryGetProperty("version", out var version) &&
            version.ValueKind == JsonValueKind.String
                ? GetStableReleaseTag(version.GetString())
                : null;
    }

    internal static bool IsStableAsset(string name, string tag) =>
        IsStableTag(tag) &&
        (name == $"Owl.Rec-{tag}-Setup.exe" || (tag != "v1.0.0" && name == $"Owl.Rec-{tag}-patch.zip") || name == $"Owl.Rec-{tag}-win-x64.zip");

    public static GitHubReleaseAsset? SelectBestWindowsAsset(
        IReadOnlyList<GitHubReleaseAsset> assets,
        bool isInstalledViaSetup)
    {
        if (assets.Count == 0) return null;

        var patchZip = assets.FirstOrDefault(a =>
            a.Name.EndsWith("-patch.zip", StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a =>
                a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                a.Name.Contains("patch", StringComparison.OrdinalIgnoreCase));

        var setupExe = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase));

        var anyExe = assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

        var portableZip = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
            a.Name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

        return isInstalledViaSetup
            ? (patchZip ?? setupExe ?? anyExe ?? portableZip)
            : (setupExe ?? portableZip ?? anyExe ?? patchZip);
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        string currentVersion,
        string repo,
        CancellationToken ct = default)
    {
        var safeRepo = string.IsNullOrWhiteSpace(repo) ? "XiaoMo-1119/Owl.Rec" : repo.Trim().Trim('/');
        var stableManifestUrl = $"https://raw.githubusercontent.com/{safeRepo}/{StableFeedBranch}/manifest.json";

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"Owl.Rec/{NormalizeVersionString(currentVersion)}");
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            // GitHub Latest is reserved for the legacy updater's migration entry.
            // A current stable install follows its own channel and resolves its exact tag.
            var stableTag = await ReadStableReleaseTagAsync(http, new Uri(stableManifestUrl), ct);
            if (stableTag is null)
            {
                var version = NormalizeVersionString(currentVersion);
                return new UpdateCheckResult(version, version, false, $"v{version}", "",
                    $"https://github.com/{safeRepo}/releases", null, null, 0, false, DateTimeOffset.UtcNow);
            }

            var apiUrl = $"https://api.github.com/repos/{safeRepo}/releases/tags/{stableTag}";
            using var resp = await http.GetAsync(apiUrl, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    NormalizeVersionString(currentVersion),
                    NormalizeVersionString(currentVersion),
                    false,
                    $"v{NormalizeVersionString(currentVersion)}",
                    "目前尚無任何 GitHub Release。",
                    $"https://github.com/{safeRepo}/releases",
                    null,
                    null,
                    0,
                    false,
                    DateTimeOffset.UtcNow);
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    NormalizeVersionString(currentVersion),
                    NormalizeVersionString(currentVersion),
                    false,
                    string.Empty,
                    string.Empty,
                    $"https://github.com/{safeRepo}/releases",
                    null,
                    null,
                    0,
                    false,
                    DateTimeOffset.UtcNow,
                    $"GitHub 回應狀態碼 {(int)resp.StatusCode}");
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            var releaseName = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? tagName : tagName;
            var body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var urlEl)
                ? urlEl.GetString() ?? $"https://github.com/{safeRepo}/releases"
                : $"https://github.com/{safeRepo}/releases";

            var assets = new List<GitHubReleaseAsset>();
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assetsEl.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() ?? "" : "";
                    var size = a.TryGetProperty("size", out var sEl) ? sEl.GetInt64() : 0L;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(dl))
                    {
                        assets.Add(new GitHubReleaseAsset(name, dl, size));
                    }
                }
            }

            // Historic beta releases have numerically larger tags. Require the official stable Setup for this exact tag before selecting any delta, ZIP or executable.
            assets = string.Equals(tagName, stableTag, StringComparison.Ordinal) &&
                (!root.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.True) &&
                (!root.TryGetProperty("prerelease", out var prerelease) || prerelease.ValueKind != JsonValueKind.True)
                ? assets.Where(a => IsStableAsset(a.Name, tagName)).ToList() : [];
            var latestNorm = NormalizeVersionString(tagName);
            var hasUpdate = assets.Any(a => a.Name.EndsWith("-Setup.exe", StringComparison.Ordinal)) && IsNewerVersion(currentVersion, tagName);
            var patchZipAsset = assets.FirstOrDefault(a =>
                a.Name.EndsWith("-patch.zip", StringComparison.OrdinalIgnoreCase))
                ?? assets.FirstOrDefault(a =>
                    a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    a.Name.Contains("patch", StringComparison.OrdinalIgnoreCase));
            var setupExeAsset = assets.FirstOrDefault(a =>
                a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase));
            var setupBytes = setupExeAsset?.SizeBytes ?? 0;

            var isSelfContained = IsSelfContainedInstall();
            // A bridge build may have reached a flat installation through an old
            // client. Migrate that installation with Setup the next time it updates.
            var needsLayoutSetup = ShouldUseLayoutInstaller(
                AppContext.BaseDirectory, IsInstalledViaSetup(), setupExeAsset is not null);
            if (hasUpdate && isSelfContained && !needsLayoutSetup)
            {
                // Prefer per-file delta (~1-3 MB) first; fall back to -patch.zip (~9-10 MB).
                // On Program Files installs without direct write access, ApplyStagedUpdateAndRestart
                // requests UAC elevation only for the file-copy step instead of downloading ~80 MB Setup.exe.
                var manifestUrl = stableManifestUrl;
                var deltaProbe = await TryProbeDeltaManifestAsync(http, manifestUrl, latestNorm, setupBytes, ct);
                if (deltaProbe is not null &&
                    (patchZipAsset is null || deltaProbe.Value.TotalChangedBytes < patchZipAsset.SizeBytes))
                {
                    return new UpdateCheckResult(
                        NormalizeVersionString(currentVersion),
                        latestNorm,
                        true,
                        releaseName,
                        body,
                        htmlUrl,
                        manifestUrl,
                        $"delta-v{latestNorm}",
                        deltaProbe.Value.TotalChangedBytes,
                        false,
                        DateTimeOffset.UtcNow,
                        null,
                        IsPatchAsset: true,
                        DeltaManifestUrl: manifestUrl,
                        DeltaChangedFileCount: deltaProbe.Value.ChangedCount,
                        FallbackInstallerUrl: setupExeAsset?.DownloadUrl);
                }

                if (patchZipAsset is not null)
                {
                    return new UpdateCheckResult(
                        NormalizeVersionString(currentVersion),
                        latestNorm,
                        true,
                        releaseName,
                        body,
                        htmlUrl,
                        patchZipAsset.DownloadUrl,
                        patchZipAsset.Name,
                        patchZipAsset.SizeBytes,
                        false,
                        DateTimeOffset.UtcNow,
                        null,
                        IsPatchAsset: true,
                        FallbackInstallerUrl: setupExeAsset?.DownloadUrl);
                }

                if (deltaProbe is not null)
                {
                    return new UpdateCheckResult(
                        NormalizeVersionString(currentVersion),
                        latestNorm,
                        true,
                        releaseName,
                        body,
                        htmlUrl,
                        manifestUrl,
                        $"delta-v{latestNorm}",
                        deltaProbe.Value.TotalChangedBytes,
                        false,
                        DateTimeOffset.UtcNow,
                        null,
                        IsPatchAsset: true,
                        DeltaManifestUrl: manifestUrl,
                        DeltaChangedFileCount: deltaProbe.Value.ChangedCount,
                        FallbackInstallerUrl: setupExeAsset?.DownloadUrl);
                }
            }

            // Do not hand any patch zip to non-self-contained installs (e.g. dev builds without coreclr.dll).
            var fallbackAssets = isSelfContained
                ? assets
                : assets.Where(a => !(a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                                      a.Name.Contains("patch", StringComparison.OrdinalIgnoreCase))).ToList();
            var best = needsLayoutSetup ? setupExeAsset : SelectBestWindowsAsset(fallbackAssets, IsInstalledViaSetup());
            var isInstaller = best?.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ?? false;
            var isPatch = best is not null &&
                          best.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                          best.Name.Contains("patch", StringComparison.OrdinalIgnoreCase);

            return new UpdateCheckResult(
                NormalizeVersionString(currentVersion),
                latestNorm,
                hasUpdate,
                releaseName,
                body,
                htmlUrl,
                best?.DownloadUrl,
                best?.Name,
                best?.SizeBytes ?? 0,
                isInstaller,
                DateTimeOffset.UtcNow,
                null,
                isPatch);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(
                NormalizeVersionString(currentVersion),
                NormalizeVersionString(currentVersion),
                false,
                string.Empty,
                string.Empty,
                $"https://github.com/{safeRepo}/releases",
                null,
                null,
                0,
                false,
                DateTimeOffset.UtcNow,
                ex.Message);
        }
    }

    private static async Task<(int ChangedCount, long TotalChangedBytes)?> TryProbeDeltaManifestAsync(
        HttpClient http,
        string manifestUrl,
        string expectedLatestVersion,
        long setupBytes,
        CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));

            using var resp = await http.GetAsync(manifestUrl, cts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            var raw = await resp.Content.ReadAsStringAsync(cts.Token);
            var manifest = JsonSerializer.Deserialize<DeltaManifest>(raw, ManifestJsonOptions);
            if (manifest is null || manifest.Files.Count == 0) return null;
            if (!string.Equals(NormalizeVersionString(manifest.Version), expectedLatestVersion, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var changed = ComputeChangedDeltaFiles(manifest, AppContext.BaseDirectory);
            if (changed.Count == 0) return null;

            var deltaBytes = changed.Sum(f => Math.Max(0, f.Size));
            if (setupBytes > 0 && deltaBytes >= setupBytes)
            {
                return null;
            }

            return (changed.Count, deltaBytes);
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<ReleaseChangelogEntry>> GetReleaseChangelogAsync(
        string repo,
        int limit = 1,
        CancellationToken ct = default)
    {
        var safeRepo = string.IsNullOrWhiteSpace(repo) ? "XiaoMo-1119/Owl.Rec" : repo.Trim().Trim('/');
        var apiUrl = $"https://api.github.com/repos/{safeRepo}/releases?per_page={Math.Clamp(limit, 1, 20)}";
        var entries = new List<ReleaseChangelogEntry>();

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Owl.Rec");
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await http.GetAsync(apiUrl, ct);
            if (!resp.IsSuccessStatusCode) return entries;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return entries;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var isDraft = item.TryGetProperty("draft", out var dEl) && dEl.GetBoolean();
                if (isDraft) continue;

                var tag = item.TryGetProperty("tag_name", out var tEl) ? tEl.GetString() ?? "" : "";
                var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? tag : tag;
                var body = item.TryGetProperty("body", out var bEl) ? bEl.GetString() ?? "" : "";
                var url = item.TryGetProperty("html_url", out var uEl)
                    ? uEl.GetString() ?? $"https://github.com/{safeRepo}/releases"
                    : $"https://github.com/{safeRepo}/releases";
                var published = item.TryGetProperty("published_at", out var pEl) &&
                                DateTimeOffset.TryParse(pEl.GetString(), out var dt)
                    ? dt
                    : DateTimeOffset.UtcNow;

                entries.Add(new ReleaseChangelogEntry(
                    tag,
                    NormalizeVersionString(tag),
                    name,
                    body,
                    url,
                    published));
            }
        }
        catch
        {
            // Keep UI resilient offline.
        }

        return entries;
    }

    public async Task<string> DownloadUpdateAssetAsync(
        UpdateCheckResult update,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct = default)
    {
        if (update.IsPatchAsset && !string.IsNullOrWhiteSpace(update.DeltaManifestUrl))
        {
            try
            {
                return await DownloadPerFileDeltaUpdateAsync(update, progress, ct);
            }
            catch when (!ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(update.FallbackInstallerUrl))
            {
                var fallback = update with
                {
                    DownloadUrl = update.FallbackInstallerUrl,
                    AssetName = Path.GetFileName(new Uri(update.FallbackInstallerUrl).AbsolutePath),
                    IsInstallerAsset = true,
                    IsPatchAsset = false,
                    DeltaManifestUrl = null,
                    FallbackInstallerUrl = null
                };
                return await DownloadUpdateAssetAsync(fallback, progress, ct);
            }
        }

        if (string.IsNullOrWhiteSpace(update.DownloadUrl) || string.IsNullOrWhiteSpace(update.AssetName))
        {
            throw new InvalidOperationException("找不到可下載的更新檔案。");
        }

        try
        {
            var downloaded = await DownloadSingleAssetFileAsync(update, progress, ct);
            if (update.IsPatchAsset && downloaded.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var stagedDir = StagePatchOrZipUpdate(downloaded);
                var manifestPath = Path.Combine(stagedDir, "manifest.json");
                if (File.Exists(manifestPath))
                {
                    var manifestRaw = await File.ReadAllTextAsync(manifestPath, ct);
                    var manifest = JsonSerializer.Deserialize<DeltaManifest>(manifestRaw, ManifestJsonOptions);
                    if (manifest is { Files.Count: > 0 })
                    {
                        foreach (var f in manifest.Files)
                        {
                            if (!IsSafeRelativePath(f.Path)) throw new InvalidDataException($"不安全的套件路徑：{f.Path}");
                            var full = Path.Combine(stagedDir, f.Path.Replace('/', Path.DirectorySeparatorChar));
                            if (!File.Exists(full)) throw new FileNotFoundException("更新套件缺少檔案", f.Path);
                        }
                    }
                }
            }
            return downloaded;
        }
        catch when (!ct.IsCancellationRequested && update.IsPatchAsset && !string.IsNullOrWhiteSpace(update.FallbackInstallerUrl))
        {
            var fallback = update with
            {
                DownloadUrl = update.FallbackInstallerUrl,
                AssetName = Path.GetFileName(new Uri(update.FallbackInstallerUrl).AbsolutePath),
                IsInstallerAsset = true,
                IsPatchAsset = false,
                DeltaManifestUrl = null,
                FallbackInstallerUrl = null
            };
            return await DownloadSingleAssetFileAsync(fallback, progress, ct);
        }
    }

    private async Task<string> DownloadSingleAssetFileAsync(
        UpdateCheckResult update,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(_paths.UpdatesDir);
        var safeFileName = Path.GetFileName(update.AssetName!);
        var destPath = Path.Combine(_paths.UpdatesDir, safeFileName);
        var tmpPath = destPath + ".downloading";

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Owl.Rec/{update.CurrentVersion}");

        using var resp = await http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        var totalBytes = resp.Content.Headers.ContentLength ?? (update.AssetSizeBytes > 0 ? update.AssetSizeBytes : null);
        await using (var remote = await resp.Content.ReadAsStreamAsync(ct))
        await using (var local = File.Create(tmpPath))
        {
            var buf = new byte[65536];
            long received = 0;
            int read;
            while ((read = await remote.ReadAsync(buf, ct)) > 0)
            {
                await local.WriteAsync(buf.AsMemory(0, read), ct);
                received += read;
                var pct = totalBytes.HasValue && totalBytes.Value > 0
                    ? Math.Clamp((double)received / totalBytes.Value * 100.0, 0.0, 99.0)
                    : 0.0;
                progress?.Report(new DownloadProgress(
                    pct,
                    received,
                    totalBytes,
                    $"正在下載 {safeFileName} ({pct:F0}%)..."));
            }
        }

        File.Move(tmpPath, destPath, overwrite: true);
        progress?.Report(new DownloadProgress(100, update.AssetSizeBytes, totalBytes, "下載完成，準備套用更新..."));
        return destPath;
    }

    private async Task<string> DownloadPerFileDeltaUpdateAsync(
        UpdateCheckResult update,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(update.DeltaManifestUrl, UriKind.Absolute, out var manifestUri) ||
            !IsAllowedUpdateHost(manifestUri))
        {
            throw new InvalidOperationException("不允許的增量更新清單來源。");
        }

        using var http = CreatePinnedHttpClient(TimeSpan.FromMinutes(5));
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Owl.Rec/{update.CurrentVersion}");

        progress?.Report(new DownloadProgress(2, 0, null, "正在取得差異檔案清單..."));
        using var manifestResp = await GetWithValidatedRedirectAsync(http, manifestUri, HttpCompletionOption.ResponseContentRead, ct);
        manifestResp.EnsureSuccessStatusCode();
        var manifestJson = await manifestResp.Content.ReadAsStringAsync(ct);
        var manifest = JsonSerializer.Deserialize<DeltaManifest>(manifestJson, ManifestJsonOptions)
            ?? throw new InvalidOperationException("增量更新清單格式無效。");

        if (!string.Equals(NormalizeVersionString(manifest.Version), NormalizeVersionString(update.LatestVersion), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"增量更新版本不符（預期 {update.LatestVersion}，實際 {manifest.Version}）。");
        }

        if (!Uri.TryCreate(manifest.BaseUrl, UriKind.Absolute, out var baseUri) ||
            !IsAllowedUpdateHost(baseUri))
        {
            throw new InvalidOperationException("不允許的增量更新下載網域。");
        }

        var changedFiles = ComputeChangedDeltaFiles(manifest, AppContext.BaseDirectory);
        var safeTag = new string(NormalizeVersionString(update.LatestVersion)
            .Select(c => char.IsLetterOrDigit(c) || c == '.' ? c : '_').ToArray());
        var deltaStageDir = Path.Combine(_paths.UpdatesDir, $"delta-staging-{safeTag}-{Guid.NewGuid().ToString("N")[..6]}");
        Directory.CreateDirectory(deltaStageDir);
        var downloadSucceeded = false;
        try
        {

        var totalBytes = changedFiles.Sum(f => Math.Max(0, f.Size));
        long downloadedBytes = 0;

        for (int i = 0; i < changedFiles.Count; i++)
        {
            var entry = changedFiles[i];
            if (!IsSafeRelativePath(entry.Path))
            {
                throw new InvalidOperationException($"不安全的更新檔案路徑：{entry.Path}");
            }

            var escapedRel = string.Join('/', entry.Path.Split('/').Select(Uri.EscapeDataString));
            var fileUri = new Uri(baseUri, escapedRel);
            if (!IsAllowedUpdateHost(fileUri))
            {
                throw new InvalidOperationException($"不允許的檔案下載主機：{fileUri.Host}");
            }

            var relOsPath = entry.Path.Replace('/', Path.DirectorySeparatorChar);
            var stageFile = Path.Combine(deltaStageDir, relOsPath);
            var stageParent = Path.GetDirectoryName(stageFile);
            if (!string.IsNullOrEmpty(stageParent))
            {
                Directory.CreateDirectory(stageParent);
            }

            var tmpFile = stageFile + ".downloading";
            var fileNameOnly = Path.GetFileName(entry.Path);
            using (var resp = await GetWithValidatedRedirectAsync(http, fileUri, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var remote = await resp.Content.ReadAsStreamAsync(ct);
                await using var local = File.Create(tmpFile);
                var buf = new byte[65536];
                int read;
                while ((read = await remote.ReadAsync(buf, ct)) > 0)
                {
                    await local.WriteAsync(buf.AsMemory(0, read), ct);
                    downloadedBytes += read;
                    var pct = totalBytes > 0
                        ? Math.Clamp((double)downloadedBytes / totalBytes * 100.0, 2.0, 99.0)
                        : Math.Clamp((double)(i + 1) / Math.Max(1, changedFiles.Count) * 95.0, 2.0, 99.0);
                    progress?.Report(new DownloadProgress(
                        pct,
                        downloadedBytes,
                        totalBytes > 0 ? totalBytes : null,
                        $"正在更新 ({i + 1}/{changedFiles.Count}) {fileNameOnly} ({pct:F0}%)..."));
                }
            }

            var actualHash = ComputeFileSha256Hex(tmpFile);
            if (!string.Equals(actualHash, entry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(tmpFile); } catch { }
                throw new InvalidOperationException($"更新檔案 SHA-256 驗證失敗：{entry.Path}");
            }

            File.Move(tmpFile, stageFile, overwrite: true);
        }

        // Preserve valid wwwroot paths in manifest so untouched Vite assets stay on disk while stale hashed assets get cleaned.
        var wwwrootKeepLines = manifest.Files
            .Select(f => f.Path.Replace('\\', '/'))
            .Where(p => p.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase))
            .Select(p => p["wwwroot/".Length..])
            .ToArray();
        await File.WriteAllLinesAsync(Path.Combine(deltaStageDir, KeepWwwrootFileName), wwwrootKeepLines, ct);

        var markerPath = Path.Combine(deltaStageDir, DeltaMarkerFileName);
        await File.WriteAllTextAsync(markerPath, manifestJson, Encoding.UTF8, ct);

        progress?.Report(new DownloadProgress(
            100,
            downloadedBytes,
            totalBytes > 0 ? totalBytes : null,
            $"已完成 {changedFiles.Count} 個變更檔下載，準備套用更新..."));
        downloadSucceeded = true;
        return markerPath;
        }
        finally
        {
            if (!downloadSucceeded)
            {
                try { Directory.Delete(deltaStageDir, recursive: true); } catch { }
            }
        }
    }

    public string StagePatchOrZipUpdate(string downloadedZipPath)
    {
        var stagingDir = Path.Combine(_paths.UpdatesDir, "staging");
        if (Directory.Exists(stagingDir))
        {
            Directory.Delete(stagingDir, recursive: true);
        }
        Directory.CreateDirectory(stagingDir);
        ZipFile.ExtractToDirectory(downloadedZipPath, stagingDir, overwriteFiles: true);

        // If the zip contains a single top-level OWLREC folder, unwrap it.
        var payloadRoot = stagingDir;
        var entries = Directory.GetFileSystemEntries(stagingDir);
        if (entries.Length == 1 && Directory.Exists(entries[0]) && File.Exists(Path.Combine(entries[0], "OwlRec.exe")))
        {
            payloadRoot = entries[0];
        }

        return payloadRoot;
    }

    public void ApplyStagedUpdateAndRestart(
        string downloadedPath,
        bool isInstallerAsset,
        bool isPatchAsset,
        int currentProcessId)
    {
        if (!File.Exists(downloadedPath))
        {
            throw new FileNotFoundException("找不到已下載的更新檔", downloadedPath);
        }

        if (isInstallerAsset || downloadedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(BuildInstallerStartInfo(downloadedPath, InstallationLayout.InstallRoot));
            return;
        }

        var isPerFileDelta = Path.GetFileName(downloadedPath)
            .Equals(DeltaMarkerFileName, StringComparison.OrdinalIgnoreCase);

        var payloadRoot = isPerFileDelta
            ? (Path.GetDirectoryName(downloadedPath) ?? throw new InvalidOperationException("無效的增量更新目錄"))
            : StagePatchOrZipUpdate(downloadedPath);

        var targetDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var exeToRestart = Path.Combine(targetDir, "OwlRec.exe");
        var runToken = Guid.NewGuid().ToString("N")[..8];
        var backupDir = Path.Combine(_paths.UpdatesDir, $"rollback-{runToken}");
        var psScriptPath = Path.Combine(_paths.UpdatesDir, $"apply-update-{runToken}.ps1");
        var needsElevation = !CanApplyInPlaceDelta(targetDir);

        if (Interlocked.Exchange(ref _applyLaunched, 1) != 0)
        {
            return;
        }

        var scriptContent = BuildApplyUpdateScript(
            currentProcessId,
            payloadRoot,
            targetDir,
            exeToRestart,
            backupDir,
            isPerFileDelta,
            isPatchAsset,
            deElevateRestart: needsElevation);

        // Use UTF-8 with BOM so Windows PowerShell 5.1 decodes non-ASCII paths cleanly on any system locale.
        File.WriteAllText(psScriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        try
        {
            var startInfo = BuildApplyProcessStartInfo(psScriptPath, needsElevation);
            if (Process.Start(startInfo) is null)
            {
                Interlocked.Exchange(ref _applyLaunched, 0);
                throw new InvalidOperationException("無法啟動更新套用程序。");
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Interlocked.Exchange(ref _applyLaunched, 0);
            try { File.Delete(psScriptPath); } catch { }
            throw new OperationCanceledException("已取消系統管理員權限授權，更新尚未套用。", ex);
        }
        catch
        {
            Interlocked.Exchange(ref _applyLaunched, 0);
            try { File.Delete(psScriptPath); } catch { }
            throw;
        }
    }

    internal static ProcessStartInfo BuildInstallerStartInfo(string downloadedPath, string installRoot)
    {
        var info = new ProcessStartInfo { FileName = downloadedPath, UseShellExecute = true };
        info.ArgumentList.Add("/SILENT");
        info.ArgumentList.Add("/CLOSEAPPLICATIONS");
        info.ArgumentList.Add("/NORESTARTAPPLICATIONS");
        // Installed copies upgrade in place, even when another install was registered later.
        if (IsInstalledViaSetup(installRoot))
            info.ArgumentList.Add("/DIR=" + installRoot);
        return info;
    }

    internal static ProcessStartInfo BuildApplyProcessStartInfo(string psScriptPath, bool requiresElevation)
    {
        var args = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{psScriptPath}\"";
        if (requiresElevation)
        {
            return new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
        }

        return new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true
        };
    }

    internal static string BuildApplyUpdateScript(
        int currentProcessId,
        string payloadRoot,
        string targetDir,
        string exeToRestart,
        string backupDir,
        bool isPerFileDelta,
        bool isPatchAsset,
        bool deElevateRestart)
    {
        var script = new StringBuilder();
        script.AppendLine("$ErrorActionPreference = 'Stop'");
        script.AppendLine($"$pidToWait = {currentProcessId}");
        script.AppendLine("$exited = $false");
        script.AppendLine("for ($i = 0; $i -lt 80; $i++) {");
        script.AppendLine("    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { $exited = $true; break }");
        script.AppendLine("    Start-Sleep -Milliseconds 250");
        script.AppendLine("}");
        script.AppendLine("if (-not $exited) { exit 1 }");
        script.AppendLine($"$srcRoot = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(payloadRoot))}'))");
        script.AppendLine($"$dstRoot = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(targetDir))}'))");
        script.AppendLine($"$exeToRestart = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(exeToRestart))}'))");
        script.AppendLine($"$backupRoot = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(backupDir))}'))");
        script.AppendLine("function Assert-NoReparseChain([string]$rootDir, [string]$targetPath) {");
        script.AppendLine("    $rel = $targetPath.Substring($rootDir.Length).TrimStart('\\', '/')");
        script.AppendLine("    $cur = $rootDir");
        script.AppendLine("    if (((Get-Item -LiteralPath $cur -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Linked update root' }");
        script.AppendLine("    foreach ($seg in ($rel -split '[\\\\/]')) {");
        script.AppendLine("        if ([string]::IsNullOrEmpty($seg)) { continue }");
        script.AppendLine("        $cur = Join-Path $cur $seg");
        script.AppendLine("        if (Test-Path -LiteralPath $cur) {");
        script.AppendLine("            $item = Get-Item -LiteralPath $cur -Force -ErrorAction Stop");
        script.AppendLine("            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw \"Refusing symlink/junction in update path: $cur\" }");
        script.AppendLine("        }");
        script.AppendLine("    }");
        script.AppendLine("}");
        script.AppendLine("""
        function Get-UpdateHash([string]$path) {
            $sha = [Security.Cryptography.SHA256]::Create()
            try {
                $stream = [IO.File]::OpenRead($path)
                try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
                finally { $stream.Dispose() }
            } finally { $sha.Dispose() }
        }
        function Get-ManagedDlls([string]$root) {
            $file = Join-Path $root 'owlrec-managed-dlls.txt'
            if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return }
            Assert-NoReparseChain $root $file
            if ((Get-Item -LiteralPath $file).Length -gt 262144) { return }
            $map = @{}
            foreach ($line in Get-Content -LiteralPath $file) {
                if ($line -notmatch '^(?<hash>[a-f0-9]{64}) (?<name>[\w-][\w.-]*(?:/[\w-][\w.-]*)*\.dll)$') { return }
                $name = $Matches.name
                if ($name -match '\.\.|[.](/|$)|^(Videos|Plugins|tools|Config|wwwroot)/' -or $map.ContainsKey($name)) { return }
                $map.Add($name, $Matches.hash)
            }
            if ($map.ContainsKey('OwlRec.dll') -and $map.ContainsKey('OwlRec.Core.dll')) { return $map }
        }
        $oldDlls = $null
        $newDlls = $null
        if ([IO.Path]::GetFileName($dstRoot) -ieq 'app' -and
            (Test-Path -LiteralPath (Join-Path $dstRoot 'owlrec-install-layout.v1') -PathType Leaf)) {
            $newDlls = Get-ManagedDlls $srcRoot
            if ($null -ne $newDlls) { $oldDlls = Get-ManagedDlls $dstRoot }
        }
        """);
        script.AppendLine("$backedUp = New-Object System.Collections.Generic.List[object]");
        script.AppendLine("New-Item -ItemType Directory -Force -Path $backupRoot | Out-Null");
        script.AppendLine("try {");
        // Differential file copy with full ancestor reparse checks BEFORE creating directories + rollback snapshot
        script.AppendLine($"    $files = Get-ChildItem -LiteralPath $srcRoot -Recurse -File | Where-Object {{ $_.Name -ne 'manifest.json' -and $_.Name -ne '{DeltaMarkerFileName}' -and $_.Name -ne '{KeepWwwrootFileName}' }}");
        script.AppendLine("    foreach ($f in $files) {");
        script.AppendLine("        Assert-NoReparseChain $srcRoot $f.FullName");
        script.AppendLine("        $rel = $f.FullName.Substring($srcRoot.Length).TrimStart('\\', '/')");
        script.AppendLine("        $dstFile = Join-Path $dstRoot $rel");
        script.AppendLine("        Assert-NoReparseChain $dstRoot $dstFile");
        script.AppendLine("        $dstParent = Split-Path -Parent $dstFile");
        script.AppendLine("        if (-not (Test-Path -LiteralPath $dstParent)) { New-Item -ItemType Directory -Force -Path $dstParent | Out-Null }");
        script.AppendLine("        $needCopy = $true");
        script.AppendLine("        if (Test-Path -LiteralPath $dstFile) {");
        script.AppendLine("            $h1 = Get-UpdateHash $f.FullName");
        script.AppendLine("            $h2 = Get-UpdateHash $dstFile");
        script.AppendLine("            if ($h1 -eq $h2) { $needCopy = $false }");
        script.AppendLine("        }");
        script.AppendLine("        if ($needCopy) {");
        script.AppendLine("            $existedBefore = Test-Path -LiteralPath $dstFile");
        script.AppendLine("            $bakFile = Join-Path $backupRoot $rel");
        script.AppendLine("            if ($existedBefore) {");
        script.AppendLine("                $bakParent = Split-Path -Parent $bakFile");
        script.AppendLine("                if (-not (Test-Path -LiteralPath $bakParent)) { New-Item -ItemType Directory -Force -Path $bakParent | Out-Null }");
        script.AppendLine("                Copy-Item -LiteralPath $dstFile -Destination $bakFile -Force");
        script.AppendLine("            }");
        script.AppendLine("            [void]$backedUp.Add([pscustomobject]@{ Dst = $dstFile; Bak = $bakFile; Existed = $existedBefore })");
        script.AppendLine("            Copy-Item -LiteralPath $f.FullName -Destination $dstFile -Force");
        script.AppendLine("        }");
        script.AppendLine("    }");
        script.AppendLine("""
            if ($null -ne $oldDlls -and $null -ne $newDlls) {
                foreach ($name in $oldDlls.Keys) {
                    if ($newDlls.ContainsKey($name)) { continue }
                    $stale = Join-Path $dstRoot $name
                    if (-not (Test-Path -LiteralPath $stale -PathType Leaf)) { continue }
                    try { Assert-NoReparseChain $dstRoot $stale } catch { continue }
                    try { $actual = Get-UpdateHash $stale } catch { continue }
                    if ($actual -ne $oldDlls[$name]) { continue }
                    $bak = Join-Path $backupRoot $name
                    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $bak) | Out-Null
                    Move-Item -LiteralPath $stale -Destination $bak
                    [void]$backedUp.Add([pscustomobject]@{ Dst = $stale; Bak = $bak; Existed = $true })
                }
            }
        """);
        if (isPerFileDelta)
        {
            // Prune only stale Vite hashed wwwroot files AFTER copy, backing them up & verifying no reparse chain
            script.AppendLine($"    $keepListPath = Join-Path $srcRoot '{KeepWwwrootFileName}'");
            script.AppendLine("    $dstWww = Join-Path $dstRoot 'wwwroot'");
            script.AppendLine("    if ((Test-Path -LiteralPath $keepListPath) -and (Test-Path -LiteralPath $dstWww)) {");
            script.AppendLine("        Assert-NoReparseChain $dstRoot $dstWww");
            script.AppendLine("        $keepSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)");
            script.AppendLine("        foreach ($line in Get-Content -LiteralPath $keepListPath) {");
            script.AppendLine("            $trimmed = $line.Trim().Replace('\\', '/')");
            script.AppendLine("            if (-not [string]::IsNullOrEmpty($trimmed)) { [void]$keepSet.Add($trimmed) }");
            script.AppendLine("        }");
            script.AppendLine("        if ($keepSet.Count -gt 0) {");
            script.AppendLine("            Get-ChildItem -LiteralPath $dstWww -Recurse -File | ForEach-Object {");
            script.AppendLine("                Assert-NoReparseChain $dstRoot $_.FullName");
            script.AppendLine("                $relWww = $_.FullName.Substring($dstWww.Length).TrimStart('\\', '/').Replace('\\', '/')");
            script.AppendLine("                if (-not $keepSet.Contains($relWww)) {");
            script.AppendLine("                    $bakWww = Join-Path $backupRoot (Join-Path 'wwwroot' $relWww)");
            script.AppendLine("                    $bakWwwParent = Split-Path -Parent $bakWww");
            script.AppendLine("                    if (-not (Test-Path -LiteralPath $bakWwwParent)) { New-Item -ItemType Directory -Force -Path $bakWwwParent | Out-Null }");
            script.AppendLine("                    Move-Item -LiteralPath $_.FullName -Destination $bakWww -Force");
            script.AppendLine("                    [void]$backedUp.Add([pscustomobject]@{ Dst = $_.FullName; Bak = $bakWww; Existed = $true })");
            script.AppendLine("                }");
            script.AppendLine("            }");
            script.AppendLine("        }");
            script.AppendLine("    }");
        }
        else if (isPatchAsset)
        {
            script.AppendLine("    if (Test-Path -LiteralPath (Join-Path $srcRoot 'wwwroot')) {");
            script.AppendLine("        $srcWww = Join-Path $srcRoot 'wwwroot'");
            script.AppendLine("        $dstWww = Join-Path $dstRoot 'wwwroot'");
            script.AppendLine("        if (Test-Path -LiteralPath $dstWww) {");
            script.AppendLine("            Assert-NoReparseChain $dstRoot $dstWww");
            script.AppendLine("            Get-ChildItem -LiteralPath $dstWww -Recurse -File | ForEach-Object {");
            script.AppendLine("                Assert-NoReparseChain $dstRoot $_.FullName");
            script.AppendLine("                $relWww = $_.FullName.Substring($dstWww.Length).TrimStart('\\', '/')");
            script.AppendLine("                if (-not (Test-Path -LiteralPath (Join-Path $srcWww $relWww))) {");
            script.AppendLine("                    $bakWww = Join-Path $backupRoot (Join-Path 'wwwroot' $relWww)");
            script.AppendLine("                    $bakWwwParent = Split-Path -Parent $bakWww");
            script.AppendLine("                    if (-not (Test-Path -LiteralPath $bakWwwParent)) { New-Item -ItemType Directory -Force -Path $bakWwwParent | Out-Null }");
            script.AppendLine("                    Move-Item -LiteralPath $_.FullName -Destination $bakWww -Force");
            script.AppendLine("                    [void]$backedUp.Add([pscustomobject]@{ Dst = $_.FullName; Bak = $bakWww; Existed = $true })");
            script.AppendLine("                }");
            script.AppendLine("            }");
            script.AppendLine("        }");
            script.AppendLine("    }");
        }
        script.AppendLine("    try {");
        script.AppendLine("        Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class ShellIconRefresh { [DllImport(\"shell32.dll\")] public static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2); }' -ErrorAction SilentlyContinue");
        script.AppendLine("        [ShellIconRefresh]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)");
        script.AppendLine("    } catch {}");

        if (deElevateRestart)
        {
            // Launch restarted OwlRec.exe through explorer.exe so it returns to standard (non-admin) user token.
            script.AppendLine("    if (Get-Process -Name 'explorer' -ErrorAction SilentlyContinue) {");
            script.AppendLine("        Start-Process -FilePath 'explorer.exe' -ArgumentList ('\"' + $exeToRestart + '\"')");
            script.AppendLine("        Start-Sleep -Seconds 3");
            script.AppendLine("        if (-not (Get-Process -Name 'OwlRec' -ErrorAction SilentlyContinue)) {");
            script.AppendLine("            $newProc = Start-Process -FilePath $exeToRestart -PassThru");
            script.AppendLine("            Start-Sleep -Seconds 3");
            script.AppendLine("            if ($null -ne $newProc -and $newProc.HasExited -and $newProc.ExitCode -ne 0) { throw \"Updated process exited unexpectedly with code $($newProc.ExitCode)\" }");
            script.AppendLine("        }");
            script.AppendLine("    } else {");
            script.AppendLine("        $newProc = Start-Process -FilePath $exeToRestart -PassThru");
            script.AppendLine("        Start-Sleep -Seconds 3");
            script.AppendLine("        if ($null -ne $newProc -and $newProc.HasExited -and $newProc.ExitCode -ne 0) { throw \"Updated process exited unexpectedly with code $($newProc.ExitCode)\" }");
            script.AppendLine("    }");
        }
        else
        {
            script.AppendLine("    $newProc = Start-Process -FilePath $exeToRestart -PassThru");
            script.AppendLine("    Start-Sleep -Seconds 3");
            script.AppendLine("    if ($null -ne $newProc -and $newProc.HasExited -and $newProc.ExitCode -ne 0) { throw \"Updated process exited unexpectedly with code $($newProc.ExitCode)\" }");
        }

        script.AppendLine("    Remove-Item -LiteralPath $backupRoot -Recurse -Force -ErrorAction SilentlyContinue");
        script.AppendLine("    Remove-Item -LiteralPath $srcRoot -Recurse -Force -ErrorAction SilentlyContinue");
        script.AppendLine("    Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue");
        script.AppendLine("}");
        script.AppendLine("catch {");
        script.AppendLine("    Write-Warning (\"Owl.Rec update failed; restoring files: \" + $_.Exception.Message)");
        script.AppendLine("    $restoreFailed = $false");
        script.AppendLine("    for ($idx = $backedUp.Count - 1; $idx -ge 0; $idx--) {");
        script.AppendLine("        $entry = $backedUp[$idx]");
        script.AppendLine("        try {");
        script.AppendLine("            if ($entry.Existed -and (Test-Path -LiteralPath $entry.Bak)) {");
        script.AppendLine("                $p = Split-Path -Parent $entry.Dst");
        script.AppendLine("                if (-not (Test-Path -LiteralPath $p)) { New-Item -ItemType Directory -Force -Path $p | Out-Null }");
        script.AppendLine("                Copy-Item -LiteralPath $entry.Bak -Destination $entry.Dst -Force");
        script.AppendLine("            } elseif (-not $entry.Existed -and (Test-Path -LiteralPath $entry.Dst)) {");
        script.AppendLine("                Remove-Item -LiteralPath $entry.Dst -Force");
        script.AppendLine("            }");
        script.AppendLine("        } catch { $restoreFailed = $true }");
        script.AppendLine("    }");
        script.AppendLine("    if (-not $restoreFailed) { Remove-Item -LiteralPath $backupRoot -Recurse -Force -ErrorAction SilentlyContinue }");
        if (deElevateRestart)
        {
            script.AppendLine("    try { Start-Process -FilePath 'explorer.exe' -ArgumentList ('\"' + $exeToRestart + '\"') } catch { try { Start-Process -FilePath $exeToRestart } catch {} }");
        }
        else
        {
            script.AppendLine("    try { Start-Process -FilePath $exeToRestart } catch {}");
        }
        script.AppendLine("    Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue");
        script.AppendLine("    exit 1");
        script.AppendLine("}");
        return script.ToString();
    }

    public void LaunchUpdateAndPrepareExit(string downloadedPath, bool isInstallerAsset, int currentProcessId)
    {
        var isPatch = (downloadedPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                       downloadedPath.Contains("patch", StringComparison.OrdinalIgnoreCase)) ||
                      Path.GetFileName(downloadedPath).Equals(DeltaMarkerFileName, StringComparison.OrdinalIgnoreCase);
        ApplyStagedUpdateAndRestart(downloadedPath, isInstallerAsset, isPatch, currentProcessId);
    }

    private static HttpClient CreatePinnedHttpClient(TimeSpan timeout)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false
        };
        return new HttpClient(handler) { Timeout = timeout };
    }

    private static async Task<HttpResponseMessage> GetWithValidatedRedirectAsync(
        HttpClient http,
        Uri requestUri,
        HttpCompletionOption completionOption,
        CancellationToken ct)
    {
        var currentUri = requestUri;
        for (int hop = 0; hop < 3; hop++)
        {
            if (!IsAllowedUpdateHost(currentUri))
            {
                throw new InvalidOperationException($"未受信任的更新來源主機：{currentUri.Host}");
            }

            var resp = await http.GetAsync(currentUri, completionOption, ct);
            if (resp.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect
                or HttpStatusCode.RedirectMethod or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var loc = resp.Headers.Location;
                resp.Dispose();
                if (loc is null) throw new InvalidOperationException("更新伺服器重導向缺少目標位址。");
                currentUri = loc.IsAbsoluteUri ? loc : new Uri(currentUri, loc);
                continue;
            }

            EnsureTrustedFinalUri(resp, currentUri);
            return resp;
        }

        throw new InvalidOperationException("更新伺服器重導向次數過多。");
    }

    private static void EnsureTrustedFinalUri(HttpResponseMessage response, Uri expectedUri)
    {
        if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect
            or HttpStatusCode.RedirectMethod or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
        {
            var loc = response.Headers.Location;
            if (loc is null) throw new InvalidOperationException("更新伺服器重導向缺少目標位址。");
            var resolved = loc.IsAbsoluteUri ? loc : new Uri(expectedUri, loc);
            if (!IsAllowedUpdateHost(resolved))
            {
                throw new InvalidOperationException($"拒絕重導向至未受信任主機：{resolved.Host}");
            }
        }

        var finalUri = response.RequestMessage?.RequestUri ?? expectedUri;
        if (!IsAllowedUpdateHost(finalUri))
        {
            throw new InvalidOperationException($"未受信任的更新來源主機：{finalUri.Host}");
        }
    }
}
