# 核心抽獎唯讀 OBS overlay 與安全共享狀態

## 背景

核心抽獎的名單、獎項與流程只存在管理頁的記憶體與瀏覽器暫存，結果以 drawId 冪等保存到抽獎紀錄。其他抽獎類型已有 OBS overlay，核心抽獎沒有。若 overlay 直接讀管理頁狀態或管理 API，管理頁重整就會遺失狀態，也必須把管理憑證交給 OBS。Issue #307。

## 目標

- 伺服器持久化一份核心抽獎「舞台狀態」：參加人數、合格籤數、目前獎項、倒數截止、本輪起點與單調遞增 revision。
- 已揭曉結果由已保存的抽獎紀錄推導，伺服器在保存前不知道得獎者，因此 overlay 不會提前看到結果。
- OBS 以既有 OBS session 機制取得 `core-lottery` 類型、只有 `read` scope 的 token，透過 REST 與 SignalR 讀取白名單投影。
- 管理頁與 overlay 分離：所有寫入只接受管理 token。

## 範圍

受影響專案與檔案類型：

- `EasyLotteryDomain`：新增舞台模型與其 YAML 文件，並加到 SQLite 設定文件。
- `EasyLotteryInfrastructure`：舞台 repository 與獨立的 YAML 文件；抽獎紀錄新保存後遞增 revision 並清除倒數。
- `EasyLotteryAPI`：管理與 OBS 讀取端點、SignalR hub 與廣播、OBS 資源類型與簽發限制。
- `EasyLotteryWeb`：後續 ticket 新增 overlay 頁與管理頁整合。
- 測試：MSTest API／hub 測試、Playwright API 與瀏覽器測試。

## 非目標

- 不改抽獎演算法、紀錄格式或 drawId 冪等規則。
- 不新增公開分享、匿名存取或新的憑證類型。
- 不做原生 OBS Browser Source 驗收（#269），也不做正式部署或公開分享驗收（#253–#255、#270）。
- 不複製 Livio 視覺或品牌。

## 驗收

- 唯讀 overlay 可獨立載入，顯示人數、倒數、目前獎項與已揭曉結果，不顯示管理 UI，不提前揭露。
- 管理頁重整或關閉、overlay 重開、網路重連後，由持久化狀態還原，不重播舊抽獎或重複揭曉。
- 過期、撤銷、錯誤 scope 或錯誤舞台的憑證不能讀取；唯讀憑證不能呼叫抽獎、重設、設定或舞台寫入 API。
- 投影只含顯示資料，沒有 secret、管理 token、participantId、外部帳號或完整名單。
- 透明背景、長名稱、1920×1080／1280×720、reduced-motion 有瀏覽器測試與畫面。
- API 授權、事件次序與重複、重連與 E2E 測試。原生 OBS 實測另列待驗收。

## 風險

- 新增可為 null 的持久化欄位（資料形狀）與新的唯讀 token 類型（安全）。依專案規則，合併前需使用者明確核准。
- 廣播在 commit 之後送出，可能亂序。用戶端以 revision 丟棄舊事件。
- 撤銷清單只存在記憶體。舞台輪替（rotate）讓管理者能使舊連結立即失效。
