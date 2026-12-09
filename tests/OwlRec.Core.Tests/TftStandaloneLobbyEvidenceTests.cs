using System.Globalization;
using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftStandaloneLobbyEvidenceTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-09T08:00:00Z");
    private const string Left = "TFT: [Client] TFTLobbySubsystem_123: Successfully left game";

    internal static string Stamp(DateTimeOffset at, string message) =>
        $"[{at.UtcDateTime.ToString("yyyy.MM.dd-HH.mm.ss:fff", CultureInfo.InvariantCulture)}][437]{message}\r\n";

    [Fact]
    public void OnlyLatestTrustedCurrentProcessBoundaryRecognizesLobby()
    {
        using var log = new Area();
        File.WriteAllText(log.Path, Stamp(Start.AddSeconds(-3), Left));
        Assert.False(log.IsLobby());

        log.Append(1, TftStandaloneLobbyEvidence.Bootstrap + "?listen");
        Assert.True(log.IsLobby());
        log.Append(2, TftStandaloneLobbyEvidence.EnteredMatch);
        Assert.False(log.IsLobby());
        log.Append(3, "LogTFT: Player message quoted " + Left);
        log.Append(4, "TFT: Error: [Client] TFTLobbySubsystem_123: Failed to leave in-progress game");
        log.Append(5, "TFT: TFTEoGStats.json updated"); // Placement or stats do not prove a return to lobby.
        Assert.False(log.IsLobby());
        log.Append(6, Left);
        Assert.True(log.IsLobby());
        log.Append(7, TftStandaloneLobbyEvidence.EnteredMatch);
        Assert.False(log.IsLobby());
    }

    [Fact]
    public void AmbiguousOrOutOfBudgetLogDoesNotAdmitRefresh()
    {
        using var log = new Area();
        log.Append(2, Left);
        // Ignore any partial tail, even after previously proven lobby evidence.
        File.AppendAllText(log.Path, "[2026.12.09-08.00.03:000][437] LogGlobalStatus:");
        Assert.False(log.IsLobby());

        File.WriteAllText(log.Path, Stamp(Start.AddSeconds(2), Left));
        log.Append(1, TftStandaloneLobbyEvidence.EnteredMatch);
        Assert.False(log.IsLobby());

        File.WriteAllText(log.Path, Stamp(Start.AddSeconds(240), Left));
        Assert.False(log.IsLobby());

        File.WriteAllText(log.Path, Stamp(Start.AddSeconds(2), Left));
        File.AppendAllText(log.Path, new string('Z', TftStandaloneLobbyEvidence.MaxTailBytes + 40) + "\r\n");
        Assert.False(log.IsLobby());
    }

    [Fact]
    public void UndetectedStandaloneLobbyMustBeUniqueAndVerifyThatExactProcess()
    {
        var probes = 0;
        bool Verify(int id) { probes++; return id == 1234; }
        Assert.True(TftStandaloneLobbyEvidence.IsRefreshIdleForObservedProcesses(null, [], false, Verify));
        Assert.False(TftStandaloneLobbyEvidence.IsRefreshIdleForObservedProcesses(1234, [], false, Verify));
        Assert.False(TftStandaloneLobbyEvidence.IsRefreshIdleForObservedProcesses(null, [1234, 5678], false, Verify));
        Assert.False(TftStandaloneLobbyEvidence.IsRefreshIdleForObservedProcesses(null, [1234], true, Verify));
        Assert.False(TftStandaloneLobbyEvidence.IsRefreshIdleForObservedProcesses(5678, [1234], false, Verify));
        Assert.Equal(0, probes);
        Assert.True(TftStandaloneLobbyEvidence.IsRefreshIdleForObservedProcesses(null, [1234], false, Verify));
        Assert.True(TftStandaloneLobbyEvidence.IsRefreshIdleForObservedProcesses(1234, [1234], false, Verify));
        Assert.False(TftStandaloneLobbyEvidence.IsRefreshIdleForObservedProcesses(null, [5678], false, Verify));
        Assert.Equal(3, probes);
    }

    [Fact]
    public void ModernPreGameAndEndScreensAreNotSocialLobby()
    {
        using var log = new Area();
        const string prefix = "TFT: [Standalone] TFTLobbySubsystem_2147482221: Entering LobbyState[ETFTLobbyState::";
        log.Append(1, prefix + "SocialMode]");
        Assert.True(log.IsLobby());
        log.Append(2, prefix + "Matchmaking]");
        Assert.False(log.IsLobby());
        log.Append(3, prefix.Replace("[Standalone]", "[Client]") + "InGame]");
        log.Append(4, TftStandaloneLobbyEvidence.Bootstrap + "?");
        Assert.False(log.IsLobby());
        log.Append(5, prefix + "EndOfGameInterstitial]");
        log.Append(6, Left);
        log.Append(7, prefix + "EndOfGameSummary]");
        Assert.False(log.IsLobby());
        log.Append(8, prefix + "SocialMode]");
        Assert.True(log.IsLobby());
        log.Append(9, TftStandaloneLobbyEvidence.EnteredMatch);
        Assert.False(log.IsLobby());
    }

    private sealed class Area : IDisposable
    {
        internal string Path { get; } = System.IO.Path.GetTempFileName();
        internal void Append(int seconds, string text) => File.AppendAllText(Path, Stamp(Start.AddSeconds(seconds), text));
        internal bool IsLobby() => TftStandaloneLobbyEvidence.HasLobbyBoundary(Path, Start, Start.AddMinutes(2));
        public void Dispose() => File.Delete(Path);
    }
}
