using System.Text.Json;

namespace OwlRec.Plugin.TftAugments;

public sealed partial class TftAugmentPluginEntry
{
    // Optional primitive-returning member: existing hosts can load this analyzer
    // without knowing the new introduction feature, or any additional ABI types.
    public string GetFeatureIntroJson() => JsonSerializer.Serialize(new
    {
        id = "tft",
        locales = new Dictionary<string, object>
        {
            ["zh-TW"] = new
            {
                title = "TFT 覆盤工具的新功能",
                items = new[]
                {
                    new { title = "覆盤更好看", body = "影片可縮小或放大；羈絆、商店與陣容分析放在影片下方。開啟兩個陣容來源時，寬版可並排比較。" },
                    new { title = "斯米奇解鎖規劃", body = "賽前複製支援的 S19 陣容碼，到 TFT 覆盤工具按「開啟規劃器」建立方案。戰棋在前景時可用快捷鍵查看賽前方案；預設是 F10，可在設定自訂。" },
                },
            },
            ["zh-CN"] = new
            {
                title = "TFT 复盘工具的新功能",
                items = new[]
                {
                    new { title = "复盘空间更大", body = "视频可缩小或放大；羁绊、商店和阵容分析放在视频下方。开启两个阵容来源时，宽屏可以并排比较。" },
                    new { title = "斯米奇解锁规划", body = "赛前复制支持的 S19 阵容码，在 TFT 复盘工具中点击「打开规划器」创建方案。云顶之弈在前台时可用快捷键查看赛前方案；默认是 F10，可在设置中自定义。" },
                },
            },
            ["en"] = new
            {
                title = "What’s new in TFT Review Tool",
                items = new[]
                {
                    new { title = "More room to review", body = "Switch between a compact and larger player. Traits, shop and comps appear below the video, with both comp sources side by side on wide screens." },
                    new { title = "Smitch unlock planner", body = "Before a match, copy a supported Set 19 team code, then select Open planner in TFT Review Tool to build a plan. The shortcut recalls that plan only when TFT is in the foreground. F10 is the default; change it in Settings." },
                },
            },
        },
    });
}
