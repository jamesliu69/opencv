# 已知缺項及風險

| ID | 現況／邊界 | 處置 |
|---|---|---|
| K01 | ABI2 功能擴充與較早 ABI2 發行包不是同一版本；ABI1 初次 10k、ABI2 journal 間歇 FAIL 均保留 | 最新短回歸見 BENCHMARK/TEST_MATRIX，歷史 PASS 不套用 |
| K02 | 固定 Designer/resx 及程式化 UI smoke 不等於實際 Visual Studio Designer | NOT_RUN：實際開啟、編輯保存、多螢幕 DPI |
| K03 | 原生同步呼叫不可強制安全中斷；停止須 drain；單工件流程與有界 DAG 非硬即時安全控制 | 實際節拍、長期資源與掉電驗收未通過 |
| K04 | 本機模擬與 Windows 相機預覽不等同實際工業相機/PLC/MES | BLOCKED：可合法取得的 SDK、設備與現場授權 |
| K05 | 百萬筆、Windows 真實掉電、乾淨 Windows | NOT_RUN |
| K06 | 完整資料根備份、容量、Log 保留、影像/CSV 無損封存已有離線實作；正式客戶永久刪除不可擅自執行 | 管理員預覽/確認/稽核，受保護資料拒絕；真實磁碟及長期保留容量另驗 |
| K07 | XML 稽核長期成長、OS ACL、實際備份復原規模 | PENDING |
| K08 | SPC 明確規格/分組及能力前提；缺少適用條件不造假數值 | 現場統計分布、穩定性、MSA 仍需驗收 |
| K09 | 離線授權沒有可信時間/即時撤銷 | 正式簽發、私有金鑰與安全流程需驗收 |
| K10 | OpenCV 5.x pinned 開發基線 | 不宣稱已取得完整商用穩定/授權審查 |
| K11 | 私有 Git / 私有發行通道 | PENDING；禁止擅自 push/merge |
| K12 | 正式客戶授權及簽章 | PENDING，私鑰不得封裝 |
| K13 | 進階工具有明確適用範圍，校正域外拒絕；幾何變換獨立工程操作，非正式 pipeline 座標傳遞；環形 px，仿射/ECC 不是 Fixture | 實際工件驗收及剩餘功能詳需求矩陣 |
| K14 | Inno 6.7.1 Non-commercial use only；早期 unsigned 真實 payload installer 編譯通過 | 商用授權 BLOCKED；現行開發包及實際安裝/升級/卸載需各自證據 |
| K15 | 新手 10 分鐘操作、完整人工 UI、客戶驗收 | NOT_RUN |
| K16 | ONNX CPU 四類任務與人工真值評估不等同任意 ONNX/GPU/模型訓練；Tesseract OCV 不能單獨證明物理缺字原因 | 模型/資料/設備條件與商用權利另行確認 |
| K17 | 封存不是永久銷毀；日 CSV 已封存日禁止 backdated append 及整筆 purge；中斷雙份須再次人工確認 | 防止原始 XML/雜湊被改寫，保留可驗證原始 bytes |

非所有缺陷均已排除。未執行驗收不填 PASS；所有剩餘功能見 [需求矩陣](../development/REQUIREMENTS_MATRIX.md)。
