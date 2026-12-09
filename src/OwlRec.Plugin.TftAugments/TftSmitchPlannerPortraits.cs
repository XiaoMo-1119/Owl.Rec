using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Windows.Media.Imaging;
using OwlRec.Core.Storage;

namespace OwlRec.Plugin.TftAugments;

/// <summary>Best-effort public static art. No plan, clipboard, or live game IDs enter the download path.</summary>
internal sealed class TftSmitchPlannerPortraits
{
    // Pinned Set 19 (19.1) Riot Data Dragon: use each exact id's compact image.icon
    // when available, rather than image.full's wide splash. Five bundled keys have
    // a different exact Riot ID.
    // https://ddragon.leagueoflegends.com/cdn/16.23.1/data/en_US/tft-champion.json
    private const string Build = "16.23.1";
    private const string BaseUrl = "https://ddragon.leagueoflegends.com/cdn/" + Build + "/img/";
    internal const int ConcurrentLimit = 3, MaxPngBytes = 128 * 1024;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(30);
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        // Fixed idle-only budget below bounds the whole fill; individual CDN
        // header requests occasionally take longer than four seconds.
        Timeout = TimeSpan.FromSeconds(8)
    };

    private static readonly IReadOnlyDictionary<string, string> Files = BuildIndex();
    // Exact bundle trait keys -> Riot 16.23.1 image.full (not English-name URL guesses).
    // https://ddragon.leagueoflegends.com/cdn/16.23.1/data/en_US/tft-trait.json
    private static readonly IReadOnlyDictionary<string, string> TraitFiles = BuildTraitIndex();
    private readonly record struct Art(string File, bool Trait = false);
    private readonly ConcurrentDictionary<Art, BitmapSource> _images = new();
    private readonly string[] _localPaths, _localTraitPaths, _knownSplashPaths;
    private readonly string _writePath;
    private DateTimeOffset _nextDownload;

    internal TftSmitchPlannerPortraits()
        : this(ResolvePluginRoot(AppContext.BaseDirectory), new AppPaths().TftCacheDir) { }

    internal TftSmitchPlannerPortraits(string pluginRoot, string userCacheRoot)
    {
        _writePath = Path.Combine(userCacheRoot, "planner-portraits-" + Build);
        _localPaths = [Path.Combine(pluginRoot, "champ-icons"), Path.Combine(userCacheRoot, "board-portraits-16.24.1"),
            Path.Combine(userCacheRoot, "champ-icons"), _writePath];
        _knownSplashPaths = [Path.Combine(pluginRoot, "champ-icons"), Path.Combine(userCacheRoot, "champ-icons")];
        _localTraitPaths = [Path.Combine(pluginRoot, "trait-icons"), Path.Combine(userCacheRoot, "trait-icons"),
            Path.Combine(_writePath, "traits")];
    }

    internal static string ResolvePluginRoot(string programDirectory)
    {
        var program = new DirectoryInfo(Path.GetFullPath(programDirectory));
        var root = program.Parent is not null && program.Name.Equals("app", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(program.FullName, "owlrec-install-layout.v1")) ? program.Parent : program;
        return Path.Combine(root.FullName, "Plugins", "tft-augments");
    }

    internal static string? GetFileForUnit(string key) => Files.GetValueOrDefault(key);
    internal static string? GetFileForTrait(string key) => TraitFiles.GetValueOrDefault(key);
    internal static IReadOnlyList<string> KnownIconFiles => Files.Values.Order(StringComparer.Ordinal).ToArray();
    internal BitmapSource? Find(string key) =>
        GetFileForUnit(key) is { } file && _images.TryGetValue(new(file), out var image) ? image : null;
    internal BitmapSource? FindTrait(string key) =>
        GetFileForTrait(key) is { } file && _images.TryGetValue(new(file, true), out var image) ? image : null;

    internal bool LoadLocal(TftPlanSearch plan, CancellationToken ct)
    {
        // Live opens only read existing, exact local assets for the authoritative plans.
        // They cannot warm network content or expose a roster/clipboard to a URL.
        var options = plan.DisplayOptions;
        var units = options.SelectMany(o => o.Units.Concat(o.Added).Concat(o.Removed))
            .Select(u => GetFileForUnit(u.Key)).OfType<string>().Select(file => new Art(file));
        var traits = options.SelectMany(o => o.Traits.Concat(o.TraitChanges.Select(c => c.Trait)))
            .Select(t => GetFileForTrait(t.Key)).OfType<string>().Select(file => new Art(file, true));
        var changed = false;
        foreach (var art in units.Concat(traits).Distinct())
        {
            ct.ThrowIfCancellationRequested();
            changed |= TryLoadLocal(art);
        }
        return changed;
    }

    internal Task WarmAsync(Func<bool> canDownload, Action progressed, CancellationToken ct) =>
        WarmAsync(_ => Task.FromResult(canDownload()), progressed, ct);

    internal async Task WarmAsync(Func<CancellationToken, Task<bool>> canDownload, Action progressed, CancellationToken ct)
    {
        var missing = new List<Art>();
        // This fixed, public roster order is independent of imported lineups.
        var all = TraitFiles.Values.Order(StringComparer.Ordinal).Select(file => new Art(file, true))
            .Concat(KnownIconFiles.Select(file => new Art(file)));
        var changed = false;
        foreach (var art in all)
        {
            ct.ThrowIfCancellationRequested();
            changed |= TryLoadLocal(art);
            if (!_images.ContainsKey(art)) missing.Add(art);
        }
        if (changed) progressed();
        if (missing.Count == 0 || !await MayDownload(canDownload, ct).ConfigureAwait(false) || !ClaimDownloadAttempt()) return;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(23));
        var consecutivelyEmpty = 0;
        // Fixed full roster order, independent of which units the person imported.
        foreach (var batch in missing.Chunk(ConcurrentLimit))
        {
            if (budget.IsCancellationRequested || !await MayDownload(canDownload, budget.Token).ConfigureAwait(false)) break;
            var completed = await Task.WhenAll(batch.Select(art => DownloadAsync(art, budget.Token))).ConfigureAwait(false);
            if (completed.Any(ok => ok))
            {
                consecutivelyEmpty = 0;
                progressed();
            }
            else if (++consecutivelyEmpty == 3) break;
        }
    }

    private bool TryLoadLocal(Art art)
    {
        if (_images.ContainsKey(art)) return false;
        var image = (art.Trait ? _localTraitPaths : _localPaths).Select(path => TryRead(path, art.File))
            .FirstOrDefault(value => value is not null);
        // A 19.1 installed catalog can ship only exact-ID rectangular splash crops.
        // Prefer the official square above; never treat a guessed alias as a fallback.
        if (image is null && !art.Trait)
            image = _knownSplashPaths.Select(path => TryRead(path, art.File[..^4] + "_Splash.png", splash: true))
                .FirstOrDefault(value => value is not null);
        return image is not null && _images.TryAdd(art, image);
    }

    private static async Task<bool> MayDownload(Func<CancellationToken, Task<bool>> canDownload, CancellationToken ct)
    {
        try { return !ct.IsCancellationRequested && await canDownload(ct).ConfigureAwait(false); }
        catch (Exception) { return false; }
    }

    private bool ClaimDownloadAttempt()
    {
        var now = DateTimeOffset.UtcNow;
        if (_nextDownload > now) return false;
        var stamp = Path.Combine(_writePath, ".checked");
        try
        {
            Directory.CreateDirectory(_writePath);
            if (IsReparsePoint(_writePath) || IsReparsePoint(stamp)) return false;
            if (File.Exists(stamp) && new FileInfo(stamp).Length <= 60 &&
                DateTimeOffset.TryParseExact(File.ReadAllText(stamp), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var last) && last <= now && now - last < RetryDelay)
            {
                _nextDownload = last + RetryDelay;
                return false;
            }
            File.WriteAllText(stamp, now.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        _nextDownload = now + RetryDelay;
        return true;
    }

    private async Task<bool> DownloadAsync(Art art, CancellationToken ct)
    {
        try
        {
            var folder = art.Trait ? "tft-trait/" : "tft-champion/";
            using var response = await Http.GetAsync(BaseUrl + folder + art.File, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "image/png" ||
                response.Content.Headers.ContentLength is > MaxPngBytes) return false;
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readTimeout.CancelAfter(TimeSpan.FromSeconds(4));
            await using var input = await response.Content.ReadAsStreamAsync(readTimeout.Token).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            for (int count; (count = await input.ReadAsync(buffer, readTimeout.Token).ConfigureAwait(false)) != 0;)
            {
                if (bytes.Length + count > MaxPngBytes) return false;
                bytes.Write(buffer, 0, count);
            }
            if (Decode(bytes) is not { } image) return false;
            ct.ThrowIfCancellationRequested();
            _images[art] = image;
            SaveValidated(art, bytes);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static BitmapSource? TryRead(string directory, string file, bool splash = false)
    {
        var path = Path.Combine(directory, file);
        try
        {
            if (!File.Exists(path) || IsReparsePoint(directory) || IsReparsePoint(path)) return null;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is < 32 or > MaxPngBytes) return null;
            var data = new byte[input.Length];
            input.ReadExactly(data);
            using var bytes = new MemoryStream(data);
            return Decode(bytes, splash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void SaveValidated(Art art, MemoryStream bytes)
    {
        var directory = art.Trait ? Path.Combine(_writePath, "traits") : _writePath;
        var path = Path.Combine(directory, art.File);
        var temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (IsReparsePoint(_writePath) || IsReparsePoint(directory) || IsReparsePoint(path)) return;
            Directory.CreateDirectory(directory);
            using (var data = new FileStream(temp, FileMode.CreateNew)) bytes.WriteTo(data);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsReparsePoint(string path) =>
        (Directory.Exists(path) || File.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    internal static BitmapSource? Decode(MemoryStream bytes, bool splash = false)
    {
        if (bytes.Length is < 32 or > MaxPngBytes) return null;
        var span = bytes.TryGetBuffer(out var buffer) ? buffer.AsSpan() : bytes.ToArray().AsSpan();
        // Probe dimensions before WIC allocates. Only an exact local splash can be rectangular.
        if (!span[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !span.Slice(12, 4).SequenceEqual("IHDR"u8)) return null;
        var width = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(20, 4));
        if (width is < 32 or > 512 || height is < 32 or > 512 ||
            (splash ? width < height || width > 3 * height : width != height)) return null;
        try
        {
            bytes.Position = 0;
            var decoder = new PngBitmapDecoder(bytes, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count != 1 || decoder.Frames[0].PixelWidth != width || decoder.Frames[0].PixelHeight != height) return null;
            BitmapSource image = decoder.Frames[0];
            if (width != height)
                image = new CroppedBitmap(image, new System.Windows.Int32Rect((int)((width - height) / 2), 0, (int)height, (int)height));
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or InvalidOperationException or
            FormatException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> BuildIndex()
    {
        const string standard = """
            AkaliKDA Alistar Alune Amumu Annie Aphelios Ashe Aurora Bard BaronNashor Braum Briar Camille
            Draven DrMundo Ekko Elise Evelynn Ezreal Galio Garen Gnar Gragas Graves Gwen Illaoi Janna
            Jax Jhin Jinx Karthus Katarina Kayle Kayn Kennen Kobuko KSante LeeSin Leona Lillia Locke Lucian
            Lulu Lux Malzahar Mel MissFortune Mordekaiser Nasus Neeko Nidalee Olaf Pyke Qiyana Rakan Rell
            RenataGlasc Renekton Samira Senna Sett Shyvana Smeech Sona Swain Syndra Taliyah Taric Teemo Thresh
            Tibbers Tristana TwistedFate Varus Vayne Vi Viego Vladimir Wukong Xayah Yasuo Yone Yorick Yunara
            Yuumi Zac Zeri Ziggs Zoe
            """;
        var result = standard.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(key => key, key => $"DA_{key}19.png", StringComparer.Ordinal);
        result.Add("Ahri", "DA_19_Ahri.png");
        result.Add("AkaliTrueDamage", "DA_Akali_TrueDamage19.png");
        result.Add("KaiSa", "DA_Kaisa19.png");
        result.Add("NunuWillump", "DA_Nunu19.png");
        result.Add("Seraphine", "DA_Seraphine19_Indie.png");
        return result;
    }

    private static Dictionary<string, string> BuildTraitIndex()
    {
        const string standard = "Arcanist Bodyguard Choreographer EDM Encore Frontman Heartsteel Hitmaker IonicSpark Jazz Juggernaut KDA Manager Pentakill Prodigy Renegade Swiftstriker Trickshot TrueDamage";
        var files = standard.Split(' ').ToDictionary(key => key, key => $"DA_{key}19.png", StringComparer.Ordinal);
        files.Add("BeachPop", "DA_OceanSong19.png");
        files.Add("Classical", "DA_Virtuosos19.png");
        files.Add("GuFeng", "DA_Heavenscale19.png");
        files.Add("Hyperpop", "DA_GlitterBomb19.png");
        files.Add("ILLBEATS", "DA_Illbeats19.png");
        files.Add("RAndB", "DA_RnB19.png");
        files.Add("Rock", "DA_DemonVision19.png");
        files.Add("Slayer", "DA_Mosher19.png");
        return files;
    }
}
