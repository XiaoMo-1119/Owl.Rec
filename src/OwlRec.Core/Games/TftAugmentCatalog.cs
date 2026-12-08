using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed class TftAugmentCatalog(string path, string? legacyPath = null, string? userCacheDir = null)
{
    private const string FallbackDataDragonBuild = "16.23.1";
    private const string DefaultPluginManifestUrl = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/updates/plugins/tft-augments/manifest.json";
    private const string DefaultPluginBaseUrl = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/updates/plugins/tft-augments/";
    private const RegexOptions CatOpts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };
    private static readonly string[] ChokoMkpDataUrls =
    [
        "https://chokomkp.com/data/s19/site-data.json",
        "https://chokomkp.com/data/site-data.json"
    ];
    private static readonly TimeSpan CompsCacheTtl = TimeSpan.FromHours(24);
    private static readonly Dictionary<string, string> KnownTraitApiAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["glitterbomb"] = "hyperpop",
        ["demonvision"] = "rock",
        ["heavenscale"] = "gufeng",
        ["illbeats"] = "illbeats",
        ["encore"] = "encore",
        ["ionicspark"] = "ionicspark"
    };
    private static readonly string[] Locales = ["zh_TW", "zh_CN", "en_US"];
    private static readonly Regex ValidImageFileRegex = new(@"^[A-Za-z0-9._+\-]+\.png$", RegexOptions.CultureInvariant);

    private static readonly Regex EmblemIdRegex = new(
        @"Circlet|Crown|Crest|Emblem|Spatula|FryingPan|WanderingTrainer|BranchingOut|TraitTracker|TomeOfTraits|Flexible|PrismaticTour",
        CatOpts);
    private static readonly Regex ExclusionClauseRegex = new(
        @"（[^）]*(?:除外|無法|不能|不含|不包括)[^）]*）|\([^)]*(?:excluding|except|cannot|does not)[^)]*\)|(?:不含|不包括|除了)[^。；，,.]*|\b(?:excluding|except)\b[^.;,]*",
        CatOpts);
    private static readonly Regex EmblemTextRegex = new(
        @"徽章|紋章|纹章|鍋鏟|锅铲|平底鍋|平底锅|特性之書|纹章之书|轉職|转职|\b(?:Emblem|Spatula|Frying Pan|Tome of Traits)\b",
        CatOpts);
    private static readonly Regex EconIdRegex = new(
        @"Econ|Gold|Reroll|Ticket|Invest|Loan|Mind|Level|XP|Interest|Birthday|Spoils|Rich|Hedge|Trade|Shopping|Patient|Money|Coin|Bank|Capital|CalculatedLoss|Payday|Cluttered|ClearMind|Upward|Fast|Hustler|AFK|Metabolic|TinyTitans|Tactician|Duplicator",
        CatOpts);
    private static readonly Regex EconStrongRegex = new(
        @"利息|經驗值|经验值|免費.{0,4}(?:刷新|重抽)|免费.{0,4}(?:刷新|重抽)|商店刷新|商店重抽|每次升級|每次升级|購買經驗|购买经验|等級上限|等级上限|最大等級|最大等级|重抽次數|重抽機會|重抽机会|每回合.{0,8}(?:金錢|金幣|金币)|\b(?:interest|free shop refresh|reroll|buy XP|max level)\b",
        CatOpts);
    private static readonly Regex EconMediumRegex = new(
        @"金錢|金幣|金币|\b(?:gold|XP|experience)\b",
        CatOpts);
    private static readonly Regex EconLightRegex = new(
        @"重抽|刷新|\brefresh\b",
        CatOpts);
    private static readonly Regex ItemIdRegex = new(
        @"Item|Smith|Anvil|Artifact|Radiant|Pandora|Gloves|Thieves|Shimmers|Forge|Component|GrabBag|Buried|Support|Remover|Reforger|Relic|Equip|ArmorStand|Belt|Sword|Bow|Rod|Vest|Cloak|Tear|SalvageBin|Scrap|BigGrabBag|ComponentBuffet|ItemGrabBag|PortableForge|LivingForge|RadiantRelics|BuriedTreasures",
        CatOpts);
    private static readonly Regex ItemStrongRegex = new(
        @"組件|组件|鐵砧|铁砧|神器|聖光|圣光|完整道具|成裝|成装|推薦道具|推荐装备|幸運道具寶箱|幸运装备宝箱|輔助道具|辅助装|竊賊手套|窃贼手套|重鑄器|重铸器|磁性卸除器|拆卸器|坦克道具|物理道具|魔攻道具|拆解|散裝|散件|隨機道具|隨機裝備|\b(?:component|anvil|artifact|radiant|support item|completed item|thief's gloves|reforger|magnetic remover|lucky item chest|recommended item|random item)\b",
        CatOpts);
    private static readonly Regex ItemMediumRegex = new(
        @"獲得\s*\d+\s*(?:件|個|把|副|頂|條|滴).{0,8}(?:道具|裝備|装备|手套|之劍|之刃|魔棒|神盔|腰帶|背心|斗篷|之淚)",
        CatOpts);

    private readonly SemaphoreSlim _installGate = new(1, 1);
    private readonly SemaphoreSlim _iconGate = new(12, 12);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _missingIcons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan MissingIconTtl = TimeSpan.FromMinutes(10);
    private string? _resolvedBuild;
    private string PluginDirectory => Path.GetDirectoryName(path)!;
    private string IconsDirectory => Path.Combine(PluginDirectory, "icons");
    private string ChampionIconsDirectory => Path.Combine(PluginDirectory, "champ-icons");
    private string UserCacheRoot => !string.IsNullOrWhiteSpace(userCacheDir)
        ? userCacheDir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OwlRec", "cache", "tft");
    private string CacheIconsDirectory => Path.Combine(UserCacheRoot, "icons");
    private string CacheChampionIconsDirectory => Path.Combine(UserCacheRoot, "champ-icons");
    private string CacheTraitIconsDirectory => Path.Combine(UserCacheRoot, "trait-icons");
    private string CachePluginDirectory => Path.Combine(UserCacheRoot, "plugin");
    private string CacheChampionsPath => Path.Combine(UserCacheRoot, "champions-v3.json");
    private string CacheTraitsPath => Path.Combine(UserCacheRoot, "traits-v3.json");
    private string CacheCompsPath => Path.Combine(UserCacheRoot, "comps-v1.json");
    private Dictionary<string, string>? _championIconUrlMap;
    private Dictionary<string, string>? _traitIconUrlMap;
    private ChokoSiteBundle? _chokoBundleCache;
    private DateTimeOffset _chokoBundleFetchedUtc;

    public string PluginDllPath => Path.Combine(PluginDirectory, "OwlRec.Plugin.TftAugments.dll");
    public string PluginManifestPath => Path.Combine(PluginDirectory, "plugin-manifest.json");
    public string CachePluginDllPath => Path.Combine(CachePluginDirectory, "OwlRec.Plugin.TftAugments.dll");
    public string CachePluginManifestPath => Path.Combine(CachePluginDirectory, "plugin-manifest.json");
    public string ChampionsPath => Path.Combine(PluginDirectory, "champions-19.1.json");
    public string ProgressFilePath => Path.Combine(PluginDirectory, ".install-progress.json");
    public string IconsDirectoryPath => IconsDirectory;

    internal sealed record Card(
        string Id,
        string Name,
        string? Description,
        string Locale,
        string? ImageFile = null,
        string? Category = null);

    public bool IsInstalled => File.Exists(path);
    public bool IsPluginModuleInstalled => File.Exists(PluginDllPath) || File.Exists(CachePluginDllPath);
    public bool IsFullyInstalled => IsInstalled && IsPluginModuleInstalled;

    public (string DllPath, string ManifestPath) GetActivePluginPaths()
    {
        var hasInstallDll = File.Exists(PluginDllPath);
        var hasCacheDll = IsVerifiedPluginFile(CachePluginDllPath, CachePluginManifestPath, out var cacheManifest);

        if (hasCacheDll)
        {
            if (!hasInstallDll)
            {
                return (CachePluginDllPath, CachePluginManifestPath);
            }

            var installManifest = TryReadManifest(PluginManifestPath);
            if (IsCachePluginPreferred(cacheManifest, installManifest, CachePluginDllPath, PluginDllPath))
            {
                return (CachePluginDllPath, CachePluginManifestPath);
            }
        }

        return (PluginDllPath, PluginManifestPath);
    }

    private static bool IsCachePluginPreferred(
        TftPluginManifest? cacheManifest,
        TftPluginManifest? installManifest,
        string cacheDllPath,
        string installDllPath)
    {
        if (TryParsePluginVersion(cacheManifest?.Version, out var cacheVer) &&
            TryParsePluginVersion(installManifest?.Version, out var installVer))
        {
            if (cacheVer > installVer) return true;
            if (cacheVer < installVer) return false;
        }

        return File.GetLastWriteTimeUtc(cacheDllPath) >= File.GetLastWriteTimeUtc(installDllPath);
    }

    private static bool TryParsePluginVersion(string? raw, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim().TrimStart('v', 'V');
        return Version.TryParse(trimmed, out var parsed) && parsed is not null && (version = parsed) is not null;
    }

    private static TftPluginManifest? TryReadManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath)) return null;
        try
        {
            return JsonSerializer.Deserialize<TftPluginManifest>(
                File.ReadAllText(manifestPath),
                OwlJsonOptions.Default);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsVerifiedPluginFile(string dllPath, string manifestPath, out TftPluginManifest? manifest)
    {
        manifest = null;
        if (!File.Exists(dllPath) || !File.Exists(manifestPath)) return false;
        try
        {
            var dir = Path.GetDirectoryName(dllPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) &&
                File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }
            if (File.GetAttributes(dllPath).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(manifestPath).HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }

            manifest = TryReadManifest(manifestPath);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Sha256))
            {
                return false;
            }

            var bytes = File.ReadAllBytes(dllPath);
            if (bytes.Length == 0) return false;
            var actualSha = Convert.ToHexString(SHA256.HashData(bytes));
            return string.Equals(actualSha, manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            manifest = null;
            return false;
        }
    }

    internal static string ClassifyCategory(string id, string name, string? description)
    {
        var combined = string.IsNullOrWhiteSpace(description) ? name : $"{name} {description}";
        var scrubbedDesc = string.IsNullOrWhiteSpace(description)
            ? string.Empty
            : ExclusionClauseRegex.Replace(description, " ");
        var emblemCheckText = string.IsNullOrWhiteSpace(scrubbedDesc) ? name : $"{name} {scrubbedDesc}";
        if ((!string.IsNullOrEmpty(id) && EmblemIdRegex.IsMatch(id)) ||
            (!string.IsNullOrEmpty(emblemCheckText) && EmblemTextRegex.IsMatch(emblemCheckText)))
        {
            return "emblem";
        }

        var econScore = 0;
        var itemScore = 0;

        if (!string.IsNullOrEmpty(id))
        {
            if (EconIdRegex.IsMatch(id)) econScore += 3;
            if (ItemIdRegex.IsMatch(id)) itemScore += 3;
        }

        if (!string.IsNullOrEmpty(combined))
        {
            if (EconStrongRegex.IsMatch(combined)) econScore += 3;
            if (EconMediumRegex.IsMatch(combined)) econScore += 2;
            if (EconLightRegex.IsMatch(combined)) econScore += 1;

            if (ItemStrongRegex.IsMatch(combined)) itemScore += 3;
            if (ItemMediumRegex.IsMatch(combined)) itemScore += 2;
        }

        if (econScore >= 2 && econScore >= itemScore) return "economy";
        if (itemScore >= 2) return "item";
        return "combat";
    }

    public async Task InstallAsync(
        IProgress<TftPluginInstallProgress>? progress = null,
        bool writeProgressFile = false,
        CancellationToken ct = default)
    {
        void Report(string phase, int percent, int completed = 0, int total = 0)
        {
            var snap = new TftPluginInstallProgress(phase, Math.Clamp(percent, 0, 100), completed, total);
            progress?.Report(snap);
            if (writeProgressFile)
            {
                WriteProgressFileSafe(ProgressFilePath, snap);
            }
        }

        await _installGate.WaitAsync(ct);
        try
        {
            RejectLinkedPackageFolders();
            MigrateLegacyCatalog();
            if (IsFullyInstalled)
            {
                Report("Done", 100);
                return;
            }
            Directory.CreateDirectory(PluginDirectory);

            if (!IsPluginModuleInstalled)
            {
                Report("DownloadingModule", 3);
                await InstallPluginModuleAsync(Report, ct, allowUserCacheFallback: false);
            }

            Card[] cards;
            if (IsInstalled)
            {
                cards = await LoadAsync(ct);
                Report("DownloadingCatalog", 30, Locales.Length, Locales.Length);
            }
            else
            {
                Report("DownloadingCatalog", 20, 0, Locales.Length);
                cards = await DownloadAllLocalesAsync(ct);
                Report("DownloadingCatalog", 30, Locales.Length, Locales.Length);
            }

            await InstallIconsAsync(cards, Report, ct);
            Report("DownloadingCatalog", 96, Locales.Length, Locales.Length);
            try
            {
                var champions = await DownloadAllChampionsAsync(ct);
                if (champions.Length > 0)
                {
                    await SaveChampionsAtomicAsync(champions, ct);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to download TFT champion catalog: {ex.Message}");
            }
            Report("DownloadingCatalog", 98, Locales.Length, Locales.Length);
            await SaveCatalogAtomicAsync(cards, ct);
            Report("Done", 100);
        }
        finally
        {
            if (writeProgressFile)
            {
                try { if (File.Exists(ProgressFilePath)) File.Delete(ProgressFilePath); } catch { }
            }
            _installGate.Release();
        }
    }

    private async Task InstallPluginModuleAsync(
        Action<string, int, int, int> report,
        CancellationToken ct,
        bool allowUserCacheFallback = false)
    {
        try
        {
            var manifestJson = await Http.GetStringAsync(DefaultPluginManifestUrl, ct);
            var manifest = JsonSerializer.Deserialize<TftPluginManifest>(manifestJson, OwlJsonOptions.Default)
                ?? throw new InvalidDataException("Invalid TFT plugin manifest.");
            var fileName = string.IsNullOrWhiteSpace(manifest.FileName)
                ? "OwlRec.Plugin.TftAugments.dll"
                : manifest.FileName.Trim();
            var downloadUrl = !string.IsNullOrWhiteSpace(manifest.DownloadUrl) &&
                              manifest.DownloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? manifest.DownloadUrl
                : $"{DefaultPluginBaseUrl}{Uri.EscapeDataString(fileName)}";

            var dllBytes = await DownloadBytesWithProgressAsync(downloadUrl, 3, 15, "DownloadingModule", report, ct);
            if (dllBytes.Length == 0) throw new InvalidDataException("Downloaded TFT plugin module is empty.");

            report("VerifyingModule", 16, 0, 0);
            if (string.IsNullOrWhiteSpace(manifest.Sha256))
            {
                throw new InvalidDataException("TFT plugin manifest missing SHA-256 checksum.");
            }
            var actual = Convert.ToHexString(SHA256.HashData(dllBytes));
            if (!string.Equals(actual, manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("TFT plugin module SHA-256 verification failed.");
            }

            await WritePluginModuleFilesAsync(dllBytes, manifestJson, allowUserCacheFallback, ct);
            report("VerifyingModule", 18, 0, 0);
            return;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && TryFindDevPluginDll() is { } localDll)
        {
            System.Diagnostics.Debug.WriteLine($"GitHub plugin download unavailable in dev repo, using local build: {ex.Message}");
            var dllBytes = await File.ReadAllBytesAsync(localDll, ct);
            var sha = Convert.ToHexString(SHA256.HashData(dllBytes));
            var localManifest = new TftPluginManifest("dev", "OwlRec.Plugin.TftAugments.dll", dllBytes.Length, sha, null);
            report("VerifyingModule", 16, 0, 0);
            await WritePluginModuleFilesAsync(
                dllBytes,
                JsonSerializer.Serialize(localManifest, OwlJsonOptions.Default),
                allowUserCacheFallback,
                ct);
            report("VerifyingModule", 18, 0, 0);
        }
    }

    private async Task WritePluginModuleFilesAsync(
        byte[] dllBytes,
        string manifestJson,
        bool allowUserCacheFallback,
        CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(PluginDirectory);
            await WriteBytesAtomicAsync(PluginDllPath, dllBytes, ct);
            await WriteTextAtomicAsync(PluginManifestPath, manifestJson, ct);
            // Clear any older user-cache override once the primary install dir is up-to-date
            TryDeleteUserCachePlugin();
            return;
        }
        catch (Exception ex) when (allowUserCacheFallback && ex is UnauthorizedAccessException or IOException)
        {
            System.Diagnostics.Debug.WriteLine($"Plugin install dir read-only, writing verified update to user cache: {ex.Message}");
        }

        Directory.CreateDirectory(CachePluginDirectory);
        if (File.GetAttributes(CachePluginDirectory).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("The TFT plugin cache directory is a reparse point.");
        }
        await WriteBytesAtomicAsync(CachePluginDllPath, dllBytes, ct);
        await WriteTextAtomicAsync(CachePluginManifestPath, manifestJson, ct);
    }

    private void TryDeleteUserCachePlugin()
    {
        try
        {
            if (Directory.Exists(CachePluginDirectory) &&
                !File.GetAttributes(CachePluginDirectory).HasFlag(FileAttributes.ReparsePoint))
            {
                if (File.Exists(CachePluginDllPath)) File.Delete(CachePluginDllPath);
                if (File.Exists(CachePluginManifestPath)) File.Delete(CachePluginManifestPath);
                if (!Directory.EnumerateFileSystemEntries(CachePluginDirectory).Any())
                {
                    Directory.Delete(CachePluginDirectory);
                }
            }
        }
        catch { }
    }

    private static async Task<byte[]> DownloadBytesWithProgressAsync(
        string url,
        int startPct,
        int endPct,
        string phase,
        Action<string, int, int, int> report,
        CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var totalBytes = response.Content.Headers.ContentLength ?? 0;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var ms = totalBytes > 0 && totalBytes < 64 * 1024 * 1024
            ? new MemoryStream((int)totalBytes)
            : new MemoryStream();
        var buffer = new byte[32 * 1024];
        long readTotal = 0;
        var lastPct = startPct;
        while (true)
        {
            var n = await stream.ReadAsync(buffer, ct);
            if (n <= 0) break;
            ms.Write(buffer, 0, n);
            readTotal += n;
            if (totalBytes > 0)
            {
                var pct = startPct + (int)Math.Round((endPct - startPct) * Math.Clamp((double)readTotal / totalBytes, 0, 1));
                if (pct > lastPct)
                {
                    lastPct = pct;
                    report(phase, pct, (int)(readTotal / 1024), (int)Math.Max(1, totalBytes / 1024));
                }
            }
        }
        return ms.ToArray();
    }

    private static string? TryFindDevPluginDll()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "OwlRec.sln"))) continue;
            string[] candidates =
            [
                Path.Combine(dir.FullName, "src", "OwlRec.Plugin.TftAugments", "bin", "Release", "net8.0-windows10.0.22621.0", "OwlRec.Plugin.TftAugments.dll"),
                Path.Combine(dir.FullName, "src", "OwlRec.Plugin.TftAugments", "bin", "Debug", "net8.0-windows10.0.22621.0", "OwlRec.Plugin.TftAugments.dll")
            ];
            return candidates.FirstOrDefault(File.Exists);
        }
        return null;
    }

    private static void WriteProgressFileSafe(string filePath, TftPluginInstallProgress snap)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var tmp = filePath + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap, OwlJsonOptions.Default));
            File.Move(tmp, filePath, overwrite: true);
        }
        catch { }
    }

    private async Task InstallIconsAsync(
        IEnumerable<Card> cards,
        Action<string, int, int, int> report,
        CancellationToken ct)
    {
        var images = cards.Select(card => card.ImageFile).OfType<string>()
            .Where(ValidIconName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Directory.CreateDirectory(IconsDirectory);
        var build = await ResolveBuildAsync(ct);
        var total = images.Length;
        if (total == 0)
        {
            report("DownloadingIcons", 97, 0, 0);
            return;
        }

        var completed = 0;
        var lastReportedPct = 30;
        report("DownloadingIcons", 30, 0, total);
        await Parallel.ForEachAsync(images, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (image, token) =>
            {
                var destination = Path.Combine(IconsDirectory, image);
                try
                {
                    if (!File.Exists(destination))
                    {
                        var url = $"https://ddragon.leagueoflegends.com/cdn/{build}/img/tft-augment/{Uri.EscapeDataString(image)}";
                        var data = await Http.GetByteArrayAsync(url, token);
                        if (data.Length > 0) await WriteBytesAtomicAsync(destination, data, token);
                    }
                }
                catch (HttpRequestException ex) { System.Diagnostics.Debug.WriteLine(ex); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                finally
                {
                    var done = Interlocked.Increment(ref completed);
                    var pct = 30 + (int)Math.Round(66.0 * done / total);
                    if (done == total || done % 5 == 0 || pct > lastReportedPct + 1)
                    {
                        Interlocked.Exchange(ref lastReportedPct, pct);
                        report("DownloadingIcons", pct, done, total);
                    }
                }
            });
    }

    private void RejectLinkedPackageFolders()
    {
        var plugin = Path.GetDirectoryName(path)!;
        foreach (var dir in new[] { Path.GetDirectoryName(plugin)!, plugin, IconsDirectory, ChampionIconsDirectory })
        {
            if (Directory.Exists(dir) && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("The TFT plugin directory contains a reparse point.");
        }
    }

    private static bool ValidIconName(string name) =>
        !name.Contains("..", StringComparison.Ordinal) && ValidImageFileRegex.IsMatch(name);

    public async Task RemoveAsync()
    {
        await _installGate.WaitAsync();
        try
        {
            RejectLinkedPackageFolders();
            RemovePackageFiles(path);
            if (legacyPath is not null && legacyPath != path) RemovePackageFiles(legacyPath);
            TryDeleteUserCachePlugin();
        }
        finally
        {
            _installGate.Release();
        }
    }

    internal void RemoveLegacyFiles()
    {
        if (legacyPath is not null && legacyPath != path) RemovePackageFiles(legacyPath);
    }

    internal async Task MigrateAsync(CancellationToken ct)
    {
        await _installGate.WaitAsync(ct);
        try
        {
            RejectLinkedPackageFolders();
            MigrateLegacyCatalog();
        }
        finally { _installGate.Release(); }
    }

    private void MigrateLegacyCatalog()
    {
        if (IsInstalled || legacyPath is null || legacyPath == path || !File.Exists(legacyPath)) return;
        var legacyIcons = Path.Combine(Path.GetDirectoryName(legacyPath)!, "icons");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (Directory.Exists(legacyIcons) && !File.GetAttributes(legacyIcons).HasFlag(FileAttributes.ReparsePoint))
        {
            Directory.CreateDirectory(IconsDirectory);
            foreach (var source in Directory.EnumerateFiles(legacyIcons, "*.png"))
            {
                var name = Path.GetFileName(source);
                var destination = Path.Combine(IconsDirectory, name);
                if (ValidImageFileRegex.IsMatch(name) && !File.Exists(destination)) File.Copy(source, destination);
            }
        }
        var stagingPath = path + ".download";
        try
        {
            File.Copy(legacyPath, stagingPath, overwrite: true);
            File.Move(stagingPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(stagingPath);
        }
        RemovePackageFiles(legacyPath);
    }

    private static void RemovePackageFiles(string catalogPath)
    {
        var directory = Path.GetDirectoryName(catalogPath)!;
        if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) return;
        File.Delete(catalogPath);
        File.Delete(catalogPath + ".download");
        var dllPath = Path.Combine(directory, "OwlRec.Plugin.TftAugments.dll");
        var manifestPath = Path.Combine(directory, "plugin-manifest.json");
        var championsPath = Path.Combine(directory, "champions-19.1.json");
        var progressPath = Path.Combine(directory, ".install-progress.json");
        try { if (File.Exists(dllPath)) File.Delete(dllPath); } catch { }
        try { if (File.Exists(manifestPath)) File.Delete(manifestPath); } catch { }
        try { if (File.Exists(championsPath)) File.Delete(championsPath); } catch { }
        try { if (File.Exists(progressPath)) File.Delete(progressPath); } catch { }
        foreach (var leftover in Directory.EnumerateFiles(directory, "*.download"))
        {
            try { File.Delete(leftover); } catch { }
        }
        foreach (var leftover in Directory.EnumerateFiles(directory, "*.tmp"))
        {
            try { File.Delete(leftover); } catch { }
        }
        var icons = Path.Combine(directory, "icons");
        if (Directory.Exists(icons) && !File.GetAttributes(icons).HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var icon in Directory.EnumerateFiles(icons))
            {
                var name = Path.GetFileName(icon);
                if (ValidImageFileRegex.IsMatch(name) || name.EndsWith(".download", StringComparison.Ordinal))
                    File.Delete(icon);
            }
            if (!Directory.EnumerateFileSystemEntries(icons).Any()) Directory.Delete(icons);
        }
        var champIcons = Path.Combine(directory, "champ-icons");
        if (Directory.Exists(champIcons) && !File.GetAttributes(champIcons).HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var icon in Directory.EnumerateFiles(champIcons))
            {
                var name = Path.GetFileName(icon);
                if (ValidImageFileRegex.IsMatch(name) || name.EndsWith(".download", StringComparison.Ordinal))
                    File.Delete(icon);
            }
            if (!Directory.EnumerateFileSystemEntries(champIcons).Any()) Directory.Delete(champIcons);
        }
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }

    public async Task<Card[]> LoadAsync(CancellationToken ct)
    {
        var cards = JsonSerializer.Deserialize<Card[]>(await File.ReadAllTextAsync(path, ct), OwlJsonOptions.Default) ?? [];
        if (cards.Length > 0 && cards.All(c => string.IsNullOrWhiteSpace(c.ImageFile)))
        {
            try
            {
                await _installGate.WaitAsync(ct);
                try
                {
                    if (!IsInstalled) return [];
                    var refreshed = await DownloadAllLocalesAsync(ct);
                    if (refreshed.Length > 0)
                    {
                        await SaveCatalogAtomicAsync(refreshed, ct);
                        return refreshed;
                    }
                }
                finally
                {
                    _installGate.Release();
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        for (var i = 0; i < cards.Length; i++)
        {
            cards[i] = cards[i] with
            {
                Category = ClassifyCategory(cards[i].Id, cards[i].Name, cards[i].Description)
            };
        }
        return cards;
    }

    public async Task<TftChampionInfo[]> LoadChampionsAsync(CancellationToken ct)
    {
        if (File.Exists(CacheChampionsPath))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<TftChampionInfo[]>(
                    await File.ReadAllTextAsync(CacheChampionsPath, ct),
                    OwlJsonOptions.Default);
                if (cached is { Length: > 0 } && cached.Any(c => c.Traits is { Count: > 0 }))
                {
                    IndexChampionIconUrls(cached);
                    return cached;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        TftChampionInfo[]? baseChamps = null;
        if (File.Exists(ChampionsPath))
        {
            try
            {
                baseChamps = JsonSerializer.Deserialize<TftChampionInfo[]>(
                    await File.ReadAllTextAsync(ChampionsPath, ct),
                    OwlJsonOptions.Default);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        if (!IsInstalled && baseChamps is not { Length: > 0 }) return [];

        try
        {
            await _installGate.WaitAsync(ct);
            try
            {
                var ddChamps = baseChamps is { Length: > 0 } ? baseChamps : await DownloadAllChampionsAsync(ct);
                var choko = await TryGetChokoBundleAsync(ct);
                var merged = choko is not null && choko.Champions.Count > 0
                    ? MergeChampionsWithChoko(ddChamps, choko.Champions)
                    : ddChamps;

                if (!merged.Any(c => c.Traits is { Count: > 0 }))
                {
                    var (cdragonChamps, _) = await TryDownloadCommunityDragonAsync(ct);
                    if (cdragonChamps.Count > 0)
                    {
                        merged = MergeChampionData(merged, cdragonChamps);
                    }
                }

                if (merged.Length > 0)
                {
                    IndexChampionIconUrls(merged);
                    await TrySaveJsonToWritableAsync(null, CacheChampionsPath, merged, ct);
                }
                return merged;
            }
            finally
            {
                _installGate.Release();
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return baseChamps ?? [];
        }
    }

    public async Task<TftTraitCatalogItem[]> LoadTraitsAsync(CancellationToken ct)
    {
        if (File.Exists(CacheTraitsPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<TftTraitCatalogItem[]>(
                    await File.ReadAllTextAsync(CacheTraitsPath, ct),
                    OwlJsonOptions.Default);
                if (loaded is { Length: > 0 })
                {
                    IndexTraitIconUrls(loaded);
                    return loaded;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        if (!IsInstalled) return [];

        try
        {
            var build = await ResolveBuildAsync(ct);
            var ddTraits = await DownloadDataDragonTraitsAsync(build, ct);
            var choko = await TryGetChokoBundleAsync(ct);

            var combined = MergeTraitsWithChoko(ddTraits, choko?.Traits ?? []);

            // Supplement with CommunityDragon traits for older/revival sets if needed
            if (combined.Count == 0 || !combined.Any(t => t.Breakpoints is { Count: > 0 }))
            {
                var (_, cdTraits) = await TryDownloadCommunityDragonAsync(ct);
                if (cdTraits.Count > 0)
                {
                    var seenKeys = new HashSet<string>(
                        combined.Select(t => $"{t.Locale}:{t.ApiName}"),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var cd in cdTraits)
                    {
                        if (seenKeys.Add($"{cd.Locale}:{cd.ApiName}"))
                        {
                            combined.Add(cd);
                        }
                    }
                }
            }

            if (combined.Count > 0)
            {
                var arr = combined.ToArray();
                IndexTraitIconUrls(arr);
                await TrySaveJsonToWritableAsync(null, CacheTraitsPath, arr, ct);
                return arr;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        return [];
    }

    public async Task<TftCompCatalogEntry[]> LoadCompsAsync(CancellationToken ct)
    {
        TftCompCatalogEntry[]? staleFallback = null;
        if (File.Exists(CacheCompsPath))
        {
            try
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(CacheCompsPath);
                var loaded = JsonSerializer.Deserialize<TftCompCatalogEntry[]>(
                    await File.ReadAllTextAsync(CacheCompsPath, ct),
                    OwlJsonOptions.Default);
                if (loaded is { Length: > 0 })
                {
                    if (age < CompsCacheTtl)
                    {
                        return loaded;
                    }
                    staleFallback = loaded;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        try
        {
            var choko = await TryGetChokoBundleAsync(ct);
            if (choko is not null && choko.Comps.Count > 0)
            {
                var arr = choko.Comps.ToArray();
                await TrySaveJsonToWritableAsync(null, CacheCompsPath, arr, ct);
                return arr;
            }

            var academyComps = await TryDownloadTftAcademyCompsAsync(ct);
            if (academyComps.Count > 0)
            {
                var arr = academyComps.ToArray();
                await TrySaveJsonToWritableAsync(null, CacheCompsPath, arr, ct);
                return arr;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine($"TFT comp catalog fetch skipped: {ex.Message}");
        }

        return staleFallback ?? [];
    }

    private void IndexChampionIconUrls(IEnumerable<TftChampionInfo> champions)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in champions)
        {
            if (!string.IsNullOrWhiteSpace(c.ImageFile) && !string.IsNullOrWhiteSpace(c.IconUrl))
            {
                map[c.ImageFile] = c.IconUrl;
            }
        }
        if (map.Count > 0) _championIconUrlMap = map;
    }

    private void IndexTraitIconUrls(IEnumerable<TftTraitCatalogItem> traits)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in traits)
        {
            if (!string.IsNullOrWhiteSpace(t.IconFile) && !string.IsNullOrWhiteSpace(t.IconUrl))
            {
                map[t.IconFile] = t.IconUrl;
            }
        }
        if (map.Count > 0) _traitIconUrlMap = map;
    }

    private static async Task TrySaveJsonToWritableAsync<T>(string? primaryPath, string fallbackPath, T data, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(data, OwlJsonOptions.Default);
        if (!string.IsNullOrWhiteSpace(primaryPath))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(primaryPath)!);
                await WriteTextAtomicAsync(primaryPath, json, ct);
                return;
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fallbackPath)!);
            await WriteTextAtomicAsync(fallbackPath, json, ct);
        }
        catch { }
    }

    private static TftChampionInfo[] MergeChampionData(
        IReadOnlyList<TftChampionInfo> ddChamps,
        IReadOnlyList<TftChampionInfo> cdragonChamps)
    {
        if (cdragonChamps.Count == 0) return ddChamps.ToArray();

        var cdByLocaleAndName = new Dictionary<string, TftChampionInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in cdragonChamps)
        {
            var key = $"{c.Locale}:{Normalize(c.Name)}";
            cdByLocaleAndName[key] = c;
        }

        var result = new List<TftChampionInfo>(Math.Max(ddChamps.Count, cdragonChamps.Count));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dd in ddChamps)
        {
            var key = $"{dd.Locale}:{Normalize(dd.Name)}";
            seen.Add(key);
            if (cdByLocaleAndName.TryGetValue(key, out var cd))
            {
                result.Add(dd with
                {
                    Traits = cd.Traits ?? dd.Traits,
                    IconUrl = cd.IconUrl ?? dd.IconUrl,
                    ImageFile = !string.IsNullOrWhiteSpace(dd.ImageFile) ? dd.ImageFile : cd.ImageFile
                });
            }
            else
            {
                result.Add(dd);
            }
        }

        foreach (var cd in cdragonChamps)
        {
            var key = $"{cd.Locale}:{Normalize(cd.Name)}";
            if (seen.Add(key))
            {
                result.Add(cd);
            }
        }

        return result.ToArray();
    }

    internal sealed record ChokoTraitMeta(
        string Key,
        string En,
        string Zh,
        int[] Breakpoints,
        string? Kind);

    internal sealed record ChokoChampionMeta(
        string Key,
        string En,
        string Zh,
        int Cost,
        string[] Traits);

    internal sealed record ChokoSiteBundle(
        int SetNumber,
        List<ChokoTraitMeta> Traits,
        List<ChokoChampionMeta> Champions,
        List<TftCompCatalogEntry> Comps);

    private async Task<List<TftTraitCatalogItem>> DownloadDataDragonTraitsAsync(string build, CancellationToken ct)
    {
        var all = new List<TftTraitCatalogItem>();
        foreach (var locale in Locales)
        {
            try
            {
                var url = $"https://ddragon.leagueoflegends.com/cdn/{build}/data/{locale}/tft-trait.json";
                var json = await Http.GetStringAsync(url, ct);
                ParseDataDragonTraitsJson(json, build, locale, all);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine($"DataDragon TFT trait fetch ({locale}) skipped: {ex.Message}");
            }
        }
        return all;
    }

    internal static void ParseDataDragonTraitsJson(
        string json,
        string build,
        string locale,
        List<TftTraitCatalogItem> traitsOut)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var dataProp) || dataProp.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in dataProp.EnumerateObject())
        {
            var data = entry.Value;
            var apiName = data.TryGetProperty("id", out var idProp) ? idProp.GetString()?.Trim() : entry.Name;
            var name = data.TryGetProperty("name", out var nmProp) ? nmProp.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(apiName) || string.IsNullOrWhiteSpace(name)) continue;
            if (!seen.Add(apiName)) continue;

            string? imageFile = null;
            if (data.TryGetProperty("image", out var img) &&
                img.ValueKind == JsonValueKind.Object &&
                img.TryGetProperty("full", out var fullProp))
            {
                imageFile = fullProp.GetString()?.Trim();
            }
            imageFile = !string.IsNullOrWhiteSpace(imageFile) && ValidIconName(imageFile)
                ? imageFile
                : BuildSafeIconFileName(apiName);
            var iconUrl = $"https://ddragon.leagueoflegends.com/cdn/{build}/img/tft-trait/{Uri.EscapeDataString(imageFile)}";

            traitsOut.Add(new TftTraitCatalogItem(apiName, name, locale, imageFile, iconUrl, null, null));
        }
    }

    private async Task<ChokoSiteBundle?> TryGetChokoBundleAsync(CancellationToken ct)
    {
        if (_chokoBundleCache is not null && DateTimeOffset.UtcNow - _chokoBundleFetchedUtc < TimeSpan.FromHours(6))
        {
            return _chokoBundleCache;
        }

        ChokoSiteBundle? best = null;
        foreach (var url in ChokoMkpDataUrls)
        {
            try
            {
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(TimeSpan.FromSeconds(15));
                var json = await Http.GetStringAsync(url, reqCts.Token);
                var parsed = ParseChokoMkpSiteDataJson(json, url);
                if (parsed is not null && (best is null || parsed.SetNumber > best.SetNumber ||
                    (parsed.SetNumber == best.SetNumber && parsed.Comps.Count > best.Comps.Count)))
                {
                    best = parsed;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine($"chokomkp fetch ({url}) skipped: {ex.Message}");
            }
        }

        if (best is not null)
        {
            _chokoBundleCache = best;
            _chokoBundleFetchedUtc = DateTimeOffset.UtcNow;
        }
        return best;
    }

    internal static ChokoSiteBundle? ParseChokoMkpSiteDataJson(string json, string? sourceUrl = null)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var setNum = 0;
        if (root.TryGetProperty("patch", out var patchElem) && patchElem.ValueKind == JsonValueKind.Object &&
            patchElem.TryGetProperty("set", out var setProp) && setProp.TryGetInt32(out var s))
        {
            setNum = s;
        }

        var traits = new List<ChokoTraitMeta>();
        var champs = new List<ChokoChampionMeta>();
        var champTraitsByKey = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var emblemTraitByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (root.TryGetProperty("gamedata", out var gd) && gd.ValueKind == JsonValueKind.Object)
        {
            if (gd.TryGetProperty("traits", out var trArr) && trArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in trArr.EnumerateArray())
                {
                    var key = t.TryGetProperty("key", out var k) ? k.GetString()?.Trim() : null;
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    var en = t.TryGetProperty("en", out var e) ? e.GetString()?.Trim() ?? key : key;
                    var zh = t.TryGetProperty("zh", out var z) ? z.GetString()?.Trim() ?? en : en;
                    var kind = t.TryGetProperty("kind", out var kd) ? kd.GetString()?.Trim() : null;
                    var bps = new List<int>();
                    if (t.TryGetProperty("breakpoints", out var bpArr) && bpArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var bp in bpArr.EnumerateArray())
                        {
                            if (bp.TryGetInt32(out var bVal) && bVal > 0) bps.Add(bVal);
                        }
                    }
                    traits.Add(new ChokoTraitMeta(key, en, zh, bps.OrderBy(x => x).ToArray(), kind));
                }
            }

            if (gd.TryGetProperty("champions", out var chArr) && chArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in chArr.EnumerateArray())
                {
                    var key = c.TryGetProperty("key", out var k) ? k.GetString()?.Trim() : null;
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    var en = c.TryGetProperty("en", out var e) ? e.GetString()?.Trim() ?? key : key;
                    var zh = c.TryGetProperty("zh", out var z) ? z.GetString()?.Trim() ?? en : en;
                    var cost = c.TryGetProperty("cost", out var co) && co.TryGetInt32(out var cv) ? cv : 1;
                    var trList = new List<string>();
                    if (c.TryGetProperty("traits", out var cTr) && cTr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in cTr.EnumerateArray())
                        {
                            var tr = item.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(tr)) trList.Add(tr);
                        }
                    }
                    var trArray = trList.ToArray();
                    champs.Add(new ChokoChampionMeta(key, en, zh, cost, trArray));
                    champTraitsByKey[key] = trArray;
                }
            }

            if (gd.TryGetProperty("emblems", out var emArr) && emArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var em in emArr.EnumerateArray())
                {
                    var key = em.TryGetProperty("key", out var k) ? k.GetString()?.Trim() : null;
                    var tr = em.TryGetProperty("trait", out var tProp) ? tProp.GetString()?.Trim() : null;
                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(tr))
                    {
                        emblemTraitByKey[key] = tr;
                    }
                }
            }
        }

        var baseSiteUrl = sourceUrl is not null && sourceUrl.Contains("/s19/", StringComparison.OrdinalIgnoreCase)
            ? "https://chokomkp.com/s19/"
            : "https://chokomkp.com/";

        var comps = new List<TftCompCatalogEntry>();
        if (root.TryGetProperty("comps", out var compsArr) && compsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var comp in compsArr.EnumerateArray())
            {
                var id = comp.TryGetProperty("id", out var idProp) ? idProp.GetString()?.Trim() : null;
                var name = comp.TryGetProperty("name", out var nmProp) ? nmProp.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

                var tier = comp.TryGetProperty("tier", out var tiProp) ? tiProp.GetString()?.Trim() : null;
                var coreUnits = new List<string>();
                if (comp.TryGetProperty("core", out var coreArr) && coreArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var cu in coreArr.EnumerateArray())
                    {
                        var uk = cu.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(uk)) coreUnits.Add(uk);
                    }
                }

                var requiresEmblem = id.Contains("__tr_", StringComparison.OrdinalIgnoreCase) ||
                                     name.Contains("轉", StringComparison.Ordinal) ||
                                     name.Contains("徽章", StringComparison.Ordinal) ||
                                     name.Contains("紋章", StringComparison.Ordinal) ||
                                     name.Contains("Emblem", StringComparison.OrdinalIgnoreCase);

                string? reqEmblemTrait = null;
                var trIdx = id.IndexOf("__tr_", StringComparison.OrdinalIgnoreCase);
                if (trIdx >= 0)
                {
                    reqEmblemTrait = id[(trIdx + 5)..];
                }

                if (!requiresEmblem && comp.TryGetProperty("required", out var reqArr) && reqArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in reqArr.EnumerateArray())
                    {
                        var txt = r.ValueKind == JsonValueKind.String
                            ? r.GetString()
                            : (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("text", out var tp) ? tp.GetString() : null);
                        if (!string.IsNullOrWhiteSpace(txt) &&
                            (txt.Contains("轉職", StringComparison.Ordinal) ||
                             txt.Contains("徽章", StringComparison.Ordinal) ||
                             txt.Contains("紋章", StringComparison.Ordinal) ||
                             txt.Contains("Emblem", StringComparison.OrdinalIgnoreCase)))
                        {
                            requiresEmblem = true;
                        }
                    }
                }

                var boardTraitMaps = new List<Dictionary<string, int>>();
                var boardUnitsList = new List<IReadOnlyList<string>>();

                if (comp.TryGetProperty("boards", out var boardsObj) && boardsObj.ValueKind == JsonValueKind.Object)
                {
                    foreach (var bProp in boardsObj.EnumerateObject())
                    {
                        if (bProp.Value.ValueKind != JsonValueKind.Object) continue;
                        if (!bProp.Value.TryGetProperty("units", out var unitsArr) || unitsArr.ValueKind != JsonValueKind.Array) continue;

                        var distinctUnitKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var traitCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        var boardEmblemTraits = new List<string>();

                        foreach (var u in unitsArr.EnumerateArray())
                        {
                            var uKey = u.TryGetProperty("key", out var ukProp) ? ukProp.GetString()?.Trim() : null;
                            if (string.IsNullOrWhiteSpace(uKey)) continue;

                            if (distinctUnitKeys.Add(uKey) && champTraitsByKey.TryGetValue(uKey, out var uTraits))
                            {
                                foreach (var tr in uTraits)
                                {
                                    traitCounts[tr] = traitCounts.GetValueOrDefault(tr, 0) + 1;
                                }
                            }

                            if (u.TryGetProperty("items", out var itemsArr) && itemsArr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var itemEl in itemsArr.EnumerateArray())
                                {
                                    var itemKey = itemEl.GetString()?.Trim();
                                    if (!string.IsNullOrWhiteSpace(itemKey) &&
                                        emblemTraitByKey.TryGetValue(itemKey, out var emTrait))
                                    {
                                        traitCounts[emTrait] = traitCounts.GetValueOrDefault(emTrait, 0) + 1;
                                        boardEmblemTraits.Add(emTrait);
                                    }
                                }
                            }
                        }

                        if (reqEmblemTrait is null && boardEmblemTraits.Count > 0 && requiresEmblem)
                        {
                            reqEmblemTrait = boardEmblemTraits[0];
                        }

                        if (traitCounts.Count > 0)
                        {
                            boardTraitMaps.Add(traitCounts);
                            boardUnitsList.Add(distinctUnitKeys.ToArray());
                        }
                    }
                }

                if (boardTraitMaps.Count == 0) continue;

                comps.Add(new TftCompCatalogEntry(
                    id,
                    name,
                    tier,
                    setNum,
                    coreUnits.ToArray(),
                    boardTraitMaps,
                    boardUnitsList,
                    requiresEmblem,
                    reqEmblemTrait,
                    "chokomkp",
                    baseSiteUrl));
            }
        }

        if (traits.Count == 0 && champs.Count == 0 && comps.Count == 0) return null;
        return new ChokoSiteBundle(setNum, traits, champs, comps);
    }

    internal static List<TftTraitCatalogItem> MergeTraitsWithChoko(
        IReadOnlyList<TftTraitCatalogItem> ddTraits,
        IReadOnlyList<ChokoTraitMeta> chokoTraits)
    {
        // Group DataDragon traits by ApiName so we can match each ApiName using its en_US + zh_TW + zh_CN names together
        var ddByApi = ddTraits
            .GroupBy(t => t.ApiName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var matchedChokoKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TftTraitCatalogItem>(ddTraits.Count + chokoTraits.Count * 2);

        foreach (var (apiName, localeEntries) in ddByApi)
        {
            var matched = FindMatchingChokoTrait(apiName, localeEntries, chokoTraits);
            TftTraitBreakpoint[]? breakpoints = null;
            List<string> aliases = [];

            foreach (var entry in localeEntries)
            {
                AddDistinctAlias(aliases, entry.Name);
            }

            if (matched is not null)
            {
                matchedChokoKeys.Add(matched.Key);
                breakpoints = BuildBreakpointsFromMinUnits(matched.Breakpoints);
                AddDistinctAlias(aliases, matched.Key);
                AddDistinctAlias(aliases, matched.En);
                AddDistinctAlias(aliases, matched.Zh);
            }

            var aliasArray = aliases.Count > 0 ? aliases.ToArray() : null;
            foreach (var entry in localeEntries)
            {
                result.Add(entry with
                {
                    Breakpoints = breakpoints ?? entry.Breakpoints,
                    Aliases = aliasArray
                });
            }
        }

        // Add any chokomkp traits that did not exist in DataDragon (e.g. newly hotfixed traits)
        foreach (var ct in chokoTraits)
        {
            if (matchedChokoKeys.Contains(ct.Key)) continue;
            var bps = BuildBreakpointsFromMinUnits(ct.Breakpoints);
            var aliases = new List<string>();
            AddDistinctAlias(aliases, ct.Key);
            AddDistinctAlias(aliases, ct.En);
            AddDistinctAlias(aliases, ct.Zh);
            var aliasArr = aliases.ToArray();

            result.Add(new TftTraitCatalogItem($"Choko_{ct.Key}", ct.Zh, "zh_TW", null, null, bps, aliasArr));
            result.Add(new TftTraitCatalogItem($"Choko_{ct.Key}", ct.Zh, "zh_CN", null, null, bps, aliasArr));
            result.Add(new TftTraitCatalogItem($"Choko_{ct.Key}", ct.En, "en_US", null, null, bps, aliasArr));
        }

        return result;
    }

    private static ChokoTraitMeta? FindMatchingChokoTrait(
        string apiName,
        IReadOnlyList<TftTraitCatalogItem> localeEntries,
        IReadOnlyList<ChokoTraitMeta> chokoTraits)
    {
        if (chokoTraits.Count == 0) return null;

        var strippedApi = Normalize(StripTraitApiPrefixAndSet(apiName));
        if (KnownTraitApiAliases.TryGetValue(strippedApi, out var knownAlias))
        {
            strippedApi = Normalize(knownAlias);
        }

        var ddNames = localeEntries.Select(e => Normalize(e.Name)).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Pass 1: exact match on en, zh, key, or stripped apiName
        foreach (var ct in chokoTraits)
        {
            var ck = Normalize(ct.Key);
            var ce = Normalize(ct.En);
            var cz = Normalize(ct.Zh);
            if (ddNames.Contains(ce) || ddNames.Contains(cz) || ddNames.Contains(ck) ||
                (strippedApi.Length >= 3 && (strippedApi == ck || strippedApi == ce)))
            {
                return ct;
            }
        }

        // Pass 2: substring containment (e.g. DataDragon "要不要來首安可曲" <-> chokomkp "安可", "DA_Encore19" <-> "Encore")
        foreach (var ct in chokoTraits)
        {
            var ck = Normalize(ct.Key);
            var cz = Normalize(ct.Zh);
            if (strippedApi.Length >= 4 && ck.Length >= 4 &&
                (strippedApi.Contains(ck, StringComparison.OrdinalIgnoreCase) || ck.Contains(strippedApi, StringComparison.OrdinalIgnoreCase)))
            {
                return ct;
            }
            if (cz.Length >= 2 && ddNames.Any(dn => dn.Contains(cz, StringComparison.OrdinalIgnoreCase) || cz.Contains(dn, StringComparison.OrdinalIgnoreCase)))
            {
                return ct;
            }
        }

        return null;
    }

    private static string StripTraitApiPrefixAndSet(string apiName)
    {
        var s = apiName.Trim();
        var underscore = s.IndexOf('_');
        if (underscore > 0 && underscore < s.Length - 1 &&
            (s.StartsWith("DA_", StringComparison.OrdinalIgnoreCase) || s.StartsWith("TFT", StringComparison.OrdinalIgnoreCase)))
        {
            s = s[(underscore + 1)..];
        }
        s = Regex.Replace(s, @"_UniqueTrait$", string.Empty, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"(?:1[0-9]|2[0-9])$", string.Empty);
        return s;
    }

    private static TftTraitBreakpoint[]? BuildBreakpointsFromMinUnits(int[] minUnits)
    {
        if (minUnits is null || minUnits.Length == 0) return null;
        if (minUnits.Length == 1)
        {
            return [new TftTraitBreakpoint(minUnits[0], minUnits[0] == 1 ? 3 : 1)];
        }
        if (minUnits.Length == 2)
        {
            return [new TftTraitBreakpoint(minUnits[0], 1), new TftTraitBreakpoint(minUnits[1], 3)];
        }
        if (minUnits.Length == 3)
        {
            return
            [
                new TftTraitBreakpoint(minUnits[0], 1),
                new TftTraitBreakpoint(minUnits[1], 2),
                new TftTraitBreakpoint(minUnits[2], 3)
            ];
        }

        var result = new TftTraitBreakpoint[minUnits.Length];
        for (var i = 0; i < minUnits.Length; i++)
        {
            var style = i == 0 ? 1 : i == 1 ? 2 : i == 2 ? 3 : 4;
            result[i] = new TftTraitBreakpoint(minUnits[i], style);
        }
        return result;
    }

    private static void AddDistinctAlias(List<string> list, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var trimmed = value.Trim();
        if (!list.Any(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(trimmed);
        }
    }

    internal static TftChampionInfo[] MergeChampionsWithChoko(
        IReadOnlyList<TftChampionInfo> ddChamps,
        IReadOnlyList<ChokoChampionMeta> chokoChamps)
    {
        if (chokoChamps.Count == 0) return ddChamps.ToArray();

        var byKey = new Dictionary<string, ChokoChampionMeta>(StringComparer.OrdinalIgnoreCase);
        var byEn = new Dictionary<string, ChokoChampionMeta>(StringComparer.OrdinalIgnoreCase);
        var byZh = new Dictionary<string, ChokoChampionMeta>(StringComparer.OrdinalIgnoreCase);
        foreach (var ch in chokoChamps)
        {
            var nk = Normalize(ch.Key);
            var ne = Normalize(ch.En);
            var nz = Normalize(ch.Zh);
            if (nk.Length > 0 && !byKey.ContainsKey(nk)) byKey[nk] = ch;
            if (ne.Length > 0 && !byEn.ContainsKey(ne)) byEn[ne] = ch;
            if (nz.Length > 0 && !byZh.ContainsKey(nz)) byZh[nz] = ch;
        }

        var result = new List<TftChampionInfo>(ddChamps.Count + chokoChamps.Count);
        var matchedChoko = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dd in ddChamps)
        {
            var normName = Normalize(dd.Name);
            var normId = Normalize(StripTraitApiPrefixAndSet(dd.Id));

            ChokoChampionMeta? match = null;
            if (byZh.TryGetValue(normName, out var mz)) match = mz;
            else if (byEn.TryGetValue(normName, out var me)) match = me;
            else if (byKey.TryGetValue(normId, out var mk)) match = mk;
            else if (byEn.TryGetValue(normId, out var mei)) match = mei;

            if (match is not null && match.Traits.Length > 0)
            {
                matchedChoko.Add(match.Key);
                result.Add(dd with { Traits = match.Traits });
            }
            else
            {
                result.Add(dd);
            }
        }

        // Append any chokomkp champions missing from DataDragon so formula deduction still sees them
        foreach (var ch in chokoChamps)
        {
            if (matchedChoko.Contains(ch.Key) || ch.Traits.Length == 0) continue;
            result.Add(new TftChampionInfo($"Choko_{ch.Key}", ch.Zh, ch.Cost, "zh_TW", null, ch.Traits, null));
            result.Add(new TftChampionInfo($"Choko_{ch.Key}", ch.En, ch.Cost, "en_US", null, ch.Traits, null));
        }

        return result.ToArray();
    }

    private static async Task<List<TftCompCatalogEntry>> TryDownloadTftAcademyCompsAsync(CancellationToken ct)
    {
        // Lightweight fallback when chokomkp.com is unreachable: extract public tier-list comp slugs/names from tftacademy.com
        var comps = new List<TftCompCatalogEntry>();
        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(TimeSpan.FromSeconds(10));
            var html = await Http.GetStringAsync("https://tftacademy.com/tierlist/comps", reqCts.Token);
            // Parse embedded comp JSON entries if present in SvelteKit/Next data script
            var matches = Regex.Matches(
                html,
                @"""title""\s*:\s*""([^""]{3,48})""[^\}]{0,400}?""tier""\s*:\s*""([SABCD])""",
                RegexOptions.CultureInvariant);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in matches)
            {
                var title = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
                var tier = m.Groups[2].Value.Trim();
                if (string.IsNullOrWhiteSpace(title) || !seen.Add(title)) continue;
                comps.Add(new TftCompCatalogEntry(
                    $"tftacademy_{Normalize(title)}",
                    title,
                    tier,
                    0,
                    [],
                    [],
                    [],
                    false,
                    null,
                    "tftacademy",
                    "https://tftacademy.com/tierlist/comps"));
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine($"tftacademy fallback skipped: {ex.Message}");
        }
        return comps;
    }

    private static async Task<(List<TftChampionInfo> Champions, List<TftTraitCatalogItem> Traits)> TryDownloadCommunityDragonAsync(CancellationToken ct)
    {
        var allChamps = new List<TftChampionInfo>();
        var allTraits = new List<TftTraitCatalogItem>();
        var localeMap = new (string Locale, string CdCode)[]
        {
            ("zh_TW", "zh_tw"),
            ("zh_CN", "zh_cn"),
            ("en_US", "en_us")
        };

        using var cdHttp = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(35)
        };
        foreach (var (locale, cdCode) in localeMap)
        {
            try
            {
                var url = $"https://raw.communitydragon.org/latest/cdragon/tft/{cdCode}.json";
                var json = await cdHttp.GetStringAsync(url, ct);
                ParseCommunityDragonJson(json, locale, allChamps, allTraits);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine($"CommunityDragon TFT fetch ({cdCode}) skipped: {ex.Message}");
            }
        }

        return (allChamps, allTraits);
    }

    internal static void ParseCommunityDragonJson(
        string json,
        string locale,
        List<TftChampionInfo> championsOut,
        List<TftTraitCatalogItem> traitsOut)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("setData", out var setData) || setData.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        // Collect champions & traits across ALL sets in CommunityDragon ordered newest-first.
        // Keeping newest-first ensures current sets win name collisions while Revival sets
        // (e.g. Set 10 Remix Rumble Revival) remain fully indexed for icons and traits.
        var setElements = new List<(int SetNum, JsonElement Elem)>();
        foreach (var entry in setData.EnumerateArray())
        {
            var num = entry.TryGetProperty("number", out var nProp) && nProp.TryGetInt32(out var n) ? n : 0;
            setElements.Add((num, entry));
        }

        var orderedSets = setElements
            .OrderByDescending(x => x.SetNum)
            .Select(x => x.Elem);

        var seenChamp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTrait = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var setElem in orderedSets)
        {
            if (setElem.TryGetProperty("traits", out var traitsArr) && traitsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in traitsArr.EnumerateArray())
                {
                    var apiName = t.TryGetProperty("apiName", out var a) ? a.GetString()?.Trim() : null;
                    var name = t.TryGetProperty("name", out var nm) ? nm.GetString()?.Trim() : null;
                    if (string.IsNullOrWhiteSpace(apiName) || string.IsNullOrWhiteSpace(name)) continue;
                    if (!seenTrait.Add(apiName)) continue;

                    var iconRaw = t.TryGetProperty("icon", out var ic) ? ic.GetString() : null;
                    var iconUrl = BuildCommunityDragonAssetUrl(iconRaw);
                    var iconFile = BuildSafeIconFileName(apiName);

                    var breakpoints = new List<TftTraitBreakpoint>();
                    if (t.TryGetProperty("effects", out var effArr) && effArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var eff in effArr.EnumerateArray())
                        {
                            var minUnits = eff.TryGetProperty("minUnits", out var mu) && mu.TryGetInt32(out var m) ? m : 0;
                            var style = eff.TryGetProperty("style", out var st) && st.TryGetInt32(out var s) ? s : 1;
                            if (minUnits > 0) breakpoints.Add(new TftTraitBreakpoint(minUnits, style));
                        }
                    }

                    traitsOut.Add(new TftTraitCatalogItem(
                        apiName,
                        name,
                        locale,
                        iconFile,
                        iconUrl,
                        breakpoints.OrderBy(b => b.MinUnits).ToArray()));
                }
            }

            if (setElem.TryGetProperty("champions", out var champsArr) && champsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in champsArr.EnumerateArray())
                {
                    var apiName = c.TryGetProperty("apiName", out var a) ? a.GetString()?.Trim() : null;
                    var name = c.TryGetProperty("name", out var nm) ? nm.GetString()?.Trim() : null;
                    var cost = c.TryGetProperty("cost", out var co) && co.TryGetInt32(out var cv) ? cv : 0;
                    if (string.IsNullOrWhiteSpace(apiName) || string.IsNullOrWhiteSpace(name) || cost is < 1 or > 7) continue;

                    var traitsList = new List<string>();
                    if (c.TryGetProperty("traits", out var trArr) && trArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tr in trArr.EnumerateArray())
                        {
                            var trName = tr.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(trName)) traitsList.Add(trName);
                        }
                    }
                    if (traitsList.Count == 0) continue;
                    if (!seenChamp.Add(Normalize(name))) continue;

                    var iconRaw = c.TryGetProperty("squareIcon", out var sq) ? sq.GetString()
                        : (c.TryGetProperty("tileIcon", out var ti) ? ti.GetString()
                            : (c.TryGetProperty("icon", out var ic) ? ic.GetString() : null));
                    var iconUrl = BuildCommunityDragonAssetUrl(iconRaw);
                    var iconFile = BuildSafeIconFileName(apiName);

                    championsOut.Add(new TftChampionInfo(apiName, name, cost, locale, iconFile, traitsList.ToArray(), iconUrl));
                }
            }
        }
    }

    internal static string? BuildCommunityDragonAssetUrl(string? rawAssetPath)
    {
        if (string.IsNullOrWhiteSpace(rawAssetPath)) return null;
        var p = rawAssetPath.Trim().Replace('\\', '/').TrimStart('/');
        if (p.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
        {
            p = p[..^4] + ".png";
        }
        return $"https://raw.communitydragon.org/latest/game/{p.ToLowerInvariant()}";
    }

    private static string BuildSafeIconFileName(string apiName)
    {
        var safe = Regex.Replace(apiName, @"[^A-Za-z0-9._+\-]", "_");
        return $"{safe}.png";
    }

    public async Task<bool> EnsureLatestPluginModuleAsync(CancellationToken ct)
    {
        if (!IsPluginModuleInstalled) return false;

        try
        {
            using var checkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            checkCts.CancelAfter(TimeSpan.FromSeconds(8));

            var (_, activeManifestPath) = GetActivePluginPaths();
            string? currentSha = null;
            if (File.Exists(activeManifestPath))
            {
                var current = JsonSerializer.Deserialize<TftPluginManifest>(
                    await File.ReadAllTextAsync(activeManifestPath, checkCts.Token),
                    OwlJsonOptions.Default);
                currentSha = current?.Sha256?.Trim();
            }

            if (TryFindDevPluginDll() is { } localDll)
            {
                var localBytes = await File.ReadAllBytesAsync(localDll, checkCts.Token);
                var localSha = Convert.ToHexString(SHA256.HashData(localBytes));
                if (!string.Equals(localSha, currentSha, StringComparison.OrdinalIgnoreCase))
                {
                    await _installGate.WaitAsync(checkCts.Token);
                    try
                    {
                        var localManifest = new TftPluginManifest("dev", "OwlRec.Plugin.TftAugments.dll", localBytes.Length, localSha, null);
                        await WritePluginModuleFilesAsync(
                            localBytes,
                            JsonSerializer.Serialize(localManifest, OwlJsonOptions.Default),
                            allowUserCacheFallback: true,
                            checkCts.Token);
                        return true;
                    }
                    finally
                    {
                        _installGate.Release();
                    }
                }
                return false;
            }

            var manifestJson = await Http.GetStringAsync(DefaultPluginManifestUrl, checkCts.Token);
            var remote = JsonSerializer.Deserialize<TftPluginManifest>(manifestJson, OwlJsonOptions.Default);
            if (remote is null || string.IsNullOrWhiteSpace(remote.Sha256) ||
                string.Equals(remote.Sha256.Trim(), currentSha, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            await _installGate.WaitAsync(ct);
            try
            {
                await InstallPluginModuleAsync((_, _, _, _) => { }, ct, allowUserCacheFallback: true);
                return true;
            }
            finally
            {
                _installGate.Release();
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine($"Plugin auto-update check skipped: {ex.Message}");
            return false;
        }
    }

    private async Task<TftChampionInfo[]> DownloadAllChampionsAsync(CancellationToken ct)
    {
        var build = await ResolveBuildAsync(ct);
        var perLocale = await Task.WhenAll(Locales.Select(locale => DownloadChampionsLocaleAsync(build, locale, ct)));
        return perLocale.SelectMany(list => list).ToArray();
    }

    private static async Task<List<TftChampionInfo>> DownloadChampionsLocaleAsync(string build, string locale, CancellationToken ct)
    {
        var json = await Http.GetStringAsync(
            $"https://ddragon.leagueoflegends.com/cdn/{build}/data/{locale}/tft-champion.json", ct);
        using var document = JsonDocument.Parse(json);
        var list = new List<TftChampionInfo>();
        if (!document.RootElement.TryGetProperty("data", out var dataProp) || dataProp.ValueKind != JsonValueKind.Object)
        {
            return list;
        }

        foreach (var entry in dataProp.EnumerateObject())
        {
            var data = entry.Value;
            if (!data.TryGetProperty("name", out var nameProp)) continue;
            var name = nameProp.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;

            var tier = data.TryGetProperty("tier", out var tierProp) && tierProp.TryGetInt32(out var parsedTier)
                ? parsedTier
                : 0;
            if (tier is < 1 or > 7) continue;

            var id = data.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? entry.Name : entry.Name;
            string? imageFile = null;
            if (data.TryGetProperty("image", out var img) &&
                img.ValueKind == JsonValueKind.Object &&
                img.TryGetProperty("full", out var fullProp))
            {
                imageFile = fullProp.GetString();
            }

            list.Add(new TftChampionInfo(id, name, tier, locale, imageFile));
        }

        return list;
    }

    private async Task SaveChampionsAtomicAsync(TftChampionInfo[] champions, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ChampionsPath)!);
        await WriteTextAtomicAsync(ChampionsPath, JsonSerializer.Serialize(champions, OwlJsonOptions.Default), ct);
    }

    public async Task<string?> EnsureIconAsync(string imageFile, CancellationToken ct = default)
    {
        if (!IsInstalled || !ValidIconName(imageFile))
        {
            return null;
        }

        var pluginPath = Path.Combine(IconsDirectory, imageFile);
        if (File.Exists(pluginPath)) return pluginPath;

        var cachePath = Path.Combine(CacheIconsDirectory, imageFile);
        if (File.Exists(cachePath)) return cachePath;

        await _iconGate.WaitAsync(ct);
        try
        {
            if (File.Exists(pluginPath)) return pluginPath;
            if (File.Exists(cachePath)) return cachePath;

            var build = await ResolveBuildAsync(ct);
            var url = $"https://ddragon.leagueoflegends.com/cdn/{build}/img/tft-augment/{Uri.EscapeDataString(imageFile)}";
            var bytes = await Http.GetByteArrayAsync(url, ct);
            if (bytes.Length == 0) return null;

            return await SaveIconToWritableLocationAsync(IconsDirectory, CacheIconsDirectory, imageFile, bytes, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
        finally
        {
            _iconGate.Release();
        }
    }

    private bool IsRecentlyMissing(string cacheKey)
    {
        if (_missingIcons.TryGetValue(cacheKey, out var until))
        {
            if (DateTimeOffset.UtcNow < until) return true;
            _missingIcons.TryRemove(cacheKey, out _);
        }
        return false;
    }

    private void MarkMissing(string cacheKey) =>
        _missingIcons[cacheKey] = DateTimeOffset.UtcNow.Add(MissingIconTtl);

    public async Task PrewarmReviewIconsAsync(TftAugmentReview review, CancellationToken ct = default)
    {
        if (!IsInstalled) return;
        try
        {
            var tasks = new List<Task>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (review.FinalTraits is { Count: > 0 })
            {
                foreach (var tr in review.FinalTraits)
                {
                    if (!string.IsNullOrWhiteSpace(tr.IconFile) && seen.Add($"t:{tr.IconFile}"))
                    {
                        tasks.Add(EnsureTraitIconAsync(tr.IconFile, ct));
                    }
                }
            }

            if (review.ShopRounds is { Count: > 0 })
            {
                foreach (var round in review.ShopRounds)
                {
                    foreach (var hit in round.StarHits)
                    {
                        if (!string.IsNullOrWhiteSpace(hit.ImageFile) && seen.Add($"c:{hit.ImageFile}"))
                        {
                            tasks.Add(EnsureChampionIconAsync(hit.ImageFile, ct));
                        }
                    }
                    foreach (var snap in round.Snapshots)
                    {
                        foreach (var card in snap.Cards)
                        {
                            if (!string.IsNullOrWhiteSpace(card.ImageFile) && seen.Add($"c:{card.ImageFile}"))
                            {
                                tasks.Add(EnsureChampionIconAsync(card.ImageFile, ct));
                            }
                        }
                    }
                }
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine($"TFT icon prewarm skipped: {ex.Message}");
        }
    }

    public async Task<string?> EnsureChampionIconAsync(string imageFile, CancellationToken ct = default)
    {
        if (!IsInstalled || !ValidIconName(imageFile))
        {
            return null;
        }

        var pluginPath = Path.Combine(ChampionIconsDirectory, imageFile);
        if (File.Exists(pluginPath)) return pluginPath;

        var cachePath = Path.Combine(CacheChampionIconsDirectory, imageFile);
        if (File.Exists(cachePath)) return cachePath;

        var missKey = $"champ:{imageFile}";
        if (IsRecentlyMissing(missKey)) return null;

        await _iconGate.WaitAsync(ct);
        try
        {
            if (File.Exists(pluginPath)) return pluginPath;
            if (File.Exists(cachePath)) return cachePath;
            if (IsRecentlyMissing(missKey)) return null;

            byte[]? bytes = null;

            // 1. Try CommunityDragon direct URL if indexed (most reliable for current & revival TFT sets)
            if (_championIconUrlMap is null)
            {
                _ = await LoadChampionsAsync(ct);
            }
            if (_championIconUrlMap is not null && _championIconUrlMap.TryGetValue(imageFile, out var cdUrl))
            {
                bytes = await TryDownloadBytesAsync(cdUrl, ct);
            }

            // 2. Fallback to Data Dragon tft-champion CDN
            if (bytes is null or { Length: 0 })
            {
                var build = await ResolveBuildAsync(ct);
                var ddUrl = $"https://ddragon.leagueoflegends.com/cdn/{build}/img/tft-champion/{Uri.EscapeDataString(imageFile)}";
                bytes = await TryDownloadBytesAsync(ddUrl, ct);
            }

            if (bytes is null or { Length: 0 })
            {
                MarkMissing(missKey);
                return null;
            }
            return await SaveIconToWritableLocationAsync(ChampionIconsDirectory, CacheChampionIconsDirectory, imageFile, bytes, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
        finally
        {
            _iconGate.Release();
        }
    }

    public async Task<string?> EnsureTraitIconAsync(string imageFile, CancellationToken ct = default)
    {
        if (!IsInstalled || !ValidIconName(imageFile))
        {
            return null;
        }

        var cachePath = Path.Combine(CacheTraitIconsDirectory, imageFile);
        if (File.Exists(cachePath)) return cachePath;

        var missKey = $"trait:{imageFile}";
        if (IsRecentlyMissing(missKey)) return null;

        await _iconGate.WaitAsync(ct);
        try
        {
            if (File.Exists(cachePath)) return cachePath;
            if (IsRecentlyMissing(missKey)) return null;

            if (_traitIconUrlMap is null)
            {
                _ = await LoadTraitsAsync(ct);
            }

            byte[]? bytes = null;
            if (_traitIconUrlMap is not null && _traitIconUrlMap.TryGetValue(imageFile, out var cdUrl))
            {
                bytes = await TryDownloadBytesAsync(cdUrl, ct);
            }

            // Fallback to Data Dragon tft-trait CDN (covers Set 19 DA_*.png icons directly)
            if (bytes is null or { Length: 0 })
            {
                var build = await ResolveBuildAsync(ct);
                var ddUrl = $"https://ddragon.leagueoflegends.com/cdn/{build}/img/tft-trait/{Uri.EscapeDataString(imageFile)}";
                bytes = await TryDownloadBytesAsync(ddUrl, ct);
            }

            if (bytes is null or { Length: 0 })
            {
                MarkMissing(missKey);
                return null;
            }
            return await SaveIconToWritableLocationAsync(null, CacheTraitIconsDirectory, imageFile, bytes, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
        finally
        {
            _iconGate.Release();
        }
    }

    private static async Task<byte[]?> TryDownloadBytesAsync(string url, CancellationToken ct)
    {
        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(TimeSpan.FromSeconds(6));
            using var resp = await Http.GetAsync(url, reqCts.Token);
            if (!resp.IsSuccessStatusCode) return null;
            var data = await resp.Content.ReadAsByteArrayAsync(reqCts.Token);
            return data.Length > 0 ? data : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> SaveIconToWritableLocationAsync(
        string? pluginDir,
        string userCacheDirPath,
        string imageFile,
        byte[] bytes,
        CancellationToken ct)
    {
        // Always prefer writable user cache so standard (non-admin) users never hit Program Files UnauthorizedAccessException
        try
        {
            Directory.CreateDirectory(userCacheDirPath);
            var cacheTarget = Path.Combine(userCacheDirPath, imageFile);
            await WriteBytesAtomicAsync(cacheTarget, bytes, ct);
            return cacheTarget;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        if (!string.IsNullOrWhiteSpace(pluginDir))
        {
            try
            {
                Directory.CreateDirectory(pluginDir);
                var pluginTarget = Path.Combine(pluginDir, imageFile);
                await WriteBytesAtomicAsync(pluginTarget, bytes, ct);
                return pluginTarget;
            }
            catch { }
        }

        return null;
    }

    private static async Task WriteBytesAtomicAsync(string targetPath, byte[] bytes, CancellationToken ct)
    {
        var stagingPath = targetPath + $".{Guid.NewGuid():N}.download";
        try
        {
            await File.WriteAllBytesAsync(stagingPath, bytes, ct);
            File.Move(stagingPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(stagingPath)) File.Delete(stagingPath);
        }
    }

    private static async Task WriteTextAtomicAsync(string targetPath, string text, CancellationToken ct)
    {
        var stagingPath = targetPath + $".{Guid.NewGuid():N}.download";
        try
        {
            await File.WriteAllTextAsync(stagingPath, text, ct);
            File.Move(stagingPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(stagingPath)) File.Delete(stagingPath);
        }
    }

    internal static string Normalize(string text) => TftAugmentText.Normalize(text);

    private async Task<Card[]> DownloadAllLocalesAsync(CancellationToken ct)
    {
        var build = await ResolveBuildAsync(ct);
        return (await Task.WhenAll(Locales.Select(locale => DownloadAsync(build, locale, ct))))
            .SelectMany(list => list)
            .ToArray();
    }

    private async Task SaveCatalogAtomicAsync(Card[] cards, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var stagingPath = path + ".download";
        try
        {
            await File.WriteAllTextAsync(stagingPath, JsonSerializer.Serialize(cards, OwlJsonOptions.Default), ct);
            File.Move(stagingPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(stagingPath)) File.Delete(stagingPath);
        }
    }

    private async Task<string> ResolveBuildAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_resolvedBuild)) return _resolvedBuild;
        try
        {
            var json = await Http.GetStringAsync("https://ddragon.leagueoflegends.com/api/versions.json", ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var latest = doc.RootElement[0].GetString();
                if (!string.IsNullOrWhiteSpace(latest))
                {
                    _resolvedBuild = latest;
                    return latest;
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        return FallbackDataDragonBuild;
    }

    private static async Task<List<Card>> DownloadAsync(string build, string locale, CancellationToken ct)
    {
        var json = await Http.GetStringAsync(
            $"https://ddragon.leagueoflegends.com/cdn/{build}/data/{locale}/tft-augments.json", ct);
        using var document = JsonDocument.Parse(json);
        var cards = new List<Card>();
        foreach (var entry in document.RootElement.GetProperty("data").EnumerateObject())
        {
            var data = entry.Value;
            var name = data.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var id = data.GetProperty("id").GetString() ?? entry.Name;
            var description = data.TryGetProperty("description", out var desc) ? desc.GetString() : null;
            if (description is not null)
                description = System.Net.WebUtility.HtmlDecode(Regex.Replace(description, "<[^>]+>", " ")).Trim();
            string? imageFile = null;
            if (data.TryGetProperty("image", out var img) &&
                img.ValueKind == JsonValueKind.Object &&
                img.TryGetProperty("full", out var fullProp))
            {
                imageFile = fullProp.GetString();
            }
            var category = ClassifyCategory(id, name, description);
            cards.Add(new Card(id, name, description, locale, imageFile, category));
        }
        if (cards.Count == 0) throw new InvalidDataException("Empty TFT augment catalog.");
        return cards;
    }
}
