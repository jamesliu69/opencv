# OpenCV 影像工作台 C# 版

Windows x64 離線工作台。桌面介面使用 C# WinForms，影像運算透過 .NET P/Invoke 呼叫 `WorkbenchVision.dll`。這個 DLL 連結由本儲存庫建置的 OpenCV。

## 啟動

完整解壓縮免安裝版，再執行 `OpenCV-Vision-Workbench-CSharp.exe`。保留解壓後的檔案和目錄。

## 操作

| 分頁 | 操作順序 |
|---|---|
| QR 批次解碼 | 選取圖片資料夾並掃描。點選結果查看定位框，再匯出逐碼 CSV。 |
| AOI 影像差異 | 開啟基準圖與同尺寸待測圖。需要局部比對時，在基準圖拖出檢查範圍。設定差異門檻及最小面積後比對，並匯出 PNG 或 CSV。 |
| 單相機校正 | 選取同一相機的棋盤照片並設定內角點與格距。檢查角點後計算，查看重投影誤差與去畸變結果。可載入與儲存 JSON，及匯出去畸變影像。 |
| 影像處理 | 開啟影像並選擇幾何變換、色調、模糊、邊緣、二值化或形態學操作。可連續套用、復原、回到原圖及匯出處理結果和直方圖資料。 |
| 影像標註 | 開啟圖片或建立空白畫布。可畫筆跡、線、箭頭、矩形、橢圓、多邊形和文字，選擇顏色、線寬及填色。匯出標註 PNG。 |
| AOI 檢測量測 | 選擇基準差異、亮區或暗區，設定檢區及允收規則。可匯出缺陷量測、標記圖與兩點標尺，另存 JSON 配方供批次使用。 |
| AOI 批次報表 | 載入配方並選取待測目錄。差異模式再選基準圖。執行後查看逐圖判定與標記圖，匯出彙總、明細和兩種統計圖。 |
| 幾何圖形運算 | 直接畫圖或從影像標註轉入。選擇圖形 A、B 後可量測、尋找交點，或計算封閉區域的交集、聯集及差集。 |
| AOI 輪廓分析 | 開啟 PNG 或 JPEG，設定亮區或暗區的灰階門檻，擷取外輪廓、完整階層或 LinkRuns 輪廓。查閱輪廓面積、周長與父層，並匯出原尺寸 PNG 及輪廓頂點 CSV。 |

小角度配準適用於相近光源與同尺度、具紋理的影像。毫米量測使用已知的像素／毫米比例。校正樣本位於儲存庫的 `samples/data`，使用 `left` 開頭的棋盤照片。實際相機要使用自己的棋盤照片和實測格距。

## 門檻與形態學

在「影像處理」開啟影像。將處理分類切到「二值化」，選擇固定門檻、Otsu 或 Triangle，再選擇二值、反向二值、截斷、低值歸零或高值歸零。二值類模式可設定命中時的亮度。自適應門檻可使用 Gaussian 或平均值，並選擇二值或反向二值。這些門檻操作使用 8 位元灰階計算。

選固定門檻、Otsu 或 Triangle 後，可按「只量測門檻」在狀態欄讀取實際數值。量測後可繼續使用目前像素、直方圖及復原歷程。按「套用操作」會產生結果並顯示門檻。自適應門檻的結果由各區域分別計算。

在「形態學」選擇侵蝕、膨脹、開運算、閉運算、形態學梯度、頂帽或黑帽。依影像選擇矩形、十字、橢圓或菱形結構元素，再設定奇數邊長與次數。「套用操作」以目前結果為輸入。使用「復原上一步」回到上一張結果，或使用「另存結果」匯出。

在「幾何」選擇「指定尺寸縮放」，兩軸都縮小時使用面積插值，其餘使用線性插值。輸入寬高後，可套用、另存或復原。

要指定插值，可選「自訂插值縮放」並輸入寬高。要以原圖比例計算新尺寸，可選「依比例縮放」並輸入水平和垂直倍率。兩個操作都有七種插值可選，倍率 1 表示保留該方向的大小。

「幾何」也提供順時針或逆時針 90°、旋轉 180°、左右及上下翻轉。這些操作可連續套用到目前結果，再另存或逐步復原。

## 設定 PNG 與 JPEG 編碼

在「影像處理」按「OpenCV 編碼另存」，再選擇 PNG 或 JPEG 的檔名。PNG 可設定壓縮級別 0～9。JPEG 可設定品質 0～100 並選用漸進式編碼。按「編碼並儲存」輸出目前的 8 位元彩色結果。按「取消」可回到原畫面。仍可用「另存結果」走原有的快速匯出流程。

要保留來源的 8 或 16 位元樣本及 alpha，在同一頁按「來源另存 PNG」。選擇 PNG 或 JPEG 來源、另一個輸出檔名及 PNG 壓縮級別。此入口保留灰階、色彩與 alpha 像素，依檔案儲存的方向解碼。原檔的 EXIF、ICC 等中繼資料及原始編碼需由來源檔保留。

來源為 8 位元灰階且每個像素都是 0 或 255 時，可勾選「1 位元黑白 PNG」輸出二值檔。其他來源可使用一般 PNG。

## 幾何圖形運算

1. 在工作台最右側開啟「幾何圖形運算」。可直接使用空白畫布，也可開啟 PNG 或 JPEG 底圖。已有直線、箭頭、矩形、橢圓或多邊形標註時，在「影像標註」按「送至幾何運算」。
2. 選擇點、線段、矩形、圓、橢圓或多邊形工具。畫圓時從圓心拖至圓周。矩形和橢圓使用對角點。多邊形逐點新增頂點，再按「完成多邊形」封閉邊界。可在座標欄輸入原圖像素座標來新增或修改圖形。
3. 在圖形清單選取要量測的圖形，可查閱面積、周長、中心或質心。選取圖形 A、B 後可查看中心距離、最短距離、交點和共邊。兩條線段也會顯示它們的較小夾角。
4. A 和 B 都是封閉圖形時，選擇交集、聯集或差集，再按「計算」。要計算 B 減 A，先按「交換 A/B」。結果會保留孔洞與分離區域，可匯出疊圖 PNG 和數值 CSV。輸入已知的 px/mm 並按「換算」，可同時取得毫米及平方毫米。

座標原點在畫布左上角，X 向右、Y 向下。共邊時可檢視重疊邊段與端點。封閉區域重疊或互相包含時，最短距離為零。圓的單圖量測使用解析公式，橢圓周長會顯示誤差上界。圓與橢圓的布林運算，以及涉及橢圓的兩條曲線交點和部分最短距離，使用折線近似。介面顯示輸入邊界的細分偏差。當曲線間隙落在這個範圍內，相切、微小交疊和交點數可能隨細分而變動。

平面拓撲運算採用 [NetTopologySuite](https://www.nuget.org/packages/NetTopologySuite/2.6.0)。套件授權隨免安裝版發行。

## AOI 輪廓分析

在「AOI 輪廓分析」開啟影像。亮區取灰階值大於門檻的像素，暗區取小於或等於門檻的像素。選擇要保留的階層及輪廓點簡化方式，再按「擷取輪廓」。目前編譯的 OpenCV 以平面清單回傳 LinkRuns 輪廓。要查閱孔洞的父輪廓，請選「兩層階層」或「樹狀階層」。

青色標記無父層的輪廓，橘色標記子輪廓。面積是各輪廓點所圍的幾何面積，孔洞輪廓有自己的量測列。CSV 的輪廓及頂點索引從零起算，階層索引 `-1` 表示不存在，座標對應原圖。底圖來源受到輸出覆寫保護。

「輪廓幾何疊繪」可選凸包（綠色）、封閉簡化（洋紅色）或最小旋轉框（黃色）；預設只顯示原始輪廓。封閉簡化使用 epsilon 控制最大誤差，單位為像素，預設 2。改變設定後重新擷取輪廓；表格面積、周長和原始頂點不受衍生幾何影響。CSV 保留原本的輪廓與頂點記錄，另以「衍生頂點」列記錄所選幾何、索引及原圖座標；旋轉框可包含次像素座標。

輪廓表格亦顯示輪廓矩質心和擬合狀態，勾選「顯示輪廓質心」可在疊圖上以粉紅色十字標記。選擇「輪廓擬合」可繪製直線（綠色）或標準、AMS、Direct 三種擬合橢圓（藍色）。直線可選 L1、L2、L12、Fair、Welsch、Huber 距離及非負的距離參數、位置與角度收斂刻度；預設為 L2、0、0.01、0.01。修改設定後重新擷取輪廓。直線至少需要兩個不同點，橢圓至少需要五個不同點；無法擬合的輪廓會在表格及 CSV 標示原因，不影響其他輪廓。零面積輪廓沒有可計算的質心。

輪廓 CSV 的「輪廓特徵」記錄列出三階以內的原始矩、中心矩、正規化矩、七個 Hu 矩、質心以及所選擬合的狀態、方法和參數。C# 可用 `ContourFeatures.Moments`、`FitLine`、`FitEllipse` 取得相同的原生結果；`ContourEllipseMethod` 可選三種橢圓演算法。原始矩以絕對座標表示；擬合採相對座標，再以 double 還原原圖座標。各軸跨度最多 2²⁴，單次最多 100 萬點；OpenCV 擬合本身使用 Float32 精度。本版 OpenCV 的 `fitLine` 不支援 `DIST_C`。

C# 可用 `ContourAnalysis.Find` 傳入單通道 8 位元遮罩。`CComp` 和 `FloodFill` 另支援單通道 32 位元整數標籤。接觸圖幅邊界的標籤可能產生原圖範圍外的點。常規提取可指定原圖座標偏移，超出整數座標或外框範圍時回傳錯誤。LinkRuns 接受單通道 8 位元有號或無號遮罩、`CComp`、`Simple` 和零偏移。輪廓輸入單邊上限為 16,384 像素，總像素上限為 4,000 萬。「平面清單（無階層）」與「連結列（無階層）」會呼叫 OpenCV 對應重載。C# 使用 `ContourAnalysis.FindWithoutHierarchy`，四個階層索引統一為 `-1`。單次最多回傳 10,000 個輪廓與合計 100 萬個頂點。

C# 的 `ContourGeometry` 可接收原圖整數頂點，做開放或封閉折線簡化、求凸包頂點或原始索引、求最小旋轉框及四角。每軸跨度最多 2²⁴，單次最多 100 萬點。近似和旋轉框使用 OpenCV 浮點精度計算，再還原原圖絕對座標。

## 建置與驗收

安裝 .NET 10 SDK 或可建置 .NET 10 的較新版 SDK，以及 Visual Studio C++ 桌面開發工具、CMake 和 Ninja。使用 PowerShell 7，從本目錄執行。

~~~powershell
.\build-windows.ps1
~~~

腳本從此儲存庫建置靜態 OpenCV、橋接 DLL 和自含 .NET 執行階段的 Windows x64 應用。每次會在 `dist` 建立時間戳目錄。封裝前會用成品執行驗收，結果在同目錄的 `verification.txt`。ZIP 只包含發行檔案。

可用 `-OpenCvBuild` 指定先前以相同設定建好的靜態 OpenCV 建置目錄，重用原生函式庫。

在同一個 Windows 使用者工作階段執行桌面驗收。它會短暫顯示解壓後的程式及原生檔案對話框，並在 `.build/evidence` 保留輸入、匯出 PNG 與驗收報告。

~~~powershell
.\verify-processing-ui.ps1 -ZipPath .\dist\<建置時間>\OpenCV-Vision-Workbench-CSharp-Windows-x64.zip -CheckOpenCvEncoding -CheckOriginalPng -CheckBilevelPng -CheckThresholdMeasure -CheckResize -CheckAdvancedResize -CheckOrientation
~~~

儲存庫內的 `OPEN_CV_COVERAGE.md` 記錄來源 API、工作台入口及驗收範圍。

## C# 讀取原始樣本

在工作台程式碼中，當運算需要保留 16 位元值、alpha 或特定色序時，使用 `NativeVision.DecodeRaw`。以 `using` 持有原生影像。用 `Layout` 讀取尺寸、OpenCV 深度代碼、通道及樣本長度，再從 `CopySamples` 取得緊密交錯的原始樣本。

```csharp
using var image = NativeVision.DecodeRaw(File.ReadAllBytes(inputPath), ImageReadMode.Unchanged);
ImageSampleLayout layout = image.Layout;
byte[] samples = image.CopySamples();
byte[] png = NativeVision.EncodePng(image,
    new PngEncodingOptions(Compression: 9, Strategy: PngStrategy.Filtered, Filter: PngFilter.Paeth));
```

Windows x64 的 16 位元樣本以小端序排列。要讀取 RGB 順序，指定 `ImageReadMode.Rgb`。PNG 編碼接受灰階、BGR 及 BGRA，適用於上述範例採用的 `Unchanged` 模式所解出的 8 或 16 位元影像。

`NativeImage.FromSamples`、`Layout` 與 `CopySamples` 可往返此 OpenCV 5 checkout 的全部 15 種像素深度。FP16、BF16、兩種 FP8 與整數都按對應型別的原始位元傳遞。來源緩衝區以 Windows x64 小端序排列，通道逐像素交錯。每項運算接受的深度請見該入口的說明。

`PngEncodingOptions` 的可選數值留空時，使用 OpenCV 的預設。可設定壓縮級別 0～9、五種壓縮策略、五種列濾波和兩種濾波組合，以及 6～1,048,576 位元組的 zlib 緩衝區。可用 `Bilevel: true` 輸出 1 位元黑白 PNG。這些旗標對應成品使用的 libpng 單張編碼器。

## C# 多深度門檻與遮罩

以 `NativeImage.FromSamples` 從 Windows x64 的小端序交錯樣本建立獨立矩陣，或從檔案使用 `DecodeRaw`。固定門檻接受 8U、16U、16S、32F、64F。Otsu 需 8 或 16 位元無號灰階，Triangle 需 8 位元無號灰階。

~~~csharp
using var source = NativeVision.DecodeRaw(File.ReadAllBytes(inputPath), ImageReadMode.Unchanged);
using var mask = NativeVision.DecodeRaw(File.ReadAllBytes(maskPath), ImageReadMode.Grayscale);
var result = NativeVision.ThresholdRaw(source, 0, 65535, ThresholdMode.Binary, ThresholdMethod.Otsu, mask);
using var output = result.Image;
double cutoff = result.Threshold;
~~~

遮罩使用同尺寸 8 位元單通道矩陣。非零位置套用門檻，零值位置保留來源樣本。設定 `dryRun: true` 時只回傳實際門檻，結果的 `Image` 為空值。上述範例的最大值 65,535 適用於 16 位元來源。

提供 `initialDestination` 可以指定遮罩外的初始樣本。它須與來源同尺寸、同型別、同通道順序，並與遮罩一併傳入。回傳影像獨立持有處理後的像素，來源及目的初值可繼續使用。

## C# 自訂形態學

`NativeVision.MorphologyRaw` 接受自訂核心、錨點、重複次數與邊界。結果保留來源的尺寸、通道和深度，支援 8U、16U、16S、32F、64F。一般核心使用 8 位元單通道，非零格代表納入。以下範例向右取三點的最大值，超出來源時使用最靠近的像素。

~~~csharp
using var image = NativeVision.DecodeRaw(File.ReadAllBytes(inputPath), ImageReadMode.Unchanged);
using var kernel = NativeVision.CreateMorphologyKernel(MorphologyShape.Rectangle, new System.Drawing.Size(3, 1));
using var output = NativeVision.MorphologyRaw(image, MorphologyMode.Dilate, kernel,
    anchor: new System.Drawing.Point(0, 0), border: MorphologyBorder.Replicate);
byte[] samples = output.CopySamples();
~~~

錨點省略時置中。邊界可選常數、複製、反射或 Reflect101。常數可傳最多四個分量，依來源的通道順序填寫，未指定時採 OpenCV 的預設值。

核心可用 `CreateMorphologyKernel` 產生矩形、十字、橢圓或菱形，也可用 `NativeImage.FromSamples` 傳入自訂格點。產生核心時只有十字的形狀會隨錨點改變。套用運算時的錨點另由呼叫端指定。

`MorphologyRaw` 省略核心時使用內建 3 × 3 矩形，並套用傳入的錨點。用 `ErodeRaw` 或 `DilateRaw` 直接呼叫原生侵蝕或膨脹時，省略核心會觸發 OpenCV 的置中預設。要使用非中心錨點執行這兩個直接呼叫，請一併傳入核心。

使用 `MorphologyMode.HitMiss` 時，來源須是 8 位元灰階且樣本為 0 或 255。核心可用 8S 或 32S，分別以 1、−1 和 0 指定必須亮、必須暗和忽略的位置。只標記亮點或忽略位置時也可用 8U 核心。

`NativeImage.FromSamples(bytes, width, height, ImageDepth.Boolean, channels)` 可建立 OpenCV 5 的布林矩陣。每個樣本用一個位元組，0 表示假，1 表示真。布林影像可做侵蝕、膨脹、開與閉，回傳的樣本仍為 0 或 1。核心依然使用 8U。處理 0／255 的 hit-or-miss 請使用 `ImageDepth.UInt8`。

## C# 指定插值縮放

`NativeVision.ResizeRaw` 可以傳入 `Size` 或 X／Y 兩個正比例。可選最近鄰、線性、立方、面積、Lanczos4、精確線性、精確最近鄰。結果保留原生深度及通道順序，呼叫端用 `using` 釋放。

~~~csharp
using var image = NativeVision.DecodeRaw(File.ReadAllBytes(inputPath), ImageReadMode.Unchanged);
using var bySize = NativeVision.ResizeRaw(image, new System.Drawing.Size(320, 240), ResizeInterpolation.Area);
using var byRatio = NativeVision.ResizeRaw(image, 0.75, 0.5, ResizeInterpolation.Linear);
~~~

OpenCV 以比例算出整數尺寸，再依插值法決定如何取樣。相同輸出尺寸仍可能得到不同樣本。每邊最多 16,384 像素，總面積最多 4,000 萬像素。最近鄰插值可直接複製像素樣本。其餘插值的合法深度由原生運算決定，例如 32F 的精確線性採 OpenCV 的線性運算。

## C# 原始樣本旋轉與翻轉

`NativeVision.RotateRaw(image, RotateMode.Clockwise90)` 以 OpenCV 將影像順時針旋轉 90°，結果交換寬高。也可指定 `Counterclockwise90` 或 `Rotate180`。`NativeVision.FlipRaw(image, flipCode)` 的零值上下翻轉，正值左右翻轉，負值同時翻轉兩軸。各操作回傳獨立原生矩陣並保留深度和通道順序。90° 旋轉使用 OpenCV 的軸順序轉置，成品已驗證每像素 5 與 40 位元組的原始矩陣。

## C# 灰階、RGB 與透明色序轉換

`NativeVision.ConvertColor` 可將 8U、16U 或 32F 的單通道灰階、BGR、RGB、BGRA 或 RGBA 矩陣轉成指定色序。以 `NativeImage.FromSamples` 建立 RGB／RGBA 時指定 `rgb: true`。解碼或轉換回傳的影像帶有自己的色序標記。

~~~csharp
using var source = NativeVision.DecodeRaw(File.ReadAllBytes(inputPath), ImageReadMode.Unchanged);
using var rgba = NativeVision.ConvertColor(source, ImageColorLayout.Rgba);
using var bgra = NativeVision.ConvertColor(rgba, ImageColorLayout.Bgra);
~~~

OpenCV 依目的通道數保留或移除 alpha。若來源缺少 alpha，8U、16U 與 32F 分別補 255、65535 與 1.0。轉成相同色序時會回傳獨立副本。原始 PNG 編碼接受 8U／16U 灰階、BGR 或 BGRA，可先把 RGB／RGBA 轉成編碼所需的色序。

## C# BGR565 與 BGR555

`PackColor` 將 8U 灰階、BGR、RGB、BGRA 或 RGBA 交給 OpenCV 壓縮通道位元。結果是兩通道 8U 矩陣，在 Windows x64 依低位元組、高位元組排列。格式由呼叫端保存。既有原始打包資料可用 `NativeImage.FromSamples` 建立兩通道矩陣，再指定同一格式展開。

~~~csharp
using var packed = NativeVision.PackColor(bgra8, PackedColorFormat.Bgr555);
byte[] words = packed.CopySamples();
using var preview = NativeVision.UnpackColor(packed, PackedColorFormat.Bgr555, ImageColorLayout.Bgra);
~~~

色彩量化後再展開，會將被截去的低位元補零。BGR565 展開為四通道時補 alpha 255。BGR555 使用最高位元記錄 alpha，四通道來源的非零 alpha 打包為 1，灰階或三通道來源打包為 0。先展開成灰階、BGR 或 BGRA，便可沿用預覽與 PNG 編碼。

## C# HSV 與 HLS

`ToColorSpace` 可將 8U 或 32F 的 BGR、RGB、BGRA、RGBA 轉成三通道 HSV 或 HLS。選擇 `HsvFull` 或 `HlsFull` 可使用 OpenCV 的 8U 全範圍色相 0～255。一般模式的 8U 色相刻度是 0～180，32F 使用 0～360 度，浮點 RGB 分量使用 0～1。8U 轉回彩色可能有量化誤差。

~~~csharp
using var hsv = NativeVision.ToColorSpace(bgr8, ImageColorSpace.Hsv);
byte[] samples = hsv.CopySamples();
using var preview = NativeVision.FromColorSpace(hsv, ImageColorLayout.Bgr);
~~~

原生矩陣記錄 `ColorSpace`，外部交錯樣本以 `FromSamples(..., colorSpace: ImageColorSpace.Hsv)` 指定。來源的 alpha 轉成 HSV 或 HLS 時移除。轉回 BGRA 或 RGBA 時，8U 補 255，32F 補 1.0。工作台預覽與 PNG 編碼可用轉回的 8U BGR 結果。

## C# XYZ、YCrCb 與三通道 YUV

同一對轉換方法接受 `Xyz`、`YCrCb`、`Yuv`，使用 8U、16U 或 32F。YCrCb 的順序是 Y、Cr、Cb，三通道 YUV 的順序是 Y、U、V。8U、16U、32F 的中性色度值分別為 128、32768、0.5。XYZ 依 OpenCV 的線性矩陣轉換，整數通道超過可表示範圍時會飽和，例如 8U 的白色轉成 XYZ 會截去超過 255 的 Z 分量。

~~~csharp
using var yuv = NativeVision.ToColorSpace(bgr16, ImageColorSpace.Yuv, ColorAlgorithmHint.Accurate);
using var converted = NativeVision.FromColorSpace(yuv, ImageColorLayout.Bgra);
~~~

YCrCb 與 YUV 可傳入 `Default`、`Accurate` 或 `Approximate`。目前 Windows x64 靜態建置的已知樣本在三種提示下得到相同結果。XYZ 使用參數指定的正反方向與色序，原生 XYZ 路徑使用同一套矩陣運算。還原到四通道時，8U、16U、32F 分別補 alpha 255、65535、1.0。
