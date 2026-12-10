using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftShopPurchaseProofTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch.AddHours(1);
    private static TftShopActionHint Click(string action = "shop_slot_2", double at = 10.2) => new(at, At, action, "click");
    private static readonly TftChampionInfo[] Catalog = [new("DA_19_Ahri", "Ahri", 4, "en_US")];
    private static ClipRecord Clip(params TftShopActionHint[] hints) => new() { DurationSeconds = 25, GameId = "tft",
        Metadata = new ClipMetadata { TftShopActionHints = hints.ToList(), TftFinalBoard = new([new("DA_19_Ahri", 2, null)], 19) } };

    [Theory]
    [InlineData("good")] [InlineData("wrongSlot")] [InlineData("fuzzy")]
    [InlineData("xpChanged")] [InlineData("shortGold")] [InlineData("twoGone")]
    [InlineData("freshShop")] [InlineData("interrupted")] [InlineData("late")] [InlineData("occupiedAgain")]
    public async Task CorroborationRequiresWatchedSameSlotAndFreshMatchingDebit(string kind)
    {
        var clip = Clip(Click());
        var probe = TftShopReviewer.ShopBuyProbe.Create(clip)!;
        var card = new TftShopReviewer.ObservedSlot(2, "Ahri", 4, false, ExactChampionId: kind == "fuzzy" ? null : "DA_19_Ahri");
        TftShopReviewer.ObservedSlot?[] cards = [null, card, null, null, null];
        bool[] occupied = [true, true, true, true, false]; bool[] after = [true, false, true, true, false];
        if (kind == "wrongSlot") { after[1] = true; after[3] = false; }
        if (kind == "twoGone") after[0] = false;
        byte[][] sig = [[50], [60], [70], [80], [0]];
        var anchor = new object(); int reads = 0;
        ValueTask<TftShopReviewer.FrameEconomy> Hud(int gold, int xp) { reads++; return ValueTask.FromResult(new TftShopReviewer.FrameEconomy(gold, 8, (xp, 48))); }
        Assert.Null(await probe.ObserveAsync(10, anchor, cards, occupied, sig, occupied, sig, () => Hud(17, 6)));
        Assert.Null(await probe.ObserveAsync(10.5, anchor, cards, occupied, sig, after, sig, () => Hud(13, 6)));
        if (kind == "interrupted") probe.Break();
        var confirmed = await probe.ObserveAsync(kind == "late" ? 11.9 : 11, kind == "freshShop" ? new object() : anchor,
            cards, occupied, sig, kind == "occupiedAgain" ? occupied : after, sig,
            () => Hud(kind == "shortGold" ? 16 : 13, kind == "xpChanged" ? 10 : 6));
        if (kind == "good") Assert.Equal((1, At), confirmed);
        else Assert.Null(confirmed);
        Assert.InRange(reads, 0, 2);
        var frame = new TftShopReviewer.ObservedShopFrame(5, 17, 8, [card with { Purchased = true,
            PurchasedAt = 10.5, VerifiedBuyClick = confirmed?.Click }]);
        var evidence = TftShopLuckAnalyzer.Analyze(clip, [frame, frame], Catalog);
        var converted = TftAugmentPluginEntry.WithShopLuck(new TftAugmentReview("Ready", []), evidence);
        var target = Assert.Single(converted.ShopLuck!.Targets);
        Assert.Equal(kind == "good" ? (int?)1 : null, target.AcquiredCopies);
        Assert.Null(target.OfferedCopies); // Unread five-slot samples are a separate denominator.
        Assert.Null(target.TwoStarReroll); // A buy and a 2-star final board don't prove when it combined.
    }

    [Fact]
    public void AdjacentInputBoundaryAndEmptyOrLegacyHintsAreNotEvidence()
    {
        Assert.Null(TftShopReviewer.ShopBuyProbe.Create(Clip()));
        Assert.Null(TftShopReviewer.ShopBuyProbe.Create(Clip(Click("reroll"))));
        Assert.Null(TftShopReviewer.ShopBuyProbe.Create(Clip(Click(), Click("buy_xp", 10.4))));
        var cut = Clip(Click()); cut.Metadata!.Chapters = [new("one", "cut", 0, 10.8)];
        Assert.Null(TftShopReviewer.ShopBuyProbe.Create(cut));
        var edited = Clip(Click()); edited.Metadata!.HasRebasedChapters = true;
        Assert.Null(TftShopReviewer.ShopBuyProbe.Create(edited));
    }

    // Opt-in local diagnostic using the already extracted 14-second Stage 2-3 recording.
    // Its original telemetry predates slot clicks. Replay a separately marked press at
    // 1.8s to test the actual visual + economy check; do not persist it into match history.
    [Fact]
    public async Task OptInRealShopFramesConfirmOneMarkedSlotOnly()
    {
        var root = Environment.GetEnvironmentVariable("OWLREC_TEST_MARKED_SHOP23");
        if (string.IsNullOrWhiteSpace(root)) return;
        var catalog = System.Text.Json.JsonSerializer.Deserialize<TftChampionInfo[]>(
            await File.ReadAllTextAsync(Path.Combine(root, "dist/shop-ocr-case/champions.json")),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var clip = Clip(Click("shop_slot_3", 1.8));
        clip.DurationSeconds = 14;
        clip.FilePath = Path.Combine(root, "dist/round-loss-triage/shop23.mp4");
        clip.Events.Add(new("round", "clip", TimelineEventType.Objective, "Stage 2-3", 0, At));
        var review = await new TftAugmentPluginEntry().AnalyzeAsync(clip, Path.Combine(root, "tools/ffmpeg/ffmpeg.exe"), [], catalog, [], null,
            new TftReviewScope(IncludeAugments: false, IncludeShop: true, IncludeTraits: false), null, CancellationToken.None);
        var target = Assert.Single(review.ShopLuck!.Targets, t => t.AcquiredCopies.HasValue);
        Assert.Equal("DA_Lillia19", target.ChampionId);
        Assert.Equal(1, target.AcquiredCopies);
        Assert.Null(target.TwoStarReroll);
        clip.Metadata!.TftShopActionHints!.Clear();
        var original = await new TftAugmentPluginEntry().AnalyzeAsync(clip, Path.Combine(root, "tools/ffmpeg/ffmpeg.exe"), [], catalog, [], null,
            new TftReviewScope(IncludeAugments: false, IncludeShop: true, IncludeTraits: false), null, CancellationToken.None);
        Assert.Contains(original.ShopRounds!.SelectMany(r => r.Snapshots).SelectMany(s => s.Cards),
            c => c.Slot == 3 && c.Purchased && c.Cost == 1);
        Assert.DoesNotContain(original.ShopLuck!.Targets, t => t.AcquiredCopies.HasValue);
    }

    [Theory]
    [InlineData("小 明#TW1 已 將 阿 璃 升 級 為 二 星", 2)]
    [InlineData("小 明 已 将 阿 璃 升 级 为 3 星", 3)]
    [InlineData("小明 已 將 阿 璃 升 級 為 二 星", 0)] // a different display name
    [InlineData("小 明#TW2 已 將 阿 璃 升 級 為 二 星", 0)]
    [InlineData("小 明#TW1 已 將 阿 璃 升 級 為 四 星", 0)]
    public void SpacedHanSystemFeedKeepsTheOwnerAndTierExact(string line, int expected)
    {
        var extras = new TftOptionalCaptureExtras();
        var parser = new TftEventParser(() => extras);
        parser.ParseLiveClientJson("""{"activePlayer":{"riotId":"小 明#TW1"},"allPlayers":[{"riotId":"小 明#TW1"}],"gameData":{"gameMode":"TFT","gameTime":180}}""", At);
        var hits = parser.ParseHudRegion(TftEventParser.RegionRightFeed, line, At);
        if (expected == 0) Assert.Empty(hits);
        else Assert.Equal(new TftOwnedUpgradeObservation("阿璃", expected, "ownedHudFeed"), Assert.Single(hits).TftOwnedUpgrade);
    }

    [Fact]
    public async Task ReviewEntryShowsOwnedTwoAndThreeEvenWhenShopOcrHasNoSamples()
    {
        var clip = Clip();
        clip.Events = [new("e2", "clip", TimelineEventType.Multikill, "two", 6, At) { TftOwnedUpgrade = new("Ahri", 2, "ownedHudFeed") },
            new("e3", "clip", TimelineEventType.Multikill, "three", 12, At.AddSeconds(6)) { TftOwnedUpgrade = new("Ahri", 3, "ownedLog") }];
        var plugin = new TftAugmentPluginEntry();
        var review = await plugin.AnalyzeAsync(clip, "", [], Catalog, [], null,
            new TftReviewScope(IncludeAugments: false, IncludeShop: true, IncludeTraits: false), null, CancellationToken.None);
        var target = Assert.Single(review.ShopLuck!.Targets);
        Assert.Equal(6d, target.TwoStarReroll!.FirstObservedAtSeconds);
        Assert.Null(target.AcquiredCopies);
        Assert.Null(target.OfferedCopies);
        Assert.Equal(new[] { (2, 6d), (3, 12d) }, review.ShopRounds!.SelectMany(r => r.StarHits).Select(h => (h.StarLevel, h.OffsetSeconds)).ToArray());
    }
}
