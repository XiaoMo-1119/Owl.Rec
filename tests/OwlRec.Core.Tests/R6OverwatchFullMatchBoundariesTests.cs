using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class R6OverwatchFullMatchBoundariesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SiegeKeepsRoundResultsInOneMatchAndOnlyUpperExplicitResultIsConfirmed()
    {
        var parser = new R6EventParser();
        Assert.Null(parser.ParseHudText("MATCH VICTORY", Start).MatchStarted);
        Assert.Null(parser.ParseHudText("MATCH VICTORY", Start.AddSeconds(30)).MatchEnded);
        Assert.True(parser.ParseHudText("+100 KILL", Start.AddMinutes(1)).MatchStarted?.IsEstimatedBoundary);
        var round = parser.ParseHudText("ROUND 1 WON", Start.AddMinutes(2));
        Assert.Null(round.MatchStarted);
        Assert.Null(round.MatchEnded);
        Assert.Single(round.NewEvents);
        Assert.Null(parser.ParseHudText("MATCH DEFEAT", Start.AddMinutes(3), matchBannerRegion: false).MatchEnded);
        var end = Assert.IsType<MatchResultInfo>(parser.ParseHudText("ROUND 2 WON\nMATCH DEFEAT", Start.AddMinutes(4)).MatchEnded);
        Assert.Equal("Lose", end.Metadata?.Result);
        Assert.False(end.IsEstimatedBoundary);
        Assert.Null(parser.ParseHudText("MATCH DEFEAT", Start.AddMinutes(5)).MatchEnded);
    }

    [Fact]
    public void OverwatchPromotesConfirmedPreparationButDoesNotSplitAtSideSwitch()
    {
        var parser = new Overwatch2EventParser();
        Assert.Null(parser.ParseHudText("VICTORY", Start).MatchEnded);
        Assert.Null(parser.ParseHudText("SEARCHING FOR A MATCH", Start).MatchStarted);
        Assert.Null(parser.ParseHudText("HOW TO PREPARE TO ATTACK", Start).MatchStarted);
        Assert.True(parser.ParseHudText("ELIMINATED GENJI", Start.AddSeconds(10)).MatchStarted?.IsEstimatedBoundary);
        var confirmed = Assert.IsType<MatchInfo>(parser.ParseHudText("PREPARE TO ATTACK!", Start.AddSeconds(20)).MatchStarted);
        Assert.False(confirmed.IsEstimatedBoundary);
        Assert.Equal(Start.AddSeconds(20), confirmed.TimestampUtc);
        Assert.Equal(0d, confirmed.GameTimeSeconds);
        Assert.Null(parser.ParseHudText("ROUND 1\nVICTORY", Start.AddMinutes(2)).MatchEnded);
        Assert.Null(parser.ParseHudText("PREPARE YOUR DEFENSES", Start.AddMinutes(3)).MatchStarted);
        Assert.Null(parser.ParseHudText("GUARANTEE VICTORY", Start.AddMinutes(3)).MatchEnded);

        var end = Assert.IsType<MatchResultInfo>(parser.ParseHudText("VICTORY", Start.AddMinutes(5)).MatchEnded);
        Assert.False(end.IsEstimatedBoundary);
        Assert.Equal("Win", end.Metadata?.Result);
        Assert.Null(parser.ParseHudText("PLAY OF THE GAME\nPREPARE TO ATTACK", Start.AddMinutes(5)).MatchStarted);
        Assert.False(parser.ParseHudText("ASSEMBLE YOUR TEAM", Start.AddMinutes(6)).MatchStarted?.IsEstimatedBoundary);
        var queued = Assert.IsType<MatchResultInfo>(parser.ParseHudText("SEARCHING FOR A MATCH", Start.AddMinutes(8)).MatchEnded);
        Assert.Null(queued.Metadata?.Result);
    }
}