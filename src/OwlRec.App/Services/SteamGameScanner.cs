using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OwlRec.Core.Games;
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
    private static readonly string[] IgnoredExePrefixes =
    [
        "unins", "setup", "vcredist", "dxsetup", "dotnet", "crash",
        "unitycrashhandler", "easyanticheat", "battleye", "installscript",
        "vc_redist", "ndp", "directx", "ue4prereq", "ueprereq", "prereq",
        "riotclient",
        "start_protected_game",
        "execpubg",
        "beservice"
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
            .Select(p => NormalizeExecutablePath(p.ExecutablePath))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingProcessNames = existingProfiles
            .SelectMany(p => p.ProcessNames)
            .Select(NormalizeProcessName)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var results = new List<DiscoveredGame>();

        if (normPlatform is "all" or "riot")
        {
            results.AddRange(ScanRiotGames(driveFilter, existingProfiles, existingExePaths, existingProcessNames));
        }

        if (normPlatform is "all" or "steam")
        {
            results.AddRange(ScanSteamGames(driveFilter, existingProfiles, existingExePaths, existingProcessNames));
        }

        var gameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var processNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var executablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uniqueGames = new List<DiscoveredGame>();
        foreach (var game in results)
        {
            var processName = NormalizeProcessName(game.ProcessName);
            var executablePath = NormalizeExecutablePath(game.ExecutablePath);
            if (gameIds.Contains(game.GameId) || processNames.Contains(processName) || executablePaths.Contains(executablePath))
            {
                continue;
            }

            gameIds.Add(game.GameId);
            processNames.Add(processName);
            executablePaths.Add(executablePath);
            uniqueGames.Add(game);
        }

        return uniqueGames
            .OrderBy(g => g.AlreadyAdded)
            .ThenBy(g => g.Platform, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static GameProfile CreateProfileFromDiscovery(DiscoveredGame game)
    {
        var isDarktide = string.Equals(game.GameId, "darktide", StringComparison.OrdinalIgnoreCase);
        var supportsAuto = GameProfile.SupportsAutoEvents(game.GameId);

        return new GameProfile
        {
            GameId = game.GameId,
            DisplayName = game.GameId.ToLowerInvariant() switch
            {
                "tft" => "聯盟戰棋",
                "riot_valorant" => "特戰英豪 (VALORANT)",
                "riot_lor" => "符文大地傳說 (LoR)",
                "lol" => "英雄聯盟",
                "apex_legends" => "Apex Legends",
                "overwatch2" => "鬥陣特攻 2 (Overwatch 2)",
                "cs2" => "Counter-Strike 2",
                "pubg" => "PUBG: BATTLEGROUNDS",
                "r6_siege" => "Rainbow Six Siege",
                _ => game.Name
            },
            ProcessNames = game.GameId.ToLowerInvariant() switch
            {
                "apex_legends" => ["r5apex", "r5apex_dx12"],
                "r6_siege" => ["RainbowSix", "RainbowSix_DX11", "RainbowSix_Vulkan"],
                _ => [game.ProcessName]
            },
            RecordingMode = supportsAuto
                ? RecordingMode.ReplayBufferAndHighlights
                : isDarktide
                    ? RecordingMode.FullMatch
                    : RecordingMode.FullGame,
            IsBuiltIn = false,
            ModeConfirmed = false,
            EventFilter = new GameEventFilter
            {
                RecordKills = true,
                RecordDeaths = true,
                RecordAssists = true,
                RecordMultikills = true,
                RecordObjectives = true
            },
            PreRollSeconds = 30,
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
        var allSteamRoots = GetSteamLibraryRoots(null);
        var appTypes = SteamAppFilter.ReadAppTypes(allSteamRoots);
        var libraryRoots = driveFilter is { Count: > 0 }
            ? GetSteamLibraryRoots(driveFilter)
            : allSteamRoots;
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
                    var text = File.ReadAllText(acfPath, Encoding.UTF8);
                    var appId = MatchAcfValue(text, "appid");
                    var name = MatchAcfValue(text, "name");
                    var installDirName = MatchAcfValue(text, "installdir");

                    if (string.IsNullOrWhiteSpace(appId) ||
                        string.IsNullOrWhiteSpace(name) ||
                        string.IsNullOrWhiteSpace(installDirName))
                    {
                        continue;
                    }

                    if (seenAppIds.Contains(appId) ||
                        SteamAppFilter.IsNonGameApp(appId, name, installDirName, appTypes))
                    {
                        continue;
                    }

                    var gameDir = Path.Combine(steamAppsDir, "common", installDirName);
                    if (!Directory.Exists(gameDir)) continue;

                    var exePath = FindBestGameExecutable(gameDir, installDirName, name);
                    if (string.IsNullOrWhiteSpace(exePath)) continue;

                    var procName = Path.GetFileNameWithoutExtension(exePath);
                    var gameId = appId switch
                    {
                        "1361210" => "darktide",
                        "1172470" => "apex_legends",
                        "2357570" => "overwatch2",
                        "730" => "cs2",
                        "578080" => "pubg",
                        "359550" => "r6_siege",
                        _ => $"steam_{appId}"
                    };
                    var alreadyAdded = IsAlreadyAdded(gameId, exePath, procName, existingProfiles, existingExePaths, existingProcessNames);

                    seenAppIds.Add(appId);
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
                        var content = File.ReadAllText(yaml, Encoding.UTF8);
                        var m = Regex.Match(content, @"product_install_full_path:\s*""?([^""\r\n]+)""?", RegexOptions.IgnoreCase);
                        if (m.Success)
                        {
                            var dir = m.Groups[1].Value.Trim().Replace('/', Path.DirectorySeparatorChar);
                            if (!IsExcludedRiotPath(dir) && Directory.Exists(dir)) candidateDirs.Add(dir);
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
                            if (!IsExcludedRiotPath(normalized) && Directory.Exists(normalized)) candidateDirs.Add(normalized);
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
                        if (!IsExcludedRiotPath(subDir)) candidateDirs.Add(subDir);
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
        if (IsExcludedRiotPath(dir)) return null;

        dir = Path.TrimEndingDirectorySeparator(dir);
        var folderName = Path.GetFileName(dir);

        const string tftBinary = "TFTClient-Win64-Shipping.exe";
        var tftExe = new[]
        {
            Path.Combine(dir, tftBinary),
            Path.Combine(dir, "Live", tftBinary),
            Path.Combine(dir, "Live", "Game", tftBinary)
        }.FirstOrDefault(File.Exists) ?? FindRiotBinary(dir, tftBinary);
        if (tftExe is not null)
        {
            return ("riot_tft", "tft", "聯盟戰棋 (Teamfight Tactics)", tftExe, "TFTClient-Win64-Shipping");
        }

        const string lolBinary = "League of Legends.exe";
        var lolGameExe = new[]
        {
            Path.Combine(dir, "Game", lolBinary),
            Path.Combine(dir, "Live", "Game", lolBinary)
        }.FirstOrDefault(File.Exists) ?? FindRiotBinary(dir, lolBinary);
        var lolClientExe = Path.Combine(dir, "LeagueClient.exe");
        if (lolGameExe is not null)
        {
            return ("riot_lol", "lol", "英雄聯盟 (League of Legends)", lolGameExe, "League of Legends");
        }
        if (File.Exists(lolClientExe))
        {
            return ("riot_lol", "lol", "英雄聯盟 (League of Legends)", lolClientExe, "League of Legends");
        }

        const string valorantBinary = "VALORANT-Win64-Shipping.exe";
        var valExe = new[]
        {
            Path.Combine(dir, "live", "ShooterGame", "Binaries", "Win64", valorantBinary),
            Path.Combine(dir, "ShooterGame", "Binaries", "Win64", valorantBinary)
        }.FirstOrDefault(File.Exists) ?? FindRiotBinary(dir, valorantBinary);
        if (valExe is not null)
        {
            return ("riot_valorant", "riot_valorant", "特戰英豪 (VALORANT)", valExe, "VALORANT-Win64-Shipping");
        }

        const string lorBinary = "LoR.exe";
        var lorExe = new[]
        {
            Path.Combine(dir, lorBinary),
            Path.Combine(dir, "Game", lorBinary),
            Path.Combine(dir, "Live", "Game", lorBinary)
        }.FirstOrDefault(File.Exists) ?? FindRiotBinary(dir, lorBinary);
        if (lorExe is not null)
        {
            return ("riot_lor", "riot_lor", "符文大地傳說 (LoR)", lorExe, "LoR");
        }

        var twoXko = Path.Combine(dir, "2XKO.exe");
        if (File.Exists(twoXko))
        {
            return ("riot_2xko", "riot_2xko", "2XKO", twoXko, "2XKO");
        }

        if (folderName.Equals("live", StringComparison.OrdinalIgnoreCase) ||
            folderName.Equals("game", StringComparison.OrdinalIgnoreCase)) return null;

        var fallbackExe = FindBestGameExecutable(dir, folderName, folderName, maxDepth: 4, riot: true);
        if (!string.IsNullOrWhiteSpace(fallbackExe))
        {
            if (GameProfile.TryResolveCanonicalRiotGame(null, fallbackExe) is { } canon)
            {
                return ($"riot_{canon.GameId}", canon.GameId, canon.DisplayName, fallbackExe, canon.CanonicalProcess);
            }
            var proc = Path.GetFileNameWithoutExtension(fallbackExe);
            var cleanId = $"riot_{Regex.Replace(folderName.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_')}";
            return (cleanId, cleanId, folderName, fallbackExe, proc);
        }

        return null;
    }

    private static string? FindRiotBinary(string dir, string binary) =>
        EnumerateExesBounded(dir, maxDepth: 4, riot: true)
            .FirstOrDefault(exe => Path.GetFileName(exe).Equals(binary, StringComparison.OrdinalIgnoreCase));

    private static bool IsExcludedRiotPath(string path) =>
        path.Split(['\\', '/']).Any(part => IsRiotUtilityName(part) ||
            part.Equals("DirectX", StringComparison.OrdinalIgnoreCase));

    private static bool IsRiotUtilityName(string name) =>
        name.Contains("Riot Client", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("RiotClientServices", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("RiotClientUx", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("RiotClient", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Vanguard", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("vgc", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("vgtray", StringComparison.OrdinalIgnoreCase);

    private static bool IsAlreadyAdded(
        string gameId,
        string exePath,
        string procName,
        IReadOnlyList<GameProfile> existingProfiles,
        HashSet<string> existingExePaths,
        HashSet<string> existingProcessNames)
    {
        return existingExePaths.Contains(NormalizeExecutablePath(exePath)) ||
               existingProcessNames.Contains(NormalizeProcessName(procName)) ||
               existingProfiles.Any(p => string.Equals(p.GameId, gameId, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeExecutablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        path = path.Trim().Trim('"');
        try { return Path.GetFullPath(path); }
        catch (ArgumentException) { return path; }
        catch (NotSupportedException) { return path; }
        catch (IOException) { return path; }
    }

    private static string NormalizeProcessName(string? name)
    {
        var fileName = Path.GetFileName(name?.Trim().Trim('"')) ?? string.Empty;
        return fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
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
                var content = File.ReadAllText(vdf, Encoding.UTF8);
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

    private static string? FindBestGameExecutable(string gameDir, string installDirName, string gameName, int maxDepth = 3, bool riot = false)
    {
        var candidates = new List<(string Path, long Size, int Score)>();

        try
        {
            var exes = EnumerateExesBounded(gameDir, maxDepth, riot);
            foreach (var exe in exes)
            {
                var fileName = Path.GetFileNameWithoutExtension(exe);
                if (fileName.Contains("crash", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith("_BE", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith("_UC", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith("_ZK", StringComparison.OrdinalIgnoreCase) ||
                    IgnoredExePrefixes.Any(p => fileName.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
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

    private static IEnumerable<string> EnumerateExesBounded(string dir, int maxDepth, bool riot, int currentDepth = 0)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        string[] files;
        string[] subDirs;
        try
        {
            files = Directory.GetFiles(dir, "*.exe", options);
            subDirs = currentDepth < maxDepth ? Directory.GetDirectories(dir, "*", options) : [];
        }
        catch (IOException) { yield break; }
        catch (UnauthorizedAccessException) { yield break; }

        foreach (var file in files)
        {
            if (!riot || !IsRiotUtilityName(Path.GetFileNameWithoutExtension(file))) yield return file;
        }
        foreach (var sub in subDirs)
        {
            if (riot && IsExcludedRiotPath(sub)) continue;
            foreach (var f in EnumerateExesBounded(sub, maxDepth, riot, currentDepth + 1))
            {
                yield return f;
            }
        }
    }
}
