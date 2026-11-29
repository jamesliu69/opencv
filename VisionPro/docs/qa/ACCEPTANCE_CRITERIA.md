# 驗收門檻

依 todo.md §29、§32 及使用者最新短回歸優先決策。各 gate 獨立，實際結果見 [TEST_MATRIX](TEST_MATRIX.md)，不得由較早版本推定。

| Gate | 可接受條件 |
|---|---|
| G1 建置 | 對應 C#/C++ Release、ABI、依賴鎖定、Native CTest、Managed 無未處理建置錯誤、相符版本證據 |
| G2 UI | 所有固定 Form 實際 Designer 可開啟及保存；所有操作、兩解析度、DPI/多螢幕、F11/Esc、人工操作 |
| G3 離線檢測 | 已知獨立真值、OK/NG/ERROR/TIMEOUT、正確 ROI/配準及校正域、測量公差、唯一識別、完整追溯、故障停止 |
| G4 資料 | XML/CSV/hash、鎖、中斷、磁碟、權限、恢復、完整備份/還原、受保護資料、無聲遺失為零；百萬筆/真實 OS 異常另驗 |
| G5 通訊 | 真實 localhost 封包、ACK/去重/逾時/重啟及持久 outbox；實際客戶設備交握另驗 |
| G6 安全 | 角色、授權、鎖定、逾時、稽核、篡改拒絕、正式金鑰安全及簽發；獨立安全設備 |
| G7 品質 | 良率/Pareto/量測真值、明確 SPC 規格/分組、能力適用條件；獨立 MSA 與現場統計 |
| G8 穩定 | 功能批次短回歸、零未處理例外/錯配/遺失；長期與實際容量需獨立證據，不自行開固定 8h/24h 測試 |
| G9 實機 | 客戶樣本、真實光學/相機/PLC/MES、FAR/FRR/Precision/Recall、MSA/Gauge R&R、實際節拍 |
| G10 發行 | 實際同版本 self-contained payload、manifest/SBOM/notices、乾淨 Windows 安裝/升級/卸載、授權/簽章/商標、私有散布 |
| G11 使用者 | 真實新手獨立 10 分鐘建立基本 AOI 並驗收 |

商用 gate 未放行。外部設備、客戶標準件、乾淨 OS、百萬筆、實際 Designer/新手、正式商用授權均未取得完整證據。禁止用短測數值宣稱產線精度或長期性能。
