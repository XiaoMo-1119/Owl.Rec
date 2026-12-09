using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed partial class TftAugmentCatalog
{
    private const string ModuleManifestName = "plugin-manifest.json";
    internal const string PendingHostRefreshMarker = ".pending-host-refresh";
    private int _completedInstallGeneration;
    internal const int MaxModuleSize = 16 * 1024 * 1024;
    internal const int MaxModuleManifestSize = 64 * 1024;
    private static readonly HttpClient ModuleHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    internal string? DistributionVersion { get; } = distributionVersion ?? GetRequiredDistributionVersion();
    internal string? DistributionModuleSha256 { get; } = expectedModuleSha256 is null
        ? ReadDistributionModuleSha256() : NormalizeModuleSha256(expectedModuleSha256);
    private readonly bool _allowUnpinnedDebugModule =
#if DEBUG
        distributionVersion is null && TryFindDevPluginDll() is not null;
#else
        false;
#endif
    internal bool CanLoadDistributionModule => DistributionVersion is null ||
        DistributionModuleSha256 is not null || _allowUnpinnedDebugModule;
    private bool MayUseUserCache { get; } = allowUserCache ?? !IsElevated();
    internal bool HostRefreshMayUseUserCache => MayUseUserCache;
    private string? DistributionCachePath => DistributionVersion is { Length: <= 32 } version &&
        Version.TryParse(version, out var parsed) && parsed.Build >= 0 && parsed.Revision < 0 && version == parsed.ToString()
        ? Path.Combine(CachePluginDirectory, version) : null;

    // The original installer writes the catalog last, after explicit install.
    // Do not mistake an orphaned DLL, module manifest or retained cache for consent.
    internal bool ShouldRefreshInstalledModule => MayUseUserCache && DistributionModuleSha256 is not null &&
        DistributionCachePath is not null &&
        IsExplicitlyInstalled;
    internal bool IsExplicitlyInstalled => IsInstalled && !IsLinked(path);

    private static string? NormalizeModuleSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit) ? value : null;

    private static string? ReadDistributionModuleSha256()
    {
        // In a packaged build this inert pin is deployed with the base app by
        // Setup/delta. It does not come from the user profile nor from the feed.
        try
        {
            var pinPath = Path.Combine(AppContext.BaseDirectory, "tft-helper.sha256");
            if (IsLinked(pinPath)) return null;
            var bytes = ReadModuleFileBounded(pinPath, 65);
            if (bytes.Length != 65 || bytes[64] != (byte)'\n') return null;
            return NormalizeModuleSha256(System.Text.Encoding.ASCII.GetString(bytes, 0, 64));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    internal static byte[] ReadModuleFileBounded(string filePath, int maxBytes)
    {
        using var file = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length <= 0 || file.Length > maxBytes) throw new InvalidDataException("Invalid TFT plugin file size.");
        var result = new byte[(int)file.Length];
        file.ReadExactly(result);
        if (file.ReadByte() != -1) throw new InvalidDataException("Invalid TFT plugin trailing bytes.");
        return result;
    }

    private bool MatchesInstalledDistribution(TftPluginManifest manifest) =>
        CanLoadDistributionModule && MatchesDistributionVersion(manifest, DistributionVersion) &&
        (DistributionModuleSha256 is null ||
         string.Equals(manifest.Sha256?.Trim(), DistributionModuleSha256, StringComparison.OrdinalIgnoreCase));

    private static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return true; } // Fail closed if the token cannot be inspected.
    }

    internal static bool IsLinked(string filePath)
    {
        try { return File.GetAttributes(filePath).HasFlag(FileAttributes.ReparsePoint); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (UnauthorizedAccessException) { return true; }
        catch (IOException) { return true; }
    }

    private bool CanReadUserCache() => MayUseUserCache && !IsLinked(UserCacheRoot) && !IsLinked(CachePluginDirectory);
    internal string ReviewToolCacheRoot => Path.Combine(UserCacheRoot, "review-tool");
    internal bool CanUseReviewToolCache => MayUseUserCache && !IsLinked(UserCacheRoot) && !IsLinked(ReviewToolCacheRoot);

    private bool HasMatchingModule()
    {
        var (dll, manifest) = GetActivePluginPaths();
        return IsVerifiedPluginFile(dll, manifest, out var installed) && installed is not null &&
            MatchesInstalledDistribution(installed);
    }

    // Pending is staged atomically with the version-pinned pair. An app restart
    // must not bind a package that finished downloading just as a match began.
    private string? SelectedPendingHostRefreshPath()
    {
        if (!ShouldRefreshInstalledModule || !CanReadUserCache() || DistributionCachePath is not { } directory || IsLinked(directory)) return null;
        var marker = Path.Combine(directory, PendingHostRefreshMarker);
        if (!File.Exists(marker) && !Directory.Exists(marker) && !IsLinked(marker)) return null;
        var (dll, _) = GetActivePluginPaths();
        return string.Equals(dll, Path.Combine(directory, DefaultPluginFileName), StringComparison.OrdinalIgnoreCase) ? marker : null;
    }

    internal bool HasPendingHostRefresh => SelectedPendingHostRefreshPath() is not null;

    internal void MarkHostRefreshActivated()
    {
        try
        {
            if (SelectedPendingHostRefreshPath() is { } marker && !IsLinked(marker)) File.Delete(marker);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Called off the recording path. Return true for a verified ready module,
    // including one installed manually while this check was downloading.
    internal async Task<bool> RefreshInstalledModuleAsync(CancellationToken ct, Func<bool>? canPublish = null)
    {
        if (!ShouldRefreshInstalledModule || !CanReadUserCache() || DistributionCachePath is not { } destination)
            return false;
        try
        {
            RejectLinkedPackageFolders();
            if (HasMatchingModule()) return true;
            var consent = Volatile.Read(ref _completedInstallGeneration);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(TimeSpan.FromSeconds(12));
            var package = await DownloadPluginModuleAsync((_, _, _, _) => { }, attempt.Token);

            // No locks are held during HTTP. A manual removal wins, even if it
            // happened while the new package was waiting on the network.
            await _installGate.WaitAsync(attempt.Token);
            try
            {
                if (consent != Volatile.Read(ref _completedInstallGeneration) ||
                    !ShouldRefreshInstalledModule || !CanReadUserCache() || canPublish?.Invoke() == false) return false;
                RejectLinkedPackageFolders();
                if (HasMatchingModule()) return true;

                // Program Files is read-only under the ordinary token. Keep its
                // previous-version pair intact. Publish both verified files
                // together by renaming a staging directory on the same volume.
                Directory.CreateDirectory(CachePluginDirectory);
                if (!CanReadUserCache() || IsLinked(destination)) return false;
                var stage = Path.Combine(CachePluginDirectory, $".refresh-{Guid.NewGuid():N}");
                Directory.CreateDirectory(stage);
                try
                {
                    await File.WriteAllBytesAsync(Path.Combine(stage, DefaultPluginFileName), package.Dll, attempt.Token);
                    await File.WriteAllBytesAsync(Path.Combine(stage, ModuleManifestName), package.Manifest, attempt.Token);
                    await File.WriteAllBytesAsync(Path.Combine(stage, PendingHostRefreshMarker), [], attempt.Token);
                    attempt.Token.ThrowIfCancellationRequested();
                    if (!ShouldRefreshInstalledModule || !CanReadUserCache() || canPublish?.Invoke() == false) return false;
                    TryRemoveModuleDirectory(destination); // Only this version's invalid pair, never the older install.
                    Directory.Move(stage, destination);
                    return true;
                }
                finally { TryRemoveModuleDirectory(stage); }
            }
            finally { _installGate.Release(); }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or UnauthorizedAccessException or
            InvalidDataException or HttpRequestException or JsonException or OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Installed TFT Helper refresh deferred: {ex.Message}");
            return false;
        }
    }

    private async Task InstallPluginModuleAsync(Action<string, int, int, int> report, CancellationToken ct)
    {
        (byte[] Dll, byte[] Manifest) package;
        try { package = await DownloadPluginModuleAsync(report, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && _allowUnpinnedDebugModule && DistributionModuleSha256 is null && TryFindDevPluginDll() is { } localDll)
        {
            System.Diagnostics.Debug.WriteLine($"GitHub plugin download unavailable in dev repo, using local build: {ex.Message}");
            var dll = await File.ReadAllBytesAsync(localDll, ct);
            var localManifest = new TftPluginManifest(DistributionVersion ?? "dev", DefaultPluginFileName,
                dll.Length, Convert.ToHexString(SHA256.HashData(dll)), null);
            package = (dll, JsonSerializer.SerializeToUtf8Bytes(localManifest, OwlJsonOptions.Default));
        }

        await WriteBytesAtomicAsync(PluginDllPath, package.Dll, ct);
        await WriteBytesAtomicAsync(PluginManifestPath, package.Manifest, ct);
        TryDeleteUserCachePlugin();
        report("VerifyingModule", 18, 0, 0);
    }

    private async Task<(byte[] Dll, byte[] Manifest)> DownloadPluginModuleAsync(
        Action<string, int, int, int> report, CancellationToken ct)
    {
        if (!CanLoadDistributionModule)
            throw new InvalidDataException("The installed Owl.Rec build does not provide a valid TFT Helper checksum.");

        // Version-scoped bytes never race a newer host or pair a cached manifest with a
        // different DLL. Releases predating the archive only have the latest alias.
        if (DistributionCachePath is not null)
        {
            try { return await DownloadFromAsync(DefaultPluginBaseUrl + $"hosts/{DistributionVersion}/", report, ct); }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
        }
        return await DownloadFromAsync(DefaultPluginBaseUrl, report, ct);
    }

    private async Task<(byte[] Dll, byte[] Manifest)> DownloadFromAsync(string baseUrl,
        Action<string, int, int, int> report, CancellationToken ct)
    {
        var manifestBytes = await DownloadAsync(baseUrl + "manifest.json", MaxModuleManifestSize, null, ct);
        var manifest = JsonSerializer.Deserialize<TftPluginManifest>(manifestBytes, OwlJsonOptions.Default)
            ?? throw new InvalidDataException("Invalid TFT plugin manifest.");
        if (!MatchesInstalledDistribution(manifest))
            throw new InvalidDataException("The available TFT plugin was built for a different version of Owl.Rec.");
        if (!string.Equals(manifest.FileName, DefaultPluginFileName, StringComparison.Ordinal) ||
            manifest.Size is <= 0 or > MaxModuleSize || manifest.Sha256 is not { Length: 64 } sha ||
            !sha.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid TFT plugin module name, size or checksum.");

        // Ignore downloadUrl in the remote manifest; only the pinned first-party
        // DLL endpoint is allowed, and its bytes must match this exact manifest.
        var dll = await DownloadAsync(baseUrl + DefaultPluginFileName, (int)manifest.Size,
            ms => report("DownloadingModule", 3 + (int)(12 * ms / manifest.Size), (int)(ms / 1024),
                (int)Math.Max(1, manifest.Size / 1024)), ct);
        report("VerifyingModule", 16, 0, 0);
        if (dll.LongLength != manifest.Size ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(dll)), sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The TFT plugin module size or SHA-256 does not match its manifest.");
        return (dll, manifestBytes);
    }

    private async Task<byte[]> DownloadAsync(string url, int maxBytes, Action<long>? progress, CancellationToken ct)
    {
        using var response = await (moduleHttp ?? ModuleHttp).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long advertised && advertised > maxBytes)
            throw new InvalidDataException("The TFT plugin download exceeds its permitted size.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (await stream.ReadAsync(buffer, ct) is int read && read > 0)
        {
            if (output.Length + read > maxBytes)
                throw new InvalidDataException("The TFT plugin download exceeds its permitted size.");
            output.Write(buffer, 0, read);
            progress?.Invoke(output.Length);
        }
        return output.ToArray();
    }

    internal void RemoveCachedPluginModules() => TryDeleteUserCachePlugin();

    private void TryDeleteUserCachePlugin()
    {
        // Elevated maintenance mode never reads or writes the user-controlled cache.
        if (!CanReadUserCache() || !Directory.Exists(CachePluginDirectory)) return;
        ClearClientRestartDeferral();
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(CachePluginDirectory))
            {
                var name = Path.GetFileName(directory);
                if (Version.TryParse(name, out var version) && version.ToString() == name ||
                    name.StartsWith(".refresh-", StringComparison.Ordinal) && Guid.TryParseExact(name[9..], "N", out _))
                    TryRemoveModuleDirectory(directory);
            }
            TryRemoveModuleDirectory(CachePluginDirectory);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryRemoveModuleDirectory(string directory)
    {
        try
        {
            if (!Directory.Exists(directory) || IsLinked(directory)) return;
            File.Delete(Path.Combine(directory, DefaultPluginFileName));
            File.Delete(Path.Combine(directory, ModuleManifestName));
            File.Delete(Path.Combine(directory, PendingHostRefreshMarker));
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
