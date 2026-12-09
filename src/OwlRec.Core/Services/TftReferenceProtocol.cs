using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace OwlRec.Core.Services;

// Only inert display text and structured rows cross this boundary, never paths,
// asset URLs, markup, scripts, OCR rules, assemblies, or update instructions.
public sealed record TftReferenceText(string Name, string Description);
public sealed record TftReferenceEntry(string Id, IReadOnlyDictionary<string, TftReferenceText> Locales);
public sealed record TftReferenceEffectRow(int At, IReadOnlyList<string> Values);
public sealed record TftReferenceNote(string Label, string Text);
public sealed record TftReferenceEffects(string Intro, string Basis, IReadOnlyList<string> Columns,
    IReadOnlyList<TftReferenceEffectRow> Rows, IReadOnlyList<TftReferenceNote> Notes);
public sealed record TftReferenceTraitText(string Description, IReadOnlyList<int> Breakpoints, TftReferenceEffects? Effects);
public sealed record TftReferenceTrait(string Id, IReadOnlyDictionary<string, TftReferenceTraitText> Locales);
public sealed record TftReferencePack(int Schema, string Channel, int SetNumber, string GamePatch, int Revision,
    IReadOnlyList<TftReferenceTrait> Traits, IReadOnlyList<TftReferenceEntry> Champions, IReadOnlyList<TftReferenceEntry> Augments);
internal sealed record TftReferenceManifest(int Schema, string Channel, int SetNumber, string GamePatch,
    int Revision, long Size, string Sha256);

internal static class TftReferenceProtocol
{
    internal const string Channel = "owlrec-tft-reference-v1";
    internal const int MaxManifestBytes = 2048, MaxPackBytes = 4 * 1024 * 1024, SignatureBytes = 64;
    private static readonly string[] Languages = ["en", "zh-TW", "zh-CN"];
    private static readonly HashSet<string> ReservedIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "__proto__", "prototype", "constructor", "toString", "toLocaleString", "valueOf", "hasOwnProperty",
        "isPrototypeOf", "propertyIsEnumerable", "__defineGetter__", "__defineSetter__", "__lookupGetter__", "__lookupSetter__"
    };
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 12 };

    internal static bool IsScope(int setNumber, string? gamePatch)
    {
        if (setNumber is < 1 or > 999 || gamePatch is not { Length: >= 3 and <= 7 }) return false;
        var split = gamePatch.Split('.');
        return split.Length == 2 && split.All(p => p.Length is >= 1 and <= 3 && p[0] != '0' && p.All(char.IsAsciiDigit));
    }

    internal static TftReferenceManifest ParseManifest(byte[] manifest, byte[] signature, byte[] publicKey,
        int setNumber, string gamePatch)
    {
        Require(IsScope(setNumber, gamePatch) && manifest.Length is > 0 and <= MaxManifestBytes &&
                signature.Length == SignatureBytes && publicKey.Length is > 0 and <= 256, "Invalid signed index envelope.");
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(publicKey, out var used);
        Require(used == publicKey.Length && verifier.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7" &&
                verifier.VerifyData(manifest, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation),
            "Reference index signature is not trusted.");
        using var doc = JsonDocument.Parse(manifest, Options);
        var root = doc.RootElement;
        Fields(root, ["schema", "channel", "setNumber", "gamePatch", "revision", "size", "sha256"]);
        var header = Header(root);
        var size = Integer(root.GetProperty("size"), 1, MaxPackBytes);
        var digest = Text(root.GetProperty("sha256"), 64);
        Require(header.Set == setNumber && header.Patch == gamePatch && digest.Length == 64 && digest.All(char.IsAsciiHexDigit),
            "Reference index scope or digest mismatch.");
        return new(1, Channel, setNumber, gamePatch, header.Revision, size, digest);
    }

    internal static TftReferencePack ParsePack(byte[] catalog, TftReferenceManifest manifest)
    {
        Require(catalog.Length == manifest.Size && catalog.Length is > 0 and <= MaxPackBytes &&
                string.Equals(Convert.ToHexString(SHA256.HashData(catalog)), manifest.Sha256, StringComparison.OrdinalIgnoreCase),
            "Reference payload does not match the signed index.");
        var pack = InspectUnsignedForPreparation(catalog);
        Require(pack.SetNumber == manifest.SetNumber && pack.GamePatch == manifest.GamePatch && pack.Revision == manifest.Revision,
            "Reference payload scope or revision mismatch.");
        return pack;
    }

    // Used by the offline release preparer BEFORE signing, not a runtime trust entry point.
    internal static TftReferencePack InspectUnsignedForPreparation(byte[] catalog)
    {
        Require(catalog.Length is > 0 and <= MaxPackBytes, "Invalid reference payload size.");
        using var doc = JsonDocument.Parse(catalog, Options);
        var root = doc.RootElement;
        Fields(root, ["schema", "channel", "setNumber", "gamePatch", "revision", "traits", "champions", "augments"]);
        var header = Header(root);
        var traits = Entries(root.GetProperty("traits"), 256, (id, locales) =>
            new TftReferenceTrait(id, ParseLocales(locales, TraitText)));
        var champions = Entries(root.GetProperty("champions"), 512, Entry);
        var augments = Entries(root.GetProperty("augments"), 2048, Entry, allowAugmentPlus: true);
        return new(1, Channel, header.Set, header.Patch, header.Revision, traits, champions, augments);
    }

    private static (int Set, string Patch, int Revision) Header(JsonElement root)
    {
        var set = Integer(root.GetProperty("setNumber"), 1, 999);
        var patch = Text(root.GetProperty("gamePatch"), 7);
        Require(Integer(root.GetProperty("schema"), 1, 1) == 1 &&
                Text(root.GetProperty("channel"), 64) == Channel && IsScope(set, patch), "Unsupported catalog protocol/scope.");
        return (set, patch, Integer(root.GetProperty("revision"), 1, int.MaxValue));
    }

    private static TftReferenceEntry Entry(string id, JsonElement locales) => new(id, ParseLocales(locales, value =>
    {
        Fields(value, ["name", "description"]);
        return new TftReferenceText(Text(value.GetProperty("name"), 160), Text(value.GetProperty("description"), 4096));
    }));

    private static IReadOnlyList<T> Entries<T>(JsonElement array, int max, Func<string, JsonElement, T> parse, bool allowAugmentPlus = false)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return List(array, 1, max, row =>
        {
            Fields(row, ["id", "locales"]);
            var id = Text(row.GetProperty("id"), 120);
            // An official augment can have a distinct + variant. Keep its
            // exact ID for lookup; neither it nor any ID is a path segment.
            var stem = allowAugmentPlus && id.EndsWith('+') ? id[..^1] : id;
            Require(stem.Length > 0 && stem.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && !ReservedIds.Contains(stem) && ids.Add(id),
                "Invalid or duplicate reference ID.");
            return parse(id, row.GetProperty("locales"));
        });
    }

    private static IReadOnlyDictionary<string, T> ParseLocales<T>(JsonElement locales, Func<JsonElement, T> parse)
    {
        Fields(locales, Languages);
        return Languages.ToDictionary(language => language, language => parse(locales.GetProperty(language)), StringComparer.Ordinal);
    }

    private static TftReferenceTraitText TraitText(JsonElement value)
    {
        Fields(value, ["description", "breakpoints"], "effects");
        var points = List(value.GetProperty("breakpoints"), 0, 32, x => Integer(x, 1, 999));
        Require(points.Zip(points.Skip(1)).All(p => p.First < p.Second), "Unordered or duplicate trait breakpoints.");
        var effects = value.TryGetProperty("effects", out var e) ? Effects(e) : null;
        return new(Text(value.GetProperty("description"), 4096), points, effects);
    }

    private static TftReferenceEffects Effects(JsonElement e)
    {
        Fields(e, ["intro", "basis", "columns", "rows", "notes"]);
        var basis = Text(e.GetProperty("basis"), 16);
        Require(basis is "units" or "stars" or "unique" or "related", "Invalid trait effect basis.");
        var columns = List(e.GetProperty("columns"), 0, 8, x => Text(x, 160));
        var rows = List(e.GetProperty("rows"), 0, 32, r =>
        {
            Fields(r, ["at", "values"]);
            Require(columns.Count > 0, "Effect rows require columns.");
            return new TftReferenceEffectRow(Integer(r.GetProperty("at"), 1, 999),
                List(r.GetProperty("values"), columns.Count, columns.Count, x => Text(x, 1024)));
        });
        Require(rows.Zip(rows.Skip(1)).All(p => p.First.At < p.Second.At), "Unordered or duplicate trait tiers.");
        var notes = List(e.GetProperty("notes"), 0, 24, n =>
        {
            Fields(n, ["label", "text"]);
            return new TftReferenceNote(Text(n.GetProperty("label"), 160), Text(n.GetProperty("text"), 2048));
        });
        return new(Text(e.GetProperty("intro"), 4096, allowEmpty: true), basis, columns, rows, notes);
    }

    private static List<T> List<T>(JsonElement array, int min, int max, Func<JsonElement, T> parse)
    {
        Require(array.ValueKind == JsonValueKind.Array && array.GetArrayLength() >= min && array.GetArrayLength() <= max,
            "Invalid reference list length.");
        return array.EnumerateArray().Select(parse).ToList();
    }

    private static void Fields(JsonElement obj, string[] required, string? optional = null)
    {
        Require(obj.ValueKind == JsonValueKind.Object, "Expected a reference object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
        {
            string name;
            try { name = p.Name; }
            catch (InvalidOperationException ex) { throw new InvalidDataException("Invalid Unicode in reference key.", ex); }
            Require((Array.IndexOf(required, name) >= 0 || name == optional) && seen.Add(name), "Unknown or duplicate reference property.");
        }
        Require(required.All(seen.Contains), "Missing reference property.");
    }

    private static string Text(JsonElement value, int max, bool allowEmpty = false)
    {
        Require(value.ValueKind == JsonValueKind.String, "Expected plain reference text.");
        string s;
        try { s = value.GetString()!; }
        catch (InvalidOperationException ex) { throw new InvalidDataException("Invalid Unicode in reference text.", ex); }
        Require(s.Length <= max && (allowEmpty && s.Length == 0 || !string.IsNullOrWhiteSpace(s)) &&
                !s.Any(c => c is '<' or '>' || char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) &&
                !s.Contains("://", StringComparison.Ordinal) && !s.Contains("www.", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("javascript:", StringComparison.OrdinalIgnoreCase) && !s.Contains("file:", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("data:", StringComparison.OrdinalIgnoreCase), "Invalid plain reference text.");
        return s;
    }

    private static int Integer(JsonElement value, int min, int max)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var n) || n < min || n > max)
            throw new InvalidDataException("Invalid reference integer.");
        return n;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
