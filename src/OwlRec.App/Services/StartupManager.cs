using System.IO;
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

    public static void MigrateStartupKeysIfPresent(bool startMinimized = true)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            // Only rewrite the previous executable path for this exact installation.
            // Do not enable startup when it was off, or change the user's launch arguments.
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) &&
                Path.GetDirectoryName(exe) is { } programDirectory &&
                string.Equals(Path.GetFileName(programDirectory), "app", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(programDirectory, "owlrec-install-layout.v1")) &&
                Path.GetDirectoryName(programDirectory) is { } installDirectory &&
                key.GetValue(ValueName) is string current)
            {
                var oldPrefix = $"\"{Path.Combine(installDirectory, "OwlRec.exe")}\"";
                if (current.Equals(oldPrefix, StringComparison.OrdinalIgnoreCase) ||
                    current.StartsWith(oldPrefix + " ", StringComparison.OrdinalIgnoreCase))
                    key.SetValue(ValueName, $"\"{exe}\"" + current[oldPrefix.Length..]);
            }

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
