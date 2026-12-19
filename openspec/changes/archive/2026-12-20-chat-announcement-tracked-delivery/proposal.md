# Issue #306：核心抽獎結果聊天室公告模板、預覽與可追蹤送出

## 背景

核心抽獎結果已透過 `CoreLotteryDrawHistoryRepository` 以穩定 `DrawId` 持久保存（#313），#304 也提供真實平台連線狀態語意（PR #348）。主持人目前只能手動把結果打到聊天室；既有 `ResultNotificationEndpoints` 是 SMTP 結果通知，不是聊天室公告能力，系統也沒有任何聊天室送出 adapter。

## 目標

- 主持人可從已保存的核心抽獎結果產生公告：白名單模板變數、完整文字預覽、明確選擇目的聊天室後才送出。
- 每次送出建立可追蹤的嘗試紀錄（pending／sending／succeeded／failed／unknown），以 DrawId＋目的地＋模板版本作穩定冪等鍵，在 storage 層保證同一鍵最多一次 adapter 呼叫。
- 以 adapter port 加 mock／contract adapter 完成驗證；真實平台一律回報明確阻擋原因。

## 範圍

- Domain：`ChatAnnouncementAttempt` 持久模型、模板渲染與平台限制／外洩檢查純函式。
- Infrastructure：YAML 與 SQLite 兩種 storage 的 attempt repository（create-or-get、claim、complete）。
- API：admin-only 的目的地、預覽、送出、查詢與對帳端點；adapter port、Development＋Testing 旗標才註冊的 mock adapter。
- Vue：抽獎紀錄明細中的公告區塊。
- 測試：Domain 單元、API 整合（含並行冪等）、Vitest、Playwright。

## 非目標

- 不實作任何真實平台送出 adapter，不送出真實訊息，不登入帳號，不新增 OAuth scope 或權限，不改正式環境設定。
- 抽獎完成時不自動送出；不修改 `LotteryHomeView.vue` 抽獎流程。
- 不提供 failed 後的重送；不宣稱 exactly-once。
- 不處理 SMTP 結果通知（#254）、OBS（#269、#307）或正式環境驗收（#253–#255、#270）。

## 驗收

- 預覽回傳伺服器以已保存紀錄渲染的完整文字、獎項、得獎者與目的地；預覽或取消不建立 attempt、不呼叫 adapter。
- 未知模板變數、超過平台長度、不允許的換行／控制字元，以及含 email、外部帳號 ID、互動來源 ID、籤／群組 ID 或平台憑證的文字一律拒絕。
- 只有已保存的 DrawId 可以送出；缺 adapter、缺目的地、連線未驗證或缺權限時回傳明確阻擋原因且不建立 attempt。
- 重複點擊、重試與並行送出同一冪等鍵只產生一筆 attempt、最多一次 adapter 呼叫。
- adapter 逾時或例外 → unknown，只能對帳，不能盲目重送。
- 重整後可查詢 attempt 狀態；任何公告失敗都不改變已保存的抽獎紀錄。
- 匿名回 401、OBS scoped token 回 403。

## 受影響專案

`src/EasyLotteryDomain`、`src/EasyLotteryInfrastructure`、`src/EasyLotteryAPI`、`src/EasyLotteryWeb`、`tests/EasyLotteryDomainTests`、`tests/EasyLotteryAPITests`、`tests/e2e`。

## 風險與回復

- 新增持久欄位 `ChatAnnouncementAttempts`（YAML 結果文件與 SQLite JSON payload），無 SQL schema 變更；依 repo 規則 merge 前需使用者核准。
- 回復：還原本 change 的程式。舊版讀取時忽略未知欄位，但下一次寫入結果文件會丟棄 attempt 紀錄；抽獎紀錄不受影響。
