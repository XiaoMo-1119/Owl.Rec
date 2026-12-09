using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace OwlRec.Core.Games;

// Only a compatibility-repair guard for a Helper the user already installed.
// This never reads live state, outcomes, player info or game data for features.
internal static class TftStandaloneLobbyEvidence
{
    internal const string ProcessName = "TFTClient-Win64-Shipping";
    internal const string EnteredMatch = "LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed";
    internal const string Bootstrap = "LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap";
    private const string LobbySubsystem = "TFT: [Client] TFTLobbySubsystem_";
    internal const int MaxTailBytes = 256 * 1024;

    internal static bool IsRefreshIdle(ActiveGameProcess? game)
    {
        if (game is not null && (!game.Profile.GameId.Equals("tft", StringComparison.OrdinalIgnoreCase) ||
            !game.ProcessName.Equals(ProcessName, StringComparison.OrdinalIgnoreCase))) return false;

        try
        {
            // At app startup the detector may not yet have published an already
            // running client. Do not assume idle while that classification is pending.
            var processes = Process.GetProcessesByName(ProcessName);
            try
            {
                if (game is null) return processes.Length == 0;
                // Multiple instances can write the shared log; the source would be ambiguous.
                if (processes.Length != 1 || processes[0].Id != game.ProcessId || processes[0].HasExited) return false;

                var processStart = new DateTimeOffset(processes[0].StartTime.ToUniversalTime());
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (local.Length == 0) return false;
                var log = Path.Combine(local, "TFT", "Saved", "Logs", "TFT.log");
                return HasLobbyBoundary(log, processStart, DateTimeOffset.UtcNow);
            }
            finally { foreach (var candidate in processes) candidate.Dispose(); }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal static bool HasLobbyBoundary(string path, DateTimeOffset processStart, DateTimeOffset now)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            if (length == 0) return false;
            var size = (int)Math.Min(length, MaxTailBytes);
            stream.Position = length - size;
            var tail = new byte[size];
            stream.ReadExactly(tail);
            // A racing append or partial last line is not authoritative; retry later.
            if (stream.Length != length || tail[^1] != (byte)'\n') return false;

            var start = length > size ? Array.IndexOf(tail, (byte)'\n') + 1 : 0;
            var lines = Encoding.UTF8.GetString(tail, start, tail.Length - start);
            var lobby = false;
            DateTimeOffset? lastBoundary = null;
            foreach (var raw in lines.AsSpan().EnumerateLines())
            {
                var boundary = ReadBoundary(raw);
                if (boundary == Boundary.None) continue;
                if (ReadTime(raw) is not { } timestamp || timestamp > now) return false;
                if (timestamp < processStart) continue;
                // A backwards clock or mixed concurrent stream is ambiguous.
                if (timestamp < lastBoundary) return false;
                lastBoundary = timestamp;
                lobby = boundary == Boundary.LeftMatch;
            }

            return lobby;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    internal enum Boundary { None, EnteredMatch, LeftMatch }

    internal static Boundary ReadBoundary(ReadOnlySpan<char> line)
    {
        if (line.Length > 27 && line[0] == '[' && line[24] == ']' && line[25] == '[')
        {
            var frameEnd = line.Slice(26, Math.Min(10, line.Length - 26)).IndexOf(']');
            if (frameEnd < 0) return Boundary.None;
            line = line[(27 + frameEnd)..].TrimStart();
        }

        if (line.StartsWith(EnteredMatch, StringComparison.Ordinal)) return Boundary.EnteredMatch;
        if (line.StartsWith(Bootstrap, StringComparison.Ordinal) &&
            (line.Length == Bootstrap.Length || line[Bootstrap.Length] is '?' or ' ')) return Boundary.LeftMatch;
        const string success = ": Successfully left game";
        if (line.StartsWith(LobbySubsystem, StringComparison.Ordinal) && line.EndsWith(success, StringComparison.Ordinal) &&
            line.Length > LobbySubsystem.Length + success.Length &&
            int.TryParse(line[LobbySubsystem.Length..^success.Length], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            return Boundary.LeftMatch;
        return Boundary.None;
    }

    internal static DateTimeOffset? ReadTime(ReadOnlySpan<char> line) =>
        line.Length > 24 && line[0] == '[' && line[24] == ']' &&
        DateTimeOffset.TryParseExact(line.Slice(1, 23), "yyyy.MM.dd-HH.mm.ss:fff", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var stamp) ? stamp : null;
}
