using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;

namespace OwlRec.App;

public partial class App : System.Windows.Application
{
    private static readonly IntPtr HWND_BROADCAST = new(0xffff);
    private Mutex? _instanceMutex;
    private string? _restartExecutable;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args is [var operation] && operation is "--install-tft-plugin" or "--remove-tft-plugin")
        {
            try
            {
                await OwlRecOrchestrator.ManageInstalledTftPluginAsync(operation == "--install-tft-plugin");
                Shutdown(0);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                Shutdown(1);
            }
            return;
        }

        // Match the WebView policy in Owl.Rec-owned native windows.
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent,
            new KeyEventHandler((_, key) =>
            {
                if (key.Key == Key.Tab && (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.None)
                    key.Handled = true;
            }));

        var paths = new AppPaths();
        _instanceMutex = new Mutex(true, "Global\\OwlRec_SingleInstance_Mutex", out var createdNew);
        if (!createdNew)
        {
#if DEBUG
            var language = new SettingsStore(paths).Load().Language;
            var message = language switch
            {
                "en" => "Owl.Rec is already running. Exit it from the system tray, then open this local test build again.",
                "zh-CN" => "Owl.Rec 已在运行。请从系统托盘退出，再打开本机测试版。",
                _ => "Owl.Rec 已在執行。請從系統匣結束程式，再開啟本機測試版。"
            };
            MessageBox.Show(message, "Owl.Rec", MessageBoxButton.OK, MessageBoxImage.Information);
#else
            if (OwlRec.App.MainWindow.WmShowOwlRec != 0)
            {
                PostMessage(HWND_BROADCAST, OwlRec.App.MainWindow.WmShowOwlRec, IntPtr.Zero, IntPtr.Zero);
            }
#endif
            Shutdown();
            return;
        }

        var startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        var mainWindow = new MainWindow(paths, startMinimized);
        MainWindow = mainWindow;

        if (!startMinimized)
        {
            mainWindow.Show();
        }
    }

    internal bool TryQueueRestart()
    {
        // Only relaunch this apphost, never a path or argument from the WebView.
        var executable = Environment.ProcessPath;
        if (executable is null || !System.IO.File.Exists(executable) ||
            !string.Equals(System.IO.Path.GetFileName(executable), "OwlRec.exe", StringComparison.OrdinalIgnoreCase))
            return false;
        _restartExecutable = executable;
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        _instanceMutex?.Dispose();
        base.OnExit(e);

        if (_restartExecutable is not { } executable) return;
        try
        {
            // New process takes the single-instance mutex only after cleanup.
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false
            });
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
}
