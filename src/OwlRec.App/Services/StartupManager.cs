using Microsoft.Win32;

namespace OwlRec.App.Services;

public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Owl.Rec";
    private const string LegacyValueName = "OWLREC";

    public static void SetStartWithWindows(bool enabled, bool startMinimized = true)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            key.DeleteValue(LegacyValueName, throwOnMissingValue: false);

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    var args = startMinimized ? " --minimized" : string.Empty;
                    key.SetValue(ValueName, $"\"{exePath}\"{args}");
                }
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission issues.
        }
    }

    public static void MigrateLegacyStartupKeyIfPresent(bool startMinimized = true)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            var legacyVal = key.GetValue(LegacyValueName) as string;
            if (legacyVal is null) return;

            key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && key.GetValue(ValueName) is null)
            {
                var args = startMinimized ? " --minimized" : string.Empty;
                key.SetValue(ValueName, $"\"{exePath}\"{args}");
            }
        }
        catch
        {
            // Ignore registry permission issues.
        }
    }
}
