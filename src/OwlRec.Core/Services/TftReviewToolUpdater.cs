using System.Diagnostics;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Services;

public sealed record TftReviewToolUpdateStatus(string State, string? InstalledVersion, string? AvailableVersion,
    string? HostVersion = null, string? CompatibleHostVersion = null, string? InstalledSource = null,
    bool IndependentUpdatesSupported = false, string? ReleaseNotes = null, string? InstalledReleaseNotes = null);

/// <summary>The signed TFT Helper channel. The recorder never updates itself here.</summary>
internal sealed class TftReviewToolUpdater(
    TftAugmentCatalog catalog, string protectedAppRoot, HttpClient? feedHttp = null,
    byte[]? trustedPublicKey = null)
{
    private const string PublicKeyResource = "OwlRec.TftReviewTool.UpdateSpki";
    internal const string FeedBase = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/tft-review-tool-updates/v2/";
    internal const string Channel = "owlrec-tft-review-tool-v2";
    internal const string NativeAbi = "owlrec-tft-helper-native-v1";
    private const string CacheNamespace = "signed-v2";
    private const string ModuleName = "OwlRec.Plugin.TftAugments.dll";
    private const string NativeManifestName = "plugin-manifest.json";
    private const string IndexName = "manifest.json";
    private const string SignatureName = "manifest.sig";
    private const string FloorName = "accepted.index";
    private const int IndexMaxBytes = 8192;
    private const int SignatureBytes = 64;
    private const int MaxCacheEntries = 64;
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false });
    private static readonly JsonSerializerOptions IndexJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 3
    };

    internal sealed record SignedIndex(int Schema, string? Channel, int Revision, string? PackageVersion, string? HostVersion,
        string? NativeAbi, string? BaseModuleSha256, string? UiManifestSha256, long Size, string? Sha256,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReplacementUiManifestSha256 = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReleaseNotes = null);
    internal sealed record TrustedModule(string DllPath, string ManifestPath, string Sha256, string Version, int Revision,
        string? ReplacementUiManifestSha256 = null, string? ReleaseNotes = null);
    private sealed record Trust(string Host, string BaseSha, string DescriptorPath, string UiSha, byte[] Key, bool SupportsReplacementUi);
    private sealed record Candidate(SignedIndex Index, byte[] Json, byte[] Signature, Trust Trust, TftHelperReleaseVersion Version)
    {
        internal string Label => Index.PackageVersion!;
        internal string RevisionPath => Index.Revision.ToString(CultureInfo.InvariantCulture);
    }
    private readonly SemaphoreSlim _flight = new(1, 1);
    private TftReviewToolUpdateStatus? _status;
    private TrustedModule? _startup;
    private string? _baseLoadedVersion;
    private Candidate? _candidate;
    private Candidate? _staged;
    private int _consentGeneration;
    internal event Action<TftReviewToolUpdateStatus>? Changed;
    private string CacheRoot => Path.Combine(catalog.ReviewToolCacheRoot, CacheNamespace);
    private string? InstalledVersion => _startup?.Version ?? _baseLoadedVersion;
    private string? InstalledSource => _startup is not null ? "signed" : _baseLoadedVersion is not null ? "hostPinned" : null;

    internal TftReviewToolUpdateStatus Status
    {
        get
        {
            if (!catalog.IsExplicitlyInstalled) return new("notInstalled", null, null);
            var staged = Volatile.Read(ref _staged);
            var current = Volatile.Read(ref _status);
            if (current is not null && current.State is not "notInstalled" &&
                (staged is null || current.State == "restartRequired"))
                return current with { InstalledVersion = InstalledVersion, InstalledSource = InstalledSource, InstalledReleaseNotes = _startup?.ReleaseNotes };
            return Describe(staged is null ? "idle" : "restartRequired", staged?.Label, staged?.Index.HostVersion, staged?.Index.ReleaseNotes);
        }
    }

    internal bool CanCheckAutomatically => catalog.IsExplicitlyInstalled && ReadTrust() is not null;

    // Same-build recovery is independently pinned by Owl.Rec. It works even
    // on builds that don't ship a public key for the separate signed channel.
    internal TftReviewToolUpdateStatus ReportHostStatus(string state) =>
        state == "hostCompatible" && Volatile.Read(ref _staged) is { } staged
            ? Report("restartRequired", staged.Label, staged.Index.HostVersion)
            : Report(state);

    // Read once at host startup. Staging never changes the analyzer used by an active recorder.
    internal TrustedModule? SelectStartupModule(Func<bool> canActivate)
    {
        if (!catalog.IsExplicitlyInstalled || ReadTrust() is not { } trust) return null;
        try
        {
            foreach (var (directory, candidate) in ReadStoredCandidates(trust))
            {
                var dll = Path.Combine(directory, ModuleName);
                var manifest = Path.Combine(directory, NativeManifestName);
                if (TftAugmentCatalog.IsLinked(dll) || TftAugmentCatalog.IsLinked(manifest)) continue;
                try
                {
                    var bytes = TftAugmentCatalog.ReadModuleFileBounded(dll, TftAugmentCatalog.MaxModuleSize);
                    var native = JsonSerializer.Deserialize<TftPluginManifest>(
                        TftAugmentCatalog.ReadModuleFileBounded(manifest, TftAugmentCatalog.MaxModuleManifestSize), OwlJsonOptions.Default);
                    if (native is null || native.Version != trust.Host || native.FileName != ModuleName ||
                        native.Size != candidate.Index.Size || !string.Equals(native.Sha256, candidate.Index.Sha256, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!ModuleMatches(candidate, bytes)) continue;
                    if (canActivate()) return new(dll, manifest, candidate.Index.Sha256!, candidate.Label, candidate.Index.Revision,
                        candidate.Index.ReplacementUiManifestSha256, candidate.Index.ReleaseNotes);
                    // A restart during active/unknown TFT is not permission to
                    // switch helpers. Retain the staged update for an idle restart.
                    Volatile.Write(ref _staged, candidate);
                    return null;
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

    internal void SetStartupModule(TrustedModule? module)
    {
        _startup = module;
        if (module is not null) _baseLoadedVersion = null;
    }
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
            if (Volatile.Read(ref _staged) is { } staged) return Report("restartRequired", staged.Label, staged.Index.HostVersion, staged.Index.ReleaseNotes);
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

    internal async Task<TftReviewToolUpdateStatus> ApplyAsync(SemaphoreSlim operationGate, SemaphoreSlim packageGate,
        Func<string?> publicationBlocker, CancellationToken ct)
    {
        if (!await _flight.WaitAsync(0, ct)) return Status;
        try
        {
            if (!catalog.IsExplicitlyInstalled) return Report("notInstalled");
            if (ReadTrust() is not { } trust) return Report("unavailable");
            if (Volatile.Read(ref _staged) is { } staged) return Report("restartRequired", staged.Label, staged.Index.HostVersion, staged.Index.ReleaseNotes);
            if (publicationBlocker() is { } initialBlocker) return Report(initialBlocker);
            var consent = Volatile.Read(ref _consentGeneration);
            // Recheck current signed metadata before applying; the check snapshot is only a UI hint.
            if ((await CheckCoreAsync(trust, ct)).State != "available" || _candidate is not { } candidate) return Status;
            Report("installing", candidate.Label, candidate.Index.HostVersion, candidate.Index.ReleaseNotes);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(TimeSpan.FromSeconds(15));
            var bytes = await DownloadAsync(FeedBase + $"hosts/{trust.Host}/releases/{candidate.RevisionPath}/{ModuleName}",
                (int)candidate.Index.Size, attempt.Token);
            if (!ModuleMatches(candidate, bytes)) throw new InvalidDataException("The Review Tool DLL, compatibility or UI does not match the signed update.");

            // Do not occupy recording controls during download or PE/hash
            // verification. Removal may hold packageGate while waiting for
            // operationGate; like host repair, never wait for that second
            // gate while holding recording controls.
            await operationGate.WaitAsync(attempt.Token);
            try
            {
                if (!await packageGate.WaitAsync(0, attempt.Token)) return Report("waitingForIdle");
                try
                {
                    // Manual remove wins even if a later first install places a new opt-in marker.
                    if (consent != Volatile.Read(ref _consentGeneration) || !catalog.IsExplicitlyInstalled)
                        return Report(catalog.IsExplicitlyInstalled ? "idle" : "notInstalled");
                    if (publicationBlocker() is { } blocker) return Report(blocker);
                    if (ReadTrust() is not { } current || current.Host != trust.Host || current.BaseSha != trust.BaseSha ||
                        current.UiSha != trust.UiSha || !current.Key.AsSpan().SequenceEqual(trust.Key)) return Report("unavailable");
                    if (await StageAsync(candidate, bytes, publicationBlocker, attempt.Token) is { } commitBlocker)
                        return Report(commitBlocker);
                    Volatile.Write(ref _staged, candidate);
                    return Report("restartRequired", candidate.Label, candidate.Index.HostVersion, candidate.Index.ReleaseNotes);
                }
                finally { packageGate.Release(); }
            }
            finally { operationGate.Release(); }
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
        if (!MatchesHost(candidate.Index, trust)) return Report("hostUpdateRequired", candidate.Label, candidate.Index.HostVersion);
        var blocked = RevisionBlocker(candidate, ReadStoredCandidates(trust));
        if (blocked is not null) return Report(blocked, compatibleHost: candidate.Index.HostVersion);
        if (string.Equals(candidate.Index.Sha256, _startup?.Sha256 ?? trust.BaseSha, StringComparison.OrdinalIgnoreCase))
            return Report("upToDate", compatibleHost: candidate.Index.HostVersion);
        _candidate = candidate;
        return Report("available", candidate.Label, candidate.Index.HostVersion, candidate.Index.ReleaseNotes);
    }

    private Trust? ReadTrust()
    {
        // Do not inspect user-cache state under an elevated token, even with a configured key.
        if (!catalog.CanUseReviewToolCache || ParseHostVersion(catalog.DistributionVersion) is not { } version ||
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
            return new(version.ToString(), baseSha.ToUpperInvariant(), descriptor, Convert.ToHexString(SHA256.HashData(ui)), key,
                TftOptionalUiPackage.SupportsSignedReplacement(ui, version.ToString()));
        }
        catch (Exception ex) when (IsExpectedFailure(ex)) { return null; }
    }

    internal static byte[]? ReadBuiltInTrustKey()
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
        verifier.ImportSubjectPublicKeyInfo(trust.Key, out var consumed);
        if (consumed != trust.Key.Length) return null;
        if (!verifier.VerifyData(json, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return null;
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 3 });
        if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (document.RootElement.EnumerateObject().Any(property => !names.Add(property.Name))) return null;
        var index = JsonSerializer.Deserialize<SignedIndex>(json, IndexJson);
        if (index is not { Schema: 2 or 3, Channel: Channel, Revision: > 0, Size: > 0 and <= TftAugmentCatalog.MaxModuleSize } ||
            TftHelperReleaseVersion.Parse(index.PackageVersion) is not { } version || ParseHostVersion(index.HostVersion) is null ||
            !IsSha(index.Sha256) || !IsSha(index.BaseModuleSha256) || !IsSha(index.UiManifestSha256) ||
            (names.Contains("releaseNotes") && !IsReleaseNotes(index.ReleaseNotes)) ||
            (index.Schema == 2 ? names.Contains("replacementUiManifestSha256") : !IsSha(index.ReplacementUiManifestSha256))) return null;
        return new(index, json, sig, trust, version);
    }

    private static bool IsReleaseNotes(string? value) =>
        value is { Length: > 0 and <= 320 } && value == value.Trim() &&
        value.All(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));

    private static bool IsSha(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static Version? ParseHostVersion(string? value) => value is { Length: <= 32 } &&
        Version.TryParse(value, out var version) && version.Build >= 0 && version.Revision < 0 && version.ToString() == value ? version : null;
    private static int? ParseRevision(string value) => value is { Length: > 0 and <= 10 } &&
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 &&
        value == parsed.ToString(CultureInfo.InvariantCulture) ? parsed : null;
    private static bool MatchesHost(SignedIndex index, Trust trust) => index.HostVersion == trust.Host && index.NativeAbi == NativeAbi &&
        (index.Schema == 2 || trust.SupportsReplacementUi) &&
        string.Equals(index.UiManifestSha256, trust.UiSha, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(index.BaseModuleSha256, trust.BaseSha, StringComparison.OrdinalIgnoreCase);

    private bool ModuleMatches(Candidate candidate, byte[] bytes) =>
        MatchesHost(candidate.Index, candidate.Trust) && bytes.LongLength == candidate.Index.Size &&
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), candidate.Index.Sha256, StringComparison.OrdinalIgnoreCase) &&
        VerifyEmbeddedUi(bytes, candidate.Trust.DescriptorPath, candidate.Trust.Host, candidate.Index.ReplacementUiManifestSha256);

    private static bool VerifyEmbeddedUi(byte[] dll, string descriptorPath, string version, string? replacementUiSha)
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
        }, version, replacementUiSha) is not null;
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

    private List<(string Directory, Candidate Candidate)> ReadStoredCandidates(Trust trust)
    {
        var parent = Path.Combine(CacheRoot, trust.Host);
        if (TftAugmentCatalog.IsLinked(CacheRoot) || TftAugmentCatalog.IsLinked(parent))
            throw new IOException("Linked Review Tool cache path.");
        if (!Directory.Exists(parent)) return [];
        var folders = Directory.EnumerateDirectories(parent).Take(MaxCacheEntries + 1).ToArray();
        if (folders.Length > MaxCacheEntries) throw new InvalidDataException("Unexpected Review Tool cache inventory.");
        var results = new List<(string Directory, Candidate Candidate)>();
        foreach (var directory in folders)
        {
            if (ParseRevision(Path.GetFileName(directory)) is not { } revision ||
                ReadStoredCandidate(directory, trust) is not { } candidate || candidate.Index.Revision != revision ||
                !MatchesHost(candidate.Index, trust)) continue;
            results.Add((directory, candidate));
        }
        results.Sort((a, b) => b.Candidate.Index.Revision.CompareTo(a.Candidate.Index.Revision));
        return results;
    }

    private Candidate? ReadFloor(Trust trust)
    {
        var path = Path.Combine(CacheRoot, trust.Host, FloorName);
        try
        {
            if (!File.Exists(path) || TftAugmentCatalog.IsLinked(path)) return null;
            var bytes = TftAugmentCatalog.ReadModuleFileBounded(path, IndexMaxBytes + SignatureBytes);
            if (bytes.Length <= SignatureBytes) return null;
            var candidate = VerifyIndex(bytes[SignatureBytes..], bytes[..SignatureBytes], trust);
            return candidate is not null && MatchesHost(candidate.Index, trust) ? candidate : null;
        }
        catch (Exception ex) when (IsExpectedFailure(ex)) { return null; }
    }

    private string? RevisionBlocker(Candidate remote, List<(string Directory, Candidate Candidate)> stored)
    {
        // Compare against *signed metadata* even if the newest DLL is broken
        // and startup had to use a previously verified local build.
        var floor = ReadFloor(remote.Trust);
        var latest = stored.Count == 0 ? null : stored[0].Candidate;
        if (latest is not null && (floor is null || latest.Index.Revision > floor.Index.Revision)) floor = latest;
        else if (latest is not null && floor is not null && latest.Index.Revision == floor.Index.Revision && latest.Index != floor.Index)
            return "updateRejected";
        var received = remote.Index.Revision;
        var loaded = _startup?.Revision ?? 0;
        if (received < Math.Max(loaded, floor?.Index.Revision ?? 0)) return "updateRejected";
        if (floor is not null && received == floor.Index.Revision)
            return remote.Index == floor.Index && received == loaded ? "upToDate" : "updateRejected";
        if (received == loaded) return "updateRejected";
        var runningRelease = TftHelperReleaseVersion.Parse(_startup?.Version);
        if (runningRelease is not null && remote.Version.CompareTo(runningRelease) <= 0 ||
            floor is not null && remote.Version.CompareTo(floor.Version) <= 0) return "updateRejected";
        return null;
    }

    private async Task<string?> StageAsync(Candidate candidate, byte[] bytes, Func<string?> publicationBlocker, CancellationToken ct)
    {
        var parent = Path.Combine(CacheRoot, candidate.Trust.Host);
        var destination = Path.Combine(parent, candidate.RevisionPath);
        var stage = Path.Combine(parent, ".stage-" + Guid.NewGuid().ToString("N"));
        if (TftAugmentCatalog.IsLinked(CacheRoot) || TftAugmentCatalog.IsLinked(parent) ||
            TftAugmentCatalog.IsLinked(destination)) throw new IOException("Linked Review Tool cache path.");
        Directory.CreateDirectory(parent);
        var stored = ReadStoredCandidates(candidate.Trust);
        if (RevisionBlocker(candidate, stored) is { } rejected) return rejected;
        if (Directory.Exists(destination)) throw new InvalidDataException("Review Tool revisions are immutable.");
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
            if (publicationBlocker() is { } blocker) return blocker;
            Directory.Move(stage, destination);
            RememberAcceptedIndex(parent, candidate);
            foreach (var (directory, old) in stored.Skip(3))
                if (old.Index.Revision != _startup?.Revision)
                {
                    try { RemoveKnownFiles(directory); }
                    catch (Exception ex) when (IsExpectedFailure(ex)) { Debug.WriteLine(ex.Message); }
                }
            return null;
        }
        finally { RemoveKnownFiles(stage); }
    }

    private static void RememberAcceptedIndex(string parent, Candidate candidate)
    {
        // Redundant signed metadata survives loss of the candidate DLL/manifest.
        // The atomically published revision also carries the signed floor.
        var destination = Path.Combine(parent, FloorName);
        var temporary = Path.Combine(parent, ".accepted-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (TftAugmentCatalog.IsLinked(destination)) return;
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(candidate.Signature);
                stream.Write(candidate.Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        catch (Exception ex) when (IsExpectedFailure(ex)) { Debug.WriteLine(ex.Message); }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (IsExpectedFailure(ex)) { Debug.WriteLine(ex.Message); }
        }
    }

    internal void ClearAfterRemoval()
    {
        Interlocked.Increment(ref _consentGeneration);
        _startup = null;
        _baseLoadedVersion = null;
        Volatile.Write(ref _staged, null);
        _candidate = null;
        if (catalog.CanUseReviewToolCache && Directory.Exists(CacheRoot) && !TftAugmentCatalog.IsLinked(CacheRoot))
        {
            try
            {
                foreach (var host in Directory.EnumerateDirectories(CacheRoot))
                {
                    if (ParseHostVersion(Path.GetFileName(host)) is null || TftAugmentCatalog.IsLinked(host)) continue;
                    foreach (var directory in Directory.EnumerateDirectories(host))
                    {
                        var name = Path.GetFileName(directory);
                        if (ParseRevision(name) is not null ||
                            name.StartsWith(".stage-", StringComparison.Ordinal) && Guid.TryParseExact(name[7..], "N", out _))
                            RemoveKnownFiles(directory);
                    }
                    File.Delete(Path.Combine(host, FloorName));
                    if (!Directory.EnumerateFileSystemEntries(host).Any()) Directory.Delete(host);
                }
                if (!Directory.EnumerateFileSystemEntries(CacheRoot).Any()) Directory.Delete(CacheRoot);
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

    private TftReviewToolUpdateStatus Describe(string state, string? available = null, string? compatibleHost = null, string? releaseNotes = null) =>
        new(state, InstalledVersion, available, catalog.DistributionVersion,
            compatibleHost ?? (_startup is not null ? catalog.DistributionVersion : null),
            InstalledSource, CanCheckAutomatically, releaseNotes, _startup?.ReleaseNotes);

    private TftReviewToolUpdateStatus Report(string state, string? available = null, string? compatibleHost = null, string? releaseNotes = null)
    {
        var status = state == "notInstalled" || !catalog.IsExplicitlyInstalled
            ? new TftReviewToolUpdateStatus("notInstalled", null, null)
            : Describe(state, available, compatibleHost, releaseNotes);
        Volatile.Write(ref _status, status);
        Changed?.Invoke(status);
        return status;
    }

    private static bool IsExpectedFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException or CryptographicException
            or JsonException or OperationCanceledException or BadImageFormatException or ArgumentException or InvalidOperationException;
}
