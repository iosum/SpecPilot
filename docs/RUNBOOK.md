# SpecPilot 線上服務維運與故障排查手冊（Operations Runbook）

> **定位（對應 JD #9）：** 針對生產環境常見故障提供標準化 3 分鐘快速診斷與復原步驟（SOP），確保服務穩定性與成本可控。

---

## 1. 第一時間快速體檢（30 秒內完成）

1. **檢查健康探針：**
   ```bash
   curl -i http://localhost:5295/health
   ```
   - `HTTP 200` + `"status": "Healthy"`：核心元件皆正常。
   - `HTTP 503` + `"status": "Unhealthy"`：檢視 `checks` 陣列中標記 `Unhealthy` 的子系統（API Key / DemoData / SQLite）。
2. **檢查近期錯誤、延遲與降級：**
   - 開啟 `/usage` 或呼叫 `GET /api/usage`，確認 `failedCalls`、`fallbackCalls`（429/503 降級次數）、`p95ElapsedMs` 與異常 `TraceId`。
3. **憑使用者回報的 `TraceId` 查 Log：**
   - 所有 AI 呼叫皆輸出結構化日誌：`AI_USAGE TraceId=... Category=... Model=... InTok=... OutTok=... ElapsedMs=... Fallback=... Succeeded=...`
   - 所有 `/api/*` 未預期錯誤亦記錄 `Unhandled API exception ... TraceId=...`。

---

## 2. 常見生產事故排查 SOP（6 大情境）

### 情境 A：主力 LLM 持續回傳 `429 Rate Limit` 或 `503 Service Unavailable`
- **現象：** `/usage` 頁面的 `Fallback` 次數飆升，或使用者回報延遲變高／報錯。
- **系統自動防禦：** `FallbackChatClient`、`AgentService`、`AudioTranscriber` 會自動依序切換 `FallbackModels`（`gemini-3.5-flash-lite` → `gemini-3.5-flash`）。
- **人工處置：**
  1. 檢查外部供應商狀態頁與 API 配額。
  2. 若整家供應商（如 Gemini）區域性故障，修改環境變數 `AI__Provider=OpenAI` 並確認 `OPENAI_API_KEY` 已注入，重啟容器即可無縫切換供應商（無需改程式碼）。

### 情境 B：AI Token 帳單異常飆升
- **現象：** `/usage` 顯示 `TotalEstimatedCostUsd` 或 `TotalCalls` 短時間暴增。
- **排查步驟：**
  1. 在 `/usage` 的「依功能分類統計」定位是 `Agent`、`Chat`、`AudioSTT` 還是 `Embedding` 異常。
  2. 檢查 `GuardrailSavedCalls` 與是否觸發 Rate Limiter（`HTTP 429`）；若某外部 Webhook 狂打，立即輪換 `SPECPILOT_WEBHOOK_SECRET`。
  3. 檢查 `AgentService.MaxRounds` 是否觸頂（防無窮迴圈機制預設上限 6 輪）。

### 情境 C：RAG 回答出現過時規格，或向量索引檔損毀
- **現象：** `/health` 顯示 `向量資料庫` 為 `Degraded`，或搜尋不到最新文件。
- **復原 SOP：**
  1. 呼叫 `POST /api/rag/index`（或在 `/rag` 點「🔄 重建索引」）一鍵重算最新 6 份有效文件（自動排除 `SupersededBy != null` 的過期版本）。
  2. 透過 `GET /api/rag/index` 確認 `ready: true` 且 `skippedSupersededDocIds` 包含舊版（如 `M03v1`）。

### 情境 D：SQLite Text-to-SQL 查詢異常或資料未同步
- **現象：** `/health` 的 `SQLite Text-to-SQL` 異常，或統計筆數與 `/requirements` 不符。
- **復原 SOP：**
  1. `App_Data/specpilot.db` 為衍生查詢庫（Source of Truth 為 `requirements-store.json` + `demo-data`），若鎖檔或損毀可直接刪除 `specpilot.db` 後呼叫 `GET /api/sql/schema`，系統會自動重建 3 表並重新同步。
  2. 若出現頻繁 `Lock 1` 攔截紀錄，檢查是否有人試圖對 `/api/agent/chat` 或 `/api/sql/query` 進行 SQL 注入探測。

### 情境 E：長錄音（F18）轉錄失敗或逾時
- **現象：** `/health` 顯示 `FFmpeg 長音訊引擎` 為 `Degraded`，或長音檔單段失敗。
- **排查步驟：**
  1. 確認主機或 Docker 容器內 `ffmpeg -version` 與 `ffprobe -version` 可正常執行。
  2. 調整 `appsettings.json` 的 `Audio:MaxParallelSlices`（預設 `3` 降為 `1～2`）降低同時對外部 API 的併發壓力。

### 情境 F：n8n Webhook 一直收不到或重複觸發
- **現象：** n8n 端收到 `HTTP 401` 或重複寄送同一封會議 Email。
- **排查步驟：**
  1. `HTTP 401`：核對 n8n Header `X-Webhook-Secret` 與主機環境變數 `SPECPILOT_WEBHOOK_SECRET` 是否一致。
  2. 重複送件：檢視 `GET /api/webhooks/logs`，確認 n8n 有傳入穩定的 `externalEventId`（Email `Message-Id`）；系統命中冪等去重時會回傳 `duplicateSkipped: true` 且消耗 `0 Token`。
