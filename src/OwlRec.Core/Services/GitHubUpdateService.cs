using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;

namespace OwlRec.Core.Services;

public sealed record GitHubReleaseAsset(string Name, string DownloadUrl, long SizeBytes);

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
    string? Error = null
);

public sealed class GitHubUpdateService
{
    private readonly AppPaths _paths;

    public GitHubUpdateService(AppPaths paths)
    {
        _paths = paths;
    }

    public static bool IsInstalledViaSetup(string? baseDir = null)
    {
        var dir = baseDir ?? AppContext.BaseDirectory;
        return File.Exists(Path.Combine(dir, "unins000.exe"));
    }

    public static string NormalizeVersionString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        var cleaned = raw.Trim();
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

    public static GitHubReleaseAsset? SelectBestWindowsAsset(
        IReadOnlyList<GitHubReleaseAsset> assets,
        bool isInstalledViaSetup)
    {
        if (assets.Count == 0) return null;

        var setupExe = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase));

        var portableZip = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
            a.Name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

        var anyExe = assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

        return isInstalledViaSetup
            ? (setupExe ?? portableZip ?? anyExe)
            : (portableZip ?? setupExe ?? anyExe);
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        string currentVersion,
        string repo,
        CancellationToken ct = default)
    {
        var safeRepo = string.IsNullOrWhiteSpace(repo) ? "Kaice1119/OWLREC" : repo.Trim().Trim('/');
        var apiUrl = $"https://api.github.com/repos/{safeRepo}/releases/latest";

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"OWLREC/{NormalizeVersionString(currentVersion)}");
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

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

            var latestNorm = NormalizeVersionString(tagName);
            var hasUpdate = IsNewerVersion(currentVersion, tagName);
            var best = SelectBestWindowsAsset(assets, IsInstalledViaSetup());
            var isInstaller = best?.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ?? false;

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
                DateTimeOffset.UtcNow);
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

    public async Task<string> DownloadUpdateAssetAsync(
        UpdateCheckResult update,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.DownloadUrl) || string.IsNullOrWhiteSpace(update.AssetName))
        {
            throw new InvalidOperationException("找不到可下載的更新檔案。");
        }

        Directory.CreateDirectory(_paths.UpdatesDir);
        var safeFileName = Path.GetFileName(update.AssetName);
        var destPath = Path.Combine(_paths.UpdatesDir, safeFileName);
        var tmpPath = destPath + ".downloading";

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"OWLREC/{update.CurrentVersion}");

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

    public void LaunchUpdateAndPrepareExit(string downloadedPath, bool isInstallerAsset, int currentProcessId)
    {
        if (!File.Exists(downloadedPath))
        {
            throw new FileNotFoundException("找不到已下載的更新檔", downloadedPath);
        }

        if (isInstallerAsset || downloadedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = downloadedPath,
                Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                UseShellExecute = true
            });
            return;
        }

        var stagingDir = Path.Combine(_paths.UpdatesDir, "staging");
        if (Directory.Exists(stagingDir))
        {
            Directory.Delete(stagingDir, recursive: true);
        }
        Directory.CreateDirectory(stagingDir);
        ZipFile.ExtractToDirectory(downloadedPath, stagingDir, overwriteFiles: true);

        // If the zip contains a single top-level OWLREC folder, unwrap it.
        var payloadRoot = stagingDir;
        var entries = Directory.GetFileSystemEntries(stagingDir);
        if (entries.Length == 1 && Directory.Exists(entries[0]) && File.Exists(Path.Combine(entries[0], "OwlRec.exe")))
        {
            payloadRoot = entries[0];
        }

        var targetDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var exeToRestart = Path.Combine(targetDir, "OwlRec.exe");
        var psScriptPath = Path.Combine(_paths.UpdatesDir, "apply-update.ps1");

        var script = new StringBuilder();
        script.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        script.AppendLine($"$pidToWait = {currentProcessId}");
        script.AppendLine("for ($i = 0; $i -lt 40; $i++) {");
        script.AppendLine("    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }");
        script.AppendLine("    Start-Sleep -Milliseconds 250");
        script.AppendLine("}");
        script.AppendLine($"Copy-Item -Path \"{payloadRoot}\\*\" -Destination \"{targetDir}\" -Recurse -Force");
        script.AppendLine($"Start-Process -FilePath \"{exeToRestart}\"");
        File.WriteAllText(psScriptPath, script.ToString(), new UTF8Encoding(false));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{psScriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }
}
