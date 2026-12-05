using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class DarktideLogParserTests
{
    [Fact]
    public void DetectsMissionStartAndEndWhileIgnoringHub()
    {
        var cfg = new DarktidePatternConfig
        {
            HubPatterns = ["hub_ship", "Mourningstar"],
            MissionStartPatterns = ["mission_name[:=]\\s*([\\w\\-]+)", "StateGameplay"],
            MissionEndPatterns = ["StateEndOfRound", "end_of_round", "mission_completed"],
            VictoryPatterns = ["end_result[:=]\\s*won", "mission_completed"],
            DefeatPatterns = ["end_result[:=]\\s*lost"]
        };

        var parser = new DarktideLogParser(cfg);

        // Hub transitions should not trigger mission start
        var hubLine = parser.ProcessLine("[GameModeManager] loaded level hub_ship Mourningstar");
        Assert.True(hubLine.IsHubTransition);
        Assert.False(hubLine.IsMissionStart);
        Assert.False(parser.InMission);

        // Mission start
        var startLine = parser.ProcessLine("[MissionManager] mission_name: km_station_01");
        Assert.True(startLine.IsMissionStart);
        Assert.Equal("km_station_01", startLine.MissionName);
        Assert.True(parser.InMission);

        // Mission completion
        var endLine = parser.ProcessLine("[GameModeManager] StateEndOfRound end_result: won");
        Assert.True(endLine.IsMissionEnd);
        Assert.Equal("Win", endLine.Outcome);
        Assert.False(parser.InMission);
    }
}
