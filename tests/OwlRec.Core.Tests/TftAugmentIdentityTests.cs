using OwlRec.Core.Games;
using Xunit;
using Card = OwlRec.Core.Games.TftAugmentCatalog.Card;

namespace OwlRec.Core.Tests;

public sealed class TftAugmentIdentityTests
{
    // Riot Data Dragon 16.24.1 zh_TW/tft-augments.json (Set 19); not two aliases of one ID.
    internal static readonly Card Components = CatalogCard("DA_Replication", "複製", "從3個組件中選擇1個。接下來2回合，獲得該組件的1個複製品。");
    internal static readonly Card Champions = CatalogCard("DA_Cloning", "複製", "每場玩家戰鬥後，獲得盤面上隨機一名英雄的複製體。 若你擁有的不重複英雄少於3名，可以改為獲得金錢。");
    internal static Card CatalogCard(string id, string name, string text) =>
        new(id, name, text, "zh_TW", id + ".png", TftAugmentCatalog.ClassifyCategory(id, name, text));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameTitleNeedsIndependentEvidenceAndNeverInheritsAnArbitraryCandidate(bool reversed)
    {
        var catalog = TftAugmentReviewer.BuildCatalog(reversed ? [Components, Champions] : [Champions, Components]);
        var title = TftAugmentReviewer.MatchCardLines(["複 製"], catalog)!;
        var item = TftAugmentReviewer.ResolveOfferBody(catalog, title, ["從 3 個組件中選擇 1 個。接下來 2 回", "合，獲得該組件的 1 個複製品。"]);
        var econ = TftAugmentReviewer.ResolveOfferBody(catalog, title, ["每場玩家戰鬥後，獲得盤面上", "隨機一名英雄的複製體。"]);
        Assert.Equal((Components.Id, Components.ImageFile, "item"), (item?.Id, item?.ImageFile, item?.Category));
        Assert.Equal((Champions.Id, Champions.ImageFile, "economy"), (econ?.Id, econ?.ImageFile, econ?.Category));
        foreach (var lines in new string[][] { [], ["複製"], ["獲得"], ["組件"], ["3", "1", "2"], ["選一個"], ["從3個組件中選擇1個", "每場玩家戰鬥後獲得盤面上隨機一名英雄"] })
        {
            var ambiguous = TftAugmentReviewer.ResolveOfferBody(catalog, title, lines)!;
            Assert.Equal(title.Id, ambiguous.Id);
            var raw = TftAugmentReviewer.ToChoice(ambiguous, 504);
            Assert.Equal("複製", raw.Name);
            Assert.Null(raw.ImageFile);
            Assert.Null(raw.Description);
            Assert.Null(raw.Category);
            Assert.Null(raw.CatalogId);
        }
    }

    [Fact]
    public void SharedEffectMissingRivalAndWeakOrRepeatedFragmentCannotProveAnIdentity()
    {
        var shared = "接下來三回合選擇一個組件";
        foreach (var rival in new[] { shared, "", shared + "可獲得金幣" })
        {
            var catalog = TftAugmentReviewer.BuildCatalog([Components with { Description = shared }, Champions with { Description = rival }]);
            var title = TftAugmentReviewer.MatchCardLines(["複製"], catalog)!;
            Assert.Null(TftAugmentReviewer.ToChoice(TftAugmentReviewer.ResolveOfferBody(catalog, title, [shared])!, 0).CatalogId);
        }
        var normal = TftAugmentReviewer.BuildCatalog([Components, Champions]);
        var name = TftAugmentReviewer.MatchCardLines(["複製"], normal)!;
        Assert.Null(TftAugmentReviewer.ToChoice(TftAugmentReviewer.ResolveOfferBody(normal, name, ["個組件中", "個組件中"])!, 0).CatalogId);
        Assert.Null(TftAugmentReviewer.MatchCardLines(["無複製"], normal)); // no synthetic title from a fuzzy collision
    }

    [Fact]
    public void StaleCatalogWithOnlyOneOfTheTwoRiotIdsStillAbstains()
    {
        foreach (var onlyRow in new[] { Components, Champions })
        {
            var catalog = TftAugmentReviewer.BuildCatalog([onlyRow]);
            var name = TftAugmentReviewer.MatchCardLines(["複製"], catalog)!;
            var choice = TftAugmentReviewer.ToChoice(TftAugmentReviewer.ResolveOfferBody(catalog, name, [onlyRow.Description!])!, 0);
            Assert.Equal("複製", choice.Name);
            Assert.Null(choice.CatalogId);
            Assert.Null(choice.ImageFile);
            Assert.Null(choice.Category);
        }
    }

    [Fact]
    public void Stage32KeepsRightSlotAndOriginalTimeWhenDescriptionArrivesLate()
    {
        var catalog = TftAugmentReviewer.BuildCatalog([Champions, Components]);
        var title = TftAugmentReviewer.MatchCardLines(["複製"], catalog)!;
        var t = new TftAugmentRoundTracker("3-2", 504);
        var left = CatalogCard("L", "全副武裝慷慨大方", "l");
        var mid = CatalogCard("M", "錫柯的號角", "m");
        var mid2 = CatalogCard("M2", "皮納塔", "m2");
        var left2 = CatalogCard("L2", "打造夥伴", "l2");
        t.ObserveOptions([left, mid, title], 504);
        t.ObserveOptions([left, mid, title], 504.17);
        t.ObserveOptions([left, mid, Components], 505);
        t.ObserveOptions([left, mid2, title], 508);
        t.ObserveOptions([left, mid2, title], 508.17);
        t.ObserveOptions([left2, mid2, Components], 509);
        t.ObserveOptions([left2, mid2, title], 509.17);
        Assert.True(t.ForceSelectSlot(2, 510));
        var r = t.GetResult();
        Assert.Equal("3-2", r.Stage);
        Assert.Equal(504, r.Slots[2].Initial!.OffsetSeconds);
        Assert.Equal(Components.Id, r.Slots[2].Initial!.CatalogId);
        Assert.Empty(r.Slots[2].Replacements);
        Assert.Equal(508, Assert.Single(r.Slots[1].Replacements).OffsetSeconds);
        Assert.Equal(509, Assert.Single(r.Slots[0].Replacements).OffsetSeconds);
        Assert.Equal(r.Slots[2].Initial! with { OffsetSeconds = 510 }, r.Selected);
    }

    [Fact]
    public void ClosingSameNameDoesNotStealAnotherSlotsIdentityOrInventRerolls()
    {
        var catalog = TftAugmentReviewer.BuildCatalog([Champions, Components]);
        var title = TftAugmentReviewer.MatchCardLines(["複製"], catalog)!;
        var t = new TftAugmentRoundTracker("3-2", 3);
        t.ObserveOptions([Champions, null, Components], 3);
        t.ObserveOptions([Champions, null, Components], 3.2);
        Assert.False(t.TrySelect(title, 4)); // center, unknown which of two same-title slots
        Assert.True(t.TrySelect(Components, 4.1)); // exact ID can only mean the right card
        Assert.Equal(Components.Id, t.GetResult().Selected?.CatalogId);
        t.ObserveOptions([Champions, null, Components], 5);
        Assert.True(t.TrySelect(title, 5.1, slotHint: 0));
        Assert.Equal(Champions.Id, t.GetResult().Selected?.CatalogId);
        t.ObserveOptions([null, null, Champions], 6, [false, false, true]); // static art: contradictory transient read
        t.ObserveOptions([null, null, Champions], 6.2, [false, false, true]);
        Assert.Empty(t.GetResult().Slots[2].Replacements);
        t.ObserveOptions([null, null, Champions], 7, [false, false, false]); // real redraw, different art and ID
        t.ObserveOptions([null, null, Champions], 7.2, [false, false, false]);
        Assert.Equal(Champions.Id, Assert.Single(t.GetResult().Slots[2].Replacements).CatalogId);
    }
}
