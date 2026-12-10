using System.Net;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftReviewToolUpdaterTests
{
    [Theory]
    [InlineData(false, true, true, "notInstalled")]
    [InlineData(true, false, true, "unavailable")]
    [InlineData(true, true, false, "unavailable")]
    public async Task NoTrustOrOptInMakesNoRequests(bool installed, bool key, bool ordinaryToken, string expected)
    {
        using var area = new Fixtures(installed, ordinaryToken);
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http, key ? area.Key : []);
        Assert.False(updater.CanCheckAutomatically);
        Assert.Equal(expected, (await updater.CheckAsync(default)).State);
        Assert.Equal(expected, (await area.Apply(updater)).State);
        Assert.Empty(area.Feed.Requests);
        Assert.False(Directory.Exists(area.Cache));
    }

    [Fact]
    public async Task SignedUpdateStagesWithoutTouchingEarlierInstallAndBecomesEligibleOnlyAtStartup()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        Assert.True(updater.CanCheckAutomatically);
        Assert.Equal("idle", updater.Status.State);
        updater.SetBaseModuleLoaded();
        var states = new List<string>();
        updater.Changed += value => states.Add(value.State);
        var found = await updater.CheckAsync(default);
        Assert.Equal(new TftReviewToolUpdateStatus("available", Fixtures.Host, Fixtures.Next, Fixtures.Host, Fixtures.Host,
            "hostPinned", IndependentUpdatesSupported: true), found);
        Assert.False(Directory.Exists(area.Cache));
        var staged = await area.Apply(updater);
        Assert.Equal(found with { State = "restartRequired" }, staged);
        Assert.True(File.Exists(area.CatalogFile));
        Assert.Contains("installing", states);
        Assert.Contains(area.Feed.Root + "releases/1/OwlRec.Plugin.TftAugments.dll", area.Feed.Requests);

        var restarted = area.Updater(http);
        var verified = Assert.IsType<TftReviewToolUpdater.TrustedModule>(restarted.SelectStartupModule(() => true));
        Assert.Equal(Fixtures.Next, verified.Version);
        Assert.Equal(area.ModuleSha, verified.Sha256);
        Assert.Equal(area.ModuleBytes, File.ReadAllBytes(verified.DllPath));
        restarted.SetStartupModule(verified);
        Assert.Equal(new TftReviewToolUpdateStatus("upToDate", Fixtures.Next, null, Fixtures.Host, Fixtures.Host,
            "signed", IndependentUpdatesSupported: true), await restarted.CheckAsync(default));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(area.CatalogFile)!, "OwlRec.Plugin.TftAugments.dll")));
    }

    [Fact]
    public async Task SignedReleaseNotesSurviveCheckApplyAndDeferredStartup()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        const string notes = "Fixed Duplicate augment recognition.";
        area.WriteFeed(area.Index with { ReleaseNotes = notes });
        var updater = area.Updater(http);
        Assert.Equal(notes, (await updater.CheckAsync(default)).ReleaseNotes);
        Assert.Equal(notes, (await area.Apply(updater)).ReleaseNotes);
        var pending = area.Updater(http);
        Assert.Null(pending.SelectStartupModule(() => false));
        Assert.Equal(notes, pending.Status.ReleaseNotes);
        var active = area.Updater(http);
        active.SetStartupModule(active.SelectStartupModule(() => true));
        Assert.Equal(notes, active.Status.InstalledReleaseNotes);
        Assert.Equal(notes, (await active.CheckAsync(default)).InstalledReleaseNotes);
        area.WriteFeed(area.Index with { ReleaseNotes = "invalid\ncopy" });
        Assert.Equal("error", (await area.Updater(http).CheckAsync(default)).State);
        area.WriteFeed(area.Index with { ReleaseNotes = notes });
        area.Feed.Index[^3] ^= 1;
        Assert.Equal("error", (await area.Updater(http).CheckAsync(default)).State);
    }

    [Fact]
    public async Task RenumberingIdenticalHelperBytesIsSilentAndDoesNotDownload()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var bundled = area.Updater(http);
        bundled.SetBaseModuleLoaded();
        area.WriteFeed(area.Index with { Sha256 = area.Index.BaseModuleSha256, ReleaseNotes = "Not a real change." });
        Assert.Equal("upToDate", (await bundled.CheckAsync(default)).State);
        Assert.Null(bundled.Status.ReleaseNotes);
        Assert.DoesNotContain(area.Feed.Requests, path => path.EndsWith(".dll"));

        area.WriteFeed(area.Index);
        Assert.Equal("restartRequired", (await area.Apply(bundled)).State);
        var running = area.Updater(http);
        running.SetStartupModule(running.SelectStartupModule(() => true));
        area.Feed.Requests.Clear();
        area.WriteFeed(area.Index with { Revision = 2, PackageVersion = "1.0.1", ReleaseNotes = "Still identical." });
        Assert.Equal("upToDate", (await area.Apply(running)).State);
        Assert.Null(running.Status.AvailableVersion);
        Assert.DoesNotContain(area.Feed.Requests, path => path.EndsWith(".dll"));
    }

    [Fact]
    public async Task SharedApplyStagesTheBinaryAndRefreshesSignedReferenceDataIndependently()
    {
        var loaded = File.ReadAllBytes(typeof(Plugin.TftAugments.TftAugmentPluginEntry).Assembly.Location);
        var sha = Convert.ToHexString(SHA256.HashData(loaded));
        using var area = new Fixtures(baseDigest: sha);
        using var helperHttp = new HttpClient(area.Feed);
        using var dataFeed = new TftReferenceUpdateTests.Feed();
        using var dataHttp = new HttpClient(dataFeed);
        var paths = new AppPaths(Path.Combine(area.App, "data"), Path.Combine(area.App, "unused"), Path.GetDirectoryName(area.CatalogFile)!);
        paths.EnsureDirectories();
        File.WriteAllBytes(paths.TftAugmentPluginDllPath, loaded);
        File.WriteAllBytes(paths.TftAugmentPluginManifestPath, JsonSerializer.SerializeToUtf8Bytes(
            new TftPluginManifest(Fixtures.Host, Path.GetFileName(paths.TftAugmentPluginDllPath), loaded.Length, sha, null), OwlJsonOptions.Default));
        var idle = true;
        await using var host = new OwlRecOrchestrator(paths, area.Catalog, area.Updater(helperHttp), _ => idle,
            referenceFeed: dataHttp, referenceTestPublicKey: dataFeed.Key);
        host.ActivateInstalledTftPlugin();
        Assert.True(host.TftPluginFeaturesAvailable);
        var restarts = 0;
        bool QueueRestart() { restarts++; return true; }
        Assert.Equal("notReady", host.RequestTftHelperRestart(QueueRestart));
        Assert.Equal("noScope", (await host.GetTftReferenceDataStatusAsync())!.State);
        Assert.Empty(dataFeed.Requests);
        await host.Repository.InsertClipAsync(new ClipRecord
        {
            Id = "synthetic-settings-proof", GameId = "tft",
            Metadata = new() { TftFinalBoard = new([new("DA_C", 2, [])], 19) { GamePatch = "16.24" } }
        });
        dataFeed.Set(1);
        Assert.Equal("available", (await host.CheckTftReviewToolUpdateAsync()).State);
        await host.ReferenceWork;
        Assert.Equal(1, Assert.Single((await host.GetTftReferenceDataStatusAsync())!.Revisions).Revision);

        var dataSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseData = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dataFeed.Set(2);
        dataFeed.OnPayload = () =>
        {
            dataSeen.TrySetResult();
            releaseData.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        };
        try
        {
            var binary = await host.ApplyTftReviewToolUpdateAsync();
            Assert.Equal("restartRequired", binary.State);
            Assert.Equal(Fixtures.Host, binary.InstalledVersion);
            await dataSeen.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal("checking", (await host.GetTftReferenceDataStatusAsync())!.State);
            Assert.Equal(1, Assert.Single((await host.GetTftReferenceDataStatusAsync())!.Revisions).Revision);
        }
        finally { releaseData.TrySetResult(); }
        await host.ReferenceWork;
        var refreshed = Assert.IsType<TftReferenceDataStatus>(await host.GetTftReferenceDataStatusAsync());
        Assert.Equal("updated", refreshed.State);
        Assert.Equal(new(19, "16.24", 2), Assert.Single(refreshed.Revisions));
        Assert.Equal("restartRequired", host.GetTftReviewToolUpdateStatus().State);
        idle = false;
        Assert.Equal("busy", host.RequestTftHelperRestart(QueueRestart));
        Assert.Equal(0, restarts);
        idle = true;
        Assert.Equal("error", host.RequestTftHelperRestart(() => false));
        Assert.Equal("accepted", host.RequestTftHelperRestart(QueueRestart));
        Assert.Equal("accepted", host.RequestTftHelperRestart(QueueRestart));
        Assert.Equal(1, restarts);
        Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(paths.TftAugmentPluginDllPath))));
        Assert.All(dataFeed.Requests, request => Assert.StartsWith(TftReferenceStore.Feed + "sets/19/patches/16.24/", request));
    }

    [Theory]
    [InlineData("invalid-signature", "error")]
    [InlineData("local-pair-without-trusted-signature", "error")]
    [InlineData("module-bytes", "error")]
    [InlineData("too-large", "error")]
    [InlineData("wrong-host", "hostUpdateRequired")]
    [InlineData("wrong-protected-module", "hostUpdateRequired")]
    [InlineData("wrong-ui", "hostUpdateRequired")]
    [InlineData("wrong-abi", "hostUpdateRequired")]
    [InlineData("wrong-channel", "error")]
    [InlineData("old-schema", "error")]
    [InlineData("noncanonical-label", "error")]
    [InlineData("invalid-revision", "error")]
    public async Task BadStaleOrIncompatibleUpdatesNeverStage(string issue, string expected)
    {
        using var area = new Fixtures();
        var index = area.Index;
        switch (issue)
        {
            case "wrong-host": index = index with { HostVersion = "2.10.8" }; break;
            case "wrong-protected-module": index = index with { BaseModuleSha256 = new string('0', 64) }; break;
            case "wrong-ui": index = index with { UiManifestSha256 = new string('0', 64) }; break;
            case "wrong-abi": index = index with { NativeAbi = "unknown-abi" }; break;
            case "wrong-channel": index = index with { Channel = "a-different-channel" }; break;
            case "old-schema": index = index with { Schema = 1 }; break;
            case "noncanonical-label": index = index with { PackageVersion = "1.0.0-beta.01" }; break;
            case "invalid-revision": index = index with { Revision = 0 }; break;
            case "too-large": index = index with { Size = TftAugmentCatalog.MaxModuleSize + 1 }; break;
        }
        area.WriteFeed(index);
        if (issue == "invalid-signature") area.Feed.Signature[0] ^= 1;
        if (issue == "local-pair-without-trusted-signature")
        {
            using var unrelated = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            area.Feed.Signature = unrelated.SignData(area.Feed.Index, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        if (issue == "module-bytes") area.Feed.Module = [8, 7, 6, 5];
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        updater.SetBaseModuleLoaded();

        Assert.Equal(expected, (await area.Apply(updater)).State);
        Assert.False(Directory.Exists(area.Cache));
        var requestedDll = area.Feed.Requests.Any(path => path.EndsWith(".dll", StringComparison.Ordinal));
        Assert.Equal(issue == "module-bytes", requestedDll);
    }

    [Fact]
    public async Task NativeOnlyLaneRejectsUiThatDoesNotMatchItsProtectedBaseDescriptor()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var module = Fixtures.MakeModule(area.Ui, differentStyle: true);
        area.Feed.Module = module;
        area.WriteFeed(area.Index with { Size = module.LongLength, Sha256 = Convert.ToHexString(SHA256.HashData(module)) });
        // Real PE and valid signature, but the pinned optional UI differs.
        Assert.Equal("error", (await area.Apply(area.Updater(http))).State);
        Assert.False(Directory.Exists(area.Cache));
    }

    [Fact]
    public async Task StartupFallsBackIfNewestVerifiedCacheIsDamaged()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        Assert.Equal("restartRequired", (await area.Apply(updater)).State);
        var booted = area.Updater(http);
        booted.SetStartupModule(booted.SelectStartupModule(() => true));
        var module = area.ModuleBytes.Concat(new byte[] { 1 }).ToArray();
        area.Feed.Module = module;
        var later = area.Index with { Revision = 2, PackageVersion = "1.0.0-beta.1",
            Size = module.Length, Sha256 = Convert.ToHexString(SHA256.HashData(module)) };
        area.WriteFeed(later);
        Assert.Equal("restartRequired", (await area.Apply(booted)).State);
        // Lose both the newest DLL and its co-located index. The independent
        // signed acceptance record must still prevent network replay.
        var lost = Path.Combine(area.Cache, "signed-v2", Fixtures.Host, "2");
        File.Delete(Path.Combine(lost, "OwlRec.Plugin.TftAugments.dll"));
        File.Delete(Path.Combine(lost, "manifest.json"));

        var fallback = area.Updater(http);
        var startup = Assert.IsType<TftReviewToolUpdater.TrustedModule>(fallback.SelectStartupModule(() => true));
        Assert.Equal(Fixtures.Next, startup.Version);
        fallback.SetStartupModule(startup);
        area.WriteFeed(area.Index);
        Assert.Equal("updateRejected", (await area.Apply(fallback)).State);
        area.WriteFeed(area.Index with { Revision = 3, PackageVersion = Fixtures.Next });
        Assert.Equal("updateRejected", (await area.Apply(fallback)).State);
    }

    [Fact]
    public async Task AStagedPackageWaitsForARealIdleStartupAndNeverReplacesRunningHelper()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        Assert.Equal("waitingForIdle", (await area.Apply(updater, () => "waitingForIdle")).State);
        Assert.Empty(area.Feed.Requests);
        var gateChecks = 0;
        Assert.Equal("waitingForIdle", (await area.Apply(updater, () => ++gateChecks >= 3 ? "waitingForIdle" : null)).State);
        Assert.False(File.Exists(Path.Combine(area.Cache, "signed-v2", Fixtures.Host, "1", "manifest.json")));
        Assert.Equal("restartRequired", (await area.Apply(updater)).State);
        var inGame = area.Updater(http);
        Assert.Null(inGame.SelectStartupModule(() => false));
        inGame.SetBaseModuleLoaded();
        Assert.Equal("restartRequired", inGame.Status.State);
        Assert.Equal("hostPinned", inGame.Status.InstalledSource);
        Assert.Equal(Fixtures.Next, inGame.Status.AvailableVersion);
        Assert.Equal(Fixtures.Next, area.Updater(http).SelectStartupModule(() => true)?.Version);
    }

    [Fact]
    public async Task IssuerCannotChangeAnAlreadyAcceptedRevisionOrDeclareAnOlderReleaseNewer()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        Assert.Equal("restartRequired", (await area.Apply(area.Updater(http))).State);
        var running = area.Updater(http);
        running.SetStartupModule(running.SelectStartupModule(() => true));
        area.WriteFeed(area.Index with { PackageVersion = "1.0.0" });
        Assert.Equal("updateRejected", (await area.Apply(running)).State);
        area.WriteFeed(area.Index with { Revision = 2, PackageVersion = "0.9.0" });
        Assert.Equal("updateRejected", (await area.Apply(running)).State);
        var module = area.ModuleBytes.Concat(new byte[] { 2 }).ToArray();
        area.Feed.Module = module;
        area.WriteFeed(area.Index with { Revision = 2, PackageVersion = "1.0.0",
            Size = module.Length, Sha256 = Convert.ToHexString(SHA256.HashData(module)) });
        Assert.Equal("restartRequired", (await area.Apply(running)).State);
    }

    [Fact]
    public async Task ApplyingYieldsTheRecorderGateWhenRemovalAlreadyOwnsThePackageGate()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        // Removal holds the package gate first. Keep it held through the
        // signed download and commit attempt; releasing it from a network
        // callback would hide the opposing lock order.
        await area.PackageGate.WaitAsync();
        var applying = area.Apply(updater);
        try
        {
            Assert.Equal("waitingForIdle", (await applying.WaitAsync(TimeSpan.FromSeconds(2))).State);
            Assert.Contains(area.Feed.Root + "releases/1/OwlRec.Plugin.TftAugments.dll", area.Feed.Requests);
            Assert.False(Directory.Exists(area.Cache));
            Assert.True(await area.OperationGate.WaitAsync(TimeSpan.FromSeconds(2)));
            area.OperationGate.Release();
        }
        finally
        {
            area.PackageGate.Release();
            await applying.WaitAsync(TimeSpan.FromSeconds(3));
        }
        Assert.Equal("restartRequired", (await area.Apply(updater)).State);
    }

    [Fact]
    public async Task SettingsEntryNeverAppliesWhileRecordingAndTheRealStartupPathIsolatedFromTheRunningHost()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var paths = new AppPaths(Path.Combine(area.App, "data"), Path.Combine(area.App, "ffmpeg"),
            Path.GetDirectoryName(area.CatalogFile)!);
        var packaged = Environment.GetEnvironmentVariable("OWLREC_TFT_TEST_PACKAGED_DLL");
        var packagedUi = Environment.GetEnvironmentVariable("OWLREC_TFT_TEST_PACKAGED_DESCRIPTOR");
        var replacementDll = Environment.GetEnvironmentVariable("OWLREC_TFT_TEST_REPLACEMENT_DLL");
        var replacementUi = Environment.GetEnvironmentVariable("OWLREC_TFT_TEST_REPLACEMENT_DESCRIPTOR");
        var realPackage = packaged is not null && packagedUi is not null;
        var replacement = replacementDll is not null && replacementUi is not null;
        if (replacement) Assert.True(realPackage);
        var baseBytes = File.ReadAllBytes(replacement ? packaged! :
            typeof(OwlRec.Plugin.TftAugments.TftAugmentPluginEntry).Assembly.Location);
        var baseline = Convert.ToHexString(SHA256.HashData(baseBytes));
        var version = Fixtures.Host;
        var index = area.Index with { BaseModuleSha256 = baseline };
        if (realPackage)
        {
            var descriptor = File.ReadAllBytes(packagedUi!);
            var bytes = File.ReadAllBytes(packaged!);
            using var ui = JsonDocument.Parse(descriptor);
            version = ui.RootElement.GetProperty("appVersion").GetString()!;
            File.WriteAllBytes(Path.Combine(area.App, "wwwroot", "tft-ui-manifest.json"), descriptor);
            area.Feed.Module = bytes;
            index = index with { HostVersion = version, UiManifestSha256 = Convert.ToHexString(SHA256.HashData(descriptor)),
                Size = bytes.LongLength, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
        }
        if (replacement)
        {
            area.Feed.Module = File.ReadAllBytes(replacementDll!);
            index = index with { Schema = 3, Size = area.Feed.Module.LongLength,
                Sha256 = Convert.ToHexString(SHA256.HashData(area.Feed.Module)),
                ReplacementUiManifestSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(replacementUi!))) };
        }
        area.Feed.TargetHost = version;
        area.WriteFeed(index);
        File.WriteAllBytes(paths.TftAugmentPluginDllPath, baseBytes);
        File.WriteAllBytes(paths.TftAugmentPluginManifestPath, JsonSerializer.SerializeToUtf8Bytes(
            new TftPluginManifest(version, Path.GetFileName(paths.TftAugmentPluginDllPath), baseBytes.LongLength, baseline),
            OwlJsonOptions.Default));
        var catalog = new TftAugmentCatalog(paths.TftAugmentCatalogPath, paths.LegacyTftAugmentCatalogPath, paths.TftCacheDir,
            distributionVersion: version, allowUserCache: true, expectedModuleSha256: baseline);
        void AssertStyle(OwlRecOrchestrator host, string expectedDescriptor)
        {
            using var expected = JsonDocument.Parse(File.ReadAllBytes(expectedDescriptor));
            var css = expected.RootElement.GetProperty("files").EnumerateArray().Single(item =>
                item.GetProperty("path").GetString() == TftOptionalUiPackage.StableStyle);
            var current = host.GetInstalledTftUi(version, Path.Combine(area.App, "wwwroot", "tft-ui-manifest.json"));
            var asset = Assert.IsType<TftOptionalUiAsset>(current?.Find(TftOptionalUiPackage.StableStyle));
            using var stream = asset.OpenRead();
            Assert.Equal(css.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(stream)), ignoreCase: true);
        }

        var phase = TftStandaloneLobbyEvidence.RefreshPhase.ActiveMatch;
        TftStandaloneLobbyEvidence.RefreshObservation Observe(ActiveGameProcess? _) => new(phase);
        var manualFlag = typeof(OwlRecOrchestrator).GetField("_isManualRecording", BindingFlags.NonPublic | BindingFlags.Instance)!;
        try
        {
            await using (var host = new OwlRecOrchestrator(paths, catalog, new(catalog, area.App, http, area.Key),
                observeTftRefreshPhase: Observe))
            {
                host.ActivateInstalledTftPlugin();
                Assert.True(host.TftPluginFeaturesAvailable);
                Assert.Equal("waitingForIdle", (await host.CheckTftReviewToolUpdateAsync()).State);
                Assert.Equal("waitingForIdle", (await host.ApplyTftReviewToolUpdateAsync()).State);
                phase = TftStandaloneLobbyEvidence.RefreshPhase.Lobby;
                manualFlag.SetValue(host, true);
                Assert.Equal("waitingForIdle", (await host.ApplyTftReviewToolUpdateAsync()).State);
                Assert.Empty(area.Feed.Requests);
                manualFlag.SetValue(host, false);
                Assert.Equal("available", (await host.CheckTftReviewToolUpdateAsync()).State);
                var staged = await host.ApplyTftReviewToolUpdateAsync();
                Assert.Equal("restartRequired", staged.State);
                Assert.Equal(Fixtures.Next, staged.AvailableVersion);
                Assert.Equal("hostPinned", staged.InstalledSource);
                if (replacement) AssertStyle(host, packagedUi!);
            }
            phase = TftStandaloneLobbyEvidence.RefreshPhase.Closed;
            await using (var restarted = new OwlRecOrchestrator(paths, catalog, new(catalog, area.App, http, area.Key),
                observeTftRefreshPhase: Observe))
            {
                await restarted.InitializeAsync();
                var status = restarted.GetTftReviewToolUpdateStatus();
                Assert.Equal(version, status.HostVersion);
                Assert.True(restarted.TftPluginFeaturesAvailable);
                // The test-only PE has data but no game entry; startup falls
                // back. The actual built Helper activates with its own label.
                Assert.Equal(realPackage ? "signed" : "hostPinned", status.InstalledSource);
                Assert.Equal(realPackage ? Fixtures.Next : version, status.InstalledVersion);
                if (replacement) AssertStyle(restarted, replacementUi!);
            }
            Assert.Equal(baseBytes, File.ReadAllBytes(paths.TftAugmentPluginDllPath));
        }
        finally
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = paths.DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true
            }.ToString());
            SqliteConnection.ClearPool(connection);
        }
    }

    [Fact]
    public async Task InFlightCheckDeduplicatesAndRemovalBeatsInFlightApply()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        area.Feed.Intercept = async (url, ct) =>
        {
            if (url.EndsWith("manifest.json", StringComparison.Ordinal))
            {
                seen.TrySetResult();
                await resume.Task.WaitAsync(ct);
            }
        };
        var check = updater.CheckAsync(default);
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("checking", (await updater.CheckAsync(default)).State);
        Assert.Single(area.Feed.Requests);
        resume.TrySetResult();
        Assert.Equal("available", (await check).State);

        var download = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        area.Feed.Intercept = async (url, ct) =>
        {
            if (url.EndsWith(".dll", StringComparison.Ordinal))
            {
                download.TrySetResult();
                await proceed.Task.WaitAsync(ct);
            }
        };
        var applying = area.Apply(updater);
        await download.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await area.PackageGate.WaitAsync();
        try
        {
            File.Delete(area.CatalogFile);
            updater.ClearAfterRemoval();
        }
        finally { area.PackageGate.Release(); }
        proceed.TrySetResult();
        Assert.Equal("notInstalled", (await applying).State);
        Assert.False(Directory.Exists(area.Cache));
    }

    [Fact]
    public async Task SignedUiStagesAndActivatesOnlyOnTheExactCompatibleHost()
    {
        using var area = new Fixtures(stableUi: true);
        using var http = new HttpClient(area.Feed);
        var digest = area.SetReplacementUi();
        var updater = area.Updater(http);
        Assert.Equal("available", (await updater.CheckAsync(default)).State);
        Assert.Equal("restartRequired", (await area.Apply(updater)).State);
        Assert.Null(area.Updater(http).SelectStartupModule(() => false));
        var selected = Assert.IsType<TftReviewToolUpdater.TrustedModule>(
            area.Updater(http).SelectStartupModule(() => true));
        Assert.Equal(digest, selected.ReplacementUiManifestSha256);
    }

    [Theory]
    [InlineData(false, true, false, "hostUpdateRequired")]
    [InlineData(true, false, false, "error")]
    [InlineData(true, true, true, "error")]
    public async Task IndependentUiRejectsOldHostWrongDescriptorAndCorruptAsset(
        bool stableHost, bool validDigest, bool corruptAsset, string state)
    {
        using var area = new Fixtures(stableUi: stableHost);
        using var http = new HttpClient(area.Feed);
        area.SetReplacementUi(validDigest, corruptAsset);
        Assert.Equal(state, (await area.Apply(area.Updater(http))).State);
        Assert.Null(area.Updater(http).SelectStartupModule(() => true));
    }

    private sealed class Fixtures : IDisposable
    {
        internal const string Host = "2.10.3";
        internal const string Next = "1.0.0-beta";
        private static readonly string BaseSha = new('A', 64);
        private readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"owl-tft-review-channel-{Guid.NewGuid():N}");
        internal readonly SemaphoreSlim PackageGate = new(1, 1);
        internal readonly SemaphoreSlim OperationGate = new(1, 1);
        internal readonly SignedFeed Feed = new();
        internal readonly byte[] ModuleBytes;
        internal readonly byte[] Ui;
        internal readonly TftAugmentCatalog Catalog;
        internal TftReviewToolUpdater.SignedIndex Index { get; }
        internal string App => Path.Combine(_root, "base");
        internal string CatalogFile => Path.Combine(App, "Plugins", "tft-augments", "catalog-19.1.json");
        internal string Cache => Catalog.ReviewToolCacheRoot;
        internal byte[] Key => _signer.ExportSubjectPublicKeyInfo();
        internal string ModuleSha => Convert.ToHexString(SHA256.HashData(ModuleBytes));

        internal Fixtures(bool optedIn = true, bool ordinaryToken = true, string? baseDigest = null, bool stableUi = false)
        {
            var www = Path.Combine(App, "wwwroot");
            Directory.CreateDirectory(www);
            var descriptor = Path.Combine(www, "tft-ui-manifest.json");
            Ui = DescribeUi(stableUi);
            ModuleBytes = MakeModule(Ui, stable: stableUi);
            File.WriteAllBytes(descriptor, Ui);
            Catalog = new(CatalogFile, userCacheDir: Path.Combine(_root, "cache"), distributionVersion: Host,
                allowUserCache: ordinaryToken, expectedModuleSha256: baseDigest ?? BaseSha);
            if (optedIn)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CatalogFile)!);
                File.WriteAllText(CatalogFile, "[]");
            }
            Index = new(2, TftReviewToolUpdater.Channel, 1, Next, Host, TftReviewToolUpdater.NativeAbi, baseDigest ?? BaseSha,
                Convert.ToHexString(SHA256.HashData(Ui)), ModuleBytes.Length, ModuleSha);
            Feed.Module = ModuleBytes;
            WriteFeed(Index);
        }

        internal void WriteFeed(TftReviewToolUpdater.SignedIndex index)
        {
            Feed.Index = JsonSerializer.SerializeToUtf8Bytes(index, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Feed.Signature = _signer.SignData(Feed.Index, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        internal TftReviewToolUpdater Updater(HttpClient http, byte[]? publicKey = null) =>
            new(Catalog, App, http, publicKey ?? Key);

        internal Task<TftReviewToolUpdateStatus> Apply(TftReviewToolUpdater updater, Func<string?>? blocker = null) =>
            updater.ApplyAsync(OperationGate, PackageGate, blocker ?? (() => null), default);

        public void Dispose()
        {
            _signer.Dispose();
            PackageGate.Dispose();
            OperationGate.Dispose();
            var actual = Path.GetFullPath(_root);
            if (actual.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "owl-tft-review-channel-")), StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(actual) && !File.GetAttributes(actual).HasFlag(FileAttributes.ReparsePoint))
            {
                var database = Path.Combine(App, "data", "owlrec.db");
                if (File.Exists(database))
                {
                    using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                        { DataSource = database, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true }.ToString());
                    SqliteConnection.ClearPool(connection);
                }
                Directory.Delete(actual, recursive: true);
            }
        }

        private const string ScriptName = "owl-tft-ui-ABCdef12.js";
        private const string StyleName = "owl-tft-ui-HJKxyz89.css";
        private static readonly byte[] Script = "export {};"u8.ToArray();
        private static readonly byte[] Style = ".test {}"u8.ToArray();

        internal string SetReplacementUi(bool validDigest = true, bool corruptAsset = false)
        {
            var replacement = ".replacement { color: cyan; }"u8.ToArray();
            var descriptor = DescribeUi(true, replacement);
            var digest = Convert.ToHexString(SHA256.HashData(descriptor));
            Feed.Module = MakeModule(descriptor, differentStyle: corruptAsset, stable: true, replacementStyle: replacement);
            WriteFeed(Index with {
                Schema = 3, ReplacementUiManifestSha256 = validDigest ? digest : new string('D', 64),
                Size = Feed.Module.LongLength, Sha256 = Convert.ToHexString(SHA256.HashData(Feed.Module)),
            });
            return digest;
        }

        private static byte[] DescribeUi(bool stable = false, byte[]? replacementStyle = null)
        {
            static object Entry(string file, byte[] bytes, string contentType) => new
            {
                path = TftOptionalUiPackage.AssetFolder + file,
                resource = "OwlRec.TftUi.Asset." + file,
                contentType, size = bytes.Length, sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            };
            return JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, appVersion = Host, files = new[]
            {
                Entry(stable ? Path.GetFileName(TftOptionalUiPackage.StableScript) : ScriptName, Script, "text/javascript; charset=utf-8"),
                Entry(stable ? Path.GetFileName(TftOptionalUiPackage.StableStyle) : StyleName, replacementStyle ?? Style, "text/css; charset=utf-8")
            } });
        }

        internal static byte[] MakeModule(byte[] descriptor, bool differentStyle = false, bool stable = false, byte[]? replacementStyle = null)
        {
            // A valid managed PE with real embedded resources, but no methods
            // or game code. The production validator is always exercised.
            var metadata = new MetadataBuilder();
            metadata.AddModule(0, metadata.GetOrAddString("OwlRec.Plugin.TftAugments.dll"),
                metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
            metadata.AddAssembly(metadata.GetOrAddString("OwlRec.Plugin.TftAugments"), new Version(2, 10, 3, 0),
                default, default, default, AssemblyHashAlgorithm.Sha256);
            metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"), default,
                MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            var resources = new BlobBuilder();
            void AddResource(string name, byte[] content)
            {
                resources.Align(8);
                metadata.AddManifestResource(ManifestResourceAttributes.Public, metadata.GetOrAddString(name), default, (uint)resources.Count);
                resources.WriteInt32(content.Length);
                resources.WriteBytes(content);
            }
            AddResource(TftOptionalUiPackage.ManifestResource, descriptor);
            AddResource("OwlRec.TftUi.Asset." + (stable ? Path.GetFileName(TftOptionalUiPackage.StableScript) : ScriptName), Script);
            AddResource("OwlRec.TftUi.Asset." + (stable ? Path.GetFileName(TftOptionalUiPackage.StableStyle) : StyleName),
                differentStyle ? ".bad! {}"u8.ToArray() : replacementStyle ?? Style);
            var binary = new BlobBuilder();
            new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
                new MetadataRootBuilder(metadata), new BlobBuilder(), managedResources: resources).Serialize(binary);
            return binary.ToArray();
        }
    }

    private sealed class SignedFeed : HttpMessageHandler
    {
        internal string TargetHost { get; set; } = Fixtures.Host;
        internal string Root => TftReviewToolUpdater.FeedBase + $"hosts/{TargetHost}/";
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Requests = new();
        internal byte[] Index = [], Signature = [], Module = [];
        internal Func<string, CancellationToken, Task>? Intercept;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Enqueue(url);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.StartsWith(Root, url);
            Assert.Null(request.Headers.Authorization);
            if (Intercept is not null) await Intercept(url, ct);
            var bytes = url[Root.Length..] switch
            {
                "manifest.json" => Index,
                "manifest.sig" => Signature,
                "releases/1/OwlRec.Plugin.TftAugments.dll" or "releases/2/OwlRec.Plugin.TftAugments.dll" => Module,
                _ => throw new InvalidOperationException("Unexpected route.")
            };
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }
    }
}
