using System.Globalization;
using System.Text;

namespace OwlRec.Core.Games;

internal sealed partial class TftAugmentCatalog
{
    // This token is only a delay, never evidence that a DLL or a process is trusted.
    // Keep it outside version staging so restarting Owl.Rec cannot forget it.
    private string ClientRestartMarkerPath => Path.Combine(CachePluginDirectory, ".pending-tft-client-restart");

    internal TftStandaloneLobbyEvidence.ClientInstance? ReadClientRestartDeferral()
    {
        if (!ShouldRefreshInstalledModule || !CanReadUserCache() || IsLinked(ClientRestartMarkerPath)) return null;
        try
        {
            var fields = Encoding.ASCII.GetString(ReadModuleFileBounded(ClientRestartMarkerPath, 96)).Split('\n');
            if (fields is not [var version, var process, var start] ||
                !string.Equals(version, DistributionVersion, StringComparison.Ordinal) ||
                !int.TryParse(process, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0 ||
                !long.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
                ticks <= 0 || ticks > DateTimeOffset.MaxValue.UtcTicks) return null;
            return new(pid, ticks);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    internal void StoreClientRestartDeferral(TftStandaloneLobbyEvidence.ClientInstance client)
    {
        if (!ShouldRefreshInstalledModule || !CanReadUserCache()) return;
        var marker = ClientRestartMarkerPath;
        var stage = marker + $".{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(CachePluginDirectory);
            if (!CanReadUserCache() || IsLinked(marker)) return;
            using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{DistributionVersion}\n{client.ProcessId}\n{client.StartedUtcTicks}")));
            if (CanReadUserCache() && !IsLinked(marker)) File.Move(stage, marker, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { if (File.Exists(stage) && !IsLinked(stage)) File.Delete(stage); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal void ClearClientRestartDeferral()
    {
        if (!CanReadUserCache() || IsLinked(ClientRestartMarkerPath)) return;
        try { File.Delete(ClientRestartMarkerPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
