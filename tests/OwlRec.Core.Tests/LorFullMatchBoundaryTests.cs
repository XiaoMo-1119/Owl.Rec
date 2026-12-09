using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class LorFullMatchBoundaryTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-09T00:00:00Z");
    private const string Playing = """{ "PlayerName":"Me", "OpponentName":"Foe", "GameState":"InProgress", "Rectangles":[] }""";
    private const string Menus = """{ "GameState":"Menus", "PlayerName":null, "Rectangles":[] }""";

    [Fact]
    public void LobbyAndIncompleteActiveStateDoNotStartMatchOnlyCapture()
    {
        var parser = new LorEventParser();
        Assert.Null(parser.ParsePositionalRectanglesJson(Menus, Start)?.MatchStarted);
        Assert.Null(parser.ParsePositionalRectanglesJson("""{"GameState":"Spectating","PlayerName":"Other"}""", Start)?.MatchStarted);
        Assert.Null(parser.ParsePositionalRectanglesJson("""{"GameState":"InProgress","PlayerName":null}""", Start)?.MatchStarted);
        Assert.NotNull(parser.ParsePositionalRectanglesJson(Playing, Start)?.MatchStarted);
        Assert.Null(parser.ParsePositionalRectanglesJson(Playing, Start.AddSeconds(1))?.MatchStarted);
    }

    [Fact]
    public void DelayedValidResultClosesAtTheFirstMenuSnapshotAndNeverAtTheResultPoll()
    {
        var parser = new LorEventParser();
        parser.ParsePositionalRectanglesJson(Playing, Start);
        parser.SeedLastGameResultJson("""{"GameID":42,"LocalPlayerWon":false}""");
        var inMatch = parser.ParseGameResultJson("""{"GameID":43,"LocalPlayerWon":true}""", Start.AddSeconds(59));
        Assert.Null(inMatch);
        var cutoff = Start.AddSeconds(60);
        parser.ParsePositionalRectanglesJson(Menus, cutoff);
        parser.ParsePositionalRectanglesJson(Menus, cutoff.AddSeconds(1));
        Assert.Null(parser.ParseGameResultJson("""{"GameID":42,"LocalPlayerWon":true}""", cutoff.AddSeconds(1)));
        Assert.Null(parser.ParseGameResultJson("""{"GameID":44,"LocalPlayerWon":true}""", cutoff.AddSeconds(1)));
        Assert.Null(parser.ParseGameResultJson("""{"GameID":43,"LocalPlayerWon":null}""", cutoff.AddSeconds(1)));
        var result = parser.ParseGameResultJson("""{"GameID":43,"LocalPlayerWon":true}""", cutoff.AddSeconds(2));
        Assert.Equal(cutoff, result?.MatchEnded?.TimestampUtc);
        Assert.Equal(60, result?.MatchEnded?.GameTimeSeconds);
        Assert.Equal("Win", result?.MatchEnded?.Metadata?.Result);
        Assert.Equal(cutoff, Assert.Single(result!.NewEvents).TimestampUtc);
    }

    [Fact]
    public void GraceAndRapidNextMatchNeverPersistLobbyTime()
    {
        var parser = new LorEventParser();
        parser.ParsePositionalRectanglesJson(Playing, Start);
        var cutoff = Start.AddMinutes(2);
        parser.ParsePositionalRectanglesJson(Menus, cutoff);
        Assert.Null(parser.ParseGameResultJson("""{"GameID":1,"LocalPlayerWon":true}""", cutoff.AddSeconds(1)));
        Assert.Null(parser.TryFinalizeStalePendingMatch(cutoff.AddSeconds(4)));
        var next = parser.ParsePositionalRectanglesJson(Playing, cutoff.AddSeconds(4));
        Assert.Equal(cutoff, next?.MatchEnded?.TimestampUtc);
        Assert.Null(next?.MatchEnded?.Metadata?.Result);
        Assert.NotNull(next?.MatchStarted);
        var nextCutoff = cutoff.AddMinutes(3);
        parser.ParsePositionalRectanglesJson(Menus, nextCutoff);
        Assert.Equal(nextCutoff, parser.TryFinalizeStalePendingMatch(nextCutoff.AddSeconds(5))?.TimestampUtc);
    }

    [Fact]
    public void MissingStateGraceUsesOnlyLastConfirmedFrameAndDoesNotInventWin()
    {
        var parser = new LorEventParser();
        parser.ParsePositionalRectanglesJson(Playing, Start);
        Assert.Null(parser.MarkFrameUnavailable(Start.AddSeconds(2)));
        Assert.Null(parser.ParsePositionalRectanglesJson(Playing, Start.AddSeconds(3))?.MatchStarted);
        Assert.Null(parser.MarkFrameUnavailable(Start.AddSeconds(10)));
        var disconnected = parser.MarkFrameUnavailable(Start.AddSeconds(11));
        Assert.Equal(Start.AddSeconds(3), disconnected?.TimestampUtc);
        Assert.Null(disconnected?.Metadata?.Result);
        Assert.Null(parser.MarkFrameUnavailable(Start.AddSeconds(12)));
        Assert.Null(parser.StopAtObservedBoundary(Start.AddSeconds(13)));
    }

    [Fact]
    public void ClosingTheClientAfterReturningToMenusKeepsTheOriginalCutoff()
    {
        var parser = new LorEventParser();
        parser.ParsePositionalRectanglesJson(Playing, Start);
        parser.ParsePositionalRectanglesJson(Menus, Start.AddSeconds(20));
        var ended = parser.StopAtObservedBoundary(Start.AddSeconds(24));
        Assert.Equal(Start.AddSeconds(20), ended?.TimestampUtc);
        Assert.Null(ended?.Metadata?.Result);
    }
}
