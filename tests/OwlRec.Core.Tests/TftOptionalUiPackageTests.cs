using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OwlRec.App.Services;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftOptionalUiPackageTests
{
    private const string Version = "2.9.23";
    private const string Origin = "https://app.owlrec.local";
    private const string ScriptFile = "owl-tft-ui-Bx9T7p_Z.js";
    private const string StyleFile = "owl-tft-ui-D5V2pV81.css";
    private const string ScriptResource = "OwlRec.TftUi.Asset." + ScriptFile;
    private const string StyleResource = "OwlRec.TftUi.Asset." + StyleFile;
    private const string ScriptPath = TftOptionalUiPackage.AssetFolder + ScriptFile;
    private const string StylePath = TftOptionalUiPackage.AssetFolder + StyleFile;
    private static readonly byte[] Script = "export const fixture = true;"u8.ToArray();
    private static readonly byte[] Style = ".fixture {}"u8.ToArray();

    [Fact]
    public void LoadsOnlyExactExecutableAndStyleBytesFromMatchingDescriptors()
    {
        var descriptor = Describe(Entry(ScriptPath, ScriptResource, Script), Entry(StylePath, StyleResource, Style, css: true));
        var package = Read(descriptor, descriptor);
        Assert.NotNull(package);
        var js = package.Find(ScriptPath);
        var css = package.Find(StylePath);
        Assert.NotNull(js);
        Assert.NotNull(css);
        Assert.Equal("text/javascript; charset=utf-8", js.ContentType);
        Assert.Equal("text/css; charset=utf-8", css.ContentType);
        Assert.Equal(Script.Length, js.Length);
        using var result = js.OpenRead();
        Assert.False(result.CanWrite);
        using var buffer = new MemoryStream();
        result.CopyTo(buffer);
        Assert.Equal(Script, buffer.ToArray());
        Assert.Null(package.Find(ScriptPath.ToUpperInvariant()));
        Assert.Null(package.Find("assets/host.js"));
        Assert.Null(package.Find(ScriptPath + "?cache=1"));
    }

    [Fact]
    public void MissingMismatchedCorruptAndPartialPackagesFailClosed()
    {
        var descriptor = Describe(Entry(ScriptPath, ScriptResource, Script), Entry(StylePath, StyleResource, Style, css: true));
        Assert.Null(Read(descriptor, null));
        Assert.Null(Read(descriptor, descriptor, appVersion: "2.9.22"));
        Assert.Null(Read(descriptor, [.. descriptor, (byte)' ']));
        Assert.Null(Read(descriptor, descriptor, script: new byte[Script.Length]));
        Assert.Null(Read(descriptor, descriptor, script: [.. Script, (byte)' ']));
        Assert.Null(Read(descriptor, descriptor, omitStyle: true));
    }

    [Theory]
    [InlineData("../owl-tft-ui-Bx9T7p_Z.js", ScriptResource, false)]
    [InlineData("assets/tft-optional/%2fowl-tft-ui-Bx9T7p_Z.js", ScriptResource, false)]
    [InlineData(ScriptPath, "OwlRec.Unrelated.NativeResource", false)]
    [InlineData(ScriptPath, ScriptResource, true)]
    public void EvenEqualDescriptorsCannotEscapeExactNamesAndMime(string path, string resource, bool css)
    {
        var descriptor = Describe(Entry(path, resource, Script, css));
        Assert.Null(Read(descriptor, descriptor));
    }

    [Fact]
    public void DuplicateEntriesInvalidateWholePackage()
    {
        var entry = Entry(ScriptPath, ScriptResource, Script);
        var descriptor = Describe(entry, entry);
        Assert.Null(Read(descriptor, descriptor));
    }

    [Fact]
    public async Task FreshBaseAndRemovedPluginCannotResolveOptionalUiEvenWithMatchingBaseDescriptor()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owl-optional-ui-{Guid.NewGuid():N}");
        var paths = new AppPaths(Path.Combine(root, "appdata"), null, Path.Combine(root, "plugin"));
        try
        {
            Directory.CreateDirectory(root);
            var packagedDll = Environment.GetEnvironmentVariable("OWLREC_TFT_TEST_PACKAGED_DLL");
            var packagedDescriptor = Environment.GetEnvironmentVariable("OWLREC_TFT_TEST_PACKAGED_DESCRIPTOR");
            var hasPackagedPair = !string.IsNullOrWhiteSpace(packagedDll) || !string.IsNullOrWhiteSpace(packagedDescriptor);
            if (hasPackagedPair)
            {
                Assert.True(File.Exists(packagedDll));
                Assert.True(File.Exists(packagedDescriptor));
            }
            var bytes = hasPackagedPair ? File.ReadAllBytes(packagedDll!) :
                File.ReadAllBytes(typeof(OwlRec.Plugin.TftAugments.TftAugmentPluginEntry).Assembly.Location);
            var descriptorBytes = hasPackagedPair ? File.ReadAllBytes(packagedDescriptor!) :
                Describe(Entry(ScriptPath, ScriptResource, Script));
            using var json = JsonDocument.Parse(descriptorBytes);
            var version = json.RootElement.GetProperty("appVersion").GetString()!;
            var descriptor = Path.Combine(root, "tft-ui-manifest.json");
            File.WriteAllBytes(descriptor, descriptorBytes);

            await using var host = new OwlRecOrchestrator(paths);
            Assert.Null(host.GetInstalledTftUi(version, descriptor));
            Assert.False(host.TftPluginFeaturesAvailable);
            Directory.CreateDirectory(paths.TftAugmentPluginDir);
            File.WriteAllText(paths.TftAugmentCatalogPath, "[]");
            File.WriteAllBytes(paths.TftAugmentPluginDllPath, bytes);
            Assert.Null(host.GetInstalledTftUi(version, descriptor)); // orphaned DLL, never admitted

            var manifest = new TftPluginManifest(version, Path.GetFileName(paths.TftAugmentPluginDllPath), bytes.LongLength,
                Convert.ToHexString(SHA256.HashData(bytes)));
            File.WriteAllText(paths.TftAugmentPluginManifestPath, JsonSerializer.Serialize(manifest, OwlJsonOptions.Default));
            host.ActivateInstalledTftPlugin();
            Assert.True(host.TftPluginFeaturesAvailable);
            Assert.Null(host.GetInstalledTftUi("0.0.0", descriptor));
            var presentation = host.GetInstalledTftUi(version, descriptor);
            if (hasPackagedPair)
            {
                Assert.NotNull(presentation);
                foreach (var item in json.RootElement.GetProperty("files").EnumerateArray())
                {
                    var path = item.GetProperty("path").GetString()!;
                    var asset = presentation.Find(path);
                    Assert.NotNull(asset);
                    Assert.Equal(item.GetProperty("size").GetInt32(), asset.Length);
                    using var stream = asset.OpenRead();
                    Assert.Equal(item.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(stream)), ignoreCase: true);
                }
            }
            else Assert.Null(presentation); // no trusted matching presentation in an ordinary analyzer fixture

            await host.RemoveTftAugmentCatalogAsync();
            Assert.False(host.TftPluginFeaturesAvailable);
            Assert.Null(host.GetInstalledTftUi(version, descriptor));
            Assert.False(File.Exists(paths.TftAugmentPluginDllPath));
            Assert.True(File.Exists(descriptor)); // the base's inert descriptor is unchanged
        }
        finally
        {
            using var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = paths.DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true
            }.ToString());
            SqliteConnection.ClearPool(source);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("/index.html?view=tft-augment-review", "index.html")]
    [InlineData("/owlrec-logo.png", "owlrec-logo.png")]
    [InlineData("/assets/index-CnOqnZ-Z.js", "assets/index-CnOqnZ-Z.js")]
    [InlineData("/assets/dices-gOGU9iZH.js", "assets/dices-gOGU9iZH.js")]
    [InlineData("/assets/index-Cg-KH2Nt.css", "assets/index-Cg-KH2Nt.css")]
    [InlineData("/tft-ui-manifest.json", null)]
    [InlineData("/assets/config-Cg-KH2Nt.js", null)]
    [InlineData("/assets/tft-optional/owl-tft-ui-Bx9T7p_Z.js", null)]
    [InlineData("/assets/%2findex-Cg-KH2Nt.css", null)]
    [InlineData("/assets/../index.html", null)]
    public void BaseUiRoutesAreAClosedListAndNeverServeOptionalAssets(string request, string? expected)
    {
        Assert.Equal(expected, TftOptionalUiRequestPolicy.GetBasePath(Origin + request, "GET"));
        Assert.Null(TftOptionalUiRequestPolicy.GetBasePath(Origin + request, "POST"));
    }

    [Theory]
    [InlineData("GET", Origin + "/index.html", Origin, Origin + "/index.html", "same-origin", ScriptPath, (int)TftOptionalUiRequestPolicy.Context.Script, true)]
    [InlineData("GET", Origin + "/index.html?view=tft-augment-review", null, Origin + "/assets/base.js", null, StylePath, (int)TftOptionalUiRequestPolicy.Context.Stylesheet, true)]
    [InlineData("GET", Origin + "/index.html", null, null, "same-origin", ScriptPath, (int)TftOptionalUiRequestPolicy.Context.Script, true)]
    [InlineData("POST", Origin + "/index.html", Origin, Origin, "same-origin", ScriptPath, (int)TftOptionalUiRequestPolicy.Context.Script, false)]
    [InlineData("GET", Origin + "/index.html", null, null, null, ScriptPath, (int)TftOptionalUiRequestPolicy.Context.Script, false)]
    [InlineData("GET", "https://another.example/index.html", Origin, Origin, "same-origin", ScriptPath, (int)TftOptionalUiRequestPolicy.Context.Script, false)]
    [InlineData("GET", Origin + "/index.html", "https://another.example", Origin, "same-origin", ScriptPath, (int)TftOptionalUiRequestPolicy.Context.Script, false)]
    [InlineData("GET", Origin + "/index.html", null, "https://another.example", "same-origin", ScriptPath, (int)TftOptionalUiRequestPolicy.Context.Script, false)]
    [InlineData("GET", Origin + "/index.html", null, null, "cross-site", ScriptPath, (int)TftOptionalUiRequestPolicy.Context.Script, false)]
    [InlineData("GET", Origin + "/index.html", Origin, Origin, "same-origin", ScriptPath + "?v=1", (int)TftOptionalUiRequestPolicy.Context.Script, false)]
    [InlineData("GET", Origin + "/index.html", Origin, Origin, "same-origin", "assets/tft-optional/../base.js", (int)TftOptionalUiRequestPolicy.Context.Script, false)]
    [InlineData("GET", Origin + "/index.html", Origin, Origin, "same-origin", ScriptPath, (int)TftOptionalUiRequestPolicy.Context.Other, false)]
    [InlineData("GET", Origin + "/index.html", Origin, Origin, "same-origin", StylePath, (int)TftOptionalUiRequestPolicy.Context.Script, false)]
    public void WebViewAdmitsOnlyFirstPartyGetSubresources(string method, string top, string? requestOrigin, string? referer,
        string? fetchSite, string path, int context, bool expected)
    {
        Assert.Equal(expected ? path : null, TftOptionalUiRequestPolicy.GetAllowedPath(Origin + "/" + path, method, top, (TftOptionalUiRequestPolicy.Context)context, requestOrigin, referer, fetchSite));
    }

    private static TftOptionalUiPackage? Read(byte[] trusted, byte[]? plugin, string appVersion = Version,
        byte[]? script = null, bool omitStyle = false)
    {
        using var descriptor = new MemoryStream(trusted);
        return TftOptionalUiPackage.Read(descriptor, resource => resource switch
        {
            TftOptionalUiPackage.ManifestResource when plugin is not null => new MemoryStream(plugin),
            ScriptResource => new MemoryStream(script ?? Script),
            StyleResource when !omitStyle => new MemoryStream(Style),
            _ => null
        }, appVersion);
    }

    private static byte[] Describe(params object[] files) => JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, appVersion = Version, files });

    private static object Entry(string path, string resource, byte[] payload, bool css = false) => new
    {
        path, resource,
        contentType = css ? "text/css; charset=utf-8" : "text/javascript; charset=utf-8",
        size = payload.Length,
        sha256 = Convert.ToHexString(SHA256.HashData(payload))
    };
}
