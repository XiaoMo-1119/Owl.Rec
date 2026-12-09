using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace OwlRec.Core.Games;

// Only an update/repair safety guard for a Helper the user already installed.
// This never reads live state, outcomes, player info or game data for features.
internal static class TftStandaloneLobbyEvidence
{
    internal const string ProcessName = "TFTClient-Win64-Shipping";
    internal const string EnteredMatch = "LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed";
    internal const string Bootstrap = "LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap";
    private const string LobbySubsystem = "TFT: [Client] TFTLobbySubsystem_";
    internal const int MaxTailBytes = 256 * 1024;

    internal enum RefreshPhase { Unknown, Closed, Lobby, ActiveMatch }
    internal sealed record ClientInstance(int ProcessId, long StartedUtcTicks);
    internal readonly record struct RefreshObservation(RefreshPhase Phase, ClientInstance? Client = null)
    {
        internal bool Idle => Phase is RefreshPhase.Closed or RefreshPhase.Lobby;
    }

    internal static bool IsRefreshIdle(ActiveGameProcess? game) => ObserveRefreshPhase(game).Idle;

    internal static RefreshObservation ObserveRefreshPhase(ActiveGameProcess? game)
    {
        if (game is not null && (!game.Profile.GameId.Equals("tft", StringComparison.OrdinalIgnoreCase) ||
            !game.ProcessName.Equals(ProcessName, StringComparison.OrdinalIgnoreCase))) return default;

        try
        {
            var standalone = Process.GetProcessesByName(ProcessName);
            try
            {
                var classic = Process.GetProcessesByName("League of Legends");
                try
                {
                    return ObserveProcesses(game?.ProcessId, standalone.Select(p => p.Id).ToArray(), classic.Length != 0,
                        candidate => ObserveInstance(standalone.Single(p => p.Id == candidate)));
                }
                finally { foreach (var candidate in classic) candidate.Dispose(); }
            }
            finally { foreach (var candidate in standalone) candidate.Dispose(); }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return default;
        }
    }

    internal static RefreshObservation ObserveProcesses(int? assignedProcessId, IReadOnlyList<int> standaloneProcessIds,
        bool classicGameOpen, Func<int, RefreshObservation> observe)
    {
        if (classicGameOpen || standaloneProcessIds.Count > 1) return default;
        if (standaloneProcessIds.Count == 0) return assignedProcessId is null ? new(RefreshPhase.Closed) : default;
        var candidate = standaloneProcessIds[0];
        return assignedProcessId is null || assignedProcessId == candidate ? observe(candidate) : default;
    }

    // Retain the simple idle API for existing callers/fixtures that supply lobby-only evidence.
    internal static bool IsRefreshIdleForObservedProcesses(int? assignedProcessId, IReadOnlyList<int> standaloneProcessIds,
        bool classicGameOpen, Func<int, bool> hasVerifiedLobby) =>
        ObserveProcesses(assignedProcessId, standaloneProcessIds, classicGameOpen, candidate =>
            hasVerifiedLobby(candidate) ? new(RefreshPhase.Lobby) : default).Idle;

    private static RefreshObservation ObserveInstance(Process process)
    {
        if (process.HasExited) return default;
        var processStart = new DateTimeOffset(process.StartTime.ToUniversalTime());
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length == 0) return default;
        var log = Path.Combine(local, "TFT", "Saved", "Logs", "TFT.log");
        var phase = ReadRefreshPhase(log, processStart, DateTimeOffset.UtcNow);
        return !process.HasExited ? new(phase, new(process.Id, processStart.UtcTicks)) : default;
    }

    internal static bool HasLobbyBoundary(string path, DateTimeOffset processStart, DateTimeOffset now) =>
        ReadRefreshPhase(path, processStart, now) == RefreshPhase.Lobby;

    internal static RefreshPhase ReadRefreshPhase(string path, DateTimeOffset processStart, DateTimeOffset now)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            if (length == 0) return RefreshPhase.Unknown;
            var size = (int)Math.Min(length, MaxTailBytes);
            stream.Position = length - size;
            var tail = new byte[size];
            stream.ReadExactly(tail);
            // A racing append or partial last line is not authoritative; retry later.
            if (stream.Length != length || tail[^1] != (byte)'\n') return RefreshPhase.Unknown;

            var start = length > size ? Array.IndexOf(tail, (byte)'\n') + 1 : 0;
            var lines = Encoding.UTF8.GetString(tail, start, tail.Length - start);
            var phase = RefreshPhase.Unknown;
            LobbyState? latestState = null;
            DateTimeOffset? lastBoundary = null;
            foreach (var raw in lines.AsSpan().EnumerateLines())
            {
                var boundary = ReadBoundary(raw);
                var state = ReadLobbyState(raw);
                if (boundary == Boundary.None && state is null) continue;
                if (ReadTime(raw) is not { } timestamp || timestamp > now) return RefreshPhase.Unknown;
                if (timestamp < processStart) continue;
                // A backwards clock or mixed concurrent stream is ambiguous.
                if (timestamp < lastBoundary) return RefreshPhase.Unknown;
                lastBoundary = timestamp;
                if (state is { } known)
                {
                    latestState = known;
                    phase = known switch
                    {
                        LobbyState.SocialMode => RefreshPhase.Lobby,
                        LobbyState.InGame => RefreshPhase.ActiveMatch,
                        _ => RefreshPhase.Unknown
                    };
                }
                else if (boundary == Boundary.EnteredMatch)
                {
                    phase = RefreshPhase.ActiveMatch;
                }
                else
                {
                    // New clients can load Bootstrap while the result UI owns the flow.
                    phase = latestState is null or LobbyState.SocialMode
                        ? RefreshPhase.Lobby : RefreshPhase.Unknown;
                }
            }

            return phase;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return RefreshPhase.Unknown;
        }
    }

    internal enum Boundary { None, EnteredMatch, LeftMatch }
    internal enum LobbyState { Unknown, SocialMode, Matchmaking, InGame, EndOfGameInterstitial, EndOfGameSummary }

    internal static LobbyState? ReadLobbyState(ReadOnlySpan<char> line)
    {
        var message = AfterLobbySubsystem(AfterLogPrefix(line));
        const string prefix = "Entering LobbyState[ETFTLobbyState::";
        if (!message.StartsWith(prefix, StringComparison.Ordinal) || !message.EndsWith("]", StringComparison.Ordinal)) return null;
        return message[prefix.Length..^1] switch
        {
            "SocialMode" => LobbyState.SocialMode,
            "Matchmaking" => LobbyState.Matchmaking,
            "InGame" => LobbyState.InGame,
            "EndOfGameInterstitial" => LobbyState.EndOfGameInterstitial,
            "EndOfGameSummary" => LobbyState.EndOfGameSummary,
            _ => LobbyState.Unknown
        };
    }

    internal static Boundary ReadBoundary(ReadOnlySpan<char> line)
    {
        line = AfterLogPrefix(line);
        if (line.StartsWith(EnteredMatch, StringComparison.Ordinal)) return Boundary.EnteredMatch;
        if (line.StartsWith(Bootstrap, StringComparison.Ordinal) &&
            (line.Length == Bootstrap.Length || line[Bootstrap.Length] is '?' or ' ')) return Boundary.LeftMatch;
        return AfterLobbySubsystem(line).SequenceEqual("Successfully left game") ? Boundary.LeftMatch : Boundary.None;
    }

    private static ReadOnlySpan<char> AfterLogPrefix(ReadOnlySpan<char> line)
    {
        if (line.Length > 27 && line[0] == '[' && line[24] == ']' && line[25] == '[')
        {
            var frameEnd = line.Slice(26, Math.Min(10, line.Length - 26)).IndexOf(']');
            if (frameEnd < 0) return [];
            line = line[(27 + frameEnd)..].TrimStart();
        }
        return line;
    }

    private static ReadOnlySpan<char> AfterLobbySubsystem(ReadOnlySpan<char> line)
    {
        const string standalone = "TFT: [Standalone] TFTLobbySubsystem_";
        var offset = line.StartsWith(LobbySubsystem, StringComparison.Ordinal) ? LobbySubsystem.Length :
            line.StartsWith(standalone, StringComparison.Ordinal) ? standalone.Length : -1;
        if (offset < 0) return [];
        var separator = line[offset..].IndexOf(": ", StringComparison.Ordinal);
        return separator > 0 && int.TryParse(line.Slice(offset, separator), NumberStyles.None, CultureInfo.InvariantCulture, out _)
            ? line[(offset + separator + 2)..] : [];
    }

    internal static DateTimeOffset? ReadTime(ReadOnlySpan<char> line) =>
        line.Length > 24 && line[0] == '[' && line[24] == ']' &&
        DateTimeOffset.TryParseExact(line.Slice(1, 23), "yyyy.MM.dd-HH.mm.ss:fff", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var stamp) ? stamp : null;
}
