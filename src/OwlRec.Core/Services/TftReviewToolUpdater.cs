using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Services;

public sealed record TftReviewToolUpdateStatus(string State, string? InstalledVersion, string? AvailableVersion);

/// <summary>The signed native-only Review Tool channel. The recorder never updates itself here.</summary>
internal sealed class TftReviewToolUpdater(
    TftAugmentCatalog catalog, string protectedAppRoot, HttpClient? feedHttp = null,
    Func<byte[], string, string, bool>? verifyEmbeddedUi = null, byte[]? trustedPublicKey = null)
{
    private const string PublicKeyResource = "OwlRec.TftReviewTool.UpdateSpki";
    internal const string FeedBase = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/tft-review-tool-updates/v1/";
    internal const string Channel = "owlrec-tft-review-tool-v1";
    private const string ModuleName = "OwlRec.Plugin.TftAugments.dll";
    private const string NativeManifestName = "plugin-manifest.json";
    private const string IndexName = "manifest.json";
    private const string SignatureName = "manifest.sig";
    private const int IndexMaxBytes = 8192;
    private const int SignatureBytes = 64;
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false });
    private static readonly JsonSerializerOptions IndexJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 3
    };

    internal sealed record SignedIndex(int Schema, string? Channel, string? PackageVersion, string? HostVersion, string? BaseModuleSha256,
        string? UiManifestSha256, long Size, string? Sha256);
    internal sealed record TrustedModule(string DllPath, string ManifestPath, string Sha256, string Version);
    private sealed record Trust(string Host, string BaseSha, string DescriptorPath, string UiSha, byte[] Key);
    private sealed record Candidate(SignedIndex Index, byte[] Json, byte[] Signature, Trust Trust, Version Version);
    private readonly SemaphoreSlim _flight = new(1, 1);
    private TftReviewToolUpdateStatus? _status;
    private TrustedModule? _startup;
    private string? _baseLoadedVersion;
    private Candidate? _candidate;
    private string? _stagedVersion;
    private int _consentGeneration;
    internal event Action<TftReviewToolUpdateStatus>? Changed;
    private string CacheRoot => catalog.ReviewToolCacheRoot;
    private string? InstalledVersion => _startup?.Version ?? _baseLoadedVersion;

    internal TftReviewToolUpdateStatus Status
    {
        get
        {
            if (!catalog.IsExplicitlyInstalled) return new("notInstalled", null, null);
            if (Volatile.Read(ref _status) is { State: not "notInstalled" } current)
                return current with { InstalledVersion = InstalledVersion };
            return new("idle", InstalledVersion, null);
        }
    }

    internal bool CanCheckAutomatically => catalog.IsExplicitlyInstalled && ReadTrust() is not null;

    // Same-build recovery is independently pinned by Owl.Rec. It works even
    // on builds that don't ship a public key for the separate signed channel.
    internal TftReviewToolUpdateStatus ReportHostStatus(string state) => Report(state);

    // Read once at host startup. Staging never changes the analyzer used by an active recorder.
    internal TrustedModule? SelectStartupModule()
    {
        if (!catalog.IsExplicitlyInstalled || ReadTrust() is not { } trust) return null;
        var hostRoot = Path.Combine(CacheRoot, trust.Host);
        try
        {
            if (!Directory.Exists(hostRoot) || TftAugmentCatalog.IsLinked(hostRoot)) return null;
            var hostVersion = Version.Parse(trust.Host);
            foreach (var directory in Directory.EnumerateDirectories(hostRoot).Take(128).Select(p => (Path: p, Version: ParseVersion(Path.GetFileName(p))))
                         .Where(entry => entry.Version > hostVersion).OrderByDescending(entry => entry.Version).Take(12))
            {
                var candidate = ReadStoredCandidate(directory.Path, trust);
                if (candidate is null || candidate.Version != directory.Version) continue;
                var dll = Path.Combine(directory.Path, ModuleName);
                var manifest = Path.Combine(directory.Path, NativeManifestName);
                if (TftAugmentCatalog.IsLinked(dll) || TftAugmentCatalog.IsLinked(manifest)) continue;
                try
                {
                    var bytes = TftAugmentCatalog.ReadModuleFileBounded(dll, TftAugmentCatalog.MaxModuleSize);
                    var native = JsonSerializer.Deserialize<TftPluginManifest>(
                        TftAugmentCatalog.ReadModuleFileBounded(manifest, TftAugmentCatalog.MaxModuleManifestSize), OwlJsonOptions.Default);
                    if (native is null || native.Version != trust.Host || native.FileName != ModuleName ||
                        native.Size != candidate.Index.Size || !string.Equals(native.Sha256, candidate.Index.Sha256, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (ModuleMatches(candidate, bytes))
                        return new(dll, manifest, candidate.Index.Sha256!, candidate.Version.ToString());
                }
                catch (Exception ex) when (IsExpectedFailure(ex))
                {
                    Debug.WriteLine($"One TFT Review Tool revision was skipped: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            Debug.WriteLine($"TFT Review Tool cache was not used: {ex.Message}");
        }
        return null;
    }

    internal void SetStartupModule(TrustedModule? module) => _startup = module;
    internal void SetBaseModuleLoaded() => _baseLoadedVersion = catalog.DistributionVersion;
    internal void SetModuleUnloaded()
    {
        _startup = null;
        _baseLoadedVersion = null;
    }

    internal async Task<TftReviewToolUpdateStatus> CheckAsync(CancellationToken ct)
    {
        if (!await _flight.WaitAsync(0, ct)) return Status;
        try
        {
            if (!catalog.IsExplicitlyInstalled) return Report("notInstalled");
            if (ReadTrust() is not { } trust) return Report("unavailable");
            if (_stagedVersion is not null) return Report("restartRequired", _stagedVersion);
            return await CheckCoreAsync(trust, ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound && !ct.IsCancellationRequested)
        {
            return Report("unavailable");
        }
        catch (Exception ex) when (IsExpectedFailure(ex) && !ct.IsCancellationRequested)
        {
            Debug.WriteLine($"TFT Review Tool update check failed: {ex.Message}");
            _candidate = null;
            return Report("error");
        }
        finally { _flight.Release(); }
    }

    internal async Task<TftReviewToolUpdateStatus> ApplyAsync(SemaphoreSlim packageGate, CancellationToken ct)
    {
        if (!await _flight.WaitAsync(0, ct)) return Status;
        try
        {
            if (!catalog.IsExplicitlyInstalled) return Report("notInstalled");
            if (ReadTrust() is not { } trust) return Report("unavailable");
            if (_stagedVersion is not null) return Report("restartRequired", _stagedVersion);
            var consent = Volatile.Read(ref _consentGeneration);
            // Recheck current signed metadata before applying; the check snapshot is only a UI hint.
            if ((await CheckCoreAsync(trust, ct)).State != "available" || _candidate is not { } candidate) return Status;
            var version = candidate.Version.ToString();
            Report("installing", version);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(TimeSpan.FromSeconds(15));
            var bytes = await DownloadAsync(FeedBase + $"hosts/{trust.Host}/releases/{version}/{ModuleName}",
                (int)candidate.Index.Size, attempt.Token);
            if (!ModuleMatches(candidate, bytes)) throw new InvalidDataException("The Review Tool DLL, compatibility or UI does not match the signed update.");

            await packageGate.WaitAsync(attempt.Token);
            try
            {
                // Manual remove wins if it completed while the network was in flight,
                // even if a later first install placed a new opt-in marker.
                if (consent != Volatile.Read(ref _consentGeneration) || !catalog.IsExplicitlyInstalled)
                    return Report(catalog.IsExplicitlyInstalled ? "idle" : "notInstalled");
                if (ReadTrust() is not { } current || current.BaseSha != trust.BaseSha || current.UiSha != trust.UiSha ||
                    !current.Key.AsSpan().SequenceEqual(trust.Key)) return Report("unavailable");
                await StageAsync(candidate, bytes, attempt.Token);
                _stagedVersion = version;
                return Report("restartRequired", version);
            }
            finally { packageGate.Release(); }
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound && !ct.IsCancellationRequested)
        {
            return Report("unavailable");
        }
        catch (Exception ex) when (IsExpectedFailure(ex) && !ct.IsCancellationRequested)
        {
            Debug.WriteLine($"TFT Review Tool update could not be staged: {ex.Message}");
            return Report("error");
        }
        finally { _flight.Release(); }
    }

    private async Task<TftReviewToolUpdateStatus> CheckCoreAsync(Trust trust, CancellationToken ct)
    {
        _candidate = null;
        Report("checking");
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attempt.CancelAfter(TimeSpan.FromSeconds(12));
        var root = FeedBase + $"hosts/{trust.Host}/";
        var index = await DownloadAsync(root + IndexName, IndexMaxBytes, attempt.Token);
        var signature = await DownloadAsync(root + SignatureName, SignatureBytes, attempt.Token);
        if (!catalog.IsExplicitlyInstalled) return Report("notInstalled");
        var candidate = VerifyIndex(index, signature, trust) ?? throw new InvalidDataException("Review Tool signature or metadata is invalid.");
        if (candidate.Version <= Version.Parse(InstalledVersion ?? trust.Host)) return Report("upToDate");
        if (!MatchesHost(candidate.Index, trust)) return Report("hostUpdateRequired", candidate.Version.ToString());
        _candidate = candidate;
        return Report("available", candidate.Version.ToString());
    }

    private Trust? ReadTrust()
    {
        // Do not inspect user-cache state under an elevated token, even with a configured key.
        if (!catalog.CanUseReviewToolCache || ParseVersion(catalog.DistributionVersion) is not { } version ||
            catalog.DistributionModuleSha256 is not { } baseSha) return null;
        try
        {
            var descriptor = Path.Combine(protectedAppRoot, "wwwroot", "tft-ui-manifest.json");
            if (TftAugmentCatalog.IsLinked(protectedAppRoot) ||
                TftAugmentCatalog.IsLinked(Path.GetDirectoryName(descriptor)!) || TftAugmentCatalog.IsLinked(descriptor) ||
                (trustedPublicKey ?? ReadBuiltInTrustKey()) is not { Length: > 0 and <= 512 } key) return null;
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(key, out var consumed);
            if (consumed != key.Length || verifier.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7") return null;
            var ui = TftAugmentCatalog.ReadModuleFileBounded(descriptor, TftAugmentCatalog.MaxModuleManifestSize);
            return new(version.ToString(), baseSha.ToUpperInvariant(), descriptor, Convert.ToHexString(SHA256.HashData(ui)), key);
        }
        catch (Exception ex) when (IsExpectedFailure(ex)) { return null; }
    }

    private static byte[]? ReadBuiltInTrustKey()
    {
        using var key = typeof(TftReviewToolUpdater).Assembly.GetManifestResourceStream(PublicKeyResource);
        if (key is null || key.Length is <= 0 or > 512) return null;
        var bytes = new byte[(int)key.Length];
        key.ReadExactly(bytes);
        return bytes;
    }

    private static Candidate? VerifyIndex(byte[] json, byte[] sig, Trust trust)
    {
        if (sig.Length != SignatureBytes) return null;
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(trust.Key, out _);
        if (!verifier.VerifyData(json, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return null;
        var index = JsonSerializer.Deserialize<SignedIndex>(json, IndexJson);
        if (index is not { Schema: 1, Channel: Channel, Size: > 0 and <= TftAugmentCatalog.MaxModuleSize } ||
            ParseVersion(index.PackageVersion) is not { } version || ParseVersion(index.HostVersion) is null ||
            !IsSha(index.Sha256) || !IsSha(index.BaseModuleSha256) || !IsSha(index.UiManifestSha256)) return null;
        return new(index, json, sig, trust, version);
    }

    private static bool IsSha(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static Version? ParseVersion(string? value) => value is { Length: <= 32 } &&
        Version.TryParse(value, out var version) && version.Build >= 0 && version.Revision < 0 && version.ToString() == value ? version : null;
    private static bool MatchesHost(SignedIndex index, Trust trust) => index.HostVersion == trust.Host &&
        string.Equals(index.UiManifestSha256, trust.UiSha, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(index.BaseModuleSha256, trust.BaseSha, StringComparison.OrdinalIgnoreCase);

    private bool ModuleMatches(Candidate candidate, byte[] bytes) =>
        MatchesHost(candidate.Index, candidate.Trust) && bytes.LongLength == candidate.Index.Size &&
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), candidate.Index.Sha256, StringComparison.OrdinalIgnoreCase) &&
        (verifyEmbeddedUi ?? VerifyEmbeddedUi)(bytes, candidate.Trust.DescriptorPath, candidate.Trust.Host);

    private static bool VerifyEmbeddedUi(byte[] dll, string descriptorPath, string version)
    {
        // Do not instantiate or execute new content while checking an update.
        using var stream = new MemoryStream(dll, writable: false);
        using var pe = new PEReader(stream);
        if (pe.PEHeaders.CorHeader is not { } header || header.ResourcesDirectory.Size is <= 4 or > TftAugmentCatalog.MaxModuleSize) return false;
        var metadata = pe.GetMetadataReader();
        if (metadata.GetString(metadata.GetAssemblyDefinition().Name) != "OwlRec.Plugin.TftAugments") return false;
        var section = pe.GetSectionData(header.ResourcesDirectory.RelativeVirtualAddress);
        using var descriptor = File.OpenRead(descriptorPath);
        return TftOptionalUiPackage.Read(descriptor, name =>
        {
            foreach (var id in metadata.ManifestResources)
            {
                var resource = metadata.GetManifestResource(id);
                if (!resource.Implementation.IsNil || metadata.GetString(resource.Name) != name) continue;
                if (resource.Offset < 0 || resource.Offset > header.ResourcesDirectory.Size - 4) return null;
                var reader = section.GetReader((int)resource.Offset, (int)(header.ResourcesDirectory.Size - resource.Offset));
                var length = reader.ReadInt32();
                if (length <= 0 || length > reader.RemainingBytes) return null;
                return new MemoryStream(reader.ReadBytes(length), writable: false);
            }
            return null;
        }, version) is not null;
    }

    private Candidate? ReadStoredCandidate(string directory, Trust trust)
    {
        try
        {
            if (TftAugmentCatalog.IsLinked(directory)) return null;
            var index = Path.Combine(directory, IndexName);
            var sig = Path.Combine(directory, SignatureName);
            if (TftAugmentCatalog.IsLinked(index) || TftAugmentCatalog.IsLinked(sig)) return null;
            return VerifyIndex(TftAugmentCatalog.ReadModuleFileBounded(index, IndexMaxBytes),
                TftAugmentCatalog.ReadModuleFileBounded(sig, SignatureBytes), trust);
        }
        catch (Exception ex) when (IsExpectedFailure(ex)) { return null; }
    }

    private async Task StageAsync(Candidate candidate, byte[] bytes, CancellationToken ct)
    {
        var parent = Path.Combine(CacheRoot, candidate.Trust.Host);
        var destination = Path.Combine(parent, candidate.Version.ToString());
        var stage = Path.Combine(parent, ".stage-" + Guid.NewGuid().ToString("N"));
        if (TftAugmentCatalog.IsLinked(CacheRoot) || TftAugmentCatalog.IsLinked(parent) ||
            TftAugmentCatalog.IsLinked(destination)) throw new IOException("Linked Review Tool cache path.");
        Directory.CreateDirectory(parent);
        if (Directory.Exists(destination) && ReadStoredCandidate(destination, candidate.Trust) is { } existing &&
            existing.Index.Sha256 != candidate.Index.Sha256)
            throw new InvalidDataException("Review Tool package versions are immutable.");
        Directory.CreateDirectory(stage);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(stage, ModuleName), bytes, ct);
            await File.WriteAllBytesAsync(Path.Combine(stage, IndexName), candidate.Json, ct);
            await File.WriteAllBytesAsync(Path.Combine(stage, SignatureName), candidate.Signature, ct);
            var native = new TftPluginManifest(candidate.Trust.Host, ModuleName, bytes.LongLength, candidate.Index.Sha256!, null);
            await File.WriteAllBytesAsync(Path.Combine(stage, NativeManifestName),
                JsonSerializer.SerializeToUtf8Bytes(native, OwlJsonOptions.Default), ct);
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(destination)) RemoveKnownFiles(destination);
            Directory.Move(stage, destination);
        }
        finally { RemoveKnownFiles(stage); }
    }

    internal void ClearAfterRemoval()
    {
        Interlocked.Increment(ref _consentGeneration);
        _startup = null;
        _baseLoadedVersion = null;
        _stagedVersion = null;
        _candidate = null;
        if (catalog.CanUseReviewToolCache && Directory.Exists(CacheRoot) && !TftAugmentCatalog.IsLinked(CacheRoot))
        {
            try
            {
                foreach (var host in Directory.EnumerateDirectories(CacheRoot))
                {
                    if (ParseVersion(Path.GetFileName(host)) is null || TftAugmentCatalog.IsLinked(host)) continue;
                    foreach (var directory in Directory.EnumerateDirectories(host))
                    {
                        var name = Path.GetFileName(directory);
                        if (ParseVersion(name) is not null ||
                            name.StartsWith(".stage-", StringComparison.Ordinal) && Guid.TryParseExact(name[7..], "N", out _))
                            RemoveKnownFiles(directory);
                    }
                    if (!Directory.EnumerateFileSystemEntries(host).Any()) Directory.Delete(host);
                }
            }
            catch (Exception ex) when (IsExpectedFailure(ex)) { Debug.WriteLine(ex.Message); }
        }
        Report("notInstalled");
    }

    private static void RemoveKnownFiles(string directory)
    {
        if (!Directory.Exists(directory) || TftAugmentCatalog.IsLinked(directory)) return;
        foreach (var file in new[] { ModuleName, NativeManifestName, IndexName, SignatureName })
            File.Delete(Path.Combine(directory, file));
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }

    private async Task<byte[]> DownloadAsync(string path, int max, CancellationToken ct)
    {
        using var response = await (feedHttp ?? Http).GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > max) throw new InvalidDataException("Oversize Review Tool download.");
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var result = new MemoryStream();
        var buffer = new byte[16 * 1024];
        for (int size; (size = await input.ReadAsync(buffer, ct)) > 0;)
        {
            if (result.Length + size > max) throw new InvalidDataException("Oversize Review Tool download.");
            result.Write(buffer, 0, size);
        }
        return result.ToArray();
    }

    private TftReviewToolUpdateStatus Report(string state, string? available = null)
    {
        if (!catalog.IsExplicitlyInstalled) { state = "notInstalled"; available = null; }
        var status = new TftReviewToolUpdateStatus(state, state == "notInstalled" ? null : InstalledVersion, available);
        Volatile.Write(ref _status, status);
        Changed?.Invoke(status);
        return status;
    }

    private static bool IsExpectedFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException or CryptographicException
            or JsonException or OperationCanceledException or BadImageFormatException or ArgumentException or InvalidOperationException;
}
