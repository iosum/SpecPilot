# SpecPilot Code Review 規範與技術債盤點（AI 輔助開發版）

> **定位（對應 JD #8）：** 在 AI 輔助寫程式（Vibe Coding / Copilot）時代，資深工程師的核心價值在於扮演 **Reviewer 與架構把關者**——建立可重複執行的審查標準，主動識別並償還 AI 生成的技術債。

---

## 1. AI 輔助開發團隊 Code Review 檢核清單（Checklist）

### A. 架構與可維護性
- [ ] **禁止上帝檔案（God File）：** `Program.cs` 只做 DI 註冊與管線組裝；API 端點依業務領域拆入 `Endpoints/`。
- [ ] **DI 生命週期正確性：** `Singleton` 絕不可直接注入 `Scoped` 服務（避免 Captive Dependency 記憶體與併發錯誤）；檔案寫入均須以 `SemaphoreSlim` 或 `lock` 保護執行緒安全。
- [ ] **無重複程式碼（DRY）：** 個資遮罩（`InputGuardrail.MaskPii`）、預覽元件（`JsonPreview` / `MarkdownPreview`）等跨頁邏輯須抽成共用模組。
- [ ] **跨平台意識：** Windows 專屬 API（如 WinRT OCR / PDF）必須以 `#if WINDOWS` 隔離並提供 Linux 容器降級方案。

### B. 資安與 AI Guardrails（絕不信任單一 Prompt！）
- [ ] **無硬編碼密鑰：** API Key、Webhook Secret 一律走環境變數或 Secret 注入，Log 與 `/health` 絕不可印出金鑰值。
- [ ] **Text-to-SQL 四道安全鎖完整：** 靜態白名單、唯讀連線、`LIMIT`/逾時、SQL 透明呈現缺一不可。
- [ ] **外部入口防濫用：** 公開 API 須掛載 Rate Limiting（`ai-api` 限流策略）；Webhook 須採固定時間 Secret 比對（`CryptographicOperations.FixedTimeEquals`）與冪等去重；寫入工具須保留 Human-in-the-Loop 確認。
- [ ] **防 XSS 與錯誤訊息不外洩：** 任何 AI 回覆轉 HTML 前須先 `HtmlEncode`；API 未預期例外統一回傳含 `TraceId` 的 `ProblemDetails`，不外洩 StackTrace。

### C. 測試與回歸保護
- [ ] **0-Token 決定性邏輯必有 xUnit 測試：** 任何資安守門員、切塊／Diff／切片演算法、帳務公式修改時，必須同步更新 `SpecPilot.Tests` 並通過 `dotnet test`（目前 41/41）。
- [ ] **套件弱點清零：** `dotnet restore` 不可遺留高嚴重性 `NU1903` 弱點警告（例：已將 `Microsoft.AspNetCore.OpenApi` 升至已修補的 `10.0.15`）。

---

## 2. 本專案真實技術債審計與重構紀錄（面試實例）

| 編號 | 審計抓出的技術債（AI 初期快速迭代產生） | 處置狀態 | 實作細節 |
|---|---|---|---|
| **TD-01** | `Program.cs` 膨脹至 **532 行**，混雜 DI 設定與 26 條 API 端點 | ✅ **已重構償還** | 依領域拆為 4 支 `Endpoints/*.cs`（`DocumentAndMedia`、`Knowledge`、`AgentAndSql`、`IntegrationAndOps`），`Program.cs` 瘦身至 ~160 行並補上 OpenAPI Tags |
| **TD-02** | 缺少全域 API 例外保護與 Rate Limiting 限流 | ✅ **已補齊** | 新增 `/api/*` RFC 7807 `ProblemDetails`（附 `TraceId`、不外洩 StackTrace）＋ `AddRateLimiter("ai-api")`（60 次／分鐘防燒額度） |
| **TD-03** | `UsageTracker` P95 延遲在小樣本（2 筆）時因 `Math.Floor` 誤取最小值 | ✅ **已修正並鎖測試** | 改用標準 nearest-rank `Math.Ceiling` 公式，並寫入 `UsageAndMarkdownTests` 防止回歸 |
| **TD-04** | `Microsoft.AspNetCore.OpenApi 10.0.0` 連帶引入含 `NU1903` 弱點的 `Microsoft.OpenApi 2.0.0` | ✅ **已修補** | 升級至 `10.0.15`（`Microsoft.OpenApi 2.13.0`），達成 0 警告 0 弱點 |
| **TD-05** | `FallbackChatClient`、`AgentService`、`AudioTranscriber` 三處各自實作 429/503 重試迴圈 | 📋 **已登錄待排程** | 未來正式多模型規模化時，統一收斂至 `Microsoft.Extensions.Http.Resilience`（Polly）標準管線 |
| **TD-06** | `App_Data/*.json` 與記憶體 `PendingApprovalStore` 僅適合單機部署 | 📋 **已登錄待排程** | 水平擴展多 Pod 時遷移至 SQL Server 2025（含原生 `VECTOR`）＋ Redis 分散式 Session（見 [SAD.md](SAD.md#持久化檔案對照表app_data)） |
