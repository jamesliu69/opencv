using System.Drawing.Drawing2D;
using System.Globalization;

namespace VisionPro;

/// <summary>顯示唯讀品質統計，並透過授權回呼交由外部編輯及持久化 SPC 規格。</summary>
internal sealed partial class QualityReportDialog : Form
{
    private readonly QualityStatistics.Report _report;
    private readonly Func<bool> _authorized;
    private readonly Action<string, string, string>? _audit;
    /// <summary>保留目前由呼叫端載入的規格，供規格編輯回呼使用。</summary>
    private IReadOnlyList<QualityStatistics.CapabilitySpecification> _specifications;
    /// <summary>由呼叫端負責顯示編輯器、保存規格並回傳最新值。</summary>
    private readonly Func<IReadOnlyList<QualityStatistics.CapabilitySpecification>,
        IReadOnlyList<QualityStatistics.CapabilitySpecification>?>? _editSpecifications;
    private bool _exporting;
    private bool _revoked;

    /// <summary>建立品質報表，並可選擇傳入目前規格及規格編輯回呼。</summary>
    internal QualityReportDialog(QualityStatistics.Report report, Func<bool> authorized,
        Action<string, string, string>? audit = null,
        IReadOnlyList<QualityStatistics.CapabilitySpecification>? specifications = null,
        Func<IReadOnlyList<QualityStatistics.CapabilitySpecification>,
            IReadOnlyList<QualityStatistics.CapabilitySpecification>?>? editSpecifications = null)
    {
        _report = report ?? throw new ArgumentNullException(nameof(report));
        _authorized = authorized ?? throw new ArgumentNullException(nameof(authorized));
        _audit = audit;
        _specifications = specifications?.ToArray() ?? [];
        _editSpecifications = editSpecifications;
        if (!Authorized()) throw new UnauthorizedAccessException("目前沒有品質報表權限。");
        InitializeComponent();
        _editSpecificationsButton.Enabled = _editSpecifications is not null;
        var t = report.Totals;
        _summary.Text = $"總量 {t.Total:N0}　　OK {t.OK:N0}　　NG {t.NG:N0}　　良率 {Percent(t.Yield)}\r\n" +
            $"錯誤 {t.Error:N0}　　逾時 {t.Timeout:N0}　　未檢測 {t.NotInspected:N0}　　平均週期 {Number(report.CycleTimeMs.Mean)} ms\r\n" +
            $"時區 {report.TimeZoneId}　　未分類 NG 工件 {report.UnclassifiedNgParts:N0}　　無法識別量測 {report.UnidentifiedMeasurements:N0}";
        _dailyGrid.RowCount = report.DailyYield.Count;
        _paretoGrid.RowCount = report.NgPareto.Count;
        _measurementGrid.RowCount = report.Measurements.Count;
        _capabilityGrid.RowCount = report.Capabilities.Count;
        _dailyChart.SetSeries("每日良率 (%)", report.DailyYield.Select(x => x.Date.ToString("MM-dd", CultureInfo.InvariantCulture)),
            report.DailyYield.Select(x => x.Counts.Yield * 100), fixedMinimum: 0, fixedMaximum: 100);
        // 避免單一畫面數百個工具標籤重疊；表格及 CSV 保留全部資料。
        var top = report.NgPareto.Take(15).ToArray();
        _paretoChart.SetSeries($"NG 工具次數（前 {top.Length} / {report.NgPareto.Count} 項；橙線為累積比例）",
            top.Select(x => $"{x.Tool.ToolName} v{x.Tool.Recipe.RecipeVersion}"),
            top.Select(x => (double?)x.NgCount), bars: true, fixedMinimum: 0,
            cumulative: top.Select(x => x.CumulativeFraction));
        CapabilitySelectionChanged(this, EventArgs.Empty);
        DialogSizing.FitToWorkingArea(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!Authorized()) { Revoke(); return; }
        _authorizationTimer.Start();
    }

    private bool Authorized()
    {
        try { return _authorized(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    private void AuthorizationTick(object? sender, EventArgs e)
    {
        if (!Authorized()) Revoke();
    }

    /// <summary>撤銷權限後隱藏報表並停用匯出及規格編輯。</summary>
    private void Revoke()
    {
        _revoked = true;
        _authorizationTimer.Stop();
        _tabs.Visible = false;
        _summary.Text = "品質報表權限已失效。";
        _export.Enabled = false;
        _editSpecificationsButton.Enabled = false;
        if (!_exporting) Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_exporting) e.Cancel = true;
        base.OnFormClosing(e);
    }

    private void CloseClicked(object? sender, EventArgs e) => Close();

    /// <summary>呼叫外部編輯器保存規格，成功後通知主畫面重新分析。</summary>
    private void EditSpecificationsClicked(object? sender, EventArgs e)
    {
        if (_revoked || _editSpecifications is null) return;
        if (!Authorized()) { Revoke(); return; }
        try
        {
            var updated = _editSpecifications(_specifications);
            if (updated is null) return;
            if (!Authorized()) { Revoke(); return; }
            _specifications = updated.ToArray();
            SpecificationsChanged?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_revoked)
                MessageBox.Show(this, ex.Message, "SPC 規格保存失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void ExportClicked(object? sender, EventArgs e)
    {
        if (_exporting || _revoked) return;
        if (!Authorized()) { Revoke(); return; }
        using var picker = new FolderBrowserDialog
        {
            Description = "選擇報表父資料夾，將建立新子資料夾並匯出完整六份 CSV。",
            UseDescriptionForTitle = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        if (!Authorized()) { Revoke(); return; }
        string destination = Path.Combine(picker.SelectedPath,
            $"Quality-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        _exporting = true;
        _export.Enabled = false;
        _close.Enabled = false;
        _status.Text = "正在匯出完整報表…";
        try
        {
            await Task.Run(() => QualityStatistics.ExportCsv(destination, _report));
            _audit?.Invoke("QualityReportExport", destination, "Success");
            if (!_revoked)
                MessageBox.Show(this, $"已匯出 6 份 CSV：\r\n{destination}", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            try { _audit?.Invoke("QualityReportExport", destination, "Failed: " + ex.Message); }
            catch (Exception auditError) when (auditError is not OutOfMemoryException)
            {
                AppLog.For("Alarm", "QualityReport", "AUDIT_FAULT").Error(auditError, "品質報表匯出稽核失敗");
            }
            if (!_revoked)
                MessageBox.Show(this, ex.Message, "報表匯出失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _exporting = false;
            if (_revoked || !Authorized()) Revoke();
            else
            {
                _export.Enabled = true;
                _close.Enabled = true;
                _status.Text = "良率 = OK / (OK + NG)";
            }
        }
    }

    private static string Number(double? value) => value?.ToString("G6", CultureInfo.InvariantCulture) ?? "—";
    private static string Percent(double? value) => value?.ToString("P2", CultureInfo.InvariantCulture) ?? "—";

    /// <summary>規格保存完成時通知呼叫端關閉舊報表並重新分析。</summary>
    internal event Action? SpecificationsChanged;

    private void DailyValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _report.DailyYield.Count) return;
        var x = _report.DailyYield[e.RowIndex];
        var c = x.Counts;
        e.Value = e.ColumnIndex switch
        {
            0 => x.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            1 => c.Total, 2 => c.OK, 3 => c.NG, 4 => c.Error, 5 => c.Timeout,
            6 => c.NotInspected, 7 => Percent(c.Yield), 8 => Number(x.CycleTimeMs.Mean), _ => null
        };
    }

    private void ParetoValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _report.NgPareto.Count) return;
        var x = _report.NgPareto[e.RowIndex];
        e.Value = e.ColumnIndex switch
        {
            0 => x.Tool.Recipe.RecipeId, 1 => x.Tool.Recipe.RecipeVersion, 2 => x.Tool.ToolId,
            3 => x.Tool.ToolName, 4 => x.NgCount, 5 => x.DefectCount,
            6 => Percent(x.Fraction), 7 => Percent(x.CumulativeFraction), 8 => x.Tool.Recipe.RecipeHash, _ => null
        };
    }

    private void MeasurementValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _report.Measurements.Count) return;
        var x = _report.Measurements[e.RowIndex];
        var k = x.Key;
        var v = x.Values;
        e.Value = e.ColumnIndex switch
        {
            0 => k.Tool.Recipe.RecipeId, 1 => k.Tool.Recipe.RecipeVersion, 2 => k.Tool.ToolId,
            3 => k.Tool.ToolName, 4 => k.Measurement, 5 => k.Unit, 6 => v.Count,
            7 => Number(v.Mean), 8 => Number(v.Minimum), 9 => Number(v.Maximum), 10 => Number(v.SampleStandardDeviation),
            11 => x.ExpectedParts, 12 => x.InvalidParts, 13 => x.MissingParts, 14 => k.Tool.Recipe.RecipeHash, _ => null
        };
    }

    /// <summary>依選取報表列提供能力指標、不可用原因及未分組數量。</summary>
    private void CapabilityValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _report.Capabilities.Count) return;
        var x = _report.Capabilities[e.RowIndex];
        var k = x.Key;
        e.Value = e.ColumnIndex switch
        {
            0 => k.Tool.Recipe.RecipeId, 1 => k.Tool.Recipe.RecipeVersion, 2 => k.Tool.ToolId,
            3 => k.Tool.ToolName, 4 => k.Measurement, 5 => k.Unit, 6 => Number(x.LowerLimit), 7 => Number(x.UpperLimit),
            8 => x.SampleCount, 9 => x.SubgroupCount, 10 => x.SubgroupSize,
            11 => Number(x.WithinSigma), 12 => Number(x.OverallSigma), 13 => Number(x.Cp), 14 => Number(x.Cpk),
            15 => Number(x.Pp), 16 => Number(x.Ppk), 17 => x.UnavailableReason ?? "可計算",
            18 => x.MeasurementConditions, 19 => k.Tool.Recipe.RecipeHash, 20 => x.UnassignedSubgroupCount, _ => null
        };
    }

    /// <summary>更新選取量測的能力狀態與 X-bar/R 管制圖。</summary>
    private void CapabilitySelectionChanged(object? sender, EventArgs e)
    {
        int index = _capabilityGrid.CurrentCell?.RowIndex ?? -1;
        if (index < 0 || index >= _report.Capabilities.Count)
        {
            _spcTitle.Text = "沒有可用的量測特徵。";
            _xChart.Clear("X-bar 管制圖", "沒有子組資料");
            _rChart.Clear("R 管制圖", "沒有子組資料");
            return;
        }
        var capability = _report.Capabilities[index];
        string name = $"{capability.Key.Tool.ToolName} / {capability.Key.Measurement} ({capability.Key.Unit})";
        _spcTitle.Text = name + " — " + (capability.UnavailableReason ?? "製程能力已計算") +
            $"；未分組量測 {capability.UnassignedSubgroupCount:N0} 筆";
        if (capability.Chart is not { } chart)
        {
            _xChart.Clear("X-bar 管制圖", capability.UnavailableReason ?? "沒有子組資料");
            _rChart.Clear("R 管制圖", capability.UnavailableReason ?? "沒有子組資料");
            return;
        }
        _xChart.SetSeries("X-bar 管制圖", chart.Points.Select(p => p.Id), chart.Points.Select(p => (double?)p.Mean),
            limits: (chart.XBarLower, chart.XBarCenter, chart.XBarUpper));
        _rChart.SetSeries("R 管制圖", chart.Points.Select(p => p.Id), chart.Points.Select(p => (double?)p.Range),
            limits: (chart.RangeLower, chart.RangeCenter, chart.RangeUpper));
    }
}

/// <summary>固定 Designer 控件；僅自繪統計資料，不建立子控件。</summary>
internal sealed class QualityReportChart : Control
{
    private string _title = "", _empty = "沒有可用資料";
    private string[] _labels = [];
    private double?[] _values = [];
    private double[]? _cumulative;
    private bool _bars;
    private double? _minimum, _maximum;
    private (double Lower, double Center, double Upper)? _limits;

    public QualityReportChart()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        ForeColor = Color.FromArgb(33, 48, 62);
    }

    internal void Clear(string title, string reason)
    {
        SetSeries(title, [], []);
        _empty = reason;
        Invalidate();
    }

    internal void SetSeries(string title, IEnumerable<string> labels, IEnumerable<double?> values,
        bool bars = false, double? fixedMinimum = null, double? fixedMaximum = null,
        IEnumerable<double>? cumulative = null, (double Lower, double Center, double Upper)? limits = null)
    {
        _title = title;
        _empty = "沒有可用資料";
        _labels = labels.ToArray();
        _values = values.Select(x => x is double d && double.IsFinite(d) ? x : null).ToArray();
        _bars = bars;
        _minimum = fixedMinimum;
        _maximum = fixedMaximum;
        _cumulative = cumulative?.ToArray();
        _limits = limits;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var text = new SolidBrush(ForeColor);
        using var muted = new SolidBrush(Color.FromArgb(100, 115, 130));
        using var titleFont = new Font(Font, FontStyle.Bold);
        g.DrawString(_title, titleFont, text, 8, 6);
        if (Width < 160 || Height < 110) return;
        var finite = _values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        if (finite.Length == 0)
        {
            g.DrawString(_empty, Font, muted, new RectangleF(12, 38, Width - 24, Height - 50));
            return;
        }
        float left = 65, right = Width - (_cumulative is null ? 14 : 52), top = 34, bottom = Height - 48;
        if (right <= left || bottom <= top) return;
        double low = _minimum ?? finite.Min(), high = _maximum ?? finite.Max();
        if (_limits is { } limits)
        {
            low = Math.Min(low, limits.Lower);
            high = Math.Max(high, limits.Upper);
        }
        if (high <= low)
        {
            double pad = Math.Max(1, Math.Abs(low) * 0.05);
            low -= pad;
            high += pad;
        }
        if (!double.IsFinite(high - low)) return;
        float Y(double value) => bottom - (float)((value - low) / (high - low) * (bottom - top));
        float X(int index) => _bars ? left + (index + 0.5f) / _values.Length * (right - left) :
            _values.Length == 1 ? (left + right) / 2 : left + (float)index / (_values.Length - 1) * (right - left);
        using var grid = new Pen(Color.FromArgb(220, 228, 235));
        using var data = new Pen(Color.FromArgb(25, 107, 163), 2F);
        using var bar = new SolidBrush(Color.FromArgb(63, 132, 183));
        using var point = new SolidBrush(data.Color);
        using var alarm = new Pen(Color.FromArgb(182, 63, 64), 1.5F) { DashStyle = DashStyle.Dash };
        using var center = new Pen(Color.FromArgb(34, 120, 78), 1.5F) { DashStyle = DashStyle.Dot };
        using var orange = new Pen(Color.FromArgb(211, 120, 33), 2F);
        for (int i = 0; i <= 4; i++)
        {
            double value = low + (high - low) * i / 4;
            float y = Y(value);
            g.DrawLine(grid, left, y, right, y);
            g.DrawString(value.ToString("G4", CultureInfo.InvariantCulture), Font, muted, 2, y - Font.Height / 2F);
            if (_cumulative is not null) g.DrawString($"{i * 25}%", Font, muted, right + 2, y - Font.Height / 2F);
        }
        if (_limits is { } c)
        {
            g.DrawLine(alarm, left, Y(c.Lower), right, Y(c.Lower));
            g.DrawLine(alarm, left, Y(c.Upper), right, Y(c.Upper));
            g.DrawLine(center, left, Y(c.Center), right, Y(c.Center));
        }
        PointF? last = null, lastCumulative = null;
        float barWidth = Math.Max(1, (right - left) / _values.Length * 0.6f);
        int stride = Math.Max(1, (int)Math.Ceiling(_values.Length / Math.Max(1F, (right - left) / 90F)));
        using var labelFormat = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        for (int i = 0; i < _values.Length; i++)
        {
            float x = X(i);
            if (_values[i] is double value)
            {
                var current = new PointF(x, Y(value));
                if (_bars)
                    g.FillRectangle(bar, x - barWidth / 2, current.Y, barWidth, Math.Max(0, bottom - current.Y));
                else
                {
                    if (last is PointF previous) g.DrawLine(data, previous, current);
                    bool outOfControl = _limits is { } ctl && (value < ctl.Lower || value > ctl.Upper);
                    g.FillEllipse(outOfControl ? Brushes.Firebrick : point, x - 2.5F, current.Y - 2.5F, 5, 5);
                }
                last = current;
            }
            else last = null; // 無效日不連線成假良率
            if (_cumulative is not null && i < _cumulative.Length)
            {
                var current = new PointF(x, bottom - (float)_cumulative[i] * (bottom - top));
                if (lastCumulative is PointF previous) g.DrawLine(orange, previous, current);
                g.FillEllipse(Brushes.DarkOrange, x - 2, current.Y - 2, 4, 4);
                lastCumulative = current;
            }
            if ((i % stride == 0 || i == _values.Length - 1) && i < _labels.Length)
                g.DrawString(_labels[i], Font, muted, new RectangleF(x - 43, bottom + 4, 86, 23), labelFormat);
        }
        if (_limits is { } legend)
            g.DrawString($"LCL {legend.Lower:G5}  /  CL {legend.Center:G5}  /  UCL {legend.Upper:G5}", Font, muted, 8, Height - 18);
    }
}
