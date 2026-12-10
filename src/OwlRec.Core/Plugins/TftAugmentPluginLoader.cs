using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

internal sealed class TftAugmentPluginLoader
{
    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        public PluginLoadContext() : base(isCollectible: true) { }
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }

    private readonly object _gate = new();
    private PluginLoadContext? _context;
    private ITftAugmentAnalyzer? _analyzer;
    private (string Path, DateTime LastWriteUtc, long Length, string ManifestPath, DateTime ManifestUtc, long ManifestLength)? _loadedKey;
    private string? _loadedVersion;
    private string? _loadedSha256;
    private string? _signedReplacementUiSha;
    private bool _loadedPackageUsable;
    private (string TrustedPath, string AppVersion)? _presentationKey;
    private TftOptionalUiPackage? _presentation;

    public ITftAugmentAnalyzer? TryLoad(string dllPath, string? manifestPath = null) => TryLoad(dllPath, manifestPath, null);

    // Presence of any package, such as the older Program Files fallback, does not
    // prove that the particular package this lifetime verified is still installed.
    internal bool HasCurrentLoadedPackage()
    {
        lock (_gate) return LoadedPackageMatchesSnapshot();
    }

    // Recording/analysis availability readers use the last bounded verification,
    // not a filesystem read on every event, frame or WebView asset request.
    internal bool LoadedPackageUsable => Volatile.Read(ref _loadedPackageUsable);

    internal void InvalidateLoadedPackage()
    {
        lock (_gate) Volatile.Write(ref _loadedPackageUsable, false);
    }

    internal ITftAugmentAnalyzer? TryGetVerifiedLoadedAnalyzer(string? requiredVersion)
    {
        lock (_gate)
        {
            if (!LoadedPackageMatchesSnapshot() || !VersionMatches(_loadedVersion, requiredVersion) || _loadedKey is not { } key)
                return null;
            try
            {
                var bytes = TftAugmentCatalog.ReadModuleFileBounded(key.Path, TftAugmentCatalog.MaxModuleSize);
                var sha = Convert.ToHexString(SHA256.HashData(bytes));
                if (ShaMatches(sha, _loadedSha256) && VerifyManifest(bytes, key.ManifestPath, Path.GetFileName(key.Path), sha, out var version) &&
                    VersionMatches(version, _loadedVersion) && LoadedPackageMatchesSnapshot()) return _analyzer;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { Debug.WriteLine($"The active TFT Helper package could not be verified: {ex.Message}"); }
            Volatile.Write(ref _loadedPackageUsable, false);
            return null;
        }
    }

    private bool LoadedPackageMatchesSnapshot()
    {
        if (!_loadedPackageUsable || _analyzer is null || _loadedKey is not { } key) return false;
        try
        {
            var dll = new FileInfo(key.Path);
            var manifest = new FileInfo(key.ManifestPath);
            if (dll.Exists && manifest.Exists && dll.Length == key.Length && manifest.Length == key.ManifestLength &&
                dll.LastWriteTimeUtc == key.LastWriteUtc && manifest.LastWriteTimeUtc == key.ManifestUtc &&
                !dll.Attributes.HasFlag(FileAttributes.ReparsePoint) && !manifest.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                !TftAugmentCatalog.IsLinked(Path.GetDirectoryName(key.Path)!)) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Debug.WriteLine($"The active TFT Helper files are no longer accessible: {ex.Message}"); }
        Volatile.Write(ref _loadedPackageUsable, false);
        return false;
    }

    internal ITftAugmentAnalyzer? TryLoad(string dllPath, string? manifestPath, string? requiredVersion, string? requiredSha256 = null,
        string? signedReplacementUiSha = null)
    {
        if (signedReplacementUiSha is not null && requiredSha256 is null) return null;
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath) ||
            string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            var dir = Path.GetDirectoryName(dllPath);
            if (!string.IsNullOrEmpty(dir) &&
                Directory.Exists(dir) &&
                File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            {
                return null;
            }
            if (File.GetAttributes(dllPath).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(manifestPath).HasFlag(FileAttributes.ReparsePoint))
            {
                return null;
            }

            var info = new FileInfo(dllPath);
            var manifestInfo = new FileInfo(manifestPath);
            var key = (info.FullName, info.LastWriteTimeUtc, info.Length,
                manifestInfo.FullName, manifestInfo.LastWriteTimeUtc, manifestInfo.Length);

            lock (_gate)
            {
                if (_loadedPackageUsable && _analyzer is not null && _loadedKey == key)
                {
                    return VersionMatches(_loadedVersion, requiredVersion) &&
                        ShaMatches(_loadedSha256, requiredSha256) &&
                        string.Equals(_signedReplacementUiSha, signedReplacementUiSha, StringComparison.OrdinalIgnoreCase) ? _analyzer : null;
                }

                var bytes = TftAugmentCatalog.ReadModuleFileBounded(dllPath, TftAugmentCatalog.MaxModuleSize);
                var actualSha = Convert.ToHexString(SHA256.HashData(bytes));
                if (!ShaMatches(actualSha, requiredSha256) ||
                    !VerifyManifest(bytes, manifestPath, info.Name, actualSha, out var manifestVersion) ||
                    !VersionMatches(manifestVersion, requiredVersion))
                {
                    return null;
                }

                var context = new PluginLoadContext();
                using var ms = new MemoryStream(bytes, writable: false);
                var asm = context.LoadFromStream(ms);

                var analyzerType = asm.GetExportedTypes()
                    .FirstOrDefault(t => !t.IsAbstract && !t.IsInterface && typeof(ITftAugmentAnalyzer).IsAssignableFrom(t));
                if (analyzerType is null || Activator.CreateInstance(analyzerType) is not ITftAugmentAnalyzer instance)
                {
                    context.Unload();
                    return null;
                }

                UnloadLocked();
                _context = context;
                _analyzer = instance;
                _loadedKey = key;
                _loadedVersion = manifestVersion;
                _loadedSha256 = actualSha;
                _signedReplacementUiSha = signedReplacementUiSha;
                Volatile.Write(ref _loadedPackageUsable, true);
                return instance;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load TFT augment plugin: {ex}");
            return null;
        }
    }

    internal static ITftLiveGameIntegration? TryCreateLiveIntegration(ITftAugmentAnalyzer? analyzer)
    {
        if (analyzer is null) return null;
        try
        {
            // Legacy analyzers lack this optional capability. Keep the original
            // analyzer interface and shared Core assembly type identity unchanged.
            return FindLiveFactory(analyzer)?.Invoke(analyzer, null) as ITftLiveGameIntegration;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to create TFT live integration: {ex}");
            return null;
        }
    }

    internal static bool SupportsLiveIntegration(ITftAugmentAnalyzer analyzer) => FindLiveFactory(analyzer) is not null;

    internal static ITftPluginCompAnalysis? TryCreateCompAnalysis(ITftAugmentAnalyzer analyzer)
        => TryCreateOptionalCapability<ITftPluginCompAnalysis>(analyzer, "CreateCompositionAnalysis");

    internal static ITftCaptureExtras? TryCreateCaptureExtras(ITftAugmentAnalyzer analyzer)
        => TryCreateOptionalCapability<ITftCaptureExtras>(analyzer, "CreateCaptureExtras");

    private static T? TryCreateOptionalCapability<T>(ITftAugmentAnalyzer analyzer, string factoryName) where T : class
    {
        try
        {
            var factory = analyzer.GetType().GetMethod(factoryName, Type.EmptyTypes);
            return factory is { IsStatic: false } && factory.ReturnType == typeof(object)
                ? factory.Invoke(analyzer, null) as T : null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to create optional TFT capability {factoryName}: {ex}");
            return null;
        }
    }

    private static MethodInfo? FindLiveFactory(ITftAugmentAnalyzer analyzer) =>
        analyzer.GetType().GetMethod("CreateLiveGameIntegration", Type.EmptyTypes) is { IsStatic: false } factory &&
        factory.ReturnType == typeof(IGameIntegration) ? factory : null;

    public void Unload()
    {
        lock (_gate)
        {
            UnloadLocked();
        }
    }

    // Use the verified, active instance; desktop discovery must never cause a new plugin load.
    internal Assembly? GetLoadedAnalyzerAssembly()
    {
        lock (_gate) return _analyzer?.GetType().Assembly;
    }

    internal TftOptionalUiAsset? GetLoadedUiAsset(string path, string appVersion, string trustedDescriptorPath)
    {
        if (!TftOptionalUiPackage.IsAssetPath(path)) return null;
        return GetLoadedUiPackage(appVersion, trustedDescriptorPath)?.Find(path);
    }

    internal TftOptionalUiPackage? GetLoadedUiPackage(string appVersion, string trustedDescriptorPath)
    {
        if (string.IsNullOrWhiteSpace(appVersion)) return null;
        lock (_gate)
        {
            if (_analyzer is null || !VersionMatches(_loadedVersion, appVersion)) return null;
            var key = (trustedDescriptorPath, appVersion);
            if (_presentationKey != key)
            {
                _presentation = null;
                _presentationKey = key;
                try { _presentation = TftOptionalUiPackage.Read(trustedDescriptorPath, _analyzer.GetType().Assembly, appVersion, _signedReplacementUiSha); }
                catch (Exception ex) { Debug.WriteLine($"Optional TFT UI could not be verified: {ex.Message}"); }
            }
            return _presentation;
        }
    }

    private void UnloadLocked()
    {
        _analyzer = null;
        _loadedKey = null;
        _loadedVersion = null;
        _loadedSha256 = null;
        _signedReplacementUiSha = null;
        Volatile.Write(ref _loadedPackageUsable, false);
        _presentationKey = null;
        _presentation = null;
        if (_context is { } ctx)
        {
            _context = null;
            try { ctx.Unload(); } catch { }
        }
    }

    private static bool VersionMatches(string? manifestVersion, string? requiredVersion) => requiredVersion is null ||
        string.Equals(manifestVersion?.Trim().TrimStart('v', 'V'), requiredVersion.Trim().TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);

    private static bool ShaMatches(string? actual, string? expected) => expected is null ||
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private static bool VerifyManifest(byte[] dllBytes, string manifestPath, string fileName, string actualSha, out string? version)
    {
        version = null;
        try
        {
            var manifest = JsonSerializer.Deserialize<TftPluginManifest>(
                TftAugmentCatalog.ReadModuleFileBounded(manifestPath, TftAugmentCatalog.MaxModuleManifestSize),
                OwlJsonOptions.Default);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Sha256) ||
                dllBytes.LongLength == 0 || dllBytes.LongLength != manifest.Size ||
                !string.Equals(manifest.FileName, fileName, StringComparison.OrdinalIgnoreCase)) return false;

            version = manifest.Version;
            return ShaMatches(actualSha, manifest.Sha256.Trim());
        }
        catch
        {
            return false;
        }
    }
}
