# SpecPilot 可點擊原型

用瀏覽器直接開啟 [index.html](index.html) 就能使用，不需要安裝任何東西，也不需要網路。

> 這是**互動原型**：畫面、流程和資料都是真的（來自 `../demo-data`），但 AI 的回答是預先準備好的標準答案，沒有呼叫 LLM。
> 用途：在系統完成前先 demo 產品概念、確認需求，也作為之後開發正式前端的 UI 規格。

## 怎麼 demo

點左下角的 **▶ Demo 劇本**，依序按每一步的「執行」即可（約 5 分鐘）：

1. 說明痛點
2. 上傳錄音 → 偵測需求變更（REQ-018 vs REQ-005）
3. 問需求來源（跳到錄音時間點）+ 拒答
4. Agent 自動改用 Text-to-SQL
5. 版本差異 + Prompt injection 隔離
6. 地端模型切換 + Eval 報告

按 **↺ 重設示範** 可以回到初始狀態。

## 修改與重建

```powershell
# 修改 template.html 或 demo-data 之後重新產生 index.html
python prototype/build_prototype.py
```

`selftest.js.html` 是自動測試腳本，會跑過所有頁面和操作（開發用）。
