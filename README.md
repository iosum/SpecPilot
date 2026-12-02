# SpecPilot

[![SpecPilot CI](https://github.com/iosum/SpecPilot/actions/workflows/ci.yml/badge.svg)](https://github.com/iosum/SpecPilot/actions/workflows/ci.yml)
[![Live Demo](https://img.shields.io/badge/Live_Demo-GitHub_Pages-0d6efd?logo=githubpages&logoColor=white)](https://iosum.github.io/SpecPilot/)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![xUnit Tests](https://img.shields.io/badge/xUnit_Tests-41_Passed-2ea44f)

會議紀錄 → 需求追溯小幫手（To B AI 工程求職作品集 Side Project，純 C# / ASP.NET Core .NET 10）。

> 🚀 **免安裝線上互動原型（GitHub Pages，免 API Key）：** [**立即開啟 SpecPilot Interactive Demo →**](https://iosum.github.io/SpecPilot/)
> 📐 **系統分析與架構文件：** [SAD.md](docs/SAD.md) ｜ [UAT_PLAN.md](docs/UAT_PLAN.md) ｜ [CODE_REVIEW_CHECKLIST.md](docs/CODE_REVIEW_CHECKLIST.md) ｜ [RUNBOOK.md](docs/RUNBOOK.md) ｜ [面試與 Demo 指南](docs/INTERVIEW_GUIDE.md)

## 專案結構

| 路徑 | 內容 |
|---|---|
| `src/SpecPilot.Web` | ASP.NET Core Blazor Web App（.NET 10，支援 Windows 本機與 Linux Docker 跨平台建置） |
| `tests/SpecPilot.Tests` | xUnit 單元測試專案（41 項 0-Token 測試：安全鎖、Guardrail、Diff、切音、費用與 XSS 防護） |
| `docs` | 正式文件包：[SAD.md](docs/SAD.md)（架構圖/流程圖/ERD/時序圖/Use Case/ADR）、[UAT_PLAN.md](docs/UAT_PLAN.md)、[CODE_REVIEW_CHECKLIST.md](docs/CODE_REVIEW_CHECKLIST.md)、[RUNBOOK.md](docs/RUNBOOK.md)、[INTERVIEW_GUIDE.md](docs/INTERVIEW_GUIDE.md) |
| `n8n` | 可直接匯入 n8n 的 Email 自動匯入 Workflow JSON |
| `Dockerfile` / `docker-compose.yml` | 多階段 Linux 容器建置（含 FFmpeg ＋ poppler-utils ＋ `/health` 探針）與一鍵啟動 |
| `k8s` | Kubernetes 部署範例（Deployment / Service / Secret 範本 / PVC / Liveness & Readiness Probe） |
| `.github/workflows/ci.yml` | GitHub Actions CI（自動 Restore → Build → xUnit Test → Golden 完整性檢查） |
| `demo-data` | 虛構的示範資料集與評估用標準答案 |
| `prototype` | 可點擊的 HTML 原型（純前端，不呼叫 AI） |

## 執行

### 方式一：本機直接啟動（需 .NET 10 SDK ＋ `GEMINI_API_KEY`）

```powershell
cd src/SpecPilot.Web
dotnet run --launch-profile http
# 開啟 http://localhost:5295
```

### 方式二：Docker Compose 一鍵啟動（F15）

```bash
cp .env.example .env   # 填入 GEMINI_API_KEY
docker compose up --build
# 開啟 http://localhost:5295（含資料持久化 Volume 與 /health 健康檢查）
# 若想連同 n8n 一起啟動：docker compose --profile automation up --build
```

### 執行單元測試（0-Token，免 API Key）

```bash
dotnet test SpecPilot.slnx
```

切換模型：修改 `src/SpecPilot.Web/appsettings.json` 的 `AI:Provider`（`Gemini` / `OpenAI`）與 `Model`。

## API

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/documents` | 示範文件清單 |
| GET | `/api/documents/{id}/file` | 取得原始檔案（圖片 / PDF / 錄音） |
| POST | `/api/documents/{id}/extract` | 對指定會議執行需求萃取，回傳結果、驗證與 Eval |
| POST | `/api/documents/{id}/ocr?engine=both` | 執行 OCR（`vision` / `windows` / `both`），回傳辨識文字與 CER 錯誤率 |
| POST | `/api/ocr/file` | 上傳任意圖片或 PDF 執行智慧分流（原生抽字 / OCR） |
| POST | `/api/rag/index` | 切塊並建立本機 JSON 向量索引（自動跳過過期版本） |
| POST | `/api/rag/ask` | RAG 問答（附引用來源、相似度門檻拒答、Guardrails） |
| POST | `/api/rag/eval` | 執行 20 題 RAG 標準評估（`demo-data/eval/qa_golden.json`） |
| GET / POST | `/api/requirements`、`/api/requirements/seed` | 查詢正式需求庫、載入前置基準需求 |
| POST | `/api/requirements/detect/{docId}` | F6 兩階段重複／衝突偵測（Embedding 粗篩 → LLM 精判） |
| POST | `/api/versions/diff` | F19 版本逐行差異、增量索引分析與 AI 變更摘要 |
| POST | `/api/documents/{id}/transcribe` | F18 會議錄音轉文字（含時間戳記、說話者辨識與 CER） |
| POST | `/api/audio/transcribe-m06` | F18 長錄音示範（M06 40 分鐘 MP3：FFmpeg 壓縮 → 靜音點切片 → 平行轉錄 → 時間平移合併） |
| GET / POST | `/api/agent/tools`、`/api/agent/chat`、`/api/agent/approve/{token}` | F7 AI Agent（Function Calling：6 個工具含讀寫分離與人工確認） |
| GET / POST | `/api/sql/schema`、`/api/sql/query` | F8 Text-to-SQL（SQLite 3 張正規化表 ＋ 四道唯讀安全鎖） |
| POST | `/mcp` | F9 MCP Server（官方 `ModelContextProtocol.AspNetCore` Streamable HTTP JSON-RPC 2.0，開放 5 個唯讀工具給外部 IDE / AI） |
| POST / GET | `/api/webhooks/ingest`、`/api/webhooks/logs`、`/api/webhooks/n8n-workflow` | F10 Workflow 自動化（n8n Email 收信 → Secret 驗證 ＋ 冪等去重 ＋ PII 遮罩 ＋ 自動萃取與衝突警示） |
| GET / DELETE | `/health`、`/api/usage` | F14 可觀測性（6 項子系統健康探針 ＋ 全站 Token / 延遲 / 費用 / Fallback 追蹤帳本） |
| GET | `/openapi/v1.json`、`/api-docs` | 自動生成的 OpenAPI 3.1 API 規格書與互動檢視頁 |

## 目前進度

- [x] F1 切塊與向量索引（本機 JSON + Cosine 相似度）
- [x] F2 會議摘要、F3 需求萃取與正式需求庫（Human-in-the-loop）
- [x] F4 RAG 跨會議問答（引用來源）＋ F5 相似度門檻拒答 ＋ 20 題 Eval
- [x] F6 重複／變更偵測（Embedding 粗篩 → LLM 精判）
- [x] F7 AI Agent（Function Calling：多輪自主工具呼叫、寫前人工核准與即時執行軌跡）
- [x] F8 Text-to-SQL（SQLite 唯讀查詢引擎 `query_sql` ＋ 四道安全鎖 ＋ SQL 與表格透明呈現）
- [x] F9 MCP Server（`ModelContextProtocol.AspNetCore` Streamable HTTP `/mcp` ＋ `/mcp-demo` 互動測試頁）
- [x] F10 Workflow 自動化（n8n Webhook API `/api/webhooks/ingest` ＋ 可匯入 `n8n/specpilot-email-ingest.workflow.json` ＋ `/webhooks` 互動測試頁）
- [x] F11 模型切換（Gemini / OpenAI ＋ 429/503 自動備援模型）
- [x] F12 安全防護（0-Token Input Guardrail、個資遮罩、防 Prompt Injection、SQL 四道安全鎖）
- [x] F13 品質評估（20 題 RAG Eval ＋ 需求萃取 Recall/Precision ＋ OCR/STT CER）
- [x] F14 用量與追蹤儀表板（`/usage` Token / 費用 / P95 延遲 / Fallback 統計 ＋ `/health` 健康檢查端點）
- [x] F15 一鍵啟動與容器化部署（跨平台多階段 `Dockerfile` ＋ `docker-compose.yml` ＋ `k8s/` 部署檔）
- [x] F16 自動測試與建置（`SpecPilot.Tests` 41 項 xUnit 單元測試 ＋ `.github/workflows/ci.yml` GitHub Actions CI）
- [x] F17 OCR（傳統 Windows OCR vs Vision LLM + PDF 智慧分流）
- [x] F18 會議錄音轉文字（M05 3 分鐘 / M06 40 分鐘：FFmpeg 靜音點切片、平行轉錄、時間跳播、匯出 `.srt` / `.md` / 同名 Audio+SRT `.zip`）
- [x] F19 文件版本差異（LCS Diff + 增量索引 SHA-256 分析 + AI 摘要）

> ✅ **SPEC v0.3 全部 19 項功能（F1～F19）已完成！**

待辦想法請見 [TODO.md](TODO.md)，開發與面試觀念整理請見 [QA.md](QA.md)。
