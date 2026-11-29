# 2026-11-29 開發進度

現行原始碼：ABI 2、離線 file/folder metadata 與 replay、棋盤校正管理/去畸變預覽、Modbus localhost 模擬、工件邊界 pause/resume、XML/TXT/CSV 檔案儲存、History ZIP 還原、品質 CSV 及 TXT Log 搜尋、Designer UI、帳號授權、統一建置與 unsigned DEVELOPMENT 安裝腳本。這些程式能力不等同最新整體驗收 PASS。

## 已有歷史證據

ABI 1 檔案儲存修正版：`.build/evidence/final-10000-retry-verification.txt`，PASS=24 / FAIL=0，10,000 筆 persisted、mismatch=0，489.526 s，mean=48.921 ms，p95=96.638 ms，p99=166.723 ms，max=655.063 ms，peak RSS=101109760 bytes。64×64 PNG、2 工具、原圖保存、無疊圖；初次 `final-10000-verification.txt` PASS=22 / FAIL=1 保留，不抹除失敗。舊 `integration-10000.txt` 為更早基線，不作現行證據。

`.build/evidence/current-ui.txt` 為先前 UI smoke，驗證 1366×768/1920×1080 三頁切換、F11/Esc、四個 dialog 初始化、DPI 96；非最新 ABI2 UI、非實際 VS Designer。Inno Setup 6.7.1 隔離文字 fixture 實際 compile PASS、NotSigned，非產品安裝驗收。

最新 ABI 2 整體 Build/CTest/self-test/10k/UI、發行產物須另有同版本證據；由主代理追加。商用 gate 尚未通過（實機、8h/24h、百萬筆、clean OS、actual Designer、user onboarding、Inno 商用授權）。詳 [開發進度](docs/development/PROGRESS.md)、[測試矩陣](docs/qa/TEST_MATRIX.md)、[效能](docs/qa/BENCHMARK.md)。
