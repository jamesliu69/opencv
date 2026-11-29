# VisionPro — 工業 AOI 離線開發版

本產品為獨立 Windows x64 WinForms 應用程式，採 .NET 10 LTS、原生 C++ OpenCV C ABI、SQLite；不使用 C# OpenCV 包裝套件。此版本是可執行的離線 Alpha，尚未通過客戶產線及商業交付驗收。

## 啟動與操作

1. 解壓 dist 下的 VisionPro-Windows-x64.zip 至本機資料夾，執行 VisionPro.exe。保留全部 DLL；不需另外安裝 Python。
2. 工程設定：新配方、產品及料號，載入測試影像與標準樣本，新增亮區、暗區或標準樣本差異工具。以矩形 ROI 或全圖設定檢查範圍。
3. 設定門檻（8-bit 0–255；16-bit 0–65535）、面積、件數及形態學。零件數上限可設 -1 表示不限。
4. 執行預覽、確認疊圖與工具結果；儲存草稿並發佈。已發佈版本不可覆寫。
5. 離線生產：選擇已發佈配方、批號、序號，執行單張或資料夾批次。資料庫失敗即停止，修復原因後執行異常復原。
6. 檢測歷史：查閱結果、原圖、疊圖、工具紀錄與 CSV 匯出。

預設資料存於 %LOCALAPPDATA%\VisionPro（recipes、results.db）；目前保留所有紀錄及原始影像。量產前必須安排磁碟管理、備份與保留政策。不要在程式執行時直接複製 SQLite DB 作為完整備份。

## 建置

在 PowerShell 執行：
```powershell
cd D:\Repo\opencv\VisionPro
.\build-windows.ps1
```
建置工具版本及 OpenCV source commit 見 build-lock.json；既有相符 OpenCV 靜態建置可用 -OpenCvBuild 指定，腳本會檢查來源及設定、執行原生 CTest、自含式發行與端到端驗證。預設 10,000 次。測試報告與免安裝 ZIP 放在 dist 的時間戳目錄。-Cycles 100 可做短回歸，不能替代長時間驗收。

## 使用範圍與限制

- 原始 8/16 位元影像以原生運算；預覽才轉 8-bit。BGRA 的 alpha 不參與檢測；固定／平移 Golden Sample 要求相同尺寸、通道及深度。
- 平移後 ROI 必須完整有效；全圖有無效邊界即 ERROR，不以局部結果當作全圖 OK。
- 每次檢測綁定單一已發佈 Recipe 版本及唯一 Request ID；所有結果寫入 SQLite 後才回傳。現在為單工件執行，尚無工業相機或 PLC 交握。取消／逾時在原生呼叫邊界確認，不是硬即時中斷。
- 工程與生產介面已分離，但尚無使用者認證及商業授權；此開發版不可視作具備權限防護的量產產品。
- 支援範圍、驗收門檻及下一階段見 ROADMAP.md。產品名稱為暫定代號，發行前應完成商標、依賴授權、簽章及 SBOM 的正式審查。
