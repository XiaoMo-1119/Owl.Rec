using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Windows.Media.Imaging;
using OwlRec.Core.Storage;

namespace OwlRec.Plugin.TftAugments;

/// <summary>Best-effort public static art. No plan, clipboard, or live game IDs enter the download path.</summary>
internal sealed class TftSmitchPlannerPortraits
{
    // Pinned Set 19 (19.1) Riot Data Dragon champion data, whose 94 entries all specify
    // group=tft-champion and icon=id+".png". Five Choko S19 keys use a different exact Riot ID.
    // https://ddragon.leagueoflegends.com/cdn/16.23.1/data/en_US/tft-champion.json
    private const string Build = "16.23.1";
    private const string BaseUrl = "https://ddragon.leagueoflegends.com/cdn/" + Build + "/img/tft-champion/";
    internal const int ConcurrentLimit = 3, MaxPngBytes = 128 * 1024;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(30);
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    private static readonly IReadOnlyDictionary<string, string> Files = BuildIndex();
    private readonly ConcurrentDictionary<string, BitmapSource> _images = new(StringComparer.Ordinal);
    private readonly string[] _localPaths;
    private readonly string _writePath;
    private DateTimeOffset _nextDownload;

    internal TftSmitchPlannerPortraits()
        : this(Path.Combine(AppContext.BaseDirectory, "Plugins", "tft-augments"), new AppPaths().TftCacheDir) { }

    internal TftSmitchPlannerPortraits(string pluginRoot, string userCacheRoot)
    {
        _writePath = Path.Combine(userCacheRoot, "planner-portraits-" + Build);
        _localPaths = [Path.Combine(pluginRoot, "champ-icons"), Path.Combine(userCacheRoot, "champ-icons"), _writePath];
    }

    internal static string? GetFileForUnit(string key) => Files.GetValueOrDefault(key);
    internal static IReadOnlyList<string> KnownIconFiles => Files.Values.Order(StringComparer.Ordinal).ToArray();
    internal BitmapSource? Find(string key) =>
        GetFileForUnit(key) is { } file && _images.TryGetValue(file, out var image) ? image : null;

    internal async Task WarmAsync(Func<bool> canDownload, Action progressed, CancellationToken ct)
    {
        var missing = new List<string>();
        // Work through installed and user download caches first. The path is a pinned icon filename.
        foreach (var batch in KnownIconFiles.Chunk(ConcurrentLimit))
        {
            var changed = false;
            foreach (var file in batch)
            {
                ct.ThrowIfCancellationRequested();
                if (_images.ContainsKey(file)) continue;
                var image = _localPaths.Select(path => TryRead(path, file)).FirstOrDefault(value => value is not null);
                if (image is null) { missing.Add(file); continue; }
                _images[file] = image;
                changed = true;
            }
            if (changed) progressed();
        }
        if (missing.Count == 0 || !MayDownload(canDownload) || !ClaimDownloadAttempt()) return;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(23));
        var consecutivelyEmpty = 0;
        // Fixed full roster order, independent of which units the person imported.
        foreach (var batch in missing.Chunk(ConcurrentLimit))
        {
            if (budget.IsCancellationRequested || !MayDownload(canDownload)) break;
            var completed = await Task.WhenAll(batch.Select(file => DownloadAsync(file, budget.Token))).ConfigureAwait(false);
            if (completed.Any(ok => ok))
            {
                consecutivelyEmpty = 0;
                progressed();
            }
            else if (++consecutivelyEmpty == 3) break;
        }
    }

    private static bool MayDownload(Func<bool> canDownload)
    {
        try { return canDownload(); }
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

    private async Task<bool> DownloadAsync(string file, CancellationToken ct)
    {
        try
        {
            using var response = await Http.GetAsync(BaseUrl + file, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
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
            _images[file] = image;
            SaveValidated(file, bytes);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static BitmapSource? TryRead(string directory, string file)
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
            return Decode(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void SaveValidated(string file, MemoryStream bytes)
    {
        var path = Path.Combine(_writePath, file);
        var temp = Path.Combine(_writePath, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (IsReparsePoint(_writePath) || IsReparsePoint(path)) return;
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

    internal static BitmapSource? Decode(MemoryStream bytes)
    {
        if (bytes.Length is < 32 or > MaxPngBytes) return null;
        var span = bytes.TryGetBuffer(out var buffer) ? buffer.AsSpan() : bytes.ToArray().AsSpan();
        // Probe dimensions before WIC allocates. These icons are squares, never splash images.
        if (!span[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !span.Slice(12, 4).SequenceEqual("IHDR"u8)) return null;
        var width = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(20, 4));
        if (width != height || width is < 32 or > 512) return null;
        try
        {
            bytes.Position = 0;
            var decoder = new PngBitmapDecoder(bytes, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count != 1 || decoder.Frames[0].PixelWidth != width || decoder.Frames[0].PixelHeight != height) return null;
            var image = decoder.Frames[0];
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or InvalidOperationException)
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
}
