## 1. 規格

- [x] 1.1 撰寫 proposal、design、tasks 與 spec delta，並通過 `openspec validate chat-announcement-tracked-delivery --strict`。

## 2. Domain 與儲存

- [x] 2.1 新增 `ChatAnnouncementAttempt` 模型、狀態常數與 `ChatAnnouncementTemplate` 渲染／平台限制／外洩檢查純函式；Domain 單元測試（`dotnet test tests/EasyLotteryDomainTests`）。
- [x] 2.2 將 `ChatAnnouncementAttempts` 加入 YAML 結果文件、SQLite config document 與 mapper，舊文件讀成空清單。
- [x] 2.3 新增 `ChatAnnouncementAttemptRepository`（GetOrCreatePending、TryClaim、Complete、ListForDraw），YAML 與 SQLite 皆在序列化 mutation 內執行。

## 3. API

- [x] 3.1 新增 `IChatAnnouncementAdapter` port 與只在 Development＋Testing 旗標註冊的 `MockChatAnnouncementAdapter`。
- [x] 3.2 新增 `ChatAnnouncementService`：目的地與阻擋原因、預覽、送出（逾時 → unknown）、對帳。
- [x] 3.3 新增 admin-only 端點並在 `Program.cs` 註冊。
- [x] 3.4 API 整合測試：權限、阻擋、預覽不寫入、404、並行冪等、failed、unknown、對帳、重整查詢、紀錄不變、YAML 與 SQLite（`dotnet test tests/EasyLotteryAPITests`）。

## 4. Vue

- [x] 4.1 新增 `core-lottery-records/announcements.ts` 型別與 helper，以及 Vitest。
- [x] 4.2 新增 `ChatAnnouncementPanel.vue` 並接入抽獎紀錄明細 dialog（`npm run typecheck`、`npm run test`、`npm run build`）。
- [x] 4.3 新增 Playwright spec `tests/e2e/vue-chat-announcement.spec.mjs`。

## 5. 驗證

- [ ] 5.1 以 Development API＋mock adapter 實際操作 app，記錄指令與結果；跑 `openspec validate --all --strict` 與全部測試。
