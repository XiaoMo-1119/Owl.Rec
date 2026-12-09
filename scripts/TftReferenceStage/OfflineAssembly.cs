using System.Security.Cryptography;
using System.Text.Json;
using OwlRec.Core.Services;

namespace OwlRec.ReferenceStage;

internal static partial class Program
{
    private const string CuratedSource = "riot-tft-set19-19.1-dec8";
    // Direct imports in the Node exporter serialize a deterministic reviewed
    // snapshot. Don't trust 50 arbitrary rows just because they carry this label.
    private const string CuratedExportSha256 = "1E5C0EF15BC99B9FDEBC02ECCA4799C0A051C523FA2E7642DC9C19ABF3A2A2FA";

    // The maintainer supplies reviewed, already-localized names/descriptions and
    // explicitly identifies the compatible client patch. No patch conversion,
    // web scraping, ID guessing, or machine translation takes place here.
    private static int Assemble(string reviewedPath, string exportedPath, string target)
    {
        var reviewedBytes = Read(reviewedPath, TftReferenceProtocol.MaxPackBytes);
        var exportedBytes = Read(exportedPath, TftReferenceProtocol.MaxPackBytes);
        if (Convert.ToHexString(SHA256.HashData(exportedBytes)) != CuratedExportSha256)
            throw new InvalidDataException("Curated trait export differs from the reviewed baseline; re-export or review the new source.");
        using var review = JsonDocument.Parse(reviewedBytes, new JsonDocumentOptions { MaxDepth = 12 });
        using var exported = JsonDocument.Parse(exportedBytes, new JsonDocumentOptions { MaxDepth = 12 });
        var root = review.RootElement;
        var stock = exported.RootElement;
        ExactFields(root, "setNumber", "gamePatch", "revision", "compatibility", "champions", "augments");
        ExactFields(stock, "schema", "source", "traits");
        var scope = root.GetProperty("compatibility");
        ExactFields(scope, "traitsSource", "clientPatchEvidence", "championsSource", "augmentsSource", "reviewed");
        if (root.GetProperty("setNumber").GetInt32() != 19 || stock.GetProperty("schema").GetInt32() != 1 ||
            stock.GetProperty("source").GetString() != CuratedSource || scope.GetProperty("traitsSource").GetString() != CuratedSource ||
            scope.GetProperty("reviewed").ValueKind != JsonValueKind.True || stock.GetProperty("traits").GetArrayLength() != 50)
            throw new InvalidDataException("Expected the exact reviewed Set 19 source export and explicit compatibility review.");
        foreach (var name in new[] { "clientPatchEvidence", "championsSource", "augmentsSource" })
        {
            var evidence = scope.GetProperty(name).GetString();
            if (evidence is not { Length: >= 1 and <= 1024 } || string.IsNullOrWhiteSpace(evidence) ||
                evidence.Any(char.IsControl))
                throw new InvalidDataException("Record review evidence for client-patch compatibility, champions and augments.");
        }
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", 1);
            writer.WriteString("channel", TftReferenceProtocol.Channel);
            foreach (var key in new[] { "setNumber", "gamePatch", "revision" }) root.GetProperty(key).WriteProperty(writer, key);
            stock.GetProperty("traits").WriteProperty(writer, "traits");
            root.GetProperty("champions").WriteProperty(writer, "champions");
            root.GetProperty("augments").WriteProperty(writer, "augments");
            writer.WriteEndObject();
        }
        var bytes = output.ToArray();
        var pack = TftReferenceProtocol.InspectUnsignedForPreparation(bytes);
        target = Path.GetFullPath(target);
        SafeAncestors(Path.GetDirectoryName(target) ?? throw new IOException("A new output file is required."));
        // Named .json to prevent accidental replacement of a program or source file.
        if (!target.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Expected a new JSON output file.");
        using (var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(bytes);
        Console.WriteLine($"Assembled reviewed text for set {pack.SetNumber}, client patch {pack.GamePatch}, revision {pack.Revision}: " +
            $"{pack.Traits.Count} traits, {pack.Champions.Count} champions, {pack.Augments.Count} augments. " +
            $"SHA256 {Convert.ToHexString(SHA256.HashData(bytes))}. Unsigned; nothing published.");
        return 0;
    }

    private static void ExactFields(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid reviewed input.");
        var keys = new HashSet<string>(names, StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
            if (!keys.Remove(p.Name)) throw new InvalidDataException("Unknown or duplicate reviewed input field.");
        if (keys.Count != 0) throw new InvalidDataException("Missing reviewed input field.");
    }

    private static void WriteProperty(this JsonElement value, Utf8JsonWriter writer, string name)
    {
        writer.WritePropertyName(name);
        value.WriteTo(writer);
    }
}
