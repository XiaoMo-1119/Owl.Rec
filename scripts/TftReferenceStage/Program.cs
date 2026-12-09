using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using OwlRec.Core.Services;

namespace OwlRec.ReferenceStage;

// Offline only. Release builds contain a public verifier, never key-generation,
// private-key selection, signing, feed publication, or app installation code.
internal static partial class Program
{
    internal static int Main(string[] args)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("OwlRec.ReferenceStage.PublicKey");
        if (resource == null || resource.Length is < 1 or > 256) return 1;
        using var mem = new MemoryStream();
        resource.CopyTo(mem);
        return Run(args, mem.ToArray());
    }

    internal static int Run(string[] args, byte[] trustedSpki)
    {
        try
        {
            if (args is ["assemble", var reviewed, var exported, var newCatalog])
                return Assemble(reviewed, exported, newCatalog);
            if (args is not (["prepare", _, _] or ["prepare", _, _, _] or
                             ["stage", _, _, _, _] or ["stage", _, _, _, _, _]))
                throw new InvalidDataException("Expected: prepare CATALOG NEW_DIR [PREVIOUS_SCOPE_DIR] | stage CATALOG MANIFEST SIGNATURE NEW_DIR [PREVIOUS_SCOPE_DIR]");

            var prepare = args[0] == "prepare";
            var catalogBytes = Read(args[1], TftReferenceProtocol.MaxPackBytes);
            var pack = TftReferenceProtocol.InspectUnsignedForPreparation(catalogBytes);
            var target = Path.GetFullPath(args[prepare ? 2 : 4]);
            var parent = Directory.GetParent(target) ?? throw new IOException("A new staging directory is required.");
            SafeAncestors(parent.FullName);
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("The staging destination already exists.");
            var previous = args.Length == (prepare ? 4 : 6) ? args[^1] : null;
            ValidatePrevious(pack, previous, trustedSpki);

            var expected = new TftReferenceManifest(1, TftReferenceProtocol.Channel, pack.SetNumber, pack.GamePatch,
                pack.Revision, catalogBytes.LongLength, Convert.ToHexString(SHA256.HashData(catalogBytes)));
            var generatedIndex = JsonSerializer.SerializeToUtf8Bytes(expected, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var index = prepare ? generatedIndex : Read(args[2], TftReferenceProtocol.MaxManifestBytes);
            var signature = prepare ? null : Read(args[3], TftReferenceProtocol.SignatureBytes);
            if (!prepare)
            {
                // The digest binds exact bytes, not a reserialized equivalent payload.
                var verified = TftReferenceProtocol.ParseManifest(index, signature!, trustedSpki, pack.SetNumber, pack.GamePatch);
                TftReferenceProtocol.ParsePack(catalogBytes, verified);
            }

            // A failed verification never creates a staging destination. Prepare
            // and verified stage are each exposed by a single no-replace rename.
            var tmp = Path.Combine(parent.FullName, ".owl-reference-stage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                if (prepare)
                    File.WriteAllBytes(Path.Combine(tmp, "manifest-to-sign.json"), index);
                else
                {
                    var leaf = Path.Combine(tmp, "v1", "sets", pack.SetNumber.ToString(CultureInfo.InvariantCulture), "patches", pack.GamePatch);
                    var revision = Path.Combine(leaf, "revisions", pack.Revision.ToString(CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(revision);
                    File.WriteAllBytes(Path.Combine(revision, "catalog.json"), catalogBytes);
                    File.WriteAllBytes(Path.Combine(leaf, "manifest.sig"), signature!);
                    File.WriteAllBytes(Path.Combine(leaf, "manifest.json"), index);
                }
                Directory.Move(tmp, target);
            }
            finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); }

            Console.WriteLine($"{(prepare ? "Prepared unsigned manifest" : "Verified staged feed tree")} for set {pack.SetNumber}, client patch {pack.GamePatch}, revision {pack.Revision}; SHA256 {expected.Sha256}. Nothing published.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                                      CryptographicException or JsonException or InvalidOperationException or ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine("Not staged: " + ex.Message);
            return 1;
        }
    }

    private static void ValidatePrevious(TftReferencePack pack, string? previous, byte[] trustedSpki)
    {
        if (previous == null && pack.Revision == 1) return;
        if (previous == null || pack.Revision == 1)
            throw new InvalidDataException("Revision 1 requires no predecessor. Later revisions require the previous published scope directory.");
        var index = TftReferenceProtocol.ParseManifest(Read(Path.Combine(previous, "manifest.json"), TftReferenceProtocol.MaxManifestBytes),
            Read(Path.Combine(previous, "manifest.sig"), TftReferenceProtocol.SignatureBytes), trustedSpki, pack.SetNumber, pack.GamePatch);
        if ((long)index.Revision + 1 != pack.Revision) throw new InvalidDataException("Revision must advance by one in the same client patch.");
        TftReferenceProtocol.ParsePack(Read(Path.Combine(previous, "revisions", index.Revision.ToString(CultureInfo.InvariantCulture), "catalog.json"),
            TftReferenceProtocol.MaxPackBytes), index);
    }

    private static byte[] Read(string path, int max)
    {
        path = Path.GetFullPath(path);
        SafeAncestors(Path.GetDirectoryName(path) ?? throw new IOException("Invalid input path."));
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            throw new IOException("An ordinary file is required.");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length < 1 || input.Length > max) throw new InvalidDataException("Input length exceeds its bounds.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new IOException("Input changed during the read.");
        return bytes;
    }

    private static void SafeAncestors(string directory)
    {
        for (var d = new DirectoryInfo(directory); d != null; d = d.Parent)
            if (!d.Exists || (d.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Use an existing ordinary local directory, not a link.");
    }
}
