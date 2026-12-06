# EasyLottery AI 開發工作流

開發流程以 `.agents/personal-workflow-overlay.md`（2026-12-06 統一流程，可執行版為 herdr-flow）
為準。本檔與 `workflow.yaml` 只保留本專案自己的檢查、驗證層級與安全規則；與 overlay 衝突時
以 overlay 為準。使用者當次明確指示仍優先。

## 流程摘要

需求釐清 → Claude（architect）與 Codex（skeptic）雙角度規劃 → 每個任務一個 OpenSpec change
→ 拆 ticket → Claude 在 repo-local `.worktree/<name>` 實作 → evidence PR → Codex 與獨立 Claude
對同一 head SHA 雙審（最多 3 輪）→ merge gate（CI 全綠）→ retro。條件與細節見 overlay，此處不重述。

## 本專案的驗證

- 每個任務都要驗證。預設單元測試；涉及 database、Redis、RabbitMQ 或外部 API 時加整合測試；
  booking、payment、order、cancellation 加 E2E。
- 測試失敗先分析，不跳過；未執行的檢查記錄原因。
- 實作報告與 review 需涵蓋：需求與驗收、測試是否驗證行為、錯誤與邊界路徑、API／資料相容性、
  migration／rollback／observability、無關變更，以及安全、效能、併發風險。
- 命令、通過／失敗數與環境限制寫在 issue 的實作報告與 PR；`.agents/verification/` 與
  `.agents/decisions/` 保留為歷史紀錄。

## 安全與核准

- database migration、security 變更、production 變更與破壞性操作，合併或執行前需使用者明確核准；
  orchestrator 升級處理，不自動合併。
- 未經明確授權，不得修改正式環境、刪除資料、重設 git 歷史或使用未核准的外部帳號。
- 發版與部署一律需要使用者明確核准。
- 合併後依 overlay 清理本任務已驗證乾淨、已合併的 worktree 與 branch，不屬於破壞性操作；
  其他刪除（含未合併關閉的 PR branch）仍需使用者決定。

## 工具

TypeSafe 已安裝為專案層 skill（`.agents/skills/typesafe-ai`），會隨專案保留。當功能
需要可程式化的語意判斷，例如路由、排序、結構化抽取、證據驗證或不確定性升級時，先
載入 TypeSafe skill 並讀取當前官方文件；確定性規則、計算與副作用維持在應用程式程式碼
中，且 API 憑證只可保存在伺服器端。這是產品功能用途，不用於開發流程的路由。

Superpowers skills（`obra/superpowers`）可選用；缺少時照常依 overlay 流程工作。

## 流程變更

流程本身的變更由 overlay 的來源統一修改後再套用；本檔與 `workflow.yaml` 只在本專案的
檢查或安全規則變更時同步更新。
