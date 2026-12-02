# 效能與功能回歸

## 2026-11-30 整合功能短回歸

`.build/evidence/merge-isolated-selftest-20261130-025511.txt`：80 PASS/0 FAIL，64×64 PNG、2 工具、無疊圖、原圖持久化；100/100 persisted、0 mismatch、4.728 s、mean 47.270 ms、P95 78.333 ms、P99 98.631 ms、max 102.416 ms、峰值 RSS 283447296 bytes。僅離線開發短測，不外推產線高解析度。舊 78/1 與 UI 失敗報告保留；重疊建置曾因正在 UI smoke 的 EXE 鎖定失敗，後續改用獨立輸出目錄並成功 0/0。第二次（ROI layout 修正後、與 UI smoke 並行）`.build/evidence/merge-verified-selftest-20261130-025848.txt` 80/0、100 persisted、0 mismatch、mean 70.787 ms、P95 251.369 ms、P99 510.203 ms、max 531.380 ms；並行負載與前一次不同，不當成單獨效能回歸比較。固定 8h/24h 與百萬筆不在此次重跑範圍。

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

## 前一輪 ABI2 完整回歸（2026-11-29，commit b48fa91e）

同一原始碼版本、同一次工作樹（HEAD `b48fa91e8c37902b796af163349e1a65600a5ef2`，Native DLL SHA-256 前綴 `E654EF02E4C9A399`）。所有報告為新建 timestamp 目錄，未覆寫任何舊證據。

| 步驟 | 命令 | 證據 | 結果 |
|---|---|---|---|
| Build + CTest + 100 循環 | `.\scripts\build.ps1 -Cycles 100` | `.build/evidence/build-20261129-140442-124-0a4d0484/` | PASS：0 warning/0 error；CTest 3/3；TOTAL 29/0；100 persisted、0 mismatch |
| UI smoke | `.\scripts\verify-ui.ps1` | `.build/evidence/ui-20261129-140610-890-7b0bfdd6/` | PASS 23 條、DPI=96；含 1366×768/1920×1080、F11/Esc、10 個 dialog |
| 10k（framework-dependent） | `.\scripts\benchmark.ps1 -Cycles 10000` | `.build/evidence/benchmark-20261129-140652-671-a1dc3ddc/` | PASS 29/0；10000 persisted、0 mismatch |
| Publish（self-contained + 10k + SBOM） | `.\scripts\publish.ps1` | `dist/publish-20261129-141609-101-4fc21909/` | PASS 29/0；10000 persisted、0 mismatch |
| Installer 編譯 | `.\scripts\installer.ps1 -PublishDirectory <publish>\VisionPro` | `dist/installer/installer-development-20261129-142437-964-582385c8/` | PASS 編譯；NotSigned；安裝/升級/卸載 NOT_RUN |

| ABI2 10k 指標 | framework-dependent exe | self-contained 發行包 |
|---|---:|---:|
| TOTAL PASS / FAIL | 29 / 0 | 29 / 0 |
| 持久化 / 錯配 | 10000 / 0 | 10000 / 0 |
| 總耗時 s | 448.907 | 374.283 |
| Mean ms | 44.866 | 37.407 |
| P95 ms | 77.283 | 55.560 |
| P99 ms | 126.466 | 88.939 |
| Max ms | 1699.322 | 511.043 |
| CPU s | 314.938 | 309.031 |
| Peak RSS bytes | 103661568 | 103739392 |
| GC0 / GC1 / GC2 | 1069 / 47 / 6 | 1060 / 39 / 5 |

條件同 ABI1：64×64 PNG、2 工具、每筆原圖持久化、無疊圖、單一離線程序；runtime 10.0.15，Windows NT 10.0.26200.0 x64，未提供完整硬體配置。framework-dependent 那輪的 `max_ms=1699` 為單一離群值（其餘 P99<130 ms）；RSS 於 1000–10000 筆間維持 90.7–97.5 MB，未見無界成長。兩輪均在本機開發機執行，不得外推至實機、高解析度或客戶節拍。

發行產物 SHA-256（前綴）：ZIP `545122102AC52E8D`、Setup.exe `A45E1185ABAD3891`、發行包 verification.txt `A1E6AA678A8BB5D3`。manifest 與 build-lock 一致：ABI 2、SDK 11.0.100、runtime 10.0.15、MSVC 19.52.37029.0、304 檔案；SBOM CycloneDX 1.5 含 8 components（Serilog×3、OpenCV 5.2.0、libjpeg-turbo、libpng、zlib、.NET Desktop Runtime 10.0.15）。

歷史間歇失敗保留：`abi2-full-regression.txt`（13:09，PASS27/FAIL1，`wrong recipe accepted`）根因為 Journal 檔案 rename 遇 Windows 暫時共享鎖未重試，導致 `_faulted` 連鎖回 JournalFault；13:11 加入 `AtomicFileMutation.RetryFileMutation` 修正，之後 `abi2-journal-retry.txt` 及本輪兩次 10k 均 PASS。原失敗報告不刪除、不改標。

## 2026-11-29 續作（HEAD 71e5e15b6b 之後的本機 commit，提交前工作樹）

續作內容：校正綁定 Recipe 與公制換算、SPC 規格 XML 與輸入 UI、稽核僅附加雜湊鏈、全資料根備份/還原/保留清理/自動備份、儲存容量防護、歷史串流分頁、原生圓/線邊緣取樣原語、對話框工作區尺寸策略。自我測試由 29 項增為 37 項。以下全部在同一工作樹依序實際執行，全部 exit 0；數字只記錄實測，不宣稱與前一輪差異的因果。

| 步驟 | 命令 | 證據 | 結果 |
|---|---|---|---|
| Build + CTest + 100 循環 | `.\scripts\build.ps1 -Cycles 100` | `dist/build-20261129-191254-438-539e043d/` | PASS：0 warning/0 error；CTest 3/3；TOTAL 37/0；100 persisted、0 mismatch |
| 短回歸 | `.\scripts\test.ps1 -Cycles 100` | `.build/evidence/test-20261129-191039-793-c75ff8ed/` | PASS 37/0 |
| UI smoke | `.\scripts\verify-ui.ps1` | `.build/evidence/ui-20261129-191724-721-e9babdf5/` | PASS 183 條、DPI=96、27 張截圖；11 個對話框於 1366×768 工作區完整顯示且截圖含控制項內容 |
| 10k（framework-dependent） | `.\scripts\benchmark.ps1 -Cycles 10000` | `.build/evidence/benchmark-20261129-191330-438-74f1356a/` | PASS 37/0；10000 persisted、0 mismatch |
| 百萬筆 Query/Count/Export | `.\scripts\scale-test.ps1 -Rows 1000000` | `.build/evidence/scale-test-20261129-170419-219-6a94ca44/scale-report.txt` | 功能 PASS 18/0；無效能預算；於隔離副本執行（見下） |
| Publish（2026-12-02 合併後，HEAD d1815640f0） | `.\scripts\publish.ps1 -Cycles 10000` | `dist/publish-20261202-085732-693-308b3e4e/` | PASS 83/0；10000 persisted、0 mismatch；108.893 s、mean 10.877 ms、p95 11.958 ms、p99 13.172 ms、max 28.385 ms、CPU 158.703 s、peak RSS 328826880；CTest 13/13 |
| Installer 編譯（2026-12-02 合併後，Inno Setup 7.1.0） | `.\scripts\installer.ps1 -PublishDirectory <publish>\VisionPro -IsccPath <ISCC.exe>` | `dist/installer/installer-development-20261202-090149-772-d21987e9/` | PASS 編譯；53.3 MB；NotSigned；編譯器標示 Non-commercial use only；安裝/升級/卸載 NOT_RUN |

`.\scripts\build.ps1` 於本輪之前不存在（舊章節引用的 `build-20261129-140442-124-0a4d0484` 位於前一個 checkout，本機不存在），本輪依 `publish.ps1` 形式新建。`build-lock.json` 的 cmake/ninja pin 維持 Kitware 版 `4.3.1` 與 `1.13.0.git.kitware.jobserver-pipe-1`，其餘 pin 不變；`build-windows.ps1` 會自動把 `.build/tool-cache` 的釘選工具加入 PATH。

| 10k 指標 | 續作（framework-dependent） | 前一輪 ABI2（b48fa91e，參考） |
|---|---:|---:|
| TOTAL PASS / FAIL | 37 / 0 | 29 / 0 |
| 持久化 / 錯配 | 10000 / 0 | 10000 / 0 |
| 總耗時 s | 168.760 | 448.907 |
| Mean ms | 16.848 | 44.866 |
| P95 ms | 37.813 | 77.283 |
| P99 ms | 45.556 | 126.466 |
| Max ms | 82.867 | 1699.322 |
| CPU s | 181.625 | 314.938 |
| Peak RSS bytes | 130048000 | 103661568 |
| GC0 / GC1 / GC2 | 202 / 16 / 1 | 1069 / 47 / 6 |

條件同前：64×64 PNG、2 工具、每筆原圖持久化、無疊圖、單一離線程序；runtime 10.0.15，Windows NT 10.0.26200.0 x64，未提供完整硬體配置。續作每 1000 筆 RSS 維持 117.6–123.7 MB。Peak RSS 高於前一輪（約 +25 MB），耗時低於前一輪；兩輪的自我測試項目數、程序緒與 GC 狀態及機器負載皆不同，不得據此宣稱效能改善或退化，也不得外推至實機、高解析度或客戶節拍。

### 百萬筆歷史查詢（§29.4）

`SCALE rows=1000000 generate_s=1920.778 count_ms=735263 query_ms=771043 filter_ms=12362 page_ms=771043 export_ms=789951 cancel_ms=2 log_count_ms=352 log_query_ms=322 log_export_ms=2712 peakWS=101187584 PASS=18; FAIL=0`；匯出 CSV 443,111,611 bytes。

- fixture 由正式編碼批次建立，只含 ERROR/TIMEOUT/NOT_INSPECTED（無影像）；生成約 1921 s、逐筆 Insert 約 45 ms/筆。
- Count、全量 Query、全量匯出約 0.74–0.79 ms/筆（百萬筆約 12–13 分鐘）；帶時間範圍篩選的 Query 12.4 s；取消 2 ms 內生效；Log 百萬行 Count/Query 約 0.35 s。
- **沒有明文時間或記憶體預算**：本項只證明功能正確與資源有界，不作效能符合宣稱。UI 歷史分頁成本隨篩選範圍總筆數成長；改善需每日索引（儲存 Layout 升級），列為待決產品決策（KNOWN_ISSUES K05）。
- 執行位置為隔離副本；合併後的主樹僅以 250 筆例行分頁回歸（HistoryPagingVerification，約 0.9 s）驗證，未重跑百萬筆。

## 商用效能 gate

| 驗收 | 狀態 |
|---|---|
| 8h / 24h soak | NOT_RUN（2026-11-29 續作依指示略過） |
| 百萬筆 Query/Count/Export | 已量測：功能 PASS 18/0、無預算、待決策（見上節） |
| 實際相機 Frame Loss / 客戶節拍與精度 | BLOCKED |

SoakVerification 為單程序離線測試，64×64 合成圖交替 OK/NG、保存每次結果、核對序號/RequestId/Runtime/Log write failure；每 30 秒取樣 RSS/private/GDI，輸出 CycleTimes.csv、Mean/P95/P99（histogram 上界）、max、CPU/GC、記錄數及錯配。不可代替實機取像與完整 UI 長跑。

```powershell
# 使用本輪已建置且 ABI2 相符的執行檔，從產品根目錄執行
.\scripts\benchmark.ps1 -Cycles 10000
.\scripts\soak-test.ps1 -Seconds 60 # 選用短測
```

不要求固定 8/24 小時測試。選用診斷時檢查磁碟容量、使用隔離資料；保存每次原始報告、CycleTimes.csv、CPU/GPU/RAM/磁碟/OS、OpenCV pin、ABI、Recipe、起訖時間與工作樹。Exit 0 不足以證明長期無資源成長。百萬筆需獨立 fixture、測時間範圍、分頁、取消、峰值記憶體及結果一致性。商用效能須由實際客戶協議制定門檻。
