using OwlRec.Core.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public class GitHubUpdateServiceTests
{
    [Theory]
    [InlineData("RecOwl-v1.0.0-Setup.exe", "v1.0.0", true)]
    [InlineData("RecOwl-v1.0.0-patch.zip", "v1.0.0", false)]
    [InlineData("Owl.Rec-v2.10.22-Setup.exe", "v2.10.22", false)]
    [InlineData("RecOwl-v1.0.1-patch.zip", "v1.0.1", true)]
    [InlineData("RecOwl-v1.0.1-patch.zip", "v1.0.2", false)]
    public void StableAssetIsProductAndTagBound(string name, string tag, bool expected) =>
        Assert.Equal(expected, GitHubUpdateService.IsStableAsset(name, tag));

    [Theory]
    [InlineData("1.0.0", "v1.0.1", true)]
    [InlineData("1.0.0", "1.1.0", true)]
    [InlineData("1.0.0", "v2.0.0-beta.1", true)]
    [InlineData("1.0.0", "v1.0.0", false)]
    [InlineData("1.2.0", "v1.1.9", false)]
    [InlineData("1.0.0+abc123", "v1.0.0", false)]
    public void IsNewerVersion_ComparesSemVerCorrectly(string current, string latest, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsNewerVersion(current, latest));
    }

    [Fact]
    public void SelectBestWindowsAsset_PrefersPatchZipWhenInstalledAndSetupOtherwise()
    {
        var assets = new List<GitHubReleaseAsset>
        {
            new("RecOwl-v2.0.0-win-x64.zip", "https://example.com/app.zip", 160_000_000),
            new("RecOwl-v2.0.0-Setup.exe", "https://example.com/setup.exe", 115_000_000),
            new("RecOwl-v2.0.0-patch.zip", "https://example.com/patch.zip", 1_800_000),
        };

        Assert.Equal("RecOwl-v2.0.0-patch.zip", GitHubUpdateService.SelectBestWindowsAsset(assets, isInstalledViaSetup: true)?.Name);
        Assert.Equal("RecOwl-v2.0.0-Setup.exe", GitHubUpdateService.SelectBestWindowsAsset(assets, isInstalledViaSetup: false)?.Name);
    }

    [Fact]
    public void SelectBestWindowsAsset_FallsBackToPatchOrZipWhenSetupMissing()
    {
        var onlyZips = new List<GitHubReleaseAsset>
        {
            new("RecOwl-v1.5.0-win-x64.zip", "https://example.com/app.zip", 160_000_000),
            new("RecOwl-v1.5.0-patch.zip", "https://example.com/patch.zip", 2_500_000),
        };

        var installedPick = GitHubUpdateService.SelectBestWindowsAsset(onlyZips, isInstalledViaSetup: true);
        var portablePick = GitHubUpdateService.SelectBestWindowsAsset(onlyZips, isInstalledViaSetup: false);

        Assert.Equal("RecOwl-v1.5.0-patch.zip", installedPick?.Name);
        Assert.Equal("RecOwl-v1.5.0-win-x64.zip", portablePick?.Name);
    }

    [Fact]
    public void SelectBestWindowsAsset_FallsBackWhenPreferredMissing()
    {
        var onlySetup = new List<GitHubReleaseAsset>
        {
            new("RecOwl-v1.5.0-Setup.exe", "https://example.com/setup.exe", 115_000_000),
        };

        var pick = GitHubUpdateService.SelectBestWindowsAsset(onlySetup, isInstalledViaSetup: false);
        Assert.Equal("RecOwl-v1.5.0-Setup.exe", pick?.Name);
    }

    [Theory]
    [InlineData("RecOwl.dll", true)]
    [InlineData("wwwroot/assets/index-abc123.js", true)]
    [InlineData("Assets/owlrec-logo.png", true)]
    [InlineData("../evil.dll", false)]
    [InlineData("wwwroot/../../evil.dll", false)]
    [InlineData("C:\\evil.dll", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("", false)]
    public void IsSafeRelativePath_ValidatesPathsStrictly(string path, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsSafeRelativePath(path));
    }

    [Theory]
    [InlineData("https://raw.githubusercontent.com/XiaoMo-1119/RecOwl/recowl-updates/manifest.json", true)]
    [InlineData("https://github.com/XiaoMo-1119/RecOwl/releases", true)]
    [InlineData("http://raw.githubusercontent.com/XiaoMo-1119/RecOwl/recowl-updates/manifest.json", false)]
    [InlineData("https://evil.example.com/manifest.json", false)]
    public void IsAllowedUpdateHost_RestrictsToTrustedHttpsHosts(string url, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsAllowedUpdateHost(new Uri(url)));
    }

    [Fact]
    public void ComputeChangedDeltaFiles_SkipsIdenticalAndSelectsModifiedOrMissing()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "owlrec-delta-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(Path.Combine(tempDir, "wwwroot"));
        try
        {
            var unchangedPath = Path.Combine(tempDir, "RecOwl.dll");
            var modifiedPath = Path.Combine(tempDir, "wwwroot", "index.html");
            File.WriteAllText(unchangedPath, "same-binary-content");
            File.WriteAllText(modifiedPath, "old-html");

            var unchangedHash = GitHubUpdateService.ComputeFileSha256Hex(unchangedPath);
            var manifest = new DeltaManifest(
                "2.1.0",
                "https://raw.githubusercontent.com/XiaoMo-1119/RecOwl/recowl-updates/payload/",
                [
                    new DeltaFileEntry("RecOwl.dll", 19, unchangedHash),
                    new DeltaFileEntry("wwwroot/index.html", 8, new string('A', 64)),
                    new DeltaFileEntry("wwwroot/assets/new-bundle.js", 1024, new string('B', 64)),
                    new DeltaFileEntry("../traversal.dll", 10, new string('C', 64)),
                ]);

            var changed = GitHubUpdateService.ComputeChangedDeltaFiles(manifest, tempDir);
            Assert.Equal(2, changed.Count);
            Assert.Contains(changed, c => c.Path == "wwwroot/index.html");
            Assert.Contains(changed, c => c.Path == "wwwroot/assets/new-bundle.js");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BuildApplyProcessStartInfo_UsesRunAsVerbWhenElevationRequired()
    {
        var elevated = GitHubUpdateService.BuildApplyProcessStartInfo(@"C:\temp\apply.ps1", requiresElevation: true);
        Assert.Equal("powershell.exe", elevated.FileName);
        Assert.True(elevated.UseShellExecute);
        Assert.Equal("runas", elevated.Verb);
        Assert.Equal(System.Diagnostics.ProcessWindowStyle.Hidden, elevated.WindowStyle);

        var direct = GitHubUpdateService.BuildApplyProcessStartInfo(@"C:\temp\apply.ps1", requiresElevation: false);
        Assert.Equal("powershell.exe", direct.FileName);
        Assert.False(direct.UseShellExecute);
        Assert.True(direct.CreateNoWindow);
        Assert.True(string.IsNullOrEmpty(direct.Verb));
    }

    [Fact]
    public void BuildApplyUpdateScript_DeElevatesRestartViaExplorerWhenElevated()
    {
        var elevatedScript = GitHubUpdateService.BuildApplyUpdateScript(
            currentProcessId: 1234,
            payloadRoot: @"C:\Users\test\AppData\Local\RecOwl\updates\staging",
            targetDir: @"C:\Program Files (x86)\RecOwl",
            exeToRestart: @"C:\Program Files (x86)\RecOwl\RecOwl.exe",
            backupDir: @"C:\Users\test\AppData\Local\RecOwl\updates\rollback-1",
            isPerFileDelta: true,
            isPatchAsset: true,
            deElevateRestart: true);

        Assert.Contains("Start-Process -FilePath 'explorer.exe'", elevatedScript);
        Assert.Contains("Assert-NoReparseChain $srcRoot $f.FullName", elevatedScript);
        Assert.Contains("Remove-Item -LiteralPath $MyInvocation.MyCommand.Path", elevatedScript);

        var normalScript = GitHubUpdateService.BuildApplyUpdateScript(
            currentProcessId: 1234,
            payloadRoot: @"C:\Users\test\AppData\Local\RecOwl\updates\staging",
            targetDir: @"C:\Portable\RecOwl",
            exeToRestart: @"C:\Portable\RecOwl\RecOwl.exe",
            backupDir: @"C:\Users\test\AppData\Local\RecOwl\updates\rollback-2",
            isPerFileDelta: true,
            isPatchAsset: true,
            deElevateRestart: false);

        Assert.DoesNotContain("Start-Process -FilePath 'explorer.exe'", normalScript);
    }

    [Fact]
    public void IsSelfContainedInstall_DetectsRuntimeBinaries()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "owlrec-install-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            Assert.False(GitHubUpdateService.IsSelfContainedInstall(tempDir));
            File.WriteAllText(Path.Combine(tempDir, "RecOwl.dll"), "stub");
            Assert.False(GitHubUpdateService.IsSelfContainedInstall(tempDir));
            File.WriteAllText(Path.Combine(tempDir, "coreclr.dll"), "stub");
            Assert.True(GitHubUpdateService.IsSelfContainedInstall(tempDir));
            Assert.True(GitHubUpdateService.CanApplyInPlaceDelta(tempDir));
            Assert.False(GitHubUpdateService.RequiresElevationForTargetDir(tempDir));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
