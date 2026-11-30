# Playback

Playback 幫你記錄課堂同會議，跟住即時逐字稿同 AI 筆記，亦可以就當中嘅內容提問，再由引用返去睇原文。

## 本機開發

需要 .NET 10 SDK、Node.js 同 pnpm。如果用本機 MongoDB，亦需要 Docker Desktop。
喺 repo 根目錄用以下指令啟動。

```powershell
pnpm.cmd dev
```

開啟 [http://127.0.0.1:5173/](http://127.0.0.1:5173/)。首次啟動會安裝缺少嘅依賴。使用本機 MongoDB 時，啟動指令會按需要開啟 container。設定、錄音方式同已知限制見[本機開發指南](app/README.zh-HK.md)。

## 程式同測試入口

| 目錄 | 用途 |
| --- | --- |
| `app/` | React 前端、.NET API 同後端專案、Python workers，以及驗證工具。見[程式結構](app/STRUCTURE.md)。 |
| `docs/` | 產品需求、技術決定同部署指南。見[文件索引](docs/README.md)。 |
| `scripts/` | 可行性研究同[入門教學](scripts/README.zh-HK.md)。 |
| `demo/` | [C# 練習](demo/csharp-practice/README.md)同 Hello World。 |

裝好依賴後，可以由 repo 根目錄執行以下指令。NuGet restore 只用本機 cache，後端檢查用離線資料。

```powershell
dotnet restore app/checks/Playback.Checks.csproj --configfile app/checks/NuGet.Offline.Config -p:NuGetAudit=false
dotnet run --project app/checks/Playback.Checks.csproj --no-restore -p:UseAppHost=false -p:OutputPath=bin/verification/net10.0/
npm.cmd --prefix app/web run build
```

Browser、MongoDB 同 live 檢查嘅入口同前置條件見[驗證指南](app/STRUCTURE.md#checks)。

如果你更新咗舊 checkout，本機錄音、備份同驗證結果可能仲喺 `app-temp/data/`。先停低舊程式，將本機資料搬去 `app/data/`，保留已經喺 `app/data/test-audio/` 嘅測試素材。如有同名檔案，先核對內容再決定點合併。Docker Compose 沿用原有嘅 MongoDB volume。

## 部署

根目錄嘅 [`Dockerfile`](Dockerfile) 將前端同 API 打包成一個 image。[Cloud Run 部署指南](docs/cloud-run-deployment.md)有 build、登入同部署設定。

