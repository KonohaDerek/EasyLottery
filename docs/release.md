# 發布策略

EasyLottery 目前是 ASP.NET Core + Vue 3 的 Web 應用，正式部署方式是 Docker／容器，不是 Tauri 桌面應用。Repository 目前沒有 Tauri project、Rust workspace 或 `src-tauri/tauri.conf.json`，因此不會保留桌面封裝 workflow，避免建立 tag 後產生必然失敗的 release。

## 版本驗證

每個 Pull Request 與 `main` 的變更都由 CI 執行：

- .NET SDK 10 restore、Release build
- Domain 與 API tests
- OpenSpec validation
- Playwright browser tests

建立版本標籤前，請先確認 CI 通過並在本機執行：

```bash
dotnet test EasyLottery.generated.sln --no-restore
dotnet build src/EasyLotteryAPI/EasyLotteryApi.csproj --configuration Release --no-restore
```

## Docker 發布

使用 `docker compose build` 產生 Web host image，再以獨立 volume 保存 `/data`。啟動後請依 [Passkey 與 OBS 權限](security.md) 設定 admin email、RP ID／Origin 與首次註冊來源限制，並將網站限制在可信任的 HTTPS 反向代理後方：

```bash
docker compose build api
docker compose up -d api
```

建立 `v*` release tag 後，GitHub Actions 會自動將 Docker image 發佈到 GitHub Container Registry（GHCR）。例如：

```bash
git tag v1.2.3
git push origin v1.2.3
```

Workflow 會發佈以下 image tags：

- `ghcr.io/konohaderek/easylottery:v1.2.3`
- `ghcr.io/konohaderek/easylottery:1.2.3`
- `ghcr.io/konohaderek/easylottery:1.2`
- `ghcr.io/konohaderek/easylottery:latest`（穩定版 tag；含 `-rc`、`-beta` 等 pre-release tag 不會更新 `latest`）
- `ghcr.io/konohaderek/easylottery:sha-<commit>`

GHCR image 使用 workflow 內建的 `GITHUB_TOKEN`，不需要額外建立 registry 密碼；首次發佈後可在 GitHub repository 的 Packages 設定調整可見性與存取權限。

## Blazor 退役回滾

退役前的原始碼版本為 `b3fae608d42d3eccb456e4fc3c3cd5ca54be3b51`。本次變更只調整前端、靜態檔與路由，無資料、YAML 或 SQLite migration，回滾時保留既有 `/data` volume。

原始碼回滾時，在交付分支對實際的退役 commit 執行 `git revert <removal-commit-sha>`，經 CI 驗證後重新建置及部署。若退役變更分成多個 commit，依反向順序逐一 revert。Vue `outDir` 與 API `Dockerfile` 的輸出及複製路徑必須一起還原，並恢復 Wasm 專案、相依套件與原有路由。

容器回滾時，先從 GHCR 發布紀錄選定退役前已驗證的 immutable image tag（`ghcr.io/konohaderek/easylottery:sha-<previous-commit>` 或對應版本 tag）。在部署設定的 `api.image` 指定該完整 tag，再執行下列指令，使用既有的環境設定、port 與 `/data` volume。

```bash
docker compose pull api
docker compose up -d --no-build api
```

部署前確認解析後的 image 為選定的舊版 tag。部署後檢查 `/health/live`、`/health/ready`、管理登入與 OBS 頁面。本節提供操作步驟，本次工作僅更新文件。
