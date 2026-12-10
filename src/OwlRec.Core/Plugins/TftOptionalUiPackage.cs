using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OwlRec.Core.Plugins;

public sealed class TftOptionalUiAsset
{
    private readonly byte[] _bytes;
    public string ContentType { get; }
    public int Length => _bytes.Length;

    internal TftOptionalUiAsset(string contentType, byte[] bytes) => (ContentType, _bytes) = (contentType, bytes);
    public Stream OpenRead() => new MemoryStream(_bytes, writable: false);
}

// This is a closed mapping from a trusted, installed base build's descriptor to
// embedded bytes in its verified optional DLL, not a plugin directory or file API.
internal sealed class TftOptionalUiPackage
{
    internal const string AssetFolder = "assets/tft-optional/";
    internal const string ManifestResource = "OwlRec.TftUi.Manifest.json";
    internal const string StableScript = AssetFolder + "owl-tft-ui-entry-v1.js";
    internal const string StableStyle = AssetFolder + "owl-tft-ui-entry-v1.css";
    private const string AssetResourcePrefix = "OwlRec.TftUi.Asset.";
    private const int MaxManifestBytes = 65536;
    private const int MaxAssetBytes = 4 * 1024 * 1024;
    private const int MaxPackageBytes = 12 * 1024 * 1024;
    private static readonly Regex AssetPathPattern = new(
        @"\Aassets/tft-optional/owl-tft-ui-[A-Za-z0-9_-]{8,32}\.(?:js|css)\z", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 6
    };
    private readonly Dictionary<string, TftOptionalUiAsset> _assets;

    private sealed record Descriptor(int Schema, string? AppVersion, AssetDescriptor?[]? Files);
    private sealed record AssetDescriptor(string? Path, string? Resource, string? ContentType, int Size, string? Sha256);

    private TftOptionalUiPackage(Dictionary<string, TftOptionalUiAsset> assets) => _assets = assets;

    internal static bool IsAssetPath(string? path) => path is { Length: < 100 } && AssetPathPattern.IsMatch(path);

    internal TftOptionalUiAsset? Find(string path) => _assets.GetValueOrDefault(path);

    internal static TftOptionalUiPackage? Read(string trustedDescriptorPath, Assembly verifiedAssembly, string appVersion, string? signedReplacementSha = null)
    {
        if (!File.Exists(trustedDescriptorPath) || File.GetAttributes(trustedDescriptorPath).HasFlag(FileAttributes.ReparsePoint)) return null;
        using var descriptor = File.OpenRead(trustedDescriptorPath);
        return Read(descriptor, verifiedAssembly.GetManifestResourceStream, appVersion, signedReplacementSha);
    }

    internal static TftOptionalUiPackage? Read(Stream trustedDescriptor, Func<string, Stream?> openEmbedded, string appVersion, string? signedReplacementSha = null)
    {
        if (string.IsNullOrWhiteSpace(appVersion) || ReadBounded(trustedDescriptor, MaxManifestBytes) is not { } trustedBytes) return null;
        using var pluginDescriptor = openEmbedded(ManifestResource);
        if (pluginDescriptor is null || ReadBounded(pluginDescriptor, MaxManifestBytes) is not { } pluginBytes) return null;

        if (signedReplacementSha is null)
        {
            if (!trustedBytes.AsSpan().SequenceEqual(pluginBytes)) return null;
        }
        else if (!SupportsSignedReplacement(trustedBytes, appVersion) ||
            !SupportsSignedReplacement(pluginBytes, appVersion) ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(pluginBytes)), signedReplacementSha, StringComparison.OrdinalIgnoreCase))
            return null;

        var descriptor = ParseDescriptor(pluginBytes);
        if (descriptor is not { Schema: 1, Files.Length: > 0 and <= 32 } ||
            !string.Equals(descriptor.AppVersion, appVersion, StringComparison.Ordinal)) return null;

        var assets = new Dictionary<string, TftOptionalUiAsset>(StringComparer.Ordinal);
        var total = 0;
        var hasJavaScript = false;
        foreach (var entry in descriptor.Files)
        {
            if (entry?.Path is not { } path || !IsAssetPath(path) || assets.ContainsKey(path) ||
                entry.Size <= 0 || entry.Size > MaxAssetBytes || (total += entry.Size) > MaxPackageBytes ||
                entry.Sha256 is not { Length: 64 } || !entry.Sha256.All(Uri.IsHexDigit)) return null;

            var javascript = path.EndsWith(".js", StringComparison.Ordinal);
            var contentType = javascript ? "text/javascript; charset=utf-8" : "text/css; charset=utf-8";
            var resource = AssetResourcePrefix + path[AssetFolder.Length..];
            if (!string.Equals(entry.Resource, resource, StringComparison.Ordinal) ||
                !string.Equals(entry.ContentType, contentType, StringComparison.Ordinal)) return null;

            using var payload = openEmbedded(resource);
            if (payload is null || payload.Length != entry.Size || ReadBounded(payload, entry.Size) is not { } bytes ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), entry.Sha256, StringComparison.OrdinalIgnoreCase)) return null;
            hasJavaScript |= javascript;
            assets.Add(path, new TftOptionalUiAsset(contentType, bytes));
        }
        return hasJavaScript ? new TftOptionalUiPackage(assets) : null;
    }

    // A future host opts in by shipping these exact URL aliases. Legacy hashed
    // descriptors can never admit replacement UI, even with a valid DLL signature.
    internal static bool SupportsSignedReplacement(byte[] bytes, string appVersion) =>
        ParseDescriptor(bytes) is { Schema: 1, Files.Length: 2 } descriptor &&
        descriptor.AppVersion == appVersion &&
        descriptor.Files.Count(file => file?.Path == StableScript) == 1 &&
        descriptor.Files.Count(file => file?.Path == StableStyle) == 1;

    private static Descriptor? ParseDescriptor(byte[] bytes)
    {
        try
        {
            using var raw = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 6 });
            if (!UniqueProperties(raw.RootElement)) return null;
            return JsonSerializer.Deserialize<Descriptor>(bytes, JsonOptions);
        }
        catch (JsonException) { return null; }
    }

    private static bool UniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array) return element.EnumerateArray().All(UniqueProperties);
        if (element.ValueKind != JsonValueKind.Object) return true;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return element.EnumerateObject().All(property => names.Add(property.Name) && UniqueProperties(property.Value));
    }

    private static byte[]? ReadBounded(Stream stream, int maxBytes)
    {
        if (!stream.CanSeek || stream.Length is <= 0 || stream.Length > maxBytes) return null;
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return stream.ReadByte() < 0 ? bytes : null;
    }
}
