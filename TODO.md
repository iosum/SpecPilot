# SpecPilot TODO

> 之後的待辦想法，**尚未實作**。完成後打勾，並在對應的 SPEC 功能編號旁註記。

---

## 🧪 Eval 比對方法擴充（暫定想法）

**目標：** 保留現有的規則式文字比對，**另外新增** Embedding 與 LLM-as-Judge 兩種比對方法，讓使用者自行選擇，並能比較三種方法的結果。

**背景：** 目前 [GoldenEvaluator.cs](src/SpecPilot.Web/Services/GoldenEvaluator.cs) 只比對字面（引用原文重疊 + Bigram Jaccard 標題相似度），看不懂語意。例如「主管能用手機簽核」和「支援行動裝置審批」意思相同，但會比對失敗。

### 三種方法比較

| | ① 規則式（現有） | ② Embedding 相似度 | ③ LLM-as-Judge |
|---|---|---|---|
| 原理 | 正規化後比對字面、Bigram Jaccard | 文字轉成向量，計算 cosine 相似度 | 請 LLM 判斷兩條需求是否在講同一件事 |
| 懂語意 | ❌ | ✅ | ✅✅ |
| 費用 | 免費 | 很低（只呼叫 Embedding API） | 較高（每組比對都要呼叫 LLM） |
| 速度 | 最快 | 快 | 慢 |
| 結果穩定性 | 完全可重現 | 可重現（同模型、同輸入） | 可能每次不同 |
| 可解釋性 | 高 | 中（只有分數） | 高（可以要求附理由） |
| 適合 | CI 自動測試、基準線 | 日常評估 | 最終驗證、爭議案例 |

### 待辦項目

- [ ] **抽象化比對介面**：定義 `IRequirementMatcher`，把現有邏輯搬成 `RuleBasedMatcher`，行為不變
- [ ] **新增 `EmbeddingMatcher`**
  - [ ] 透過 `Microsoft.Extensions.AI` 的 `IEmbeddingGenerator` 呼叫 Gemini / OpenAI Embedding
  - [ ] 計算 cosine 相似度，門檻值放進 `appsettings.json`
  - [ ] 快取標準答案的向量，避免每次重算
- [ ] **新增 `LlmJudgeMatcher`**
  - [ ] 設計 Judge Prompt：輸入兩條需求，輸出 `{ isSame, confidence, reason }`（Structured Output）
  - [ ] Temperature = 0，並記錄判斷理由
  - [ ] 先用便宜方法篩出候選，再交給 LLM 判斷，以控制費用
- [ ] **讓使用者選擇比對方法**：頁面上新增下拉選單（規則式 / Embedding / LLM-as-Judge），API 也新增對應參數
- [ ] **比較模式**：同時跑三種方法，並排顯示召回率、精確率、差異案例
- [ ] **改進比對邏輯**：由 `FirstOrDefault`（取第一個符合）改成「計算所有候選分數，取最高分」
- [ ] **門檻值調校**：準備更多測試案例（含換句話說的需求），找出各方法的最佳門檻
- [ ] **記錄成本**：每種方法的呼叫次數、tokens、費用、耗時（對應 SPEC F14）

### 設計草稿（僅供參考）

```csharp
public interface IRequirementMatcher
{
    string Name { get; }   // "rule" / "embedding" / "llm-judge"
    Task<MatchResult?> FindMatchAsync(CandidateRequirement candidate,
                                      IReadOnlyList<GoldenRequirement> expected,
                                      CancellationToken ct);
}

public sealed record MatchResult(string GoldenId, double Score, string? Reason);
```

### 待決定

- 預設使用哪一種方法？（建議：規則式，速度快、免費、可重現）
- LLM-as-Judge 要用和萃取相同的模型，還是另一個模型？（用不同模型可以避免「自己評自己」的偏誤）
- Embedding 是否和之後 F1 / F4 的 RAG 索引共用同一個模型？

---

## 🧩 萃取核心共用化（`RequirementExtractor.cs` 解耦）

**目標：** 將 [RequirementExtractor.cs](src/SpecPilot.Web/Services/RequirementExtractor.cs) 的核心萃取流程（System Prompt + User Prompt + `GetResponseAsync<T>`）與示範資料、Eval 拆開，不綁定特定文件來源，讓所有輸入管道共用同一套判斷邏輯。

### 待辦項目

- [ ] **解耦資料來源**：抽出 `ExtractTextAsync(title, date, text, members, ct)`，直接吃文字內容，不依賴 `DemoDataRepository`
- [ ] **解耦評估流程**：將 `GoldenEvaluator` 移出萃取核心，只在跑示範資料集 Eval 時呼叫
- [ ] **多來源共用**：上傳檔案、貼上任意文字、OCR 結果、錄音逐字稿、n8n webhook 都呼叫同一支核心服務
- [ ] **（可選）泛化結構化呼叫**：將 `System Prompt + User Prompt + GetResponseAsync<T>` 抽成共用 helper，供需求萃取、衝突判斷（F6）、LLM-as-Judge 共用

---

## 📄 PDF 圖文混排三路分流（內嵌圖片偵測）

**目標：** 補強目前 [OcrPipeline.cs](src/SpecPilot.Web/Services/OcrPipeline.cs) 的 PDF 智慧分流（目前只判斷原生文字是否 ≥ 20 字），避免「有原生文字、但中間貼了架構圖／截圖」的頁面漏掉圖片裡的文字。

### 待辦項目

- [ ] **偵測內嵌圖片**：在 [PdfImageRenderer.cs](src/SpecPilot.Web/Services/PdfImageRenderer.cs) 用 `PdfPig` 的 `page.GetImages()` 檢查每頁內嵌圖片
- [ ] **過濾 Logo 與裝飾圖**：
  - [ ] 尺寸門檻（例如寬或高 `< 150 px` 略過）
  - [ ] 圖片 SHA-256 雜湊去重（同一張圖在多頁重複出現視為頁首 Logo／浮水印，略過）
- [ ] **三路分流策略**：純文字頁直接抽字；掃描頁走 OCR；圖文混排頁可切換「只抽大圖送 Vision」或「整頁送 Vision」
- [ ] **（進階）大型 PDF 背景非同步處理**：超過 N 頁改用背景佇列平行處理並回報進度（對應 SPEC NFR #6）

---

## 🎬 字幕（SRT）時間軸對齊優化

**背景：** 實測 M06（40 分鐘）產出的 `.srt` 字幕發現**字幕偏快、時間軸跟語音對不太上**。

### 已知原因
1. **LLM 估計時間戳記漂移（Timestamp Drift）：** 多模態 LLM 不是字級對齊模型，5 分鐘切片內往後常漂移數秒。
2. **缺少真實結束時間（`end`）：** 目前 [SubtitleExporter.cs](src/SpecPilot.Web/Services/SubtitleExporter.cs) 沒有每句真實的結束秒數，是依字數估算（`text.Length * 0.28`），導致語速慢時字幕提早消失。
3. **`ffmpeg -c copy` MP3 Frame 邊界微幅偏移：** 切片起點可能與計算秒數有微小誤差。

### 待辦修正方向
- [ ] **同時輸出 `start` 與 `end`（含小數秒數）**：更新 `audio-transcribe.md` 與 `TranscriptSegment`，取代字數估算
- [ ] **縮短切片或改用精準對齊引擎**：
  - [ ] 改用支援 **Word-level Timestamps（字級時間戳記）** 的引擎（如 **WhisperX / `faster-whisper` 強制對齊** 或 **Azure AI Speech**），將誤差壓到 0.1 秒內
  - [ ] 或先用 FFmpeg VAD / `silencedetect` 切出精準語音區間，再逐段對應字幕起訖
- [ ] **提供前端「全域時間偏移微調（例如 ±1.5 秒）」滑桿**：讓使用者匯出 `.srt` 前快速校正
- [ ] **（可選）支援 WebVTT（`.vtt`）與網頁 `<track>` 即時字幕顯示**

---

## 其他

- [x] F1 建立索引 + F4 RAG 問答 + F5 拒答 + 20 題 Eval（本機 JSON 向量庫）
- [ ] 將本機 JSON 向量庫遷移至 SQL Server 2025（原生 `VECTOR` 型別 + EF Core）
