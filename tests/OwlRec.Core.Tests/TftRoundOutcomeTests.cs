using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftRoundOutcomeTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddDays(20700);
    private const string Entry = "LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed";
    private const string Leave = "TFT: [Standalone] TFTLobbySubsystem_123: Entering LobbyState[ETFTLobbyState::EndOfGameSummary]";

    [Theory]
    [InlineData("YOU WON THE ROUND!", TimelineEventType.TftRoundWin, 1090)]
    [InlineData("YOU DREW THIS ROUND!", TimelineEventType.TftRoundDraw, 1090)]
    [InlineData("你本回合打成平手。", TimelineEventType.TftRoundDraw, 1100)]
    [InlineData("你在本回合打成平局。", TimelineEventType.TftRoundDraw, 1100)]
    [InlineData("你輸掉本回合。", TimelineEventType.TftRoundLoss, 1100)]
    [InlineData("你本回合获胜", TimelineEventType.TftRoundWin, 1100)]
    public async Task ExplicitPersonalResultRequiresTwoFreshEquivalentReadsAndAnExactPvpStage(
        string phrase, TimelineEventType kind, int queue)
    {
        await using var integration = new TeamfightTacticsIntegration();
        var events = Capture(integration);
        Enter(integration, queue);
        Scan(integration, 176, "3-2");
        Scan(integration, 177, "3-2");
        Scan(integration, 183, "3-2", phrase);
        Scan(integration, 184, "3-2", phrase, cached: true);
        Assert.DoesNotContain(events, e => TftRoundOutcomeTracker.IsMarker(e.EventType));
        Scan(integration, 185, "3-2", phrase);
        Scan(integration, 186, "3-2", phrase);
        var outcome = Assert.Single(events, e => TftRoundOutcomeTracker.IsMarker(e.EventType));
        Assert.Equal(kind, outcome.EventType);
        Assert.Equal("Stage 3-2", outcome.Label);
        Assert.Equal(185d, outcome.GameTimeSeconds);
        Assert.True(outcome.SuppressNotification);
    }

    [Theory]
    [InlineData("VICTORY")]
    [InlineData("DEFEAT")]
    [InlineData("DRAW")]
    [InlineData("平局")]
    [InlineData("Your opponent drew the round")]
    [InlineData("YOU DREW THIS ROUND OR LOST IT")]
    [InlineData("ROUND WIN")]
    [InlineData("ROUND LOSS")]
    [InlineData("An opponent won the round")]
    [InlineData("YOU WON THE ROUND OR LOSE NEXT ROUND")]
    [InlineData("YOU WON THE ROUND\nYOU LOST THE ROUND")]
    [InlineData("You were eliminated")]
    [InlineData("5 WIN STREAK")]
    public async Task GenericOrConflictingBannerAndOtherLegacyHighlightsDoNotProveAnyOutcome(string text)
    {
        await using var integration = new TeamfightTacticsIntegration();
        var events = Capture(integration);
        Enter(integration);
        Scan(integration, 176, "3-2");
        Scan(integration, 177, "3-2");
        Scan(integration, 182, "3-2", text);
        Scan(integration, 183, "3-2", text);
        Assert.DoesNotContain(events, e => TftRoundOutcomeTracker.IsMarker(e.EventType));
    }

    [Theory]
    [InlineData("3-4", "3-4", 1100, false, true)] // carousel
    [InlineData("3-7", "3-7", 1100, false, true)] // PvE
    [InlineData("3-2", "3-2 3-3", 1100, false, true)]
    [InlineData("3-2", null, 1100, false, true)]
    [InlineData("3-2", "3-2", 1130, false, true)] // no assumption for a different queue
    [InlineData("3-2", "3-2", 1100, true, true)]
    [InlineData("3-2", "3-2", 1100, false, false)]
    public async Task StagesAndParticipantMustBelongToTheSameVerifiedScan(
        string observed, string? atResult, int queue, bool spectator, bool explicitIdentity)
    {
        await using var integration = new TeamfightTacticsIntegration();
        var events = Capture(integration);
        Enter(integration, queue, spectator, explicitIdentity);
        Scan(integration, 176, observed);
        Scan(integration, 177, observed);
        Scan(integration, 183, atResult, "YOU WON THE ROUND");
        Scan(integration, 184, atResult, "YOU WON THE ROUND");
        Assert.DoesNotContain(events, e => TftRoundOutcomeTracker.IsMarker(e.EventType));
    }

    [Fact]
    public async Task AgreeingNormalAndContrastOcrReadingsCountAsOneFreshLossPerFrame()
    {
        await using var integration = new TeamfightTacticsIntegration();
        var events = Capture(integration);
        Enter(integration);
        Scan(integration, 176, "3-2\n３－２");
        Scan(integration, 177, "3-2\n３－２");
        const string banner = "你輸掉了這個回合！\n你輸掉了這個回合。";
        Scan(integration, 183, "3-2\n３－２", banner);
        Scan(integration, 184, "3-2\n３－２", banner, cached: true);
        Assert.DoesNotContain(events, e => TftRoundOutcomeTracker.IsMarker(e.EventType));
        Scan(integration, 185, "3-2\n３－２", banner);
        var outcome = Assert.Single(events, e => TftRoundOutcomeTracker.IsMarker(e.EventType));
        Assert.Equal(TimelineEventType.TftRoundLoss, outcome.EventType);
        Assert.Equal("Stage 3-2", outcome.Label);
    }

    [Fact]
    public async Task ConflictingStageReadsCannotCreateAShopRoundOrAnchorAnOutcome()
    {
        await using var integration = new TeamfightTacticsIntegration();
        var events = Capture(integration);
        Enter(integration);
        Scan(integration, 176, "3-2");
        Scan(integration, 177, "3-2\n3-3");
        Scan(integration, 178, "3-2");
        Assert.DoesNotContain(events, e => e.EventType == TimelineEventType.Objective && e.Label.Contains("3-2"));
        Scan(integration, 179, "3-2");
        Assert.Contains(events, e => e.EventType == TimelineEventType.Objective && e.Label.Contains("3-2"));
        Scan(integration, 183, "3-2 3-3", "YOU LOST THIS ROUND");
        Scan(integration, 184, "3-2 3-3", "YOU LOST THIS ROUND");
        Assert.DoesNotContain(events, e => TftRoundOutcomeTracker.IsMarker(e.EventType));
    }

    [Fact]
    public async Task AResultCannotFollowAStageRolloverOrSurviveAcrossMatches()
    {
        await using var integration = new TeamfightTacticsIntegration();
        var events = Capture(integration);
        Enter(integration);
        Scan(integration, 176, "3-2");
        Scan(integration, 177, "3-2");
        Scan(integration, 183, "3-2", "YOU WON THE ROUND");
        Scan(integration, 184, "3-2", "YOU WON THE ROUND");
        Scan(integration, 190, "3-3", "YOU WON THE ROUND");
        Scan(integration, 191, "3-3", "YOU WON THE ROUND");
        Scan(integration, 195, "3-3", "YOU WON THE ROUND");
        Scan(integration, 196, "3-3", "YOU WON THE ROUND");
        Assert.Equal("Stage 3-2", Assert.Single(events, e => TftRoundOutcomeTracker.IsMarker(e.EventType)).Label);

        Scan(integration, 197, "3-3");
        Scan(integration, 198, "3-3");
        Scan(integration, 201, "3-3", "YOU LOST THE ROUND");
        Scan(integration, 202, "3-3", "YOU LOST THE ROUND");
        Assert.Contains(events, e => e.EventType == TimelineEventType.TftRoundLoss && e.Label == "Stage 3-3");

        integration.ProcessStandaloneLogLine(Leave, Start.AddSeconds(204));
        Enter(integration, startOffset: 300);
        Scan(integration, 476, "3-2");
        Scan(integration, 477, "3-2");
        Scan(integration, 483, "3-2", "YOU LOST THE ROUND");
        Scan(integration, 484, "3-2", "YOU LOST THE ROUND");
        Assert.Contains(events, e => e.EventType == TimelineEventType.TftRoundLoss &&
            e.Label == "Stage 3-2" && e.GameTimeSeconds == 184);
    }

    [Fact]
    public async Task OppositeStrongEvidenceIsRepresentedSeparatelySoTheStageCanShowUnknown()
    {
        await using var integration = new TeamfightTacticsIntegration();
        var events = Capture(integration);
        Enter(integration);
        Scan(integration, 176, "3-2");
        Scan(integration, 177, "3-2");
        Scan(integration, 182, "3-2", "YOU WON THE ROUND");
        Scan(integration, 183, "3-2", "YOU WON THE ROUND");
        Scan(integration, 184, "3-2", "YOU LOST THE ROUND");
        Scan(integration, 185, "3-2", "YOU LOST THE ROUND");
        Assert.Collection(events.Where(e => TftRoundOutcomeTracker.IsMarker(e.EventType)),
            win => { Assert.Equal("Stage 3-2", win.Label); Assert.Equal(TimelineEventType.TftRoundWin, win.EventType); },
            loss => { Assert.Equal("Stage 3-2", loss.Label); Assert.Equal(TimelineEventType.TftRoundLoss, loss.EventType); });
    }

    [Theory]
    [InlineData(1100, false, true)]
    [InlineData(1090, false, true)]
    [InlineData(1130, false, false)]
    [InlineData(1100, true, false)]
    public async Task HudIconEvidenceUsesThePreviousLocalStageAndDoesNotTriggerHighlights(int queue, bool spectator, bool accepted)
    {
        await using var integration = new TeamfightTacticsIntegration();
        var events = Capture(integration);
        Enter(integration, queue, spectator);
        Scan(integration, 176, "3-5");
        Scan(integration, 177, "3-5");
        var next = new List<(int, string, bool)> { (TftEventParser.RegionStage, "3-6", false) };
        var frame = TftRoundHudIconsTests.Sample(1080, 32, 6, TimelineEventType.TftRoundNonWin);
        integration.ProcessHudScan(next, Start.AddSeconds(215), frame);
        integration.ProcessHudScan(next, Start.AddSeconds(216), frame);
        Assert.DoesNotContain(events, e => TftRoundOutcomeTracker.IsMarker(e.EventType));
        integration.ProcessHudScan(next, Start.AddSeconds(217), frame);
        var outcomes = events.Where(e => TftRoundOutcomeTracker.IsMarker(e.EventType)).ToList();
        if (!accepted) { Assert.Empty(outcomes); return; }
        var result = Assert.Single(outcomes);
        Assert.Equal("Stage 3-5", result.Label);
        Assert.Equal(TimelineEventType.TftRoundNonWin, result.EventType);
        Assert.True(result.SuppressNotification);
    }

    private static List<DetectedGameEvent> Capture(TeamfightTacticsIntegration integration)
    {
        var events = new List<DetectedGameEvent>();
        integration.GameEventDetected += events.Add;
        return events;
    }

    private static void Enter(TeamfightTacticsIntegration integration, int queue = 1100, bool spectator = false,
        bool explicitIdentity = true, int startOffset = 0)
    {
        if (explicitIdentity)
        {
            var payload = JsonSerializer.Serialize(new
            {
                gameId = 12345 + startOffset, queueId = queue,
                championSelectState = new
                {
                    localPlayerCellId = 0, isSpectating = spectator,
                    cells = new { alliedTeam = new[] { new { cellId = 0, puuid = "fixture-self" } } }
                }
            });
            integration.ProcessStandaloneLogLine("for resource 'teambuilder/v1/tbdGameDtoV1/tft' service 'teambuilder' payload '" +
                payload + "'", Start.AddSeconds(startOffset));
        }
        integration.ProcessStandaloneLogLine(Entry, Start.AddSeconds(startOffset));
    }

    private static void Scan(TeamfightTacticsIntegration integration, int seconds, string? stage, string? banner = null, bool cached = false)
    {
        var regions = new List<(int RegionIndex, string Text, bool Unchanged)>();
        if (stage is not null) regions.Add((TftEventParser.RegionStage, stage, false));
        if (banner is not null) regions.Add((TftEventParser.RegionCenterBanner, banner, cached));
        integration.ProcessHudScan(regions, Start.AddSeconds(seconds));
    }
}
