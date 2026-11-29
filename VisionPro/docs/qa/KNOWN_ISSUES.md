# 已知缺項及風險

| ID | 現況與影響 | 狀態／處置 |
|---|---|---|
| K01 | ABI2 完整同版本報告已建立（HEAD b48fa91e：build/CTest/self-test、UI、10k×2、publish、installer 編譯）；ABI1 10k 修正版 PASS、初次 FAIL 原報告保留。歷史 `abi2-full-regression.txt` 間歇 FAIL（Journal rename 遇 Windows 暫時鎖未重試）已以 `RetryFileMutation` 修正並經 3 輪回歸 PASS | 已緩解：離線證據齊備；8h/24h、實機、乾淨 Windows 仍 NOT_RUN |
| K02 | Designer 結構已遷移，但未實際在 Visual Studio 開啟每個 Form、編輯/保存；多螢幕 DPI 與全部操作未驗收 | NOT_RUN：實際 VS 與螢幕測試 |
| K03 | Runtime 僅單工件，原生呼叫取消屬協作邊界，非硬即時強制中斷 | PENDING：隔離/取消與節拍驗收 |
| K04 | 無正式相機 SDK、PLC/MES 產線整合及校正標準件 | BLOCKED：硬體、樣本、現場授權 |
| K05 | 8/24h、百萬筆、Windows 異常重啟、乾淨 Windows | NOT_RUN |
| K06 | 結果 ZIP 備份/還原 API/UI 不等於完整 Config/Recipe/License/Logs 備份及保留、刪除政策 | PENDING：維護工作流程與權限 |
| K07 | SecurityStore XML 含稽核；長期文件增長、ACL、帳號資料備份及恢復需壓測 | PENDING |
| K08 | QualityStatistics service 與 History 品質 CSV 不等於完整 Quality Mode/SPC 規格輸入 UI；不應自動猜測 subgroup | PENDING |
| K09 | 離線授權沒有可信時間/遠端撤銷；正式發行需要私有簽發流程、簽章、商用公鑰 | PENDING |
| K10 | 上游 source pin 是 OpenCV 5.x 開發基線，不能當成已驗證商用穩定版本 | PENDING：固定基線及回歸 |
| K11 | 產品私有獨立 Git 隔離須由主代理確認 | PENDING：由主代理處理，禁止自行修改外層 Git |
| K12 | 正式簽發、公鑰與實際客戶 License.xml 交付程序未驗收 | PENDING：只由授權方安全簽發，私鑰不得封裝 |
| K13 | 有棋盤內參及去畸變預覽；正式 Recipe 校正/世界座標、OCR、AI、多相機、多 ROI/DAG、進階幾何仍缺 | PENDING |

| K14 | Inno Setup 6.7.1 編譯器顯示 Non-commercial use only；完整產品 installer 已以真實 payload 編譯 PASS（NotSigned、39.8 MB），但尚未實際安裝/升級/卸載 | BLOCKED 商用授權；產品安裝/升級/卸載/乾淨 Windows NOT_RUN |
| K15 | 實際新手 10 分鐘操作與完整 ABI2 UI 尚無對應驗收 | NOT_RUN／PENDING |

無法由本輪文件調查判斷所有缺陷已清除。未提供 FAIL 證據的項目不任意填 FAIL，亦不填 PASS。
