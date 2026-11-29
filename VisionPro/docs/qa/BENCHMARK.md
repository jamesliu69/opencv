# 效能與長時間運行

## 歷史基準：ABI1 檔案儲存修正版（2026-11-29）

原始報告：`.build/evidence/final-10000-retry-verification.txt`。64×64 PNG、2 工具、每筆原圖持久化、無疊圖；runtime 10.0.15，Windows NT 10.0.26200.0 x64。未提供完整硬體配置，禁止外推高解析度、實機或客戶節拍。

| 指標 | 實測 |
|---|---:|
| TOTAL PASS / FAIL | 24 / 0 |
| 持久化 / 錯配 | 10000 / 0 |
| 總耗時 s | 489.526 |
| Mean ms | 48.921 |
| P95 ms | 96.638 |
| P99 ms | 166.723 |
| Max ms | 655.063 |
| CPU s | 303.484 |
| Start / end RSS bytes | 95531008 / 99106816 |
| Peak RSS bytes | 101109760 |
| Start / end private bytes | 36044800 / 38395904 |
| GC0 / GC1 / GC2 | 733 / 50 / 6 |

初次 `.build/evidence/final-10000-verification.txt` 為 PASS22/FAIL1（循環儲存寫入失敗），保留作失敗證據；修正版另存成功報告。更早 integration-10000.txt 僅歷史基線。**上述皆不可當成 ABI2 PASS。**

## 最新 ABI2 與商用效能 gate

| 驗收 | 狀態 |
|---|---|
| 最新完整短回歸 / Native CTest | PENDING |
| ABI2 ≥10,000 離線循環 | NOT_RUN |
| 8h / 24h soak | NOT_RUN |
| 百萬筆 Query/Count/Export | NOT_RUN |
| 實際相機 Frame Loss / 客戶節拍與精度 | BLOCKED |

SoakVerification 為單程序離線測試，64×64 合成圖交替 OK/NG、保存每次結果、核對序號/RequestId/Runtime/Log write failure；每 30 秒取樣 RSS/private/GDI，輸出 CycleTimes.csv、Mean/P95/P99（histogram 上界）、max、CPU/GC、記錄數及錯配。不可代替實機取像與完整 UI 長跑。

```powershell
# 使用本輪已建置且 ABI2 相符的執行檔，從產品根目錄執行
.\scripts\benchmark.ps1 -Cycles 10000
.\scripts\soak-test.ps1 -Seconds 28800
.\scripts\soak-test.ps1 -Seconds 86400
```

8h 通過後再跑 24h，先檢查磁碟容量、使用隔離資料；保存每次原始報告、CycleTimes.csv、CPU/GPU/RAM/磁碟/OS、OpenCV pin、ABI、Recipe、起訖時間與工作樹。Exit 0 不足以證明長期無資源成長。百萬筆需獨立 fixture、測時間範圍、分頁、取消、峰值記憶體及結果一致性。商用效能須由實際客戶協議制定門檻。
