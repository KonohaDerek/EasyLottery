# Issue #270 Phase 5 前端退役

## 背景與目標

Vue 已接管管理、公開與 OBS 頁面。移除 Wasm 專案、Blazorise 與 WebAssembly host 相依，Vue 靜態檔由 API 自有 wwwroot 提供。

## 範圍

執行 issue 驗收項目 1、2、3、5，涵蓋 solution、API host、Dockerfile、Vite、開發設定、測試、CI 與目前文件。已知 `/legacy` 書籤以 302 移往 Vue，未知路徑回應 404，editor 書籤移至 edit query。

## 非目標

正式 smoke、release evidence、部署、CardHub 與 Domain 舊資料語意維持在此次範圍外。使用者要求只修改目前 worktree，交付為未提交變更。

## 風險與回滾

主要風險為靜態檔部署路徑與既有書籤相容性。回滾使用退役前 SHA `b3fae608d42d3eccb456e4fc3c3cd5ca54be3b51` 的原始碼或既有 GHCR image，操作步驟見 `docs/release.md`。
