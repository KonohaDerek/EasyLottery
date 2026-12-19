## ADDED Requirements

### Requirement: 持久化核心抽獎舞台狀態
系統 SHALL 在伺服器持久化核心抽獎舞台狀態（舞台識別、單調遞增 revision、本輪起點、參加人數、合格籤數、目前獎項、倒數截止），並只允許管理 token 寫入。API 重啟後狀態與 revision MUST 保留，revision MUST NOT 倒退。

#### Scenario: 管理者更新顯示資料
- **WHEN** 管理者以有效管理 token 更新參加人數、籤數與目前獎項
- **THEN** 舞台保存新值並遞增 revision；以相同內容重送時 revision 不變

#### Scenario: API 重新啟動
- **WHEN** 舞台已有狀態且 API 以同一儲存目錄重新啟動
- **THEN** 讀取到相同的舞台識別、revision、顯示資料與已揭曉結果

#### Scenario: 倒數設定
- **WHEN** 管理者設定 1 到 60 秒的倒數
- **THEN** 舞台保存倒數截止時間並遞增 revision；超出範圍時回 400

### Requirement: 由已保存紀錄揭曉結果
已揭曉結果 SHALL 只由本輪起點之後已保存的核心抽獎紀錄推導。新紀錄保存成功後，系統 MUST 遞增 revision 並清除倒數；以同一 drawId 冪等重送時 MUST NOT 遞增 revision 或產生重複結果。

#### Scenario: 新抽獎結果保存
- **WHEN** 管理頁保存一筆新的核心抽獎紀錄
- **THEN** 舞台投影出現該筆得獎者顯示名稱與獎項，revision 遞增，倒數清除

#### Scenario: 重送同一抽獎識別碼
- **WHEN** 同一 drawId 與相同結果再次保存
- **THEN** 舞台 revision 與結果清單不變

#### Scenario: 開新一輪
- **WHEN** 管理者開新一輪
- **THEN** 投影不再包含先前的結果，之後保存的紀錄才會出現

#### Scenario: 舊一輪的抽獎晚於新一輪更新舞台
- **WHEN** 抽獎紀錄已保存，但在舞台更新前管理者已開新一輪或輪替舞台並開始倒數
- **THEN** 舞台不因該紀錄變更，新一輪的倒數與 revision 不變，也不廣播

### Requirement: 核心抽獎 OBS 唯讀授權
系統 SHALL 以既有 OBS session 機制簽發 `core-lottery` 類型 token，且此類型 MUST 只接受 `read` scope。OBS token MUST NOT 通過任何管理寫入端點（抽獎保存、舞台寫入、設定）。過期、撤銷、錯誤類型或錯誤舞台的 token MUST NOT 讀取舞台。

#### Scenario: 簽發 control scope
- **WHEN** 管理者要求 `core-lottery` 的 `control` scope
- **THEN** 系統回 400 且不簽發 token

#### Scenario: 唯讀 token 呼叫寫入
- **WHEN** 有效的 core-lottery read token 呼叫舞台寫入或抽獎紀錄保存
- **THEN** 系統回 403 且狀態不變

#### Scenario: 無效憑證讀取
- **WHEN** 以過期、已撤銷、其他類型或其他舞台的 token 讀取舞台
- **THEN** 過期或撤銷回 401，類型或舞台不符回 403

#### Scenario: 輪替舞台
- **WHEN** 管理者輪替舞台識別
- **THEN** 舊舞台識別的讀取回 404，開著的舊 overlay 收到空狀態；管理請求在輪替提交後取消時亦同

### Requirement: 最小化 OBS 投影
OBS 讀取回應與即時事件 SHALL 只包含舞台識別、revision、人數、籤數、目前獎項、倒數截止、伺服器時間，以及本輪最多 10 筆結果的 drawId、得獎者顯示名稱、獎項與揭曉時間。系統 MUST NOT 回傳 participantId、外部帳號、互動來源、完整名單、規則快照、名單鎖定 hash 或任何 token。

#### Scenario: 檢查投影欄位
- **WHEN** OBS 以有效 read token 讀取舞台
- **THEN** 回應只含上述白名單欄位

### Requirement: 即時事件與重連
系統 SHALL 提供 SignalR hub，讓有效 read token 加入舞台 group，加入時立即收到目前 snapshot，之後每次變更收到含 revision 的 snapshot。token 到期時系統 MUST 中止該連線；token 撤銷時系統 MUST 在撤銷回應前停止推送給以該 token 加入的連線；重連 MUST 重新驗證 token 並回送目前 snapshot。

#### Scenario: 加入舞台
- **WHEN** overlay 以有效 read token 加入舞台
- **THEN** 立即收到目前 snapshot

#### Scenario: 無效 token 加入
- **WHEN** overlay 以無效或不符的 token 加入
- **THEN** hub 拒絕加入，overlay 收不到舞台資料

#### Scenario: 撤銷已連線的 token
- **WHEN** 管理者撤銷 overlay 已用來加入的 token，撤銷回應後舞台更新
- **THEN** 該連線收不到這次更新並被中止

#### Scenario: 重連
- **WHEN** overlay 斷線後重新加入
- **THEN** 收到目前 snapshot，revision 不小於斷線前，且不包含重複結果

### Requirement: 唯讀 overlay 呈現
核心抽獎 OBS overlay SHALL 以透明背景顯示人數、倒數、目前獎項與已揭曉結果，不包含任何管理控制。它 MUST 丟棄 revision 較小的事件，每個 drawId 只播放一次揭曉，並在缺少 token、過期、無權限、找不到與斷線時顯示可辨識的安全狀態。

#### Scenario: 長名稱與解析度
- **WHEN** overlay 在 1920×1080 或 1280×720 顯示長得獎者名稱
- **THEN** 文字不溢出畫面，背景保持透明

#### Scenario: reduced-motion
- **WHEN** 瀏覽器偏好 reduced motion
- **THEN** overlay 直接顯示結果，不播放動畫

#### Scenario: 授權失效
- **WHEN** overlay 的 token 過期或被輪替
- **THEN** overlay 顯示安全狀態，不再顯示舊資料
