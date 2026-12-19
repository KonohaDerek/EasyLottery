# 設計：聊天室公告追蹤送出

## 資料模型

`ChatAnnouncementAttempt`：`AttemptId`（Guid）、`IdempotencyKey`、`DrawId`、`Platform`、`DestinationId`、`TemplateVersion`、`Text`、`Status`、`ReasonCode?`、`ReconcileReasonCode?`、`ProviderMessageId?`、`CreatedAtUtc`、`UpdatedAtUtc`。

- `TemplateVersion` = 模板文字（換行正規化為 `\n`）UTF-8 SHA-256 前 16 個小寫 hex。
- `IdempotencyKey` = `{DrawId:D}:{Platform}:{DestinationId}:{TemplateVersion}`。
- 保存在 `ActivityResultsYamlDocument.ChatAnnouncementAttempts` 與 `EasyLotteryConfigDocument.ChatAnnouncementAttempts`；`YamlRepositoryMapper` 雙向映射，YAML migration 把缺欄位補成空清單。
- 只保存主持人確認過的公告文字與目的地 ID；不保存憑證、外部帳號 ID 或互動來源。

## 狀態機

| 目前 | 事件 | 下一個 |
| --- | --- | --- |
| （無） | 送出請求、未被阻擋 | pending |
| pending | claim 成功 | sending |
| sending | adapter Delivered | succeeded |
| sending | adapter Rejected | failed |
| sending | 逾時、例外 | unknown |
| sending／unknown | reconcile 得到 Delivered／Rejected | succeeded／failed |
| sending／unknown | reconcile 無法判定 | unknown |

`succeeded`、`failed` 為終態。repository 拒絕表外轉移。unknown → unknown（對帳仍無法判定）保留原本的 `ReasonCode`（`timeout`、`adapter_error`），把 `reconcile_unresolved` 記在 `ReconcileReasonCode`；其他轉移清空 `ReconcileReasonCode`。

## 冪等與併發

repository 的每個操作都在既有序列化 mutation 內（YAML：storage gate；SQLite：`BEGIN IMMEDIATE` transaction）：

1. `GetOrCreatePendingAsync`：同 key 已存在回傳既有紀錄，否則新增 pending。
2. `TryClaimAsync`：pending → sending 的 compare-and-set，只有成功者可呼叫 adapter。
3. `CompleteAsync`：依狀態機寫入結果。

1 與 2 之間崩潰留下的 pending 表示 adapter 未被呼叫，下一個同 key 請求可安全 claim，但只在 pending 保存的 `Text` 與本次渲染並檢查過的文字完全相同時；不同時回 409 `conflictReason: pending_text_mismatch`，不 claim、不呼叫 adapter。sending 期間崩潰只能 reconcile。

## 模板與檢查

- 變數白名單：`{{winner}}`、`{{prize}}`、`{{entryCount}}`，值只取自伺服器讀出的 `CoreLotteryDrawRecord`。
- 平台限制（以 Unicode 字元計，emoji 算 1）：YouTube 200／不可換行、Twitch 500／不可換行、Discord 2000／可換行、Mock 200／不可換行。
- 拒絕：未知或格式錯誤的 `{{…}}`、空白結果、控制字元（Discord 允許 `\n`）、超長、email 形式字串、紀錄中的外部帳號 ID、互動來源 ID、籤 ID、群組 ID，以及系統讀取的所有憑證（設定檔 `YouTubeApi:ApiKey`、`Interactions:Twitch:ClientSecret`、`Security:AdminToken:SigningKey`；系統設定的 YouTube key、OpenAI key、SMTP 密碼、各金流 ApiKey／SecretKey／AccessToken；#304 平台連線 ApiKey／AccessToken；Card Hub client secret）。外部帳號 ID、互動來源 ID 與非空憑證不論長度、不論是否與得獎者或獎項重疊一律拒絕；只有籤 ID 與群組 ID 在少於 4 字或已包含在得獎者／獎項中時略過，避免手動籤號誤判。錯誤訊息不回顯私有值：名稱含私有值的未知變數不帶 `token`；有 `private_identity` 或 `credential` 錯誤的預覽不回傳 `text`。

## 預覽綁定

沒有錯誤的預覽回傳 `previewDigest` = SHA-256（`DrawId`、平台、目的地、模板版本、文字，以 `\n` 串接）的小寫 hex。送出帶回該值；伺服器在錯誤、既有 attempt 與阻擋檢查之後重新渲染比對，不符或缺少時回 409 `conflictReason: preview_stale`，不建立 attempt。client 只送平台、目的地、模板與摘要，得獎者、獎項與文字一律由伺服器讀出。UI 收到任何 409 conflict 後停用送出，直到重新預覽。

## 目的地與阻擋原因

目的地來自 #304 `PlatformConnectionService.ListAsync()`（YouTube、Twitch、Discord，以 `ChannelScope` 為 `DestinationId`），加上已註冊 mock adapter 時的 `Mock`／`mock-room`。阻擋原因依序：

1. `adapter_not_implemented`：平台沒有註冊 adapter（本 change 三個真實平台皆是）。
2. `destination_missing`：沒有 ChannelScope 或目的地不符。
3. `connection_not_verified`：#304 狀態不是 `connected`（Mock 由 adapter 自行代表已連線）。
4. `permission_missing`：adapter `CanSend(destinationId)` 為 false。

被阻擋時不建立 attempt、不呼叫外部服務。同 key 已有非 pending attempt 時直接回傳該 attempt；停在 pending 的 attempt 可由下一次送出接手，UI 也允許。

完整文件寫入（legacy `IEasyLotteryConfigStore.SaveAsync`、YAML 原始設定編輯器）一律保留儲存中的 `ChatAnnouncementAttempts`，避免過期快照刪掉 attempt 而造成重送。YAML 匯入 SQLite（含重複匯入）與兩種 provider 的設定備份還原，都以 `ChatAnnouncementAttemptHistory.Merge` 依冪等鍵合併：每個 key 保留狀態較前進的一份（pending < sending < unknown < succeeded／failed），相同時保留儲存中的那份，不會刪除、倒退或改變終態。

設定備份還原先把目前的 attempt 合併進備份的暫存副本，再換入正式資料：

- SQLite：`SqliteConfigStore` 的行程內寫入 gate 由 `SaveAsync`、`MutateSettingsAsync`（含所有 attempt 寫入）與還原共用。還原持有 gate，讀出目前 attempt、合併進暫存副本，再以 SQLite online backup API 寫入正式資料庫；SQLite 以單一交易套用，失敗即回復。正式資料庫沒有被換成新檔，pooled connection 不需清除。gate 只涵蓋本行程，多個行程共用同一資料庫不在支援範圍。
- YAML：在既有 storage gate 內合併進暫存的結果檔，再寫入交易標記、移入三個檔案、刪除標記；中途失敗時下次讀取會回到還原前的備份組。
- 換入前取消或失敗，正式資料不變；開始換入後改用 `CancellationToken.None`，client 中斷不影響完成。
- YAML 交易標記復原（完整設定儲存中斷後的下一次讀取）把目前結果檔的 attempt 合併進復原的結果檔，因為 attempt 直接寫入結果檔，可能晚於標記。

## Adapter port

`IChatAnnouncementAdapter`：`Platform`、`CanSend(destinationId)`、`SendAsync(message, ct)`、`ReconcileAsync(message, ct)`。結果為 `Delivered(providerMessageId)` 或 `Rejected(code)`；`ReconcileAsync` 回 null 表示仍無法判定。送出用獨立逾時（`ChatAnnouncements:SendTimeoutSeconds`，預設 10 秒），不綁 client 連線；結果寫入用 `CancellationToken.None`。

`MockChatAnnouncementAdapter` 只在 `Development` 且 `Testing:EnableMockChatAnnouncementAdapter=true` 時註冊；文字含 `[mock:fail]` 回 Rejected、含 `[mock:timeout]` 延遲超過逾時，其餘 Delivered；reconcile 依記憶體中已送出的冪等鍵判定。

## API

全部 `RequireAdmin` + `sensitive` rate limit。

- `GET /api/chat-announcements/destinations`
- `POST /api/lottery-draw-records/{drawId}/announcements/preview`
- `POST /api/lottery-draw-records/{drawId}/announcements`：201 新 attempt、200 既有、400 模板錯誤、404 無紀錄、409 阻擋。
- `GET /api/lottery-draw-records/{drawId}/announcements`
- `POST /api/lottery-draw-records/{drawId}/announcements/{attemptId}/reconcile`：只接受 unknown，以及超過送出逾時加寬限時間（`ChatAnnouncements:ReconcileGraceSeconds`，預設 2 秒）仍停在 sending 的嘗試（行程中斷遺留）。claim 寫入後 adapter 的逾時才開始計時，寬限時間避免對帳與原本的 adapter 呼叫競爭。仍在這段時間內的 sending、已終態或無 adapter 回 409。

## UI

`LotteryDrawRecordsView.vue` 明細 dialog 加入 `ChatAnnouncementPanel`：目的地選單（含阻擋原因）、模板輸入與變數說明、預覽、取消、送出（只有目前輸入已預覽、無錯誤與阻擋時可按，送出中停用）、attempt 列表與對帳按鈕。

## 測試策略

- Domain（MSTest）：白名單、未知 token、平台長度／換行、控制字元、外洩檢查、TemplateVersion 穩定。
- API（MSTest + WebApplicationFactory）：401／403、預覽不寫入、阻擋原因、404、並行 20 個送出只呼叫 adapter 一次、Rejected → failed、逾時 → unknown、reconcile（可調時鐘）、重整查詢、抽獎紀錄位元不變、YAML 與 SQLite；還原以 checkpoint hook 驗證並行送出、取消與寫入失敗；`preview_stale`；各憑證來源；敏感內容不回顯。
- Vitest：狀態／阻擋原因標籤與送出可用性 helper。
- Playwright（mocked routes）：預覽／取消不送、阻擋、送出、雙擊單一請求、重整後狀態。
- 真實 app：Development API + mock adapter 手動操作並記錄。

## Observability

送出、claim、完成與 reconcile 以既有 `ILogger` 記錄 attemptId、platform、status、reasonCode，不記錄公告全文或任何憑證。

## Rollback

還原程式即可，無 SQL migration。舊版忽略 `ChatAnnouncementAttempts` 欄位，但再次寫入結果文件時會丟棄 attempt 紀錄；核心抽獎紀錄不受影響。降版期間被丟棄的 attempt 在重新升級後無法還原，同一冪等鍵會再次可送；接上任何真實聊天室 adapter 之前，降版前須先匯出並保留公告歷史，重新升級後核對再開放送出。
