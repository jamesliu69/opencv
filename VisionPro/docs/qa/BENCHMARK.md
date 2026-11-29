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

## 最新 ABI2 完整回歸（2026-11-29，commit b48fa91e）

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

## 商用效能 gate

| 驗收 | 狀態 |
|---|---|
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
