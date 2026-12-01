# 設計

Vue build 輸出到 API `wwwroot/vue`，Docker frontend stage 與 publish stage 使用同一路徑。根目錄 robots.txt 保留在 API `wwwroot`。刪除 Wasm tree、專案引用、framework middleware 與專屬測試及 DevServer CI step。

既有 Vue fallback 註冊同時提供已知 legacy 路由的 GET/HEAD 302，保留 query string。Vue 動態參數接受路徑 segment，既有正式 OBS fallback 的 GUID constraint 保留。Shop 功能開關沿用原本 fallback 行為，已知 legacy Shop 書籤仍重導向。未知 legacy 路徑明確回應 404。整數 editor ID 導向 Vue edit query。

移除 Blazor shell 後刪除其 CSP inline script hashes 與 WASM script permission。Vue shell 繼續由同源外部 script 載入。

## 驗證與觀測

執行 Vue typecheck、單元測試與 production build，執行 API 路由及安全標頭測試，並檢查 shell/E2E 語法與 diff。容器 smoke 與 Playwright 由使用者後續執行。CI smoke 保留 health live/ready，新增 Vue assets 正向檢查及退役資產 404 檢查。

## 回滾

詳見 `docs/release.md`。Vue outDir 與 Dockerfile 一起 revert，無資料、YAML 或 SQLite migration，保留既有資料 volume。
