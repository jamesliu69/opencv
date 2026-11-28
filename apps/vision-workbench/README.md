# OpenCV 影像工作台

Windows 離線桌面應用。同一個視窗包含 QR 批次解碼、AOI 影像差異與單相機校正。

## 啟動

- 免安裝版請先完整解壓縮，再開啟 OpenCV-Vision-Workbench.exe。保留同資料夾的 _internal。
- 從原始碼啟動時，在 PowerShell 切到本目錄。建議使用 Python 3.14 x64，需包含 Tkinter。

~~~powershell
python -m venv .venv
.venv\Scripts\python.exe -m pip install -r requirements.txt
.venv\Scripts\python.exe app.py
~~~

首次安裝 Python 套件需要套件來源。啟動後三個工具皆能離線操作。原始碼和免安裝版目前使用 OpenCV Python 5.0.0。桌面介面使用 Tkinter。

## QR 批次解碼

1. 選擇資料夾後，掃描該層的 PNG、JPG、JPEG。
2. 選取結果列可預覽每個 QR 角框與文字。無碼、未解碼與讀取失敗會在表格顯示。
3. 匯出 CSV 可逐碼保留文字與四角座標。每張未解碼的圖片仍有記錄。CSV 採 UTF-8 BOM，會對可能執行成公式的內容加單引號。介面仍顯示原始可解出的文字。

首版處理標準 QR Code。非 UTF-8 資料會保留定位框和狀態。辨識成功率受反光、模糊、遮擋及解析度影響。

## AOI 影像差異

1. 開啟基準圖及同尺寸待測圖。可在基準圖預覽上拖曳選取檢查區域。
2. 設定差異門檻與最小面積，執行比對。比對結果以基準圖的原始像素座標表示。
3. 可匯出標記圖與 CSV。畫面只在兩張影像的有效重疊區內判定差異。

使用固定視角及穩定光源。首版補償小幅整數平移。旋轉、比例、照明變動及亞像素位移可能形成差異。請用自家良品、異常照片確認門檻後再用於製程判斷。

## 單相機校正

1. 選擇同一鏡頭、焦距、解析度的棋盤照片。輸入內角點寬、高及實測格距（mm）。
2. 執行「檢查照片」查看角點及排除原因，再按「計算校正」。建議使用 10 到 20 張不同位置、距離與傾斜角度的照片。
3. 檢查逐張重投影 RMS 與去畸變預覽。可匯出 JSON、重新載入 JSON，或校正並匯出同解析度照片的 PNG。

隨 OpenCV 儲存庫附的樣本在 ../../samples/data，使用檔名含兩位數字的 left 系列。這批照片的棋盤有 9 × 6 個內角點。樣本可用於流程驗證。實際鏡頭校正請使用自己的棋盤和實測格距。

## 重跑驗收及打包

在本目錄執行。

~~~powershell
python -B -m unittest discover -s tests -v
~~~

測試透過 Tk 連接真實 Windows 視窗，檔案選擇由測試提供固定路徑。棋盤照片來自此儲存庫。

~~~powershell
python -m pip install pyinstaller==6.19.0
.\build-windows.ps1
~~~

建置腳本使用目前環境的相依套件，在 dist 建立新的時間戳目錄、免安裝資料夾和 ZIP。可用 -Python 指定虛擬環境的 python.exe。
