using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace OwlRec.Plugin.TftAugments;

/// <summary>An optional desktop capability discovered by the host. Older hosts do not call it.</summary>
public static class TftSmitchPlannerExtension
{
    private static readonly HttpClient CatalogHttp = new() { Timeout = TimeSpan.FromSeconds(5) };
    private const string CatalogUrl = "https://www.chokomkp.com/data/s19/site-data.json";
    private static PlannerWindow? _window;
    private static TftPlanCatalog? _catalog;
    private static DateTimeOffset _catalogAt;
    private static readonly TimeSpan CatalogLifetime = TimeSpan.FromHours(6);
    private static TftPlanSearch? _savedPlan;
    private static CancellationTokenSource? _preparation;
    private static int _request;

    // Describe the optional tool without the host shipping any feature-specific presentation.
    public static string[] Describe(string? language)
    {
        var lang = language == "en" ? 2 : language == "zh-CN" ? 1 : 0;
        return [Ui["title"][lang], Ui["settingsHint"][lang]];
    }

    // Null clipboard delegate means recall only. This method cannot request clipboard access on its own.
    public static void Open(Func<string?>? readClipboard, Func<bool> canPrepare, string? language, bool toggle)
    {
        if (toggle && _window is not null) { _window.Close(); return; }
        if (DateTimeOffset.UtcNow - _catalogAt >= CatalogLifetime) _savedPlan = null;
        var lang = language == "en" ? 2 : language == "zh-CN" ? 1 : 0;
        CancelPreparation();
        if (_window is null)
        {
            _window = new PlannerWindow();
            _window.Closed += (_, _) =>
            {
                _window = null;
                CancelPreparation();
            };
            _window.Show();
            _window.PlaceOnCursorMonitor();
        }

        if (readClipboard is null)
        {
            Present(lang, _savedPlan is null ? "prepare" : "recall", _savedPlan);
            return;
        }

        string? code;
        try { code = readClipboard(); }
        catch (OperationCanceledException)
        {
            Present(lang, _savedPlan is null ? "prepare" : "recall", _savedPlan);
            return;
        }
        catch (COMException) { Present(lang, "clipboardBusy", null); return; }
        catch (ExternalException) { Present(lang, "clipboardBusy", null); return; }

        var decoded = TftSmitchPlannerLogic.Decode(code);
        if (decoded.Error != TftPlanImportError.None)
        {
            Present(lang, decoded.Error == TftPlanImportError.WrongSet ? "wrongSet" : "invalid", null);
            return;
        }
        Present(lang, "working", null);
        var cts = _preparation = new CancellationTokenSource();
        // Only parsed unit IDs cross the async boundary, never raw clipboard text.
        _ = PrepareAsync(decoded.Codes, canPrepare, lang, _request, cts.Token);
    }

    public static void Clear()
    {
        CancelPreparation();
        _savedPlan = null;
        _window?.Close();
    }

    private static void CancelPreparation()
    {
        ++_request;
        _preparation?.Cancel();
        _preparation?.Dispose();
        _preparation = null;
    }

    private static async Task PrepareAsync(int[] codes, Func<bool> canPrepare, int lang, int request, CancellationToken ct)
    {
        try
        {
            var catalog = _catalog;
            if (catalog is null || DateTimeOffset.UtcNow - _catalogAt >= CatalogLifetime)
            {
                // No clipboard text or unit identifiers are ever included in the URL or request.
                // This small, public static catalog request only follows an explicit planning action.
                using var response = await CatalogHttp.GetAsync(CatalogUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(7));
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var buffer = new MemoryStream();
                var bytes = new byte[32768];
                for (int n; (n = await stream.ReadAsync(bytes, timeout.Token)) != 0;)
                {
                    if (buffer.Length + n > 24_000_000) throw new InvalidDataException("Static catalog is too large");
                    await buffer.WriteAsync(bytes.AsMemory(0, n), timeout.Token);
                }
                var json = System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                catalog = await Task.Run(() => TftPlanCatalog.Read(json), ct);
                _catalog = catalog;
                _catalogAt = DateTimeOffset.UtcNow;
            }

            var input = TftSmitchPlannerLogic.Resolve(codes, catalog);
            if (request != _request || ct.IsCancellationRequested) return;
            if (input.Error != TftPlanImportError.None)
            {
                Present(lang, input.Error switch
                {
                    TftPlanImportError.AmbiguousUnit => "ambiguous",
                    TftPlanImportError.UnknownUnit => "unknown",
                    TftPlanImportError.WrongSet => "wrongSet",
                    _ => "invalid"
                }, null);
                return;
            }

            if (!canPrepare()) { Present(lang, _savedPlan is null ? "prepare" : "recall", _savedPlan); return; }
            var plan = await Task.Run(() => TftSmitchPlannerLogic.Find(catalog, input.Units, ct), ct);
            if (request != _request || ct.IsCancellationRequested) return;
            if (!canPrepare()) { Present(lang, _savedPlan is null ? "prepare" : "recall", _savedPlan); return; }
            if (plan.Options.Length > 0) _savedPlan = plan;
            Present(lang, plan.Options.Length > 0 ? "ready" : plan.BudgetReached ? "budget" : "none", plan);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            // Do not leak inputs, network responses, or clipboard contents to diagnostics.
            if (request == _request && !ct.IsCancellationRequested) Present(lang, "catalog", null);
        }
    }

    private static void Present(int lang, string state, TftPlanSearch? plan) => _window?.Populate(lang, state, plan);

    private static readonly Dictionary<string, string[]> Ui = new()
    {
        ["title"] = ["斯米奇解鎖規劃", "斯米奇解锁规划", "Smeech unlock planner"],
        ["settingsHint"] = ["賽前複製陣容碼，再按開啟或使用快捷鍵。對局中只顯示先前的方案，不讀剪貼簿。", "赛前复制阵容码，再点击打开或使用快捷键。对局中只显示先前的方案，不读剪贴板。", "Copy a team code before playing, then open the planner or use its shortcut. During a match it only shows your earlier plan without reading the clipboard."],
        ["close"] = ["關閉", "关闭", "Close"],
        ["prepare"] = ["尚未準備方案。請在對局開始前複製 S19 陣容碼，再開啟規劃器。", "尚未准备方案。请在对局开始前复制 S19 阵容码，再打开规划器。", "No prepared plan. Copy a Set 19 team code and open the planner before entering a match."],
        ["recall"] = ["顯示賽前準備的方案。對局中不讀取剪貼簿、不重新計算。", "显示赛前准备的方案。对局中不读取剪贴板、不重新计算。", "Showing the pre-match plan. No clipboard access or recalculation during the match."],
        ["clipboardBusy"] = ["暫時讀不到剪貼簿。請重新複製後再試。", "暂时无法读取剪贴板。请重新复制后再试。", "The clipboard is temporarily unavailable. Copy again and retry."],
        ["invalid"] = ["沒有讀到正確的陣容碼。請只複製遊戲的完整陣容碼。", "没有读到正确的阵容码。请只复制游戏的完整阵容码。", "No valid team code found. Copy only the entire team code from the game."],
        ["wrongSet"] = ["這個陣容碼不是 S19。", "这个阵容码不是 S19。", "This team code is not for Set 19."],
        ["unknown"] = ["陣容碼包含資料表不認得的棋子，沒有猜測。", "阵容码包含数据表不认识的棋子，没有猜测。", "The code includes an unknown champion. No guess was made."],
        ["ambiguous"] = ["陣容碼有棋子共用同一代號，無法確認是哪一隻。", "阵容码中有棋子共用代号，无法确定是哪一只。", "The code has an ambiguous champion ID and cannot be verified."],
        ["working"] = ["正在建立賽前方案…", "正在建立赛前方案…", "Preparing the pre-match plan…"],
        ["catalog"] = ["暫時無法取得已驗證的 S19 19.1 公開棋子資料，請稍後再試。", "暂时无法取得已验证的 S19 19.1 公开棋子数据，请稍后再试。", "Verified Set 19, patch 19.1 data is unavailable. Try again later."],
        ["ready"] = ["賽前方案已準備。結果按更動棋子數、再按新增棋子原價排序。", "赛前方案已准备。结果按更动棋子数，再按新增棋子原价排序。", "Pre-match plan ready. Options are ranked by roster changes, then by base buy cost."],
        ["none"] = ["在最多三次更動內，找不到能驗證的方案；不代表這套一定不能解鎖。", "在最多三次更动内，找不到能验证的方案；不代表这套一定不能解锁。", "No verified solution within three edits. This does not prove there is no solution."],
        ["budget"] = ["搜尋達到上限，尚未找到可驗證的方案。", "搜索达到上限，尚未找到可验证的方案。", "Search limit reached before a verified option was found."],
        ["partial"] = ["已找到方案，但未完整搜尋所有同等更動，不能保證最便宜。", "已找到方案，但未完整搜索同等更动，不能保证最便宜。", "A verified option was found, but the search could not confirm it is the cheapest."],
        ["omit"] = ["尚未解鎖的斯米奇不列入計算。", "尚未解锁的斯米奇不计入计算。", "Smeech is excluded before being unlocked."],
        ["assumptions"] = ["S19 19.1｜9 級上陣同時啟動 9 個非獨有羈絆，戰鬥結束後解鎖。每位棋子按一星計，不假設轉職或合作選項；保留輸入的限定棋子，需已解鎖。", "S19 19.1｜9 级上阵同时激活 9 个非独有羁绊，战斗结束后解锁。每位棋子按一星计，不假设转职或合作选项；保留输入的限定棋子，需已解锁。", "Set 19 patch 19.1: field 9 active non-unique traits in combat at level 9; unlocks after combat. Assumes one star per champion, no emblems or collaboration choices; locked champions in the code must already be unlocked."],
        ["add"] = ["加上", "加上", "Add"], ["remove"] = ["換下", "换下", "Remove"],
        ["noChange"] = ["不用換棋", "无需换棋", "No roster changes"],
        ["units"] = ["棋盤", "棋盘", "Board"],
        ["traits"] = ["啟動羈絆", "激活羁绊", "Active traits"],
        ["option"] = ["方案", "方案", "Option"],
        ["data"] = ["棋子資料：巧克力TFT研究室", "棋子数据：巧克力TFT研究室", "Champion data: Choko TFT Lab"],
    };

    private sealed class PlannerWindow : Window
    {
        private static readonly Brush Ink = Brush("#E8E8E8"), Accent = Brush("#82DBF7"), Muted = Brush("#9B9C9E"),
            Panel = Brush("#151927"), Purple = Brush("#A6B0F2");
        private readonly StackPanel _body = new() { Margin = new Thickness(16) };

        internal PlannerWindow()
        {
            Width = 480; Height = 490; MinHeight = 280;
            Background = Brush("#0B0E17");
            Foreground = Ink;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;
            ShowInTaskbar = false;
            Topmost = true;
            var area = SystemParameters.WorkArea;
            Width = Math.Min(480, area.Width - 20);
            Height = Math.Min(490, area.Height - 30);
            Left = area.Right - Width - 20;
            Top = area.Top + 16;
            Opacity = 0; // avoid a flash on the primary display before placing our own window
            Content = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            // These styles apply only to Owl.Rec's own popup. The game is never touched.
            const int exStyleIndex = -20, toolWindow = 0x80, noActivate = 0x08000000;
            SetWindowLong(hwnd, exStyleIndex, GetWindowLong(hwnd, exStyleIndex) | toolWindow | noActivate);
        }

        internal void PlaceOnCursorMonitor()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero || !GetCursorPos(out var cursor)) return;
                var monitor = MonitorFromPoint(cursor, 2); // nearest display
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;
                const uint keepZAndFocus = 0x0004 | 0x0010, keepSize = 0x0001;
                var work = info.Work;
                // Move first so WPF learns the target monitor DPI; measure the resulting window in physical pixels.
                if (!SetWindowPos(hwnd, IntPtr.Zero, work.Left + 16, work.Top + 16, 0, 0, keepZAndFocus | keepSize) ||
                    !GetWindowRect(hwnd, out var rect)) return;
                var width = Math.Min(rect.Right - rect.Left, Math.Max(100, work.Right - work.Left - 32));
                var height = Math.Min(rect.Bottom - rect.Top, Math.Max(100, work.Bottom - work.Top - 32));
                SetWindowPos(hwnd, IntPtr.Zero, work.Right - width - 16, work.Top + 16, width, height, keepZAndFocus);
            }
            finally { Opacity = 1; }
        }

        internal void Populate(int lang, string state, TftPlanSearch? plan)
        {
            string S(string key) => Ui[key][lang];
            string Unit(TftPlanUnit u) => lang == 2 ? u.English : u.Chinese;
            string Trait(TftPlanTrait t) => lang == 2 ? t.English : t.Chinese;
            Title = S("title");
            _body.Children.Clear();
            var header = new DockPanel { LastChildFill = true };
            var close = new Button { Content = S("close"), Foreground = Ink, Background = Panel, Padding = new Thickness(8, 3, 8, 3) };
            close.Click += (_, _) => Close();
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
            header.Children.Add(Text(S("title"), Purple, 17, true));
            _body.Children.Add(header);
            _body.Children.Add(Text(S(state), Accent, 12, false));
            if (plan?.RemovedTarget == true) _body.Children.Add(Text(S("omit"), Muted, 11, false));
            if (plan is { BudgetReached: true, Options.Length: > 0 }) _body.Children.Add(Text(S("partial"), Muted, 11, false));
            var n = 0;
            foreach (var option in plan?.Options ?? [])
            {
                var card = new StackPanel { Margin = new Thickness(10, 4, 10, 8) };
                card.Children.Add(Text($"{S("option")} {++n} · {option.Traits.Length}/{TftSmitchPlannerLogic.RequiredTraits}", Purple, 14, true));
                if (option.Added.Length == 0 && option.Removed.Length == 0) card.Children.Add(Text(S("noChange"), Accent, 12, true));
                if (option.Added.Length > 0) card.Children.Add(Text($"{S("add")}: {string.Join(" · ", option.Added.Select(Unit))}", Accent, 12, true));
                if (option.Removed.Length > 0) card.Children.Add(Text($"{S("remove")}: {string.Join(" · ", option.Removed.Select(Unit))}", Accent, 12, true));
                card.Children.Add(Text($"{S("units")}: {string.Join(" · ", option.Units.Select(Unit))}", Ink, 12, false));
                card.Children.Add(Text($"{S("traits")}: {string.Join(" · ", option.Traits.Select(Trait))}", Muted, 11, false));
                _body.Children.Add(new Border { Child = card, CornerRadius = new CornerRadius(8), Background = Panel, Margin = new Thickness(0, 4, 0, 4) });
            }
            _body.Children.Add(Text(S("assumptions"), Muted, 11, false));
            _body.Children.Add(Text(S("data"), Muted, 10, false));
        }

        private static TextBlock Text(string s, Brush color, int size, bool bold) => new()
        {
            Text = s, Foreground = color, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 6, 0, 1)
        };
        private static Brush Brush(string hex) => (Brush)new BrushConverter().ConvertFromInvariantString(hex)!;

        [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Bounds, Work; public int Flags; }
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int value);
    }
}
