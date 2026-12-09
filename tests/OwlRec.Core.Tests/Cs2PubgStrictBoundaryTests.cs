using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class Cs2PubgStrictBoundaryTests
{
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;
    private static string Packet(string phase, int index = 0, string roundPhase = "live", string playerId = "local") =>
        JsonSerializer.Serialize(new {
            provider = new { steamid = "local" },
            player = new { steamid = playerId, team = "CT" },
            map = new { name = "de_mirage", phase, round = index, team_ct = new { score = 13 }, team_t = new { score = 10 } },
            round = new { phase = roundPhase, win_team = "CT" }
        });

    [Fact]
    public void Cs2OnlyLiveOpeningAndMapGameoverFormStrictPair()
    {
        var p = new Cs2EventParser();
        var warmup = p.ParseGsiJson(Packet("warmup", 0, "over"), Epoch);
        Assert.Null(warmup.MatchStarted);
        Assert.Empty(warmup.NewEvents);
        Assert.Null(p.ParseHudText("ROUND VICTORY", Epoch.AddSeconds(1)).MatchStarted);
        var opening = p.ParseGsiJson(Packet("live"), Epoch.AddMinutes(1)).MatchStarted;
        Assert.NotNull(opening);
        Assert.False(opening.IsEstimatedBoundary);
        var round = p.ParseGsiJson(Packet("live", 1, "over"), Epoch.AddMinutes(2));
        Assert.Null(round.MatchStarted);
        Assert.Null(round.MatchEnded);
        Assert.Null(p.ParseHudText("ROUND DEFEAT", Epoch.AddMinutes(3)).MatchEnded);
        Assert.Null(p.ParseGsiJson(Packet("intermission", 12, "over"), Epoch.AddMinutes(10)).MatchEnded);
        Assert.Null(p.ParseGsiJson(Packet("live", 12, "freezetime"), Epoch.AddMinutes(11)).MatchStarted);
        var end = p.ParseGsiJson(Packet("gameover", 23, "over"), Epoch.AddMinutes(29)).MatchEnded;
        Assert.NotNull(end);
        Assert.False(end.IsEstimatedBoundary);
        Assert.Equal("Win", end.Metadata?.Result);
        Assert.Equal(28 * 60d, end.GameTimeSeconds);
        var repeat = p.ParseGsiJson(Packet("gameover", 23, "over"), Epoch.AddMinutes(30));
        Assert.Null(repeat.MatchStarted);
        Assert.Null(repeat.MatchEnded);
        Assert.Empty(repeat.NewEvents);
    }

    [Fact]
    public void Cs2LateAttachHudSpectatorsAndDisconnectAreNotFullMatches()
    {
        var p = new Cs2EventParser();
        Assert.Null(p.ParseGsiJson(Packet("gameover", 23, "over"), Epoch).MatchStarted);
        Assert.True(p.ParseGsiJson(Packet("live", 9), Epoch.AddMinutes(1)).MatchStarted?.IsEstimatedBoundary);
        Assert.True(p.ParseGsiJson(Packet("gameover", 23), Epoch.AddMinutes(10)).MatchEnded?.IsEstimatedBoundary);
        Assert.True(p.ParseGsiJson(Packet("live", 0, "freezetime", "spectated"), Epoch.AddMinutes(11)).MatchStarted?.IsEstimatedBoundary);

        var hud = new Cs2EventParser();
        Assert.Null(hud.ParseHudText("VICTORY", Epoch).MatchStarted);
        Assert.True(hud.ParseHudText("BOMB HAS BEEN PLANTED", Epoch.AddSeconds(1)).MatchStarted?.IsEstimatedBoundary);
        Assert.Null(hud.ParseHudText("ROUND VICTORY", Epoch.AddSeconds(2)).MatchEnded);
        Assert.True(hud.ParseGsiJson(Packet("warmup"), Epoch.AddSeconds(4)).MatchEnded?.IsEstimatedBoundary);
        Assert.False(hud.ParseGsiJson(Packet("live", 0, "freezetime"), Epoch.AddSeconds(5)).MatchStarted?.IsEstimatedBoundary);
        var disconnect = hud.ParseGsiJson("""{"previously":{"map":{"name":"de_mirage"}},"provider":{"steamid":"local"}}""", Epoch.AddSeconds(20));
        Assert.True(disconnect.MatchEnded?.IsEstimatedBoundary);
        Assert.True(disconnect.MatchEnded?.IsAbandonedBoundary);
        Assert.Null(disconnect.MatchEnded?.Metadata?.Result);
        Assert.Null(hud.EndMatch(Epoch.AddSeconds(21)));
        var next = new Cs2EventParser();
        Assert.True(next.ParseGsiJson(Packet("live", 0, "freezetime", ""), Epoch).MatchStarted?.IsEstimatedBoundary);
        Assert.False(next.ParseGsiJson(Packet("live", 0, "freezetime"), Epoch.AddSeconds(2)).MatchStarted?.IsEstimatedBoundary);
        var returnedToWarmup = next.ParseGsiJson(Packet("warmup"), Epoch.AddMinutes(2));
        Assert.True(returnedToWarmup.MatchEnded?.IsAbandonedBoundary);
        Assert.Null(returnedToWarmup.MatchEnded?.Metadata?.Result);
    }

    [Fact]
    public void PubgPersonalDeathIsAMarkerAndDoesNotFinalizeASquadMatch()
    {
        var p = new PubgEventParser();
        Assert.Null(p.ParseHudText("MATCH STARTS IN 8", Epoch).MatchStarted);
        Assert.Null(p.ParseHudText("F EJECT", Epoch.AddMinutes(1)).MatchStarted);
        Assert.True(p.ParseHudText("YOU KILLED OPPONENT", Epoch.AddMinutes(3)).MatchStarted?.IsEstimatedBoundary);
        var death = p.ParseHudText("YOU WERE KILLED", Epoch.AddMinutes(4));
        Assert.Contains(death.NewEvents, e => e.EventType == TimelineEventType.Death);
        Assert.Null(death.MatchEnded);
        var outcome = p.ParseHudText("BETTER LUCK NEXT TIME!", Epoch.AddMinutes(4).AddSeconds(1));
        Assert.Equal("Lose", outcome.MatchEnded?.Metadata?.Result);
        Assert.True(outcome.MatchEnded?.IsEstimatedBoundary);
        Assert.Empty(p.ParseHudText("BETTER LUCK NEXT TIME!", Epoch.AddMinutes(5)).NewEvents);
        var orphan = new PubgEventParser().ParseHudText("WINNER WINNER CHICKEN DINNER", Epoch);
        Assert.True(orphan.MatchStarted?.IsEstimatedBoundary);
        Assert.True(orphan.MatchEnded?.IsEstimatedBoundary);
    }
}
