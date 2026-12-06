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
        "code", "devenv", "rider64", "discord", "slack", "teams",
        "spotify", "vlc", "mpv", "obs64", "owlrec", "dwm",
        "applicationframehost", "shellexperiencehost", "searchhost", "taskmgr",
        "powershell", "pwsh", "cmd", "windowsterminal",
        // Screenshot & snipping utilities (Win+Shift+S, etc.)
        "screenclippinghost", "snippingtool", "screensketch", "snipaste",
        "sharex", "greenshot", "lightshot", "pixpin", "flameshot",
        // Windows shell overlays & system UI
        "startmenuexperiencehost", "shellhost", "lockapp", "logonui",
        "textinputhost", "searchapp", "searchui", "widgets", "systemsettings",
        "pickerhost", "credentialuibroker", "cortana", "phoneexperiencehost", "crossdeviceresume",
        // Overlays, remote desktop & players
        "gamebar", "gamebarftserver", "xboxgamebar", "nvidia overlay",
        "nvdisplay.container", "radeonsoftware", "overwolf", "rtss",
        "mstsc", "msrdc", "anydesk", "teamviewer", "powerpnt",
        "photos", "microsoft.photos", "video.ui", "potplayermini64", "potplayer", "mpc-hc64", "kodi",
        // Drawing, creative & editing software
        "krita", "clipstudiopaint", "photoshop", "gimp-2.10", "gimp-2.99", "inkscape",
        "paintdotnet", "sai", "sai2", "medibangpaintpro", "blender", "aseprite",
        "resolve", "figma"
    };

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
        var processes = Process.GetProcesses();
        try
        {
            // Keep sticky if current process is still alive.
            ActiveGameProcess? sticky;
            lock (_gate) { sticky = _current; }
            if (sticky is not null)
            {
                var stillAlive = processes.FirstOrDefault(p => p.Id == sticky.ProcessId);
                if (stillAlive is not null)
                {
                    var latestProfile = settings.GameProfiles.FirstOrDefault(g =>
                        !g.GameId.Equals("generic", StringComparison.OrdinalIgnoreCase) &&
                        (g.GameId.Equals(sticky.Profile.GameId, StringComparison.OrdinalIgnoreCase) ||
                         g.ProcessNames.Any(pn => string.Equals(Path.GetFileNameWithoutExtension(pn), sticky.ProcessName, StringComparison.OrdinalIgnoreCase))))
                        ?? settings.GameProfiles.FirstOrDefault(g => g.GameId.Equals(sticky.Profile.GameId, StringComparison.OrdinalIgnoreCase))
                        ?? sticky.Profile;
                    if (latestProfile.RecordingMode != RecordingMode.Disabled)
                    {
                        var hwnd = SafeGetWindowHandle(stillAlive);
                        return sticky with { Profile = latestProfile, MainWindowHandle = hwnd != IntPtr.Zero ? hwnd : sticky.MainWindowHandle };
                    }
                    return null;
                }
            }

            // 1. Check built-in and custom profiles in priority order (LoL -> Darktide -> custom).
            var orderedProfiles = settings.GameProfiles
                .Where(g => g.RecordingMode != RecordingMode.Disabled && g.ProcessNames.Count > 0)
                .OrderBy(g => g.GameId switch
                {
                    "lol" => 0,
                    "darktide" => 1,
                    _ => 2
                });

            foreach (var profile in orderedProfiles)
            {
                foreach (var procName in profile.ProcessNames)
                {
                    var cleanName = Path.GetFileNameWithoutExtension(procName);
                    var match = processes.FirstOrDefault(p =>
                        string.Equals(p.ProcessName, cleanName, StringComparison.OrdinalIgnoreCase));

                    if (match is not null)
                    {
                        return new ActiveGameProcess(
                            profile,
                            match.Id,
                            match.ProcessName,
                            SafeGetWindowHandle(match),
                            TryGetProcessExecutablePath(match.Id));
                    }
                }
            }

            // 2. Fallback: fullscreen foreground game detection under generic profile.
            var generic = settings.GameProfiles.FirstOrDefault(g => g.GameId == "generic");
            if (settings.AutoDetectFullscreenGames && generic is { RecordingMode: not RecordingMode.Disabled })
            {
                var fgHwnd = GetForegroundWindow();
                if (fgHwnd != IntPtr.Zero && _monitorLocator.IsWindowFullscreen(fgHwnd))
                {
                    GetWindowThreadProcessId(fgHwnd, out var pid);
                    if (pid > 0)
                    {
                        var fgProc = processes.FirstOrDefault(p => p.Id == (int)pid);
                        var exePath = fgProc is not null ? TryGetProcessExecutablePath(fgProc.Id) : null;
                        var alreadyKnownDisabled = fgProc is not null && settings.GameProfiles.Any(g =>
                            g.RecordingMode == RecordingMode.Disabled &&
                            (g.ProcessNames.Any(pn => string.Equals(Path.GetFileNameWithoutExtension(pn), fgProc.ProcessName, StringComparison.OrdinalIgnoreCase)) ||
                             (!string.IsNullOrWhiteSpace(exePath) && !string.IsNullOrWhiteSpace(g.ExecutablePath) &&
                              string.Equals(g.ExecutablePath, exePath, StringComparison.OrdinalIgnoreCase))));
                        if (fgProc is not null && !alreadyKnownDisabled && !IsExcludedGenericFullscreenProcess(fgProc.ProcessName, exePath))
                        {
                            if (_pendingFullscreenPid == fgProc.Id)
                            {
                                _pendingFullscreenHits++;
                            }
                            else
                            {
                                _pendingFullscreenPid = fgProc.Id;
                                _pendingFullscreenHits = 1;
                            }

                            if (_pendingFullscreenHits >= 2)
                            {
                                var customProfile = new GameProfile
                                {
                                    GameId = "generic",
                                    DisplayName = fgProc.ProcessName,
                                    ProcessNames = [fgProc.ProcessName],
                                    RecordingMode = generic.RecordingMode,
                                    IsBuiltIn = false,
                                    EventFilter = generic.EventFilter,
                                    PreRollSeconds = generic.PreRollSeconds,
                                    PostRollSeconds = generic.PostRollSeconds,
                                    ExecutablePath = exePath
                                };
                                return new ActiveGameProcess(
                                    customProfile,
                                    fgProc.Id,
                                    fgProc.ProcessName,
                                    fgHwnd,
                                    exePath);
                            }

                            return null;
                        }
                    }
                }
            }

            _pendingFullscreenPid = 0;
            _pendingFullscreenHits = 0;
            return null;
        }
        finally
        {
            foreach (var p in processes)
            {
                p.Dispose();
            }
        }
    }

    public static bool IsExcludedGenericFullscreenProcess(string? processName, string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(processName)) return true;
        var trimmed = processName.Trim();
        var cleanName = trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
        if (ExcludedFullscreenProcesses.Contains(cleanName)) return true;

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
