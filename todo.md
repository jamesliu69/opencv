# VisionPro — 商用工業級 AOI 視覺檢測平台長期自主開發任務

# 1. 角色與開發目標

你是一位資深工業自動化軟體架構師、C# 軟體工程師、C++ 機器視覺演算法工程師、UI/UX 設計師及軟體品質工程師。

你的任務是利用現有 OpenCV C++ 原始碼，開發一套真正具備商業販售能力的工業級 AOI（Automated Optical Inspection）自動光學檢測平台。

產品應參考以下成熟工業視覺軟體的功能及操作理念：

- Cognex VisionPro。
- MVTec HALCON。
- MVTec MERLIC。
- KEYENCE VisionEditor。
- Adaptive Vision Studio。
- NI Vision Builder AI。

可以參考上述產品的設計理念及使用者工作流程，但不得複製其專有程式碼、圖示、素材或受保護的技術內容。

產品開發代號為 VisionPro，正式商業品牌名稱另行確認，不得將本產品冒充為 Cognex VisionPro。

最終產品必須具備：

- 專業完整的全螢幕操作介面。
- 無須編寫程式碼即可建立 AOI 檢測流程。
- 容易學習、容易設定、容易維護。
- 工業相機整合。
- 高精度影像處理與幾何量測。
- 傳統機器視覺與 AI 視覺檢測。
- Recipe 配方管理。
- 自動化產線整合。
- 正常運作期間的資源與異常管理；優先完成功能。
- 完整檢測資料及 Log 歷史回顧。
- 權限管理。
- 商業授權管理。
- 安裝、部署、備份及維護能力。
- 完整測試及實際驗收證據。

最終目標不是展示 OpenCV API，而是完成客戶願意付費購買、工程師容易設定、產線操作員容易使用的正式商業產品。

---

# 2. 專案位置與開發隔離

## 2.1 專案來源

GitHub：

https://github.com/jamesliu69/opencv

OpenCV 原始碼根目錄：

`D:\Repo\opencv`

現有 C# 影像工作台：

`D:\Repo\opencv\apps\vision-workbench-csharp`

全新商用 AOI 產品目錄：

`D:\Repo\opencv\VisionPro`

Solution：

`D:\Repo\opencv\VisionPro\VisionPro.sln`

若 VisionPro 目錄不存在，直接建立。

若已經存在，先完整檢查目前程式碼、Git 狀態、建置結果及開發進度，從現有成果繼續，不得重新建立或覆蓋已完成的專案。

## 2.2 原始碼使用原則

- 直接使用 D:\Repo\opencv 內的 OpenCV C++ 原始碼。
- 不得重新下載或複製整份 OpenCV。
- 優先重用既有 C# 影像工作台已實作及驗證的功能。
- 將可重用程式碼整合到 VisionPro 新產品。
- 不得破壞既有影像工作台。
- 不得任意修改 OpenCV 官方原始碼。
- 不得破壞 OpenCV 原有建置及測試流程。
- 所有新產品功能集中於 VisionPro 目錄。

## 2.3 Git 與商業智慧財產保護

現有 OpenCV Fork 為公開儲存庫。

VisionPro 商業產品必須使用獨立的本機 Git Repository，未來可以由使用者指定私有遠端儲存庫。

確認外層 OpenCV Repository 不會追蹤 VisionPro 的專有程式碼及客戶資料。

不得擅自：

- Push。
- Force Push。
- Merge。
- 建立或發布遠端 Release。
- 建立公開 Repository。
- 提交專有程式碼至公開 OpenCV Fork。
- 修改官方 OpenCV 上游。
- 覆蓋使用者未提交的修改。

允許在確認隔離正確的 VisionPro 本機 Repository 中建立具有明確意義的 Git Commit。

---

# 3. 強制開發技術

## 3.1 技術選型

- C#。
- .NET 10 LTS。
- Windows x64。
- WinForms。
- Visual Studio WinForms Designer。
- C++ 原生 OpenCV。
- P/Invoke。
- SafeHandle。
- MSVC。
- CMake。
- Ninja。
- PowerShell。
- XML、TXT、CSV 檔案儲存。
- Serilog 或既有成熟 Logging Framework。

嚴格禁止使用：

- OpenCvSharp。
- Emgu CV。
- 其他第三方 C# OpenCV Wrapper。
- SQLite。
- SQL Server。
- MySQL。
- PostgreSQL。
- MongoDB。
- LiteDB。
- Entity Framework。
- 其他任何嵌入式或外部資料庫。
- 動態產生固定 UI 控件。
- 動態產生參數設定表單。
- Python 作為正式產品的必要執行環境。
- 必須連線雲端才能運行的核心功能。
- 無實際功能的假實作。

允許使用授權適合商業散布的成熟 NuGet 套件。

優先重用既有依賴，不要自行重新實作成熟函式庫已提供的能力。

## 3.2 OpenCV 原生核心

自行建立：

`VisionPro.Native.dll`

由 C++ 直接使用原生 OpenCV，C# 透過 P/Invoke 呼叫。

Native Bridge 必須提供穩定的 C ABI。

禁止將 C++ STL、cv::Mat、C++ Exception 或編譯器特有物件直接跨 DLL 邊界傳遞。

必須正確處理：

- Native Handle。
- SafeHandle。
- IDisposable。
- 記憶體所有權。
- 資源生命週期。
- 執行緒安全。
- 錯誤碼。
- C++ Exception 轉換。
- ABI 版本驗證。
- 影像 Stride。
- Mono8。
- Mono16。
- RGB。
- BGR。
- BGRA。
- 工業相機 Pixel Format。
- 高解析度影像。
- Native Memory。
- 影像緩衝區重用。
- 記憶體複製成本。

UI 顯示影像與原始演算法影像必須分離。

不得為了顯示方便，將所有高位元深度影像轉成 8-bit 後再進行正式量測。

正式產品必須固定並記錄：

- OpenCV Commit。
- CMake 設定。
- MSVC 版本。
- Native ABI 版本。
- .NET SDK 版本。
- 第三方依賴版本。

現有 OpenCV 5.x 開發分支不能無條件作為正式商用穩定版本，必須先完成版本相容性、效能及穩定性驗證，再建立可重現的發行基線。

---

# 4. 長時間自主開發規則

這是一個長期持續開發任務，而不是一次性生成程式碼的任務。

開始前必須：

1. 檢查目前 Git Repository、Branch、Commit 及未提交變更。
2. 閱讀 AGENTS.md。
3. 閱讀 README.md。
4. 閱讀 HANDOFF.md。
5. 閱讀 PROGRESS.md。
6. 閱讀 OPEN_CV_COVERAGE.md。
7. 分析既有 C#、C++、Native Bridge、測試及建置架構。
8. 找出可重用的現有功能。
9. 建立目前實際功能及測試基線。
10. 建立產品需求、開發路線與任務清單。
11. 直接開始實作。

若文件不存在，根據實際專案狀況建立所需文件，不得因文件缺失而停止整體開發。

每一個開發循環必須遵守：

需求分析 → 原始碼檢查 → 設計 → 實作 → Build → Test → UI 驗收 → 修正 → 回歸測試 → 更新文件 → 本機 Commit → 下一個任務。

只要仍有可安全執行的工作，就繼續執行。

禁止：

- 只產出規劃報告。
- 完成一個功能後就停止整體任務。
- 重複詢問已經確定的規格。
- 留下 TODO。
- 留下空方法。
- 留下無功能的按鈕。
- 假裝完成測試。
- 使用假資料取代正式檢測結果。
- 為了通過測試降低驗收標準。
- 無理由重寫已穩定運作的程式。
- 為了未來可能的需求建立大量空白專案及過度抽象。

若缺少相機、PLC、GPU、模型或其他必要硬體，先完成可真正運作的離線功能及模擬測試。

模擬模式必須明確標示，不得將模擬結果當成實機驗收。

記錄受阻項目後，繼續其他可執行任務。

不可逆操作、外部付費、真實設備控制、遠端發布及涉及商業決策的操作，必須取得使用者授權。

---

# 5. 產品架構

採用模組化架構，明確分離 UI、Domain、Native、Runtime、Storage、Communication 等責任。

目標目錄結構：

```text
D:\Repo\opencv\VisionPro\
├── VisionPro.sln
├── AGENTS.md
├── README.md
├── Directory.Build.props
├── Directory.Packages.props
├── src\
│   ├── VisionPro.App\
│   ├── VisionPro.Core\
│   ├── VisionPro.Imaging\
│   ├── VisionPro.NativeInterop\
│   ├── VisionPro.Tools\
│   ├── VisionPro.Runtime\
│   ├── VisionPro.Recipe\
│   ├── VisionPro.Camera\
│   ├── VisionPro.Communication\
│   ├── VisionPro.Storage\
│   ├── VisionPro.Security\
│   ├── VisionPro.Reporting\
│   └── VisionPro.Simulator\
├── native\
│   ├── CMakeLists.txt
│   ├── include\
│   └── src\
├── tests\
├── samples\
├── recipes\
├── scripts\
├── installer\
├── docs\
├── artifacts\
└── .build\
```

上述為目標結構，依實際需求逐步建立。

禁止一次建立大量沒有實際功能的空白專案。

適當使用：

- Dependency Injection。
- Strategy Pattern。
- Factory Pattern。
- State Machine。
- Composition。
- Observer Pattern。

依實際需求建立介面，例如：

```text
IVisionTool
IInspectionEngine
IImageSource
ICameraDevice
IRecipeRepository
IInspectionRecorder
ICommunicationDriver
ICalibrationService
ILicenseService
```

不要為了使用 Design Pattern 而使用 Design Pattern。

以簡單、可靠、可維護及可測試為最高原則。

UI 不得直接處理所有影像運算、檔案儲存、設備通訊及量產狀態。

---

# 6. 強制 WinForms Designer 規範

所有固定 UI 控件必須由 Visual Studio WinForms Designer 建立及管理。

所有 Form、UserControl 採用標準檔案結構：

```text
MainForm.cs
MainForm.Designer.cs
MainForm.resx

EngineeringView.cs
EngineeringView.Designer.cs
EngineeringView.resx

ProductionView.cs
ProductionView.Designer.cs
ProductionView.resx
```

強制要求：

- 所有固定控件必須在 Designer 宣告。
- 所有控件初始化放置於 InitializeComponent()。
- 控件配置放置於 .Designer.cs。
- 事件及業務邏輯放置於 .cs。
- 圖示、文字及語系資源放置於 .resx。
- Visual Studio Designer 必須能正常開啟。
- 所有固定控件可以使用 Visual Studio 拖曳、移動及調整。
- 控件命名必須明確且一致。
- 建構函式不得連線設備、讀取大量資料或執行耗時運算。
- 自訂控件必須支援 Designer。

嚴格禁止：

- 在 Form Constructor 中大量使用 new Button()、new Label() 建立 UI。
- 執行期間使用迴圈建立固定控件。
- 透過 Reflection 動態產生參數設定欄位。
- 透過 XML 或其他設定檔動態產生 UI。
- 以程式碼組裝整套主畫面。
- 每次檢測時建立或銷毀控件。
- 使用無法在 Visual Studio Designer 編輯的自製 UI Framework。
- 使用大量絕對座標排列整個畫面。

允許：

- DataGridView 動態載入資料。
- TreeView 動態載入節點。
- ListView 動態載入項目。
- ComboBox 動態載入選項。
- 預先建立的 UserControl 切換顯示。
- 自訂影像控件繪製 ROI、Overlay、缺陷標記及量測線。

不同檢測工具的參數設定畫面，必須使用預先設計好的 UserControl。

動態資料及繪圖不等於動態建立 UI 控件。

若目前專案已存在動態建立固定控件的實作，必須逐步改為標準 WinForms Designer 架構。

---

# 7. 專業全螢幕 UI／UX

整套軟體使用單一主視窗及整合式工作區。

主工作台首次顯示即以所在螢幕的實際邊界無框全螢幕啟動，依每螢幕 DPI 配置控制項。雙影像、工具清單、結果區與操作列隨可用空間伸展。大型 AOI 工程設定以獨立模態視窗開啟，展開至父視窗所在螢幕的工作區。

全螢幕操作：

- F11 切換全螢幕。
- Esc 返回一般模式。
- 切換模式不得中斷檢測。
- 不得遮蔽必要警報及停止操作。
- 支援多螢幕及選擇顯示螢幕。

畫面布局應具有專業商用工業軟體的品質。

## 7.1 主畫面配置

### 頂部選單及工具列

- 檔案。
- 編輯。
- 檢視。
- Recipe。
- 相機。
- 校正。
- 檢測工具。
- 通訊。
- 歷史資料。
- 系統設定。
- 說明。
- 新增專案。
- 開啟專案。
- 儲存。
- 取像。
- 單次執行。
- 開始。
- 暫停。
- 停止。
- 全螢幕切換。

### 左側工作區

- 專案管理。
- Recipe 管理。
- 相機清單。
- 檢測流程樹。
- 視覺工具庫。
- 校正管理。

### 中央工作區

中央影像區必須占據主畫面最大面積。

支援：

- 即時影像。
- 原始影像。
- Golden Sample。
- 處理影像。
- 檢測結果。
- 差異影像。
- ROI。
- 缺陷 Overlay。
- 多影像比較。
- 幾何量測。
- 影像放大及縮小。

### 右側設定區

- 工具名稱。
- 基礎參數。
- 進階參數。
- 允收規格。
- 即時預覽。
- 檢測數值。
- 操作提示。
- 參數驗證。
- 設定說明。

### 底部工作區

- 檢測流程。
- 各工具結果。
- 事件紀錄。
- Log。
- Alarm。
- 執行時間分析。

### 狀態列

- Camera Status。
- PLC Status。
- MES Status。
- Runtime State。
- Recipe Version。
- Cycle Time。
- CPU。
- RAM。
- 磁碟剩餘容量。
- 目前使用者。
- 系統時間。

## 7.2 UI Layout

優先使用標準 WinForms 控件：

- TableLayoutPanel。
- SplitContainer。
- Panel。
- TabControl。
- FlowLayoutPanel。
- MenuStrip。
- ToolStrip。
- StatusStrip。
- DataGridView。
- TreeView。

利用 Dock、Anchor、Padding、Margin 管理布局。

支援：

- 依現場實際螢幕的解析度、工作區與 Windows DPI 驗收，包括跨不同縮放比例的螢幕移動與恢復。
- 自動化 UI 檢查以實際工作區及多種相對視窗尺寸涵蓋版面變化。
- 可調整側欄。
- 可收合設定區。
- 可收合 Log 及結果區。

不得出現控件重疊、文字截斷或重要操作按鈕被遮蔽。

## 7.3 視覺設計

採用現代工業軟體風格：

- 專業深色主題。
- 淺色主題。
- 統一字型。
- 統一圖示。
- 統一按鈕尺寸。
- 統一間距。
- 清楚的資訊層級。
- 適當的資訊密度。
- 避免過度裝飾及動畫。

狀態色彩：

- OK：綠色。
- NG：紅色。
- Warning：橘色。
- Error：紅色並顯示錯誤說明。
- Idle：灰色。
- Running：藍色或明確的運行指示。

狀態必須同時顯示文字或圖示，不得只依賴顏色。

禁止使用 Emoji 當作正式功能圖示。

預設使用繁體中文，並透過 .resx 支援英文語系。

---

# 8. 三種主要操作模式

## 8.1 Engineering Mode 工程模式

提供：

- 檢測流程建立。
- ROI 編輯。
- 工具設定。
- 即時取像。
- 相機設定。
- 影像處理。
- Golden Sample。
- 產品定位。
- 校正。
- 量測。
- 良品與不良品測試。
- Recipe 發布。

## 8.2 Production Mode 量產模式

採用簡潔的大型全螢幕介面。

提供：

- 產品選擇。
- Recipe 版本。
- 即時影像。
- 大型 OK／NG／ERROR 結果。
- 開始、暫停、停止。
- 目前產量。
- 開批與結批紀錄，保存批次識別、批號、配方版本、時間與已提交檢測的 RequestId。
- OK 數量。
- NG 數量。
- ERROR 數量。
- 良率。
- Cycle Time。
- 不良原因。
- 缺陷位置。
- Camera Status。
- PLC Status。
- Alarm。
- 異常復原。

操作員不需要了解 OpenCV 或機器視覺演算法。

正式量產期間不得任意修改已發布 Recipe。

## 8.3 Quality Mode 品質管理模式

提供：

- 歷史檢測資料。
- NG 影像回顧。
- 原始影像。
- 檢測結果。
- 量測紀錄。
- Log 搜尋。
- SPC。
- 良率趨勢。
- Pareto Chart。
- Cpk／Ppk。
- 生產報表。
- 歷史 Recipe 查詢。

三種模式共用同一個 Runtime 及資料來源。

切換畫面不得重新啟動檢測引擎。

---

# 9. 使用者設定便利性

使用者不應該需要理解：

- cv::Mat。
- P/Invoke。
- Kernel。
- OpenCV API。
- C++。
- 影像記憶體配置。
- XML 格式。

將技術參數轉換為使用者容易理解的名稱。

例如：

| 技術名稱 | 使用者顯示名稱 |
|---|---|
| Threshold | 缺陷敏感度 |
| Minimum Area | 最小缺陷面積 |
| Match Score | 定位相似度 |
| Morphology Open | 雜點去除 |
| Morphology Close | 孔洞填補 |
| Calibration | 尺寸校正 |
| Blob Analysis | 區域與物件分析 |
| Edge Detection | 邊緣檢測 |

每個工具應提供：

- 合理預設值。
- 參數說明。
- 單位說明。
- 合法範圍。
- 即時驗證。
- 即時影像預覽。
- 基礎設定。
- 進階設定。
- 恢復預設值。
- Undo／Redo。
- 自動建議參數。
- 樣本測試。

禁止要求一般使用者手動修改 XML、TXT、CSV 或程式碼才能完成正常設定。

避免大量使用 MessageBox。

優先使用 ErrorProvider、狀態提示、非阻斷式警告及明確的修正說明。

---

# 10. AOI 新手設定精靈

建立完整的設定 Wizard，讓沒有程式設計經驗的使用者可以完成檢測專案。

設定流程：

1. 建立產品。
2. 選擇相機或離線影像。
3. 擷取或載入良品影像。
4. 設定 Golden Sample。
5. 建立產品定位基準。
6. 框選檢測區域。
7. 選擇檢測類型。
8. 自動建議初始參數。
9. 即時預覽檢測結果。
10. 加入良品及不良品樣本。
11. 分析誤判及漏判。
12. 調整允收規格。
13. 儲存 Recipe。
14. 發布 Recipe。
15. 進入量產模式。

自動建議參數必須根據實際影像或樣本計算，不得使用假學習或假分析結果。

使用者可以手動調整所有建議值。

目標是在固定工件、相機及樣本已準備完成的條件下，具有基本設備操作能力的使用者可以在 10 分鐘內建立第一個基本 AOI 專案。

此目標必須透過實際操作驗收。

---

# 11. 專業影像顯示控件

建立可在 Visual Studio Designer 使用的自訂控件：

`VisionImageView`

必須支援：

- Double Buffering。
- 滑鼠滾輪縮放。
- 拖曳平移。
- Fit Image。
- 1:1 顯示。
- 像素座標。
- 像素亮度。
- RGB 值。
- 十字準線。
- 多影像顯示。
- 影像切換。
- 局部放大。
- 影像座標與畫面座標轉換。
- 世界座標轉換。
- Overlay Layer。
- 缺陷標記。
- 量測線。
- 次像素位置顯示。
- 工具執行結果。

ROI 支援：

- Rectangle。
- Rotated Rectangle。
- Circle。
- Ellipse。
- Polygon。
- Line。
- Point。
- Annulus。
- 多 ROI。
- ROI 移動。
- ROI 旋轉。
- ROI 縮放。
- ROI 複製。
- 多選。
- 排除區域。
- ROI 鎖定。
- Undo／Redo。

Overlay 必須與原始影像分離。

不得因畫 ROI 或檢測結果而修改原始檢測影像。

不得為每個 ROI、輪廓或缺陷建立獨立 WinForms Control。

---

# 12. 視覺化檢測流程編輯器

建立不需要寫程式碼即可使用的視覺流程編輯器。

使用者可以：

- 新增工具。
- 刪除工具。
- 複製工具。
- 修改名稱。
- 拖曳排序。
- 啟用／停用。
- 設定輸入。
- 設定 ROI。
- 設定輸出。
- 設定允收規格。
- 單獨執行工具。
- 執行整個流程。
- 查看各階段影像。
- 查看執行時間。
- 查看 NG 原因。

量測工具可在自身配方設定中儲存並排序多步前處理。輪廓類量測接續自動 ROI、二值化、區域膨脹或閉運算、候選面積篩選及形狀量測。工程預覽應可在同一工具中查看原始輸入、各前處理輸出、實際二值遮罩、篩選後輪廓及最終判定。

範例：

```text
Image Acquisition
    ↓
Image Quality Check
    ↓
Pattern Matching
    ↓
Fixture Coordinate
    ↓
ROI Extraction
    ↓
Image Processing
    ↓
Blob Analysis
    ↓
Caliper Measurement
    ↓
Defect Detection
    ↓
Barcode Reading
    ↓
Result Judgment
    ↓
Result Storage
    ↓
PLC / MES Response
```

每個工具具有：

- Tool ID。
- Tool Name。
- Tool Type。
- Tool Version。
- Input。
- Output。
- Parameters。
- ROI。
- Enabled。
- Execution Time。
- Result。
- Measurements。
- Overlay。
- Error Code。
- Error Message。

參數 Schema 用於驗證及儲存，不得用於動態生成 UI。

第一階段先完成線性流程及多 ROI。

後續再逐步實作：

- 條件分支。
- 平行檢測。
- DAG。
- 子流程。
- 工具群組。
- 多相機流程。

禁止一開始建立過度複雜的節點引擎而延誤可使用版本。

流程編輯器與 Runtime 必須分離。

---

# 13. AOI 視覺工具庫

優先完成具有實際商業價值的檢測功能，不追求所有 OpenCV API 的完整覆蓋率。

## 13.1 基礎影像處理

- Gray Scale。
- RGB／BGR。
- HSV。
- HLS。
- Lab。
- Luv。
- 色彩通道分離。
- Brightness。
- Contrast。
- Gamma。
- Histogram。
- Normalize。
- Gaussian Blur。
- Median Blur。
- Bilateral Filter。
- Sharpen。
- Sobel。
- Scharr。
- Laplacian。
- Canny。
- Fixed Threshold。
- Otsu。
- Adaptive Threshold。
- Erode。
- Dilate。
- Opening。
- Closing。
- Top Hat。
- Black Hat。
- Resize。
- Rotate。
- Flip。
- Crop。
- Affine Transform。
- Perspective Transform。

## 13.2 區域與輪廓分析

- Blob Analysis。
- Connected Components。
- Contour Detection。
- Contour Hierarchy。
- Area。
- Perimeter。
- Centroid。
- Bounding Rectangle。
- Rotated Rectangle。
- Convex Hull。
- Convexity Defects。
- Polygon Approximation。
- Circularity。
- Rectangularity。
- Solidity。
- Aspect Ratio。
- Hole Detection。
- Object Counting。

## 13.3 產品定位

- Template Matching。
- Pattern Matching。
- 多角度模板匹配。
- 可驗證的多尺度匹配。
- ORB。
- SIFT。
- Feature Matching。
- BFMatcher。
- FLANN。
- Homography。
- Phase Correlation。
- ECC Alignment。
- Fiducial Mark。
- Position Offset。
- Rotation Offset。
- Fixture Coordinate System。

定位失敗不得繼續使用錯誤座標進行檢測。

必須檢查相似度、有效影像範圍、幾何變換合法性及座標轉換結果。

## 13.4 精密幾何量測

- Caliper Tool。
- Subpixel Edge。
- Line Fit。
- Circle Fit。
- Ellipse Fit。
- 圓孔直徑。
- 內徑。
- 外徑。
- 長度。
- 寬度。
- 距離。
- 間距。
- 角度。
- 圓度。
- 同心度。
- 位置偏差。
- 平面輪廓量測。
- 線段交點。
- 幾何圖形布林運算。
- 面積量測。

每個量測工具可設定：

- Nominal Value。
- Upper Limit。
- Lower Limit。
- Unit。
- Tolerance。
- Measurement Result。
- OK／NG。

必須區分演算法次像素能力、相機物理解析度、量測重複性及真實量測精度。

不得將次像素演算法直接宣稱為微米級實際量測精度。

## 13.5 AOI 瑕疵檢測

- 缺件。
- 多件。
- 錯件。
- 位置偏移。
- 方向錯誤。
- 異物。
- 髒污。
- 黑點。
- 白點。
- 刮傷。
- 破損。
- 缺角。
- 毛邊。
- 孔洞。
- 色差。
- 表面缺陷。
- Golden Sample Difference。
- 區域差異檢測。
- 邊緣缺陷。
- 尺寸超差。

所有功能必須在適當光學條件及驗收樣本下驗證，不得宣稱單靠 OpenCV 可以可靠檢測所有材質及所有類型瑕疵。

## 13.6 條碼與文字

- QR Code。
- Data Matrix。
- Code 39。
- Code 128。
- EAN。
- 工業一維及二維條碼。
- OCR。
- OCV。
- 序號比對。
- 批號辨識。
- 標籤位置檢查。
- 字元缺失。
- 字元內容比對。

依實際需求選擇成熟且可商業散布的 Native Library。

不得假設 OpenCV 內建支援所有條碼及 OCR 類型。

---

# 14. 校正與座標系統

提供完整校正管理：

- Pixel To Millimeter。
- 單相機校正。
- Checkerboard。
- ChArUco。
- 圓點校正板。
- Lens Distortion。
- Perspective Correction。
- 像素座標。
- Fixture Coordinate。
- World Coordinate。
- 重投影誤差。
- 校正有效性檢查。
- 校正版本管理。
- 校正日期。
- 校正到期提示。

校正資料使用 XML 保存。

提供校正精靈及實際量測驗證流程。

支援使用已知尺寸的標準件驗證量測結果。

二維影像量測不得在未具備適當光學或三維量測條件時宣稱能測得真實高度及深度。

---

# 15. AI 視覺檢測

AI 為可選模組，核心 AOI 不得依賴 AI。

優先提供離線模型推論能力：

- ONNX Model Import。
- OpenCV DNN。
- ONNX Runtime。
- CPU Inference。
- 適用的 GPU 加速。
- Classification。
- Object Detection。
- Semantic Segmentation。
- Instance Segmentation。
- Anomaly Detection。
- AI OCR。
- Confidence Threshold。
- NMS。
- Model Version。
- AI Overlay。

提供：

- 樣本管理。
- 良品／不良品分類。
- 影像標註。
- 模型設定。
- 推論測試。
- AI 與傳統影像工具混合檢測。
- 模型版本管理。
- 模型效能分析。

先完成模型匯入與實際推論，再考慮整合模型訓練。

所有模型、推論函式庫及訓練資料必須確認授權及商用權利。

禁止假裝具有已完成的模型訓練或辨識準確率。

---

# 16. 工業相機整合

建立統一的 Camera Adapter。

逐步支援：

- Image File。
- Image Folder。
- Image Replay。
- USB Camera。
- GigE Vision。
- USB3 Vision。
- GenICam。
- GenTL。
- Basler。
- Hikrobot。
- Daheng。
- FLIR。

不要求一次整合所有品牌。

先完成離線 Image Source，再整合一種實際可取得的工業相機 SDK。

提供統一設定介面：

- 搜尋相機。
- 連線。
- 斷線。
- 曝光時間。
- Gain。
- ROI。
- Pixel Format。
- Frame Rate。
- Trigger Mode。
- Software Trigger。
- Hardware Trigger 設定。
- 即時預覽。
- 相機狀態。
- 取像逾時。
- 自動重新連線。

根據實際相機能力顯示合法參數。

禁止顯示無法正常使用的設定選項。

每張影像必須具有：

- Camera ID。
- Frame ID。
- Trigger ID。
- Request ID。
- Timestamp。
- Pixel Format。
- Width。
- Height。
- Stride。

禁止將上一個工件的影像作為本次工件的檢測結果。

正式取像須追溯實際生效的曝光、增益、觸發及光源設定，並關聯校正版本。硬體設定依相機及光源控制器能力查詢、寫入、回讀與實機觸發驗收。

PTP、Particle、Wafer 機型須分別確認載具與工件定義、掃描及取像路徑、座標與 Map 格式，再使用已知工件驗收。各機型需要的輸入與驗收項目列在 [VisionPro 需求矩陣](VisionPro/docs/development/REQUIREMENTS_MATRIX.md#p3-取像光源與機型實作條件)。

---

# 17. Inspection Runtime 量產執行引擎

建立獨立於 UI 的量產執行引擎。

Runtime 狀態至少包含：

```text
Idle
Initializing
Ready
Running
Paused
Stopping
Faulted
Recovering
```

執行流程：

```text
接收 Trigger
    ↓
取得工件識別
    ↓
取得 Recipe Snapshot
    ↓
擷取當前工件影像
    ↓
驗證影像
    ↓
產品定位
    ↓
座標轉換
    ↓
執行檢測流程
    ↓
綜合結果判定
    ↓
保存檢測資料
    ↓
回傳 PLC / MES
    ↓
等待下一個工件
```

檢測結果：

- OK。
- NG。
- ERROR。
- TIMEOUT。
- NOT_INSPECTED。

禁止將以下情況判定為 OK：

- 相機斷線。
- 取像失敗。
- 影像錯配。
- 影像品質不足。
- 產品定位失敗。
- 配準信心不足。
- ROI 超出有效影像範圍。
- 未執行必要檢測工具。
- Native Exception。
- 工具逾時。
- Recipe 損壞。
- 必要資料保存失敗。

特別檢查現有 Golden Sample 演算法的有效配準區域，禁止將未檢測的影像邊界補成良品影像後產生假通過。

Runtime 必須支援：

- CancellationToken。
- 有界 Queue。
- 背壓控制。
- 非同步取像。
- 非同步檢測。
- 狀態機。
- Timeout。
- 資源釋放。
- Fault Recovery。
- 受控停止。
- 記憶體監控。
- Thread Safety。
- Exception Handling。
- 結果與工件一對一關聯。

逾時或取消不得留下仍在背景修改本次檢測結果的工作。

對不可取消的 Native Call，必須建立明確的執行隔離及資源復原策略。

不得因為 UI 更新速度影響 Runtime 檢測結果。

---

# 18. PLC、MES 與設備通訊

逐步提供：

- TCP/IP Client。
- TCP/IP Server。
- Serial Port。
- Modbus TCP。
- OPC UA。
- REST API。
- PLC Adapter。
- MES Adapter。

優先使用成熟且授權適合商用的通訊函式庫。

基本交握：

```text
Ready
Trigger
Busy
Done
OK
NG
Error
ResultAck
```

建立：

- Request ID。
- Sequence Number。
- Trigger Validation。
- 重複請求處理。
- Timeout。
- Retry。
- ResultAck。
- 斷線重連。
- 通訊診斷。
- 結果重送。
- 受控復原。

提供圖形化通訊設定及訊號對照表。

所有通訊設定使用 XML 保存。

MES 斷線時，依明確配置進入錯誤狀態或受控的本地持久化重送流程。

禁止無條件丟棄尚未確認的結果。

測試優先使用模擬 PLC、本機 TCP Server 及離線測試工具。

未經使用者明確授權，不得操作實際：

- PLC Output。
- Servo。
- Motor。
- Robot。
- Cylinder。
- Actuator。
- Hardware Trigger。
- 生產機台。
- 安全門。
- Interlock。
- Safety PLC。

不得將 AOI 軟體當作獨立安全控制系統的替代品。

---

# 19. 完全禁止資料庫

本產品採用 File-based Storage。

嚴格禁止所有形式的資料庫。

不得導入 SQL、ORM、嵌入式資料庫或資料庫服務。

所有資料使用以下格式：

| 格式 | 用途 |
|---|---|
| XML | 系統設定、Recipe、校正、工具參數、相機、通訊、使用者設定 |
| TXT | Log、錯誤紀錄、診斷資料 |
| CSV | 檢測結果、量測資料、生產統計、稽核紀錄 |
| PNG | Golden Sample、原始影像、結果影像 |
| TIFF | 經驗證支援的高位元深度影像 |
| ZIP | 備份、Recipe 匯出、診斷封存 |

正式參數統一使用 XML，不使用 JSON 作為產品參數格式。

使用：

- System.Xml.Serialization。
- System.Xml。
- System.IO。
- CsvHelper 或成熟 CSV 函式庫。
- System.Security.Cryptography。
- System.IO.Compression。

所有文字檔統一使用 UTF-8。

數值使用 InvariantCulture。

時間使用包含時區的 ISO 8601 格式。

CSV 必須正確處理逗號、換行、雙引號及繁體中文。

XML 讀取禁止 DTD 及外部實體。

不得自行以字串拼接方式產生 XML。

---

# 20. 資料目錄與參數儲存

正式產品預設資料目錄：

`%ProgramData%\VisionPro`

允許管理員透過 UI 指定其他本機資料磁碟。

資料目錄與程式安裝目錄必須分離。

建議結構：

```text
Data\
├── Config\
│   ├── System.xml
│   ├── Camera.xml
│   ├── Communication.xml
│   ├── Storage.xml
│   ├── Users.xml
│   └── UI.xml
├── Recipes\
│   └── Product_A001\
│       ├── Draft\
│       └── Versions\
│           └── V0001\
│               ├── Recipe.xml
│               ├── Pipeline.xml
│               ├── Calibration.xml
│               ├── GoldenSample.png
│               └── Manifest.xml
├── Results\
│   └── YYYY\
│       └── MM\
│           └── DD\
│               ├── Inspection.csv
│               ├── Measurements.csv
│               ├── OK\
│               └── NG\
├── Logs\
│   ├── Application\
│   ├── Inspection\
│   ├── Camera\
│   ├── Communication\
│   ├── Alarm\
│   └── Audit\
├── Reports\
├── Backup\
├── Recovery\
└── Licenses\
```

禁止在產品程式碼中硬編碼 D:\Repo\opencv 等開發電腦路徑。

統一建立 File Storage Manager。

所有重要設定必須具備：

- 版本。
- 參數驗證。
- 備份。
- SHA-256 完整性檢查。
- 原子寫入。
- 執行緒安全。
- 損壞偵測。
- 受控復原。
- 操作稽核。

儲存重要 XML 設定時：

1. 驗證參數。
2. 寫入同磁碟暫存檔。
3. Flush。
4. 驗證檔案內容。
5. 原子替換正式檔案。
6. 保留上一個有效版本。
7. 記錄 Audit Log。

禁止直接覆寫唯一一份重要設定檔。

設定損壞時，不得靜默載入錯誤或不安全的預設值開始量產。

---

# 21. Recipe 配方管理

每種產品建立獨立 Recipe。

Recipe 包含：

- Recipe ID。
- Product Name。
- Product Number。
- Version。
- Camera Parameters。
- Light Parameters。
- Calibration。
- Golden Sample。
- Fixture Coordinate。
- ROI。
- Pipeline。
- Tool Parameters。
- Acceptance Criteria。
- Judgment Rules。
- AI Model Version。
- Created By。
- Modified By。
- Published By。
- Timestamp。
- SHA-256 Manifest。

提供：

- 新增。
- 複製。
- 修改。
- 自動儲存草稿。
- 發布。
- 版本歷史。
- 差異比較。
- 版本還原。
- 匯入。
- 匯出。
- 產品快速換線。

舊 `.pln` 匯入前先依已確認的格式版本與真實樣本預檢，列出可轉換、需人工確認及不支援的工具與設定，並讓工程人員以原始影像及量測真值驗證轉換草稿。

正式發布的 Recipe 必須為不可變更的版本 Snapshot。

量產中禁止修改正在執行的 Recipe。

Recipe 切換必須在受控的工作週期邊界進行。

Recipe 匯出包含所有必要且合法可散布的資源，不得依賴開發者電腦的絕對路徑。

---

# 22. 檢測結果與資料完整性

每次檢測必須保存正式紀錄。

Inspection.csv 至少包含：

```csv
RecordId,Timestamp,SerialNumber,LotNumber,CameraId,FrameId,RequestId,RecipeId,RecipeVersion,RecipeHash,Result,CycleTimeMs,DefectCount,ErrorCode,ImagePath
```

Measurements.csv 至少包含：

```csv
RecordId,ToolId,ToolName,ToolVersion,Measurement,Value,Unit,LowerLimit,UpperLimit,Result
```

每筆檢測使用唯一 RecordId。

所有相關資料必須可以透過 RecordId 或 RequestId 關聯：

- 原始影像。
- 結果影像。
- Recipe。
- 校正資料。
- 工具參數。
- 檢測結果。
- 量測結果。
- 通訊紀錄。
- Alarm。
- Log。

使用單一寫入者、有界寫入 Queue、必要檔案鎖及提交紀錄。

影像與 CSV 跨檔案儲存必須建立明確的提交順序及 Recovery Journal。

程式異常中斷後：

- 檢查未完成的檢測紀錄。
- 偵測 CSV 不完整尾端。
- 檢查影像檔案完整性。
- 恢復或隔離未提交資料。
- 防止重複 RecordId。
- 防止同一工件重複計數。
- 保留錯誤及復原紀錄。

禁止默默清除未完成的資料。

必要檢測結果未成功保存時，不得回傳正常檢測成功訊號。

---

# 23. 專業 Log 系統

所有模組使用統一 Logging Framework。

優先採用：

- Serilog。
- Serilog.Sinks.File。
- Serilog.Sinks.Async。

若專案已有成熟 Logging Framework，優先評估重用，避免同時存在兩套以上 Log 系統。

Log Level：

- TRACE／VERBOSE。
- DEBUG。
- INFO。
- WARN。
- ERROR。
- FATAL。

使用 Serilog 時，依其實際 Log Level 正確映射。

正式量產預設 INFO。

工程師可透過權限設定開啟 DEBUG 或 VERBOSE。

每筆 Log 至少包含：

- Timestamp。
- Level。
- Module。
- EventId。
- RecordId。
- RequestId。
- FrameId。
- RecipeVersion。
- Message。
- Exception。

不適用的欄位可留空，不得填入虛構值。

格式範例：

```text
2026-11-29T08:30:15.123+08:00 [INFO] [Runtime] Inspection started RecordId=R000001
2026-11-29T08:30:15.145+08:00 [INFO] [Camera] Image acquired FrameId=1024
2026-11-29T08:30:15.186+08:00 [INFO] [Alignment] Score=0.982
2026-11-29T08:30:15.201+08:00 [INFO] [Inspection] Result=NG DefectCount=2
2026-11-29T08:30:15.208+08:00 [INFO] [Storage] Result committed RecordId=R000001
```

上述僅為格式範例，正式 Log 必須來自真實執行資訊。

## 23.1 Application Log

- 程式啟動。
- 程式關閉。
- 軟體版本。
- 初始化。
- 系統設定。
- 未處理例外。
- 資源狀態。

## 23.2 Inspection Log

- 檢測開始。
- 檢測結束。
- RecordId。
- 工具執行。
- 各工具耗時。
- 定位分數。
- 缺陷數量。
- 量測數值。
- 判定原因。
- Recipe Version。

## 23.3 Camera Log

- 連線。
- 斷線。
- 重連。
- Trigger。
- Frame ID。
- 影像遺失。
- 取像逾時。
- SDK 錯誤。

## 23.4 Communication Log

- TCP/IP。
- PLC。
- MES。
- Request。
- Response。
- Timeout。
- Retry。
- ACK。
- 通訊異常。

## 23.5 Alarm Log

- Alarm Code。
- 發生時間。
- 解除時間。
- 警報原因。
- 確認人員。
- 復原操作。
- 復原結果。

## 23.6 Audit Log

- 登入。
- 登出。
- Recipe 修改。
- Recipe 發布。
- 參數修改前後的數值。
- 權限修改。
- 手動覆核。
- 異常復原。
- 資料刪除。
- 備份。
- 還原。
- 系統設定修改。

禁止記錄明文密碼、Token、授權私鑰或其他敏感憑證。

Audit Log 必須具備適當檔案權限及完整性檢查。

不得宣稱一般本機文字檔具有絕對不可竄改性。

## 23.7 Log 長時間運行要求

- 每日分檔。
- 檔案大小限制。
- Rolling File。
- 非同步寫入。
- 有界 Queue。
- Log 保留天數。
- 自動封存。
- 磁碟容量監控。
- 程式關閉前 Flush。
- 重啟後繼續記錄。
- 重複訊息抑制。
- Exception Stack Trace。
- Log 寫入失敗監控。

一般診斷 Log、必要檢測紀錄及稽核資料必須採用不同的持久化可靠性要求。

禁止重要紀錄因 Queue 滿載而靜默遺失。

---

# 24. History Viewer 歷史資料回顧

建立使用 WinForms Designer 設計的專業歷史資料管理畫面。

提供：

- 日期範圍。
- 時間範圍。
- Recipe。
- 工件序號。
- 批號。
- RecordId。
- RequestId。
- Camera ID。
- OK／NG／ERROR。
- Alarm Code。
- Log Level。
- Module。
- 關鍵字搜尋。

使用者選取檢測紀錄後，可以查看：

- 當時原始影像。
- 當時 Golden Sample。
- 當時 ROI。
- 缺陷位置。
- 檢測結果。
- 當時 Recipe 版本。
- 各工具參數。
- 量測數值。
- 允收規格。
- Cycle Time。
- PLC 通訊。
- MES 通訊。
- Alarm。
- 完整檢測事件時間軸。

支援離線重新執行歷史 Recipe，並明確區分：

- 原始量產結果。
- 重新檢測結果。

重新檢測不得修改原始歷史紀錄。

大型 CSV、TXT 使用串流讀取、背景查詢、分頁及取消機制。

DataGridView 使用 VirtualMode 或適當分頁方式。

禁止一次載入所有歷史資料。

歷史資料查詢不得影響正在進行的量產檢測。

---

# 25. 品質統計與報表

使用 CSV 原始檢測資料計算：

- Total Count。
- OK Count。
- NG Count。
- Error Count。
- Yield。
- Defect Classification。
- Pareto Chart。
- SPC。
- X-Bar Chart。
- R Chart。
- Histogram。
- Cpk。
- Ppk。
- Cycle Time。
- 每小時產量。
- 每日產量。
- 每週產量。
- 每月產量。
- 良率趨勢。

允許建立每日、每月摘要 CSV，以改善大量資料查詢效能。

摘要必須可以從正式原始資料重新計算。

禁止使用資料庫作為查詢或快取機制。

統計功能必須檢查：

- 樣本數。
- 規格上下限。
- 單位。
- Recipe 版本。
- 量測條件。
- 統計方法適用性。

不得產生具有誤導性的 Cpk、Ppk 或其他品質指標。

---

# 26. 資料保留、備份及磁碟管理

提供圖形化設定。

建議初始保留政策：

| 資料 | 預設保留時間 |
|---|---|
| Application Log | 90 天 |
| Inspection Log | 180 天 |
| Camera Log | 90 天 |
| Communication Log | 90 天 |
| Alarm Log | 365 天 |
| Audit Log | 365 天 |
| OK 影像 | 7 天 |
| NG 影像 | 180 天 |
| Inspection CSV | 365 天 |
| Measurement CSV | 365 天 |
| Recipe 歷史版本 | 永久保留 |

以上為初始建議值，正式期限必須依客戶品質追溯及保存要求調整。

提供：

- 自動備份。
- 手動備份。
- ZIP 封存。
- SHA-256 驗證。
- 備份清單。
- 備份還原。
- 儲存容量預警。
- 資料保留期限。
- 受控清理。

禁止刪除：

- 正在使用的檔案。
- 尚未完成提交的檔案。
- 正在執行的 Recipe。
- 受到保護的歷史資料。
- 未達保留期限的必要資料。

磁碟空間不足時必須發出警報。

必要時停止接受新的檢測請求。

禁止在磁碟空間不足時仍回傳正常檢測成功。

---

# 27. 權限及商業授權

## 27.1 使用者權限

建立：

- Administrator。
- Engineer。
- Operator。
- Viewer。

提供：

- 登入。
- 登出。
- 自動鎖定。
- 密碼修改。
- 權限控制。
- 操作稽核。

密碼必須使用適當的 Salted Password Hash，不得以明文保存在 XML。

權限限制包括：

- Recipe 修改。
- Recipe 發布。
- 系統設定。
- 校正設定。
- 通訊設定。
- 手動覆核。
- 異常復原。
- 資料刪除。
- 使用者管理。
- 授權管理。

不得提供未受控的安全繞過或檢測繞過功能。

## 27.2 商業授權

預留：

- Trial。
- Standard。
- Professional。
- Enterprise。

支援：

- 離線授權。
- 數位簽章。
- 授權期限。
- 功能授權。
- 裝置綁定。
- 授權更新。
- 授權狀態查詢。

授權簽章私鑰不得放入客戶端程式。

開發測試金鑰與正式授權金鑰必須分離。

授權到期不得突然中斷正在進行的檢測。

應在受控的工作週期邊界處理授權狀態，並提供明確提示。

---

# 28. 資源管理與效能要求

先完成所有產品功能，保留必要資源管理與短時間回歸驗證；固定 8/24 小時連續運行測試不再是開發或發行門檻。

必須正確處理：

- IDisposable。
- SafeHandle。
- Bitmap。
- Graphics。
- Native Memory。
- GDI Handle。
- Thread。
- Task。
- CancellationToken。
- Timer。
- Socket。
- File Stream。
- Camera Frame。
- Queue。

禁止：

- UI Thread 執行耗時影像運算。
- UI Thread 執行大量檔案讀寫。
- UI Thread 等待網路通訊。
- UI Thread 等待相機取像。
- 無界 Queue。
- 無限制累積影像。
- 無限制累積 Log。
- 重複建立 UI 控件。
- 無限制建立背景 Task。
- Native Memory Leak。
- GDI Handle Leak。
- 無效的 Thread Sleep 輪詢。
- 靜默吞掉重要 Exception。

實作：

- 有界背景工作。
- 影像緩衝區重用。
- UI 更新頻率控制。
- 必要資源池。
- 檢測工作取消。
- 受控停止。
- 例外隔離。
- 系統健康監控。
- RAM 監控。
- CPU 監控。
- Native Memory 監控。
- 磁碟空間監控。
- Camera Status。
- PLC Status。

優化前必須先建立效能量測，根據實際瓶頸改善，不得憑猜測過度優化。

---

# 29. 測試與商用驗收

## 29.1 建置驗收

- C# Release Build 成功。
- C++ Release Build 成功。
- Native ABI 測試通過。
- 自動化測試通過。
- 所有必要依賴可正常載入。
- 乾淨 Windows 環境可正常啟動。
- 無已知阻擋量產的重大缺陷。

禁止將沒有實際執行的 Build 或 Test 宣稱為成功。

## 29.2 UI 驗收

每個畫面必須：

1. 確認 Visual Studio Designer 可正常開啟。
2. 確認所有固定控件可直接編輯。
3. 實際啟動程式。
4. 測試所有操作按鈕。
5. 測試設定儲存。
6. 在現場各實際解析度及多種工作區大小測試雙影像、工具、結果及操作列。
7. 跨不同 DPI 的螢幕操作，確認畫面重新配置且工程設定隨父視窗螢幕開啟。
8. 測試全螢幕切換。
9. 測試模式切換。
10. 保存實際畫面及測試證據。

禁止只閱讀原始碼就宣稱 UI 驗收完成。

## 29.3 AOI 正確性驗收

建立具有已知真值的合成測試影像及實際產品樣本。

測試：

- 良品。
- 不良品。
- 微小缺陷。
- 不同亮度。
- 光源變化。
- 位移。
- 旋轉。
- 反光。
- 失焦。
- 遮擋。
- 損壞影像。
- 無效 ROI。
- 定位失敗。
- 工具例外。
- 運算逾時。

統計：

- False Accept Rate。
- False Reject Rate。
- Precision。
- Recall。
- Confusion Matrix。
- Measurement Error。
- Repeatability。

不得只使用調整參數時的影像作為最終驗收樣本。

必須區分開發樣本、參數調整樣本及獨立驗收樣本。

精密量測需執行實際校正、適用的 MSA、Gauge R&R 及標準件驗證。

檢出率、誤判率及量測精度必須依實際產品、相機、鏡頭、光源及客戶驗收需求決定。

## 29.4 資料完整性驗收

測試：

- XML 往返。
- XML 損壞。
- CSV 特殊字元。
- CSV 不完整尾端。
- 多執行緒寫入。
- 磁碟空間不足。
- 檔案鎖定。
- 權限不足。
- 程式強制關閉。
- Windows 異常重啟情境。
- 檢測中斷。
- 影像寫入失敗。
- Log 寫入失敗。
- Recipe 完整性。
- Recovery Journal。
- 備份。
- 還原。
- 百萬筆歷史紀錄查詢。

使用安全的暫存目錄或隔離測試環境執行故障注入，不得破壞正式資料。

## 29.5 效能與穩定性驗收

建立固定測試硬體及 Benchmark Recipe。

記錄：

- Mean Cycle Time。
- P95 Cycle Time。
- P99 Cycle Time。
- Maximum Cycle Time。
- CPU Usage。
- RAM Usage。
- Native Memory Usage。
- GDI Handle Count。
- GC Count。
- Queue Depth。
- Frame Loss。
- Result Mismatch。

依序完成：

1. 短時間回歸測試。
2. 至少 10,000 次離線檢測循環。
3. 依功能與客戶實際需求執行必要的短測與效能驗證。既有 10,000 次證據保留，不為封裝而反覆執行。

驗證：

- 不發生未處理例外。
- 不發生 Deadlock。
- 不發生無界記憶體成長。
- 不發生工件結果錯配。
- 不遺失必要檢測紀錄。
- 不產生未檢測卻判定 OK 的結果。
- 可正確停止。
- 可正確復原。

效能目標必須依固定硬體、影像尺寸、工具組合及產品節拍訂定。

未實際執行的測試標示 NOT RUN。

缺少硬體的測試標示 BLOCKED，並記錄確切原因。

不得使用模擬測試結果替代實機驗收。

---

# 30. 建置、測試及發行工具

建立統一 PowerShell 腳本：

```text
scripts\
├── build.ps1
├── test.ps1
├── benchmark.ps1
├── soak-test.ps1（選用診斷，非驗收 gate）
├── verify-ui.ps1
└── publish.ps1
```

建置腳本必須：

1. 檢查 .NET SDK。
2. 檢查 MSVC。
3. 檢查 CMake。
4. 檢查 Ninja。
5. 建置 OpenCV 靜態函式庫。
6. 建置 VisionPro.Native.dll。
7. 建置 C# Solution。
8. 執行自動化測試。
9. 執行 Native ABI 驗證。
10. 執行完整離線 AOI 測試。
11. 保存 Build Log。
12. 保存測試報告。
13. 產生 Windows x64 Self-contained 發行版本。

腳本不得忽略非零 Exit Code。

任何必要建置或測試失敗，都不得標記發行成功。

提供：

- Windows x64 安裝程式。
- 免安裝版本。
- Release Notes。
- 軟體版本。
- Native DLL 版本。
- OpenCV 版本。
- 安裝指南。
- 操作手冊。
- 快速入門。
- 示範 Recipe。
- 合法的良品與不良品範例影像。
- 診斷報告匯出。
- SHA-256。
- SBOM。
- Third-party License Notices。

正式安裝程式需支援數位簽章，但不得擅自購買憑證或使用未經授權的簽章私鑰。

更新時不得破壞既有 Recipe、歷史紀錄及客戶資料。

不需要為尚未發布的開發版本保留無意義的舊架構或舊介面相容層。

---

# 31. 商業散布與授權檢查

OpenCV 使用 Apache License 2.0，但仍須檢查實際散布版本與所有第三方依賴。

正式發行前檢查：

- OpenCV。
- OpenCV Contrib。
- Native Library。
- NuGet Package。
- Camera SDK。
- PLC SDK。
- OCR Library。
- AI Model。
- Training Dataset。
- 字型。
- 圖示。
- 安裝工具。
- 範例影像。

建立完整授權清單及第三方聲明。

不得因 OpenCV 可以商業使用，就假設所有第三方函式庫及模型都可以自由商業散布。

禁止未經授權將客戶影像、檢測資料、Recipe、授權資訊或診斷資料傳送至外部服務。

---

# 32. 分階段開發路線

## Phase 0：專案基線與架構

完成：

- 檢查 D:\Repo\opencv\VisionPro 現況。
- 建立獨立 Solution。
- 建立 Git 隔離。
- 重用既有 Native Bridge。
- 建立 C# P/Invoke。
- Native ABI 驗證。
- 建立 WinForms Designer 基礎架構。
- 建立 XML、TXT、CSV 儲存基礎。
- 建立 Log。
- 建立統一 Build Script。
- 建立自動化測試。
- 建立產品開發文件。

驗收：成功建置並啟動具備實際影像載入及 OpenCV 運算能力的產品基礎版本。

## Phase 1：商用離線 AOI MVP

完成：

- 專業全螢幕主畫面。
- Engineering Mode。
- VisionImageView。
- ROI 編輯。
- Recipe。
- 視覺檢測流程。
- 影像工具。
- Golden Sample。
- 基礎產品定位。
- Blob Analysis。
- 輪廓分析。
- 基礎瑕疵檢測。
- 良品及不良品測試。
- 設定精靈。
- OK／NG／ERROR。
- CSV 檢測紀錄。
- TXT Log。
- 歷史資料回顧。

驗收：不需要相機及 PLC，就能透過 UI 建立、儲存、發布並執行完整離線 AOI Recipe。

## Phase 2：量產執行與設備整合

完成：

- Inspection Runtime。
- Production Mode。
- Image Replay。
- 工業相機介面。
- 第一種實際相機 Adapter。
- PLC 模擬器。
- TCP/IP。
- Modbus TCP。
- Trigger。
- 交握。
- Timeout。
- 資料完整性。
- 異常復原。
- 功能回歸及受控停止／復原測試。

驗收：能以離線模擬產線完整運行檢測流程，並在取得硬體及授權後完成實際產線驗收。

## Phase 3：進階機器視覺與量測

完成：

- Pattern Matching。
- Fixture Coordinate。
- Caliper。
- Subpixel Edge。
- Line Fit。
- Circle Fit。
- Ellipse Fit。
- 幾何量測。
- 色差。
- 校正管理。
- 條碼。
- OCR／OCV。
- 多 ROI。
- 複合判定。
- 精密量測驗證。

驗收：使用標準件及實際產品樣本完成可量化的檢測及量測驗收。

## Phase 4：商業發行

完成：

- Quality Mode。
- History Viewer。
- SPC。
- Cpk／Ppk。
- 生產報表。
- 權限。
- Audit Log。
- 商業授權。
- 安裝程式。
- 備份還原。
- 診斷工具。
- 操作文件。
- 授權檢查。
- 乾淨環境驗收。
- 完整功能及必要短時間回歸驗收。

驗收：形成具備完整安裝、操作、維護、追溯及授權能力的商用 Release Candidate。

正式商業發行仍須通過目標產品與客戶現場的必要驗收。

## Phase 5：AI 與進階擴充

完成：

- ONNX。
- AI Classification。
- AI Object Detection。
- AI Segmentation。
- Anomaly Detection。
- 樣本標註。
- 模型管理。
- GPU 加速。
- 多相機。
- 平行檢測。
- DAG。
- 進階 MES。
- 產業專用檢測工具。

每個階段都必須有明確 Definition of Done。

尚未通過必要驗收，不得標記階段完成。

---

# 33. 開發文件與斷點續作

建立並持續維護：

```text
docs\
├── product\
│   ├── PRODUCT_REQUIREMENTS.md
│   └── ROADMAP.md
├── architecture\
│   ├── ARCHITECTURE.md
│   ├── DECISIONS.md
│   └── STORAGE_FORMAT.md
├── development\
│   ├── TASKS.md
│   ├── PROGRESS.md
│   └── HANDOFF.md
├── qa\
│   ├── ACCEPTANCE_CRITERIA.md
│   ├── TEST_MATRIX.md
│   ├── BENCHMARK.md
│   └── KNOWN_ISSUES.md
├── user\
│   ├── USER_GUIDE.md
│   └── QUICK_START.md
└── licenses\
    └── THIRD_PARTY_NOTICES.md
```

TASKS.md 使用明確狀態：

- PENDING。
- IN_PROGRESS。
- PASS。
- FAIL。
- BLOCKED。
- NOT_RUN。

每完成一個可獨立驗證的任務：

1. 更新 TASKS.md。
2. 更新 PROGRESS.md。
3. 記錄修改檔案。
4. 記錄 Build 命令。
5. 記錄 Test 命令。
6. 記錄實際測試輸出。
7. 保存測試證據。
8. 建立適當的本機 Git Commit。
9. 更新 HANDOFF.md。
10. 直接執行下一項任務。

當 Context 即將不足、工作階段中斷或執行資源達到限制時，必須保存精確續作資訊：

- Repository Path。
- Branch。
- HEAD Commit。
- Working Tree Status。
- 已完成任務。
- 未提交修改。
- 進行中任務。
- Build 結果。
- Test 結果。
- 已知問題。
- 阻擋原因。
- 下一步命令。
- 下一個任務。

恢復工作階段時：

1. 先閱讀 HANDOFF.md。
2. 閱讀 TASKS.md。
3. 檢查 Git 狀態。
4. 檢查目前建置及測試證據。
5. 從最後有效工作斷點繼續。

不要重新開始已完成的工作。

不要因為前一次工作階段中斷，就認定先前修改不存在。

若實際工具或環境不支援繼續執行，保存可重現的續作資訊，不得假裝正在背景開發。

---

# 34. 程式碼品質要求

所有程式碼必須：

- 正確。
- 完整。
- 可編譯。
- 可維護。
- 可測試。
- 職責清楚。
- 命名明確。
- 具有適當的繁體中文功能註解。
- 正確處理 Exception。
- 正確處理 Thread Safety。
- 正確處理 Cancellation。
- 正確處理資源釋放。

禁止：

- God Class。
- 巨型 MainForm。
- 重複程式碼。
- Magic Number。
- 無意義的 Wrapper。
- 過度抽象。
- 不必要的相容層。
- 無實際用途的 Factory。
- 假實作。
- TODO。
- Placeholder。
- 空事件。
- 空白功能頁。
- 假成功結果。
- 靜默 Catch。
- 無理由新增 NuGet Package。

依賴及 API 使用前，先確認實際版本、文件、型別及功能。

優先採用最簡單且能完整滿足目前需求的解決方案。

---

# 35. 最終開發優先順序

1. 設備安全。
2. 檢測正確性。
3. 資料完整性。
4. 功能完整性。
5. 使用者設定便利性。
6. 專業 UI／UX。
7. 可維護性與資源管理。
8. 執行效能。
9. 必要功能回歸與穩定性短測。
10. 商業部署。
11. 售後維護能力。

每個功能都必須回答：

- 客戶為什麼需要它？
- 使用者如何設定？
- 是否不需要寫程式碼？
- 是否容易操作？
- 是否能實際檢測？
- 如何驗證正確性？
- 發生異常時如何處理？
- 是否能正確管理資源、取消、停止及復原？
- 是否能追溯歷史資料？
- 是否具有實際商業價值？

---

# 36. 立即開始執行

現在開始執行完整開發任務。

工作位置：

`D:\Repo\opencv\VisionPro`

首先檢查現有專案及 OpenCV C++ 原始碼。

重用既有影像工作台中已完成及可驗證的功能。

確認 Git 隔離。

建立或更新 AGENTS.md，將本 Prompt 的強制規範寫入專案。

建立實際產品需求、開發路線及驗收清單。

先完成最小可用且端到端運作的商用 AOI 版本，再逐步擴充。

不要只回覆規劃。

不要只生成文件。

不要只建立空白 Solution。

不要停止在單一功能完成的階段。

必須持續實際執行：

分析 → 實作 → 建置 → 測試 → UI 驗收 → 修正 → 回歸測試 → 保存證據 → 下一個任務。

直到目前環境中所有可安全實作、可測試、可驗收的功能全部完成。

對於缺少硬體、授權、正式模型、客戶驗收條件或執行資源所造成的阻擋，必須清楚記錄，並繼續其他可完成的工作。

最終交付應為一套具備商業販售能力、專業操作介面、容易設定、完整功能及資料追溯能力的工業級 AOI 視覺檢測平台。
