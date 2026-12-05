using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OwlRec.Core.Models;

namespace OwlRec.App.Services;

public sealed record DiscoveredSteamGame(
    string AppId,
    string Name,
    string GameId,
    string InstallDir,
    string ExecutablePath,
    string ProcessName,
    bool AlreadyAdded
);

public static class SteamGameScanner
{
    private static readonly HashSet<string> ExcludedAppIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "228980",  // Steamworks Common Redistributables
        "1070560", // Steam Linux Runtime
        "1391110", // Steam Linux Runtime - Soldier
        "1628350", // Steam Linux Runtime - Sniper
        "250820",  // SteamVR
    };

    private static readonly string[] ExcludedNameTokens =
    [
        "redistributable", "proton", "steam linux runtime", "steamvr",
        "dedicated server", "soundtrack", "artbook", "mod tools", "sdk"
    ];

    private static readonly string[] IgnoredExePrefixes =
    [
        "unins", "setup", "vcredist", "dxsetup", "dotnet", "crash",
        "unitycrashhandler", "easyanticheat", "battleye", "installscript",
        "vc_redist", "ndp", "directx", "ue4prereq", "ueprereq", "prereq"
    ];

    public static List<DiscoveredSteamGame> ScanInstalledGames(IReadOnlyList<GameProfile> existingProfiles)
    {
        var results = new List<DiscoveredSteamGame>();
        var libraryRoots = GetSteamLibraryRoots();
        if (libraryRoots.Count == 0) return results;

        var existingExePaths = existingProfiles
            .Select(p => p.ExecutablePath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => Path.GetFullPath(p!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingProcessNames = existingProfiles
            .SelectMany(p => p.ProcessNames)
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var seenAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var libRoot in libraryRoots)
        {
            var steamAppsDir = Path.Combine(libRoot, "steamapps");
            if (!Directory.Exists(steamAppsDir)) continue;

            foreach (var acfPath in Directory.EnumerateFiles(steamAppsDir, "appmanifest_*.acf"))
            {
                try
                {
                    var text = File.ReadAllText(acfPath);
                    var appId = MatchAcfValue(text, "appid");
                    var name = MatchAcfValue(text, "name");
                    var installDirName = MatchAcfValue(text, "installdir");

                    if (string.IsNullOrWhiteSpace(appId) ||
                        string.IsNullOrWhiteSpace(name) ||
                        string.IsNullOrWhiteSpace(installDirName))
                    {
                        continue;
                    }

                    if (!seenAppIds.Add(appId) || ExcludedAppIds.Contains(appId))
                    {
                        continue;
                    }

                    if (ExcludedNameTokens.Any(tok => name.Contains(tok, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var gameDir = Path.Combine(steamAppsDir, "common", installDirName);
                    if (!Directory.Exists(gameDir)) continue;

                    var exePath = FindBestGameExecutable(gameDir, installDirName, name);
                    if (string.IsNullOrWhiteSpace(exePath)) continue;

                    var procName = Path.GetFileNameWithoutExtension(exePath);
                    var gameId = appId == "1361210" ? "darktide" : $"steam_{appId}";
                    var alreadyAdded = existingExePaths.Contains(Path.GetFullPath(exePath)) ||
                                       existingProcessNames.Contains(procName) ||
                                       existingProfiles.Any(p => string.Equals(p.GameId, gameId, StringComparison.OrdinalIgnoreCase));

                    results.Add(new DiscoveredSteamGame(
                        appId,
                        name,
                        gameId,
                        gameDir,
                        exePath,
                        procName,
                        alreadyAdded));
                }
                catch
                {
                    // Skip unreadable appmanifest files.
                }
            }
        }

        return results
            .OrderBy(g => g.AlreadyAdded)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static List<string> GetSteamLibraryRoots()
    {
        var steamInstallCandidates = new List<string>();

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var regPath = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(regPath))
            {
                steamInstallCandidates.Add(regPath.Replace('/', Path.DirectorySeparatorChar));
            }
        }
        catch { }

        var defaultPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        if (!steamInstallCandidates.Contains(defaultPath, StringComparer.OrdinalIgnoreCase))
        {
            steamInstallCandidates.Add(defaultPath);
        }

        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamInstallCandidates)
        {
            if (!Directory.Exists(root)) continue;
            libraries.Add(root);

            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;

            try
            {
                var content = File.ReadAllText(vdf);
                foreach (Match m in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                {
                    var lib = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (Directory.Exists(lib)) libraries.Add(lib);
                }
            }
            catch { }
        }

        return libraries.ToList();
    }

    private static string? MatchAcfValue(string acfText, string key)
    {
        var m = Regex.Match(acfText, $"\"{Regex.Escape(key)}\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static string? FindBestGameExecutable(string gameDir, string installDirName, string gameName)
    {
        var candidates = new List<(string Path, long Size, int Score)>();

        try
        {
            var exes = EnumerateExesBounded(gameDir, maxDepth: 2);
            foreach (var exe in exes)
            {
                var fileName = Path.GetFileNameWithoutExtension(exe);
                if (IgnoredExePrefixes.Any(p => fileName.StartsWith(p, StringComparison.OrdinalIgnoreCase) ||
                                                fileName.Contains("crash", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var fi = new FileInfo(exe);
                if (fi.Length < 100_000) continue; // Skip tiny stub helpers

                var score = 0;
                if (string.Equals(fileName, installDirName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fileName, gameName.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
                {
                    score += 50;
                }
                if (exe.Contains("Win64-Shipping", StringComparison.OrdinalIgnoreCase))
                {
                    score += 40;
                }
                if (fileName.Contains("launcher", StringComparison.OrdinalIgnoreCase))
                {
                    score -= 15;
                }
                if (Path.GetDirectoryName(exe)!.Equals(gameDir, StringComparison.OrdinalIgnoreCase))
                {
                    score += 10;
                }

                candidates.Add((exe, fi.Length, score));
            }
        }
        catch { }

        return candidates
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.Size)
            .Select(c => c.Path)
            .FirstOrDefault();
    }

    private static IEnumerable<string> EnumerateExesBounded(string dir, int maxDepth, int currentDepth = 0)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*.exe");
        }
        catch
        {
            yield break;
        }

        foreach (var f in files) yield return f;

        if (currentDepth >= maxDepth) yield break;

        IEnumerable<string> subDirs;
        try
        {
            subDirs = Directory.EnumerateDirectories(dir);
        }
        catch
        {
            yield break;
        }

        foreach (var sub in subDirs)
        {
            foreach (var f in EnumerateExesBounded(sub, maxDepth, currentDepth + 1))
            {
                yield return f;
            }
        }
    }
}
