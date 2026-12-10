using System.Text;
using System.Text.Json;
using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class ApexValorantCharacterAttributionTests
{
    [Fact]
    public void ApexIgnoresObserverIdentityAndDisallowsSpectatorHudAttribution()
    {
        var parser = new ApexEventParser();
        var now = DateTimeOffset.UtcNow;
        parser.ParseLiveApiJsonLine("""{"category":"matchSetup"}""", now);
        parser.ParseLiveApiJsonLine("""{"category":"characterSelected","player":{"name":"Other","character":"Lifeline"}}""", now);
        parser.ParseLiveApiJsonLine("""{"category":"observerSwitched","localPlayerName":"Other","player":{"name":"Other","character":"Lifeline","isLocal":true}}""", now);
        Assert.Null(parser.CharacterName);
        parser.ObserveOwnHudName("Other");
        parser.ObserveSpectatorHud();
        parser.ObserveOwnHudName("Other");
        parser.ObserveOwnHudName("Other");
        Assert.Null(parser.CharacterName);
        parser.ParseLiveApiJsonLine("""{"category":"characterSelected","player":{"name":"Self","character":"Wraith","isLocal":true}}""", now);
        Assert.Equal("Wraith", parser.EndMatch(now.AddMinutes(1))?.Metadata?.CharacterName);
    }

    [Fact]
    public void ApexDiscardHudOwnershipAtEndAndAtAConfirmedSpectatorState()
    {
        var parser = new ApexEventParser();
        var now = DateTimeOffset.UtcNow;
        parser.ParseLiveApiJsonLine("""{"category":"matchSetup"}""", now);
        parser.ParseLiveApiJsonLine("""{"category":"characterSelected","player":{"name":"HudName","character":"Wraith"}}""", now);
        parser.ObserveOwnHudName("HudName");
        parser.ObserveOwnHudName("HudName");
        Assert.Equal("Wraith", parser.CharacterName);
        parser.ObserveSpectatorHud();
        Assert.Null(parser.CharacterName);
        parser.EndMatch(now.AddMinutes(1));

        parser.ParseLiveApiJsonLine("""{"category":"matchSetup"}""", now.AddMinutes(2));
        parser.ParseLiveApiJsonLine("""{"category":"characterSelected","player":{"name":"HudName","character":"Lifeline"}}""", now.AddMinutes(2));
        Assert.Null(parser.CharacterName);
    }

    [Fact]
    public void ApexClearsPriorLegendWhenLocalOwnerChanges()
    {
        var parser = new ApexEventParser();
        var now = DateTimeOffset.UtcNow;
        parser.ParseLiveApiJsonLine("""{"category":"matchSetup","localPlayerName":"First"}""", now);
        parser.ParseLiveApiJsonLine("""{"category":"characterSelected","player":{"name":"First","character":"Wraith"}}""", now);
        Assert.Equal("Wraith", parser.CharacterName);
        parser.ParseLiveApiJsonLine("""{"category":"playerUpdated","localPlayerName":"Second"}""", now);
        Assert.Null(parser.CharacterName);
    }

    [Fact]
    public void ValorantOnlyAcceptsSuccessfulPostOncePerMatchAndIgnoresOtherPresences()
    {
        var parser = new ValorantEventParser();
        var now = DateTimeOffset.UtcNow;
        const string url = "/pregame/v1/matches/3a65129a-1111-2222-3333-1e10f565aabb/lock/add6443a-41bd-e414-f6ad-e58d267f4e95";
        parser.ObserveAgentLock($"GET {url} status: 200");
        Assert.Null(parser.StartMatchFromLog("Haven", now)?.Metadata?.CharacterName);
        parser.EndMatch(now.AddMinutes(1));

        parser.ObserveAgentLock($"POST {url} status: 204");
        Assert.Equal("Jett", parser.StartMatchFromLog("Haven", now.AddMinutes(2))?.Metadata?.CharacterName);
        parser.EndMatch(now.AddMinutes(3));

        parser.ObserveAgentLock($"POST {url} status: 204");
        Assert.Null(parser.StartMatchFromLog("Ascent", now.AddMinutes(4))?.Metadata?.CharacterName);
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(
            """{"matchPresenceData":{"sessionLoopState":"INGAME","agent":"Sage"}}"""));
        var other = JsonSerializer.Serialize(new { presences = new[] { new { product = "valorant", puuid = "other", @private = payload } } });
        Assert.Null(parser.ParsePresencesJson(other, "self", now.AddMinutes(4)));
        Assert.Null(parser.CharacterName);
    }

    [Fact]
    public async Task ValorantSavedRecordingKeepsOnlyTheConfirmedAgentInTheLibrary()
    {
        var root = Directory.CreateTempSubdirectory("owlrec-valorant-library-");
        try
        {
            var paths = new OwlRec.Core.Storage.AppPaths(root.FullName);
            paths.EnsureDirectories();
            var repo = new OwlRec.Core.Storage.SqliteClipRepository(paths.DatabasePath);
            var parser = new ValorantEventParser();
            var now = DateTimeOffset.UtcNow;
            parser.ObserveAgentLock("POST /pregame/v1/matches/3a65129a-1111-2222-3333-1e10f565aabb/lock/add6443a-41bd-e414-f6ad-e58d267f4e95 status: 204");
            parser.StartMatchFromLog("Ascent", now);
            var known = new OwlRec.Core.Models.ClipRecord
            {
                GameId = "riot_valorant", GameName = "VALORANT", FilePath = Path.Combine(root.FullName, "known.mp4"),
                Metadata = parser.EndMatch(now.AddMinutes(1))!.Metadata
            };
            await repo.InsertClipAsync(known);
            parser.StartMatchFromLog("Ascent", now.AddMinutes(2));
            var unknown = new OwlRec.Core.Models.ClipRecord
            {
                GameId = "riot_valorant", GameName = "VALORANT", FilePath = Path.Combine(root.FullName, "unknown.mp4"),
                Metadata = parser.EndMatch(now.AddMinutes(3))!.Metadata
            };
            await repo.InsertClipAsync(unknown);
            Assert.Equal("Jett", (await repo.GetClipByIdAsync(known.Id))?.Metadata?.CharacterName);
            Assert.Null((await repo.GetClipByIdAsync(unknown.Id))?.Metadata?.CharacterName);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ApexOnlyPromotesAnOwnedStartAndDoesNotEndOnOcrAfterPromotion()
    {
        var parser = new ApexEventParser();
        var now = DateTimeOffset.UtcNow;
        var orphanResult = parser.ParseHudText("YOU ARE THE APEX CHAMPIONS", now);
        Assert.Null(orphanResult.MatchStarted);
        Assert.Null(orphanResult.MatchEnded);
        Assert.True(parser.ParseLiveApiJsonLine("""{"category":"matchSetup","localPlayerName":"Self"}""", now)
            .MatchStarted!.IsEstimatedBoundary);
        var confirmed = parser.ParseLiveApiJsonLine("""{"category":"matchStateStart"}""", now.AddSeconds(5)).MatchStarted;
        Assert.NotNull(confirmed);
        Assert.False(confirmed.IsEstimatedBoundary);
        Assert.Equal(now.AddSeconds(5), confirmed.TimestampUtc);
        Assert.Null(parser.ParseLiveApiJsonLine("""{"category":"matchStateStart"}""", now.AddSeconds(6)).MatchStarted);
        Assert.Null(parser.ParseHudText("SQUAD ELIMINATED", now.AddSeconds(50)).MatchEnded);
        var result = parser.ParseLiveApiJsonLine("""{"category":"matchStateEnd"}""", now.AddSeconds(51)).MatchEnded;
        Assert.NotNull(result);
        Assert.False(result.IsEstimatedBoundary);
    }

    [Fact]
    public void ValorantPromotesOnlyOwnInGamePresenceAndIgnoresPregameLogChatter()
    {
        var parser = new ValorantEventParser();
        var now = DateTimeOffset.UtcNow;
        Assert.Null(parser.ParseShooterLogLine("LogPlatform: cosmetic refresh state PREGAME", now));
        Assert.True(parser.StartMatchFromLog("Ascent", now)!.IsEstimatedBoundary);
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(
            """{"matchPresenceData":{"sessionLoopState":"INGAME","matchMap":"Ascent"}}"""));
        var json = JsonSerializer.Serialize(new { presences = new[] { new { product = "valorant", puuid = "self", @private = payload } } });
        var confirmed = parser.ParsePresencesJson(json, "self", now.AddSeconds(5))!.MatchStarted;
        Assert.NotNull(confirmed);
        Assert.False(confirmed.IsEstimatedBoundary);
        Assert.Equal(now.AddSeconds(5), confirmed.TimestampUtc);
        Assert.Null(parser.EndEstimatedMatchFromMenuMap(now.AddSeconds(6)));
        Assert.NotNull(parser.ParseShooterLogLine("Transitioning to MainMenu", now.AddSeconds(7)));
        Assert.False(parser.EndMatch(now.AddSeconds(7))!.IsEstimatedBoundary);
        Assert.Null(parser.ParsePresencesJson(json, "self", now.AddSeconds(8))!.MatchStarted);
    }
}
