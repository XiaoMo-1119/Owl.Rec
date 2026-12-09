using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;

namespace OwlRec.App.Services;

public sealed class GameIconExtractor
{
    private readonly AppPaths _paths;
    private readonly ConcurrentDictionary<string, object> _locks = new(StringComparer.OrdinalIgnoreCase);

    public GameIconExtractor(AppPaths paths)
    {
        _paths = paths;
        Directory.CreateDirectory(_paths.GameIconsDir);
    }

    public string GetIconCachePath(string gameId)
    {
        var safe = SanitizeKey(gameId);
        return Path.Combine(_paths.GameIconsDir, $"{safe}.png");
    }

    public void PrimeProfiles(IEnumerable<GameProfile> profiles)
    {
        foreach (var profile in profiles)
        {
            if (string.Equals(profile.GameId, "generic", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                EnsureIconForGame(profile.GameId, profile.ExecutablePath, profile.ProcessNames, forceRefresh: false);
            }
            catch
            {
                // Ignore individual game locator failures.
            }
        }
    }

    public string? EnsureIconForGame(
        string gameId,
        string? explicitExePath,
        IEnumerable<string>? processNames,
        bool forceRefresh = false)
    {
        if (string.IsNullOrWhiteSpace(gameId) ||
            string.Equals(gameId, "all", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var cachePath = GetIconCachePath(gameId);
        var gate = _locks.GetOrAdd(gameId, _ => new object());
        lock (gate)
        {
            if (!forceRefresh && File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
            {
                return cachePath;
            }

            var exePath = ResolveExecutablePath(gameId, explicitExePath, processNames);
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                return File.Exists(cachePath) && new FileInfo(cachePath).Length > 0 ? cachePath : null;
            }

            if (ExtractExeIconToPng(exePath, cachePath))
            {
                return cachePath;
            }

            return File.Exists(cachePath) && new FileInfo(cachePath).Length > 0 ? cachePath : null;
        }
    }

    private static string? ResolveExecutablePath(
        string gameId,
        string? explicitExePath,
        IEnumerable<string>? processNames)
    {
        if (!string.IsNullOrWhiteSpace(explicitExePath) && File.Exists(explicitExePath))
        {
            return explicitExePath;
        }

        if (processNames is not null)
        {
            var runningPath = FindRunningProcessExe(processNames);
            if (!string.IsNullOrWhiteSpace(runningPath))
            {
                return runningPath;
            }
        }

        if (string.Equals(gameId, "lol", StringComparison.OrdinalIgnoreCase))
        {
            return LocateLeagueOfLegendsExe();
        }

        if (string.Equals(gameId, "darktide", StringComparison.OrdinalIgnoreCase))
        {
            return LocateDarktideExe();
        }

        return null;
    }

    private static string? FindRunningProcessExe(IEnumerable<string> processNames)
    {
        var targets = processNames
            .Select(n => Path.GetFileNameWithoutExtension(n))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (targets.Count == 0) return null;

        var processes = Process.GetProcesses();
        try
        {
            foreach (var proc in processes)
            {
                if (targets.Contains(proc.ProcessName))
                {
                    var path = GameDetectionManager.TryGetProcessExecutablePath(proc.Id);
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    {
                        return path;
                    }
                }
            }
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }

        return null;
    }

    private static string? LocateLeagueOfLegendsExe()
    {
        var candidates = new List<string>();

        try
        {
            var riotInstalls = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Riot Games",
                "RiotClientInstalls.json");

            if (File.Exists(riotInstalls))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(riotInstalls));
                if (doc.RootElement.TryGetProperty("associated_client", out var assoc) &&
                    assoc.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in assoc.EnumerateObject())
                    {
                        if (prop.Name.Contains("League of Legends", StringComparison.OrdinalIgnoreCase))
                        {
                            var dir = prop.Name.Replace('/', Path.DirectorySeparatorChar);
                            candidates.Add(Path.Combine(dir, "LeagueClient.exe"));
                            candidates.Add(Path.Combine(dir, "Game", "League of Legends.exe"));
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore malformed Riot metadata.
        }

        foreach (var drive in new[] { "C:\\", "D:\\", "E:\\", "F:\\" })
        {
            candidates.Add(Path.Combine(drive, "Riot Games", "League of Legends", "LeagueClient.exe"));
            candidates.Add(Path.Combine(drive, "Riot Games", "League of Legends", "Game", "League of Legends.exe"));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? LocateDarktideExe()
    {
        var steamRoots = new List<string>();

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steamPath = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                steamRoots.Add(steamPath.Replace('/', Path.DirectorySeparatorChar));
            }
        }
        catch
        {
            // Ignore registry errors.
        }

        var defaultSteam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        if (!steamRoots.Contains(defaultSteam, StringComparer.OrdinalIgnoreCase))
        {
            steamRoots.Add(defaultSteam);
        }

        var libraryRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamRoots)
        {
            if (Directory.Exists(root)) libraryRoots.Add(root);
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                try
                {
                    var text = File.ReadAllText(vdf);
                    foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                    {
                        var lib = m.Groups[1].Value.Replace("\\\\", "\\");
                        if (Directory.Exists(lib)) libraryRoots.Add(lib);
                    }
                }
                catch
                {
                    // Ignore parse issues.
                }
            }
        }

        foreach (var lib in libraryRoots)
        {
            var gameExe = Path.Combine(lib, "steamapps", "common", "Warhammer 40,000 DARKTIDE", "binaries", "Darktide.exe");
            if (File.Exists(gameExe)) return gameExe;

            var launcherExe = Path.Combine(lib, "steamapps", "common", "Warhammer 40,000 DARKTIDE", "launcher", "Launcher.exe");
            if (File.Exists(launcherExe)) return launcherExe;
        }

        return null;
    }

    private static bool ExtractExeIconToPng(string exePath, string outputPngPath)
    {
        Bitmap? iconBmp = null;

        foreach (var desiredSize in new[] { 64, 48, 32 })
        {
            var hIcons = new IntPtr[1];
            var iconIds = new uint[1];
            var count = PrivateExtractIconsW(exePath, 0, desiredSize, desiredSize, hIcons, iconIds, 1, 0);
            if (count > 0 && hIcons[0] != IntPtr.Zero)
            {
                try
                {
                    using var icon = Icon.FromHandle(hIcons[0]);
                    iconBmp = icon.ToBitmap();
                    break;
                }
                finally
                {
                    DestroyIcon(hIcons[0]);
                }
            }
        }

        if (iconBmp is null)
        {
            using var assoc = Icon.ExtractAssociatedIcon(exePath);
            if (assoc is not null)
            {
                iconBmp = assoc.ToBitmap();
            }
        }

        if (iconBmp is null) return false;

        try
        {
            using var canvas = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(iconBmp, 0, 0, 64, 64);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(outputPngPath)!);
            var tmp = outputPngPath + ".tmp";
            canvas.Save(tmp, ImageFormat.Png);
            File.Move(tmp, outputPngPath, overwrite: true);
            return true;
        }
        finally
        {
            iconBmp.Dispose();
        }
    }

    private static string SanitizeKey(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = raw.Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray();
        return new string(chars);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint PrivateExtractIconsW(
        string lpszFile,
        int nIconIndex,
        int cxIcon,
        int cyIcon,
        [Out] IntPtr[] phicon,
        [Out] uint[] piconid,
        uint nIcons,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
