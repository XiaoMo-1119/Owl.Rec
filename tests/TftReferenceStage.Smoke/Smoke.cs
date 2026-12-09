using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OwlRec.Core.Services;
using OwlRec.ReferenceStage;

internal static class Smoke
{
    internal static int Main(string[] args)
    {
        var workspace = Directory.CreateTempSubdirectory("owl-reference-fixture-").FullName;
        try { return Test(workspace, args is [var exported] ? exported : null); }
        finally { Directory.Delete(workspace, recursive: true); }
    }

    private static int Test(string dir, string? exported)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); // ephemeral process-local fixture
        var spki = key.ExportSubjectPublicKeyInfo();
        var fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixture-only.json"));
        var catalog = Path.Combine(dir, "catalog.json");
        File.WriteAllText(catalog, fixture);
        int count = 0;
        void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException(description);
            count++;
        }
        string Prepare(int rev, string? prev = null)
        {
            var output = Path.Combine(dir, "unsigned" + rev);
            var args = new List<string> { "prepare", catalog, output };
            if (prev != null) args.Add(prev);
            Check(Program.Run([..args], spki) == 0, "Prepare failed.");
            Check(Directory.GetFiles(output).Length == 1, "Prepare emitted unverified feed.");
            return Path.Combine(output, "manifest-to-sign.json");
        }
        string Sign(string manifest)
        {
            var signature = manifest + ".fixture-signature";
            File.WriteAllBytes(signature, key.SignData(File.ReadAllBytes(manifest), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            return signature;
        }
        string Stage(int rev, string manifest, string sig, string? prev = null)
        {
            var output = Path.Combine(dir, "stage" + rev);
            var args = new List<string> { "stage", catalog, manifest, sig, output };
            if (prev != null) args.Add(prev);
            Check(Program.Run([..args], spki) == 0, "Stage failed.");
            Check(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Count() == 3, "Unexpected files staged.");
            var scope = Path.Combine(output, "v1", "sets", "19", "patches", "16.24");
            var index = TftReferenceProtocol.ParseManifest(File.ReadAllBytes(Path.Combine(scope, "manifest.json")),
                File.ReadAllBytes(Path.Combine(scope, "manifest.sig")), spki, 19, "16.24");
            var pack = TftReferenceProtocol.ParsePack(File.ReadAllBytes(Path.Combine(scope, "revisions", rev.ToString(), "catalog.json")), index);
            Check(pack.Revision == rev && pack.Traits.Count == 1 && pack.Champions.Count == 1 && pack.Augments.Count == 1, "Invalid round trip.");
            return scope;
        }
        var oldIndex = Prepare(1);
        var oldSig = Sign(oldIndex);
        var firstScope = Stage(1, oldIndex, oldSig);
        var next = JsonNode.Parse(fixture)!.AsObject();
        next["revision"] = 2;
        next["champions"]![0]!["locales"]!["en"]!["description"] = "Second signed fixture revision.";
        File.WriteAllText(catalog, next.ToJsonString());
        var index2 = Prepare(2, firstScope);
        var sig2 = Sign(index2);
        var secondScope = Stage(2, index2, sig2, firstScope);
        Check(File.Exists(Path.Combine(firstScope, "revisions", "1", "catalog.json")), "Prior pack overwritten.");
        var refused = Path.Combine(dir, "refused");
        void Refuse(params string[] args) => Check(Program.Run(args, spki) != 0 && !Directory.Exists(refused), "Unsafe stage succeeded.");
        Refuse("prepare", catalog, refused);
        Refuse("stage", catalog, index2, oldSig, refused, firstScope);
        Refuse("stage", catalog, index2, sig2, refused, secondScope);
        var fakeIndex = Path.Combine(dir, "changed.json");
        File.WriteAllBytes(fakeIndex, [..File.ReadAllBytes(index2), 32]);
        Refuse("stage", catalog, fakeIndex, sig2, refused, firstScope);
        File.AppendAllText(catalog, " ");
        Refuse("stage", catalog, index2, sig2, refused, firstScope);
        // Correctly signed, but wrong digest/shape/scope is still not safe content.
        var header = JsonNode.Parse(File.ReadAllBytes(oldIndex))!;
        header["gamePatch"] = "16.25";
        File.WriteAllText(fakeIndex, header.ToJsonString());
        var wrongScope = Sign(fakeIndex);
        File.WriteAllText(catalog, fixture);
        Refuse("stage", catalog, fakeIndex, wrongScope, refused);
        void BadFixture(Action<JsonNode> mutate)
        {
            var bad = JsonNode.Parse(fixture)!;
            mutate(bad);
            File.WriteAllText(catalog, bad.ToJsonString());
            Refuse("prepare", catalog, refused);
        }
        BadFixture(o => o["augments"] = new JsonArray());
        BadFixture(o => o["champions"]![0]!["file"] = "payload.dll");
        BadFixture(o => o["traits"]![0]!["locales"]!["en"]!["description"] = "<b>markup</b>");
        BadFixture(o => o["augments"]![0]!["locales"]!["en"]!["description"] = "https://example.invalid");
        BadFixture(o => o["champions"]![0]!["id"] = "../bad");
        BadFixture(o => o["augments"]![0]!["id"] = "__proto__");
        BadFixture(o => o["champions"]![0]!["id"] = "Test+");
        BadFixture(o => o["traits"]![0]!["id"] = "Test+");
        BadFixture(o => o["augments"]![0]!["id"] = "+Test");
        BadFixture(o => o["augments"]![0]!["id"] = "Te+st");
        BadFixture(o => o["augments"]![0]!["id"] = "Test++");
        var variants = JsonNode.Parse(fixture)!;
        var plus = variants["augments"]![0]!.DeepClone();
        plus["id"] = "TEST_ONLY_Augment+";
        variants["augments"]!.AsArray().Add(plus);
        var variantPack = TftReferenceProtocol.InspectUnsignedForPreparation(Encoding.UTF8.GetBytes(variants.ToJsonString()));
        Check(variantPack.Augments.Select(a => a.Id).SequenceEqual(["TEST_ONLY_Augment", "TEST_ONLY_Augment+"]), "Augment variant ID collapsed.");
        BadFixture(o => o["gamePatch"] = "016.24");
        BadFixture(o => o["traits"]![0]!["locales"]!.AsObject().Remove("zh-TW"));
        BadFixture(o => o["traits"]![0]!["locales"]!["en"]!["effects"]!["rows"]![0]!["values"] = new JsonArray());
        BadFixture(o => o["champions"]!.AsArray().Add(o["champions"]![0]!.DeepClone()));
        File.WriteAllText(catalog, fixture.Replace("\"schema\": 1,", "\"schema\": 1, \"schema\": 1,"));
        Refuse("prepare", catalog, refused);
        File.WriteAllText(catalog, fixture);
        var beforeExisting = File.ReadAllBytes(Path.Combine(firstScope, "manifest.json"));
        Check(Program.Run(["stage", catalog, oldIndex, oldSig, firstScope], spki) != 0 &&
              beforeExisting.SequenceEqual(File.ReadAllBytes(Path.Combine(firstScope, "manifest.json"))), "Existing destination overwritten.");
        using var wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Check(Program.Run(["stage", catalog, oldIndex, oldSig, refused], wrongKey.ExportSubjectPublicKeyInfo()) != 0 && !Directory.Exists(refused),
            "Untrusted signature accepted.");

        if (exported != null)
        {
            var input = JsonNode.Parse(fixture)!.AsObject();
            input.Remove("schema"); input.Remove("channel"); input.Remove("traits");
            input["compatibility"] = new JsonObject { ["traitsSource"] = "riot-tft-set19-19.1-dec8", ["reviewed"] = true,
                ["clientPatchEvidence"] = "Test fixture; not a real client patch mapping.", ["championsSource"] = "Synthetic.",
                ["augmentsSource"] = "Synthetic." };
            var reviewed = Path.Combine(dir, "reviewed.json");
            File.WriteAllText(reviewed, input.ToJsonString());
            var result = Path.Combine(dir, "assembled.json");
            Check(Program.Run(["assemble", reviewed, exported, result], spki) == 0, "Actual curated source failed to assemble.");
            var data = TftReferenceProtocol.InspectUnsignedForPreparation(File.ReadAllBytes(result));
            Check(data.Traits.Count == 50 && data.Champions.Count == 1 && data.Augments.Count == 1, "Incomplete assembly.");
            Check(Program.Run(["assemble", reviewed, exported, result], spki) != 0, "Assembly overwrote a file.");
            input["compatibility"]!["reviewed"] = false;
            File.WriteAllText(reviewed, input.ToJsonString());
            var bad = Path.Combine(dir, "should-not-exist.json");
            Check(Program.Run(["assemble", reviewed, exported, bad], spki) != 0 && !File.Exists(bad), "Unreviewed mapping accepted.");
            Check(Program.Run(["assemble", reviewed, reviewed, bad], spki) != 0 && !File.Exists(bad), "Altered baseline accepted.");
        }
        Console.WriteLine($"Passed {count} offline staging checks. Public feed and installed app were not accessed.");
        return 0;
    }
}
