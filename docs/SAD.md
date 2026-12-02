# SpecPilot 系統分析與設計文件（SA/SD — System Analysis & Design）

| 項目 | 內容 |
|---|---|
| **系統名稱** | SpecPilot — 會議紀錄 → 需求追溯與 To B AI 知識庫小幫手 |
| **文件版本** | v1.0（對應實作版本 SPEC v0.3，F1～F19 全數完工） |
| **技術堆疊** | .NET 10 / ASP.NET Core Blazor Server + Minimal API、SQLite、`Microsoft.Extensions.AI`、`ModelContextProtocol.AspNetCore`、FFmpeg、PdfPig、Docker / Kubernetes |
| **即時 API 規格** | `GET /openapi/v1.json`（OpenAPI 3.1）與互動檢視頁 `/api-docs` |
| **配套文件** | [README.md](../README.md)、[UAT_PLAN.md](UAT_PLAN.md)、[CODE_REVIEW_CHECKLIST.md](CODE_REVIEW_CHECKLIST.md)、[RUNBOOK.md](RUNBOOK.md) |

---

## 1. 商業痛點與系統邊界

### 1.1 問題定義
在 To B 系統建置專案中，需求來源高度分散（文字會議紀錄、歪斜掃描 PDF、白板照片、多人中英混雜長錄音、臨時變更 Email），且隨專案推進持續改版。PM、SA 與工程師常面臨三大痛點：
1. **需求難追溯：** 客戶質疑「當初沒這樣說」或新人接手時，無法快速查到「哪條需求是誰、在哪場會議的哪一段提出的」。
2. **變更與衝突難察覺：** 後續會議推翻先前決議（例如「兩層簽核」改為「三層簽核」）或不同會議重複提出同一需求時，人工比對極易遺漏。
3. **跨工具查詢斷裂：** 寫程式的工程師（IDE）、追統計的主管（報表）與收信的外部流程（Email/Teams）各自為政。

### 1.2 系統邊界與角色
- **主要角色：** PM / SA（上傳與審核需求）、開發工程師（透過網頁或 IDE MCP 查詢規格）、主管（透過 Text-to-SQL 查詢統計）、外部自動化系統（n8n Webhook）。
- **核心設計原則：** AI 只做「萃取、比對、檢索、草擬」，**所有正式需求寫入與修改均保留 Human-in-the-Loop 人工確認**，且透過多層 Guardrails 防範幻覺、個資外洩與危險指令。

---

## 2. 系統架構圖（System Architecture）

```mermaid
flowchart TD
    subgraph Client["接入與展示層 (Presentation & Integration)"]
        UI["Blazor Interactive Server UI<br/>(10 個功能頁 + Preview/Raw 切換)"]
        API["REST Minimal API + OpenAPI<br/>(/api/*, /openapi/v1.json, /health)"]
        MCP["MCP Server<br/>(POST /mcp, JSON-RPC 2.0, 5 唯讀工具)"]
        N8N["外部自動化 n8n<br/>(Email/Slack -> POST /api/webhooks/ingest)"]
    end

    subgraph Guard["安全防護與可觀測層 (Security & Observability)"]
        IG["InputGuardrail<br/>(0-Token 攔截 + PII 個資遮罩)"]
        SQLG["SqlSafetyGuard<br/>(4 道 SQL 唯讀安全鎖)"]
        WHG["WebhookLogStore<br/>(FixedTimeEquals Secret + 冪等去重)"]
        OBS["UsageTracker & SystemHealthService<br/>(TraceId / Token / P95 / 費用 / /health)"]
    end

    subgraph Domain["核心領域與 AI 服務層 (Core Application Services)"]
        INGEST["多模態前處理<br/>OcrPipeline(PdfPig/WinOCR/Vision)<br/>AudioTranscriber + AudioSlicer(FFmpeg)"]
        REQ["需求與版本引擎<br/>RequirementExtractor / ConflictDetector<br/>VersionDiffService(LCS + SHA-256)"]
        RAG["知識檢索與 Agent<br/>DocumentChunker / RagService<br/>AgentService(Pause-Resume) / AgentTools"]
        SQL["唯讀查詢引擎<br/>SqlQueryService(Mode=ReadOnly)"]
    end

    subgraph Infra["持久化與外部 AI 抽象層 (Infrastructure & Providers)"]
        MEAI["Microsoft.Extensions.AI<br/>FallbackChatClient + TrackingEmbeddingGenerator"]
        LLM["雲端 LLM / Embedding<br/>Gemini (主+備援) / OpenAI"]
        VDB[("Vector Store<br/>vector-index.json")]
        RDB[("SQLite DB<br/>specpilot.db (3 表)")]
        JDB[("JSON 持久化<br/>requirements / usage / webhook logs")]
    end

    UI --> IG & Domain
    API --> Domain & OBS
    MCP --> RAG
    N8N --> WHG --> IG --> Domain

    RAG --> SQLG --> SQL --> RDB
    Domain --> MEAI --> LLM
    MEAI --> OBS
    INGEST --> REQ
    REQ --> JDB
    RAG --> VDB
    SQL -.同步讀取.-> JDB
```

---

## 3. 端到端核心功能流程圖（Functional Flowchart）

```mermaid
flowchart LR
    A["多模態會議輸入<br/>文字 / PDF / 白板 / 長錄音 / n8n Email"] --> B{"檔案格式分流"}
    B -->|"原生 PDF / 文字"| C["PdfPig 原生抽字<br/>(0 Token)"]
    B -->|"掃描 PDF / 照片"| D["OCR 辨識<br/>Windows OCR vs Vision LLM"]
    B -->|"會議錄音 (>6分)"| E["FFmpeg 壓縮 + 靜音切片<br/>平行 STT + 時間平移合併"]
    B -->|"Email Webhook"| F["Secret 驗證 + 冪等去重<br/>+ PII 個資遮罩"]

    C & D & E & F --> G["人工檢視 / 修正<br/>(Human-in-the-loop)"]
    G --> H["F1/F19 結構切塊 + SHA-256<br/>增量更新向量庫 (跳過舊版)"]
    G --> I["F2/F3 Structured Output<br/>摘要 + 候選需求 + 原文驗證"]
    I --> J["F6 兩階段衝突偵測<br/>Embedding 粗篩 -> LLM 精判"]
    J --> K{"人工審核入庫"}
    K -->|"確認 / 合併 / 記錄變更"| L["正式需求庫 + 同步 SQLite"]

    H & L --> M["多元智慧查詢出口<br/>RAG 問答 / AI Agent / Text-to-SQL / MCP"]
```

---

## 4. 資料庫實體關聯圖（ERD）與資料表規格

`App_Data/specpilot.db` 採用 3 張正規化關聯式資料表供 **F8 Text-to-SQL** 進行精準 `COUNT / GROUP BY / JOIN` 統計，另搭配 JSON 持久化向量索引、用量帳本與 Webhook 收件紀錄：

```mermaid
erDiagram
    MEETINGS ||--o{ REQUIREMENTS : "first_proposed_in"
    MEETINGS ||--o{ REQUIREMENT_SOURCES : "referenced_by"
    REQUIREMENTS ||--o{ REQUIREMENT_SOURCES : "has_sources"
    MEETINGS ||--o{ DOCUMENT_CHUNKS : "chunked_into"

    MEETINGS {
        TEXT id PK "會議編號 (M01, M03v2, W01)"
        TEXT title "會議標題"
        TEXT meeting_date "會議日期 YYYY-MM-DD"
        TEXT format "markdown / ocr_pdf / audio"
        TEXT superseded_by FK "被哪一新版取代 (NULL=最新)"
        INTEGER is_latest "1=最新版, 0=舊版"
    }

    REQUIREMENTS {
        TEXT id PK "需求編號 (REQ-001)"
        TEXT title "需求標題"
        TEXT description "詳細需求說明"
        TEXT proposer "提出者姓名 (可為 NULL)"
        TEXT status "confirmed / pending"
        TEXT first_meeting_id FK "首次提出會議 ID"
        TEXT first_meeting_date "首次提出日期 YYYY-MM-DD"
        INTEGER change_count "變更與合併紀錄次數"
    }

    REQUIREMENT_SOURCES {
        INTEGER id PK "自動遞增主鍵"
        TEXT requirement_id FK "對應 requirements.id"
        TEXT doc_id FK "來源會議 ID 或 AGENT"
        TEXT quote "原文引用或逐字稿片段"
    }

    DOCUMENT_CHUNKS {
        TEXT id PK "段落編號 (M02-C05)"
        TEXT doc_id FK "來源文件 ID (僅最新版)"
        TEXT section "章節標題或錄音時間區間"
        TEXT content_hash "SHA-256 增量索引指紋"
        BOOLEAN is_suspicious "Prompt Injection 標記"
        FLOAT_ARRAY embedding "3072 維語意向量"
    }
```

### 持久化檔案對照表（`App_Data/`）
| 檔案 | 格式 | 用途 | 未來正式環境升級對應 |
|---|---|---|---|
| `specpilot.db` | SQLite | 3 張正規化業務表（唯讀 Text-to-SQL 查詢目標） | SQL Server 2025 / PostgreSQL（搭配 `db_datareader` 唯讀帳號） |
| `vector-index.json` | JSON | 切塊文字、Metadata 與 3072 維向量 | SQL Server 2025 `VECTOR` 型別 / pgvector / Qdrant |
| `requirements-store.json` | JSON | 正式需求庫、變更歷程與需求向量 | 整合至關聯式 DB `requirements` + `requirement_history` |
| `usage-ledger.json` | JSON | 最近 500 筆 AI 呼叫 TraceId、Token、延遲、費用 | OpenTelemetry → Azure Monitor / Grafana |
| `webhook-logs.json` | JSON | Webhook 收件紀錄與 `ExternalEventId` 冪等去重 | 資料庫 Unique Index / Redis Idempotency Key |

---

## 5. 核心時序圖（Sequence Diagrams）

### 5.1 時序圖 A：RAG 問答與雙層拒答／防注入流程（F4 + F5 + F12）

```mermaid
sequenceDiagram
    actor User as PM / SA
    participant Rag as RagService
    participant VDB as JsonVectorStore
    participant LLM as FallbackChatClient

    User->>Rag: 提問（例如「簽核清單匯出 Excel 是誰提的？」）
    Rag->>LLM: 產生問題向量 (Embedding)
    LLM-->>Rag: 回傳 3072 維查詢向量
    Rag->>VDB: Cosine 相似度搜尋 Top-K（僅最新版文件）
    VDB-->>Rag: 回傳候選段落與最高分數 TopScore

    alt TopScore < 0.67（第一層門檻拒答）
        Rag-->>User: 直接回覆「找不到相關紀錄」（0 LLM Token）
    else TopScore >= 0.67
        Rag->>Rag: 檢查 isSuspicious 段落，注入防 Prompt Injection 警告
        Rag->>LLM: 串流呼叫 Chat（System 規則 + 檢索段落）
        LLM-->>Rag: 串流 Token（若遇 429/503 自動切備援模型）
        Rag-->>User: 即時輸出附會議來源引用的回答
    end
```

### 5.2 時序圖 B：AI Agent 寫前人工核准與自動 GET 驗證閉環（F7）

```mermaid
sequenceDiagram
    actor User as PM / SA
    participant Guard as InputGuardrail
    participant Agent as AgentService
    participant LLM as Gemini API
    participant Store as RequirementStore + Vector + SQLite

    User->>Agent: 「幫我新增一條需求並更新向量庫，寫完再重查確認」
    Agent->>Guard: Inspect(input)（0-Token 攔截 + PII 遮罩）
    Guard-->>Agent: 通過（回傳淨化後文字）

    Agent->>LLM: Round 1（Prompt + 6 個工具 Schema）
    LLM-->>Agent: tool_call: add_requirement(title, proposer, ...)

    Note over Agent: 偵測為 WriteTool -> 暫停執行並保存 Session
    Agent-->>User: ⏸️ 顯示寫入參數預覽卡片，等待人工核准

    User->>Agent: 點擊「✅ 核准並執行寫入」
    Agent->>Store: 寫入需求 + 增量 Upsert 單筆向量 + 同步 SQLite
    Store-->>Agent: 回傳新編號（如 REQ-013）與成功 JSON

    Agent->>LLM: Round 2（將寫入成功 JSON 送回迴圈）
    LLM-->>Agent: tool_call: list_requirements / query_sql（自動驗證）
    Agent->>Store: 執行唯讀查詢
    Store-->>Agent: 回傳含最新需求的清單
    Agent->>LLM: Round 3（彙整驗證結果）
    LLM-->>Agent: 輸出最終確認回答
    Agent-->>User: 顯示完整回答與每一輪 Tool Call Trace
```

### 5.3 時序圖 C：F8 Text-to-SQL 四道安全鎖唯讀查詢流程

```mermaid
sequenceDiagram
    actor User as 主管 / PM
    participant Agent as AgentService
    participant LLM as LLM (無 DB 權限)
    participant Guard as SqlSafetyGuard
    participant DB as SQLite (Mode=ReadOnly)

    User->>Agent: 「每個月提出幾條需求？哪場會議最多？」
    Agent->>LLM: 傳送問題 + 3 張表白名單 Schema 文字
    LLM-->>Agent: 草擬 SQL 字串（SELECT ... GROUP BY ...）
    Agent->>Guard: Lock 1：白名單 SELECT/WITH、禁註解/分號/DDL/系統表
    alt 偵測到危險語法（如 DROP / ; DELETE / PRAGMA）
        Guard-->>Agent: 🛑 立即攔截並回傳觸發的安全鎖名稱
    else 通過 Lock 1（並自動補上 LIMIT 50）
        Guard-->>Agent: 回傳安全正規化 SQL
        Agent->>DB: Lock 2 & 3：開啟 Mode=ReadOnly 連線（限 50 筆 / 5 秒逾時）
        DB-->>Agent: 回傳精準統計表格
        Agent->>LLM: 送回查詢結果 JSON 轉成人話摘要
        LLM-->>Agent: 回傳流暢中文結論
        Agent-->>User: Lock 4：同時呈現「實際執行 SQL + 原始表格 + AI 摘要」
    end
```

---

## 6. 使用案例規格表（Use Cases）

| 編號 | 使用案例名稱 | 參與者 | 前置條件 | 主要流程摘要 | 驗收與保護機制 |
|---|---|---|---|---|---|
| **UC-01** | 多模態會議紀錄匯入與需求萃取 | PM / SA | 具備文字、PDF、白板照片或錄音檔 | 系統依格式分流（PdfPig／OCR／FFmpeg 切段 STT）→ 人工修正 → 萃取結構化摘要與候選需求 | 原文存在驗證、專案成員驗證、CER 與 Recall/Precision 可量化 |
| **UC-02** | 重複與需求衝突偵測入庫 | PM / SA | 正式需求庫已有前置基準需求 | 新候選需求先經 Embedding 粗篩 Top-3，達門檻（≥ 0.65）再由 LLM 精判衝突／重複 → 人工決定合併或建變更紀錄 | 衝突明確指向既有 REQ 編號並保留歷史變更軌跡 |
| **UC-03** | 跨會議 RAG 問答與幻覺拒答 | PM / 工程師 | 向量索引已建立（僅最新版） | 提問 → 向量檢索 → 相似度不足直接 0-Token 拒答；足額則附來源引用回覆 | 20 題 Golden Eval 驗證拒答與防 Prompt Injection |
| **UC-04** | 文件版本差異與增量索引 | SA / PM | 同一場會議有 v1 與 v2 | 純 C# LCS 逐行 Diff → SHA-256 比對跳過未變段落 → LLM 整理業務影響摘要 | 舊版留底供稽核，但不參與預設 RAG 搜尋 |
| **UC-05** | AI Agent 跨工具查詢與寫前核准 | PM / SA | 系統就緒 | 0-Token Guardrail 檢查 → 多輪工具呼叫；寫入工具強制 Pause 等人工核准後執行並驗證 | 亂碼／Injection 0 Token 攔截；未核准不異動 DB |
| **UC-06** | 自然語言統計報表（Text-to-SQL） | 主管 / PM | SQLite 已同步 3 張表 | Agent 依 Schema 產生 SQL → 通過四道安全鎖唯讀查詢 → 顯示 SQL 與表格 | 13 種 SQL 攻擊 100% 攔截，統計數字由 DB 精準計算 |
| **UC-07** | 外部 IDE 透過 MCP 查詢規格 | 開發工程師 | IDE 設定 `http://host/mcp` | `initialize` → `tools/list` 探索 5 個唯讀工具 → `tools/call` 取得專案資料 | 最小權限原則：僅開放唯讀工具，不暴露寫入工具 |
| **UC-08** | Email 觸發 n8n 自動匯入與衝突警示 | n8n / PM | 已設定 `X-Webhook-Secret` | n8n 收信送 `POST /api/webhooks/ingest` → Secret 驗證＋冪等去重＋PII 遮罩 → 自動索引與衝突偵測 → 回傳警示文案 | 錯誤 Secret 回 401；重複 `Message-Id` 0 Token 跳過 |

---

## 7. 架構決策紀錄（ADR — Architecture Decision Records）

| ADR | 決策主題 | 採用方案 | 放棄方案與取捨理由（含實測數據） |
|---|---|---|---|
| **ADR-01** | PDF 與影像辨識分流 | **PdfPig 原生優先 → Windows OCR / Vision LLM 並排** | 全部丟 Vision LLM 太貴且慢。實測原生 PDF 走 PdfPig 僅 **27 ms、0 Token**；手寫白板 `W01` 傳統 OCR 錯誤率 **38.8%**，Vision LLM 降至 **10.0%**，依場景分流兼顧成本與精度。 |
| **ADR-02** | 需求重複與衝突偵測 | **兩階段（Embedding Top-3 ≥ 0.65 → LLM 精判）** | 直接把所有既有需求全塞進 LLM 會隨專案成長爆 Token。兩階段粗篩可省掉大量無關需求的 LLM 呼叫，實測成功抓出 M05 衝突（`REQ-005`）與 M03v2 重複。 |
| **ADR-03** | Agent 成本與寫入安全 | **0-Token Input Guardrail ＋ 寫前 Pause/Resume 核准** | 只靠 LLM Prompt 拒答仍會浪費 System Prompt + Tool Schema（500～800 tokens）；前置規則攔截實現 0 Token 防護，寫入工具強制人工核准杜絕 AI 誤改資料。 |
| **ADR-04** | Text-to-SQL 資安防禦 | **四道縱深防禦（白名單＋`Mode=ReadOnly`＋50 筆/5 秒＋透明 SQL）** | 絕不信任單一 Prompt 禁令。程式端靜態白名單＋引擎層級唯讀連線確保即使被繞過也無法修改或刪表，並有 17 項 xUnit 測試回歸保護。 |
| **ADR-05** | MCP Server 暴露策略 | **Thin Adapter 複用 `AgentTools` ＋ Stateless Streamable HTTP（唯讀 5 工具）** | 不複製業務邏輯避免雙邊維護落差；選 Stateless HTTP 而非舊版 stdio 以便與現有 ASP.NET Core 共用狀態並支援 K8s 水平擴展；依最小權限原則僅開放唯讀工具。 |
| **ADR-06** | 跨平台容器化與模型抽離 | **`Microsoft.Extensions.AI` ＋ OS 條件編譯（WinRT / `pdftoppm`）** | 透過統一介面避免單一 LLM 廠商鎖死（支援 429/503 自動降級）；條件編譯讓專案兼顧 Windows 本機免費 OCR 與 Linux 輕量 Docker / K8s 部署。 |

---

## 8. 開發規範與品質把關摘要
- **API 契約：** 所有 REST 端點自動匯出至 `GET /openapi/v1.json`，並可於 `/api-docs` 互動檢視。
- **自動化測試與 CI：** `SpecPilot.Tests`（41 項 0-Token xUnit 測試）＋ `verify_golden.py`（71 條引用驗證）由 `.github/workflows/ci.yml` 於每次 push / PR 自動執行。
- **可觀測性與維運：** 透過 Decorator 模式集中追蹤所有 AI 呼叫（`TraceId`、Token、P95 延遲、費用、Fallback 次數），並提供 `GET /health` 六項子系統探針供 Docker / K8s 使用。
