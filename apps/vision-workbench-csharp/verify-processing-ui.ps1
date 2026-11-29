[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ZipPath,
    [string]$EvidenceRoot = (Join-Path $PSScriptRoot '.build/evidence'),
    [string]$VerificationReport,
    [switch]$CheckContours,
    [switch]$CheckOpenCvEncoding,
    [switch]$CheckOriginalPng,
    [switch]$CheckBilevelPng,
    [switch]$CheckThresholdMeasure,
    [switch]$CheckResize,
    [switch]$CheckAdvancedResize,
    [switch]$CheckOrientation
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing.Common
if ($CheckOriginalPng) { Add-Type -AssemblyName PresentationCore }
Add-Type @'
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
public static class WorkbenchUiMessages {
    private delegate bool WindowCallback(nint window, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeout(nint window, int message, nint argument, string data, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern nint SendNumber(nint window, int message, nint argument, nint data, uint flags, uint timeout, out nint result);
    // 以帶輸出緩衝區的同步訊息讀取跨處理序控制項文字。
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern nint ReadText(nint window, int message, nint argument, StringBuilder data, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll")] internal static extern bool PostMessage(nint window, int message, nint argument, nint data);
    public static void Post(nint window, int message, nint argument, nint data) {
        if (!PostMessage(window, message, argument, data)) throw new System.ComponentModel.Win32Exception();
    }
    public static void PressSpace(nint window) {
        Post(window, 0x0100, 0x20, 0x00390001);
        Post(window, 0x0101, 0x20, unchecked((int)0xc0390001));
    }
    public static nint Dialog(uint process, string title = null) {
        nint result = 0;
        EnumWindows((window, _) => {
            GetWindowThreadProcessId(window, out uint owner);
            if (owner != process || !IsWindowVisible(window)) return true;
            var name = new StringBuilder(256);
            if (title == null) GetClassName(window, name, name.Capacity);
            else GetWindowText(window, name, name.Capacity);
            if (name.ToString() != (title ?? "#32770")) return true;
            result = window;
            return false;
        }, 0);
        return result;
    }
    public static Task Invoke(object pattern) {
        return Task.Run(() => pattern.GetType().GetMethod("Invoke").Invoke(pattern, null));
    }
    public static bool Submit(nint dialog, string path) {
        nint edit = 0, button = 0;
        EnumChildWindows(dialog, (window, _) => {
            int id = GetDlgCtrlID(window);
            var name = new StringBuilder(32);
            GetClassName(window, name, name.Capacity);
            if (id is 1148 or 1001 && name.ToString() == "Edit") edit = window;
            if (id == 1 && name.ToString() == "Button") button = window;
            return edit == 0 || button == 0;
        }, 0);
        if (edit == 0 || button == 0) return false;
        if (SendMessageTimeout(edit, 0x000C, 0, path, 2, 2000, out _) == 0)
            throw new System.ComponentModel.Win32Exception();
        Post(dialog, 0x0111, 1, button);
        return true;
    }
    // 確認下拉選單的選取值，並等父視窗處理選取通知後才返回。
    public static void Select(nint combo, string text) {
        if (SendMessageTimeout(combo, 0x0158, -1, text, 2, 2000, out nint index) == 0 || index < 0)
            throw new System.InvalidOperationException(text);
        if (SendNumber(combo, 0x014E, index, 0, 2, 2000, out nint selected) == 0 || selected != index)
            throw new System.InvalidOperationException(text);
        if (SendNumber(GetParent(combo), 0x0111, (GetDlgCtrlID(combo) & 0xffff) | (1 << 16), combo, 2, 2000, out _) == 0)
            throw new System.ComponentModel.Win32Exception();
    }
    public static string Describe(nint dialog) {
        var title = new StringBuilder(256);
        GetWindowText(dialog, title, title.Capacity);
        EnumChildWindows(dialog, (window, _) => {
            var name = new StringBuilder(32);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() == "Edit" || name.ToString() == "Button")
                title.Append(' ').Append(name).Append('=').Append(GetDlgCtrlID(window));
            return true;
        }, 0);
        return title.ToString();
    }
    // 列出目標視窗中符合類型且可見的原生控制項，供 UIA 查找失敗時比對。
    public static nint[] VisibleHandles(nint root, string className) {
        var handles = new List<nint>();
        EnumChildWindows(root, (window, _) => {
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (IsWindowVisible(window) && name.ToString().Contains(className, System.StringComparison.OrdinalIgnoreCase))
                handles.Add(window);
            return true;
        }, 0);
        return handles.ToArray();
    }
    // 由控制項的視窗處理程序取得目前文字，避免重用 UIA 的舊狀態。
    public static string ControlText(nint window) {
        var value = new StringBuilder(512);
        return ReadText(window, 0x000D, value.Capacity, value, 2, 500, out _) == 0 ? "" : value.ToString();
    }
    // 讀取原生 TabControl 的選取索引，區分分頁切換與控制項查找失敗。
    public static nint SelectedTab(nint tab) {
        if (SendNumber(tab, 0x130B, 0, 0, 2, 1000, out nint index) == 0)
            return -1;
        return index;
    }
}
'@

# 輪詢條件直到表單完成非同步處理，逾時時保留實際輸出供查核。
function Wait-For([string]$Description, [scriptblock]$Probe) {
    $limit = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($process.HasExited) { throw "工作台在等候 $Description 時結束，退出碼 $($process.ExitCode)。" }
        $value = & $Probe
        if ($value) { return $value }
        Start-Sleep -Milliseconds 80
    } while ($limit.Elapsed.TotalSeconds -lt 10)
    $detail = ''
    if ($window) {
        try {
            $condition = [Windows.Automation.PropertyCondition]::new(
                [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text)
            $labels = foreach ($item in $window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)) { $item.Current.Name }
            $detail = "；可見文字：$($labels -join ' | ')"
        } catch { $detail = "；無法讀取視窗狀態：$($_.Exception.Message)" }
    }
    throw "等待逾時：$Description$detail"
}

# 從指定視窗找具名控制項，以類型排除同名標籤。
function Find-Control($Root, $Name, $Type) {
    $conditions = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, $Type))
    $Root.FindFirst([Windows.Automation.TreeScope]::Descendants, $conditions)
}

# 擬合結果會在輪廓數後附加完成及略過數，等待完整運算狀態而非精確比對舊文字。
function Find-TextPrefix($Root, [string]$Prefix) {
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text)
    foreach ($item in $Root.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)) {
        if ($item.Current.Name.StartsWith($Prefix, [StringComparison]::Ordinal)) { return $item }
    }
}

# 在原生 ComboBox 依文字選取項目並送出 CBN_SELCHANGE，確認表單收到選取值。
function Select-Option($Name, $Option) {
    try {
        $combo = Wait-For "${Name}（$Option）" {
            $element = Find-Control $window $Name ([Windows.Automation.ControlType]::ComboBox)
            if ($element -and $element.Current.IsEnabled) { return $element }
            # UIA 找不到啟用的選單時，以同一視窗的原生控制項查找其可存取名稱。
            foreach ($handle in [WorkbenchUiMessages]::VisibleHandles($mainHandle, 'COMBOBOX')) {
                try {
                    $candidate = [Windows.Automation.AutomationElement]::FromHandle($handle)
                    if ($candidate.Current.IsEnabled -and $candidate.Current.Name -eq $Name) { return $candidate }
                } catch [Windows.Automation.ElementNotAvailableException] {
                    # 選單切換會重建參數控制項，繼續檢查下一個或等候下次輪詢。
                }
            }
        }
    } catch {
        if ($process.HasExited) { throw }
        $dialog = [WorkbenchUiMessages]::Dialog($process.Id)
        $combos = $window.FindAll([Windows.Automation.TreeScope]::Descendants,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ComboBox))
        $visible = foreach ($item in $combos) { $item.Current.Name }
        $native = [WorkbenchUiMessages]::VisibleHandles($mainHandle, 'COMBOBOX').Count
        $selected = [WorkbenchUiMessages]::SelectedTab($tabHandle)
        throw "$($_.Exception.Message) 對話框=$dialog，分頁=$selected，原生下拉選單數=$native，UIA 控制項=$($visible -join ' | ')"
    }
    if ($combo.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq $Option) { return }
    [WorkbenchUiMessages]::Select($combo.Current.NativeWindowHandle, $Option)
    $null = Wait-For "選取 $Option" {
        $combo.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq $Option
    }
}

# 排入按鈕點擊，避免同步自動化呼叫被應用程式的模態對話框阻塞。
function Start-Click($Name, $Root = $window, [switch]$PostSpace) {
    try {
        $button = Wait-For $Name {
            $element = Find-Control $Root $Name ([Windows.Automation.ControlType]::Button)
            if ($element -and $element.Current.IsEnabled) { $element }
        }
    } catch {
        if ($process.HasExited) { throw }
        $element = Find-Control $Root $Name ([Windows.Automation.ControlType]::Button)
        $dialog = [WorkbenchUiMessages]::Dialog($process.Id)
        $status = $Root.FindAll([Windows.Automation.TreeScope]::Descendants,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))
        $labels = foreach ($item in $status) { $item.Current.Name }
        throw "$($_.Exception.Message) 找到按鈕=$($null -ne $element)，啟用=$($element.Current.IsEnabled)，對話框=$dialog，狀態=$($labels -join ' | ')"
    }
    if ($PostSpace) {
        # 模態編碼視窗開啟前先返回，讓 UIA 能操作後續對話框。
        [WorkbenchUiMessages]::PressSpace($button.Current.NativeWindowHandle)
    } else {
        [WorkbenchUiMessages]::Invoke($button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern))
    }
}

# 透過「OpenCV 編碼另存」選路徑與參數，並核對取消時未建立檔案。
function Export-WithOpenCv($Path, [int]$Level, [switch]$Jpeg, [switch]$Cancel) {
    Start-Click 'OpenCV 編碼另存' -PostSpace
    Submit-FileDialog $Path
    Set-EncodingOptions -Path $Path -Level $Level -Jpeg:$Jpeg -Cancel:$Cancel
    if (-not $Cancel) { Wait-ForProcessingText "已儲存 $([IO.Path]::GetFileName($Path))。" }
}

# 選擇獨立來源並操作重新編碼流程，來源頁面可以保留原有的處理結果。
function Export-OriginalPng($Raw, [switch]$Cancel, [switch]$Bilevel) {
    Start-Click '來源另存 PNG' -PostSpace
    Submit-FileDialog $Raw.Input '選擇原始影像'
    Submit-FileDialog $Raw.Output '來源另存 PNG'
    Set-EncodingOptions -Path $Raw.Output -Level 9 -Cancel:$Cancel -Bilevel:$Bilevel
    if (-not $Cancel) { Wait-ForProcessingText "已儲存原始樣本 $([IO.Path]::GetFileName($Raw.Output))。" }
}

# 操作兩個另存入口共用的編碼參數對話框。
function Set-EncodingOptions($Path, [int]$Level, [switch]$Jpeg, [switch]$Cancel, [switch]$Bilevel) {
    $title = if ($Jpeg) { 'OpenCV JPEG 編碼' } else { 'OpenCV PNG 編碼' }
    $handle = Wait-For $title { [WorkbenchUiMessages]::Dialog($process.Id, $title).ToInt64() }
    $options = [Windows.Automation.AutomationElement]::FromHandle($handle)
    if ($Cancel) {
        (Start-Click '取消' $options).GetAwaiter().GetResult()
        $null = Wait-For '取消後編碼對話框關閉' { [WorkbenchUiMessages]::Dialog($process.Id, $title) -eq [IntPtr]::Zero }
        if (Test-Path -LiteralPath $Path) { throw '取消 OpenCV 編碼後出現檔案。' }
        return
    }
    $label = if ($Jpeg) { 'JPEG 品質 0～100' } else { 'PNG 壓縮級別 0～9' }
    $entry = Wait-For $label { Find-Control $options $label ([Windows.Automation.ControlType]::Edit) }
    $entry.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue([string]$Level)
    if ($Jpeg) {
        $toggle = Wait-For '漸進式 JPEG' { Find-Control $options '漸進式 JPEG' ([Windows.Automation.ControlType]::CheckBox) }
        $toggle.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    }
    if ($Bilevel) {
        $toggle = Wait-For '1 位元黑白 PNG' {
            Find-Control $options '1 位元黑白 PNG（來源限 0 或 255 灰階）' ([Windows.Automation.ControlType]::CheckBox)
        }
        $toggle.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    }
    (Start-Click '編碼並儲存' $options).GetAwaiter().GetResult()
    $null = Wait-For "編碼輸出 $Path" { Test-Path -LiteralPath $Path }
}

# 操作同一處理序的檔案對話框，以 Win32 控制項 ID 辨識確定與檔名欄。
function Submit-FileDialog($Path, $Title = [NullString]::Value) {
    $handle = Wait-For "開啟 $Path 的檔案對話框" { [WorkbenchUiMessages]::Dialog($process.Id, $Title).ToInt64() }
    try {
        Write-Verbose "提交 $Path"
        $null = Wait-For '檔案名稱與確定按鈕' { [WorkbenchUiMessages]::Submit($handle, $Path) }
        $null = Wait-For '檔案對話框關閉' { [WorkbenchUiMessages]::Dialog($process.Id, $Title) -eq [IntPtr]::Zero }
    } catch {
        throw "$_ $Path [$([WorkbenchUiMessages]::Describe($handle))]"
    }
}

# 讀取或儲存會在對話框關閉後繼續背景工作，等候表單確認完成再操作。
function Wait-ForProcessingText([string]$Text) {
    try {
        $null = Wait-For $Text {
            if (Find-Control $window $Text ([Windows.Automation.ControlType]::Text)) { return $true }
            foreach ($label in [WorkbenchUiMessages]::VisibleHandles($mainHandle, 'STATIC')) {
                if ([WorkbenchUiMessages]::ControlText($label) -ceq $Text) { return $true }
            }
        }
    } catch {
        $labels = foreach ($label in [WorkbenchUiMessages]::VisibleHandles($mainHandle, 'STATIC')) {
            [WorkbenchUiMessages]::ControlText($label)
        }
        $selected = [WorkbenchUiMessages]::SelectedTab($tabHandle)
        $process.Refresh()
        $lifecycle = if ($process.HasExited) { "已結束，退出碼=$($process.ExitCode)" } else { "執行中，主視窗=$($process.MainWindowHandle)" }
        throw "$($_.Exception.Message) 程序=$lifecycle，分頁=$selected，原生狀態=$($labels -join ' | ')"
    }
}

# 由開檔對話框送入路徑，確認表單已載入目的影像。
function Open-ProcessingImage([string]$Path) {
    $click = Start-Click '開啟影像'
    Submit-FileDialog $Path
    $click.GetAwaiter().GetResult()
    Wait-ForProcessingText "已讀取 $([IO.Path]::GetFileName($Path))；可依序套用操作。"
}

# 由原有另存入口寫出影像，確認背景儲存完成。
function Save-ProcessingImage([string]$Path) {
    $click = Start-Click '另存結果'
    Submit-FileDialog $Path
    $click.GetAwaiter().GetResult()
    Wait-ForProcessingText "已儲存 $([IO.Path]::GetFileName($Path))。"
}

$zip = (Resolve-Path -LiteralPath $ZipPath).Path
if (-not $VerificationReport) { $VerificationReport = Join-Path (Split-Path -Parent $zip) 'verification.txt' }
$tabPoints = (Select-String -LiteralPath $VerificationReport -Pattern '^TAB-POINTS (.*)$').Matches[0].Groups[1].Value.Split(' ')
$coords = $tabPoints[3].Split(',')
$evidence = Join-Path ([IO.Path]::GetFullPath($EvidenceRoot)) ('processing-ui-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$unpacked = Join-Path $evidence 'unpacked'
Expand-Archive -LiteralPath $zip -DestinationPath $unpacked
$fixture = Join-Path $evidence '檢查來源.png'
$output = Join-Path $evidence '形態學梯度結果.png'
$nativePng = Join-Path $evidence 'OpenCV 梯度.png'
$nativeJpeg = Join-Path $evidence 'OpenCV 梯度.jpg'
$afterOriginal = Join-Path $evidence '來源另存後的處理結果.png'
$measuredOutput = Join-Path $evidence '只量測後的處理結果.png'
$resizedOutput = Join-Path $evidence '指定尺寸縮放結果.png'
if ($CheckContours) {
    $contourInput = Join-Path $evidence '輪廓孔洞來源.png'
    $contourPng = Join-Path $evidence '輪廓疊圖.png'
    $contourCsv = Join-Path $evidence '輪廓量測.csv'
    $ring = [Drawing.Bitmap]::new(15, 15)
    $graphics = [Drawing.Graphics]::FromImage($ring)
    try {
        $graphics.Clear([Drawing.Color]::Black)
        $graphics.FillRectangle([Drawing.Brushes]::White, 2, 2, 11, 11)
        $graphics.FillRectangle([Drawing.Brushes]::Black, 5, 5, 5, 5)
        $ring.Save($contourInput, [Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $ring.Dispose()
    }
    $contourHash = (Get-FileHash -LiteralPath $contourInput).Hash
    $concaveInput = Join-Path $evidence '凹輪廓來源.png'
    $concave = [Drawing.Bitmap]::new(15, 15)
    $graphics = [Drawing.Graphics]::FromImage($concave)
    try {
        $graphics.Clear([Drawing.Color]::Black)
        $graphics.FillRectangle([Drawing.Brushes]::White, 2, 2, 11, 11)
        $graphics.FillRectangle([Drawing.Brushes]::Black, 7, 2, 4, 5)
        $concave.Save($concaveInput, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $concave.Dispose() }
    $concaveHash = (Get-FileHash -LiteralPath $concaveInput).Hash
    $geometryExports = @{}
    $fitEllipseInput = Join-Path $evidence '橢圓擬合來源.png'
    $ellipse = [Drawing.Bitmap]::new(61, 61)
    $graphics = [Drawing.Graphics]::FromImage($ellipse)
    try {
        $graphics.Clear([Drawing.Color]::Black)
        $graphics.FillEllipse([Drawing.Brushes]::White, 10, 20, 41, 21)
        $ellipse.Save($fitEllipseInput, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $ellipse.Dispose() }
    $fitEllipseHash = (Get-FileHash -LiteralPath $fitEllipseInput).Hash
    $fitLineInput = Join-Path $evidence '直線擬合來源.png'
    $line = [Drawing.Bitmap]::new(61, 61)
    $graphics = [Drawing.Graphics]::FromImage($line)
    try {
        $graphics.Clear([Drawing.Color]::Black)
        $graphics.FillRectangle([Drawing.Brushes]::White, 8, 30, 45, 1)
        $line.Save($fitLineInput, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $line.Dispose() }
    $fitPointInput = Join-Path $evidence '單點輪廓來源.png'
    $single = [Drawing.Bitmap]::new(61, 61)
    try {
        $graphics = [Drawing.Graphics]::FromImage($single)
        try { $graphics.Clear([Drawing.Color]::Black) } finally { $graphics.Dispose() }
        $single.SetPixel(30, 30, [Drawing.Color]::White)
        $single.Save($fitPointInput, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $single.Dispose() }
    $fitExports = @{}
    $contourOversize = Join-Path $evidence '超寬輪廓來源.png'
    $oversize = [Drawing.Bitmap]::new(16385, 1)
    try { $oversize.Save($contourOversize, [Drawing.Imaging.ImageFormat]::Png) }
    finally { $oversize.Dispose() }
}
if ($CheckBilevelPng) {
    $blackWhite = @{ Input = (Join-Path $evidence '灰階棋盤.png'); Output = (Join-Path $evidence '1 位元棋盤.png') }
    [IO.File]::WriteAllBytes($blackWhite.Input, [Convert]::FromBase64String(
        'iVBORw0KGgoAAAANSUhEUgAAAAkAAAACCAAAAACvPakPAAAAD0lEQVR4nGNg+A+FcMZ/AFS/CPhFlnbXAAAAAElFTkSuQmCC'))
    $blackWhite.Hash = (Get-FileHash -LiteralPath $blackWhite.Input).Hash
}
$rawFixtures = @()
if ($CheckOriginalPng) {
    $rawFixtures = @(
        @{
            Name = '16 位元灰階'; Format = 'Gray16'; Height = 2; Samples = '000001003412FFFF'
            Png = 'iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAAAAAAHTY67AAAAEklEQVR4nGNgYGBgZBAy+f8fAAPxAkafUtRjAAAAAElFTkSuQmCC'
        },
        @{
            Name = '含透明像素'; Format = 'Bgra32'; Height = 1; Samples = '0705030B13110D00'
            Png = 'iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAEUlEQVR4nGNgZmXn5hUUZgAAATIATA2aMLYAAAAASUVORK5CYII='
        }
    )
    foreach ($raw in $rawFixtures) {
        $raw.Input = Join-Path $evidence "$($raw.Name)來源.png"
        $raw.Output = Join-Path $evidence "$($raw.Name)另存.png"
        [IO.File]::WriteAllBytes($raw.Input, [Convert]::FromBase64String($raw.Png))
        $raw.Hash = (Get-FileHash -LiteralPath $raw.Input).Hash
    }
}

$source = [Drawing.Bitmap]::new(9, 9, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
try {
    $graphics = [Drawing.Graphics]::FromImage($source)
    try { $graphics.Clear([Drawing.Color]::Black) } finally { $graphics.Dispose() }
    $source.SetPixel(4, 4, [Drawing.Color]::White)
    $source.Save($fixture, [Drawing.Imaging.ImageFormat]::Png)
} finally { $source.Dispose() }
$hash = (Get-FileHash -LiteralPath $fixture).Hash

if ($CheckAdvancedResize) {
    $stripPath = Join-Path $evidence '灰階縮放來源.png'
    $strip = [Drawing.Bitmap]::new(3, 1, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    try {
        for ($x = 0; $x -lt 3; $x++) {
            $level = 60 * $x
            $strip.SetPixel($x, 0, [Drawing.Color]::FromArgb($level, $level, $level))
        }
        $strip.Save($stripPath, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $strip.Dispose() }
    $stripHash = (Get-FileHash -LiteralPath $stripPath).Hash
    $advancedCases = @(
        @{ Title = '自訂插值縮放'; Method = '線性'; Fields = [ordered]@{ '寬度 px' = '4'; '高度 px' = '1' };
            Path = (Join-Path $evidence '指定尺寸線性.png'); Pixels = @(0, 38, 83, 120) }
        @{ Title = '自訂插值縮放'; Method = '精確最近鄰'; Fields = [ordered]@{ '寬度 px' = '4'; '高度 px' = '1' };
            Path = (Join-Path $evidence '指定尺寸精確最近鄰.png'); Pixels = @(0, 60, 60, 120) }
        @{ Title = '依比例縮放'; Method = '線性'; Fields = [ordered]@{ '水平倍率' = '1.4'; '垂直倍率' = '1' };
            Path = (Join-Path $evidence '指定原始倍率線性.png'); Pixels = @(0, 34, 77, 120) }
    )
}

if ($CheckOrientation) {
    $orientationPath = Join-Path $evidence '旋轉翻轉來源.png'
    $orientationOutput = Join-Path $evidence '旋轉及左右翻轉.png'
    $orientationImage = [Drawing.Bitmap]::new(3, 2, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    try {
        for ($y = 0; $y -lt 2; $y++) {
            for ($x = 0; $x -lt 3; $x++) {
                $level = 20 * (1 + $y * 3 + $x)
                $orientationImage.SetPixel($x, $y, [Drawing.Color]::FromArgb($level, $level, $level))
            }
        }
        $orientationImage.Save($orientationPath, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $orientationImage.Dispose() }
    $orientationHash = (Get-FileHash -LiteralPath $orientationPath).Hash
}

$exe = Join-Path $unpacked 'OpenCV-Vision-Workbench-CSharp.exe'
$process = Start-Process -FilePath $exe -WindowStyle Normal -PassThru
try {
    $desktop = [Windows.Automation.AutomationElement]::RootElement
    $pidCondition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $windowCondition = [Windows.Automation.AndCondition]::new($pidCondition,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'OpenCV 影像工作台（C#）'))
    $window = Wait-For '工作台正常啟動' { $desktop.FindFirst([Windows.Automation.TreeScope]::Children, $windowCondition) }
    # 啟動時保留已按程序核對的原生控制代碼，避免 GUI 回歸的備援查找再依賴 UIA 提供 HWND。
    $mainHandle = [IntPtr]($window.Current.NativeWindowHandle)
    $tab = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Tab))
    $tabHandle = [IntPtr]($tab.Current.NativeWindowHandle)
    # 使用成品自測擷取的 WinForms 分頁標頭座標，避開原生 UIA 分頁代理的索引錯位。
    $position = ([int]$coords[1] -shl 16) -bor [int]$coords[0]
    [WorkbenchUiMessages]::Post($tabHandle, 0x0201, 1, $position)
    [WorkbenchUiMessages]::Post($tabHandle, 0x0202, 0, $position)
    Open-ProcessingImage $fixture
    if ($CheckResize) {
        Select-Option '處理分類' '幾何'
        Select-Option '處理操作' '指定尺寸縮放'
        foreach ($name in @('寬度 px', '高度 px')) {
            $entry = Wait-For $name { Find-Control $window $name ([Windows.Automation.ControlType]::Edit) }
            $entry.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('3')
        }
        (Start-Click '套用操作').GetAwaiter().GetResult()
        Wait-ForProcessingText '已套用「指定尺寸縮放」。'
        Save-ProcessingImage $resizedOutput
        (Start-Click '復原上一步').GetAwaiter().GetResult()
        Wait-ForProcessingText '已復原上一步。'
    }
    Select-Option '處理分類' '二值化'
    if ($CheckThresholdMeasure) {
        foreach ($case in @(@{ Name = '固定門檻'; Value = 127 }, @{ Name = 'Otsu 自動門檻'; Value = 0 },
                @{ Name = 'Triangle 自動門檻'; Value = 2 })) {
            Select-Option '處理操作' $case.Name
            (Start-Click '只量測門檻').GetAwaiter().GetResult()
            Wait-ForProcessingText "「$($case.Name)」實際門檻 $($case.Value)。"
        }
        $undo = Find-Control $window '復原上一步' ([Windows.Automation.ControlType]::Button)
        if ($undo.Current.IsEnabled) { throw '只量測門檻後不應新增可復原步驟。' }
        Select-Option '處理操作' '自適應門檻'
        $measure = Find-Control $window '只量測門檻' ([Windows.Automation.ControlType]::Button)
        if ($measure.Current.IsEnabled) { throw '自適應門檻不應提供全圖單一門檻量測。' }
        Save-ProcessingImage $measuredOutput
    }
    Select-Option '處理操作' 'Triangle 自動門檻'
    Select-Option '門檻模式' '反向二值'
    (Start-Click '套用操作').GetAwaiter().GetResult()
    $null = Wait-For 'Triangle 預覽' {
        $result = Find-Control $window '已套用「Triangle 自動門檻」。 實際門檻 2。' ([Windows.Automation.ControlType]::Text)
        if ($CheckThresholdMeasure -or $result) { $result }
        else { Find-Control $window '已套用「Triangle 自動門檻」。' ([Windows.Automation.ControlType]::Text) }
    }
    (Start-Click '復原上一步').GetAwaiter().GetResult()
    Wait-ForProcessingText '已復原上一步。'

    Select-Option '處理分類' '形態學'
    Select-Option '處理操作' '形態學梯度'
    Select-Option '結構元素' '菱形'
    (Start-Click '套用操作').GetAwaiter().GetResult()
    Wait-ForProcessingText '已套用「形態學梯度」。'
    Save-ProcessingImage $output
    if ($CheckOpenCvEncoding) {
        Export-WithOpenCv -Path $nativePng -Cancel
        Export-WithOpenCv -Path $nativePng -Level 9
        Export-WithOpenCv -Path $nativeJpeg -Level 88 -Jpeg
    }
    if ($CheckOriginalPng) {
        Export-OriginalPng $rawFixtures[0] -Cancel
        foreach ($raw in $rawFixtures) {
            Export-OriginalPng $raw
        }
        Save-ProcessingImage $afterOriginal
    }
    if ($CheckBilevelPng) {
        Export-OriginalPng $blackWhite -Bilevel
    }
    if ($CheckAdvancedResize) {
        Open-ProcessingImage $stripPath
        Select-Option '處理分類' '幾何'
        foreach ($case in $advancedCases) {
            Select-Option '處理操作' $case.Title
            foreach ($field in $case.Fields.GetEnumerator()) {
                $entry = Wait-For $field.Key { Find-Control $window $field.Key ([Windows.Automation.ControlType]::Edit) }
                $entry.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($field.Value)
            }
            Select-Option '縮放插值' $case.Method
            (Start-Click '套用操作').GetAwaiter().GetResult()
            Wait-ForProcessingText "已套用「$($case.Title)」。"
            Save-ProcessingImage $case.Path
            (Start-Click '復原上一步').GetAwaiter().GetResult()
            Wait-ForProcessingText '已復原上一步。'
        }
    }
    if ($CheckOrientation) {
        Open-ProcessingImage $orientationPath
        Select-Option '處理分類' '幾何'
        foreach ($title in @('順時針 90°', '左右翻轉')) {
            Select-Option '處理操作' $title
            (Start-Click '套用操作').GetAwaiter().GetResult()
            Wait-ForProcessingText "已套用「$title」。"
        }
        Save-ProcessingImage $orientationOutput
    }
    if ($CheckContours) {
        $contourTab = $tabPoints[8].Split(',')
        $position = ([int]$contourTab[1] -shl 16) -bor [int]$contourTab[0]
        [WorkbenchUiMessages]::Post($tabHandle, 0x0201, 1, $position)
        [WorkbenchUiMessages]::Post($tabHandle, 0x0202, 0, $position)
        $click = Start-Click '開啟輪廓影像'
        Submit-FileDialog $contourInput
        $click.GetAwaiter().GetResult()
        (Start-Click '擷取輪廓').GetAwaiter().GetResult()
        $null = Wait-For '兩層輪廓' {
            Find-Control $window '2 個輪廓，1 個無父層。' ([Windows.Automation.ControlType]::Text)
        }
        foreach ($export in @{ '匯出輪廓 PNG' = $contourPng; '匯出輪廓 CSV' = $contourCsv }.GetEnumerator()) {
            $click = Start-Click $export.Key
            Submit-FileDialog $export.Value
            $click.GetAwaiter().GetResult()
            $null = Wait-For $export.Key { Test-Path -LiteralPath $export.Value }
        }
        $click = Start-Click '開啟輪廓影像'
        Submit-FileDialog $contourOversize
        $click.GetAwaiter().GetResult()
        $null = Wait-For '拒絕超寬輪廓圖' {
            Find-Control $window '輪廓輸入單邊不可超過 16384，且不可超過 4,000 萬像素。' ([Windows.Automation.ControlType]::Text)
        }
        Select-Option '輪廓階層' '外輪廓'
        (Start-Click '擷取輪廓').GetAwaiter().GetResult()
        $null = Wait-For '只取外輪廓' {
            Find-Control $window '1 個輪廓，1 個無父層。' ([Windows.Automation.ControlType]::Text)
        }
        Select-Option '輪廓階層' '兩層階層'
        (Start-Click '擷取輪廓').GetAwaiter().GetResult()
        $null = Wait-For 'CComp 孔洞的父子階層' {
            Find-Control $window '2 個輪廓，1 個無父層。' ([Windows.Automation.ControlType]::Text)
        }
        Select-Option '輪廓階層' '連結列 LinkRuns'
        (Start-Click '擷取輪廓').GetAwaiter().GetResult()
        $null = Wait-For '連結列原生平面清單' {
            Find-Control $window '2 個輪廓，2 個無父層。' ([Windows.Automation.ControlType]::Text)
        }
        foreach ($choice in @('平面清單（無階層）', '連結列（無階層）')) {
            Select-Option '輪廓階層' $choice
            (Start-Click '擷取輪廓').GetAwaiter().GetResult()
            $null = Wait-For $choice {
                Find-Control $window '2 個輪廓（未計算階層）。' ([Windows.Automation.ControlType]::Text)
            }
        }
        $click = Start-Click '開啟輪廓影像'
        Submit-FileDialog $concaveInput
        $click.GetAwaiter().GetResult()
        Select-Option '輪廓階層' '外輪廓'
        foreach ($geometry in @('凸包', '封閉簡化', '最小旋轉框')) {
            Select-Option '輪廓幾何疊繪' $geometry
            if ($geometry -eq '封閉簡化') {
                $epsilon = Wait-For '封閉簡化 epsilon px' { Find-Control $window '封閉簡化 epsilon px' ([Windows.Automation.ControlType]::Edit) }
                $epsilon.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('20')
            }
            (Start-Click '擷取輪廓').GetAwaiter().GetResult()
            $null = Wait-For "$geometry 輪廓" { Find-Control $window '1 個輪廓，1 個無父層。' ([Windows.Automation.ControlType]::Text) }
            $files = @{ Png = (Join-Path $evidence "$geometry.png"); Csv = (Join-Path $evidence "$geometry.csv") }
            foreach ($export in @{ '匯出輪廓 PNG' = $files.Png; '匯出輪廓 CSV' = $files.Csv }.GetEnumerator()) {
                $click = Start-Click $export.Key
                Submit-FileDialog $export.Value
                $click.GetAwaiter().GetResult()
                $null = Wait-For "$geometry $($export.Key)" { Test-Path -LiteralPath $export.Value }
            }
            $geometryExports[$geometry] = $files
        }
        Select-Option '輪廓幾何疊繪' '只有原始輪廓'
        $click = Start-Click '開啟輪廓影像'
        Submit-FileDialog $fitEllipseInput
        $click.GetAwaiter().GetResult()
        Select-Option '輪廓簡化' '全部邊界點'
        $centroid = Wait-For '顯示輪廓質心' { Find-Control $window '顯示輪廓質心' ([Windows.Automation.ControlType]::CheckBox) }
        $centroid.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        foreach ($fit in @('橢圓（標準）', '橢圓（AMS）', '橢圓（Direct）')) {
            Select-Option '輪廓擬合' $fit
            (Start-Click '擷取輪廓').GetAwaiter().GetResult()
            $null = Wait-For "$fit 擷取完成" { Find-TextPrefix $window '1 個輪廓，1 個無父層。' }
            $files = @{ Png = (Join-Path $evidence "$fit.png"); Csv = (Join-Path $evidence "$fit.csv") }
            foreach ($export in @{ '匯出輪廓 PNG' = $files.Png; '匯出輪廓 CSV' = $files.Csv }.GetEnumerator()) {
                $click = Start-Click $export.Key
                Submit-FileDialog $export.Value
                $click.GetAwaiter().GetResult()
                $null = Wait-For "$fit $($export.Key)" { Test-Path -LiteralPath $export.Value }
            }
            $fitExports[$fit] = $files
        }
        $click = Start-Click '開啟輪廓影像'
        Submit-FileDialog $fitLineInput
        $click.GetAwaiter().GetResult()
        Select-Option '輪廓擬合' '直線擬合'
        Select-Option '直線距離' 'Welsch'
        $lineParameter = Wait-For '直線距離參數' { Find-Control $window '直線距離參數' ([Windows.Automation.ControlType]::Edit) }
        $lineParameter.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('1.4')
        foreach ($field in @(@('直線 r 刻度', '0.2'), @('直線角度刻度', '0.15'))) {
            $entry = Wait-For $field[0] { Find-Control $window $field[0] ([Windows.Automation.ControlType]::Edit) }
            $entry.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($field[1])
        }
        (Start-Click '擷取輪廓').GetAwaiter().GetResult()
        $null = Wait-For '直線擬合完成' { Find-TextPrefix $window '1 個輪廓，1 個無父層。' }
        $lineFiles = @{ Png = (Join-Path $evidence '直線擬合.png'); Csv = (Join-Path $evidence '直線擬合.csv') }
        foreach ($export in @{ '匯出輪廓 PNG' = $lineFiles.Png; '匯出輪廓 CSV' = $lineFiles.Csv }.GetEnumerator()) {
            $click = Start-Click $export.Key
            Submit-FileDialog $export.Value
            $click.GetAwaiter().GetResult()
            $null = Wait-For "直線擬合 $($export.Key)" { Test-Path -LiteralPath $export.Value }
        }
        $fitExports['直線擬合'] = $lineFiles
        $click = Start-Click '開啟輪廓影像'
        Submit-FileDialog $fitPointInput
        $click.GetAwaiter().GetResult()
        Select-Option '輪廓擬合' '橢圓（標準）'
        (Start-Click '擷取輪廓').GetAwaiter().GetResult()
        $null = Wait-For '單點輪廓' { Find-TextPrefix $window '1 個輪廓，1 個無父層。' }
        $pointCsv = Join-Path $evidence '單點輪廓.csv'
        $click = Start-Click '匯出輪廓 CSV'
        Submit-FileDialog $pointCsv
        $click.GetAwaiter().GetResult()
        $null = Wait-For '單點 CSV' { Test-Path -LiteralPath $pointCsv }
    }
} finally {
    if (-not $process.HasExited) {
        $dialog = [WorkbenchUiMessages]::Dialog($process.Id)
        if ($dialog -ne [IntPtr]::Zero) { [WorkbenchUiMessages]::Post($dialog, 0x0010, 0, 0) }
        $process.Refresh()
        [void]$process.CloseMainWindow()
        if (-not $process.WaitForExit(2500)) { Stop-Process -InputObject $process }
    }
}

# 以 GDI+ 讀回 81 個像素，核對原始亮點或菱形梯度。
function Confirm-SpotOrGradient($Path, [switch]$Spot) {
    $radius = if ($Spot) { 0 } else { 1 }
    $result = [Drawing.Bitmap]::new($Path)
    try {
        if ($result.Width -ne 9 -or $result.Height -ne 9) { throw '匯出 PNG 尺寸錯誤。' }
        for ($y = 0; $y -lt 9; $y++) {
            for ($x = 0; $x -lt 9; $x++) {
                $expected = if ([Math]::Abs($x - 4) + [Math]::Abs($y - 4) -le $radius) { [Drawing.Color]::White } else { [Drawing.Color]::Black }
                if ($result.GetPixel($x, $y).ToArgb() -ne $expected.ToArgb()) { throw "匯出像素 ($x, $y) 錯誤。" }
            }
        }
    } finally { $result.Dispose() }
}

Confirm-SpotOrGradient $output
if ((Get-FileHash -LiteralPath $fixture).Hash -ne $hash) { throw '來源 PNG 雜湊已改變。' }

$checks = @(
    "ZIP SHA256=$((Get-FileHash -LiteralPath $zip).Hash)"
    "來源 PNG SHA256=$hash"
    "輸出 PNG SHA256=$((Get-FileHash -LiteralPath $output).Hash)"
    'PASS 乾淨解壓、正常啟動、原生開檔、Triangle 反向二值預覽、復原、菱形梯度、原生另存及 9 × 9 PNG 全像素'
)
if ($CheckOpenCvEncoding) {
    Confirm-SpotOrGradient $nativePng
    $pngBytes = [IO.File]::ReadAllBytes($nativePng)
    $idat = [Text.Encoding]::ASCII.GetString($pngBytes).IndexOf('IDAT', [StringComparison]::Ordinal)
    if ($idat -lt 0 -or ($pngBytes[$idat + 5] -shr 6) -ne 3) { throw 'PNG 未帶有高壓縮的 zlib FLEVEL。' }
    $jpeg = [Drawing.Bitmap]::new($nativeJpeg)
    try {
        if ($jpeg.Width -ne 9 -or $jpeg.Height -ne 9 -or $jpeg.GetPixel(4, 4).R -lt 225 -or $jpeg.GetPixel(0, 0).R -gt 30) {
            throw 'OpenCV JPEG 的尺寸或檢查像素超出容差。'
        }
    } finally { $jpeg.Dispose() }
    $bytes = [IO.File]::ReadAllBytes($nativeJpeg)
    $progressive = $false
    $luminanceDc = $null
    for ($i = 0; $i -lt $bytes.Length - 5; $i++) {
        if ($bytes[$i] -ne 0xff) { continue }
        if ($bytes[$i + 1] -eq 0xc2) { $progressive = $true }
        if ($bytes[$i + 1] -eq 0xdb -and $bytes[$i + 4] -eq 0 -and $null -eq $luminanceDc) {
            $luminanceDc = $bytes[$i + 5]
        }
    }
    if (-not $progressive) { throw 'UI 選取的漸進式 JPEG 缺少 SOF2 標記。' }
    # libjpeg-turbo 在品質 88 時會將標準亮度 DC 值 16 量化成 4。
    if ($luminanceDc -ne 4) { throw "JPEG 品質 88 的亮度量化值不符：$luminanceDc" }
    $checks += "OpenCV PNG SHA256=$((Get-FileHash -LiteralPath $nativePng).Hash)"
    $checks += "OpenCV JPEG SHA256=$((Get-FileHash -LiteralPath $nativeJpeg).Hash)"
    $checks += 'PASS OpenCV 編碼另存、取消、PNG 壓縮級別、9 × 9 全像素、JPEG 品質／漸進與讀回'
}
if ($CheckOriginalPng) {
    Confirm-SpotOrGradient $afterOriginal
    foreach ($raw in $rawFixtures) {
        if ((Get-FileHash -LiteralPath $raw.Input).Hash -ne $raw.Hash) { throw "來源檔案已改變：$($raw.Input)" }
        $stream = [IO.File]::OpenRead($raw.Output)
        try {
            # WIC 直接讀回未轉色的 Gray16 或 Bgra32，以獨立驗證原始樣本。
            $frame = [Windows.Media.Imaging.PngBitmapDecoder]::new($stream,
                [Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,
                [Windows.Media.Imaging.BitmapCacheOption]::OnLoad).Frames[0]
            if ($frame.Format.ToString() -ne $raw.Format -or $frame.PixelWidth -ne 2 -or $frame.PixelHeight -ne $raw.Height) {
                throw "原始 PNG 輸出型別或尺寸錯誤：$($raw.Output)"
            }
            $stride = [int]($frame.PixelWidth * $frame.Format.BitsPerPixel / 8)
            $pixels = [byte[]]::new($stride * $frame.PixelHeight)
            $frame.CopyPixels($pixels, $stride, 0)
            if ([Convert]::ToHexString($pixels) -ne $raw.Samples) { throw "原始 PNG 樣本錯誤：$($raw.Output)" }
        } finally { $stream.Dispose() }
        $checks += "$($raw.Format) 來源 SHA256=$($raw.Hash) 輸出 SHA256=$((Get-FileHash -LiteralPath $raw.Output).Hash)"
    }
    $checks += 'PASS 來源另存 PNG、取消、WIC 驗證 16 位元及透明色彩原值，來源檔及目前處理結果保留'
}
if ($CheckBilevelPng) {
    $bytes = [IO.File]::ReadAllBytes($blackWhite.Output)
    if ($bytes[24] -ne 1 -or $bytes[25] -ne 0) { throw 'UI 輸出不是 1 位元灰階 PNG。' }
    $result = [Drawing.Bitmap]::new($blackWhite.Output)
    try {
        if ($result.Width -ne 9 -or $result.Height -ne 2) { throw '1 位元 PNG 尺寸錯誤。' }
        for ($y = 0; $y -lt 2; $y++) {
            for ($x = 0; $x -lt 9; $x++) {
                $expected = if (($x + $y) % 2) { [Drawing.Color]::White } else { [Drawing.Color]::Black }
                if ($result.GetPixel($x, $y).ToArgb() -ne $expected.ToArgb()) { throw "1 位元 PNG 像素 ($x, $y) 錯誤。" }
            }
        }
    } finally { $result.Dispose() }
    if ((Get-FileHash -LiteralPath $blackWhite.Input).Hash -ne $blackWhite.Hash) { throw '黑白來源已改變。' }
    $checks += "Gray1 來源 SHA256=$($blackWhite.Hash) 輸出 SHA256=$((Get-FileHash -LiteralPath $blackWhite.Output).Hash)"
    $checks += 'PASS 桌面勾選 1 位元黑白 PNG，標頭及 GDI+ 獨立讀回 18 個像素'
}
if ($CheckThresholdMeasure) {
    Confirm-SpotOrGradient $measuredOutput -Spot
    $checks += 'PASS 三種全圖門檻只量測的數值、既有復原狀態、81 個原像素，以及 Triangle 套用實際門檻'
}
if ($CheckResize) {
    $resized = [Drawing.Bitmap]::new($resizedOutput)
    try {
        if ($resized.Width -ne 3 -or $resized.Height -ne 3) { throw '桌面縮放後尺寸不符。' }
        for ($y = 0; $y -lt 3; $y++) {
            for ($x = 0; $x -lt 3; $x++) {
                $value = if ($x -eq 1 -and $y -eq 1) { 28 } else { 0 }
                if ($resized.GetPixel($x, $y).ToArgb() -ne [Drawing.Color]::FromArgb($value, $value, $value).ToArgb()) {
                    throw "桌面面積縮放像素 ($x, $y) 不符。"
                }
            }
        }
    } finally { $resized.Dispose() }
    $checks += 'PASS 桌面指定尺寸縮放、面積插值的 3 × 3 全像素及復原'
}
if ($CheckAdvancedResize) {
    foreach ($case in $advancedCases) {
        $result = [Drawing.Bitmap]::new($case.Path)
        try {
            if ($result.Width -ne 4 -or $result.Height -ne 1) { throw '進階縮放後尺寸不符。' }
            for ($x = 0; $x -lt 4; $x++) {
                $value = $case.Pixels[$x]
                if ($result.GetPixel($x, 0).ToArgb() -ne [Drawing.Color]::FromArgb($value, $value, $value).ToArgb()) {
                    throw "進階縮放 $($case.Title)／$($case.Method) 像素 ($x, 0) 不符。"
                }
            }
        } finally { $result.Dispose() }
    }
    if ((Get-FileHash -LiteralPath $stripPath).Hash -ne $stripHash) { throw '進階縮放來源影像已改變。' }
    $checks += 'PASS 桌面指定插值及倍率，三個同尺寸 PNG 各自逐像素正確，來源及復原可用'
}
if ($CheckOrientation) {
    $oriented = [Drawing.Bitmap]::new($orientationOutput)
    try {
        if ($oriented.Width -ne 2 -or $oriented.Height -ne 3) { throw '桌面旋轉後尺寸不符。' }
        $levels = @(20, 80, 40, 100, 60, 120)
        for ($y = 0; $y -lt 3; $y++) {
            for ($x = 0; $x -lt 2; $x++) {
                $value = $levels[2 * $y + $x]
                if ($oriented.GetPixel($x, $y).ToArgb() -ne [Drawing.Color]::FromArgb($value, $value, $value).ToArgb()) {
                    throw "桌面旋轉翻轉像素 ($x, $y) 不符。"
                }
            }
        }
    } finally { $oriented.Dispose() }
    if ((Get-FileHash -LiteralPath $orientationPath).Hash -ne $orientationHash) { throw '旋轉翻轉來源已改變。' }
    $checks += 'PASS 桌面順時針旋轉及左右翻轉，讀回 2 × 3 全像素，來源雜湊相同'
}
if ($CheckContours) {
    $rows = @(Import-Csv -LiteralPath $contourCsv)
    $summaries = @($rows | Where-Object 記錄 -EQ '輪廓')
    $vertices = @($rows | Where-Object 記錄 -EQ '頂點')
    if ($summaries.Count -ne 2 -or $vertices.Count -ne 12 -or
        $summaries[0].父輪廓 -ne '-1' -or $summaries[0].首個子輪廓 -ne '1' -or $summaries[1].父輪廓 -ne '0' -or
        [double]$summaries[0].'面積px²' -ne 100 -or [double]$summaries[0].周長px -ne 40 -or
        [double]$summaries[1].'面積px²' -ne 34) {
        throw '輪廓 CSV 中的階層、面積、周長或頂點數不符。'
    }
    if ((Get-FileHash -LiteralPath $contourInput).Hash -ne $contourHash) { throw '輪廓來源影像已改變。' }
    $overlay = [Drawing.Bitmap]::new($contourPng)
    try {
        if ($overlay.Width -ne 15 -or $overlay.Height -ne 15 -or
            $overlay.GetPixel(2, 2).ToArgb() -ne [Drawing.Color]::Cyan.ToArgb() -or
            $overlay.GetPixel(4, 5).ToArgb() -ne [Drawing.Color]::Orange.ToArgb() -or
            $overlay.GetPixel(7, 7).ToArgb() -ne [Drawing.Color]::Black.ToArgb()) {
            throw '輪廓疊圖的尺寸、外輪廓、子輪廓或孔內像素不符。'
        }
    } finally { $overlay.Dispose() }
    $checks += 'PASS 桌面輪廓階層、外輪廓、LinkRuns、拒絕超寬圖並保留來源、CSV 數值與頂點、原尺寸 PNG 及來源雜湊'
    $originalRows = $null
    foreach ($geometry in @('凸包', '封閉簡化', '最小旋轉框')) {
        $files = $geometryExports[$geometry]
        $data = @(Import-Csv -LiteralPath $files.Csv)
        $raw = @($data | Where-Object 記錄 -EQ '頂點' | ForEach-Object { "$($_.X),$($_.Y)" })
        if ($null -eq $originalRows) { $originalRows = $raw -join ';' }
        elseif (($raw -join ';') -ne $originalRows) { throw "$geometry 改變了原始輪廓頂點。" }
        $derived = @($data | Where-Object 記錄 -EQ '衍生頂點')
        if (@($derived | Where-Object 衍生幾何 -NE $geometry).Count -ne 0) { throw "$geometry 的 CSV 類型不符。" }
        if ($geometry -eq '封閉簡化') {
            if ($derived.Count -ne 1) { throw 'epsilon 20 的封閉簡化應只剩一個頂點。' }
            if ("$($derived[0].衍生X),$($derived[0].衍生Y)" -notin $raw) { throw '封閉簡化頂點不屬於原始輪廓。' }
        } else {
            $actual = @($derived | ForEach-Object { '{0},{1}' -f [double]$_.衍生X, [double]$_.衍生Y } | Sort-Object)
            $expected = @('2,2', '2,12', '12,2', '12,12' | Sort-Object)
            if (($actual -join ';') -ne ($expected -join ';')) { throw "$geometry 頂點不符：$($actual -join ';')。" }
        }
        $image = [Drawing.Bitmap]::new($files.Png)
        try {
            if ($geometry -eq '凸包' -and $image.GetPixel(8, 2).ToArgb() -ne [Drawing.Color]::Lime.ToArgb()) { throw '凸包 PNG 未繪出跨越凹口的綠色線段。' }
            if ($geometry -eq '最小旋轉框' -and $image.GetPixel(8, 2).ToArgb() -ne [Drawing.Color]::Yellow.ToArgb()) { throw '旋轉框 PNG 未繪出跨越凹口的黃色線段。' }
            if ($geometry -eq '封閉簡化') {
                $x = [int][double]$derived[0].衍生X; $y = [int][double]$derived[0].衍生Y
                if ($image.GetPixel($x, $y).ToArgb() -ne [Drawing.Color]::Magenta.ToArgb()) { throw '封閉簡化 PNG 未繪出洋紅頂點。' }
            }
        } finally { $image.Dispose() }
    }
    if ((Get-FileHash -LiteralPath $concaveInput).Hash -ne $concaveHash) { throw '凹輪廓來源影像已改變。' }
    $checks += 'PASS 桌面凸包、封閉簡化及最小旋轉框：核對凹輪廓 CSV、PNG 像素與來源雜湊'
    function Feature-Value($Rows, [string]$Group, [string]$Name) {
        $matching = @($Rows | Where-Object { $_.記錄 -eq '輪廓特徵' -and $_.特徵 -eq $Group -and $_.特徵項目 -eq $Name })
        if ($matching.Count -ne 1) { throw "CSV 缺少或重複 $Group / $Name。" }
        return $matching[0].特徵值
    }
    foreach ($fit in @('橢圓（標準）', '橢圓（AMS）', '橢圓（Direct）')) {
        $files = $fitExports[$fit]
        $data = @(Import-Csv -LiteralPath $files.Csv)
        if ((Feature-Value $data '橢圓擬合' '狀態') -ne '完成') { throw "$fit 未完成。" }
        $method = switch ($fit) { '橢圓（標準）' { '標準' } '橢圓（AMS）' { 'AMS' } '橢圓（Direct）' { 'Direct' } }
        if ((Feature-Value $data '橢圓擬合' '方法') -ne $method) { throw "$fit 的 CSV 未保留擬合方法。" }
        $area = [double](Feature-Value $data '輪廓矩' 'm00')
        $centroidX = [double](Feature-Value $data '質心' '質心X')
        $centroidY = [double](Feature-Value $data '質心' '質心Y')
        $ellipseX = [double](Feature-Value $data '橢圓擬合' '中心X')
        $ellipseY = [double](Feature-Value $data '橢圓擬合' '中心Y')
        $width = [double](Feature-Value $data '橢圓擬合' '寬')
        $height = [double](Feature-Value $data '橢圓擬合' '高')
        if ($area -lt 500 -or $area -gt 700 -or [Math]::Abs($centroidX - 30) -gt 1 -or
            [Math]::Abs($centroidY - 30) -gt 1 -or [Math]::Abs($ellipseX - 30) -gt 1.5 -or
            [Math]::Abs($ellipseY - 30) -gt 1.5 -or [Math]::Abs([Math]::Min($width, $height) - 20) -gt 3 -or
            [Math]::Abs([Math]::Max($width, $height) - 40) -gt 3) { throw "$fit 矩或橢圓數值不符。" }
        $image = [Drawing.Bitmap]::new($files.Png)
        try {
            $ellipsePixels = 0; $centerPixels = 0
            for ($y = 0; $y -lt 61; $y++) { for ($x = 0; $x -lt 61; $x++) {
                $color = $image.GetPixel($x, $y).ToArgb()
                if ($color -eq [Drawing.Color]::DodgerBlue.ToArgb()) { $ellipsePixels++ }
                if ($color -eq [Drawing.Color]::HotPink.ToArgb() -and [Math]::Abs($x - 30) -le 3 -and [Math]::Abs($y - 30) -le 3) { $centerPixels++ }
            } }
            if ($ellipsePixels -lt 15 -or $centerPixels -lt 1) { throw "$fit PNG 缺少橢圓或質心像素。" }
        } finally { $image.Dispose() }
    }
    $data = @(Import-Csv -LiteralPath $fitExports['直線擬合'].Csv)
    if ((Feature-Value $data '直線擬合' '狀態') -ne '完成' -or
        (Feature-Value $data '直線擬合' '距離') -ne 'Welsch' -or
        [Math]::Abs([double](Feature-Value $data '直線擬合' '距離參數') - 1.4) -gt 1e-10 -or
        [Math]::Abs([double](Feature-Value $data '直線擬合' 'r 刻度') - 0.2) -gt 1e-10 -or
        [Math]::Abs([double](Feature-Value $data '直線擬合' '角度刻度') - 0.15) -gt 1e-10 -or
        [Math]::Abs([double](Feature-Value $data '直線擬合' '方向X')) -lt 0.99 -or
        [Math]::Abs([double](Feature-Value $data '直線擬合' '方向Y')) -gt 0.01 -or
        [Math]::Abs([double](Feature-Value $data '直線擬合' '通過點Y') - 30) -gt 0.01 -or
        [double](Feature-Value $data '輪廓矩' 'm00') -ne 0) { throw '直線擬合或零面積輪廓矩 CSV 不符。' }
    $image = [Drawing.Bitmap]::new($fitExports['直線擬合'].Png)
    try {
        if ($image.GetPixel(20, 30).ToArgb() -ne [Drawing.Color]::LimeGreen.ToArgb()) { throw '直線擬合 PNG 缺少預期的綠線。' }
    } finally { $image.Dispose() }
    $data = @(Import-Csv -LiteralPath $pointCsv)
    if ((Feature-Value $data '橢圓擬合' '狀態') -ne '點數不足：至少 5 點' -or
        (Feature-Value $data '質心' '質心狀態') -ne '無法計算（m00=0）') { throw '單點輪廓的橢圓及質心狀態不符。' }
    if ((Get-FileHash -LiteralPath $fitEllipseInput).Hash -ne $fitEllipseHash) { throw '橢圓擬合來源已改變。' }
    $checks += 'PASS 桌面輪廓矩及質心、直線、三種橢圓擬合、單點退化、CSV 與 PNG'
}
$checks | Tee-Object -FilePath (Join-Path $evidence 'report.txt')
