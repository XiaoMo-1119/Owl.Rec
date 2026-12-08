using System.Text;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftTraitDescriptionTests
{
    private const string WikiJson = """
        {"patch":"Set19","codexSource":"launch game build rls-19.1.0.6056524 with later annotations","traits":[
          {"key":"Jazz", "en":"Jazz", "zh":"爵士樂", "desc":"會依照啟用的羈絆獲得加成。每個提供 20%。後續仍可更新。", "levels":[{"count":2,"effect":"20%"}]},
          {"key":"Pending", "en":"Pending", "zh":"待定", "desc":"<span>獲得 {amount} 點護盾</span>"},
          {"key":"OldNumbers", "en":"Numbers", "zh":"數值", "desc":"固定獲得 20% 加成"},
          {"key":"Unpublished", "en":"Unpublished", "zh":"未收錄"}
        ]}
        """;

    [Fact]
    public void UsesPlainQualitativeTraditionalChineseWithoutOldLevelsOrPlaceholders()
    {
        var wiki = Assert.IsType<TftTraitDescriptionProvider.Wiki>(TftTraitDescriptionProvider.ParsePublishedWiki(Encoding.UTF8.GetBytes(WikiJson)));
        Assert.Equal("Set 19 · rls-19.1.0.6056524", wiki.Version);
        Assert.Single(wiki.Entries, e => e.Description is not null);
        Assert.DoesNotContain("20", wiki.Entries.Single(e => e.Key == "Jazz").Description!);
        Assert.DoesNotContain("後續", wiki.Entries.Single(e => e.Key == "Jazz").Description!);
        Assert.Null(TftTraitDescriptionProvider.ParsePublishedWiki(Encoding.UTF8.GetBytes(WikiJson.Replace("Set19", "Set18"))));
    }

    [Fact]
    public void OnlyExactS19IdsAndOfficialNamesCanGetSourceLabelledDescriptions()
    {
        var wiki = TftTraitDescriptionProvider.ParsePublishedWiki(Encoding.UTF8.GetBytes(WikiJson))!;
        TftFinalTrait[] rows =
        [
            new("DA_Jazz19", "爵士樂", 0, 0, null, 180, "left_bar_name") { Breakpoints = [2, 4] },
            new("DA_Jazz18", "爵士樂", 2, 1, null, 180, "left_bar"),
            new("Choko_Jazz", "爵士樂", 1, 0, null, 180, "left_bar"),
        ];
        TftTraitCatalogItem[] catalog =
        [
            new("DA_Jazz19", "Jazz", "en_US"), new("DA_Jazz19", "爵士樂", "zh_TW"),
            new("DA_Jazz18", "Jazz", "en_US"), new("Choko_Jazz", "爵士樂", "zh_TW"),
        ];
        var inferredSet = TftTraitDescriptionProvider.Apply(rows, catalog, null, wiki);
        Assert.Equal("會依照啟用的羈絆獲得加成。", inferredSet[0].Description);
        Assert.Equal("Chokomkp Wiki", inferredSet[0].DescriptionSource);
        Assert.Equal("zh-TW", inferredSet[0].DescriptionLocale);
        Assert.Equal(wiki.Version, inferredSet[0].DescriptionVersion);
        Assert.Equal(new[] { 2, 4 }, inferredSet[0].Breakpoints);
        Assert.Equal((0, 0), (inferredSet[0].Count, inferredSet[0].ActiveStyle));
        Assert.Null(inferredSet[1].Description);
        Assert.Null(inferredSet[2].Description);
        Assert.All(TftTraitDescriptionProvider.Apply(rows, catalog, 18, wiki), row => Assert.Null(row.Description));
        Assert.NotNull(TftTraitDescriptionProvider.Apply(rows, catalog, 19, wiki)[2].Description);
        Assert.Null(TftTraitDescriptionProvider.Apply([rows[0]], [.. catalog, new("DA_Conflict19", "Jazz", "en_US"),
            new("DA_Conflict19", "爵士樂", "zh_TW")], null, wiki)[0].Description);
    }
}
