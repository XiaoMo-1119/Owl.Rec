using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OwlRec.Core.Models;

namespace OwlRec.App.Services;

public sealed record DriveOption(
    string Root,
    string Label
);

public sealed record DiscoveredGame(
    string AppId,
    string Name,
    string GameId,
    string Platform,
    string DriveRoot,
    string InstallDir,
    string ExecutablePath,
    string ProcessName,
    bool AlreadyAdded
);

public static class SteamGameScanner
{
    public static List<DiscoveredGame> ScanInstalledGames(IReadOnlyList<GameProfile> existingProfiles) =>
        GameLibraryScanner.ScanInstalledGames("Steam", null, existingProfiles);
}

public static class GameLibraryScanner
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
        "vc_redist", "ndp", "directx", "ue4prereq", "ueprereq", "prereq",
        "riotclient"
    ];

    public static List<DriveOption> GetAvailableDrives()
    {
        var list = new List<DriveOption>();
        try
        {
            var sysRoot = NormalizeDriveRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                var root = NormalizeDriveRoot(d.Name);
                var vol = string.IsNullOrWhiteSpace(d.VolumeLabel) ? null : d.VolumeLabel.Trim();
                var suffix = vol is not null
                    ? vol
                    : root.Equals(sysRoot, StringComparison.OrdinalIgnoreCase)
                        ? "Windows"
                        : "Local Disk";
                list.Add(new DriveOption(root, $"{root}\\ ({suffix})"));
            }
        }
        catch { }

        return list;
    }

    public static List<DiscoveredGame> ScanInstalledGames(
        string? platform,
        IReadOnlyCollection<string>? drives,
        IReadOnlyList<GameProfile> existingProfiles)
    {
        var normPlatform = platform?.Trim().ToLowerInvariant() ?? "all";
        var driveFilter = drives?
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(NormalizeDriveRoot)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingExePaths = existingProfiles
            .Select(p => p.ExecutablePath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => Path.GetFullPath(p!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingProcessNames = existingProfiles
            .SelectMany(p => p.ProcessNames)
            .Select(Path.GetFileNameWithoutExtension)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var results = new List<DiscoveredGame>();

        if (normPlatform is "all" or "steam")
        {
            results.AddRange(ScanSteamGames(driveFilter, existingProfiles, existingExePaths, existingProcessNames));
        }

        if (normPlatform is "all" or "riot")
        {
            results.AddRange(ScanRiotGames(driveFilter, existingProfiles, existingExePaths, existingProcessNames));
        }

        return results
            .GroupBy(g => g.GameId, StringComparer.OrdinalIgnoreCase)
            .Select(grp => grp.First())
            .OrderBy(g => g.AlreadyAdded)
            .ThenBy(g => g.Platform, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static GameProfile CreateProfileFromDiscovery(DiscoveredGame game)
    {
        var isLol = string.Equals(game.GameId, "lol", StringComparison.OrdinalIgnoreCase);
        var isDarktide = string.Equals(game.GameId, "darktide", StringComparison.OrdinalIgnoreCase);

        return new GameProfile
        {
            GameId = game.GameId,
            DisplayName = isLol ? "英雄聯盟" : game.Name,
            ProcessNames = [game.ProcessName],
            RecordingMode = isDarktide ? RecordingMode.FullMatch : RecordingMode.ReplayBufferAndHighlights,
            IsBuiltIn = false,
            EventFilter = new GameEventFilter
            {
                RecordKills = true,
                RecordDeaths = true,
                RecordAssists = isDarktide,
                RecordMultikills = true,
                RecordObjectives = true
            },
            PreRollSeconds = isDarktide ? 20 : 15,
            PostRollSeconds = isDarktide ? 10 : 8,
            ExecutablePath = game.ExecutablePath
        };
    }

    private static List<DiscoveredGame> ScanSteamGames(
        HashSet<string>? driveFilter,
        IReadOnlyList<GameProfile> existingProfiles,
        HashSet<string> existingExePaths,
        HashSet<string> existingProcessNames)
    {
        var results = new List<DiscoveredGame>();
        var libraryRoots = GetSteamLibraryRoots(driveFilter);
        if (libraryRoots.Count == 0) return results;

        var seenAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var libRoot in libraryRoots)
        {
            var steamAppsDir = Path.Combine(libRoot, "steamapps");
            if (!Directory.Exists(steamAppsDir)) continue;

            var driveRoot = NormalizeDriveRoot(libRoot);
            if (driveFilter is { Count: > 0 } && !driveFilter.Contains(driveRoot)) continue;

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
                    var alreadyAdded = IsAlreadyAdded(gameId, exePath, procName, existingProfiles, existingExePaths, existingProcessNames);

                    results.Add(new DiscoveredGame(
                        appId,
                        name,
                        gameId,
                        "Steam",
                        NormalizeDriveRoot(exePath),
                        gameDir,
                        exePath,
                        procName,
                        alreadyAdded));
                }
                catch { }
            }
        }

        return results;
    }

    private static List<DiscoveredGame> ScanRiotGames(
        HashSet<string>? driveFilter,
        IReadOnlyList<GameProfile> existingProfiles,
        HashSet<string> existingExePaths,
        HashSet<string> existingProcessNames)
    {
        var results = new List<DiscoveredGame>();
        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Official Riot Client product metadata YAML files
        try
        {
            var metaRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Riot Games",
                "Metadata");
            if (Directory.Exists(metaRoot))
            {
                foreach (var yaml in Directory.EnumerateFiles(metaRoot, "*.product_settings.yaml", SearchOption.AllDirectories))
                {
                    try
                    {
                        var content = File.ReadAllText(yaml);
                        var m = Regex.Match(content, @"product_install_full_path:\s*""?([^""\r\n]+)""?", RegexOptions.IgnoreCase);
                        if (m.Success)
                        {
                            var dir = m.Groups[1].Value.Trim().Replace('/', Path.DirectorySeparatorChar);
                            if (Directory.Exists(dir)) candidateDirs.Add(dir);
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 2. Windows Uninstall registry keys created by Riot installers
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var subKeyPath in new[]
            {
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            })
            {
                try
                {
                    using var uninstall = root.OpenSubKey(subKeyPath);
                    if (uninstall is null) continue;
                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        if (!name.Contains("Riot Game", StringComparison.OrdinalIgnoreCase)) continue;
                        using var appKey = uninstall.OpenSubKey(name);
                        var installLoc = appKey?.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(installLoc))
                        {
                            var normalized = installLoc.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
                            if (Directory.Exists(normalized)) candidateDirs.Add(normalized);
                        }
                    }
                }
                catch { }
            }
        }

        // 3. Direct drive probing for Riot Games folders across selected (or all fixed) drives
        var scanDrives = driveFilter is { Count: > 0 }
            ? driveFilter.ToList()
            : GetAvailableDrives().Select(d => d.Root).ToList();

        foreach (var drive in scanDrives)
        {
            foreach (var riotBase in new[]
            {
                Path.Combine($"{drive}\\", "Riot Games"),
                Path.Combine($"{drive}\\", "Games", "Riot Games"),
                Path.Combine($"{drive}\\", "Program Files", "Riot Games")
            })
            {
                if (!Directory.Exists(riotBase)) continue;
                try
                {
                    foreach (var subDir in Directory.EnumerateDirectories(riotBase))
                    {
                        var folderName = Path.GetFileName(subDir);
                        if (folderName.Contains("Riot Client", StringComparison.OrdinalIgnoreCase)) continue;
                        candidateDirs.Add(subDir);
                    }
                }
                catch { }
            }
        }

        foreach (var dir in candidateDirs)
        {
            var driveRoot = NormalizeDriveRoot(dir);
            if (driveFilter is { Count: > 0 } && !driveFilter.Contains(driveRoot)) continue;

            var match = ResolveRiotGameFromDir(dir);
            if (match is null) continue;

            var (appId, gameId, name, exePath, procName) = match.Value;
            var alreadyAdded = IsAlreadyAdded(gameId, exePath, procName, existingProfiles, existingExePaths, existingProcessNames);

            results.Add(new DiscoveredGame(
                appId,
                name,
                gameId,
                "Riot",
                driveRoot,
                dir,
                exePath,
                procName,
                alreadyAdded));
        }

        return results;
    }

    private static (string AppId, string GameId, string Name, string ExePath, string ProcName)? ResolveRiotGameFromDir(string dir)
    {
        var lolGameExe = Path.Combine(dir, "Game", "League of Legends.exe");
        var lolClientExe = Path.Combine(dir, "LeagueClient.exe");
        if (File.Exists(lolGameExe))
        {
            return ("riot_lol", "lol", "英雄聯盟 (League of Legends)", lolGameExe, "League of Legends");
        }
        if (File.Exists(lolClientExe))
        {
            return ("riot_lol", "lol", "英雄聯盟 (League of Legends)", lolClientExe, "League of Legends");
        }

        var valExe = Path.Combine(dir, "live", "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe");
        if (!File.Exists(valExe))
        {
            valExe = Path.Combine(dir, "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe");
        }
        if (File.Exists(valExe))
        {
            return ("riot_valorant", "riot_valorant", "VALORANT", valExe, Path.GetFileNameWithoutExtension(valExe));
        }

        var lorExe = Path.Combine(dir, "Game", "LoR.exe");
        if (File.Exists(lorExe))
        {
            return ("riot_lor", "riot_lor", "Legends of Runeterra", lorExe, "LoR");
        }

        var twoXko = Path.Combine(dir, "2XKO.exe");
        if (File.Exists(twoXko))
        {
            return ("riot_2xko", "riot_2xko", "2XKO", twoXko, "2XKO");
        }

        // Generic fallback for any other Riot folder under Riot Games (depth <= 4)
        var folderName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var fallbackExe = FindBestGameExecutable(dir, folderName, folderName, maxDepth: 4);
        if (!string.IsNullOrWhiteSpace(fallbackExe))
        {
            var proc = Path.GetFileNameWithoutExtension(fallbackExe);
            var cleanId = $"riot_{Regex.Replace(folderName.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_')}";
            return (cleanId, cleanId, folderName, fallbackExe, proc);
        }

        return null;
    }

    private static bool IsAlreadyAdded(
        string gameId,
        string exePath,
        string procName,
        IReadOnlyList<GameProfile> existingProfiles,
        HashSet<string> existingExePaths,
        HashSet<string> existingProcessNames)
    {
        return existingExePaths.Contains(Path.GetFullPath(exePath)) ||
               existingProcessNames.Contains(procName) ||
               existingProfiles.Any(p => string.Equals(p.GameId, gameId, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeDriveRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var root = Path.GetPathRoot(path) ?? path;
        return root.TrimEnd('\\', '/').ToUpperInvariant();
    }

    private static List<string> GetSteamLibraryRoots(HashSet<string>? driveFilter)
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

        var scanDrives = driveFilter is { Count: > 0 }
            ? driveFilter.ToList()
            : GetAvailableDrives().Select(d => d.Root).ToList();

        foreach (var drive in scanDrives)
        {
            foreach (var probe in new[]
            {
                Path.Combine($"{drive}\\", "SteamLibrary"),
                Path.Combine($"{drive}\\", "Steam"),
                Path.Combine($"{drive}\\", "Program Files (x86)", "Steam"),
                Path.Combine($"{drive}\\", "Program Files", "Steam"),
                Path.Combine($"{drive}\\", "Games", "SteamLibrary"),
                Path.Combine($"{drive}\\", "Games", "Steam")
            })
            {
                if (Directory.Exists(probe) && !steamInstallCandidates.Contains(probe, StringComparer.OrdinalIgnoreCase))
                {
                    steamInstallCandidates.Add(probe);
                }
            }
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

    private static string? FindBestGameExecutable(string gameDir, string installDirName, string gameName, int maxDepth = 2)
    {
        var candidates = new List<(string Path, long Size, int Score)>();

        try
        {
            var exes = EnumerateExesBounded(gameDir, maxDepth: maxDepth);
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
