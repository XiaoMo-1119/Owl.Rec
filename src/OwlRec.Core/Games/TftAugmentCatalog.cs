using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed class TftAugmentCatalog(string path, string? legacyPath = null)
{
    private const string FallbackDataDragonBuild = "16.23.1";
    private const string DefaultPluginManifestUrl = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/updates/plugins/tft-augments/manifest.json";
    private const string DefaultPluginBaseUrl = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/updates/plugins/tft-augments/";
    private const RegexOptions CatOpts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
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
    private readonly SemaphoreSlim _iconGate = new(4, 4);
    private string? _resolvedBuild;
    private string PluginDirectory => Path.GetDirectoryName(path)!;
    private string IconsDirectory => Path.Combine(PluginDirectory, "icons");
    private string ChampionIconsDirectory => Path.Combine(PluginDirectory, "champ-icons");

    public string PluginDllPath => Path.Combine(PluginDirectory, "OwlRec.Plugin.TftAugments.dll");
    public string PluginManifestPath => Path.Combine(PluginDirectory, "plugin-manifest.json");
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
    public bool IsPluginModuleInstalled => File.Exists(PluginDllPath);
    public bool IsFullyInstalled => IsInstalled && IsPluginModuleInstalled;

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
                await InstallPluginModuleAsync(Report, ct);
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

    private async Task InstallPluginModuleAsync(Action<string, int, int, int> report, CancellationToken ct)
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
            if (!string.IsNullOrWhiteSpace(manifest.Sha256))
            {
                var actual = Convert.ToHexString(SHA256.HashData(dllBytes));
                if (!string.Equals(actual, manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("TFT plugin module SHA-256 verification failed.");
                }
            }

            await WriteBytesAtomicAsync(PluginDllPath, dllBytes, ct);
            await WriteTextAtomicAsync(PluginManifestPath, manifestJson, ct);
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
            await WriteBytesAtomicAsync(PluginDllPath, dllBytes, ct);
            await WriteTextAtomicAsync(PluginManifestPath, JsonSerializer.Serialize(localManifest, OwlJsonOptions.Default), ct);
            report("VerifyingModule", 18, 0, 0);
        }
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
        if (File.Exists(ChampionsPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<TftChampionInfo[]>(
                    await File.ReadAllTextAsync(ChampionsPath, ct),
                    OwlJsonOptions.Default);
                if (loaded is { Length: > 0 }) return loaded;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        if (!IsInstalled) return [];

        try
        {
            await _installGate.WaitAsync(ct);
            try
            {
                if (File.Exists(ChampionsPath))
                {
                    var cached = JsonSerializer.Deserialize<TftChampionInfo[]>(
                        await File.ReadAllTextAsync(ChampionsPath, ct),
                        OwlJsonOptions.Default);
                    if (cached is { Length: > 0 }) return cached;
                }

                var downloaded = await DownloadAllChampionsAsync(ct);
                if (downloaded.Length > 0)
                {
                    await SaveChampionsAtomicAsync(downloaded, ct);
                }
                return downloaded;
            }
            finally
            {
                _installGate.Release();
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return [];
        }
    }

    public async Task<bool> EnsureLatestPluginModuleAsync(CancellationToken ct)
    {
        if (!IsPluginModuleInstalled) return false;

        try
        {
            using var checkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            checkCts.CancelAfter(TimeSpan.FromSeconds(6));

            string? currentSha = null;
            if (File.Exists(PluginManifestPath))
            {
                var current = JsonSerializer.Deserialize<TftPluginManifest>(
                    await File.ReadAllTextAsync(PluginManifestPath, checkCts.Token),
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
                        await WriteBytesAtomicAsync(PluginDllPath, localBytes, checkCts.Token);
                        await WriteTextAtomicAsync(PluginManifestPath, JsonSerializer.Serialize(localManifest, OwlJsonOptions.Default), checkCts.Token);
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
                await InstallPluginModuleAsync((_, _, _, _) => { }, ct);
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

        var targetPath = Path.Combine(IconsDirectory, imageFile);
        if (File.Exists(targetPath)) return targetPath;

        await _iconGate.WaitAsync(ct);
        try
        {
            if (File.Exists(targetPath)) return targetPath;
            var build = await ResolveBuildAsync(ct);
            var url = $"https://ddragon.leagueoflegends.com/cdn/{build}/img/tft-augment/{Uri.EscapeDataString(imageFile)}";
            var bytes = await Http.GetByteArrayAsync(url, ct);
            if (bytes.Length == 0) return null;

            await _installGate.WaitAsync(ct);
            try
            {
                if (!IsInstalled) return null;
                if (File.Exists(targetPath)) return targetPath;
                Directory.CreateDirectory(IconsDirectory);
                await WriteBytesAtomicAsync(targetPath, bytes, ct);
            }
            finally
            {
                _installGate.Release();
            }
            return targetPath;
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

    public async Task<string?> EnsureChampionIconAsync(string imageFile, CancellationToken ct = default)
    {
        if (!IsInstalled || !ValidIconName(imageFile))
        {
            return null;
        }

        var targetPath = Path.Combine(ChampionIconsDirectory, imageFile);
        if (File.Exists(targetPath)) return targetPath;

        await _iconGate.WaitAsync(ct);
        try
        {
            if (File.Exists(targetPath)) return targetPath;
            var build = await ResolveBuildAsync(ct);
            var url = $"https://ddragon.leagueoflegends.com/cdn/{build}/img/tft-champion/{Uri.EscapeDataString(imageFile)}";
            var bytes = await Http.GetByteArrayAsync(url, ct);
            if (bytes.Length == 0) return null;

            await _installGate.WaitAsync(ct);
            try
            {
                if (!IsInstalled) return null;
                if (File.Exists(targetPath)) return targetPath;
                RejectLinkedPackageFolders();
                Directory.CreateDirectory(ChampionIconsDirectory);
                await WriteBytesAtomicAsync(targetPath, bytes, ct);
            }
            finally
            {
                _installGate.Release();
            }
            return targetPath;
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
