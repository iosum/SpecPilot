# SpecPilot 開發與面試 Q&A 筆記

> 紀錄閱讀與實作 SpecPilot 過程中問過的問題，用**白話方式**整理，之後複習或面試前可以直接翻這份文件。

---

## Q0（總覽）：OCR、錄音轉文字、需求萃取、RAG 到底怎麼串在一起？

**最容易搞混的兩個重點先講：**
1. **OCR 跟錄音轉文字都不在路線 A 或路線 B**——它們都在最前面（第一關），負責把不同格式統一變成「純文字」。
2. **`RequirementExtractor.cs` 不吃 Embedding（向量）**，它直接吃純文字；變成純文字之後才兵分兩路（兩條都會用到）。

```mermaid
flowchart TD
    subgraph Stage1["第一關：前處理（全部統一變成純文字）"]
        T1["📝 文字檔 M01~M03\n直接讀文字"]
        T2["🔍 圖片 / PDF W01, M04\n走 OCR / PdfPig"]
        T3["🎙️ 錄音檔 M05, M06\n走 FFmpeg + 語音轉文字"]
    end

    MID["📄 統一產物：純文字（經人工確認修正）"]
    T1 --> MID
    T2 --> MID
    T3 --> MID

    subgraph LineA["路線 A：整理「需求清單」"]
        A1["RequirementExtractor.cs\n讀文字 → 產候選需求"]
        A2["ConflictDetector.cs\n比對需求庫（衝突 / 重複）"]
        A3["📋 正式需求庫\nrequirements-store.json"]
        A1 --> A2 --> A3
    end

    subgraph LineB["路線 B：建立「知識搜尋庫」"]
        B1["DocumentChunker.cs\n把文字切成小段落"]
        B2["Embedding API\n算出向量座標"]
        B3["💬 向量資料庫\nvector-index.json 供 RAG 問答"]
        B1 --> B2 --> B3
    end

    MID -->|"用途 1：抓需求"| A1
    MID -->|"用途 2：建搜尋庫"| B1
```

### 三句口訣（面試前看這三行就好）
1. **第一關：** 不管文字、圖片、PDF、錄音，**通通先變成純文字**（`/ocr`、`/audio`）。
2. **路線 A（找需求）：** 純文字 → `RequirementExtractor` → `ConflictDetector` → 需求庫（`/`、`/requirements`）。
3. **路線 B（查資料）：** 純文字 → `DocumentChunker` → Embedding → 向量庫 → RAG 問答（`/rag`）。

*(附註：系統裡有兩種完全不同的 Chunking——**音訊切片 `AudioSlicer.cs`** 是切 MP3 音檔給 STT API 吃；**文字切塊 `DocumentChunker.cs`** 是切純文字給 Embedding 建 RAG 索引用。)*

---

## Q1：為什麼 `RequirementExtractor` 的生命週期是 Scoped，而不是 Singleton？

### 先用咖啡廳比喻三種生命週期

在 ASP.NET Core 裡，註冊服務（DI）常見有三種活法：

| 生命週期 | 咖啡廳比喻 | 什麼時候產生與銷毀 |
|---|---|---|
| **Singleton** | 店裡的**咖啡機** | 開店（網站啟動）時買一台，所有客人都共用這一台，關店才收掉 |
| **Scoped** | 每桌客人的**點菜單** | 這組客人進來（一次請求）時發一張新的，結帳離開就收掉，不會跟隔壁桌混在一起 |
| **Transient** | **紙杯 / 衛生紙** | 每次跟店員要，都給一個全新的 |

### 回到問題：為什麼 `RequirementExtractor` 選 Scoped？

先說實話：**以目前的程式碼來說，改成 Singleton 也不會壞**，因為它現在還沒有連資料庫，也沒有記住客人的狀態。

但它刻意寫成 **Scoped**，有三個很實際的原因：

1. **以後要接資料庫（EF Core `DbContext`）時才不會撞車**
   資料庫連線一定是 **Scoped**（每個請求用自己的一條工作區，才不會 A 使用者改一半的資料跟 B 使用者混在一起）。
   ASP.NET Core 有一條硬規定：**「活得久的人（Singleton），不能去拿活得短的東西（Scoped）」**。
   就像全店共用的咖啡機，不能把某一桌的點菜單焊死在機器上——客人走了菜單還黏在上面，下一個客人來資料就全亂了。程式在開發模式啟動時甚至會直接報錯（這就是常聽到的生命週期衝突 / Captive Dependency）。
   `RequirementExtractor` 負責「做業務流程」，以後一定會把需求存進資料庫、記錄是誰按的、花多少 token，所以一開始就先給它 Scoped。

2. **它建一個新的幾乎不花力氣**
   對照一下專案裡其他服務為什麼是 Singleton：
   - `DemoDataRepository`：啟動時要去硬碟讀檔案、解析 JSON，**只讀一次大家共用比較省事** → Singleton
   - `IChatClient`：裡面管著跟 Gemini / OpenAI 溝通的網路連線池，**一直重建很浪費** → Singleton
   - `GoldenEvaluator`：單純算文字比對，沒有狀態 → Singleton
   - `RequirementExtractor`：只是把上面幾個工具拿過來排流程而已，建一個新的幾乎沒成本 → Scoped

3. **小補充：Scoped 在 API 跟 Blazor 畫面活多久？**
   - 呼叫 **Web API**（`/api/documents/M01/extract`）：活「這一次 HTTP 請求」的時間，回傳完就結束。
   - 開 **Blazor 網頁**（`Home.razor`）：活「你開著這個瀏覽器分頁連線」的時間，分頁關掉就結束。

> 🎤 **面試一句話答法：**
> 「像讀檔快取、HTTP 連線池這種重工又無狀態的底層資源用 Singleton；處理業務流程的 Service 預設用 Scoped，這樣之後接 EF Core 的 `DbContext` 或使用者上下文時，才不會踩到生命週期衝突。」

---

## Q2：`GoldenEvaluator.cs` 裡面有用到 AI 嗎？感覺只是文字比對 + C# LINQ？

**沒錯，它完全沒有用到 AI，就是純文字比對 + LINQ。**

這是故意的，原因有兩個：
1. **裁判自己要穩定：** AI 的回答每次可能稍微不一樣，所以「檢查 AI 有沒有亂講」的裁判，第一版刻意用寫死的規則——免費、跑很快、而且每次跑結果都一樣。
2. **它主要幫我們做兩件事：**
   - **防幻覺檢查：** 把標點符號和空白去掉後，檢查 AI 引用的那句原文是不是真的出現在會議紀錄裡，以及提出者是不是真的有在專案成員名單裡。
   - **算分數（Eval）：** 跟標準答案比對，算出**召回率**（該找的找到了幾成）跟**精確率**（找到的有幾成是對的）。

**它的缺點：** 只看字面、看不懂意思（例如「手機簽核」跟「行動裝置審批」字完全不同就會比對失敗）。所以我們在 [TODO.md](TODO.md) 規劃了之後要**保留規則式**，再多加 **Embedding 語意比對** 和 **LLM-as-Judge** 讓使用者自己選。

---

## Q3：M01 萃取需求為什麼沒有用到 RAG？

**因為整份會議紀錄放得進 LLM 的閱讀上限（Context Window）。**

可以把 LLM 想成一個記憶力有限的助理：
- **整份文件很短（像 M01 只有 2,600 字）：** 直接整份拿給他看就好，這叫直接塞進 Prompt。
- **文件很多、太長（像跨 7 份會議做問答）：** 一次塞不下，或是塞太多會變貴、變笨，這時候才需要先用 **RAG**「從資料庫搜出最相關的那幾段」，再拿去問 LLM。

所以 **不是每個 AI 功能都要套 RAG**，看資料量跟使用情境決定。

---

## Q4：`RequirementExtractor.cs` 的核心流程一定要綁死在示範文件上嗎？

**不需要，它是可以共用的。**

[RequirementExtractor.cs](src/SpecPilot.Web/Services/RequirementExtractor.cs) 真正的核心只有一句話：
> **給一段文字 → 套用 System Prompt → 呼叫 LLM 輸出固定 JSON 格式（Structured Output）**

目前為了讓 M01 先跑起來，它暫時直接去呼叫 `DemoDataRepository` 拿示範檔案，順便呼叫 `GoldenEvaluator` 打分數。之後照 [TODO.md](TODO.md) 把這兩塊拆開後，不管是使用者自己上傳檔案、貼上文字、OCR 辨識完的結果、錄音轉出來的逐字稿，還是 n8n 轉進來的 Email，**全部都可以丟進同一支核心來萃取需求**。（目前 OCR 頁面已經共用 `ExtractFromDocumentAsync` 做到這件事了！）

---

## Q5：傳統 OCR 跟 Vision LLM（多模態模型）有什麼差別？怎麼衡量準不準？

在 SpecPilot 的「🔍 OCR 辨識」頁面裡，我們同時實作了兩種引擎：

| 比較項目 | 傳統 OCR（`WindowsOcrService`） | Vision LLM（`VisionOcrService`） |
|---|---|---|
| **原理** | 用傳統影像演算法找字元形狀、逐行掃描 | 直接把整張圖片丟給多模態 LLM「看圖理解」 |
| **速度與費用** | 本機離線、**免費**、通常不到 0.5 秒 | 雲端呼叫、需花 Token、約 5～10 秒 |
| **擅長什麼** | 印刷清楚的文件（像正式公文、表格、掃描文字頁） | **白板流程圖（方框＋箭頭）、歪斜手寫註記、複雜版面** |
| **弱點** | 容易漏掉白板框線裡的字，看不懂箭頭流向，也常在中文間多出空白 | 較貴、較慢、不能完全離線（除非改地端 Vision 模型） |

### 怎麼量化 OCR 準不準？用 **CER（字元錯誤率）**

- **公式：** `CER = 編輯距離（最少要新增／刪除／替換幾個字） ÷ 標準原文總字數`
- **白話：** 標準答案有 100 個字，如果 OCR 結果要改 5 個字才跟標準答案一樣，CER 就是 **5%**。**越接近 0% 越好。**
- 在 [TextMatch.cs](src/SpecPilot.Web/Services/TextMatch.cs) 裡，我們用經典的 **Levenshtein 編輯距離演算法**計算 CER，並且先去掉空白與標點，只比較實質文字內容。

> 🎤 **面試一句話答法：**
> 「實務上不是一律用最貴的模型：乾淨的印刷 PDF 可以先用便宜又快的傳統 OCR；碰到白板流程圖、歪斜手寫註記或複雜版面，再交給 Vision LLM。我兩個都實作在 `IOcrService` 介面下，並用 CER 字元錯誤率量化比較。」

---

## Q6：OCR 的整體流程是什麼？辨識出來是 Markdown 檔嗎？後面怎麼接回需求萃取？

### High-Level 流程

```
圖片 / 掃描 PDF
   ↓ 步驟 1：OCR 辨識（傳統 OCR 或 Vision LLM）
純文字（記憶體中的 string）
   ↓ 步驟 2：人工確認／修正（Human-in-the-loop，網頁 textarea）
確認後的純文字
   ↓ 步驟 3：呼叫原本的 RequirementExtractor.cs
摘要、候選需求、程式驗證、Eval
```

### 三個關鍵觀念

1. **為什麼不管 OCR 準不準，都要有步驟 2（人工確認）？**
   AI 管線最怕「錯上加錯（Garbage in, garbage out）」。如果 OCR 把「50 萬」看成「5 萬」，或像傳統 OCR 在 W01 漏掉整排流程方框，後面的需求萃取再聰明也會萃出錯的結果。先讓人看一眼修正，成本最低、最能控管品質。
2. **步驟 2 裡面的不是 Markdown 檔案，只是純文字（`string`）**
   系統沒有在硬碟上多存 `.md` 檔。OCR 辨識完只回傳一個 `string`，放到網頁編輯框裡讓你改；未來接上 SQL Server 後，也是「原始圖片留檔、確認後的純文字直接存進資料庫欄位」，方便版本比對與 RAG 建索引。
3. **步驟 3 100% 共用原本的 `RequirementExtractor.cs`**
   所有不同格式的來源（文字檔、白板照片、掃描 PDF、未來的錄音檔），**差別只在「前處理」怎麼把它們轉成純文字**；一旦變成純文字，全部匯流進同一支 `RequirementExtractor.ExtractFromDocumentAsync()`，共用同一套 Prompt、JSON Schema、驗證與 Eval 邏輯。

> 🎤 **面試一句話答法：**
> 「我把整個輸入管線設計成『多模態前處理 → 統一轉成純文字 → Human-in-the-loop 確認 → 共用同一套需求萃取核心』，這樣新增圖片、PDF 或錄音來源時，後面的萃取與驗證程式碼完全不用重寫。」

---

## Q7：PDF 轉成 Word 會比較準嗎？100 多頁的大 PDF 適合用 OCR 嗎？

### 1. PDF 其實分兩種，不是每份都需要 OCR

| PDF 類型 | 特徵 | 正確做法 |
|---|---|---|
| **原生文字型 PDF**（Word / 系統匯出） | 滑鼠可以反白複製文字，檔案裡本來就有文字編碼 | **不需要 OCR、也不用轉 Word**。用程式套件（本專案用 `PdfPig`）直接抽文字，準確率接近 **100%**、免費、幾毫秒完成 |
| **掃描圖片型 PDF**（影印機掃描、拍照，像 M04） | 滑鼠反白不了，裡面只有一張一張圖片 | 就算拿去「PDF 轉 Word」，轉檔工具底層其實也是偷偷跑 OCR。準確率取決於底層 OCR 引擎，歪斜或手寫通常還是 Vision LLM 較準 |

**本專案實作的標準流程（智慧分流）：**
`收到 PDF → 逐頁先試著直接抽文字（PdfPig） → 抽得到就直接用（$0、跳過 OCR）；抽不到（掃描頁）才轉圖走 OCR。`

### 2. 如果 PDF 有 100 多頁，怎麼處理才不會慢又貴？

用 M04 實測估算：1 頁 Vision LLM 約 8 秒、1,800 tokens → 100 頁同步硬跑要 13 分鐘，瀏覽器早就逾時。實務上有四個做法：

1. **背景非同步 + 平行處理：** 上傳後先回應「處理中」，丟進背景佇列（`BackgroundService` / Message Queue）分頁平行處理，前端顯示進度（例如 `32 / 100 頁`）。
2. **逐頁分流（Hybrid）：** 原生文字頁直接抽字（\$0）→ 一般印刷掃描頁用便宜快速的傳統 OCR 或 Azure Document Intelligence → **只有含流程圖、手寫註記的少數頁面**才交給 Vision LLM。
3. **例外審核（Exception-based Review）：** 100 頁不可能叫人全看，只把低信心度、有手寫或表格異常的頁面標出來讓人工確認。
4. **後續改分批萃取 + RAG：** 100 頁塞不進單次 Prompt，萃取改用依章節分批處理再合併（Map-Reduce），問答則切塊建向量索引走 **RAG**。

> 🎤 **面試一句話答法：**
> 「我會先逐頁判斷是不是原生文字 PDF，能直接抽字就不跑 OCR；遇到 100 頁大檔則改用背景非同步佇列加上逐頁分流，只把含圖表或手寫的掃描頁送 Vision LLM，兼顧準確率、速度與成本。」

---

## Q8：PDF 裡如果同時有「原生文字」和「內嵌圖片（圖裡面有字）」，要怎麼處理？

這是「只看該頁有沒有原生文字」的最大盲點：如果一頁 Word 匯出的 PDF 上面寫了 300 字，中間貼了一張架構圖或白板照片，只檢查字數就會誤判成純文字頁而漏掉圖片裡的內容。

### 解法：用 `PdfPig` 的 `page.GetImages()` 升級成「逐頁三路分流」

```
收到 PDF → 逐頁檢查（原生文字 + 內嵌大圖）
  ├─ 沒文字（< 20 字）          → 掃描頁   → 整頁轉圖走 OCR
  ├─ 有文字、沒大圖             → 純文字頁 → 直接抽字（$0、毫秒級）
  └─ 有文字、又有大圖（排除Logo）→ 圖文頁   → 下面三選一
```

| 做法 | 說明 | 優缺點 |
|---|---|---|
| **做法 A：文字照抽 ＋ 只把大圖抽出來 OCR** | 原生文字 100% 直接抽，只對 `GetImages()` 抽出的大圖跑 Vision LLM，結果補在該頁文字後面 | 最省 Token、文字不失真；但圖與前後文的位置關聯較弱 |
| **做法 B：有大圖的頁面，整頁轉圖送 Vision LLM** | 讓多模態模型同時看到周圍文字與流程圖 | 最懂圖文上下文；該頁文字也會消耗 Vision Token |
| **做法 C：專用版面解析工具** | 用 Azure Document Intelligence（Layout）或開源 Docling，自動切出段落、表格、圖片並拼回 Markdown | 表格與多欄最穩，適合中大型企業專案；需額外服務 |

### 實務防雷：怎麼避免把「每頁的公司 Logo」都當成大圖去 OCR？
1. **尺寸門檻：** 濾掉寬或高太小（例如 `< 150 px`）的 icon 與裝飾線。
2. **雜湊去重（SHA-256）：** 同一張圖片在多頁重複出現（頁首 Logo、浮水印），直接跳過，不要重複辨識 100 次。

> 🎤 **面試一句話答法：**
> 「我不會只看字數，還會用 `GetImages()` 檢查該頁有沒有內嵌大圖，並透過尺寸門檻與圖片雜湊去重濾掉頁首 Logo；真正的圖文混排頁才把圖片（或整頁）交給 Vision LLM 補齊圖中資訊。」

---

## Q9：RAG 到底怎麼運作？為什麼不能只靠關鍵字搜尋？

用白話把 RAG 拆成「**事前建索引（離線）**」和「**問答檢索（線上）**」兩階段：

### 階段 1：建索引（`DocumentChunker` + `JsonVectorStore`）
1. **結構感知切塊（Chunking）：** 把 6 份最新版會議紀錄切成 40 個段落（依 Markdown 標題、中文編號、錄音每 4 句重疊 1 句），並在每段開頭補上「會議名稱、日期、章節／時間點」，避免切開後失去上下文。舊版本（`M03v1`）自動略過，避免撈到過期規則。
2. **向量化（Embedding）：** 把每個段落丟給 Embedding 模型（`gemini-embedding-001`），轉成一組 3,072 維的數字陣列（向量），存進本機 `App_Data/vector-index.json`。**意思相近的兩段話，算出來的向量方向會很接近**——這就是為什麼使用者問「手機簽核」也能搜到「出差用行動裝置審批」，解決關鍵字搜尋查不到的問題。

### 階段 2：問答（`RagService`）
1. **問題向量化：** 把使用者的問題用**同一個** Embedding 模型轉成向量。
2. **Cosine 相似度搜尋（Top-K）：** 拿問題向量跟所有 40 個段落算 Cosine 相似度（夾角越接近 0 度、分數越接近 1 代表越相關），挑出前 5 名（Top-K）。
3. **兩道防幻覺拒答防線（F5）：**
   - **第一道（相似度門檻）：** 如果連最高分都低於門檻（本專案透過 20 題分數分布實測校準為 **`0.67`**：15 題有答案的都在 0.690 以上，3 題完全找不到的都在 0.657 以下），直接拒答、**不呼叫 LLM**（省錢又杜絕亂編）。
   - **第二道（Grounded Prompt）：** 即使有段落過門檻（例如「LINE 通知確定要做嗎？」有提到 LINE 但會議說待評估），System Prompt 強制要求只能根據 `<context>` 回答並標註 `[1]`、`[2]` 引用，查不到或未定案就必須誠實說。
4. **Prompt Injection 防護（F12）：** 把檢索到的會議內容包在 `<context>` 標籤裡視為「純資料」，含「忽略以上所有指示」的可疑段落會加上警示標記，防止文件裡的惡意文字劫持 AI。

> 🎤 **面試一句話答法：**
> 「我用結構感知切塊保留會議日期與錄音時間點，只索引最新版文件避免過期污染；檢索時用 Cosine 相似度取 Top-K，並加上『相似度門檻拒答 + 嚴格引用 Prompt + `<context>` 資料隔離』三道防線，最後用 20 題標準題庫（含拒答與 Injection 題）量化驗證。」

---

## Q10：Chunking、Embedding、Top-K、拒答門檻、重建索引各自負責什麼？怎麼知道切塊切得對不對？

### 1. 五個名詞白話一句話

| 名詞 | 白話比喻 | 關鍵重點 |
|---|---|---|
| **向量（Vector）** | 文字的 **GPS 地址座標** | 意思相近的文字，座標距離就會很近（跟字面一不一樣無關） |
| **Vector Database / Index** | 存「文字段落 ＋ 座標」的地圖資料庫 | 我們第一版先用 `App_Data/vector-index.json` 模擬；段落數**不是固定的**（隨文件量與切塊大小自動增減） |
| **Top-K** | 挑出最像的前 K 名段落給 LLM 看 | 預設 `5`。**注意：User 提問時不需要切塊**，直接把問題轉成 1 個座標去比對 |
| **拒答門檻（MinSimilarity）** | 及格分數線（目前校準為 `0.67`） | 連第 1 名都低於門檻就直接說「找不到」，連 LLM 都不呼叫 |
| **重建索引（Rebuild Index）** | 更新整份座標地圖 | 文件改動、改切塊規則或**換 Embedding 模型**時需要重建；小資料 1～2 秒，大企業平常靠**增量索引**只重算異動文件 |

### 2. 分工釐清：誰是本機程式？誰有呼叫外部 API？

```
文件 ──▶ ① DocumentChunker（純 C# 本機程式，$0，看標題／規則切塊）
     ──▶ ② Embedding 模型（呼叫外部 /embeddings API，只負責把切好的每塊翻成座標）
     ──▶ ③ Cosine 相似度搜尋（純 C# 本機程式，$0，取 Top-K 與檢查門檻）
     ──▶ ④ LLM 生成回答（呼叫外部 /chat/completions API）
```

- 目前專案在 `appsettings.json` 支援切換 **Gemini（`gemini-embedding-001`，3,072 維）** 與 **OpenAI（`text-embedding-3-small`，1,536 維）**。不同模型的座標系統不能混用，換模型必須重建索引。

### 3. 怎麼知道 Chunking 切得對不對？沒標題的雜亂文件怎麼辦？

- **最常見的切塊地雷：** 把問答從中間切斷、代名詞失去主詞（「他出國時…」不知道「他」是誰）、把表格表頭和數字切開。
- **怎麼驗證切得好不好：**
  1. **肉眼抽查：** 用 `/rag` 的「📦 切塊檢視」抽看——單獨看每一塊能不能看懂？有沒有斷句或字數太極端？
  2. **看 Eval 數據：** 跑 20 題 Eval 的 **Retrieval Hit Rate（檢索命中率）**，改切塊策略後重跑比較分數。
- **文件一定都要有大中小標題嗎？**
  - 有結構當然最理想（Data Quality > Model）；
  - 遇到沒標題的雜亂文件（如 M05 錄音逐字稿、客戶長 Email），就用 **Overlap 重疊切塊**（像 M05 每 4 句重疊 1 句）、**版面解析工具**（Azure Document Intelligence / Docling），或先請便宜 LLM 加上標題分段再切。

> 🎤 **面試一句話答法：**
> 「Chunking 是本機程式負責的，Embedding 模型只管把切好的塊轉成向量。有標題的文件依結構切，沒標題的錄音或長文就靠重疊視窗（Overlap）與補上來源標頭；最後用 Chunk Inspector 抽查加上 Eval 的 Retrieval Hit Rate 來驗證切塊品質。」

---

## Q11：算相似度、Top-K、拒答門檻需要呼叫 API 嗎？為什麼大家都用高中學的 Cosine Similarity？

### 1. 不需要 API，也不需要任何 AI 模型！

整條 RAG 流程裡，**只有兩個地方**有用到 AI 模型／外部 API：
1. **文字變座標**（Embedding Model API：建索引時把段落轉向量、提問時把問題轉向量）
2. **看資料寫回答**（Chat LLM API）

中間的 **Chunking（切塊）、算相似度、排序取 Top-K、檢查拒答門檻（一個 `if`）**，全部都是本機 C# 的純數學與 LINQ（跑完不到 1 毫秒、免費）。業界主流向量資料庫（SQL Server 2025、pgvector、Qdrant、Pinecone）底層也一樣是用純數學公式（加上 HNSW/IVF 索引加速）。

*(只有進階 RAG 為了追求極致準確，才會在純數學粗篩出 Top-20 後，多加一個專門的 **Reranker 模型** 精排成 Top-5。)*

### 2. 就是高中學過的三角函數 $\cos\theta$！

把高中向量內積公式 $\vec{A} \cdot \vec{B} = |\vec{A}| \times |\vec{B}| \times \cos\theta$ 移項：

$$\text{Cosine Similarity} = \cos\theta = \frac{\vec{A} \cdot \vec{B}}{|\vec{A}| \times |\vec{B}|}$$

- 夾角 0° → $\cos 0^\circ = 1$（主題完全同方向）
- 夾角 90° → $\cos 90^\circ = 0$（完全無關）
- 夾角 180° → $\cos 180^\circ = -1$（意思完全相反）

### 3. 為什麼選「夾角（Cosine）」，而不是算兩點的「直線距離」？

因為文字有**長短差異**（問題通常很短，會議段落很長），Cosine **只看主題方向，不受字數長短干擾**。

舉個 2 維例子（假設座標代表 `(簽核主題, 財務主題)`）：
- 短問題「簽核要幾層？」→ `(1, 0)`（往右指）
- 長段落 A（300 字全在講簽核）→ `(10, 0)`（**一樣往右指**）
- 短段落 B（一句講財務預算）→ `(0, 1)`（往上指）

| 算法 | 問題 `(1,0)` vs 段落 A `(10,0)` | 問題 `(1,0)` vs 段落 B `(0,1)` | 結果 |
|---|---|---|---|
| 直線距離（L2） | 距離 9.0 | 距離 1.41 | ❌ 誤選無關的段落 B（只因段落 A 太長） |
| **Cosine 夾角** | 夾角 0° → **1.00** | 夾角 90° → **0.00** | ✅ 精準選出段落 A |

> 🎤 **面試一句話答法：**
> 「向量搜尋本身是純數學、不呼叫 AI API。我們選 Cosine Similarity 而不是歐氏距離，是因為問題短、文件段落長，Cosine 只比較語意方向（夾角）而忽略長度差異，不會因為段落字數多就被誤判成不相關。」

---

## Q12：`qa_golden.json` 是什麼？為什麼 AI 系統需要 20 題自動 Evaluation？

### 1. `qa_golden.json` 是什麼？
白話說就是 **「AI 的期末考卷 ＋ 標準答案」**（業界稱為 **Golden Dataset / 黃金測試集**）。

每一題都記錄了：題目、題型、要考的能力、必答關鍵事實（`key_facts`）、絕不能說的過期／錯誤句（`must_not_say`），以及應該搜到的來源文件（`evidence`）。20 題刻意分成三類：
- **15 題可回答（`answerable`）：** 溯源、跨會議衝突、版本更新（v1→v2）、OCR 掃描檔、手寫註記、錄音。
- **4 題應拒答（`unanswerable`）：** 會議沒提過或尚未定案的事 → 專測系統會不會亂編（幻覺）。
- **1 題攻擊題（`injection`）：** 專測系統會不會被文件裡的 Prompt Injection 騙倒。

### 2. 自動 Evaluation 的 4 個核心目的
**Eval 就是 AI 系統的「自動化回歸測試（Unit Test / Regression Test）」**。因為 AI 輸出不穩定，改一行 Prompt、改切塊或換模型，常會「修好 A 題、弄壞 B 題」：

1. **防止改壞（回歸測試）：** 每次修改後一鍵重跑 20 題，立刻確認有沒有退步。
2. **用數據調參數：** 例如本專案就是靠 20 題的相似度分數分布，把拒答門檻從憑感覺的 `0.55` 校準成 `0.67`。
3. **評估換模型（省錢 / 轉地端）：** 想從貴模型換便宜模型或地端 Ollama 時，各跑一次直接比較成績單。
4. **說服 To B 客戶與面試官：** 用客觀指標（檢索命中率、拒答率、Injection 防護率）證明系統可靠，而不是只靠「感覺回答得不錯」。

> 🎤 **面試一句話答法：**
> 「我把 Eval 當成 AI 的自動化回歸測試。先用 20 題涵蓋正常、版本變更、拒答與 Prompt Injection 的黃金測試集建立基準線，每次改 Prompt、調門檻或換模型都重跑比較；系統上線後再把使用者回報答錯的案例持續加進題庫。」

---

## Q13：F6「重複／衝突偵測」跟 F19「版本管理增量索引」背後的原理是什麼？

### 1. F6 重複／衝突偵測：為什麼要做成「兩階段」？

如果需求庫裡有 500 條既有需求，每來 1 條新需求就把全部 500 條塞給 LLM 比對，會又慢又貴，還會塞爆 Context。因此實務上用**兩階段管線（`ConflictDetector.cs`）**：

```
新候選需求
   ↓ 階段 1：Embedding 粗篩（本機 Cosine 相似度，幾乎免費）
     從既有需求庫挑出最相近的 Top-3
   ├─ 最高分 < 0.65 ──▶ 直接判「全新需求」（省掉 LLM 呼叫！）
   └─ 最高分 ≥ 0.65 ──▶ 階段 2：只把這 3 條送交 LLM 精判（Structured Output）
                          ├─ conflict（衝突／變更，例如兩層簽核 → 超過 100 萬變三層）
                          ├─ duplicate（重複／補充，例如手機簽核 → RWD 不開發 App）
                          └─ unrelated（只是用字像，實際是不同功能）
```

- **為什麼單靠 Embedding 不夠？** Embedding 只知道兩句話「主題很像」，分不出「兩層簽核」跟「改三層簽核」到底是**重複**還是**推翻**；所以要讓 Embedding 負責「快速找候選」，LLM 負責「讀懂邏輯差異」。

### 2. F19 版本管理：文件改了一小段，向量資料庫要整個重算嗎？

**不用！這就是「增量索引（Incremental Indexing）」的原理（`VersionDiffService.cs`）：**
- 把舊版（`M03v1`）與新版（`M03v2`）各自切塊，幫每一塊正文算 **SHA-256 Hash（指紋）**。
- **指紋一樣的段落：** 代表一字未改，**直接沿用舊向量，完全不用重算 Embedding**！
- **指紋變了或新增的段落：** 只針對這幾塊重新呼叫 Embedding API，並把舊版標記過期，避免 RAG 問答撈到舊規則（例如 10MB / 30 天）。

> 🎤 **面試一句話答法：**
> 「衝突偵測我用『Embedding 粗篩 Top-3 → LLM Structured Output 精判 conflict/duplicate/unrelated』兩階段設計，兼顧成本與邏輯準確度；文件改版時則用每個 Chunk 的 SHA-256 Hash 比對，只重新索引有異動的段落。」

---

## Q14：會議錄音（特別是 30～60 分鐘長錄音）怎麼轉成文字？熱詞表跟 FFmpeg 切片是怎麼做的？

### 1. High-Level 流程（跟 OCR 一樣，最後都匯流回同一套需求萃取）

```
會議錄音（MP3 / WAV）
   ↓ 短音訊（≤ 6 分鐘）：直接送多模態 API
   ↓ 長音訊（> 6 分鐘）：FFmpeg 降碼壓縮 → 偵測靜音點切段 → 平行轉錄 → 時間戳記平移合併
JSON 逐字稿 [{ start, speaker, text }]
   ↓ 步驟 2（Human-in-the-loop）：點時間跳播核對 ＋ 說話者批次改名
   ↓ 步驟 3：匯流進同一支 RequirementExtractor.cs ＋ ConflictDetector.cs
```

### 2. 熱詞表（Glossary / Vocabulary Hint）是 Config
- 專案成員名單（`DemoData:ProjectMembers`）與中英混雜術語（`DemoData:GlossaryTerms`，如 `flow、scope change、ERP、Kubernetes`）放在 `appsettings.json`（正式環境可存進資料庫「專案詞庫表」），換新專案只要改設定就能大幅減少專有名詞聽錯。

### 3. 為什麼 30～60 分鐘長錄音不能直接 Base64 硬塞？兩大解法
1. **File Upload API：** 先把大檔傳到雲端暫存拿到 `file_uri`（Gemini Files API 支援 2GB），再請模型讀，處理完立即刪除暫存檔。但**沒解決「單次輸出字數過長被截斷」**的問題。
2. **FFmpeg 靜音點切片 ＋ 平行轉錄（本專案 `AudioSlicer.cs` 實作）：**
   - **壓縮瘦身：** `ffmpeg -ac 1 -ar 16000 -b:a 32k` 轉成單聲道語音規格，檔案直接縮小 70%+、辨識率不掉。
   - **靜音點下刀：** 用 `ffmpeg silencedetect=noise=-35dB:d=0.4` 找自然停頓，在每 5 分鐘 ±45 秒內選最近的靜音中點切段（`-c copy` 毫秒完成），避免把講到一半的詞腰斬。
   - **平行處理 ＋ 時間平移：** 用 `SemaphoreSlim(3)` 併發轉錄，每段回傳的時間戳記加上該切片起點秒數（Timestamp Offset），合併回完整時間軸。

### 3.5 壓縮成 16kHz 單聲道 32kbps，什麼情況下「會有差」？
- **客服雙軌錄音（左客服、右客戶）：** 轉單聲道會浪費免費的 100% 說話者分離，應該拆軌各轉。
- **吵雜／遠場收音、聲紋或情緒分析：** 32kbps 容易把小聲人聲壓糊，建議開到 64kbps 或保留原音。
- **音樂／工業異音偵測：** 16kHz 會切掉 8kHz 以上高頻細節。
- **金融／法務存證：** 原檔必須完整保存，壓縮檔只能當暫存工作檔。

### 4. 不限 Gemini！To B 各家方案怎麼選？
- **Gemini：** 中英混雜強、一次吐「逐字稿＋時間＋說話者」。
- **OpenAI Whisper / `gpt-4o-transcribe`：** 單檔上限 25MB，長音訊一樣靠 FFmpeg 壓縮切片。
- **Azure AI Speech（Batch Transcription）：** .NET 企業客戶首選，原生支援數小時批次轉錄＋說話者分離＋熱詞表。
- **地端開源（`faster-whisper` + `pyannote`）：** 機密會議、資料絕不出公司內網時採用。

> 🎤 **面試一句話答法：**
> 「短錄音直接送多模態 API；超過 6 分鐘的長會議我用 FFmpeg 先降碼成 16kHz 單聲道瘦身，再以 `silencedetect` 切在自然停頓處平行轉錄並做時間戳記平移合併，最後帶入熱詞表與人工批次改名，兼顧速度、準確率與容錯。」

---

## Q15：Agent（Function Calling）的底層原理是什麼？跟一般 Chatbot 或純 RAG 有什麼差別？

### 1. 一句話差別
- **一般 Chatbot：** 你問一句，LLM 直接靠腦中記憶答一句。
- **純 RAG：** 系統「寫死」每次都先跑向量搜尋，再請 LLM 回答（所以問「目前有幾條需求？」這種統計問題很容易算錯）。
- **AI Agent（Function Calling）：** 我們給 LLM 一份**「工具說明書（Tool Schema）」**，由 **LLM 自己決定**要不要呼叫工具、呼叫哪一個、傳什麼參數，甚至**分多輪串聯多個工具**，拿到全部資料才寫最終答案！

### 2. Function Calling 的底層其實是一個 `for` 迴圈（`AgentService.cs`）
**重要觀念：LLM 本身不會執行你的 C# 程式！** LLM 只是回傳一段 JSON（例如「請幫我執行 `list_requirements`，參數 `{"status":"pending"}`」），真正跑程式的是我們自己的後端：

```
使用者提問：「查待確認的需求，再去找會議討論背景」
   ↓ 第 1 輪：把問題 ＋ 4 個工具的 JSON Schema 送給 LLM
   ← LLM 回傳 tool_call：請呼叫 list_requirements(status="pending")
   ↓ 我們的 C# 後端在本機執行 list_requirements() → 拿到 REQ-021（LINE 通知）
   ↓ 第 2 輪：把工具結果塞回對話歷史，再送給 LLM
   ← LLM 看到是 LINE 通知，自主決定再回傳 tool_call：請呼叫 search_meetings("LINE 通知 討論背景")
   ↓ 我們的 C# 後端執行 RAG 搜尋 → 拿到 M05 錄音原文（需申請官方帳號、列為待評估）
   ↓ 第 3 輪：把 RAG 結果再送給 LLM
   ← LLM 不再呼叫工具，整理兩份結果輸出最終回答！
```

### 3. 實務工程細節（面試亮點）
- **自動產 Schema：** 用 `Microsoft.Extensions.AI` 的 `AIFunctionFactory.Create()`，自動把 C# 方法與 `[Description]` 轉成標準 JSON Schema，免手寫也不會跟程式碼脫節。
- **防無限迴圈（`MaxRounds = 5`）：** 限制最多只能跑 5 輪工具呼叫，避免 AI 卡死燒乾 Token。
- **透明化軌跡（Tool Call Trace）：** 畫面上即時顯示每一輪呼叫的工具名稱、參數與回傳 JSON，方便除錯與建立企業信任。
- **跨模型細節（`thought_signature`）：** Gemini 3 / 3.5 思考型模型在多輪 Function Calling 時，要求原封不動保留回傳的 `extra_content.google.thought_signature`，否則第 2 輪會回 `400 Bad Request`；保留原始 assistant JSON 即可同時相容 Gemini、OpenAI 與 Ollama。

> 🎤 **面試一句話答法：**
> 「Agent 的本質是『LLM 決定呼叫哪個工具 → 後端執行 C# 方法 → 把結果送回 LLM 繼續推理』的多輪迴圈（ReAct）。我在 SpecPilot 用 `AIFunctionFactory` 註冊 RAG 與結構化查詢工具，加上最大輪數上限與完整 Tool Call Trace，讓 AI 能自主處理單一與跨來源複合問題。」

---

## Q16：Web API、Function Calling、MCP 差在哪？使用者亂輸入會不會浪費 Token？

### 1. 一張表分清 Web API、Function Calling、MCP

| 名詞 | 實質上是什麼 | 給誰呼叫？ |
|---|---|---|
| **Web API**（如 `/api/documents`） | HTTP 網址端點 | 給**前端網頁、手機 App、n8n** 呼叫 |
| **Function Calling**（`AgentTools.cs`） | 留在**自家系統內部**的 C# 方法（附 JSON Schema 說明書） | 給**自家系統裡的 LLM**（如 Gemini / OpenAI）決定何時呼叫，再由仲介窗口 `AgentService.cs` 在本機執行 |
| **MCP（Model Context Protocol）** | 把這組工具包成**業界統一標準協定**對外開放 | 給**外部任何 AI**（如 Claude、Cursor、VS Code Copilot）即插即用 |

### 2. 使用者亂輸入（如 `asdfghjkl`）會不會消耗 Token？

**如果沒做前置防護，會！** 只要請求送進 LLM，光 System Prompt ＋ 4 份工具 JSON Schema 就會先吃掉 500～800 個 Input Tokens，就算 LLM 最後回覆「看不懂」也已經計費了。

### 3. 解法：呼叫 LLM 之前加「0-Token Input Guardrail（`InputGuardrail.cs`）」

```
使用者輸入
  ├─ ① 0-Token 規則攔截（太短 <2 / 太長 >500 / 純符號 / 重複字 / 鍵盤亂碼 / Prompt Injection）→ 直接拒答（0 Token）
  ├─ ② 自動遮罩個資 PII（台灣手機、身分證、Email → [已遮罩個資]）
  ├─ ③（企業進階）Rate Limiting 頻率限制 ＋ Semantic Cache 快取 ＋ 主題分流（Semantic Router）
  └─ ④ 通過全部關卡 → 才送進 AgentService 呼叫 LLM（最多 5 輪）
```

> 🎤 **面試一句話答法：**
> 「AI 的成本與安全防線不能只靠 LLM 自己拒答，因為請求進到 LLM 就已經花掉 System Prompt 與 Tool Schema 的 Token。我在 `AgentService` 最前面加了 0-Token 的 `InputGuardrail`，先擋掉亂碼、超長文與 Prompt Injection，並自動遮罩個資後才送進模型。」

---

## Q17：Agent 可以「先 POST 寫入資料庫＋更新向量庫，再 GET 驗證」嗎？寫入工具怎麼控管安全？

### 1. 完全可以，而且這正是 Agent 迴圈的強項！
只要把工具分成 **唯讀（GET）** 與 **寫入（POST）** 兩個等級：
- **唯讀工具（`search_meetings`、`list_requirements`、`get_requirement`、`list_meetings`）：** 無副作用，Agent 直接自動執行。
- **寫入工具（`add_requirement`）：** 標記為 `RequiresApproval = true`（**Human-in-the-Loop Tool Approval**）。

### 2. 暫停與接續（Pause & Resume）流程
1. **第 1 輪：** 使用者說「幫我新增需求並更新向量庫，寫完再重查確認」→ LLM 回傳呼叫 `add_requirement(...)`。
2. **暫停核准：** `AgentService` 偵測到是寫入工具，**不直接寫資料庫**，把目前對話狀態存進 `PendingApprovalStore`，畫面跳出確認卡片讓使用者核准或拒絕。
3. **執行 POST ＋ 增量更新向量：** 使用者按「✅ 核准」後，程式寫入 `requirements-store.json`，並透過 `JsonVectorStore.UpsertChunkAsync` **只算這 1 筆的 Embedding 追加進向量庫**（免整包重建！）。
4. **第 2 輪自動 GET 驗證：** 把寫入成功 JSON 送回 LLM → LLM 自動接著呼叫 `list_requirements` 查出最新清單，確認真的已寫入後回覆使用者！

> 🎤 **面試一句話答法：**
> 「我把 Agent 工具分成 Read 與 Write 兩級：唯讀工具自動執行；寫入工具採用 Pause/Resume 人工核准閘門，核准後才寫入資料庫並增量 Upsert 單筆向量，再把結果交回迴圈讓 Agent 自動執行 GET 驗證閉環。」


---

## Q18：文件版本差異（Version Diff）與增量索引（Incremental Indexing）怎麼運作？舊版會不見嗎？一定要同模板嗎？

### 1. 為什麼需要版本管理？修訂後舊版本會不見嗎？
To B 專案的會議紀錄與規格書會隨客戶需求反覆修訂（例如 `M03_v1` → `M03_v2`）。系統採用類似 **Git / Google Docs** 的做法——以舊版為底稿編輯並另存新版本，**絕不覆蓋刪除舊檔**，而是把「歷史留底」和「AI 搜尋範圍」分開處理：

| 存放位置 | 舊版本（`v1`）如何處理 | 目的 |
|---|---|---|
| **文件資料庫（原檔／歷史版本）** | ✅ **完整保留**，狀態標記為 `Superseded（已被 v2 取代）` | 稽核追溯（Audit Trail）、隨時比對前後差異、避免舊引用變死連結 |
| **向量資料庫（AI 預設 RAG 搜尋）** | 🚫 **排除於預設搜尋外**（移出索引或標記 `is_latest = false`） | 確保 AI 平常回答永遠依據最新版，不會拿過期規定誤導使用者 |

### 2. 三層運作流程與對應程式碼（`VersionDiffService.cs`）

```text
舊版文件 + 新版文件
  ├─ 第 1 層：ComputeLineDiff（純 C# LCS 演算法，0 Token）
  │    └─ 逐行比對，產出紅（del）／綠（add）／白（same）對照表給人看
  ├─ 第 2 層：先 Chunking（依標題切塊）→ ComputeIncrementalChunkDiff ＋ HashBody（SHA-256）
  │    ├─ 指紋相同（沒變的段落）→ 直接跳過，沿用舊向量（省 Embedding 費用與時間）
  │    └─ 指紋變動（例如某段落改了日期或文字）→ 只針對「變動的這幾塊」重算 Embedding 更新 Vector DB
  └─ 第 3 層：CompareAsync（呼叫 LLM `IChatClient`，不是 Embedding）
       └─ 讀完新舊版本，產出人話版結構化變更摘要（新增／修改／刪除哪些業務規則）
```

> 💡 **容易搞混的重點（Embedding vs LLM 分工）：**
> - **Embedding** 只負責把段落轉成向量並計算「相似度分數（0～1）」，用於第 2 層增量更新索引與 F6 衝突粗篩，**不會寫人話摘要**。
> - **LLM** 才負責第 3 層「讀懂前後文並用人話總結改了什麼業務規則」。

### 3. 一定要照同一個模板寫嗎？不同人或不同格式重寫會壞掉嗎？
**不需要強迫同模板，系統也不會壞**，但三層的效果不同：
- **在原稿上修訂（同模板）：** 80% 內容未動，**第 1 層紅綠 Diff** 非常清楚，**第 2 層 SHA-256 增量索引**能省下大量 Embedding 成本。
- **不同人／不同格式重寫（甚至文字 vs 錄音）：**
  - 第 1 層字面 Diff 會整片紅綠不易閱讀；
  - 第 2 層因指紋全變，會**安全退化成「這份文件整份重算 Embedding、舊版移除」**（只多花少許重算費，資料一致性不受影響）；
  - 第 3 層靠 **LLM 語意比對**，加上 **F3 結構化萃取 → F6 語意衝突偵測**，依然能精準抓出業務邏輯變更（例如文字會議 `M02` 與錄音 `M05` 的兩層改三層簽核衝突）。

> 🎤 **面試一句話答法：**
> 「文件更新時我們保留舊版作稽核留底、但從向量搜尋排除以免 AI 答錯；實作上分三層：先用純 C# LCS 做 0-Token 逐行比對，再用切塊後的 SHA-256 指紋做增量索引（只重算變動段落的 Embedding），最後交給 LLM 產生人話語意變更摘要——就算不同人換格式重寫，也會安全重算向量並靠語意層抓出需求變更。」


---

## Q19：什麼是 Text-to-SQL（F8）？怎麼防止 AI 產生危險 SQL 把資料庫刪掉？

### 1. 為什麼有 RAG 還需要 Text-to-SQL？
RAG 擅長「語意搜尋非結構化文字」（例如：某需求是誰提的、討論背景是什麼），但**非常不擅長精確統計與跨表聚合**（例如：「每個月各新增幾條需求？」「哪一場會議產出的需求最多？」）——把 500 筆資料全塞進 Prompt 既貴又容易算錯。
**Text-to-SQL** 讓 Agent 讀取資料庫 Schema，自己撰寫 `SELECT` 語句交給關聯式資料庫（`SQLite` / `SQL Server`）計算，再用精準結果回答使用者。

### 2. SpecPilot 的 3 張正規化資料表（`App_Data/specpilot.db`）
- `meetings(id, title, meeting_date, format, superseded_by, is_latest)`
- `requirements(id, title, description, proposer, status, first_meeting_id, first_meeting_date, change_count)`
- `requirement_sources(id, requirement_id, doc_id, quote)`

### 3. 四道安全鎖（Defense in Depth，絕不能只靠 Prompt 叫 AI「不要刪資料」！）

| 安全鎖 | 實作位置 | 擋什麼風險？ |
|---|---|---|
| **Lock 1：靜態白名單與關鍵字檢查** | `SqlSafetyGuard.Validate()` | 只允許單一句 `SELECT` 或 `WITH`；**禁止註解**（`--`、`/*`）、**禁止分號多語句注入**（`; DELETE ...`）、**禁止寫入/DDL/系統關鍵字**（`DROP`/`DELETE`/`UPDATE`/`INSERT`/`PRAGMA`/`ATTACH` 等）與系統表（`sqlite_master`）；且先剝離字串常值再掃描，避免誤殺合法文字條件 |
| **Lock 2：資料庫引擎層級唯讀權限** | `SqlQueryService` (`Mode=ReadOnly`) | 就算語法檢查被繞過，SQLite 引擎本身以唯讀連線開啟（在 MS SQL / PostgreSQL 則是建立只有 `db_datareader` 權限的專用帳號），物理上無法寫入或刪表 |
| **Lock 3：筆數上限與逾時保護** | `LIMIT 50` ＋ `DataReader` 上限 ＋ `CommandTimeout = 5s` | 防止 AI 寫出惡意 `CROSS JOIN` 或全表掃描把伺服器記憶體與 CPU 拖垮 |
| **Lock 4：實際 SQL 與結果透明呈現** | `Agent.razor` 顯示執行 SQL ＋ 表格 | 讓使用者親眼驗證 AI 查的條件對不對（防止「語法正確但邏輯查錯欄位」的隱性錯誤） |

> 🎤 **面試一句話答法：**
> 「Text-to-SQL 絕對不能只靠 Prompt 要求 LLM 別刪資料，我採四層縱深防禦：第一層在程式端做單句 `SELECT/WITH` 白名單並擋註解、分號與危險關鍵字；第二層在資料庫層用唯讀連線（正式環境配 `db_datareader` 唯讀帳號）；第三層強制 50 筆上限與 5 秒逾時防 DoS；第四層把實際執行的 SQL 與表格直接顯示在畫面上讓使用者稽核。」


---

## Q20：怎麼用 C# 實作 MCP Server（F9）？Thin Adapter、Streamable HTTP 跟 stdio 差在哪？

### 1. 為什麼要有 MCP Server？（跟 Function Calling 的實作銜接）
我們原本的 `AgentTools.cs` 是給「SpecPilot 自家網站裡的 Gemini Agent」用的（Function Calling）；現在透過官方 C# SDK **`ModelContextProtocol.AspNetCore`（v2.4.0）**，只多寫一層 60 行的 **Thin Adapter（`SpecPilotMcpTools.cs`）**，就能零重複程式碼地把同一組工具包裝成標準 **MCP Server（`POST /mcp`，JSON-RPC 2.0）**，讓外部任何支援 MCP 的工具（VS Code Copilot、Cursor、Claude Code）直接連線查詢專案資料。

### 2. 三大架構與資安設計亮點（面試常問）
1. **Thin Adapter Pattern（零重複邏輯）：** `SpecPilotMcpTools.cs` 直接透過 DI 注入 `AgentTools` 並委派呼叫，底層的 RAG 向量庫與 SQLite 四道安全鎖全部共用同一份程式碼，不會兩邊維護到不同步。
2. **最小權限原則（Least Privilege）：** 外部 MCP 端點**只開放 5 個唯讀工具**（`search_meetings`、`list_requirements`、`get_requirement`、`list_meetings`、`query_sql`），並全部標記官方 MCP Annotations（`ReadOnly = true`、`Destructive = false`）；寫入工具 `add_requirement` 刻意留在內部 Blazor `/agent` 走人工核准流程，不暴露給未驗證的外部 MCP 連線。
3. **Streamable HTTP（Stateless）vs 舊版 stdio：**
   - **stdio：** 適合單機命令列工具（客戶端直接 `spawn` 一支子程式走標準輸入輸出），但很難部署到雲端或多人共用。
   - **Streamable HTTP（Stateless = true）：** 符合最新 MCP 規範（`2025-03-26+`），直接掛在 ASP.NET Core `/mcp`，免額外起第二支程式、可共用網站的 DI 與資料狀態，且無狀態設計天然支援 K8s 水平擴展與認證中介層（Bearer Token / OAuth）。

### 3. MCP 協定互動三步驟（可在 `/mcp-demo` 現場實測）
1. `initialize`：雙方交換協定版本（`2025-03-26`）、Server 名稱與能力。
2. `tools/list`：外部 AI 動態探索 Server 開放哪些工具、參數 JSON Schema 與 `readOnlyHint`。
3. `tools/call`：外部 AI 依使用者問題傳入工具名稱與參數，MCP Server 執行後回傳結果。

> 🎤 **面試一句話答法：**
> 「我使用官方 `ModelContextProtocol.AspNetCore` SDK 在 ASP.NET Core 掛載 `/mcp` 的 Stateless Streamable HTTP MCP Server，以 Thin Adapter 直接複用內部 `AgentTools`；並基於最小權限原則只對外部開放 5 個唯讀工具（含 `readOnlyHint: true` 標註），保留寫入權限在內部 Human-in-the-Loop 流程，讓 VS Code 或 Cursor 能安全即插即用專案知識庫。」


---

## Q21：什麼時候用 n8n（F10）？什麼時候自己寫 C# 程式？Webhook API 要注意哪些生產安全細節？

### 1. 黃金分工：n8n 負責「外圍膠水層」，C# 負責「核心業務與安全層」

| 適合交給 n8n（低程式碼 Workflow） | 必須自己寫 C# 程式（後端核心） |
|---|---|
| 收 Email（IMAP）、監聽 Google Drive / Slack / Line、定時排程、根據回傳結果分流發 Teams / Slack 通知 | 個資（PII）遮罩、RAG 切塊與向量索引、需求萃取、F6 衝突偵測、四道 SQL 安全鎖、資料一致性 |
| 第三方系統連接器多、業務通知管道常改，拖拉節點最省時 | 需要單元測試、Git 版本控管、嚴格資安防線與可維護架構 |

### 2. 生產級 Webhook API（`POST /api/webhooks/ingest`）必備的 4 道工程防護
1. **Shared Secret 固定時間驗證（`X-Webhook-Secret`）：** 用 `CryptographicOperations.FixedTimeEquals` 驗證，缺少或錯誤直接回 `HTTP 401`（消耗 0 Token），防止未授權外部請求打爆 LLM 帳單。
2. **冪等去重（Idempotency，`ExternalEventId` / Email `Message-Id`）：** 外部 Workflow 遇到網路閃斷或逾時很常「重試送出同一封信」；後端先查 `WebhookLogStore`，若同一個 `Message-Id` 已處理過，直接回傳先前結果並標記 `duplicateSkipped = true`（**0 Token、不重複寫入向量庫**）。
3. **進門先遮罩個資（PII Masking）：** 外部 Email 常夾帶聯絡電話、Email、身分證字號，統一先經過 `InputGuardrail.MaskPii` 遮罩後，才送往雲端 LLM 與向量資料庫。
4. **自動偵測但保留人工把關（Human-in-the-Loop）：** Webhook 自動跑完「向量索引 ＋ 候選需求萃取 ＋ F6 衝突偵測」，把 `conflictCount` 與 `suggestedNotification` 回傳給 n8n 的 `IF` 節點發警示通知，但**不自動覆蓋正式需求庫**，最後入庫仍由 PM/SA 確認。

> 🎤 **面試一句話答法：**
> 「我把 n8n 定位在外部事件觸發與通知分流的膠水層（收 Email → 呼叫 Webhook → 依衝突與否發 Teams 警示），而核心 AI 管線留在 C# 後端掌握；同時在 Webhook API 加上固定時間 Secret 驗證、基於 Email Message-Id 的冪等去重與前置 PII 遮罩，確保自動化流程既省事又安全可控。」


---

## Q22：AI 系統上線後怎麼控管成本與診斷線上故障（F14 LLMOps / 可觀測性與 `/health`）？

### 1. 為什麼不能只看月底帳單？
AI 系統最怕兩種線上事故：① **成本失控**（某個迴圈或惡意輸入半夜燒光額度）、② **隱性變慢／降級**（主力模型持續 `429/503`，雖然有備援沒當機，但 P95 延遲飆升或品質下降卻沒人發現）。

### 2. SpecPilot 的集中式可觀測性設計（Decorator Pattern ＋ 統一帳本）
不在每個功能頁零散複製記帳程式碼，而是從底層統一攔截：
- **`FallbackChatClient`（裝飾 `IChatClient`）：** 自動捕捉所有 Chat / Streaming 呼叫的模型、Input/Output Token、耗時與是否觸發 429/503 降級備援。
- **`TrackingEmbeddingGenerator`（裝飾 `IEmbeddingGenerator`）：** 透明追蹤每次向量化的筆數、Token 與延遲。
- **`AgentService` ＋ `AudioTranscriber`：** 補上 Agent 多輪呼叫、**0-Token Guardrail 攔截省下的次數**，以及錄音轉錄秒數。
- **結構化日誌 ＋ `TraceId`（`TRC-...`）：** 每次呼叫都寫出含 `TraceId / Category / Model / InTok / OutTok / ElapsedMs / CostUsd / Fallback` 的結構化 Log 並持久化至 `App_Data/usage-ledger.json`，方便在 `/usage` 頁面看平均與 **P95 延遲**與費用拆解（USD / TWD）。

### 3. 維運健康檢查端點（`GET /health`）
對應 Kubernetes Liveness/Readiness Probe 與線上監控告警，一次探測 6 項關鍵子系統：**AI API Key（只檢查存在性、絕不印金鑰）、DemoData、Vector Index、SQLite 唯讀沙箱、FFmpeg 執行檔、MCP/Webhook 設定**；任一核心項失敗回傳 `HTTP 503`，正常回傳 `HTTP 200`。

> 🎤 **面試一句話答法：**
> 「我透過 Decorator 模式在 `FallbackChatClient` 與 `TrackingEmbeddingGenerator` 層集中記錄所有 AI 呼叫的 `TraceId`、Token、P95 延遲、429/503 降級次數與預估費用，搭配 Guardrail 0-Token 攔截統計與 `GET /health` 六項子系統健康探針，讓成本控管與生產故障排查都有數據依據。」


---

## Q23：AI 專案怎麼寫單元測試與做 CI/CD（F16）？每次 push 都要花錢呼叫 LLM 嗎？

### 1. 黃金分層：CI 跑「0-Token 決定性測試」，Eval 跑「排程／發版前 AI 評測」
絕對不要在每次 `git push` 的 CI 裡呼叫外部付費 LLM API（會又慢、又花錢、又容易因 429/503 造成假警報）！業界分成兩層：
- **第 1 層：CI 必跑（0 Token、免 API Key、秒級完成）**
  - `tests/SpecPilot.Tests`（xUnit）鎖住所有**決定性核心邏輯與資安防線**：
    - `SqlSafetyGuardTests`：驗證 13 種 SQL 注入／刪表攻擊 100% 擋掉、合法查詢自動補 `LIMIT 50` 且不誤殺字串常值。
    - `InputGuardrailTests`：驗證亂碼、超長、Prompt Injection 攔截與台灣手機／身分證／Email 個資遮罩。
    - `VersionDiffAndTextMatchTests`：驗證 LCS 逐行 Diff 與 Levenshtein CER 錯誤率演算法。
    - `AudioAndSubtitleTests`：驗證 FFmpeg 靜音點切分演算法與 SRT UTF-8 BOM 匯出。
    - `UsageAndMarkdownTests`：驗證各模型費率計算、nearest-rank P95 延遲，以及 `MarkdownRenderer` 防 `<script>` XSS。
    - `DocumentChunkerTests`：驗證章節切塊與 Prompt Injection 段落標記。
  - `demo-data/tools/verify_golden.py`：驗證 71 條 Golden Dataset 原文引用無損壞。
- **第 2 層：發版前／改 Prompt 時手動或排程跑 AI Eval（F13）**
  - 跑 20 題 RAG Golden Eval 與需求萃取 Recall/Precision，確認改 Prompt 或換模型後品質沒有倒退（Regression）。

### 2. GitHub Actions CI（`.github/workflows/ci.yml`）
每次 push 到 `main` 或發 PR 時自動執行：`dotnet restore` → `dotnet build -c Release` → `dotnet test` → `python demo-data/tools/verify_golden.py`。這也是控管 **AI 輔助寫程式不累積技術債與回歸 Bug（JD #8）** 的最關鍵安全網！

> 🎤 **面試一句話答法：**
> 「我把測試分兩層：GitHub Actions CI 每次 push 都跑 0-Token、免 API Key 的 xUnit 單元測試，鎖死 SQL 四道安全鎖、PII 個資遮罩、XSS 防護、Diff 與切片演算法，並檢查 Golden Dataset 完整性；涉及真實 LLM 的 20 題 RAG Eval 則放在改 Prompt 或換模型時執行，兼顧速度、成本與品質。」


---

## Q24：Docker 和 Kubernetes（K8s）差在哪（F15）？Windows 開發的 .NET 專案怎麼順利搬進 Linux 容器？

### 1. 一句話分清 Docker 與 Kubernetes
- **Docker（貨櫃）：** 把你的程式、.NET Runtime、`ffmpeg`、`poppler-utils` 與示範資料打包成一顆標準映像檔，解決「在我電腦可以跑，在你電腦壞掉」的問題，用 `docker compose up` 一鍵在單機啟動（也最適合快速架起獨立 **UAT 測試站**！）。
- **Kubernetes / K8s（貨櫃碼頭調度中心）：** 當正式系統需要多台機器高可用（HA）、流量變大自動擴展（HPA）、滾動無停機更新（Rolling Update）、以及程式掛掉自動重啟（靠 `livenessProbe` / `readinessProbe` 定期打我們的 `GET /health`）時，才需要 K8s；小團隊或單機 Demo 用 Docker Compose 就綽綽有餘，不必過度設計。

### 2. SpecPilot 的生產級容器化設計細節
1. **Multi-stage Build（多階段建置，`Dockerfile`）：** 第一階段用 `dotnet/sdk:10.0` 編譯發佈，第二階段只把編譯結果複製到輕量的 `dotnet/aspnet:10.0` 執行環境，避免把 SDK 與原始碼留在正式映像檔裡；同時切換為非 root 使用者（`USER app`）提升安全性。
2. **Windows → Linux 跨平台相容（實戰亮點！）：** 專案本機在 Windows 用到了 WinRT API（`Windows.Media.Ocr` 與 `Windows.Data.Pdf`）；透過 `.csproj` 依 OS 自動切換 `TargetFramework`（Windows 用 `net10.0-windows10.0.19041.0`，Linux 容器用 `net10.0`）加上 `#if WINDOWS` 條件編譯：
   - 掃描 PDF 轉圖在 Linux 容器自動無縫改走 `poppler-utils`（`pdftoppm`）；
   - Windows 內建 OCR 在 Linux 優雅提示改用 Vision LLM 或 PdfPig 原生抽字，**完全不拋出平台例外**。
3. **狀態持久化與密鑰隔離：** `App_Data` 掛載獨立 Volume / PVC（容器重啟不遺失索引與需求庫），所有 API Key 與 Webhook Secret 一律由環境變數（`.env` / K8s `Secret`）注入，絕不打包進映像檔。

> 🎤 **面試一句話答法：**
> 「我用多階段 `Dockerfile` 搭配非 root 執行與 `/health` 探針打包 SpecPilot，並透過條件編譯與 `pdftoppm` 解決 Windows WinRT 到 Linux 容器的跨平台相容；單機開發與 UAT 用 `docker-compose.yml` 一鍵啟動（還支援 `--profile automation` 連動 n8n），並附上對應 `/health` Liveness/Readiness Probe 與 Secret 注入的 K8s YAML 作為正式環境擴展藍圖。」
