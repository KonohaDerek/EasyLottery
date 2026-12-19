# Design

## 資料形狀

持久化 `CoreLotteryStage`（可為 null）。YAML provider 存在獨立的 `core-lottery-stage.yaml`（`CoreLotteryStageYamlDocument`）；SQLite provider 存在 `EasyLotteryConfigDocument.CoreLotteryStage`。不放進 `activity-results.yaml`，因為 YAML 每次寫入都會輪替該檔最近 5 份備份，頻繁的人數同步會把抽獎紀錄的備份擠掉。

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

- 所有舞台寫入走既有文件寫入：YAML 的 `MutateIfChangedAsync`（storage gate）或 SQLite 的 `MutateSettingsIfChangedAsync`（交易）。
- 每次實際變更遞增 `Revision`。沒有變更時（內容相同的顯示更新、沒有倒數時取消倒數、尚未建立舞台時保存抽獎）不遞增也不寫檔，YAML 不輪替備份，SQLite 不重寫文件。
- `POST /api/lottery-draw-records` 在 `IsNew` 時，保存成功後再寫一次舞台（`CoreLotteryStage.RecordReveal(drawnAtUtc, now)`）：遞增 revision、清除倒數，然後廣播。這次寫入在同一個 gate 或交易內核對紀錄的 `DrawnAtUtc >= RoundStartedAtUtc`；若兩次寫入之間已有 new-round 或 rotate（rotate 也會重設本輪起點），紀錄屬於已結束的一輪，舞台不寫也不廣播，新一輪的倒數與 revision 不受影響。同一 drawId 重送（冪等 200）不變更舞台。舞台寫入失敗只記 warning，不把已保存的抽獎回應變成未知結果。
- `import-yaml`（SQLite）與設定備份還原可能整份替換抽獎紀錄，完成後遞增既有舞台的 revision 並廣播，讓 overlay 重新取得結果；沒有舞台時不建立。
- SQLite 設定備份是整個資料庫檔，其中可能帶著較舊的舞台（已輪替掉的 StageId、較小的 revision）。還原不採用備份裡的舞台：在與舞台寫入互斥的鎖內讀出目前舞台，把備份複製成暫存檔，在暫存檔寫回目前舞台（StageId 不變，revision 取兩者較大值），再以 rename 換入並清除連線池；還原前沒有舞台就維持沒有。端點接著遞增 revision（即 max(目前, 備份) + 1），依還原後的抽獎紀錄投影並廣播到目前的 group。舊 StageId 的 token 在還原後與重啟後都讀不到。YAML 的舞台在獨立檔案，不在設定備份內。
- 兩次寫入不是原子操作。若程序在兩者之間中止，結果仍會出現在下一次 snapshot（由紀錄推導），只是 revision 沒有遞增、倒數沒有清除。用戶端因此套用 revision 大於或等於目前值的 snapshot，揭曉再以 drawId 去重。
- `rotate` 產生新 `StageId`、開新一輪並清除倒數。提交後、投影新舞台前，先推送 `null` 給舊 group，讓開著的舊 overlay 進入安全狀態。這次推送使用 5 秒上限的獨立取消，不綁管理請求的 `RequestAborted`，管理頁中途關閉也不會漏送。輪替已提交，所以推送失敗或逾時只記 warning，端點照常回傳新舞台，避免管理者以為失敗而重試、再輪替一次。

## 讀取與授權

- `ObsResourceKind.CoreLottery`（`core-lottery`）。`POST /api/obs-sessions` 對此類型只接受 `read`，`control` 回 400。
- 管理端點使用 `RequireAdmin`，OBS token 一律得到 403。
- `GET /api/core-lottery/stage/{stageId}` 使用 `RequireObs(CoreLottery, stageId, Read)`；舞台不存在或 stageId 不符時回 404。
- `CoreLotteryStageHub.JoinStage(stageId, token)`：驗證失敗丟出 `HubException`；成功則加入 group 並立即回送 snapshot（不符時回送 `null`）。hub 依 token id 登記連線；`DELETE /api/session` 撤銷 token 時，在回應前把以該 token 加入的連線移出 group 並中止，撤銷後的下一筆更新不會送達。加入時在登記後再驗證一次 token，避免與撤銷交錯時漏掉。另依 token 的 `exp` 排程中止連線，並每 15 秒重新驗證作為備援，所以過期 token 不會繼續收到推送，重連時會被拒絕。
- 管理 token 也能通過 `CanAccessObs`，這是既有行為，讓管理頁預覽可用。

## 前端（後續 ticket）

- overlay `/obs/core-lottery/:stageId` 沿用 `bootstrapObsSessionToken`。丟棄 revision 較小的 snapshot（相等時以新內容取代）；揭曉動畫以 drawId 去重。倒數以 `serverTimeUtc` 與本機時間差校正。`prefers-reduced-motion` 時不播放動畫。透明背景。斷線、過期、無權限、找不到各有安全狀態。
- 管理頁 debounce 同步顯示資料；「倒數後抽獎」先呼叫 countdown，截止後才執行既有抽獎流程；產生唯讀 OBS 網址與輪替連結。

## 測試策略

- API（MSTest + WebApplicationFactory）：授權矩陣（匿名、管理、正確或錯誤 OBS token、過期、撤銷、control 簽發）、投影白名單、揭曉與冪等重送、new-round、rotate、YAML 與 SQLite 重啟後保留。
- API 另測：舊一輪抽獎的舞台更新晚於 new-round 或 rotate 加倒數時不寫不播（YAML、SQLite）、未變更時不寫檔、最多 10 筆且新到舊、SQLite import-yaml 遞增 revision、SQLite 設定備份還原保留目前舞台（輪替前的備份、建立舞台前的備份，含 Hub 通知與重啟後狀態）。
- Hub（SignalR client 走 TestServer）：加入即收 snapshot、無效 token 被拒、事件 revision 遞增、重連取得目前狀態、rotate 推 null（通知送出前取消管理請求仍送達；通知失敗時 rotate 仍回傳新舞台）、撤銷後下一筆更新不送達。
- E2E：Playwright 對真實 API 跑授權與揭曉流程；後續 ticket 加 overlay 視覺與管理頁還原。
- 原生 OBS 為人工待驗收（#269）。

## 回滾

回退原始碼即可。新欄位可為 null；YAML 反序列化忽略未知欄位，SQLite 為 JSON blob，舊版會略過 `coreLotteryStage`，不需 migration，也不刪資料。已發出的 core-lottery token 在舊版被當成未知類型，不能存取任何資源。

## 可觀測性

沿用既有 ASP.NET Core request log 與 SignalR log，HTTP 狀態碼（401／403／404／409）區分失敗原因。log 不寫 token、名單或得獎者以外的個資。overlay 以可辨識的安全狀態呈現斷線、過期與無權限。
