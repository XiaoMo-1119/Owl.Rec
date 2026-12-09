using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class TftFinalBoardIntegrationTests
{
    private const long GameId = 4535342565;
    private const string Entry = "LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed";
    private const string TeamBuilder = """
        for resource 'teambuilder/v1/tbdGameDtoV1/tft' service 'teambuilder' payload '{"gameId":4535342565,"queueId":1090,"championSelectState":{"localPlayerCellId":0,"isSpectating":false,"cells":{"alliedTeam":[{"cellId":0,"puuid":"self"},{"cellId":1,"puuid":"other"}]}}}'
        """;

    private static string Snapshot(string board, long match = GameId, int health = 0, string player = "self") =>
        $$"""
        {"gameId":{{match}},"queueId":1090,"statsBlock":{"setCoreName":"TFTSet18","players":[
            {"PUUID":"other","ffaStanding":1,"health":52,"boardPieces":[{"championName":"DA_18_Garen","starLevel":3,"itemNames":["TFT_Item_WarmogsArmor"]}]},
            {"PUUID":"{{player}}","ffaStanding":6,"health":{{health}},"boardPieces":{{board}}}
        ]} }
        """;

    [Fact]
    public async Task FinalStatsCarriesOnlyTheLocalBoardWithIndividualStarsAndEquippedItems()
    {
        await using var integration = new TeamfightTacticsIntegration(new OwlRec.Plugin.TftAugments.TftOptionalCaptureExtras());
        var utc = DateTimeOffset.UnixEpoch.AddDays(20000);
        var ended = new List<MatchResultInfo>();
        integration.MatchEnded += ended.Add;
        integration.ProcessStandaloneLogLine(TeamBuilder, utc);
        integration.ProcessStandaloneLogLine(Entry, utc);

        const string units = """
            [
              {"championName":"DA_18_Veigar","starLevel":2,"itemNames":["TFT_Item_JeweledGauntlet","TFT_Item_JeweledGauntlet"]},
              {"championName":"DA_18_Veigar","starLevel":1,"itemNames":[]},
              {"championName":"DA_18_LeBlanc","starLevel":3}
            ]
            """;
        integration.ProcessStandaloneStatsSnapshot(Snapshot(units, match: GameId + 1), utc.AddMinutes(2));
        integration.ProcessStandaloneStatsSnapshot(Snapshot(units, health: 55), utc.AddMinutes(3));
        integration.ProcessStandaloneStatsSnapshot(Snapshot(units, player: "spectated"), utc.AddMinutes(4));
        integration.ProcessStandaloneStatsSnapshot(Snapshot(units), utc.AddSeconds(-1));
        Assert.Empty(ended);

        integration.ProcessStandaloneStatsSnapshot(Snapshot(units), utc.AddMinutes(5));
        var metadata = Assert.Single(ended).Metadata!;
        var board = Assert.IsType<TftFinalBoard>(metadata.TftFinalBoard);
        Assert.Equal(18, board.SetNumber);
        Assert.Collection(board.Units,
            u =>
            {
                Assert.Equal("DA_18_Veigar", u.ChampionId);
                Assert.Equal(2, u.Stars);
                Assert.Equal(["TFT_Item_JeweledGauntlet", "TFT_Item_JeweledGauntlet"], u.ItemIds);
            },
            u =>
            {
                Assert.Equal("DA_18_Veigar", u.ChampionId);
                Assert.Equal(1, u.Stars);
                Assert.Empty(u.ItemIds!);
            },
            u =>
            {
                Assert.Equal("DA_18_LeBlanc", u.ChampionId);
                Assert.Equal(3, u.Stars);
                Assert.Null(u.ItemIds);
            });
        var serialized = JsonSerializer.Serialize(metadata, OwlJsonOptions.Default);
        Assert.Contains("\"tftFinalBoard\"", serialized);
        var restored = JsonSerializer.Deserialize<ClipMetadata>(serialized, OwlJsonOptions.Default);
        Assert.Equal(board.Units.Select(u => u.ChampionId), restored!.TftFinalBoard!.Units.Select(u => u.ChampionId));
    }

    [Theory]
    [InlineData("16.24.1.700", "16.24")]
    [InlineData(null, null)]
    public async Task ReferencePatchPersistsOnlyWhenTheSameVerifiedMatchSuppliesIt(string? recorded, string? expected)
    {
        await using var game = new TeamfightTacticsIntegration(new OwlRec.Plugin.TftAugments.TftOptionalCaptureExtras());
        var t = DateTimeOffset.UtcNow;
        game.ProcessStandaloneLogLine(TeamBuilder, t);
        game.ProcessStandaloneLogLine(Entry, t);
        const string unit = """[{"championName":"DA_18_Veigar","starLevel":2}]""";
        static string Stamp(string json, string patch) => json.Replace("\"queueId\":", $"\"gameVersion\":\"{patch}\",\"queueId\":", StringComparison.Ordinal);
        game.ProcessStandaloneStatsSnapshot(Stamp(Snapshot(unit, match: GameId + 1), "17.4.9"), t.AddMinutes(1));
        Assert.Null(game.LastMatchResult);
        game.ProcessStandaloneStatsSnapshot(recorded is null ? Snapshot(unit) : Stamp(Snapshot(unit), recorded), t.AddMinutes(5));
        var board = Assert.IsType<TftFinalBoard>(game.LastMatchResult?.Metadata?.TftFinalBoard);
        Assert.Equal(18, board.SetNumber);
        Assert.Equal(expected, JsonSerializer.Deserialize<TftFinalBoard>(JsonSerializer.Serialize(board, OwlJsonOptions.Default),
            OwlJsonOptions.Default)!.GamePatch);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[{\"championName\":\"DA_18_Veigar\",\"starLevel\":0}]")]
    [InlineData("[{\"championName\":\"DA_18_Veigar\",\"starLevel\":2},{}]")]
    public async Task IncompleteBoardsRemainAbsentWithoutBlockingPlacement(string units)
    {
        await using var integration = new TeamfightTacticsIntegration(new OwlRec.Plugin.TftAugments.TftOptionalCaptureExtras());
        var utc = DateTimeOffset.UnixEpoch.AddDays(20000);
        integration.ProcessStandaloneLogLine(TeamBuilder, utc);
        integration.ProcessStandaloneLogLine(Entry, utc);
        Assert.True(integration.ProcessStandaloneStatsSnapshot(Snapshot(units), utc.AddMinutes(5)));
        Assert.NotNull(integration.LastMatchResult);
        Assert.Null(integration.LastMatchResult!.Metadata!.TftFinalBoard);
    }
}
