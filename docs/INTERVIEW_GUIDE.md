# SpecPilot 求職履歷亮點與 5 分鐘面試 Demo 演練手冊

> **用途：** 將整個 SpecPilot 專案（SPEC v0.3 全部 19 項功能、`docs/SAD.md`、`docs/UAT_PLAN.md`、`docs/CODE_REVIEW_CHECKLIST.md`、`docs/RUNBOOK.md`、41 項 xUnit 測試）濃縮為可直接放進履歷的 STAR 亮點與面試現場操作劇本。

---

## 一、履歷直接貼上區（STAR 量化版）

### 版本 A｜精簡版（適合 1 頁履歷，4 個子彈點）
**SpecPilot — 企業會議紀錄與需求追溯 AI 知識庫系統（.NET 10 / Blazor / SQLite / Docker）**
- **多模態資料管線與增量索引：** 以純 C# / ASP.NET Core 建置支援文字、掃描 PDF、白板照片與長錄音的需求追溯平台；實作 PdfPig 原生分流（原生 PDF 27 ms、0 Token）、傳統 Windows OCR vs Vision LLM 並排評測（白板 CER 從 38.8% 降至 10.0%，掃描檔達 0.2%）、FFmpeg 靜音點切片平行轉錄（40 分鐘錄音壓縮 -75%、28 秒完成、CER 7.89%），並透過 LCS Diff 與 SHA-256 增量索引兼顧版本追溯與向量庫一致性。
- **企業級 RAG、衝突偵測與 AI Agent：** 建置結構感知切塊與雙層拒答 RAG（20 題 Golden Eval 達 100% 檢索命中、100% 拒答與防 Prompt Injection）；採兩階段語意比對（Embedding 粗篩 → LLM 精判）抓出跨會議需求衝突；設計 0-Token Input Guardrail（擋亂碼／注入＋台灣個資 PII 遮罩）及讀寫分離 Agent（寫入前 Pause/Resume 人工確認＋增量更新向量與 SQLite）。
- **Text-to-SQL 安全沙箱、MCP Server 與 n8n 自動化：** 打造四道安全鎖唯讀 Text-to-SQL 引擎（靜態白名單、`Mode=ReadOnly`、50 筆／5 秒上限、SQL 與表格透明稽核）；透過官方 `ModelContextProtocol.AspNetCore` 以 Thin Adapter 暴露 5 個唯讀 MCP 工具（`/mcp`）供外部 IDE 即插即用；開放具固定時間 Secret 驗證與 `Message-Id` 冪等去重的 n8n Webhook 自動匯入管線。
- **LLMOps 可觀測性、SA/SD 文件與工程治理：** 以 Decorator 模式集中追蹤全站 Token、P95 延遲、429/503 自動降級與預估費用，並提供 `GET /health` 探針、OpenAPI 3.1.1（26 端點）、41 項 0-Token xUnit 測試、GitHub Actions CI、跨平台多階段 Linux Docker/K8s 部署檔，以及完整 SA/SD（架構圖／ERD／時序圖／ADR）、UAT 計畫與維運 Runbook。

### 版本 B｜強調「資深工程師 / SA」導向（適合投遞 SA / Tech Lead）
- **系統分析與架構主導：** 獨立完成痛點訪談收斂、MVP 垂直切分、靜態點擊原型（Prototype）對齊，並撰寫完整 SA/SD（4 層架構圖、流程圖、3 表 ERD、核心時序圖、8 項 Use Case、6 篇含數據 ADR）與 UAT 驗收計畫。
- **AI 開發品質與技術債管控：** 建立 AI 輔助開發團隊 Code Review 檢核標準，實際執行重構將 532 行 `Program.cs` 模組化為 4 支領域 Endpoints（瘦身 67%），補齊 RFC 7807 `ProblemDetails` 全域例外保護、60 req/min Rate Limiting，並以 41 項 xUnit 回歸測試＋CI 鎖死資安防線。

---

## 二、30 秒自我介紹轉場話術（如何漂亮說明「從 OutSystems 轉純 C# + AI」）

> 「我過去長期在 To B 企業系統與 MS SQL 實務現場，非常熟悉客戶需求反覆變更、簽核邏輯、資料追溯與權限合規的真實痛點。為了讓自己不只停留在低程式碼平台，我選擇用純 **C# / .NET 10** 從零架構並實作 **SpecPilot**——把企業最頭痛的多格式會議紀錄，做成一套可追溯、可量化評測、有四道資安防線且能透過 MCP 與 n8n 整合的 AI 系統。這也證明我不只能勝任 SA 需求分析與架構設計，也能從底層程式碼、單元測試到 Docker / 維運監控全程落地。」

---

## 三、面試現場 5 分鐘 Live Demo 劇本

> **賽前準備（面試前 3 分鐘）：**
> 1. 啟動 `http://localhost:5295`（確認 `GET /health` 全綠 `Healthy`）。
> 2. 瀏覽器先開好分頁（筆電記得善用左上角 `☰` 收合側邊欄讓畫面全寬！）。
> 3. **沒網路保底方案：** 若現場網路斷線，直接開 `prototype/index.html`（純離線可點擊原型）＋ `docs/SAD.md` 講架構！

| 時間 | 畫面 / 檔案 | 操作動作 | 要講的核心金句 |
|---|---|---|---|
| **0:00–0:30** | [docs/SAD.md](SAD.md) | 秀出 4 層架構圖 | 「To B 專案需求散落在文字、白板、掃描檔、錄音與 Email 裡，客戶改口時找不到證據。我先做了 SA/SD 與原型，再用 .NET 10 實作這套端到端系統。」 |
| **0:30–1:30** | `/ocr` → `/requirements` | 展示 PdfPig 原生分流 vs OCR 錯誤率 CER；切到需求庫看 `M05` 抓出 `REQ-005` 衝突 | 「我不把所有檔案傻傻丟 LLM：原生 PDF 先用 PdfPig 免費抽字；掃描檔才走 OCR 並計算 CER。匯入新錄音時先用 Embedding 粗篩、再交給 LLM 精判衝突，保留人工決策入庫。」 |
| **1:30–2:30** | `/rag` → `/versions` | 點一題可答題看來源引用，點 `Q16` 看 0-Token 門檻拒答；切到 `/versions` 看 LCS Diff 與 SHA-256 跳過 4/10 段 | 「RAG 做了雙層拒答防幻覺（20 題 Golden Eval 全達標），文件改版時保留舊版稽核、但從向量庫排除，並靠 SHA-256 增量索引省重算成本。」 |
| **2:30–3:45** | `/agent` | 點 **`🗄️ SQL：哪場會議需求最多？`** 看 AI 寫 SQL ＋ 表格；接著在下方直測區點 **`🛑 攻擊 1：DROP TABLE`** 與 **`🛑 攻擊 2：分號注入`**；簡述寫前人工核准 | 「RAG 不擅長算統計，所以我加了 SQLite Text-to-SQL。重點是 LLM 永遠碰不到 DB——C# 後端用四道安全鎖（白名單、唯讀連線、50 筆/5 秒、SQL 透明化）把刪庫風險鎖死；寫入工具也會先暫停等人工核准。」 |
| **3:45–4:30** | `/mcp-demo` → `/webhooks` | 點 `② tools/list` → `③ tools/call`（展示 ✨ 預覽無反斜線）；切 `/webhooks` 簡述 n8n Secret + 冪等去重 + PII 遮罩 | 「我用官方 C# MCP SDK 包出唯讀 `/mcp` 給 VS Code/Cursor 即插即用；外部 Email 自動匯入交給 n8n 觸發 Webhook，後端統一做 Secret 驗證、Message-Id 0-Token 冪等與個資遮罩。」 |
| **4:30–5:00** | `/usage` → `/api-docs` | 展示 6 項 `/health`、Token / 費用 / P95 延遲、OpenAPI 26 端點，口頭帶出 41 個 xUnit 測試與 Docker/K8s | 「上線靠可觀測性與工程品質：全站 AI 呼叫集中記帳追蹤 TraceId 與 429/503 降級；我有 41 個 0-Token xUnit 測試、CI、OpenAPI 規格書、Runbook 與跨平台 Docker/K8s 部署檔。」 |

---

## 四、對照 9 項「資深工程師 / SA」JD 面試速查表

| JD 要求 | 直接拿出的專案證據 | 30 秒答題重點 |
|---|---|---|
| **1. 需求訪談與分析** | `SPEC.md`、`SPEC-full.md`、`prototype/index.html` | 先收斂痛點、砍出 MVP 範圍、用可點擊原型對齊操作動線，把非核心進 `TODO.md` 防範圍蔓延 |
| **2. SA/SD 文件** | [docs/SAD.md](SAD.md) | 完整具備系統架構圖、功能流程圖、3 表 ERD、3 張核心時序圖、8 項 Use Case |
| **3. 技術溝通窗口** | `prototype/`、UI Trace 與 Preview 切換 | 善用原型與透明化介面（實際 SQL、來源引用、無反斜線預覽）讓非技術人員看得懂、敢信任 |
| **4. 架構規劃與技術選型** | [docs/SAD.md](SAD.md#7-架構決策紀錄adr--architecture-decision-records)（ADR-01～06） | 每個選型都有量化實測依據（CER、27ms 原生抽字、0-Token Guardrail、vendor 抽離） |
| **5. API 規格與開發規範** | `/openapi/v1.json`、`/api-docs`、[CODE_REVIEW_CHECKLIST.md](CODE_REVIEW_CHECKLIST.md) | OpenAPI 3.1.1 自動從程式生成（26 端點不脫節），搭配團隊 Code Review 規範 |
| **6. 交付與品質控管** | `SPEC.md` 里程碑、F13 Golden Eval、F16 CI | 垂直切片逐段交付驗證，每階段皆有量化 Eval 與自動化回歸測試把關 |
| **7. UAT 規劃與執行** | [docs/UAT_PLAN.md](UAT_PLAN.md)、`docker-compose.yml` | 不只是架測試站：備齊 12 項驗收清單、AI 量化門檻、獨立可重置 Docker 環境與簽核表 |
| **8. Code Review 與技術債** | [CODE_REVIEW_CHECKLIST.md](CODE_REVIEW_CHECKLIST.md)、`Endpoints/*.cs`、`SpecPilot.Tests` | 把 AI 當 Junior、自己當 Senior Reviewer：實戰拆分 532 行 `Program.cs`、修 P95 Bug、升套件清弱點、寫 41 測試防回歸 |
| **9. 線上穩定性與問題診斷** | `/usage`、`/health`、`ProblemDetails`、Rate Limit、[RUNBOOK.md](RUNBOOK.md) | 429/503 自動降級、TraceId 結構化追蹤、P95 延遲與成本帳本、限流保護、6 大故障排查 SOP |

---

## 五、高頻面試追問複習索引（詳解全在 [QA.md](../QA.md)）

| 面試官最愛追問 | 對應 [QA.md](../QA.md) 篇號 |
|---|---|
| RAG 完整流程、為什麼不用 Fine-tuning、相似度門檻怎麼定？ | **Q1～Q6、Q10～Q11** |
| 傳統 OCR vs Vision LLM、長錄音 40 分鐘怎麼處理不超時？ | **Q7～Q9、Q14** |
| 文件更新後向量庫怎麼保持一致、舊版會不見嗎？ | **Q13、Q18** |
| Agent 跟 Chatbot 差在哪？寫入資料庫怎麼控管？0-Token Guardrail 怎麼做？ | **Q15～Q17** |
| Text-to-SQL 怎麼防 AI 刪庫？大企業 500 張表怎麼挑表？ | **Q19** |
| MCP 跟 REST API / Function Calling 差在哪？為什麼開唯讀？ | **Q16、Q20** |
| 什麼時候用 n8n、什麼時候自己寫 C#？Webhook 冪等怎麼做？ | **Q21** |
| AI 上線怎麼控成本、做單元測試 CI、Docker 與 K8s 怎麼選？ | **Q22～Q24** |
| 如果要擴展成給 100 家企業用的 SaaS，架構要怎麼改？ | 見 `SPEC-full.md`（多租戶 RBAC、SQL Server 2025 `VECTOR`、Redis 分散式快取、K8s HPA） |
