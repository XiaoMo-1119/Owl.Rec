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
    public string UpdatesDir => Path.Combine(DataRoot, "owlrec-stable-updates");
    public string TftCacheDir => Path.Combine(DataRoot, "cache", "tft");
    internal string TftAugmentPluginDir => _tftPluginDirOverride ?? Path.Combine(InstallationLayout.InstallRoot, "Plugins", "tft-augments");
    internal string TftAugmentPluginDllPath => Path.Combine(TftAugmentPluginDir, "OwlRec.Plugin.TftAugments.dll");
    internal string TftAugmentPluginManifestPath => Path.Combine(TftAugmentPluginDir, "plugin-manifest.json");
    internal string TftAugmentInstallProgressPath => Path.Combine(TftAugmentPluginDir, ".install-progress.json");
    internal string TftAugmentCatalogPath => Path.Combine(TftAugmentPluginDir, "catalog-19.1.json");
    internal string LegacyTftAugmentCatalogPath => Path.Combine(DataRoot, "tft-augments", "catalog-19.1.json");
    public string BundledFfmpegDir { get; }
    public string UserFfmpegDir => BundledFfmpegDir;
    public string WebView2DataDir => Path.Combine(DataRoot, "WebView2");
    public string DarktidePatternsPath => InstallationLayout.ResolveDarktidePatternsPath(AppContext.BaseDirectory);

    public AppPaths(string? dataRootOverride = null, string? ffmpegDirOverride = null)
        : this(dataRootOverride, ffmpegDirOverride, null) { }

    internal AppPaths(string? dataRootOverride, string? ffmpegDirOverride, string? tftPluginDirOverride)
    {
        _tftPluginDirOverride = tftPluginDirOverride;
        DataRoot = string.IsNullOrWhiteSpace(dataRootOverride)
            ? ResolveDataRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            : dataRootOverride;

        BundledFfmpegDir = string.IsNullOrWhiteSpace(ffmpegDirOverride)
            ? Path.Combine(InstallationLayout.InstallRoot, "tools", "ffmpeg")
            : ffmpegDirOverride;
    }

    // Do not copy or move a live SQLite/WebView profile. Existing installations keep their data;
    // fresh profiles use the new product name. Update staging is isolated in either case.
    internal static string ResolveDataRoot(string localAppData)
    {
        var canonical = Path.Combine(localAppData, "OwlRec");
        var interim = Path.Combine(localAppData, "RecOwl");
        // The interim release preferred its own profile when present. Keep using that same
        // library if it actually contains user data, not just an empty cache directory.
        if (File.Exists(Path.Combine(interim, "owlrec.db")) || File.Exists(Path.Combine(interim, "settings.json")))
            return interim;
        return canonical;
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
