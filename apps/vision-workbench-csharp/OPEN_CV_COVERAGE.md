# OpenCV 公開能力覆蓋矩陣

來源為 **OpenCV 5.2.0-dev**，來源提交 `c685c9a222e3bd17ea374d4733f4139b4bd75bb4`，工作台基線為 `9ad5df34b8766edea41d95119c58999d7fc50ef1`。在工作台目錄執行 `./inventory-opencv.ps1`。輸出位於 `.build/coverage`，包含來源版本、模組、版本控制中的公開 include 路徑、宣告標記、範例與文件路徑。

本次索引含 **22 個主模組目錄、291 個直接位於公開 include 樹的追蹤檔案、3,738 行宣告及文件標記、2,279 個範例及文件路徑**。標記是一個定位索引，行數可能包含型別、部分多行宣告、文件群組及巨集定義。標記之外的 C++ inline、模板、未標記的列舉和相依標頭仍須逐項複核。後續以固定能力編號對照完整簽章及參數規則，模組或家族列可保留為索引。

## Windows x64 Release 實際建置

`BUILD_LIST` 明列 `core,imgproc,imgcodecs,objdetect,calib,video`。以生成的 `.build/opencv/opencv2/opencv_modules.hpp`、`OpenCVConfig.cmake` 及 `CMakeVars.txt` 查核，另編入 `features,flann,geometry,stereo`，合計十個靜態模組。橋接 DLL 的 CMake 元件列出七個直接連結模組，工作台能力另按實際呼叫確認。

| 模組 | Release | 公開入口、既有對接及盤點動作 |
|---|---|---|
| `calib` | 已編入 | `opencv2/calib.hpp`。單相機棋盤校正、重投影、去畸變已接入。盤點其他靶標、校正重載及旗標、PnP、立體及手眼校正。 |
| `core` | 已編入 | `opencv2/core.hpp` 與 `core/*`。Mat 生命週期、BGR 往返、LUT、幾何索引與部分 AOI 陣列運算已接入。盤點深度、通用 Mat、代數、持久化、GPU 及平台後端。 |
| `dnn` | 未編入 | `opencv2/dnn.hpp` 與 `dnn/*`。依序驗證 CPU ONNX 輸入、前處理、推論及結果，再盤點模型格式、層、網路及各後端。 |
| `features` | 依賴編入 | `opencv2/features.hpp`。尚待接出關鍵點、描述子、關鍵點繪製及匹配。 |
| `flann` | 依賴編入 | `opencv2/flann.hpp`、`flann/miniflann.hpp` 等。盤點精確及近鄰索引、距離、搜尋與索引持久化。 |
| `geometry` | 依賴編入 | `opencv2/geometry.hpp`。現有幾何 UI 多由 C# 及 NetTopologySuite 實作，橋接另有校正及幾何支援。盤點 2D、3D、線段、姿態與需 Eigen 的項目。 |
| `highgui` | 未編入 | `opencv2/highgui.hpp`。逐項對照現有 WinForms 視窗、滑鼠與影像預覽。另盤點 Win32、OpenGL 與外部 GUI 後端。 |
| `imgcodecs` | 已編入 | `opencv2/imgcodecs.hpp`。PNG／JPEG 已有 `imdecode`、`imencode` 與 GDI+ 快速另存。已對接原生型別讀取及 8／16 位元 PNG 輸出。其餘旗標、格式、多頁、動畫及中繼資料見 IO 各列。 |
| `imgproc` | 已編入 | `opencv2/imgproc.hpp`。影像處理與 AOI 有部分入口，以下按門檻、形態學、繪圖、輪廓等區分。 |
| `java` | 未編入 | Java 與 Android 語言繫結及平台相機介面，列為重複語言繫結及平台差異。 |
| `js` | 未編入 | JavaScript／WebAssembly 繫結。算法隨原生模組盤點。 |
| `objc` | 未編入 | Objective-C／Apple 平台繫結。算法隨原生模組盤點。 |
| `objdetect` | 已編入 | `opencv2/objdetect.hpp` 與 `objdetect/*`。已接 QR。盤點條碼、標記偵測、QR 編碼、分類器、人臉及板卡。 |
| `photo` | 未編入 | `opencv2/photo.hpp`。盤點去噪、修補、HDR、色調映射及影像融合。 |
| `ptcloud` | 未編入 | `opencv2/ptcloud.hpp` 及 `ptcloud/*`。盤點點雲資料、配準、取樣及過濾。 |
| `python` | 未編入 | Python 生成繫結與 NumPy 轉換規則。算法隨原生模組盤點。 |
| `stereo` | 依賴編入 | `opencv2/stereo.hpp`。盤點立體匹配器、視差及參數附件，尚待接出。 |
| `stitching` | 未編入 | `opencv2/stitching.hpp` 及 `stitching/detail/*`。盤點整體拼接、曝光補償、接縫、投影與融合。 |
| `ts` | 未編入 | `opencv2/ts.hpp` 及 `ts/*`。OpenCV 測試及效能測試工具。 |
| `video` | 已編入 | `opencv2/video.hpp`、`video/tracking.hpp` 等。已接 ECC 配準。盤點光流、背景分離、追蹤與濾波。 |
| `videoio` | 未編入 | `opencv2/videoio.hpp`、`videoio/registry.hpp` 等。優先驗證檔案與合成影片，另列相機及編解碼後端。 |
| `world` | 未編入 | 包含其他 OpenCV 模組的聚合建置方式。工作台使用依模組靜態連結。 |

## 已對照的能力

每列以程式入口所支援的變體為範圍。未接的其他變體留在各自的待辦列，或列於仍待細分的家族。原生矩陣的灰階結果在目前 WinForms 預覽、直方圖及匯出入口複製為 24 bpp Bitmap。除非列內另註，畫面輸入採 PNG／JPEG，運算使用 8U BGR 或由 BGR 轉換的 8U 灰階，影像結果可匯出 PNG／JPEG。

| ID | 來源 API／用途 | C#／橋接及操作入口 | 型別、參數及輸出 | 狀態 | 證據及下一步 |
|---|---|---|---|---|---|
| CORE-001 | `Mat`、尺寸、列距、8U 轉移 | `NativeImage`／`vw_image_from_bgr`、`vw_image_copy_bgr`、`vw_image_info`、`vw_image_release`，各影像分頁 | 24 bpp 可複製有號列距，原生 8UC1／3，SafeHandle 釋放 | 已離線驗證 | `VerifyInterop` 針對實際 DLL 驗證 BGR 往返與尺寸。原始深度及四通道見 CORE-007，補更多列距邊界。 |
| CORE-002 | `Mat(Rect)`、`clone` | `NativeVision.Process`／`vw_process(0)`，拖曳裁切 | 原圖像素座標、非空矩形；回傳獨立區塊 | 已離線驗證 | `VerifyInterop`、`RunProcessing` 驗證裁切尺寸、像素、無效矩形、串接與復原。 |
| CORE-003 | `rotate`、`flip`、軸順序 `transpose` | 處理頁「幾何」與 `vw_process(2–6)`；C# `RotateRaw`、`FlipRaw`／`vw_orient_raw` | 90°、−90°、180°；翻轉碼的零、正、負；同型二維結果。原生樣本 90° 旋轉使用軸順序轉置及翻轉 | 已離線驗證 | `OrientationVerification.Run` 核對六種操作、單列／欄、16UC4、5 與 40 位元組像素的旋轉、無效旋轉及來源。桌面實際連續旋轉和左右翻轉，逐像素讀回 2 × 3 PNG。 |
| CORE-004 | `bitwise_not` | `vw_process(8)`，處理頁「反相」 | 8U BGR，各通道 255 減原值 | 已離線驗證 | `VerifyInterop` 驗證 RGB 三通道。另盤點 bitwise 遮罩及二元運算。 |
| CORE-005 | `LUT` | `vw_process(9–10)`，亮度與對比、Gamma | 256 筆 8U 查表。亮度範圍 −255～255、對比 0～5、Gamma 0.05～10 | 已實作待驗證 | `RunProcessing` 拒絕非有限 Gamma，待補數值端點及通用查表。 |
| CORE-006 | `add*`、`multiply`、`convertTo`、`split`／`merge`、遮罩、代數、FFT、I/O | AOI 內部使用部分陣列函式，待逐項接出 | 整數、浮點、複數、稀疏矩陣與運算溢位規則待細分 | 待盤點 | `core.hpp`、`core/*` 及公開標記索引。先補像素型別及通道模型。 |
| CORE-007 | `Mat::depth`、`channels`、`elemSize1`、`ptr`、尺寸 | C# `NativeImage.Layout` 及 `CopySamples`／`vw_sample_layout`、`vw_sample_copy` | 非空二維矩陣，回傳深度代碼、位元組數、尺寸、通道及緊密交錯原始樣本；Windows x64 小端序 | 已離線驗證 | `ImageReadVerification.Run` 核對 16UC1、8UC4、8UC1／3、16UC3、原始樣本與小陣列的容量拒絕。其他深度與非連續矩陣仍待取得對應樣本。 |
| CORE-008 | `Mat(rows, cols, type)` 及由外部樣本初始化 | C# `NativeImage.FromSamples`／`vw_image_from_samples` | 8U、8S、16U、16S、32S、32F、64F、Bool，緊密交錯二維樣本複製為獨立矩陣。Windows x64 小端序，Bool 樣本為 0／1 | 已離線驗證 | `RawThresholdVerification.Run` 核對原始容量、大小及輸入獨立性。`RawMorphologyVerification.VerifyBoolean` 核對布林深度與每個樣本。其他深度見 CORE-009。 |
| CORE-009 | `Mat` 的其他公開像素深度 | C# `ImageDepth`、`NativeImage.FromSamples`／`Layout`／`CopySamples` | 會建立及讀回 FP16、BF16、64U、64S、32U、兩種 FP8 的二維矩陣。連同 CORE-008 共 15 種深度，保留原始位元 | 已離線驗證 | `ImageReadVerification.VerifySampleDepths` 逐一驗證多列、三通道、半精度負零及 NaN、128 通道、原始陣列獨立、錯誤深度及容量。[原生探針](.build/evidence/matrix-depths/probe.txt) |
| IO-001 | `imdecode(buf, IMREAD_COLOR)` | `ImageFiles.Open`／`vw_image_decode`，各影像分頁 | `.png`、`.jpg`、`.jpeg`；記憶體輸入、8U BGR，Unicode 檔名由 C# 讀取 | 已離線驗證 | `VerifyFiles`、`VerifyQr` 及棋盤樣本；補同尺寸異深度、EXIF 與縮圖旗標。 |
| IO-002 | `imencode` 的單張 PNG／JPEG 及三個寫入旗標 | `ImageFiles.SaveWithOpenCv`／`vw_image_encode`，影像處理頁「OpenCV 編碼另存」 | 目前結果為 8U BGR。PNG 壓縮 0～9，JPEG 品質 0～100、漸進開關；以原子寫入輸出至 Unicode 路徑 | 已離線驗證 | `VerifyImageEncoding` 讀回 PNG 全像素與 JPEG 容差，區分基線／漸進標記及壓縮輸出，驗證拒絕無效選項與來源覆寫。桌面覆核取消、PNG 壓縮 9、JPEG 品質 88 及漸進標記。 |
| IO-003 | `imread`（值回傳及指定輸出）、`imdecode(..., Mat*)`、`IMREAD_LOAD_GDAL`；檔案與預配置用途 | 已有預設檔案開啟及 IO-007 的原始位元組入口，仍待接其他用途 | 預配置重用、原始像素 UI 與 GDAL 特殊格式 | 待實作 | 先將 IO-007 接入正常檔案操作及明確的預覽轉換。另驗證 Windows GDAL 建置與相依。 |
| IO-004 | `imreadmulti`、`imdecodemulti`、`imencodemulti`、`imcount`、`ImageCollection` | 待接 | 全部或範圍取頁、逐頁迭代、格式相容性 | 待實作 | `imgcodecs.hpp`。確認 TIFF 建置、記憶體限制和取消。 |
| IO-005 | `*WithMetadata`、`*animation`、`haveImageReader`／`haveImageWriter` | 待接 | EXIF、ICC 等中繼資料，動畫影格、時間與重複，讀寫能力探測 | 待實作 | 按每個 codec 的 CMake 開關實測及補可分發授權。 |
| IO-006 | `imencode` 其他寫入旗標及格式、`imwrite`、`imwritemulti` | 待接或待對照等效檔案入口 | JPEG 重啟間隔、亮度／色度、取樣等與其他格式 | 待盤點 | 對照 `ImwriteFlags` 與各編碼後端。原始型別及 libpng 單張旗標見 IO-008／009。 |
| IO-007 | `imdecode(buf, flags)` 原生型別讀取 | C# `NativeVision.DecodeRaw`／`vw_image_decode_mode` | `UNCHANGED`、灰階、BGR、RGB、`ANYDEPTH`、`ANYCOLOR`、縮減 2／4／8、忽略 EXIF。回傳 `NativeImage`，支援旗標組合由解碼器解讀 | 已離線驗證 | `ImageReadVerification.Run` 核對已知 PNG 逐樣本、色序、深度、縮減尺寸與 JPEG EXIF 尺寸。拒絕衝突旗標、GDAL 與損壞資料。更廣格式、縮減像素容差及 UI 見 IO-003 等列。 |
| IO-008 | `imencode(".png", Mat, ...)` 原始樣本 | `NativeVision.Encode(NativeImage, ...)`、`ImageFiles.SaveOriginalPng`，影像處理頁「來源另存 PNG」 | 灰階、BGR、BGRA 各支援 8U／16U，壓縮 0～9。RGBA 檔的 alpha 與透明區色彩保留。原檔中繼資料見 IO-005 | 已離線驗證 | `RunOriginalPng` 驗證六種型別、壓縮兩端、逐樣本、Unicode、拒絕浮點與誤用色序及失敗保護。桌面由 WIC 讀回 Gray16、Bgra32 及處理結果。 |
| IO-009 | `IMWRITE_PNG_STRATEGY`、`IMWRITE_PNG_FILTER`、`IMWRITE_PNG_ZLIBBUFFER_SIZE`、`IMWRITE_PNG_BILEVEL` | C# `NativeVision.EncodePng`／`vw_image_encode_png`；影像處理頁「來源另存 PNG」的 1 位元選項 | libpng 單張 PNG。五種策略、七種濾波值、6～1,048,576 位元組，未指定時採原生預設。1 位元匯出要求 8UC1 黑白像素 | 已離線驗證 | `PngEncodingVerification.Run` 解析 PNG 標頭、zlib 濾波型別、IDAT 分割與 Huffman 編碼，核對全像素與非法值。桌面以 GDI+ 獨立讀回 1 位元輸出。APNG 依 IO-005 另查。 |
| PROC-001 | `resize` 的 `dsize`、`fx/fy`、七種插值 | 桌面指定尺寸 `vw_process(1)`。C# `ResizeRaw`／`vw_resize_raw` | 桌面雙軸縮小用面積，其餘線性。C# 可指定尺寸或比例與插值，回傳同型矩陣。邊長 1～16384、面積最多 4,000 萬像素 | 已離線驗證 | `ResizeVerification.Run` 核對七種插值、指定比例、32F 與 64UC2、無效輸入及桌面文件兩種預設。桌面實際匯出並讀回 3 × 3 全像素，復原後完成其他回歸。指定插值與比例的桌面入口見 PROC-018。 |
| PROC-002 | `cvtColor` 的 BGR↔GRAY | `vw::gray`、`vw::bgr`、`vw_process(7)`，處理與各檢測流程 | 8UC1／3，灰階預覽還原 BGR | 已離線驗證 | `RunProcessing` 的標準 RGB 色塊分箱；其餘色彩空間見 PROC-003。 |
| PROC-003 | `cvtColor`、`cvtColorTwoPlane`、`demosaicing` | 基本色序見 PROC-019，打包色彩見 PROC-020，色相見 PROC-021，三通道 XYZ／YCrCb／YUV 見 PROC-022，Lab／Luv 見 PROC-023 | 色度降採樣的 YUV、Bayer 等轉換碼及深度 | 待盤點 | `imgproc.hpp` 的 `ColorConversionCodes` 逐值對照。 |
| PROC-004 | `GaussianBlur`、`medianBlur`、`Canny` | `vw_process(11–13)`，平滑與邊緣 | 3～99 奇數核；自動 sigma；灰階 Canny 預設 aperture/L1、雙門檻 | 已實作待驗證 | 既有驗收拒絕錯誤核心與門檻順序。補像素、邊界、梯度重載及可調參數。 |
| PROC-005 | `threshold`，固定、`THRESH_OTSU`、`THRESH_TRIANGLE` | 二值化的 `ImageProcessingDocument.Apply`／`vw_threshold_raw`。原生 `vw_process(14,15,24)` 仍可供既有呼叫使用 | 8UC1，固定門檻 0～255；兩種自動法可搭配五種 `THRESH_*` 輸出；二值亮度 1～255，輸出同尺寸 | 已離線驗證 | `RunThresholdAndMorphology` 驗證三種方法各五種像素規則、等於固定門檻的邊界、指定亮度及非法模式。桌面操作 Triangle 反向二值與復原。 |
| PROC-006 | `adaptiveThreshold` | `ImageProcessingDocument.Apply`／`vw_process(16)`，自適應門檻 | 8UC1，Gaussian／平均值 × 二值／反向；區塊 3～99 奇數、C −255～255、亮度 1～255 | 已離線驗證 | 像素自測涵蓋四種組合、方法差異、無效區塊及處理串接。 |
| PROC-007 | `thresholdWithMask`、`THRESH_DRYRUN`、`threshold` 的原生深度及回傳門檻 | C# `NativeVision.ThresholdRaw`／`vw_threshold_raw` | 固定門檻支援 8U、16U、16S、32F、64F 及多通道。Otsu 為 8UC1／16UC1，Triangle 為 8UC1。可選同尺寸 8UC1 遮罩，遮罩外複製來源。輸出實際門檻與同型影像，或只量測數值 | 已離線驗證 | `RawThresholdVerification.Run` 核對已知門檻、像素及深度、遮罩外保留、只量測、全零遮罩、尺寸不合及數值界限。自訂目的矩陣與桌面數值見 PROC-014。 |
| PROC-008 | `morphologyEx` 及 `getStructuringElement` 的七種運算及四種形狀 | `ImageProcessingDocument.Apply`／`vw_process(17–23)`，形態學 | 8U BGR，侵蝕、膨脹、開、閉、梯度、頂帽、黑帽；置中 1～99 奇數邊長、1～20 次、矩形／十字／橢圓／菱形 | 已離線驗證 | 像素自測驗證全部 28 種組合、矩形膨脹兩次、精確面積、尺寸、錯誤結構、復原與來源。桌面驗收逐像素讀回菱形梯度 PNG。 |
| PROC-009 | `morphologyEx`、`erode`／`dilate` 的自訂核心、錨點、邊界、原生深度及 `MORPH_HITMISS` | C# `NativeVision.MorphologyRaw`／`vw_morphology_raw` | 八種運算，8U／16U／16S／32F／64F，結果同尺寸同型。一般核心為 8UC1。Hit-or-miss 以 0／255 灰階搭配 8U／8S／32S 核心。支援四種邊界、常數四分量及 Isolated 旗標 | 已離線驗證 | `RawMorphologyVerification.Run` 逐樣本核對八種操作、中心與自訂錨點、偶數及稀疏核心、重複、四種邊界、五種深度及二值圖樣。核心產生與原生空核心預設見 PROC-016。 |
| PROC-010 | `calcHist`、`calcBackProject`、`compareHist`、`equalizeHist`、`CLAHE` | `ImageHistogram` 已提供 C# 256 分箱、預覽和 CSV；原生功能待接 | 8U 精確整數直方圖；均勻或非均勻 bin、遮罩、多維及原生回投待細分 | 待實作 | `RunProcessing` 只證現有灰階與 RGB 統計，不能覆蓋原生 API。 |
| PROC-011 | `blur`、`boxFilter`、`bilateralFilter`、`filter2D`、`sepFilter2D`、梯度及核產生 | 待接 | 各深度、邊界、原始核、輸出深度及單位待細分 | 待盤點 | `imgproc_filter` 及 `imgproc_feature` 公開宣告。 |
| PROC-012 | `warpAffine`、`warpPerspective`、`remap`、`get*Transform`、`warpPolar`、`pyr*` | AOI 內部有仿射；通用變換待接 | 矩陣、點座標、插值、邊界及 map 型別 | 待盤點 | `imgproc_transform` 公開宣告。 |
| PROC-013 | `line`、`arrowedLine`、`rectangle`、`circle`、`ellipse`、`polylines`、`fillPoly`、`putText` | 原生 AOI 用 `rectangle`；現有 `ImageAnnotationDocument` 走 GDI+ | 既有標註有 Unicode 字型。原生固定小數座標、線段型別及原生字型待接出 | 待盤點 | `imgproc_draw`、`RunAnnotations`。保留既有輸出下新增可驗證的原生用途。 |
| PROC-014 | `thresholdWithMask` 的自訂目的矩陣 | C# `ThresholdRaw(initialDestination: ...)`／`vw_threshold_raw_seeded` | 同尺寸、同型別、同通道順序的初值矩陣。遮罩外沿用初值，輸出是獨立矩陣；未指定初值時沿用來源 | 已離線驗證 | `RawThresholdVerification.VerifySeeded` 核對上下門檻、全零遮罩、只量測、錯誤尺寸型別與色序，並讀回來源及初值。 |
| PROC-015 | `threshold` 回傳值及 `THRESH_DRYRUN` 的桌面操作 | 影像處理的「只量測門檻」與「套用操作」 | 固定、Otsu、Triangle 在相同 8 位元灰階輸入計算數值，只量測保留目前結果、選區、直方圖及復原歷程 | 已離線驗證 | 文件自測核對數值與狀態。桌面由單亮點樣本取得 127、0、2，另存後逐像素核對結果，並驗證自適應門檻按鈕狀態及 Triangle 套用。 |
| PROC-016 | `getStructuringElement` 的矩形尺寸、自訂錨點與 `erode`／`dilate`／`morphologyEx` 的空核心預設 | C# `CreateMorphologyKernel`、`ErodeRaw`、`DilateRaw`、`MorphologyRaw` | 四種 8UC1 結構元素，置中與自訂錨點，含非方形及偶數尺寸。空核心由對應原生運算採用預設 | 已離線驗證 | `RawMorphologyVerification.VerifyKernels` 逐格核對四種形狀，核對兩類入口的空核心錨點差異、重複次數、hit-or-miss 及無效尺寸和錨點。 |
| PROC-017 | OpenCV 5 的 `CV_Bool` 形態學 | C# `FromSamples(ImageDepth.Boolean)`、`MorphologyRaw`、`ErodeRaw`、`DilateRaw` | 0／1 布林樣本。原生侵蝕、膨脹、開、閉保留布林深度。梯度、頂帽、黑帽、hit-or-miss 拒絕布林來源 | 已離線驗證 | `RawMorphologyVerification.VerifyBoolean` 核對四種輸出、直接膨脹與侵蝕、三通道及常數邊界，驗證錯誤模式和非 0／1 輸入拒絕。 |
| PROC-018 | `resize` 的進階桌面入口 | 影像處理「自訂插值縮放」「依比例縮放」／`vw_process(25,26)` | 指定兩軸尺寸或獨立倍率及七種插值。支援正常套用、另存及復原 | 已離線驗證 | `ResizeVerification.VerifyAdvancedDocument` 核對數值、預期像素及失敗保留歷程。桌面實際另存三個 4 × 1 PNG，逐像素證實尺寸、倍率和插值均由對應輸入控制。 |
| PROC-019 | `cvtColor` 的 `COLOR_BGR2BGRA` 至 `COLOR_RGBA2GRAY` | C# `ConvertColor`／`vw_color_layout`。灰階桌面見 PROC-002 | 灰階、BGR、RGB、BGRA、RGBA 互轉，深度 8U／16U／32F。α 依轉換保留、移除或填入不透明值 | 已離線驗證 | `ColorLayoutVerification.Run` 覆蓋 25 種 8U 色序組合、16U α 與 PNG 往返、32F 灰階容差與 α 補值、錯誤型別及色序。 |
| PROC-020 | `cvtColor` 的 BGR565／BGR555 打包與展開（代碼 12～31） | C# `PackColor`、`UnpackColor`／`vw_color_packed` | 8U 灰階、BGR、RGB、BGRA、RGBA 與兩個交錯位元組的打包像素互轉。格式由呼叫端保存 | 已離線驗證 | `PackedColorVerification.Run` 核對固定原始位元、黑白端點、量化、色序、BGR555 單位元 α、無效輸入、來源及展開後的 PNG 往返。 |
| PROC-021 | `cvtColor` 的 HSV／HLS 一般及 `_FULL` 代碼 | C# `ToColorSpace`／`FromColorSpace`、`NativeImage.ColorSpace`／`vw_color_space`，相容 `vw_color_hue` | 8U／32F。BGR、RGB、BGRA、RGBA 與三通道 HSV 或 HLS 互轉，有色彩空間標記。四通道輸出補不透明 α | 已離線驗證 | `HueColorVerification.Run` 驗證 8U 四種色序、兩種色相刻度、32F 容差、旋轉／縮放／門檻／形態學後保留標記、無效輸入及 PNG 往返。 |
| PROC-022 | `cvtColor` 的 CIE XYZ、YCrCb 與三通道 YUV | C# `ToColorSpace`／`FromColorSpace`／`vw_color_space` | 8U／16U／32F，BGR、RGB、BGRA、RGBA 與三通道分量互轉；YCrCb／YUV 的 `AlgorithmHint` | 已離線驗證 | `ComponentColorVerification.Run` 核對兩端色序、色度中點、XYZ 飽和與 32F 範圍、三種 hint、四通道 α、拒絕不合深度及舊 ABI。 |
| PROC-023 | `cvtColor` 的 CIE Lab、Luv，含 `L` 前綴線性 RGB 代碼 | 待接 | 8U／32F，標註 Lab 或 Luv，雙向轉換分別可用 sRGB 或線性 RGB | 待實作 | [同一靜態庫探針](.build/evidence/cie-color/probe.txt) 核對黑白端點、線性與 sRGB 的亮度差、色度及輸出 α。 |
| AOI-001 | `connectedComponentsWithStats`、`threshold`、`absdiff`、`bitwise_and` | `AoiCore`／`vw_aoi_inspect`、`vw_aoi_compare`，AOI 三個分頁 | 8U、8 連通、ROI、像素面積、外接框及質心；比較、亮區、暗區，輸出標記、配方 JSON、CSV | 已離線驗證 | `AoiSelfCheck.Run`。連通標籤、4 連通、ltype 及算法選項另行盤點。 |
| AOI-002 | `phaseCorrelate`、`matchTemplate`、`findTransformECC`、`warpAffine` | AOI 檢查的配準選項 | 平移及小角度，既有正規化相似度及有效邊界；其他 motion、模板度量與遮罩待接 | 已離線驗證 | `AoiSelfCheck.Run`。補模板比對及配準獨立入口。 |
| AOI-003 | `findContours` 含 hierarchy、`findContoursLinkRuns` 含 hierarchy、`contourArea`、`arcLength`、`boundingRect` 的輪廓量測 | 桌面「AOI 輪廓分析」及 C# `ContourAnalysis.Find` | 8UC1 遮罩、CComp／FloodFill 32SC1 標籤、四種簡化、階層、偏移、絕對面積、封閉周長及矩形外框。LinkRuns 按本版 `contours_link.cpp` 回傳平面階層 | 已離線驗證 | `ContourVerification.Run` 與 `verify-processing-ui.ps1 -CheckContours`。PNG 疊圖、CSV 階層、量測及原圖頂點。 |
| AOI-004 | `watershed`、`grabCut`、`distanceTransform`、`floodFill`；其餘分割群組 | 待接 | 遮罩、標籤、種子、模型及連通性待細分 | 待盤點 | `imgproc_segmentation`、`imgproc_misc`。 |
| AOI-005 | `moments`、`HuMoments`、`fitEllipse`／`fitEllipseAMS`／`fitEllipseDirect`、`fitLine` | C# `ContourFeatures`；桌面「AOI 輪廓分析」矩、質心、直線及橢圓擬合 | 2D Int32 輪廓頂點，各軸跨度至 2²⁴、最多 100 萬點。輸出 10 個絕對原始矩、7 個中心矩、7 個正規化矩與 7 個 Hu 矩；六種受支援的直線距離及非負參數；三種橢圓方法。擬合使用 Float32，相對座標結果以 double 加回原圖偏移 | 已離線驗證 | `ContourFeaturesVerification.Run`、`ContourFeatureDrawingVerification.Run` 及 `verify-processing-ui.ps1 -CheckContours`；覆蓋矩的平移、方向及退化、已知旋轉橢圓、離群直線和桌面 PNG／CSV。本版 `fitLine` 拒絕 `DIST_C`。影像矩、浮點輸入及 3D 直線擬合尚未接入。 |
| AOI-006 | `findContours` 與 `findContoursLinkRuns` 不輸出 hierarchy 的重載 | C# `ContourAnalysis.FindWithoutHierarchy`，桌面平面清單及連結列的無階層選項 | 四種點近似、五種擷取模式、四個階層索引固定為 −1。 `RETR_LIST` 走 TRUCO。LinkRuns 支援 8UC1 與 8SC1 | 已離線驗證 | `ContourVerification.VerifyWithoutHierarchy`、`verify-processing-ui.ps1 -CheckContours`。 |
| AOI-007 | 已廢棄的 `ContourApproximationModes::LINK_RUNS` 及實驗性 `CHAIN_CODE` | LinkRuns 使用同原生演算法的公開重載。CHAIN_CODE 待盤點 | CHAIN_CODE 的輸出是 Freeman 鏈碼，原生表示仍屬實驗性 | 待盤點 | `opencv2/imgproc.hpp`。 |
| GEOM-001 | `geometry.hpp`、`geometry/*.hpp` | 既有 `GeometryPane`／`GeoEngine` 支援量測及布林；OpenCV 原生幾何逐項比對中 | C# 規則含點、線、封閉圖形、孔洞與多個分離區域 | 待盤點 | `GeoVerification.Run` 證既有相容行為。拆成 OpenCV 2D／3D 入口列。 |
| GEOM-002 | `approxPolyDP`、`convexHull`、`minAreaRect`、`boxPoints` | C# `ContourGeometry`；桌面「AOI 輪廓分析」可選凸包、封閉簡化或最小旋轉框 | 原圖整數點、開放或封閉近似、凸包雙方向與原索引、旋轉矩形中心與四角、點與直線的退化結果。各軸跨度最多 2²⁴ | 已離線驗證 | `ContourGeometryVerification.Run`、`ContourDerivedGeometryVerification.Run` 與 `verify-processing-ui.ps1 -CheckContours` 驗證幾何、退化疊圖及 CSV。直接浮點頂點入口待接。 |
| CAL-001 | `findChessboardCorners`、`cornerSubPix`、`drawChessboardCorners`、`calibrateCamera`、`projectPoints`、`undistort` | `CalibrationCore`／`vw_calibration_*`，單相機校正 | 8U 棋盤，內角點及格距，標準針孔、雙精度參數、JSON、重投影、去畸變 | 已離線驗證 | `CalibrationSelfCheck.Run` 用 13 張棋盤樣本與 11 張求解。補重載、旗標及其他模型。 |
| CAL-002 | `calibrateCamera*`、`solvePnP*`、`findCirclesGrid`、`fisheye::*`、`stereoCalibrate`、`stereoRectify`、`calibrateHandEye` | 待接 | 立體、廣角模型、對應點、姿態及機器手臂資料待細分 | 待盤點 | `calib.hpp`、`stereo.hpp`。建立合成真值及離線照片試驗。 |
| CAL-003 | 以實際相機取得標靶及物距驗證 | 既有校正分頁可讀相機照片 | 自備相機、固定焦距與實測格距。核對重投影與獨立量測 | 待實機驗證 | 已用 repo 樣本驗證 CAL-001；補實際相機與獨立標定。 |
| OBJ-001 | `QRCodeDetector` 的多碼偵測／解碼及單碼備援 | `QrCore`／`vw_qr_scan`，QR 批次解碼 | PNG／JPEG 到文字、四邊形、未解結果、CSV 及疊圖 | 已離線驗證 | `VerifyQr` 多碼、部分解碼、損壞檔。曲面、重編碼與參數變體另列。 |
| OBJ-002 | `QRCodeEncoder`、`detectAndDecodeCurved`、`BarcodeDetector`、`ArucoDetector`、`CharucoDetector`、`CascadeClassifier`、`HOGDescriptor`、`FaceDetectorYN` | 待接 | 各碼制、模型與標記圖樣、識別輸出待細分 | 待盤點 | `objdetect.hpp` 與子標頭。優先可由合成圖驗證的項目。 |
| MATCH-001 | `Feature2D`、`SIFT`、`ORB`、`AKAZE`、`BFMatcher`、`FlannBasedMatcher`、`cv::flann::Index` 等 | 待接 | 稀疏特徵、二元／浮點描述子、遮罩、KNN、半徑、距離及索引內容待細分 | 待盤點 | `features.hpp`、`flann/*`。用已知位移和仿射合成圖回歸。 |
| VIDEO-001 | `calcOpticalFlowPyrLK`、`calcOpticalFlowFarneback`、`Tracker*`、`BackgroundSubtractor*`、`KalmanFilter` | 待接 | 影格、點、流場、追蹤框及模型狀態 | 待盤點 | `video/tracking.hpp`、`video/background_segm.hpp`。合成影格驗證位移與生命週期。 |
| VIDEO-002 | `VideoCapture`、`VideoWriter`、`videoio_registry` 檔案入口 | 未建置，待接 | 離線影片、影格、FPS、大小、時間戳和後端相容性 | 待實作 | `videoio.hpp`。確認可分發的 Windows 後端、實際讀寫及重啟。 |
| VIDEO-003 | `VideoCapture` 相機、裝置索引與屬性 | 未建置，待接 | MSMF／DirectShow、外接相機、解析度及幀率 | 待實作 | 先接裝置後端，之後以實機記錄支持的設定與拒絕行為。 |
| DNN-001 | `readNet*`、`blobFromImage*`、`Net::forward`、`NMSBoxes*` | 未建置，待接 | CPU ONNX 起步。輸入 layout、深度、維度，輸出 tensor、標籤或框 | 待實作 | 以可分發小模型驗證實際推論及數值，逐項擴充格式與 API。 |
| OPT-001 | OpenCL／CUDA 等加速能力與後端 | 原生 Release CPU，未接加速 | `WITH_OPENCL=OFF`。CUDA 另需工具鏈、相容 contrib 及 GPU | 待盤點 | 檢查配置時的可用選項、可分發依賴、離線驗證及實機各自的門檻。 |
| EXTRA-001 | `highgui`、`photo`、`ptcloud`、`stitching` 其他家族 | 待接，參考模組表 | 視窗、影像修復、點雲、拼接，型別及重載待細分 | 待盤點 | 依公開標頭與 C++ 範例拆成固定編號。 |
| SCOPE-001 | Java、JavaScript、Objective-C、Python 語言繫結 | C# P/Invoke | 重複語言目標，原生算法按各模組對照 | 平台不適用 | 固定交付為 Windows C#，平台專有媒體能力另逐項評估。 |
| SCOPE-002 | `ts`、`world`、內部 `detail`／HAL、相容標頭及已廢棄標記 | 工作台自測及靜態模組 | `calib3d.hpp` 與 `features2d.hpp` 是舊名稱相容標頭。公開 `detail` API 及已廢棄 API 的替代關係逐項核對 | 待盤點 | 依安裝標頭、文件、宣告標記與呼叫者判斷公開性。逐項保留分類依據。 |

## opencv_contrib

上游 [opencv_contrib](https://github.com/opencv/opencv_contrib/tree/b67a855188a3d683813731010f6d39ac614733a4) 的 5.x 來源快照為 `b67a855188a3d683813731010f6d39ac614733a4`。這個提交是本次盤點候選。儲存庫授權為 Apache-2.0。依模組仍須檢查個別第三方程式、模型、字型及資料的授權和可分發性。以固定版本、`OPENCV_EXTRA_MODULES_PATH=<checkout>/modules` 及指定 `BUILD_LIST` 驗證相容性。既有 Release 未指定擴充路徑。

| ID | 候選模組及用途 | 依賴、可納入條件及下一步 | 狀態 |
|---|---|---|---|
| CONTRIB-001 | `cudaarithm,cudabgsegm,cudacodec,cudafeatures2d,cudafilters,cudaimgproc,cudalegacy,cudaobjdetect,cudaoptflow,cudastereo,cudawarping,cudev` | 需要能與 MSVC 搭配的 CUDA 工具鏈及 NVIDIA GPU 驗收，`cudacodec` 另查 Video Codec SDK 和授權。逐項核對 CPU 可用替代入口。 | 待盤點 |
| CONTRIB-002 | `freetype,hdf,ovis,sfm,viz,cannops,fastcv` | 每項核對該提交的 CMake 及 README。分別檢查 FreeType／HarfBuzz、HDF5、OGRE、Eigen／Ceres 等相依、VTK 及廠商 SDK 的 Windows 支援與散布條件。 | 待盤點 |
| CONTRIB-003 | `alphamat,bgsegm,bioinspired,ccalib,cnn_3dobj,cvv,datasets,dnn_objdetect,dnn_superres,dpm,face,fuzzy,gapi,hfs,img_hash,intensity_transform,line_descriptor,ml,optflow,phase_unwrapping,plot,quality,rapid,reg,rgbd,saliency,shape,signal,structured_light,superres,surface_matching,text,tracking,videostab,wechat_qrcode,xfeatures2d,ximgproc,xobjdetect,xphoto,xstereo` | 優先盤點 AOI 所需的 `ximgproc`、`optflow`、`text`、`xfeatures2d`。逐模組固定版本後檢查 CMake 依賴、CPU 離線驗收及第三方授權。 | 待盤點 |
| CONTRIB-004 | `julia,matlab` | 附加語言繫結。需要對應執行環境，算法按原生模組盤點。 | 平台不適用 |

## 驗收口徑

只對已逐項核對的參數及入口標為「已離線驗證」。建置、原生像素、實際 WinForms 操作和硬體驗收各有獨立證據。各批報告與重跑命令見 [PROGRESS.md](PROGRESS.md)。矩陣仍有家族待拆解，現階段的列數只能表示已列項目的狀態，不能推算整個版本的 API 覆蓋率。
