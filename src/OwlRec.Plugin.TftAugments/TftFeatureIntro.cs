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
                title = "TFT 輔助的新功能",
                items = new[]
                {
                    new { title = "覆盤更好看", body = "影片可縮小或放大；羈絆、商店與陣容分析放在影片下方。開啟兩個陣容來源時，寬版可並排比較。" },
                    new { title = "斯米奇解鎖規劃", body = "賽前複製支援的 S19 陣容碼，用已設定的快捷鍵建立解鎖方案。預設是 F10，可在 TFT 輔助更改；對局中同一快捷鍵只開啟賽前方案。" },
                },
            },
            ["zh-CN"] = new
            {
                title = "TFT 辅助的新功能",
                items = new[]
                {
                    new { title = "复盘空间更大", body = "视频可缩小或放大；羁绊、商店和阵容分析放在视频下方。开启两个阵容来源时，宽屏可以并排比较。" },
                    new { title = "斯米奇解锁规划", body = "赛前复制支持的 S19 阵容码，用已设置的快捷键建立解锁方案。默认是 F10，可在 TFT 辅助中更改；对局中同一快捷键只打开赛前方案。" },
                },
            },
            ["en"] = new
            {
                title = "What’s new in TFT Helper",
                items = new[]
                {
                    new { title = "More room to review", body = "Switch between a compact and larger player. Traits, shop and comps appear below the video, with both comp sources side by side on wide screens." },
                    new { title = "Smitch unlock planner", body = "Before a match, copy a supported Set 19 team code and use your planner shortcut to build an unlock plan. F10 is the default and can be changed in TFT settings. In a match, the shortcut only opens the saved pre-match plan." },
                },
            },
        },
    });
}
