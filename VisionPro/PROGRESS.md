# 2026-11-29 開發基線

分支 codex/visionpro-aoi，自既有工作台基線 b38a5ae71e482a33c288d66edd2a41945cb4ece4 建立；原工作台成品 self-test 30 PASS。新平台原生 CTest 1/1、.NET Release 0 errors / 0 warnings。

整合測試 .build/evidence/integration-10000.txt：TOTAL PASS=10 / FAIL=0，包含 9 組功能驗證及 10,000 次循環。SQLite 10,000 筆，錯配 0。總 184.593 s、mean 18.431 ms、P95 34.130 ms、P99 70.664 ms、max 264.394 ms、peak RSS 89,579,520 bytes。64×64 PNG、2 工具、原圖保存、無疊圖；不能外推高解析度或實機效能。8h/24h、相機、PLC/MES、乾淨 Windows 與真實 10 分鐘新手驗收 NOT RUN。

初始 SQLite 依賴掃描曾報高危漏洞，更新至 Microsoft.Data.Sqlite 10.0.15 與 SQLitePCLRaw.bundle_e_sqlite3 2.1.14，重新掃描未報已知漏洞。
