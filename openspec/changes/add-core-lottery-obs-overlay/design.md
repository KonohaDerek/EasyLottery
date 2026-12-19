# Design

## 資料形狀

持久化 `CoreLotteryStage`（可為 null）放在 `ActivityResultsYamlDocument` 與 `EasyLotteryConfigDocument`，與 `CoreLotteryDrawRecords` 在同一份文件：

| 欄位 | 說明 |
| --- | --- |
| `StageId` | OBS token 的 `resource_id`，輪替後舊連結失效 |
| `Revision` | 持久化、單調遞增；重啟不倒退 |
| `RoundStartedAtUtc` | 本輪起點；之前的抽獎紀錄不顯示 |
| `ParticipantCount` / `EntryCount` | 不重複參加者數與合格籤數，0–1,000,000 |
| `CurrentPrize` | 下一個獎項，最多 120 字 |
| `CountdownEndsAtUtc` | 倒數截止，可為 null |
| `UpdatedAtUtc` | 最後更新時間 |

OBS 投影 `CoreLotteryStageSnapshot` 是白名單：`stageId`、`revision`、`participantCount`、`entryCount`、`currentPrize`、`countdownEndsAtUtc`、`serverTimeUtc`、`reveals`。`reveals` 由抽獎紀錄推導，條件是 `DrawnAtUtc >= RoundStartedAtUtc`，新到舊最多 10 筆，每筆只有 `drawId`、`winnerDisplayName`、`prizeName`、`revealedAtUtc`。抽獎紀錄仍是結果的唯一來源，舞台不另存結果副本。

## 寫入

- 所有舞台寫入走既有文件寫入：YAML 的 `MutateAsync`（storage gate）或 SQLite 的 `MutateSettingsAsync`（交易）。
- 每次實際變更遞增 `Revision`。內容相同的顯示更新不遞增，屬冪等操作。
- `CoreLotteryDrawHistoryRepository.SaveAsync` 在 `IsNew` 時，於同一個 mutation 內呼叫 `CoreLotteryStage.RecordReveal(now)`：遞增 revision 並清除倒數。同一 drawId 重送（冪等 200）不變更舞台。
- `rotate` 產生新 `StageId`、開新一輪並清除倒數，然後推送 `null` 給舊 group，讓開著的舊 overlay 進入安全狀態。

## 讀取與授權

- `ObsResourceKind.CoreLottery`（`core-lottery`）。`POST /api/obs-sessions` 對此類型只接受 `read`，`control` 回 400。
- 管理端點使用 `RequireAdmin`，OBS token 一律得到 403。
- `GET /api/core-lottery/stage/{stageId}` 使用 `RequireObs(CoreLottery, stageId, Read)`；舞台不存在或 stageId 不符時回 404。
- `CoreLotteryStageHub.JoinStage(stageId, token)`：驗證失敗丟出 `HubException`；成功則加入 group 並立即回送 snapshot（不符時回送 `null`）。依 token 的 `exp` 排程中止連線，所以過期 token 不會繼續收到推送，重連時會被拒絕。
- 管理 token 也能通過 `CanAccessObs`，這是既有行為，讓管理頁預覽可用。

## 前端（後續 ticket）

- overlay `/obs/core-lottery/:stageId` 沿用 `bootstrapObsSessionToken`。只套用 revision 較大的 snapshot；揭曉動畫以 drawId 去重。倒數以 `serverTimeUtc` 與本機時間差校正。`prefers-reduced-motion` 時不播放動畫。透明背景。斷線、過期、無權限、找不到各有安全狀態。
- 管理頁 debounce 同步顯示資料；「倒數後抽獎」先呼叫 countdown，截止後才執行既有抽獎流程；產生唯讀 OBS 網址與輪替連結。

## 測試策略

- API（MSTest + WebApplicationFactory）：授權矩陣（匿名、管理、正確或錯誤 OBS token、過期、撤銷、control 簽發）、投影白名單、揭曉與冪等重送、new-round、rotate、YAML 與 SQLite 重啟後保留。
- Hub（SignalR client 走 TestServer）：加入即收 snapshot、無效 token 被拒、事件 revision 遞增、重連取得目前狀態、rotate 推 null。
- E2E：Playwright 對真實 API 跑授權與揭曉流程；後續 ticket 加 overlay 視覺與管理頁還原。
- 原生 OBS 為人工待驗收（#269）。

## 回滾

回退原始碼即可。新欄位可為 null；YAML 反序列化忽略未知欄位，SQLite 為 JSON blob，舊版會略過 `coreLotteryStage`，不需 migration，也不刪資料。已發出的 core-lottery token 在舊版被當成未知類型，不能存取任何資源。

## 可觀測性

沿用既有 ASP.NET Core request log 與 SignalR log，HTTP 狀態碼（401／403／404／409）區分失敗原因。log 不寫 token、名單或得獎者以外的個資。overlay 以可辨識的安全狀態呈現斷線、過期與無權限。
