using System.IO;
using System.Net.Http;
using System.Windows;

namespace OwlRec.Plugin.TftAugments;

/// <summary>An optional desktop capability discovered by the host. Older hosts do not call it.</summary>
public static class TftSmitchPlannerExtension
{
    private static readonly HttpClient CatalogHttp = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
    private const string CatalogUrl = "https://www.chokomkp.com/data/s19/site-data.json";
    private static TftSmitchPlannerWindow? _window;
    private static readonly TftSmitchPlannerPortraits Portraits = new();
    private static CancellationTokenSource? _portraitCancellation;
    private static Task? _portraitWarm;
    private static TftPlanCatalog? _catalog;
    private static DateTimeOffset _catalogAt;
    private static readonly TimeSpan CatalogLifetime = TimeSpan.FromHours(6);
    private static TftPlanSearch? _savedPlan;
    private static int _savedOption;
    private static readonly TftSmitchPlannerClipboardSession ClipboardSession = new();
    private static readonly TftSmitchPlannerLiveLineups LiveLineups = new();
    private static CancellationTokenSource? _preparation;
    private static CancellationTokenSource? _catalogWarm;
    private static CancellationTokenSource? _liveCalculation;
    private static DateTimeOffset _nextWarmAttempt;
    private static int _request;
    private static int _liveRequest;

    // Describe the optional tool without the host shipping any feature-specific presentation.
    public static string[] Describe(string? language)
    {
        var lang = language == "en" ? 2 : language == "zh-CN" ? 1 : 0;
        return [Ui["title"][lang], Ui["settingsHint"][lang]];
    }

    // Legacy ABI: live toggle cannot read even if a caller passes a clipboard delegate.
    public static void Open(Func<string?>? readClipboard, Func<bool> canPrepare, string? language, bool toggle) =>
        OpenCore(toggle ? null : readClipboard, canPrepare, language, toggle);

    // Only the host's explicit foreground hotkey supplies this one-shot capability.
    // Live access ends at validation/recall: this entry point cannot run preparation.
    public static void OpenRecall(Func<string?>? readClipboard, string? language) =>
        OpenCore(readClipboard, static () => false, language, toggle: true);

    // Optional newer host ABI. Only rectangle geometry crosses the module boundary.
    public static void OpenRecallWithPlacement(Func<string?>? readClipboard, string? language, string position,
        Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)> osdBounds) =>
        OpenCore(readClipboard, static () => false, language, toggle: true, position, osdBounds);

    public static void OpenSettingsWithPlacement(Func<string?>? readClipboard, Func<bool> canPrepare, string? language,
        string position, Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)> osdBounds) =>
        OpenCore(readClipboard, canPrepare, language, toggle: false, position, osdBounds);

    // New ABI: the selector has one explicit guarded clipboard read; permission
    // is independently rechecked before and after purely local calculation.
    public static void OpenLiveWithPlacement(Func<string?>? readClipboard, Func<bool> mayContinue, string? language,
        string position, Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)> osdBounds) =>
        OpenCore(readClipboard, static () => false, language, toggle: true, position, osdBounds, livePermission: mayContinue);

    public static void RegisterForHotkeyWithPlacement(Func<string?>? readClipboard, Func<bool> canPrepare, string? language,
        string position, Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)> osdBounds) =>
        OpenCore(readClipboard, canPrepare, language, toggle: false, position, osdBounds, registerOnly: true);

    public static void RefreshPlacement() => _window?.RefreshPlacement();

    // Compatibility with hosts that only know the original recall callback.
    public static void RefreshRecallPlacement()
    {
        if (_window is { IsRecall: true } recall) recall.RefreshPlacement();
    }

    private static void OpenCore(Func<string?>? readClipboard, Func<bool> canPrepare, string? language, bool toggle,
        string? position = null, Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)>? osdBounds = null,
        Func<bool>? livePermission = null, bool registerOnly = false)
    {
        var isRecall = toggle || readClipboard is null;
        if (toggle && _window is { IsRecall: true }) { _window.Close(); return; }
        // Do not reuse a nonactivating game handle for a later interactive Settings request,
        // or an interactive handle for a live shortcut after entering TFT.
        if (_window is { } existing && existing.IsRecall != isRecall) existing.Close();
        if (DateTimeOffset.UtcNow - _catalogAt >= CatalogLifetime) _savedPlan = null;
        var lang = language == "en" ? 2 : language == "zh-CN" ? 1 : 0;
        CancelPreparation();
        CancelLiveCalculation();
        var show = _window is null;
        if (show)
        {
            _window = new TftSmitchPlannerWindow(Portraits, canPrepare, isRecall, position, osdBounds);
            _window.Closed += (_, _) =>
            {
                _window = null;
                CancelPreparation();
                CancelLiveCalculation();
            };
        }

        void Display(string state, TftPlanSearch? plan = null)
        {
            Present(lang, state, plan);
            if (show) _window?.ShowOnActiveDisplay(requestFocus: !isRecall);
            else if (!toggle)
            {
                _window?.RepositionOnActiveDisplay(position, osdBounds);
                if (!isRecall) _window?.FocusForPreparation();
            }
        }

        if (isRecall)
        {
            CancelPortraitWarm();
            if (readClipboard is not null && livePermission is not null)
            {
                var selection = LiveLineups.SelectForHotkey(readClipboard, livePermission, ClipboardSession, _savedPlan is not null,
                    _catalog, _catalogAt + CatalogLifetime, DateTimeOffset.UtcNow);
                if (selection.State == "blocked") { _window?.Close(); return; }
                if (selection is { Approved: { } lineup, Key: { } key })
                {
                    Display(selection.State, null);
                    var live = _liveCalculation = new CancellationTokenSource();
                    _ = CalculateApprovedLiveAsync(lineup, key, livePermission, lang, _liveRequest, live.Token);
                }
                else Display(selection.State, selection.State is "recall" or "invalidRecall" or "liveCodeNotRegistered" or "liveCatalogMissing"
                    ? _savedPlan : null);
                return;
            }
            var state = readClipboard is null ? (_savedPlan is null ? "prepare" : "recall")
                : ClipboardSession.Recall(readClipboard, _savedPlan is not null, ValidateLocally);
            if (state == "invalid" && _savedPlan is not null) state = "invalidRecall";
            Display(state, state is "recall" or "invalidRecall" ? _savedPlan : null);
            return;
        }

        CancelCatalogWarm();
        var (preparationState, ids) = registerOnly ? ClipboardSession.ForRegistration(readClipboard!)
            : ClipboardSession.ForPreparation(readClipboard!, ValidateLocally);
        var allowed = canPrepare();
        if (ids is null || !allowed)
        {
            Display(preparationState == "blocked" || !allowed ? (_savedPlan is null ? "prepare" : "recall") : preparationState,
                _savedPlan);
            return;
        }
        if (registerOnly && ids.Distinct().Count() != ids.Length) { Display("invalid", _savedPlan); return; }
        Display(registerOnly ? "registering" : "working", null);
        var cts = _preparation = new CancellationTokenSource();
        // Only parsed unit IDs cross the async boundary, never raw clipboard text.
        _ = PrepareAsync(ids, canPrepare, lang, _request, cts.Token, registerOnly);
    }

    public static void Clear()
    {
        CancelPreparation();
        CancelLiveCalculation();
        CancelCatalogWarm();
        LiveLineups.Clear();
        _catalog = null;
        _catalogAt = default;
        _nextWarmAttempt = default;
        _savedPlan = null;
        _savedOption = 0;
        ClipboardSession.Clear();
        CancelPortraitWarm();
        _window?.Close();
    }

    // Optional host callback when the confirmed TFT foreground window loses scope.
    // Dismiss just the recall UI; the pre-match plan stays available for the next shortcut.
    public static void DismissRecall()
    {
        if (_window is { IsRecall: true } recall) recall.Close();
    }

    // The host gives only a foreground transition. Never consume game state for solver inputs.
    public static void PausePreparation()
    {
        if (_preparation is not null) CancelPreparation();
        CancelCatalogWarm();
        CancelPortraitWarm();
    }

    private static void CancelPreparation()
    {
        ++_request;
        _preparation?.Cancel();
        _preparation?.Dispose();
        _preparation = null;
    }

    private static void CancelLiveCalculation()
    {
        ++_liveRequest;
        _liveCalculation?.Cancel();
        _liveCalculation?.Dispose();
        _liveCalculation = null;
    }

    private static async Task CalculateApprovedLiveAsync(TftSmitchPlannerLiveLineups.Lineup lineup, int[] selectionKey,
        Func<bool> mayContinue, int lang, int request, CancellationToken ct)
    {
        try
        {
            if (!mayContinue() || DateTimeOffset.UtcNow >= lineup.ExpiresAt) return;
            // No other path is reachable: no catalog fetch, portraits, game
            // state, or clipboard. The stored published/registered roster is used.
            var plan = await Task.Run(() => TftSmitchPlannerLogic.Find(lineup.Catalog, lineup.Units, ct), ct);
            if (request != _liveRequest || ct.IsCancellationRequested || !mayContinue()) return;
            if (plan.Options.Length > 0)
            {
                _savedPlan = plan;
                _savedOption = 0;
                ClipboardSession.Prepared(selectionKey);
            }
            Present(lang, plan.Options.Length > 0 ? "readyLocal" : plan.BudgetReached ? "budget" : "none", plan);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (request == _liveRequest && !ct.IsCancellationRequested && mayContinue()) Present(lang, "catalog", _savedPlan);
        }
        finally
        {
            if (request == _liveRequest)
            {
                _liveCalculation?.Dispose();
                _liveCalculation = null;
            }
        }
    }

    public static void WarmPublicLineups(Func<bool> canPrepare)
    {
        var now = DateTimeOffset.UtcNow;
        if (_catalogWarm is not null || _preparation is not null || now < _nextWarmAttempt ||
            (_catalog is not null && now - _catalogAt < CatalogLifetime) || !canPrepare()) return;
        _nextWarmAttempt = now.AddMinutes(5);
        var warm = _catalogWarm = new CancellationTokenSource();
        _ = WarmPublicLineupsAsync(canPrepare, warm);
    }

    private static void CancelCatalogWarm() => _catalogWarm?.Cancel();

    private static async Task WarmPublicLineupsAsync(Func<bool> canPrepare, CancellationTokenSource warm)
    {
        try { _ = await GetPlanningCatalogAsync(canPrepare, warm.Token); }
        catch (Exception) { /* No UI or input work on a background warm. */ }
        finally
        {
            if (ReferenceEquals(_catalogWarm, warm)) _catalogWarm = null;
            warm.Dispose();
        }
    }

    // Call only from off-match Settings or the host's explicit idle warm. Live
    // selection never calls this method, including on a cache miss.
    private static async Task<TftPlanCatalog?> GetPlanningCatalogAsync(Func<bool> canPrepare, CancellationToken ct)
    {
        if (!canPrepare()) return null;
        if (_catalog is { } cached && DateTimeOffset.UtcNow - _catalogAt < CatalogLifetime) return cached;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        using var response = await CatalogHttp.GetAsync(CatalogUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > 24_000_000) throw new InvalidDataException("Static catalog is too large");
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        var bytes = new byte[32768];
        for (int n; (n = await stream.ReadAsync(bytes, timeout.Token)) != 0;)
        {
            if (buffer.Length + n > 24_000_000) throw new InvalidDataException("Static catalog is too large");
            await buffer.WriteAsync(bytes.AsMemory(0, n), timeout.Token);
        }
        if (!canPrepare()) return null;
        var json = System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        var result = await Task.Run(() => TftPlanCatalog.Read(json), ct);
        if (ct.IsCancellationRequested || !canPrepare()) return null;
        _catalogAt = DateTimeOffset.UtcNow;
        return _catalog = result;
    }

    private static async Task PrepareAsync(int[] codes, Func<bool> canPrepare, int lang, int request, CancellationToken ct, bool registerOnly)
    {
        try
        {
            var catalog = await GetPlanningCatalogAsync(canPrepare, ct);
            if (catalog is null || request != _request || ct.IsCancellationRequested) return;
            var input = TftSmitchPlannerLogic.Resolve(codes, catalog);
            if (input.Error != TftPlanImportError.None)
            {
                Present(lang, TftSmitchPlannerClipboardSession.ErrorKey(input.Error), _savedPlan);
                return;
            }

            if (!canPrepare()) { Present(lang, _savedPlan is null ? "prepare" : "recall", _savedPlan); return; }
            if (registerOnly)
            {
                LiveLineups.Register(codes, catalog, input.Units, _catalogAt + CatalogLifetime);
                Present(lang, "registered", _savedPlan);
                return;
            }
            var plan = await Task.Run(() => TftSmitchPlannerLogic.Find(catalog, input.Units, ct), ct);
            if (request != _request || ct.IsCancellationRequested) return;
            if (!canPrepare()) { Present(lang, _savedPlan is null ? "prepare" : "recall", _savedPlan); return; }
            if (plan.Options.Length > 0)
            {
                _savedPlan = plan;
                _savedOption = 0;
                ClipboardSession.Prepared(codes);
                WarmPortraits(canPrepare);
            }
            Present(lang, plan.Options.Length > 0 ? "ready" : plan.BudgetReached ? "budget" : "none", plan);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            // Do not leak inputs, network responses, or clipboard contents to diagnostics.
            if (request == _request && !ct.IsCancellationRequested) Present(lang, "catalog", _savedPlan);
        }
        finally
        {
            if (request == _request)
            {
                _preparation?.Dispose();
                _preparation = null;
            }
        }
    }

    private static TftPlanImportError ValidateLocally(int[] ids) =>
        _catalog is { } catalog && DateTimeOffset.UtcNow - _catalogAt < CatalogLifetime
            ? TftSmitchPlannerLogic.Resolve(ids, catalog).Error
            : TftSmitchPlannerClipboardSession.ValidatePinnedSet19(ids);

    private static void Present(int lang, string state, TftPlanSearch? plan) =>
        _window?.Populate(lang, state, plan, ReferenceEquals(plan, _savedPlan) ? _savedOption : 0, key => Text(key, lang),
            index => { if (ReferenceEquals(plan, _savedPlan)) _savedOption = index; });

    internal static string Text(string key, int lang) => Ui[key][lang];

    private static void WarmPortraits(Func<bool> canPrepare)
    {
        if (_window is not { } view || _portraitWarm is { IsCompleted: false }) return;
        var dispatcher = view.Dispatcher;
        var cts = _portraitCancellation = new CancellationTokenSource();
        _portraitWarm = Task.Run(async () =>
        {
            try
            {
                await Portraits.WarmAsync(canPrepare, () => dispatcher.BeginInvoke(new Action(() => _window?.RefreshPortraits())),
                    cts.Token).ConfigureAwait(false);
            }
            catch (Exception) { /* Optional art must never interrupt the saved plan. */ }
            finally
            {
                _ = dispatcher.BeginInvoke(new Action(() =>
                {
                    if (ReferenceEquals(_portraitCancellation, cts)) _portraitCancellation = null;
                    cts.Dispose();
                }));
            }
        });
    }

    private static void CancelPortraitWarm() => _portraitCancellation?.Cancel();

    private static readonly Dictionary<string, string[]> Ui = new()
    {
        ["title"] = ["斯米奇解鎖規劃", "斯米奇解锁规划", "Smeech unlock planner"],
        ["settingsHint"] = ["對局中複製支援的 S19 公開陣容碼，再按快捷鍵離線規劃。自訂陣容可在賽前登記，或直接開啟規劃器。", "对局中复制支持的 S19 公开阵容码，再按快捷键离线规划。自定义阵容可以在赛前登记，或直接打开规划器。", "In a match, copy a supported public Set 19 team code and press your shortcut to plan offline. Register custom codes before a match, or open the planner to calculate immediately."],
        ["workingLocal"] = ["正在離線計算已驗證陣容…", "正在离线计算已验证阵容…", "Calculating the verified lineup offline…"],
        ["readyLocal"] = ["離線方案已完成。優先列出改動少、購買費用低的方案。", "离线方案已完成。优先列出改动少、购买费用低的方案。", "Offline plan ready. Fewest changes first, then lowest purchase cost."],
        ["liveCatalogMissing"] = ["這次啟動尚未載入 S19 公開陣容，對局中不會連線更新。可於離開對局後開啟規劃器。", "本次启动尚未加载 S19 公开阵容，对局中不会联网更新。可在离开对局后打开规划器。", "Public Set 19 lineups are not loaded yet. The planner stays offline during a match. Open it after leaving the match."],
        ["liveCodeNotRegistered"] = ["這不是已載入的公開陣容或賽前登記的陣容。可複製支援的公開陣容碼，或在賽前登記此碼。", "这不是已加载的公开阵容或赛前登记的阵容。可复制支持的公开阵容码，或在赛前登记此码。", "This code is not a loaded public lineup or a lineup registered before the match. Try a supported public code or register this one before a match."],
        ["registering"] = ["正在驗證陣容碼，尚未計算方案…", "正在验证阵容码，尚未计算方案…", "Verifying the team code without calculating a plan…"],
        ["registered"] = ["陣容碼已在這次開啟程式期間登記。對局中複製同一陣容碼並按快捷鍵即可計算。", "阵容码已在本次程序运行期间登记。对局中复制相同阵容码并按快捷键即可计算。", "Team code registered for this app session. Copy the same code and press your shortcut in a match to calculate."],
        ["close"] = ["關閉", "关闭", "Close"],
        ["prepare"] = ["尚未準備方案。請在對局開始前複製 S19 陣容碼，再開啟規劃器。", "尚未准备方案。请在对局开始前复制 S19 阵容码，再打开规划器。", "No prepared plan. Copy a Set 19 team code and open the planner before entering a match."],
        ["recall"] = ["顯示上次的方案，不重新計算。", "显示上次的方案，不重新计算。", "Showing the last plan without recalculating."],
        ["queuedClipboard"] = ["已讀取新陣容碼。離開對局後，從設定開啟規劃器計算。", "已读取新阵容码。离开对局后，从设置打开规划器计算。", "New team code read. Open the planner from Settings after leaving the match to prepare it."],
        ["invalidRecall"] = ["剪貼簿沒有有效的陣容碼，畫面仍顯示賽前方案。", "剪贴板没有有效的阵容码，画面仍显示赛前方案。", "No valid team code found. Showing your saved pre-match plan."],
        ["clipboardBusy"] = ["暫時讀不到剪貼簿。請重新複製後再試。", "暂时无法读取剪贴板。请重新复制后再试。", "The clipboard is temporarily unavailable. Copy again and retry."],
        ["invalid"] = ["沒有讀到正確的陣容碼。請只複製遊戲的完整陣容碼。", "没有读到正确的阵容码。请只复制游戏的完整阵容码。", "No valid team code found. Copy only the entire team code from the game."],
        ["wrongSet"] = ["這個陣容碼不是 S19。", "这个阵容码不是 S19。", "This team code is not for Set 19."],
        ["unknown"] = ["陣容碼包含資料表不認得的棋子，沒有猜測。", "阵容码包含数据表不认识的棋子，没有猜测。", "The code includes an unknown champion. No guess was made."],
        ["ambiguous"] = ["陣容碼有棋子共用同一代號，無法確認是哪一隻。", "阵容码中有棋子共用代号，无法确定是哪一只。", "The code has an ambiguous champion ID and cannot be verified."],
        ["working"] = ["正在建立賽前方案…", "正在建立赛前方案…", "Preparing the pre-match plan…"],
        ["catalog"] = ["暫時無法取得已驗證的 S19 19.1 公開棋子資料，請稍後再試。", "暂时无法取得已验证的 S19 19.1 公开棋子数据，请稍后再试。", "Verified Set 19, patch 19.1 data is unavailable. Try again later."],
        ["ready"] = ["賽前方案已準備。先列出更動較少、購買費用較低的方案。", "赛前方案已准备。先列出改动较少、购买费用较低的方案。", "Pre-match plan ready. Fewest changes first, then lowest purchase cost."],
        ["none"] = ["在最多三次更動內，找不到能驗證的方案；不代表這套一定不能解鎖。", "在最多三次更动内，找不到能验证的方案；不代表这套一定不能解锁。", "No verified solution within three edits. This does not prove there is no solution."],
        ["budget"] = ["搜尋達到上限，尚未找到可驗證的方案。", "搜索达到上限，尚未找到可验证的方案。", "Search limit reached before a verified option was found."],
        ["partial"] = ["已找到方案，但未完整搜尋所有同等更動，不能保證最便宜。", "已找到方案，但未完整搜索同等更动，不能保证最便宜。", "A verified option was found, but the search could not confirm it is the cheapest."],
        ["omit"] = ["尚未解鎖的斯米奇不列入計算。", "尚未解锁的斯米奇不计入计算。", "Smeech is excluded before being unlocked."],
        ["assumptions"] = ["S19 19.1｜9 級上陣同時啟動 9 個非獨有羈絆，戰鬥結束後解鎖。每位棋子按一星計，不假設轉職或合作選項；保留輸入的限定棋子，需已解鎖。", "S19 19.1｜9 级上阵同时激活 9 个非独有羁绊，战斗结束后解锁。每位棋子按一星计，不假设转职或合作选项；保留输入的限定棋子，需已解锁。", "Set 19 patch 19.1: field 9 active non-unique traits in combat at level 9; unlocks after combat. Assumes one star per champion, no emblems or collaboration choices; locked champions in the code must already be unlocked."],
        ["add"] = ["加上", "加上", "Add"], ["remove"] = ["換下", "换下", "Remove"],
        ["noChange"] = ["不用換棋", "无需换棋", "No roster changes"],
        ["units"] = ["棋盤", "棋盘", "Board"],
        ["traits"] = ["啟動羈絆", "激活羁绊", "Active traits"],
        ["goal"] = ["羈絆 {0} 個／目標 {1} 個", "羁绊 {0} 个／目标 {1} 个", "{0} traits  /  {1} required"],
        ["condition"] = ["9 級上陣，達標後打完一場戰鬥才解鎖。", "9 级上阵，达标后打完一场战斗才解锁。", "Field at level 9 and finish a combat round to unlock."],
        ["field"] = ["上場", "上场", "Field"],
        ["bench"] = ["下場", "下场", "Bench"],
        ["fieldNone"] = ["不用上新棋子", "不用上新棋子", "No new units"],
        ["benchNone"] = ["不用換下棋子", "不用换下棋子", "No units to bench"],
        ["details"] = ["查看完整棋盤與條件", "查看完整棋盘与条件", "Show board and conditions"],
        ["hideDetails"] = ["收起完整棋盤與條件", "收起完整棋盘与条件", "Hide board and conditions"],
        ["art"] = ["頭像：Riot Data Dragon", "头像：Riot Data Dragon", "Portraits: Riot Data Dragon"],
        ["option"] = ["方案", "方案", "Option"],
        ["data"] = ["棋子資料：巧克力TFT研究室", "棋子数据：巧克力TFT研究室", "Champion data: Choko TFT Lab"],
    };

}
