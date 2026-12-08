namespace OwlRec.Core.Plugins;

/// <summary>Gives a requested desktop companion one explicit clipboard read, or none in a blocked context.</summary>
public static class DesktopCompanionPermission
{
    public static bool IsTrustedPage(string? source, string? devOrigin = null)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var page) || page.UserInfo.Length != 0 ||
            page.AbsolutePath is not ("/" or "/index.html")) return false;
        if (page.Scheme == Uri.UriSchemeHttps && page.IdnHost == "app.owlrec.local" && page.IsDefaultPort) return true;
        return Uri.TryCreate(devOrigin, UriKind.Absolute, out var dev) && dev.IsLoopback && page.IsLoopback &&
            dev.Scheme is "http" or "https" && dev.UserInfo.Length == 0 &&
            (page.Scheme, page.IdnHost, page.Port) == (dev.Scheme, dev.IdnHost, dev.Port);
    }

    public static Func<string?>? CreateClipboardReader(Func<bool> mayPrepare, Func<string?> read)
    {
        if (!mayPrepare()) return null;
        var unused = 1;
        return () =>
        {
            if (Interlocked.Exchange(ref unused, 0) == 0 || !mayPrepare()) throw new OperationCanceledException();
            return read();
        };
    }
}
