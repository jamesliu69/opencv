[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ZipPath,
    [string]$EvidenceRoot = (Join-Path $PSScriptRoot '.build/evidence'),
    [string]$VerificationReport,
    [switch]$CheckOpenCvEncoding
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing.Common
Add-Type @'
using System.Text;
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
    public static void Select(nint combo, string text) {
        if (SendMessageTimeout(combo, 0x0158, -1, text, 2, 2000, out nint index) == 0 || index < 0)
            throw new System.InvalidOperationException(text);
        if (SendNumber(combo, 0x014E, index, 0, 2, 2000, out nint selected) == 0 || selected != index)
            throw new System.InvalidOperationException(text);
        Post(GetParent(combo), 0x0111, (GetDlgCtrlID(combo) & 0xffff) | (1 << 16), combo);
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
}
'@

# 輪詢條件直到表單完成非同步處理，逾時時保留實際輸出供查核。
function Wait-For([string]$Description, [scriptblock]$Probe) {
    $limit = [Diagnostics.Stopwatch]::StartNew()
    do {
        $value = & $Probe
        if ($value) { return $value }
        Start-Sleep -Milliseconds 80
    } while ($limit.Elapsed.TotalSeconds -lt 10)
    throw "等待逾時：$Description"
}

# 從指定視窗找具名控制項，以類型排除同名標籤。
function Find-Control($Root, $Name, $Type) {
    $conditions = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, $Type))
    $Root.FindFirst([Windows.Automation.TreeScope]::Descendants, $conditions)
}

# 在原生 ComboBox 依文字選取項目並送出 CBN_SELCHANGE，確認表單收到選取值。
function Select-Option($Name, $Option) {
    $combo = Wait-For $Name { Find-Control $window $Name ([Windows.Automation.ControlType]::ComboBox) }
    if ($combo.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq $Option) { return }
    [WorkbenchUiMessages]::Select($combo.Current.NativeWindowHandle, $Option)
    $null = Wait-For "選取 $Option" {
        $combo.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq $Option
    }
}

# 排入按鈕點擊，避免同步自動化呼叫被應用程式的模態對話框阻塞。
function Start-Click($Name, $Root = $window) {
    $button = Wait-For $Name {
        $element = Find-Control $Root $Name ([Windows.Automation.ControlType]::Button)
        if ($element -and $element.Current.IsEnabled) { $element }
    }
    [WorkbenchUiMessages]::Invoke($button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern))
}

# 透過「OpenCV 編碼另存」選路徑與參數，並核對取消時未建立檔案。
function Export-WithOpenCv($Path, [int]$Level, [switch]$Jpeg, [switch]$Cancel) {
    $button = Wait-For 'OpenCV 編碼另存' {
        $element = Find-Control $window 'OpenCV 編碼另存' ([Windows.Automation.ControlType]::Button)
        if ($element -and $element.Current.IsEnabled) { $element }
    }
    [WorkbenchUiMessages]::PressSpace($button.Current.NativeWindowHandle)
    Submit-FileDialog $Path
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
    (Start-Click '編碼並儲存' $options).GetAwaiter().GetResult()
    $null = Wait-For "編碼輸出 $Path" { Test-Path -LiteralPath $Path }
}

# 操作同一處理序的檔案對話框，以 Win32 控制項 ID 辨識確定與檔名欄。
function Submit-FileDialog($Path) {
    $handle = Wait-For "開啟 $Path 的檔案對話框" { [WorkbenchUiMessages]::Dialog($process.Id).ToInt64() }
    try {
        Write-Verbose "提交 $Path"
        $null = Wait-For '檔案名稱與確定按鈕' { [WorkbenchUiMessages]::Submit($handle, $Path) }
        $null = Wait-For '檔案對話框關閉' { [WorkbenchUiMessages]::Dialog($process.Id) -eq [IntPtr]::Zero }
    } catch {
        throw "$_ $Path [$([WorkbenchUiMessages]::Describe($handle))]"
    }
}

$zip = (Resolve-Path -LiteralPath $ZipPath).Path
if (-not $VerificationReport) { $VerificationReport = Join-Path (Split-Path -Parent $zip) 'verification.txt' }
$coords = (Select-String -LiteralPath $VerificationReport -Pattern '^TAB-POINTS (.*)$').Matches[0].Groups[1].Value.Split(' ')[3].Split(',')
$evidence = Join-Path ([IO.Path]::GetFullPath($EvidenceRoot)) ('processing-ui-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$unpacked = Join-Path $evidence 'unpacked'
Expand-Archive -LiteralPath $zip -DestinationPath $unpacked
$fixture = Join-Path $evidence '檢查來源.png'
$output = Join-Path $evidence '形態學梯度結果.png'
$nativePng = Join-Path $evidence 'OpenCV 梯度.png'
$nativeJpeg = Join-Path $evidence 'OpenCV 梯度.jpg'

$source = [Drawing.Bitmap]::new(9, 9, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
try {
    $graphics = [Drawing.Graphics]::FromImage($source)
    try { $graphics.Clear([Drawing.Color]::Black) } finally { $graphics.Dispose() }
    $source.SetPixel(4, 4, [Drawing.Color]::White)
    $source.Save($fixture, [Drawing.Imaging.ImageFormat]::Png)
} finally { $source.Dispose() }
$hash = (Get-FileHash -LiteralPath $fixture).Hash

$exe = Join-Path $unpacked 'OpenCV-Vision-Workbench-CSharp.exe'
$process = Start-Process -FilePath $exe -WindowStyle Normal -PassThru
try {
    $desktop = [Windows.Automation.AutomationElement]::RootElement
    $pidCondition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $windowCondition = [Windows.Automation.AndCondition]::new($pidCondition,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'OpenCV 影像工作台（C#）'))
    $window = Wait-For '工作台正常啟動' { $desktop.FindFirst([Windows.Automation.TreeScope]::Children, $windowCondition) }
    $tab = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Tab))
    # 使用成品自測擷取的 WinForms 分頁標頭座標，避開原生 UIA 分頁代理的索引錯位。
    $position = ([int]$coords[1] -shl 16) -bor [int]$coords[0]
    [WorkbenchUiMessages]::Post($tab.Current.NativeWindowHandle, 0x0201, 1, $position)
    [WorkbenchUiMessages]::Post($tab.Current.NativeWindowHandle, 0x0202, 0, $position)
    $click = Start-Click '開啟影像'
    Submit-FileDialog $fixture
    $click.GetAwaiter().GetResult()
    Select-Option '處理分類' '二值化'
    Select-Option '處理操作' 'Triangle 自動門檻'
    Select-Option '門檻模式' '反向二值'
    (Start-Click '套用操作').GetAwaiter().GetResult()
    $null = Wait-For 'Triangle 預覽' {
        Find-Control $window '已套用「Triangle 自動門檻」。' ([Windows.Automation.ControlType]::Text)
    }
    (Start-Click '復原上一步').GetAwaiter().GetResult()
    $null = Wait-For '原像素復原' { Find-Control $window '已復原上一步。' ([Windows.Automation.ControlType]::Text) }

    Select-Option '處理分類' '形態學'
    Select-Option '處理操作' '形態學梯度'
    Select-Option '結構元素' '菱形'
    (Start-Click '套用操作').GetAwaiter().GetResult()
    $null = Wait-For '形態學梯度預覽' { Find-Control $window '已套用「形態學梯度」。' ([Windows.Automation.ControlType]::Text) }
    $click = Start-Click '另存結果'
    Submit-FileDialog $output
    $click.GetAwaiter().GetResult()
    $null = Wait-For '另存 PNG 完成' { Test-Path -LiteralPath $output }
    if ($CheckOpenCvEncoding) {
        Export-WithOpenCv -Path $nativePng -Cancel
        Export-WithOpenCv -Path $nativePng -Level 9
        Export-WithOpenCv -Path $nativeJpeg -Level 88 -Jpeg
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

# 以 GDI+ 獨立讀回 PNG 的 81 個像素。
function Confirm-Gradient($Path) {
    $result = [Drawing.Bitmap]::new($Path)
    try {
        if ($result.Width -ne 9 -or $result.Height -ne 9) { throw '匯出 PNG 尺寸錯誤。' }
        for ($y = 0; $y -lt 9; $y++) {
            for ($x = 0; $x -lt 9; $x++) {
                $expected = if ([Math]::Abs($x - 4) + [Math]::Abs($y - 4) -le 1) { [Drawing.Color]::White } else { [Drawing.Color]::Black }
                if ($result.GetPixel($x, $y).ToArgb() -ne $expected.ToArgb()) { throw "匯出像素 ($x, $y) 錯誤。" }
            }
        }
    } finally { $result.Dispose() }
}

Confirm-Gradient $output
if ((Get-FileHash -LiteralPath $fixture).Hash -ne $hash) { throw '來源 PNG 雜湊已改變。' }

$checks = @(
    "ZIP SHA256=$((Get-FileHash -LiteralPath $zip).Hash)"
    "來源 PNG SHA256=$hash"
    "輸出 PNG SHA256=$((Get-FileHash -LiteralPath $output).Hash)"
    'PASS 乾淨解壓、正常啟動、原生開檔、Triangle 反向二值預覽、復原、菱形梯度、原生另存及 9 × 9 PNG 全像素'
)
if ($CheckOpenCvEncoding) {
    Confirm-Gradient $nativePng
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
$checks | Tee-Object -FilePath (Join-Path $evidence 'report.txt')
