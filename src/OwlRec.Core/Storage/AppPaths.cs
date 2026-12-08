namespace OwlRec.Core.Storage;

public sealed class AppPaths
{
    private readonly string? _tftPluginDirOverride;
    public string DataRoot { get; }
    public string DatabasePath => Path.Combine(DataRoot, "owlrec.db");
    public string SettingsPath => Path.Combine(DataRoot, "settings.json");
    public string EditorProjectsPath => Path.Combine(DataRoot, "editor_projects.json");
    public string BufferRootDir => Path.Combine(DataRoot, "buffer");
    public string ThumbnailsDir => Path.Combine(DataRoot, "thumbnails");
    public string GameIconsDir => Path.Combine(DataRoot, "game_icons");
    public string UpdatesDir => Path.Combine(DataRoot, "updates");
    public string TftCacheDir => Path.Combine(DataRoot, "cache", "tft");
    internal string TftAugmentPluginDir => _tftPluginDirOverride ?? Path.Combine(AppContext.BaseDirectory, "Plugins", "tft-augments");
    internal string TftAugmentPluginDllPath => Path.Combine(TftAugmentPluginDir, "OwlRec.Plugin.TftAugments.dll");
    internal string TftAugmentPluginManifestPath => Path.Combine(TftAugmentPluginDir, "plugin-manifest.json");
    internal string TftAugmentInstallProgressPath => Path.Combine(TftAugmentPluginDir, ".install-progress.json");
    internal string TftAugmentCatalogPath => Path.Combine(TftAugmentPluginDir, "catalog-19.1.json");
    internal string LegacyTftAugmentCatalogPath => Path.Combine(DataRoot, "tft-augments", "catalog-19.1.json");
    public string BundledFfmpegDir { get; }
    public string UserFfmpegDir => BundledFfmpegDir;
    public string WebView2DataDir => Path.Combine(DataRoot, "WebView2");
    public string DarktidePatternsPath => Path.Combine(AppContext.BaseDirectory, "Config", "darktide_patterns.json");

    public AppPaths(string? dataRootOverride = null, string? ffmpegDirOverride = null)
        : this(dataRootOverride, ffmpegDirOverride, null) { }

    internal AppPaths(string? dataRootOverride, string? ffmpegDirOverride, string? tftPluginDirOverride)
    {
        _tftPluginDirOverride = tftPluginDirOverride;
        DataRoot = string.IsNullOrWhiteSpace(dataRootOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OwlRec")
            : dataRootOverride;

        BundledFfmpegDir = string.IsNullOrWhiteSpace(ffmpegDirOverride)
            ? Path.Combine(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), "tools", "ffmpeg")
            : ffmpegDirOverride;
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(BufferRootDir);
        Directory.CreateDirectory(ThumbnailsDir);
        Directory.CreateDirectory(GameIconsDir);
        Directory.CreateDirectory(UpdatesDir);
    }
}
