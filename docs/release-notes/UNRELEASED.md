# Unreleased / 待發版

Maintainer handoff, after the `v2.10.19` tag. The release workflow reads `docs/release-notes/<tag>.md`, not this file. Before tagging, compare the previous public release tag with the exact build commit, verify each item below is included, and copy the applicable entries into the bilingual versioned notes. Remove or mark an entry here only after its release is public.

## 繁體中文

- **戰棋羈絆說明：** 補齊第 19 賽季 50 筆羈絆的效果參考，包括超流行和古典樂的各階效果。提示會把參考數值和該場比賽的實際紀錄分開。
- **TFT 輔助獨立更新（尚未啟用）：** 加入套件簽章驗證和主程式版本相容性檢查。未設定正式公鑰及簽署的更新來源前，使用者仍走原本與 Owl.Rec 版本相容的更新方式。

## English

- **TFT trait details:** Added effect references for all 50 Set 19 traits, including the tier-by-tier effects for Hyperpop and Classical. Reference values are shown separately from the recording’s observed match data.
- **Independent TFT Helper updates (not enabled):** Added signature and exact Owl.Rec host compatibility checks. Users continue to receive the existing host-matched packages until the production public key and signed update feed are configured.

## Verification / 核對

- Trait effects: `c76d93c`.
- Independent updater implementation: `895980e`. Do not describe it as available unless the production trust key and signed feed are actually live.
- The Normal/Ranked recording label is already listed in the `v2.10.19` notes. Do not count it as new again.
