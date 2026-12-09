using System.Globalization;
using System.Windows;
using System.Windows.Threading;

namespace OwlRec.Plugin.TftAugments;

/// <summary>An optional desktop capability discovered by the host. Older hosts do not call it.</summary>
public static class TftSmitchPlannerExtension
{
    private static TftSmitchPlannerWindow? _window;
    private static readonly TftSmitchPlannerPortraits Portraits = new();
    private static CancellationTokenSource? _portraitCancellation;
    private static Task? _portraitWarm;
    private static TftPlanSearch? _savedPlan;
    private static int _savedOption;
    private static readonly TftSmitchPlannerClipboardSession ClipboardSession = new();
    private static CancellationTokenSource? _preparation;
    private static CancellationTokenSource? _liveCalculation;
    private static int _request;
    private static int _liveRequest;

    // Describe the optional tool without the host shipping any feature-specific presentation.
    public static string[] Describe(string? language)
    {
        var lang = language == "en" ? 2 : language == "zh-CN" ? 1 : 0;
        var cutoff = lang == 2 ? TftSmitchPlannerBundledRules.ExpiresAt : TftSmitchPlannerBundledRules.ExpiresAt.ToOffset(TimeSpan.FromHours(8));
        return [Ui["title"][lang], string.Format(CultureInfo.InvariantCulture, Ui["settingsHint"][lang], cutoff)];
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

    // The foreground invocation reads one explicit team code; permission is
    // independently rechecked before and after purely local calculation.
    public static void OpenLiveWithPlacement(Func<string?>? readClipboard, Func<bool> mayContinue, string? language,
        string position, Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)> osdBounds)
    {
        if (readClipboard is null || !mayContinue()) return;
        OpenCore(readClipboard, static () => false, language, toggle: true, position, osdBounds, livePermission: mayContinue);
    }

    public static void RefreshPlacement() => _window?.RefreshPlacement();

    // Compatibility with hosts that only know the original recall callback.
    public static void RefreshRecallPlacement()
    {
        if (_window is { IsRecall: true } recall) recall.RefreshPlacement();
    }

    private static void OpenCore(Func<string?>? readClipboard, Func<bool> canPrepare, string? language, bool toggle,
        string? position = null, Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)>? osdBounds = null,
        Func<bool>? livePermission = null)
    {
        var isRecall = toggle || readClipboard is null;
        if (toggle && _window is { IsRecall: true }) { _window.Close(); return; }
        // Do not reuse a nonactivating game handle for a later interactive Settings request,
        // or an interactive handle for a live shortcut after entering TFT.
        if (_window is { } existing && existing.IsRecall != isRecall) existing.Close();
        var now = DateTimeOffset.UtcNow;
        if (now >= TftSmitchPlannerBundledRules.ExpiresAt)
        {
            _savedPlan = null;
            ClipboardSession.Clear();
        }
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
                var selection = TftSmitchPlannerLocalInput.ReadBundledHotkey(
                    readClipboard, livePermission, ClipboardSession, _savedPlan is not null, now);
                if (selection.State == "blocked") { _window?.Close(); return; }
                if (selection.Input is { } input)
                {
                    Display(selection.State, null);
                    var live = _liveCalculation = new CancellationTokenSource();
                    _ = CalculateLocalAsync(input, livePermission, lang, _liveRequest, live.Token);
                }
                else Display(selection.State == "recall" && _savedPlan?.Outcome == TftPlanOutcome.AlreadyQualifies ? "already" : selection.State,
                    selection.State == "recall" ? _savedPlan : null);
                return;
            }
            var state = readClipboard is null ? (_savedPlan is null ? "prepare" : "recall")
                : ClipboardSession.Recall(readClipboard, _savedPlan is not null, ValidateLocally);
            if (state == "invalid" && _savedPlan is not null) state = "invalidRecall";
            Display(state, state is "recall" or "invalidRecall" ? _savedPlan : null);
            return;
        }

        var (preparationState, ids) = ClipboardSession.ForPreparation(readClipboard!, ValidateLocally);
        var allowed = canPrepare();
        if (ids is null || !allowed)
        {
            Display(preparationState == "blocked" || !allowed ? (_savedPlan is null ? "prepare" : "recall") : preparationState,
                _savedPlan);
            return;
        }
        Display("working", null);
        var cts = _preparation = new CancellationTokenSource();
        // Only parsed unit IDs cross the async boundary, never raw clipboard text.
        _ = PrepareAsync(ids, canPrepare, lang, _request, cts.Token);
    }

    public static void Clear()
    {
        CancelPreparation();
        CancelLiveCalculation();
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

    private static async Task CalculateLocalAsync(TftSmitchPlannerLocalInput.PlanInput input,
        Func<bool> mayContinue, int lang, int request, CancellationToken ct)
    {
        try
        {
            if (!mayContinue()) return;
            if (DateTimeOffset.UtcNow >= input.ExpiresAt) { Present(lang, "rulesExpired", null); return; }
            // Only the parsed user roster and embedded static rules can reach this search.
            var plan = await Task.Run(() => TftSmitchPlannerLogic.Find(input.Catalog, input.Units, ct), ct);
            if (request != _liveRequest || ct.IsCancellationRequested || !mayContinue()) return;
            if (DateTimeOffset.UtcNow >= input.ExpiresAt) { Present(lang, "rulesExpired", null); return; }
            if (plan.Options.Length > 0)
            {
                _savedPlan = plan;
                _savedOption = 0;
                ClipboardSession.Prepared(input.Codes);
            }
            Present(lang, ResultState(plan, live: true), plan);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (request == _liveRequest && !ct.IsCancellationRequested && mayContinue()) Present(lang, "catalog", null);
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

    // Optional idle host notification: preload embedded rules and fixed public set artwork.
    // No published guides, live reads or clipboard access.
    public static void WarmStaticCatalog(Func<bool> canPrepare)
    {
        if (!canPrepare() || TftSmitchPlannerBundledRules.At(DateTimeOffset.UtcNow) is null) return;
        WarmPortraits(Dispatcher.CurrentDispatcher, canPrepare);
    }

    // Keep the original legacy ABI read-only; newer hosts give idle permission explicitly.
    public static void WarmPublicLineups(Func<bool> canPrepare)
    {
        if (canPrepare()) _ = TftSmitchPlannerBundledRules.At(DateTimeOffset.UtcNow);
    }

    private static async Task PrepareAsync(int[] codes, Func<bool> canPrepare, int lang, int request, CancellationToken ct)
    {
        try
        {
            if (request != _request || ct.IsCancellationRequested || !canPrepare()) return;
            var now = DateTimeOffset.UtcNow;
            var catalog = TftSmitchPlannerBundledRules.At(now);
            if (catalog is null)
            {
                Present(lang, now >= TftSmitchPlannerBundledRules.ExpiresAt ? "rulesExpired" : "liveCatalogMissing", null);
                return;
            }
            var input = TftSmitchPlannerLogic.Resolve(codes, catalog);
            if (input.Error != TftPlanImportError.None)
            {
                Present(lang, TftSmitchPlannerClipboardSession.ErrorKey(input.Error), _savedPlan);
                return;
            }

            if (!canPrepare()) { Present(lang, _savedPlan is null ? "prepare" : "recall", _savedPlan); return; }
            var plan = await Task.Run(() => TftSmitchPlannerLogic.Find(catalog, input.Units, ct), ct);
            if (request != _request || ct.IsCancellationRequested) return;
            if (DateTimeOffset.UtcNow >= TftSmitchPlannerBundledRules.ExpiresAt) { Present(lang, "rulesExpired", null); return; }
            if (!canPrepare()) { Present(lang, _savedPlan is null ? "prepare" : "recall", _savedPlan); return; }
            if (plan.Options.Length > 0)
            {
                _savedPlan = plan;
                _savedOption = 0;
                ClipboardSession.Prepared(codes);
                WarmPortraits(Dispatcher.CurrentDispatcher, canPrepare);
            }
            Present(lang, ResultState(plan, live: false), plan);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            // Do not leak lineup or clipboard contents to diagnostics.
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
        TftSmitchPlannerBundledRules.At(DateTimeOffset.UtcNow) is { } catalog
            ? TftSmitchPlannerLogic.Resolve(ids, catalog).Error
            : TftSmitchPlannerClipboardSession.ValidatePinnedSet19(ids);

    internal static string ResultState(TftPlanSearch plan, bool live) => plan.Outcome switch
    {
        TftPlanOutcome.AlreadyQualifies => "already",
        TftPlanOutcome.Solved => live ? "readyLocal" : "ready",
        TftPlanOutcome.NoSolution => "none",
        TftPlanOutcome.Incomplete => "budget",
        _ => "invalidFacts",
    };

    private static void Present(int lang, string state, TftPlanSearch? plan) =>
        _window?.Populate(lang, state, plan, ReferenceEquals(plan, _savedPlan) ? _savedOption : 0, key => Text(key, lang),
            index => { if (ReferenceEquals(plan, _savedPlan)) _savedOption = index; });

    internal static string Text(string key, int lang) => Ui[key][lang];

    private static void WarmPortraits(Dispatcher dispatcher, Func<bool> canPrepare)
    {
        if (_portraitWarm is { IsCompleted: false }) return;
        var cts = _portraitCancellation = new CancellationTokenSource();
        _portraitWarm = Task.Run(async () =>
        {
            try
            {
                // Host foreground/recorder guards are Dispatcher-affine. Check every
                // batch on that dispatcher, never from this background thread.
                await Portraits.WarmAsync(token => dispatcher.InvokeAsync(canPrepare, DispatcherPriority.Background, token).Task,
                    () => dispatcher.BeginInvoke(new Action(() => _window?.RefreshPortraits())),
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
        ["settingsHint"] = ["在 S19 陣容規劃器手動排好棋子並複製代碼，對局中按快捷鍵就能離線計算。內建 19.1 規則到 {0:M/d HH:mm}（UTC+8），之後請更新 TFT 輔助。", "在 S19 阵容规划器中手动排好棋子并复制代码，对局中按快捷键即可离线计算。内置 19.1 规则至 {0:M/d HH:mm}（UTC+8），之后请更新 TFT Helper。", "Manually build and copy a Set 19 Team Planner code, then use the shortcut in TFT to calculate offline. Bundled 19.1 rules expire {0:MMM d, HH:mm} UTC. Update TFT Helper after that."],
        ["workingLocal"] = ["本機計算中…", "本机计算中…", "Calculating offline…"],
        ["readyLocal"] = ["已算出換牌最少的解鎖方案。", "已算出换牌最少的解锁方案。", "Fewest changes found for this lineup."],
        ["liveCatalogMissing"] = ["找不到內建的 S19 19.1 規則。請檢查 TFT 輔助是否已更新。", "找不到内置的 S19 19.1 规则。请检查 TFT Helper 是否已更新。", "The bundled Set 19 / 19.1 rules are unavailable. Check for a TFT Helper update."],
        ["rulesExpired"] = ["內建規則只適用於 19.1，已到期。請更新 TFT 輔助，再用快捷鍵計算。", "内置规则只适用于 19.1，已到期。请更新 TFT Helper，再用快捷键计算。", "The bundled 19.1 rules have expired. Update TFT Helper to calculate again."],
        ["duplicateUnit"] = ["陣容碼有重複棋子。請在規劃器中每隻只放一個，再複製陣容碼。", "阵容码包含重复的棋子。请在规划器中每个棋子只放一次，再复制阵容码。", "The team code lists a champion twice. Keep only one of each champion in Team Planner and copy the code again."],
        ["close"] = ["關閉", "关闭", "Close"],
        ["prepare"] = ["尚未準備方案。請在對局開始前複製 S19 陣容碼，再開啟規劃器。", "尚未准备方案。请在对局开始前复制 S19 阵容码，再打开规划器。", "No prepared plan. Copy a Set 19 team code and open the planner before entering a match."],
        ["recall"] = ["顯示上次的方案，不重新計算。", "显示上次的方案，不重新计算。", "Showing the last plan without recalculating."],
        ["queuedClipboard"] = ["已讀取新陣容碼。離開對局後，從設定開啟規劃器計算。", "已读取新阵容码。离开对局后，从设置打开规划器计算。", "New team code read. Open the planner from Settings after leaving the match to prepare it."],
        ["invalidRecall"] = ["剪貼簿沒有有效的陣容碼，畫面仍顯示賽前方案。", "剪贴板没有有效的阵容码，画面仍显示赛前方案。", "No valid team code found. Showing your saved pre-match plan."],
        ["clipboardBusy"] = ["暫時讀不到剪貼簿。請重新複製後再試。", "暂时无法读取剪贴板。请重新复制后再试。", "The clipboard is temporarily unavailable. Copy again and retry."],
        ["invalid"] = ["沒有讀到有效的陣容碼。請在陣容規劃器手動排好棋子，再複製完整代碼。", "没有读到有效的阵容码。请在阵容规划器手动排好棋子，再复制完整代码。", "No valid team code. Manually arrange a roster in Team Planner and copy the full code."],
        ["wrongSet"] = ["這個陣容碼不是 S19。", "这个阵容码不是 S19。", "This team code is not for Set 19."],
        ["unknown"] = ["陣容碼包含資料表不認得的棋子，沒有猜測。", "阵容码包含数据表不认识的棋子，没有猜测。", "The code includes an unknown champion. No guess was made."],
        ["ambiguous"] = ["陣容碼有棋子共用同一代號，無法確認是哪一隻。", "阵容码中有棋子共用代号，无法确定是哪一只。", "The code has an ambiguous champion ID and cannot be verified."],
        ["working"] = ["正在建立賽前方案…", "正在建立赛前方案…", "Preparing the pre-match plan…"],
        ["catalog"] = ["無法完成本機計算。請再試一次。", "无法完成本机计算。请再试一次。", "Could not finish the local calculation. Try again."],
        ["ready"] = ["已算出換牌最少的解鎖方案。", "已算出换牌最少的解锁方案。", "Fewest changes found for this lineup."],
        ["already"] = ["這套陣容已達解鎖條件，不用換牌。", "这套阵容已达解锁条件，不用换牌。", "This lineup already meets the unlock conditions. No changes needed."],
        ["none"] = ["換 0～4 張無解", "换 0～4 张无解", "No solution in 0–4 changes"],
        ["invalidFacts"] = ["棋子或羈絆資料不受支援，無法驗證這套陣容。", "棋子或羁绊数据不受支持，无法验证这套阵容。", "This lineup cannot be verified with the supported champion and trait data."],
        ["budget"] = ["搜尋未完成，無法確認有沒有解", "搜索未完成，无法确认有没有解", "Search incomplete; result not verified"],
        ["partial"] = ["已找到方案，但未完整搜尋所有同等更動，不能保證最便宜。", "已找到方案，但未完整搜索同等更动，不能保证最便宜。", "A verified option was found, but the search could not confirm it is the cheapest."],
        ["omit"] = ["解鎖前不能上斯米奇，所以會把他算作這次要換下的一張牌。", "解锁前不能上斯米奇，因此会把他算作这次要换下的一张牌。", "Smeech cannot be fielded before unlocking, so removing him counts toward the edit limit."],
        ["assumptions"] = ["S19 19.1｜9 級上陣同時啟動 9 個非獨有羈絆，戰鬥結束後解鎖。每位棋子按一星計，不假設轉職或合作選項；保留輸入的限定棋子，需已解鎖。", "S19 19.1｜9 级上阵同时激活 9 个非独有羁绊，战斗结束后解锁。每位棋子按一星计，不假设转职或合作选项；保留输入的限定棋子，需已解锁。", "Set 19 patch 19.1: field 9 active non-unique traits in combat at level 9; unlocks after combat. Assumes one star per champion, no emblems or collaboration choices; locked champions in the code must already be unlocked."],
        ["add"] = ["加上", "加上", "Add"], ["remove"] = ["換下", "换下", "Remove"],
        ["noChange"] = ["不用換棋", "无需换棋", "No roster changes"],
        ["units"] = ["棋盤", "棋盘", "Board"],
        ["traits"] = ["啟動羈絆", "激活羁绊", "Active traits"],
        ["goal"] = ["羈絆 {0} 個／目標 {1} 個", "羁绊 {0} 个／目标 {1} 个", "{0} traits  /  {1} required"],
        ["compactGoal"] = ["{0}/{1} 羈絆", "{0}/{1} 羁绊", "{0}/{1} traits"],
        ["condition"] = ["9 級上陣，達標後打完一場戰鬥才解鎖。", "9 级上阵，达标后打完一场战斗才解锁。", "Field at level 9 and finish a combat round to unlock."],
        ["field"] = ["上場", "上场", "Field"],
        ["fixedIncoming"] = ["固定上場", "固定上场", "Always field"],
        ["bench"] = ["下場", "下场", "Bench"],
        ["fieldNone"] = ["不用上新棋子", "不用上新棋子", "No new units"],
        ["benchNone"] = ["不用換下棋子", "不用换下棋子", "No units to bench"],
        ["details"] = ["棋盤與條件", "棋盘与条件", "Board and conditions"],
        ["hideDetails"] = ["收起棋盤與條件", "收起棋盘与条件", "Hide board and conditions"],
        ["art"] = ["圖標：Riot Data Dragon", "图标：Riot Data Dragon", "Artwork: Riot Data Dragon"],
        ["editCount"] = ["調整 {0} 張", "调整 {0} 张", "{0} changes"],
        ["pickOne"] = ["擇一上場", "择一上场", "Field one"],
        ["unitPrice"] = ["{0} 費", "{0} 费", "{0} gold"],
        ["pickOneHelp"] = ["選一名棋子即可；下方顯示所選棋子的羈絆變化。", "选择一名棋子即可；下方显示所选棋子的羁绊变化。", "Choose one champion. The changes below follow the selected champion."],
        ["traitResult"] = ["羈絆變化", "羁绊变化", "Trait changes"],
        ["battleConditionShort"] = ["9 級 · 戰鬥後解鎖", "9 级 · 战斗后解锁", "Level 9 · Unlocks after combat"],
        ["showConditions"] = ["查看條件", "查看条件", "Show conditions"],
        ["hideConditions"] = ["收起條件", "收起条件", "Hide conditions"],
        ["openTrait"] = ["開 {0}", "开 {0}", "Activate {0}"],
        ["benchChampion"] = ["下 {0}", "下 {0}", "Bench {0}"],
        ["retainedTraits"] = ["兩套陣容都啟用的羈絆", "两套阵容都激活的羁绊", "Active in both lineups"],
        ["sharedSwapTraits"] = ["換牌共通", "换牌共同", "Shared by swaps"],
        ["sharedSwapNote"] = ["共通不代表已達啟用門檻。", "共同不代表已达激活门槛。", "Shared membership does not necessarily activate a trait."],
        ["retainedHint"] = ["數字是陣容碼與結果的羈絆人數，不是羈絆階級。", "数字是阵容代码与结果的羁绊人数，不是羁绊级别。", "Counts are planned unit counts, not trait tiers."],
        ["newTraits"] = ["新啟用", "新激活", "Newly active"],
        ["lostTraits"] = ["不再啟用", "不再激活", "No longer active"],
        ["option"] = ["方案", "方案", "Option"],
        ["data"] = ["棋子資料：巧克力TFT研究室", "棋子数据：巧克力TFT研究室", "Champion data: Choko TFT Lab"],
    };

}
