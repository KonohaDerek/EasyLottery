# chat-announcement Specification

## Purpose
主持人把已保存的核心抽獎結果轉成聊天室公告：白名單模板預覽、明確送出、storage 層冪等的送出嘗試與可對帳的狀態（#306）。
## Requirements
### Requirement: 預覽已保存結果的公告
系統 MUST 只以伺服器已保存的核心抽獎紀錄與主持人明確選擇的目的地渲染完整公告文字。預覽 MUST NOT 建立送出嘗試或呼叫任何 adapter，且不接受 client 提供的得獎者、獎項或公告文字。沒有錯誤的預覽 MUST 回傳 `previewDigest`，涵蓋 DrawId、平台、目的地、模板版本與完整文字；送出 MUST 帶回該值，伺服器重新渲染後不相符時 MUST 回 409 `conflictReason` `preview_stale`，不建立送出嘗試、不呼叫 adapter。

#### Scenario: 預覽後取消
- **WHEN** 管理員以有效模板預覽已保存結果後取消
- **THEN** 回應包含完整公告文字、得獎者、獎項與目的地
- **AND** 系統沒有新增任何送出嘗試，adapter 未被呼叫

#### Scenario: 結果未保存
- **WHEN** 預覽或送出的 DrawId 沒有已保存紀錄
- **THEN** 系統回傳 404 且不建立送出嘗試

#### Scenario: 預覽後抽獎資料被修改
- **WHEN** 主持人預覽獎品 A 後，另一位管理員以原始設定編輯器把同一紀錄的獎品改為 B，主持人再以 A 的 `previewDigest` 送出
- **THEN** 系統回傳 409 與 `preview_stale`
- **AND** 沒有建立送出嘗試，adapter 未被呼叫；重新預覽 B 後才可送出

#### Scenario: 缺少或錯誤的預覽摘要
- **WHEN** 送出請求沒有 `previewDigest`，或值與重新渲染的結果不符
- **THEN** 系統回傳 409 與 `preview_stale`，不建立送出嘗試

### Requirement: 模板變數白名單與平台檢查
系統 MUST 只接受 `{{winner}}`、`{{prize}}`、`{{entryCount}}` 三個模板變數，並依目的平台檢查長度、換行與控制字元。渲染結果 MUST NOT 含 email、外部帳號 ID、互動來源 ID、籤 ID、群組 ID 或系統讀取的任何憑證：設定檔的 `YouTubeApi:ApiKey`、`Interactions:Twitch:ClientSecret`、`Security:AdminToken:SigningKey`，系統設定的 YouTube API key、OpenAI key、SMTP 密碼與各金流的 ApiKey／SecretKey／AccessToken（含 Testing、Production），#304 平台連線的 ApiKey／AccessToken，以及 Card Hub client secret。外部帳號 ID、互動來源 ID 與非空的平台憑證 MUST 不論長度、也不論是否出現在得獎者或獎項中一律拒絕。籤 ID 與群組 ID 是唯一的例外：少於 4 個字元，或已包含在得獎者或獎項文字中時，不視為識別資料，以免手動籤號誤判一般文字。

#### Scenario: 未知或私有變數
- **WHEN** 模板含 `{{accountId}}` 等白名單外變數
- **THEN** 系統拒絕並指出該變數名稱，不回顯任何私有值

#### Scenario: 變數名稱本身是私有值
- **WHEN** 白名單外變數的名稱包含外部帳號 ID、識別用的籤 ID／群組 ID 或已設定的憑證
- **THEN** `unknown_variable` 錯誤不帶 `token`

#### Scenario: 敏感內容不回顯
- **WHEN** 預覽結果有 `private_identity` 或 `credential` 錯誤
- **THEN** 預覽回應的 `text` 為 null、`previewDigest` 為 null，回應任何欄位都不含該私有值或憑證

#### Scenario: 超過平台限制
- **WHEN** 渲染後文字超過目的平台長度上限或含該平台不允許的換行
- **THEN** 系統拒絕送出並回傳安全的驗證原因

#### Scenario: 文字含私有身份
- **WHEN** 渲染後文字含紀錄中任一外部帳號 ID 或 email 形式字串
- **THEN** 系統拒絕送出並回傳安全的驗證原因

#### Scenario: 得獎者名稱含自己的外部帳號 ID
- **WHEN** 得獎者顯示名稱等於或包含其外部帳號 ID，即使該 ID 只有 1 到 3 個字元
- **THEN** 系統以 `private_identity` 拒絕送出
- **AND** 沒有建立送出嘗試，adapter 未被呼叫

#### Scenario: 短憑證
- **WHEN** 渲染後文字含已設定的平台憑證，即使憑證少於 4 個字元
- **THEN** 系統以 `credential` 拒絕送出

#### Scenario: 只設定在設定檔或系統設定的憑證
- **WHEN** 憑證只存在於上列任一來源（例如只有 `YouTubeApi:ApiKey`），模板含該值
- **THEN** 系統以 `credential` 拒絕送出，沒有建立送出嘗試，adapter 未被呼叫

### Requirement: 未就緒的目的地明確阻擋
系統 MUST 在平台沒有 adapter、缺少目的地、#304 連線狀態不是 connected，或 adapter 回報缺少權限時阻擋送出，回傳穩定原因碼，且不建立送出嘗試、不呼叫外部服務。

#### Scenario: 真實平台尚無 adapter
- **WHEN** 管理員選擇 YouTube、Twitch 或 Discord 送出
- **THEN** 系統回傳 409 與 `adapter_not_implemented`
- **AND** 沒有任何送出嘗試或對外請求

#### Scenario: 連線未驗證
- **WHEN** 平台已有 adapter 但連線狀態不是 connected
- **THEN** 系統回傳 409 與 `connection_not_verified`

### Requirement: 冪等的送出嘗試
系統 MUST 以 DrawId、平台、目的地與模板版本組成穩定冪等鍵，在 storage 層原子地建立或取得送出嘗試，並只允許成功把嘗試從 pending 轉為 sending 的請求呼叫 adapter。

#### Scenario: 重複與並行送出
- **WHEN** 同一冪等鍵的送出請求被重複或並行送達
- **THEN** 所有請求取得同一筆送出嘗試
- **AND** adapter 最多被呼叫一次

#### Scenario: 中斷遺留的 pending
- **WHEN** 先前請求在建立 pending 後、呼叫 adapter 前中斷
- **AND** pending 保存的文字與本次請求渲染並檢查過的文字完全相同
- **THEN** 下一個同鍵請求可以接手並完成唯一一次 adapter 呼叫

#### Scenario: 遺留 pending 的文字不同
- **WHEN** 同鍵 pending 保存的文字與本次請求渲染的文字不同（例如期間修改了抽獎資料）
- **THEN** 系統回傳 409 與 `conflictReason` `pending_text_mismatch`，不呼叫 adapter
- **AND** 該筆 pending 保持不變

#### Scenario: 匯入或還原不會移除送出嘗試
- **WHEN** 管理員重新把 YAML 匯入 SQLite，或從任一 provider 的設定備份還原
- **THEN** 目前已保存的每筆送出嘗試都保留；同鍵兩份紀錄只保留狀態較前進的一份（pending < sending < unknown < succeeded／failed），相同時保留儲存中的那份，終態不會被改成其他狀態
- **AND** 之後同鍵送出只回傳既有嘗試，adapter 不再被呼叫

#### Scenario: 還原期間的並行送出
- **WHEN** SQLite 設定備份還原進行中，另一個請求送出同一冪等鍵
- **THEN** 該請求的寫入等還原完成後才執行，還原讀出 attempt 到換入資料庫之間沒有任何設定或 attempt 寫入
- **AND** 同鍵累計只呼叫 adapter 一次

#### Scenario: 還原被取消或寫入失敗
- **WHEN** 還原在換入備份前被取消或寫入失敗
- **THEN** 正式檔案或資料庫保持原狀，已送出的嘗試仍在
- **WHEN** 還原已開始換入後 client 中斷連線
- **THEN** 還原照常完成，結果含合併後的送出嘗試

#### Scenario: YAML 交易標記復原
- **WHEN** 完整設定儲存中斷留下交易標記，之後有公告送出，再讀取完整設定觸發復原
- **THEN** 復原把標記後寫入的送出嘗試依冪等鍵合併回結果文件，同鍵重送不再呼叫 adapter

### Requirement: 區分送出狀態並禁止盲目重送
系統 MUST 區分 pending、sending、succeeded、failed、unknown。adapter 逾時或例外 MUST 記為 unknown；unknown 與 sending MUST 只能經對帳轉為 succeeded 或 failed，系統 MUST NOT 自動重送。sending 嘗試 MUST 在送出逾時再加寬限時間（預設 2 秒）之後才能對帳。無法判定的對帳 MUST 保留原本的原因碼。

#### Scenario: adapter 逾時
- **WHEN** adapter 在逾時內沒有回應
- **THEN** 送出嘗試記為 unknown
- **AND** 同鍵再次送出只回傳該筆 unknown，adapter 不再被呼叫

#### Scenario: 對帳
- **WHEN** 管理員對 unknown 嘗試執行對帳且 adapter 確認已送達
- **THEN** 嘗試轉為 succeeded

#### Scenario: 仍可能在送出中的 sending
- **WHEN** sending 嘗試的最後更新時間距今未超過送出逾時加寬限時間
- **THEN** 對帳回傳 409，adapter 的對帳未被呼叫

#### Scenario: 對帳仍無法判定
- **WHEN** 對原因為 `timeout` 的 unknown 嘗試對帳，adapter 仍無法判定
- **THEN** 嘗試維持 unknown，`reasonCode` 仍為 `timeout`
- **AND** `reconcileReasonCode` 記為 `reconcile_unresolved`

### Requirement: 公告狀態可查且不影響抽獎結果
系統 MUST 讓管理員在重新載入後查詢某 DrawId 的所有送出嘗試。公告任何結果 MUST NOT 修改已保存的抽獎紀錄或觸發重新抽獎。所有公告端點 MUST 僅限管理員。

#### Scenario: 重新載入後查詢
- **WHEN** 管理員重新整理後查詢已送出的公告
- **THEN** 系統回傳每筆嘗試的目的地、狀態、原因碼與時間

#### Scenario: 失敗不改紀錄
- **WHEN** 送出嘗試 failed 或 unknown
- **THEN** 已保存的抽獎紀錄內容保持不變

#### Scenario: 非管理員
- **WHEN** 匿名或 OBS scoped session 呼叫任一公告端點
- **THEN** 系統分別回傳 401 或 403
