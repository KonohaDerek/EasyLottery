# chat-announcement Specification

## Purpose
主持人把已保存的核心抽獎結果轉成聊天室公告：白名單模板預覽、明確送出、storage 層冪等的送出嘗試與可對帳的狀態（#306）。
## Requirements
### Requirement: 預覽已保存結果的公告
系統 MUST 只以伺服器已保存的核心抽獎紀錄與主持人明確選擇的目的地渲染完整公告文字。預覽 MUST NOT 建立送出嘗試或呼叫任何 adapter，且不接受 client 提供的得獎者或獎項。

#### Scenario: 預覽後取消
- **WHEN** 管理員以有效模板預覽已保存結果後取消
- **THEN** 回應包含完整公告文字、得獎者、獎項與目的地
- **AND** 系統沒有新增任何送出嘗試，adapter 未被呼叫

#### Scenario: 結果未保存
- **WHEN** 預覽或送出的 DrawId 沒有已保存紀錄
- **THEN** 系統回傳 404 且不建立送出嘗試

### Requirement: 模板變數白名單與平台檢查
系統 MUST 只接受 `{{winner}}`、`{{prize}}`、`{{entryCount}}` 三個模板變數，並依目的平台檢查長度、換行與控制字元。渲染結果 MUST NOT 含 email、外部帳號 ID、互動來源 ID、籤 ID、群組 ID 或平台憑證。

#### Scenario: 未知或私有變數
- **WHEN** 模板含 `{{accountId}}` 等白名單外變數
- **THEN** 系統拒絕並指出該變數名稱，不回顯任何私有值

#### Scenario: 超過平台限制
- **WHEN** 渲染後文字超過目的平台長度上限或含該平台不允許的換行
- **THEN** 系統拒絕送出並回傳安全的驗證原因

#### Scenario: 文字含私有身份
- **WHEN** 渲染後文字含紀錄中任一外部帳號 ID 或 email 形式字串
- **THEN** 系統拒絕送出並回傳安全的驗證原因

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
- **THEN** 下一個同鍵請求可以接手並完成唯一一次 adapter 呼叫

### Requirement: 區分送出狀態並禁止盲目重送
系統 MUST 區分 pending、sending、succeeded、failed、unknown。adapter 逾時或例外 MUST 記為 unknown；unknown 與 sending MUST 只能經對帳轉為 succeeded 或 failed，系統 MUST NOT 自動重送。

#### Scenario: adapter 逾時
- **WHEN** adapter 在逾時內沒有回應
- **THEN** 送出嘗試記為 unknown
- **AND** 同鍵再次送出只回傳該筆 unknown，adapter 不再被呼叫

#### Scenario: 對帳
- **WHEN** 管理員對 unknown 嘗試執行對帳且 adapter 確認已送達
- **THEN** 嘗試轉為 succeeded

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
