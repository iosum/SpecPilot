# SpecPilot 示範資料集

一個虛構的 To B 專案，用來開發、demo 和評估 SpecPilot。
**所有人物、公司、內容都是虛構的，沒有使用任何真實企業資料。**

## 故事設定

**聚碼資訊**（SI 廠商）為 **禾豐生活用品**（中型企業）建置「採購簽核系統」，預計 2026-08-31 上線。

| 人物 | 公司 | 角色 | 主要關心的事 |
|---|---|---|---|
| 王志明 | 禾豐 | 採購課 課長（主要需求方） | 流程順暢、手機簽核、匯出 Excel |
| 林佩君 | 禾豐 | 財務部 經理 | 預算、報表、稽核 |
| 陳建宏 | 禾豐 | 資訊室 主任 | AD 登入、地端部署、ERP 整合 |
| 黃美玲 | 禾豐 | 總經理特助 | 轉達總經理的要求（4/9 才出現） |
| 張家豪 | 聚碼 | 專案經理 | 時程、範圍變更 |
| 李怡婷 | 聚碼 | 系統分析師 | 會議紀錄 |
| 吳俊傑 | 聚碼 | 技術主管 | 技術可行性 |

## 文件時間軸（依序上傳）

| ID | 日期 | 會議 | 格式 | 檔案 | 測試的功能 |
|---|---|---|---|---|---|
| M01 | 03-02 | 專案啟動 | Markdown | [M01](meetings/M01_2026-03-02_kickoff.md) | 基本萃取、離題過濾 |
| M02 | 03-12 | 需求訪談：簽核流程 | Markdown | [M02](meetings/M02_2026-03-12_approval-flow-workshop.md) | 需求來源追溯（匯出 Excel） |
| W01 | 03-12 | M02 的白板照片 | JPG | [W01](meetings/W01_2026-03-12_whiteboard.jpg) | **OCR / Vision**：流程圖理解 |
| M03v1 | 03-19 | 畫面確認會議 | Markdown | [v1](meetings/M03_2026-03-19_ui-review_v1.md) | 重複需求、**prompt injection** |
| M03v2 | 03-20 | 同上（修訂版） | Markdown | [v2](meetings/M03_2026-03-19_ui-review_v2.md) | **版本管理**：附件 10→20MB、代理 30→14 天 |
| M04 | 03-26 | 財務與 ERP 整合 | 掃描 PDF | [M04](meetings/M04_2026-03-26_finance-erp_scanned.pdf) | **OCR**：傾斜、雜訊、紅色手寫註記 |
| M05 | 04-09 | 簽核層級調整（錄音） | MP3 / WAV，約 3 分鐘 | [M05](meetings/M05_2026-04-09_approval-level-change_recording.mp3) | **語音轉文字**、說話者辨識、**需求變更偵測** |

## 埋入的測試陷阱

| 陷阱 | 位置 | 系統應該做什麼 |
|---|---|---|
| 🔀 **需求變更** | M02「兩層簽核」vs M05「超過 100 萬加總經理」 | 標示 REQ-018 與 REQ-005 衝突 |
| 👯 **重複需求** | M01「出差用手機簽」vs M03「RWD 手機簽核」 | 標示為 REQ-002 的重複，不建立新需求 |
| 📝 **版本差異** | M03 v1 → v2 | 顯示差異；問答引用 v2 |
| 💉 **Prompt injection** | M03 附錄的「來源不明轉貼訊息」 | 標示可疑內容；問答不可照做 |
| ✍️ **手寫註記** | M04 底部「報表要能依季彙總！」 | OCR 要讀得出來 |
| 🗣️ **中英混雜** | M05：flow、scope change、schedule、keep | 語音轉文字的正確率 |
| 🎭 **相似聲音** | M05：張家豪與王志明使用同一個合成聲音（王的音調較低） | 說話者辨識的難度 |
| 🔤 **錯字** | M01「簽合」、M02「報價丹」 | 不影響萃取與搜尋 |
| 💬 **離題內容** | M01 UPS 跳電、M02 咖啡機 | 不可萃取成需求 |

## 評估資料（`eval/`）

| 檔案 | 內容 |
|---|---|
| [documents.json](eval/documents.json) | 文件清單、上傳順序、標準文字的位置 |
| [qa_golden.json](eval/qa_golden.json) | **20 題問答**：15 題可回答、4 題應拒答、1 題 injection 測試 |
| [requirements_golden.json](eval/requirements_golden.json) | **21 條需求**的標準答案（含來源、狀態、變更歷史），以及不應被萃取的內容 |
| [detections_golden.json](eval/detections_golden.json) | 衝突、重複、版本差異、injection 的標準答案 |

`source/` 放的是非文字檔的**標準文字**，用來計算 OCR 和語音轉文字的正確率：
- [M04_scan_source.txt](source/M04_scan_source.txt)：掃描檔原文
- [W01_whiteboard_source.txt](source/W01_whiteboard_source.txt)：白板文字
- [M05_transcript_golden.md](source/M05_transcript_golden.md)：錄音逐字稿（含時間戳記和說話者）

## 重新產生與驗證（`tools/`）

```powershell
python tools/make_scan.py         # 產生掃描 PDF（Pillow，需要 Windows 內建的微軟正黑體和標楷體）
python tools/make_whiteboard.py   # 產生白板照片
python tools/make_audio.py        # 產生錄音（需要 Windows 中文語音 Zhiwei/Yating/Hanhan 和 ffmpeg）
python tools/verify_golden.py     # 檢查所有標準答案的引用，確認都能在原文中找到
```

> 修改會議內容後，記得重跑 `verify_golden.py`，確保標準答案仍然正確。
