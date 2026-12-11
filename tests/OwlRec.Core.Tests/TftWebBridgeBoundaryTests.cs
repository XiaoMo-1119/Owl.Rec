using OwlRec.App.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftWebBridgeBoundaryTests
{
    [Theory]
    [InlineData("tft-augments:status")]
    [InlineData("tft-augments:uiStatus")]
    [InlineData("tft-augments:install")]
    [InlineData("tft-augments:remove")]
    [InlineData("tft-augments:update-status")]
    [InlineData("tft-augments:check-update")]
    [InlineData("tft-augments:apply-update")]
    [InlineData("app:getBootstrap")]
    [InlineData("settings:save")]
    [InlineData("clips:list")]
    public void BaseInstallerAndRecordingRoutesRemainAvailable(string command) =>
        Assert.False(TftBridgePolicy.RequiresPlugin(command));

    [Theory]
    [InlineData("tft-augments:review")]
    [InlineData("tft-augments:featureIntro")]
    [InlineData("tft-augments:progress")]
    [InlineData("tft-augments:reanalyze")]
    [InlineData("tft-augments:waveGoals")]
    [InlineData("tft-augments:saveWaveGoals")]
    [InlineData("tft-augments:refineWave")]
    [InlineData("tft-augments:reanalyzeComps")]
    [InlineData("tft-augments:openWindow")]
    [InlineData("tft-augments:seek")]
    [InlineData("tft-augments:new-feature")]
    [InlineData("tft-content:update-status")]
    public void TftFeatureRoutesNeedInstalledPlugin(string command) =>
        Assert.True(TftBridgePolicy.RequiresPlugin(command));

    [Theory]
    [InlineData("/tft-augment-icon/augment.png", true)]
    [InlineData("/TFT-CHAMPION-ICON/shop.png", true)]
    [InlineData("/tft-trait-icon/trait.png", true)]
    [InlineData("/tft-item-icon/by-id/DA_InfinityEdge", true)]
    [InlineData("/media/legacy-tft-clip-1", false)]
    [InlineData("/game-icon/tft", false)]
    [InlineData("/thumb/legacy-tft-clip-1", false)]
    public void OnlyPluginSpecificAssetRoutesAreGated(string path, bool gated) =>
        Assert.Equal(gated, TftBridgePolicy.RequiresPluginAsset(path));

    [Theory]
    [InlineData("https://www.chokomkp.com/s19", true)]
    [InlineData("https://tftacademy.com/tierlist/comps", true)]
    [InlineData("http://tftacademy.com/tierlist/comps", false)]
    [InlineData("https://tftacademy.com.attacker.test/guide", false)]
    public void TftProviderUrlsAreGatedAndUseExactHttpsHosts(string url, bool allowedWhenInstalled)
    {
        var uri = new Uri(url);
        Assert.False(TftBridgePolicy.CanOpenPage(uri, pluginAvailable: false));
        Assert.Equal(allowedWhenInstalled, TftBridgePolicy.CanOpenPage(uri, pluginAvailable: true));
    }

    [Theory]
    [InlineData("https://github.com/XiaoMo-1119/Owl.Rec/releases")]
    [InlineData("https://ko-fi.com/owlrec")]
    public void ReleaseAndSupportLinksWorkWithoutTft(string url) =>
        Assert.True(TftBridgePolicy.CanOpenPage(new Uri(url), pluginAvailable: false));
}
