using System.Diagnostics;
using System.Runtime.InteropServices;
using OwlRec.Core.Capture;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record ActiveGameProcess(
    GameProfile Profile,
    int ProcessId,
    string ProcessName,
    IntPtr MainWindowHandle,
    string? ExecutablePath = null
);

public sealed class GameDetectionManager : IAsyncDisposable
{
    private static readonly HashSet<string> ExcludedFullscreenProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // Browsers & dev tools
        "explorer", "chrome", "msedge", "firefox", "brave", "opera",
        "code", "devenv", "rider64", "discord", "slack", "teams", "ms-teams",
        "spotify", "vlc", "mpv", "obs64", "recowl", "owlrec", "owl.rec", "dwm",
        "applicationframehost", "shellexperiencehost", "searchhost", "taskmgr",
        "powershell", "pwsh", "cmd", "windowsterminal",
        // AI assistants, notes & chat desktop apps
        "chatgpt", "claude", "copilot", "perplexity", "cursor", "notion", "obsidian",
        "wechat", "weixin", "line", "telegram", "qq", "tim", "lark", "feishu", "zoom",
        "msedgewebview2", "webview2",
        // Game launchers & client UI shells (avoid confusing launchers/clients with actual match binaries)
        "leagueclient", "leagueclientux", "leagueclientuxrender",
        "riotclientservices", "riotclientux", "riotclientuxrender", "riot client",
        "steam", "steamwebhelper", "epicgameslauncher", "battle.net", "ubisoftconnect",
        "eadesktop", "gog galaxy", "playnite.desktopapp", "xboxpcapp", "winstore.app",
        // Screenshot & snipping utilities (Win+Shift+S, etc.)
        "screenclippinghost", "snippingtool", "screensketch", "snipaste",
        "sharex", "greenshot", "lightshot", "pixpin", "flameshot",
        // Windows shell overlays, productivity & system UI
        "startmenuexperiencehost", "shellhost", "lockapp", "logonui",
        "textinputhost", "searchapp", "searchui", "widgets", "systemsettings",
        "pickerhost", "credentialuibroker", "cortana", "phoneexperiencehost", "crossdeviceresume",
        "mspaint", "notepad", "calc", "calculatorapp", "winword", "excel", "onenote",
        "outlook", "olk", "thunderbird", "foxmail", "everything", "qbittorrent", "utorrent",
        "bitcomet", "idman", "7zfm", "winrar", "bandizip",
        // Overlays, hardware utilities, wallpapers & players
        "gamebar", "gamebarftserver", "xboxgamebar", "nvidia overlay",
        "nvdisplay.container", "radeonsoftware", "overwolf", "rtss",
        "hwinfo64", "cpuz", "gpuz", "msiafterburner", "icue", "lghub", "lghub_agent",
        "armourycrate", "synapse3", "wallpaper32", "wallpaper64", "lively", "translucenttb", "powertoys",
        "mstsc", "msrdc", "anydesk", "teamviewer", "powerpnt",
        "photos", "microsoft.photos", "video.ui", "potplayermini64", "potplayer", "mpc-hc64", "kodi",
        // Drawing, creative & editing software
        "krita", "clipstudiopaint", "photoshop", "gimp-2.10", "gimp-2.99", "inkscape",
        "paintdotnet", "sai", "sai2", "medibangpaintpro", "blender", "aseprite",
        "resolve", "figma",
        // BattlEye & anti-cheat bootstrappers / launch helpers (never record wrapper stubs)
        "tslgame_be", "tslgame_uc", "tslgame_zk", "execpubg", "rainbowsix_be",
        "beservice", "bedaisy", "start_protected_game"
    };

    internal sealed record ProcessSnapshot(int ProcessId, string ProcessName, IntPtr MainWindowHandle, string? ExecutablePath = null);

    private readonly MonitorLocator _monitorLocator;
    private readonly Func<AppSettings> _getSettings;
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private Task? _scanTask;
    private ActiveGameProcess? _current;
    private int _pendingFullscreenPid;
    private int _pendingFullscreenHits;

    public ActiveGameProcess? CurrentGame
    {
        get { lock (_gate) return _current; }
    }

    public event Action<ActiveGameProcess>? GameStarted;
    public event Action<ActiveGameProcess>? GameExited;

    public GameDetectionManager(MonitorLocator monitorLocator, Func<AppSettings> getSettings)
    {
        _monitorLocator = monitorLocator;
        _getSettings = getSettings;
    }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _scanTask = Task.Run(() => ScanLoopAsync(_cts.Token), CancellationToken.None);
    }

    private async Task ScanLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var settings = _getSettings();
                var detected = DetectRunningGame(settings);
                // Games often create their window several seconds after the process starts.
                // Leave a new PID pending for the next scan, but keep a minimized game attached.
                if (settings.CaptureSource == CaptureSourceMode.GameWindowWgc && detected is not null &&
                    detected.ProcessId != CurrentGame?.ProcessId)
                {
                    var hwnd = WgcWindowCapture.ResolveBestWindowHandle(detected.ProcessId, detected.MainWindowHandle);
                    detected = hwnd == IntPtr.Zero ? null : detected with { MainWindowHandle = hwnd };
                }

                ActiveGameProcess? previous;
                bool changed = false;

                lock (_gate)
                {
                    previous = _current;
                    var isGenericToAutoSamePid =
                        previous is not null &&
                        detected is not null &&
                        previous.ProcessId == detected.ProcessId &&
                        string.Equals(previous.Profile.GameId, "generic", StringComparison.OrdinalIgnoreCase);

                    if (previous?.ProcessId != detected?.ProcessId ||
                        (!isGenericToAutoSamePid && previous?.Profile.GameId != detected?.Profile.GameId))
                    {
                        _current = detected;
                        changed = true;
                    }
                    else if (detected is not null && previous is not null)
                    {
                        _current = detected;
                    }
                }

                if (changed)
                {
                    if (previous is not null)
                    {
                        GameExited?.Invoke(previous);
                    }
                    if (detected is not null)
                    {
                        GameStarted?.Invoke(detected);
                    }
                }
            }
            catch
            {
                // Keep scanner resilient against protected process access exceptions.
            }

            try
            {
                await Task.Delay(2000, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private ActiveGameProcess? DetectRunningGame(AppSettings settings)
    {
        ActiveGameProcess? sticky;
        lock (_gate) { sticky = _current; }

        if (sticky is not null && TryFastPathSticky(settings, sticky, out var fastResult))
        {
            return fastResult;
        }

        var processes = Process.GetProcesses();
        try
        {
            // Defer MainWindowHandle resolution until a single matching game process is selected.
            var snapshots = processes
                .Select(p => new ProcessSnapshot(p.Id, p.ProcessName, IntPtr.Zero))
                .ToList();

            var fgHwnd = GetForegroundWindow();
            int? fgFullscreenPid = null;
            if (fgHwnd != IntPtr.Zero && _monitorLocator.IsWindowFullscreen(fgHwnd))
            {
                GetWindowThreadProcessId(fgHwnd, out var pid);
                if (pid > 0) fgFullscreenPid = (int)pid;
            }

            return DetectFromSnapshots(
                settings,
                snapshots,
                sticky,
                fgHwnd,
                fgFullscreenPid,
                ref _pendingFullscreenPid,
                ref _pendingFullscreenHits,
                TryGetProcessExecutablePath,
                SafeGetWindowHandleByPid);
        }
        finally
        {
            foreach (var p in processes)
            {
                p.Dispose();
            }
        }
    }

    private bool TryFastPathSticky(AppSettings settings, ActiveGameProcess sticky, out ActiveGameProcess? result)
    {
        result = null;
        if (IsAutoOrGenericId(sticky.Profile.GameId))
        {
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(sticky.ProcessId);
            if (!string.Equals(proc.ProcessName, sticky.ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            try
            {
                if (proc.HasExited) return false;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Protected anti-cheat processes may reject exit-code queries despite still running.
            }

            var latestProfile = MatchLatestProfile(settings, sticky.ProcessName, sticky.Profile);
            if (latestProfile.RecordingMode == RecordingMode.Disabled && !ShouldProbeTftViaLol(settings, latestProfile))
            {
                result = null;
                return true;
            }

            var hwnd = sticky.MainWindowHandle != IntPtr.Zero && IsWindow(sticky.MainWindowHandle)
                ? sticky.MainWindowHandle
                : SafeGetWindowHandle(proc);

            result = sticky with
            {
                Profile = latestProfile,
                MainWindowHandle = hwnd != IntPtr.Zero ? hwnd : sticky.MainWindowHandle
            };
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool IsAutoOrGenericId(string? id) =>
        string.IsNullOrWhiteSpace(id) ||
        id.Equals("generic", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("auto_", StringComparison.OrdinalIgnoreCase);

    private static bool ShouldProbeTftViaLol(AppSettings settings, GameProfile g) =>
        string.Equals(g.GameId, "lol", StringComparison.OrdinalIgnoreCase) &&
        settings.GameProfiles.Any(t =>
            string.Equals(t.GameId, "tft", StringComparison.OrdinalIgnoreCase) &&
            t.RecordingMode != RecordingMode.Disabled);

    private static GameProfile MatchLatestProfile(AppSettings settings, string processName, GameProfile fallback) =>
        settings.GameProfiles.FirstOrDefault(g =>
            !g.GameId.Equals("generic", StringComparison.OrdinalIgnoreCase) &&
            (g.GameId.Equals(fallback.GameId, StringComparison.OrdinalIgnoreCase) ||
             g.ProcessNames.Any(pn => string.Equals(Path.GetFileNameWithoutExtension(pn), processName, StringComparison.OrdinalIgnoreCase))))
        ?? settings.GameProfiles.FirstOrDefault(g => g.GameId.Equals(fallback.GameId, StringComparison.OrdinalIgnoreCase))
        ?? fallback;

    internal static ActiveGameProcess? DetectFromSnapshots(
        AppSettings settings,
        IReadOnlyList<ProcessSnapshot> processes,
        ActiveGameProcess? sticky,
        IntPtr fgHwnd,
        int? fgFullscreenPid,
        ref int pendingFullscreenPid,
        ref int pendingFullscreenHits,
        Func<int, string?>? resolveExecutablePath = null,
        Func<int, IntPtr>? resolveWindowHandle = null)
    {
        static int ProfilePriority(GameProfile g) => g.GameId.ToLowerInvariant() switch
        {
            "lol" => 0,
            "tft" => 1,
            "riot_valorant" => 2,
            "riot_lor" => 3,
            "apex_legends" => 4,
            "overwatch2" => 5,
            "cs2" => 6,
            "pubg" => 7,
            "r6_siege" => 8,
            "darktide" => 9,
            _ when !g.GameId.StartsWith("auto_", StringComparison.OrdinalIgnoreCase) => 10,
            _ => 11
        };

        ActiveGameProcess? MatchConfiguredProfile(bool excludeAutoProfiles)
        {
            var orderedProfiles = settings.GameProfiles
                .Where(g => (g.RecordingMode != RecordingMode.Disabled || ShouldProbeTftViaLol(settings, g)) &&
                            g.ProcessNames.Count > 0 &&
                            (!excludeAutoProfiles || !IsAutoOrGenericId(g.GameId)))
                .OrderBy(ProfilePriority);

            foreach (var profile in orderedProfiles)
            {
                foreach (var procName in profile.ProcessNames)
                {
                    var cleanName = Path.GetFileNameWithoutExtension(procName);
                    var matchingProcs = processes
                        .Where(p => string.Equals(p.ProcessName, cleanName, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (matchingProcs.Count == 0) continue;

                    ActiveGameProcess? fallbackCandidate = null;
                    ActiveGameProcess? windowedCandidate = null;

                    foreach (var match in matchingProcs)
                    {
                        var exe = match.ExecutablePath ?? resolveExecutablePath?.Invoke(match.ProcessId);
                        if (IsAutoOrGenericId(profile.GameId) && IsExcludedGenericFullscreenProcess(match.ProcessName, exe))
                        {
                            continue;
                        }

                        var hwnd = match.MainWindowHandle != IntPtr.Zero
                            ? match.MainWindowHandle
                            : resolveWindowHandle?.Invoke(match.ProcessId) ?? IntPtr.Zero;

                        var candidate = new ActiveGameProcess(
                            profile,
                            match.ProcessId,
                            match.ProcessName,
                            hwnd,
                            exe);

                        // Prefer the active foreground fullscreen PID when multiple instances share a process name
                        if (fgFullscreenPid.HasValue && match.ProcessId == fgFullscreenPid.Value)
                        {
                            return candidate;
                        }

                        if (hwnd != IntPtr.Zero && windowedCandidate is null)
                        {
                            windowedCandidate = candidate;
                        }
                        fallbackCandidate ??= candidate;
                    }

                    if (windowedCandidate is not null) return windowedCandidate;
                    if (fallbackCandidate is not null) return fallbackCandidate;
                }
            }

            return null;
        }

        // Check if current sticky process is still alive (and not preempted by a known configured game).
        if (sticky is not null)
        {
            var stillAlive = processes.FirstOrDefault(p => p.ProcessId == sticky.ProcessId);
            if (stillAlive is not null)
            {
                var stickyExe = sticky.ExecutablePath ?? stillAlive.ExecutablePath ?? resolveExecutablePath?.Invoke(stillAlive.ProcessId);
                var latestProfile = MatchLatestProfile(settings, sticky.ProcessName, sticky.Profile);

                var stickyIsAutoOrGeneric = IsAutoOrGenericId(latestProfile.GameId);
                if (stickyIsAutoOrGeneric && IsExcludedGenericFullscreenProcess(sticky.ProcessName, stickyExe))
                {
                    sticky = null;
                }
                else if (latestProfile.RecordingMode == RecordingMode.Disabled && !ShouldProbeTftViaLol(settings, latestProfile))
                {
                    return null;
                }
                else
                {
                    if (stickyIsAutoOrGeneric)
                    {
                        var preemptingKnownGame = MatchConfiguredProfile(excludeAutoProfiles: true);
                        if (preemptingKnownGame is not null &&
                            (fgFullscreenPid != sticky.ProcessId || preemptingKnownGame.ProcessId == fgFullscreenPid))
                        {
                            pendingFullscreenPid = 0;
                            pendingFullscreenHits = 0;
                            return preemptingKnownGame;
                        }
                    }

                    // If current process is an unconfirmed generic/auto detection and user switched to another fullscreen game, allow preemption after 2 hits.
                    if (stickyIsAutoOrGeneric &&
                        !latestProfile.ModeConfirmed &&
                        fgFullscreenPid is int fgPid &&
                        fgPid != sticky.ProcessId)
                    {
                        var preemptingFg = TryDetectFullscreenFallback(
                            settings,
                            processes,
                            fgHwnd,
                            fgPid,
                            ref pendingFullscreenPid,
                            ref pendingFullscreenHits,
                            resolveExecutablePath,
                            resolveWindowHandle);
                        if (preemptingFg is not null)
                        {
                            return preemptingFg;
                        }
                    }

                    var hwnd = stillAlive.MainWindowHandle;
                    if (hwnd == IntPtr.Zero)
                    {
                        hwnd = sticky.MainWindowHandle != IntPtr.Zero &&
                               (resolveWindowHandle is null || IsWindow(sticky.MainWindowHandle))
                            ? sticky.MainWindowHandle
                            : resolveWindowHandle?.Invoke(stillAlive.ProcessId) ?? IntPtr.Zero;
                    }
                    return sticky with
                    {
                        Profile = latestProfile,
                        MainWindowHandle = hwnd != IntPtr.Zero ? hwnd : sticky.MainWindowHandle,
                        ExecutablePath = stickyExe
                    };
                }
            }
        }

        // 1. Check built-in, scanned, and custom profiles in priority order.
        var configuredMatch = MatchConfiguredProfile(excludeAutoProfiles: false);
        if (configuredMatch is not null)
        {
            pendingFullscreenPid = 0;
            pendingFullscreenHits = 0;
            return configuredMatch;
        }

        // 2. Fallback: fullscreen foreground game detection under generic profile.
        if (fgFullscreenPid is int fallbackFgPid)
        {
            var fgDetected = TryDetectFullscreenFallback(
                settings,
                processes,
                fgHwnd,
                fallbackFgPid,
                ref pendingFullscreenPid,
                ref pendingFullscreenHits,
                resolveExecutablePath,
                resolveWindowHandle);
            if (fgDetected is not null)
            {
                return fgDetected;
            }
            return null;
        }

        pendingFullscreenPid = 0;
        pendingFullscreenHits = 0;
        return null;
    }

    private static ActiveGameProcess? TryDetectFullscreenFallback(
        AppSettings settings,
        IReadOnlyList<ProcessSnapshot> processes,
        IntPtr fgHwnd,
        int fgPid,
        ref int pendingFullscreenPid,
        ref int pendingFullscreenHits,
        Func<int, string?>? resolveExecutablePath,
        Func<int, IntPtr>? resolveWindowHandle = null)
    {
        var generic = settings.GameProfiles.FirstOrDefault(g => g.GameId == "generic");
        if (!settings.AutoDetectFullscreenGames || generic is not { RecordingMode: not RecordingMode.Disabled })
        {
            pendingFullscreenPid = 0;
            pendingFullscreenHits = 0;
            return null;
        }

        var fgProc = processes.FirstOrDefault(p => p.ProcessId == fgPid);
        if (fgProc is null)
        {
            pendingFullscreenPid = 0;
            pendingFullscreenHits = 0;
            return null;
        }

        var exePath = fgProc.ExecutablePath ?? resolveExecutablePath?.Invoke(fgProc.ProcessId);
        var canonGame = GameProfile.TryResolveCanonicalGame(fgProc.ProcessName, exePath);
        var alreadyKnownDisabled = settings.GameProfiles.Any(g =>
            g.RecordingMode == RecordingMode.Disabled &&
            ((canonGame is { } canon && string.Equals(g.GameId, canon.GameId, StringComparison.OrdinalIgnoreCase)) ||
             g.ProcessNames.Any(pn => string.Equals(Path.GetFileNameWithoutExtension(pn), fgProc.ProcessName, StringComparison.OrdinalIgnoreCase)) ||
             (!string.IsNullOrWhiteSpace(exePath) && !string.IsNullOrWhiteSpace(g.ExecutablePath) &&
              string.Equals(g.ExecutablePath, exePath, StringComparison.OrdinalIgnoreCase))));

        if (alreadyKnownDisabled || IsExcludedGenericFullscreenProcess(fgProc.ProcessName, exePath))
        {
            pendingFullscreenPid = 0;
            pendingFullscreenHits = 0;
            return null;
        }

        if (pendingFullscreenPid == fgProc.ProcessId)
        {
            pendingFullscreenHits++;
        }
        else
        {
            pendingFullscreenPid = fgProc.ProcessId;
            pendingFullscreenHits = 1;
        }

        if (pendingFullscreenHits < 2)
        {
            return null;
        }

        var customProfile = new GameProfile
        {
            GameId = canonGame?.GameId ?? "generic",
            DisplayName = canonGame?.DisplayName ?? fgProc.ProcessName,
            ProcessNames = canonGame is not null ? [.. canonGame.Value.CanonicalProcesses] : [fgProc.ProcessName],
            RecordingMode = canonGame is not null ? RecordingMode.ReplayBufferAndHighlights : generic.RecordingMode,
            IsBuiltIn = false,
            EventFilter = generic.EventFilter,
            PreRollSeconds = generic.PreRollSeconds,
            PostRollSeconds = generic.PostRollSeconds,
            ExecutablePath = exePath
        };
        var resolvedHwnd = fgHwnd != IntPtr.Zero
            ? fgHwnd
            : (fgProc.MainWindowHandle != IntPtr.Zero
                ? fgProc.MainWindowHandle
                : resolveWindowHandle?.Invoke(fgProc.ProcessId) ?? IntPtr.Zero);
        return new ActiveGameProcess(
            customProfile,
            fgProc.ProcessId,
            fgProc.ProcessName,
            resolvedHwnd,
            exePath);
    }

    public static bool IsExcludedGenericFullscreenProcess(string? processName, string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(processName)) return true;
        var trimmed = processName.Trim();
        var cleanName = trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
        if (ExcludedFullscreenProcesses.Contains(cleanName) ||
            cleanName.StartsWith("ChatGPT", StringComparison.OrdinalIgnoreCase) ||
            cleanName.StartsWith("LeagueClient", StringComparison.OrdinalIgnoreCase) ||
            cleanName.StartsWith("RiotClient", StringComparison.OrdinalIgnoreCase) ||
            cleanName.EndsWith("_BE", StringComparison.OrdinalIgnoreCase) ||
            cleanName.EndsWith("_UC", StringComparison.OrdinalIgnoreCase) ||
            cleanName.EndsWith("_ZK", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(winDir))
            {
                var winPrefix = winDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (executablePath.StartsWith(winPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (executablePath.Contains(@"\OpenAI.ChatGPT-Desktop", StringComparison.OrdinalIgnoreCase) ||
                executablePath.Contains(@"\ChatGPT\", StringComparison.OrdinalIgnoreCase) ||
                executablePath.Contains(@"\Riot Client\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static IntPtr SafeGetWindowHandle(Process proc)
    {
        try
        {
            return proc.MainWindowHandle;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private static IntPtr SafeGetWindowHandleByPid(int processId)
    {
        try
        {
            using var proc = Process.GetProcessById(processId);
            var main = proc.MainWindowHandle;
            var best = WgcWindowCapture.ResolveBestWindowHandle(processId, main);
            return best != IntPtr.Zero ? best : main;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    public static string? TryGetProcessExecutablePath(int processId)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            var size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString() : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, System.Text.StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            if (_scanTask is not null)
            {
                try { await _scanTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            }
            _cts.Dispose();
            _cts = null;
        }
    }
}
