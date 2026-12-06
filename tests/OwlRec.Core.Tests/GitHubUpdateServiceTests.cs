using OwlRec.Core.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public class GitHubUpdateServiceTests
{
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
    public void SelectBestWindowsAsset_PrefersPatchZipWhenAvailable()
    {
        var assets = new List<GitHubReleaseAsset>
        {
            new("Owl.Rec-v1.5.0-win-x64.zip", "https://example.com/app.zip", 160_000_000),
            new("Owl.Rec-v1.5.0-Setup.exe", "https://example.com/setup.exe", 115_000_000),
            new("Owl.Rec-v1.5.0-patch.zip", "https://example.com/patch.zip", 2_500_000),
        };

        Assert.Equal("Owl.Rec-v1.5.0-patch.zip", GitHubUpdateService.SelectBestWindowsAsset(assets, isInstalledViaSetup: true)?.Name);
        Assert.Equal("Owl.Rec-v1.5.0-patch.zip", GitHubUpdateService.SelectBestWindowsAsset(assets, isInstalledViaSetup: false)?.Name);
    }

    [Fact]
    public void SelectBestWindowsAsset_PrefersSetupForInstalledMode_AndZipForPortableMode_WhenNoPatch()
    {
        var assets = new List<GitHubReleaseAsset>
        {
            new("Owl.Rec-v1.5.0-win-x64.zip", "https://example.com/app.zip", 160_000_000),
            new("Owl.Rec-v1.5.0-Setup.exe", "https://example.com/setup.exe", 115_000_000),
        };

        var installedPick = GitHubUpdateService.SelectBestWindowsAsset(assets, isInstalledViaSetup: true);
        var portablePick = GitHubUpdateService.SelectBestWindowsAsset(assets, isInstalledViaSetup: false);

        Assert.Equal("Owl.Rec-v1.5.0-Setup.exe", installedPick?.Name);
        Assert.Equal("Owl.Rec-v1.5.0-win-x64.zip", portablePick?.Name);
    }

    [Fact]
    public void SelectBestWindowsAsset_FallsBackWhenPreferredMissing()
    {
        var onlySetup = new List<GitHubReleaseAsset>
        {
            new("Owl.Rec-v1.5.0-Setup.exe", "https://example.com/setup.exe", 115_000_000),
        };

        var pick = GitHubUpdateService.SelectBestWindowsAsset(onlySetup, isInstalledViaSetup: false);
        Assert.Equal("Owl.Rec-v1.5.0-Setup.exe", pick?.Name);
    }
}
