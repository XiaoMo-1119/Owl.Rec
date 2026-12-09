using System.Diagnostics;
using OwlRec.Core.Services;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class InstallationLayoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "owlrec-layout-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void OwlRecKeepsLegacyDataButNeverReusesItsStagedUpdates()
    {
        Assert.Equal(Path.Combine(_root, "OwlRec"), AppPaths.ResolveDataRoot(_root));
        var oldDb = Write(_root, "OwlRec/owlrec.db", "existing library");
        Write(_root, "OwlRec/settings.json", "custom settings");
        Write(_root, "OwlRec/updates/pending.exe", "beta staging");
        var paths = new AppPaths(AppPaths.ResolveDataRoot(_root));
        Assert.Equal(oldDb, paths.DatabasePath);
        Assert.Equal("custom settings", File.ReadAllText(paths.SettingsPath));
        Assert.False(File.Exists(Path.Combine(paths.UpdatesDir, "pending.exe")));
        Assert.True(File.Exists(Path.Combine(paths.DataRoot, "updates", "pending.exe")));
        Directory.CreateDirectory(Path.Combine(_root, "RecOwl"));
        Assert.Equal(paths.DataRoot, AppPaths.ResolveDataRoot(_root));
        var interim = Write(_root, "RecOwl/owlrec.db", "interim library");
        var interimPaths = new AppPaths(AppPaths.ResolveDataRoot(_root));
        Assert.Equal(interim, interimPaths.DatabasePath);
        Assert.NotEqual(Path.Combine(interimPaths.DataRoot, "recowl-updates"), interimPaths.UpdatesDir);
        Assert.True(File.Exists(oldDb));
    }

    [Fact]
    public void FlatAndOrganizedLayoutsKeepTheSameInstallRootAndCustomConfig()
    {
        var oldConfig = Write(_root, "Config/darktide_patterns.json", "custom");
        var program = Path.Combine(_root, "app");
        Directory.CreateDirectory(program);
        var defaultConfig = Write(program, "Config/darktide_patterns.json", "default");

        Assert.Equal(_root, InstallationLayout.ResolveInstallRoot(_root));
        Assert.Equal(program, InstallationLayout.ResolveInstallRoot(program));
        Assert.Equal(defaultConfig, InstallationLayout.ResolveDarktidePatternsPath(program));

        Write(program, InstallationLayout.LayoutMarkerFileName, "marker");
        Assert.Equal(_root, InstallationLayout.ResolveInstallRoot(program + Path.DirectorySeparatorChar));
        Assert.Equal(oldConfig, InstallationLayout.ResolveDarktidePatternsPath(program));
        Assert.True(InstallationLayout.IsProtectedProgramDirectory(_root, program));
        Assert.True(InstallationLayout.IsProtectedProgramDirectory(Path.Combine(program, "wwwroot"), program));
        Assert.False(InstallationLayout.IsProtectedProgramDirectory(Path.Combine(_root, "Videos"), program));
        File.Delete(oldConfig);
        Assert.Equal(defaultConfig, InstallationLayout.ResolveDarktidePatternsPath(program));
    }

    [Fact]
    public void InstalledBridgeUsesSetupOnceButOrganizedAndPortableUseDelta()
    {
        Write(_root, InstallationLayout.InventoryFileName, "bridge");
        var program = Path.Combine(_root, "app");
        Write(program, InstallationLayout.LayoutMarkerFileName, "marker");

        Assert.True(GitHubUpdateService.ShouldUseLayoutInstaller(_root, true, true));
        Assert.False(GitHubUpdateService.ShouldUseLayoutInstaller(_root, true, false));
        Assert.False(GitHubUpdateService.ShouldUseLayoutInstaller(_root, false, true));
        Assert.False(GitHubUpdateService.ShouldUseLayoutInstaller(program, true, true));
    }

    [Fact]
    public void FlatBridgeInDirectoryNamedAppKeepsItsOwnInstallRoot()
    {
        var flat = Path.Combine(_root, "app");
        Write(flat, InstallationLayout.InventoryFileName, "bridge");
        Assert.Equal(flat, InstallationLayout.ResolveInstallRoot(flat));
        Assert.True(GitHubUpdateService.ShouldUseLayoutInstaller(flat, true, true));
    }

    [Fact]
    public void CustomSetupRootUsesVideosBesideAppAndUpgradesInPlace()
    {
        var chosen = Path.Combine(_root, "My recordings app 安裝");
        var program = Path.Combine(chosen, "app");
        Write(program, InstallationLayout.LayoutMarkerFileName, "app");
        Write(chosen, "unins000.exe", "fixture");
        Assert.Equal(Path.Combine(chosen, "Videos"), AppSettings.GetDefaultOutputDirectory(program));
        Assert.Contains("/DIR=" + chosen, GitHubUpdateService.BuildInstallerStartInfo("Setup.exe", chosen).ArgumentList);
        Assert.DoesNotContain(GitHubUpdateService.BuildInstallerStartInfo("Setup.exe", _root).ArgumentList,
            value => value.StartsWith("/DIR=", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task UpdatingDeletesOnlyKnownObsoleteDllsAndRestoresOnFailure(bool delta, bool restartWorks)
    {
        if (!OperatingSystem.IsWindows()) return;
        var app = Path.Combine(_root, "app");
        var source = Path.Combine(_root, "stage");
        var backup = Path.Combine(_root, "backup");

        Write(app, InstallationLayout.LayoutMarkerFileName, "app");
        var oldApp = Write(app, "OwlRec.dll", "old app");
        var oldCore = Write(app, "OwlRec.Core.dll", "old core");
        var obsolete = Write(app, "x64/obsolete.dll", "old dependency");
        var tweaked = Write(app, "custom.dll", "user edited");
        var original = Write(_root, "known-original.dll", "original");
        var unknown = Write(app, "user-only.dll", "unknown");
        var shared = Write(app, "keep.dll", "kept");
        var recording = Write(_root, "Videos/recording.mp4", "keep me");
        var plugin = Write(_root, "Plugins/tft-augments/helper.dll", "keep me too");

        string Line(string file, string name) => GitHubUpdateService.ComputeFileSha256Hex(file) + " " + name;
        var oldList = string.Join("\n",
            Line(oldApp, "OwlRec.dll"), Line(oldCore, "OwlRec.Core.dll"), Line(obsolete, "x64/obsolete.dll"),
            Line(original, "custom.dll"), Line(shared, "keep.dll"));
        var inventory = Write(app, InstallationLayout.InventoryFileName, oldList);

        var newApp = Write(source, "OwlRec.dll", "new app");
        var newList = string.Join("\n", Line(newApp, "OwlRec.dll"), Line(oldCore, "OwlRec.Core.dll"), Line(shared, "keep.dll"));
        Write(source, InstallationLayout.InventoryFileName, newList);

        var restart = restartWorks
            ? Path.Combine(Environment.SystemDirectory, "whoami.exe")
            : Path.Combine(_root, "nonexistent.exe");
        var script = Write(_root, "apply.ps1",
            GitHubUpdateService.BuildApplyUpdateScript(int.MaxValue, source, app, restart, backup, delta, !delta, false));
        var pwsh = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script })
            pwsh.ArgumentList.Add(arg);

        using var process = Process.Start(pwsh)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(process.ExitCode == (restartWorks ? 0 : 1), $"Update exited {process.ExitCode}:\n{await errors}\n{await output}");
        Assert.Equal(!restartWorks, File.Exists(obsolete));
        Assert.Equal(restartWorks ? "new app" : "old app", File.ReadAllText(oldApp));
        Assert.Equal(restartWorks ? newList : oldList, File.ReadAllText(inventory));
        Assert.Equal("user edited", File.ReadAllText(tweaked));
        Assert.Equal("unknown", File.ReadAllText(unknown));
        Assert.Equal("kept", File.ReadAllText(shared));
        Assert.Equal("keep me", File.ReadAllText(recording));
        Assert.Equal("keep me too", File.ReadAllText(plugin));
    }

    private static string Write(string root, string relativePath, string contents)
    {
        var path = Path.GetFullPath(Path.Combine(root, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}