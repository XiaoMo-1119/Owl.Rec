using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal sealed class TftAugmentCatalog(string path, string? legacyPath = null)
{
    private const string FallbackDataDragonBuild = "16.23.1";
    private const RegexOptions CatOpts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly string[] Locales = ["zh_TW", "zh_CN", "en_US"];
    private static readonly Regex ValidImageFileRegex = new(@"^[A-Za-z0-9._+\-]+\.png$", RegexOptions.CultureInvariant);

    private static readonly Regex EmblemIdRegex = new(
        @"Circlet|Crown|Crest|Emblem|Spatula|FryingPan|WanderingTrainer|BranchingOut|TraitTracker|TomeOfTraits|Flexible|PrismaticTour",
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
        @"Item|Smith|Anvil|Artifact|Radiant|Pandora|Gloves|Thieves|Shimmers|Forge|Component|GrabBag|Buried|Support|Remover|Reforger|Relic|Equip|ArmorStand|Belt|Sword|Bow|Rod|Vest|Cloak|Tear",
        CatOpts);
    private static readonly Regex ItemStrongRegex = new(
        @"組件|组件|鐵砧|铁砧|神器|聖光|圣光|完整道具|成裝|成装|推薦道具|推荐装备|幸運道具寶箱|幸运装备宝箱|輔助道具|辅助装|竊賊手套|窃贼手套|重鑄器|重铸器|磁性卸除器|拆卸器|坦克道具|物理道具|魔攻道具|\b(?:component|anvil|artifact|radiant|support item|completed item|thief's gloves|reforger|magnetic remover|lucky item chest|recommended item)\b",
        CatOpts);
    private static readonly Regex ItemMediumRegex = new(
        @"獲得\s*\d+\s*(?:件|個|把|副|頂|條|滴).{0,8}(?:道具|裝備|装备|手套|之劍|之刃|魔棒|神盔|腰帶|背心|斗篷|之淚)",
        CatOpts);

    private readonly SemaphoreSlim _installGate = new(1, 1);
    private readonly SemaphoreSlim _iconGate = new(4, 4);
    private string? _resolvedBuild;
    private string IconsDirectory => Path.Combine(Path.GetDirectoryName(path)!, "icons");

    internal sealed record Card(
        string Id,
        string Name,
        string? Description,
        string Locale,
        string? ImageFile = null,
        string? Category = null);

    public bool IsInstalled => File.Exists(path);

    internal static string ClassifyCategory(string id, string name, string? description)
    {
        var combined = string.IsNullOrWhiteSpace(description) ? name : $"{name} {description}";
        if ((!string.IsNullOrEmpty(id) && EmblemIdRegex.IsMatch(id)) ||
            (!string.IsNullOrEmpty(combined) && EmblemTextRegex.IsMatch(combined)))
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

    public async Task InstallAsync(CancellationToken ct = default)
    {
        await _installGate.WaitAsync(ct);
        try
        {
            RejectLinkedPackageFolders();
            MigrateLegacyCatalog();
            if (IsInstalled) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var cards = await DownloadAllLocalesAsync(ct);
            await InstallIconsAsync(cards, ct);
            await SaveCatalogAtomicAsync(cards, ct);
        }
        finally
        {
            _installGate.Release();
        }
    }

    private async Task InstallIconsAsync(IEnumerable<Card> cards, CancellationToken ct)
    {
        var images = cards.Select(card => card.ImageFile).OfType<string>()
            .Where(ValidIconName).Distinct(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(IconsDirectory);
        var build = await ResolveBuildAsync(ct);
        await Parallel.ForEachAsync(images, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (image, token) =>
            {
                var destination = Path.Combine(IconsDirectory, image);
                if (File.Exists(destination)) return;
                try
                {
                    var url = $"https://ddragon.leagueoflegends.com/cdn/{build}/img/tft-augment/{Uri.EscapeDataString(image)}";
                    var data = await Http.GetByteArrayAsync(url, token);
                    if (data.Length > 0) await WriteIconAtomicAsync(destination, data, token);
                }
                catch (HttpRequestException ex) { System.Diagnostics.Debug.WriteLine(ex); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            });
    }

    private void RejectLinkedPackageFolders()
    {
        var plugin = Path.GetDirectoryName(path)!;
        foreach (var dir in new[] { Path.GetDirectoryName(plugin)!, plugin, IconsDirectory })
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
            if (string.IsNullOrWhiteSpace(cards[i].Category))
            {
                cards[i] = cards[i] with
                {
                    Category = ClassifyCategory(cards[i].Id, cards[i].Name, cards[i].Description)
                };
            }
        }
        return cards;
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
                await WriteIconAtomicAsync(targetPath, bytes, ct);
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

    private static async Task WriteIconAtomicAsync(string path, byte[] bytes, CancellationToken ct)
    {
        var stagingPath = path + $".{Guid.NewGuid():N}.download";
        try
        {
            await File.WriteAllBytesAsync(stagingPath, bytes, ct);
            File.Move(stagingPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(stagingPath);
        }
    }

    internal static string Normalize(string text) =>
        string.Concat(text.Normalize(System.Text.NormalizationForm.FormKC)
            .Where(character => char.IsLetterOrDigit(character) || character == '+')).ToLowerInvariant();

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
