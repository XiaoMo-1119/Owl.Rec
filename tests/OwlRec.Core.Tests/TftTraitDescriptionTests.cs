using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftTraitDescriptionTests
{
    [Fact]
    public void RetiresLegacyWebsiteCopyWithoutChangingWhatWasObserved()
    {
        var original = new TftFinalTrait("DA_Jazz19", "Jazz", 2, 1, 3, 180, "left_bar")
        {
            Breakpoints = [2, 3, 4],
            Description = "legacy text",
            DescriptionLocale = "zh-TW",
            DescriptionSource = "Chokomkp Wiki",
            DescriptionVersion = "rls-19.1.0.6056524"
        };
        var result = Assert.Single(TftTraitPresentation.WithoutSiteDescriptions([original]));
        Assert.Equal(original with
        {
            Description = null, DescriptionLocale = null, DescriptionSource = null, DescriptionVersion = null
        }, result);
        Assert.Equal("legacy text", original.Description);
    }

    [Fact]
    public void ReturnsUnchangedRowsWithoutDescriptions()
    {
        TftFinalTrait[] rows = [new("DA_Jazz19", "Jazz", 2, 1, 3, 180, "left_bar")];
        Assert.Same(rows, TftTraitPresentation.WithoutSiteDescriptions(rows));
    }
}
