using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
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
    private (string Path, DateTime LastWriteUtc, long Length)? _loadedKey;

    public ITftAugmentAnalyzer? TryLoad(string dllPath, string? manifestPath = null)
    {
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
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
            if (File.GetAttributes(dllPath).HasFlag(FileAttributes.ReparsePoint))
            {
                return null;
            }

            var info = new FileInfo(dllPath);
            var key = (info.FullName, info.LastWriteTimeUtc, info.Length);

            lock (_gate)
            {
                if (_analyzer is not null && _loadedKey == key)
                {
                    return _analyzer;
                }

                UnloadLocked();

                var bytes = File.ReadAllBytes(dllPath);
                if (!VerifyManifestIfPresent(bytes, manifestPath))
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

                _context = context;
                _analyzer = instance;
                _loadedKey = key;
                return instance;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load TFT augment plugin: {ex}");
            return null;
        }
    }

    public void Unload()
    {
        lock (_gate)
        {
            UnloadLocked();
        }
    }

    private void UnloadLocked()
    {
        _analyzer = null;
        _loadedKey = null;
        if (_context is { } ctx)
        {
            _context = null;
            try { ctx.Unload(); } catch { }
        }
    }

    private static bool VerifyManifestIfPresent(byte[] dllBytes, string? manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        {
            return true;
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<TftPluginManifest>(
                File.ReadAllText(manifestPath),
                OwlJsonOptions.Default);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Sha256))
            {
                return true;
            }

            var actualHash = Convert.ToHexString(SHA256.HashData(dllBytes));
            return string.Equals(actualHash, manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
