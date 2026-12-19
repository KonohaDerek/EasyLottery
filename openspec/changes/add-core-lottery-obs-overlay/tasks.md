# Tasks

## 1. 持久化舞台狀態（ticket 1，PR for #307）

- [x] 1.1 新增 `CoreLotteryStage` 模型、獨立 YAML 文件與 SQLite 設定文件欄位；驗證：`dotnet build EasyLottery.generated.sln`。
- [x] 1.2 新增 `CoreLotteryStageRepository`（取得或建立、更新顯示資料、倒數、新一輪、輪替）；抽獎紀錄新保存時遞增 revision、清除倒數；驗證：YAML 與 SQLite 重啟後保留的 API 測試。

## 2. 唯讀投影與授權（ticket 1）

- [x] 2.1 新增 `core-lottery` OBS 資源類型；簽發只接受 `read`；驗證：`POST /api/obs-sessions` 的 control 要求得到 400。
- [x] 2.2 管理端點與 OBS 讀取端點；投影白名單；驗證：授權矩陣、投影欄位、揭曉冪等、new-round、rotate 測試。

## 3. 即時事件（ticket 1）

- [x] 3.1 `CoreLotteryStageHub` 與廣播（加入即收 snapshot、到期中止連線、rotate 推 null）；保存抽獎紀錄後廣播；驗證：SignalR hub 測試。

## 4. 驗證（ticket 1）

- [x] 4.1 Playwright 對真實 API 的授權與揭曉流程 spec；驗證：`npm test --prefix tests/e2e`。
- [x] 4.2 全套檢查：Vue typecheck／test／build、Domain 與 API 測試、`openspec validate --all --strict`、Playwright 全套。

## 5. OBS overlay 頁面（ticket 2，獨立 issue）

- [ ] 5.1 `/obs/core-lottery/:stageId` 與 realtime client（revision 排序、drawId 去重、重連以 snapshot 還原、伺服器時間校正倒數）。
- [ ] 5.2 安全狀態（缺 token、過期、無權限、找不到、斷線），不含管理 UI。
- [ ] 5.3 Vitest 與 Playwright 瀏覽器／畫面測試：透明背景、長名稱、1920×1080、1280×720、reduced-motion。

## 6. 管理頁整合（ticket 3，獨立 issue）

- [ ] 6.1 LotteryHomeView debounce 同步人數／籤數／目前獎項；「倒數後抽獎」；開新一輪。
- [ ] 6.2 產生唯讀 OBS 網址（只要求 read scope）與輪替連結。
- [ ] 6.3 E2E：管理頁重整或關閉、overlay 重開、重連後不重播、不重複揭曉；原生 OBS 列為待驗收（#269）。
