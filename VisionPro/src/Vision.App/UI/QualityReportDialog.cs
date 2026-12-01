using System.Drawing.Drawing2D;
using System.Globalization;

namespace VisionPro
{
    internal sealed partial class QualityReportDialog : Form
    {
        private readonly Action<string, string, string>?      _audit;
        private readonly Func<bool>                           _authorized;
        private readonly Func<bool>?                          _configureAuthorized;
        private readonly CapabilitySpecificationStore?        _recipeSpcStore;
        private readonly SpcSettingsStore?                    _spcStore;
        private          bool                                 _configuring;
        private          bool                                 _exporting;
        private          QualityStatistics.Report             _report;
        private          bool                                 _reportInvalid;
        private          bool                                 _revoked;
        private          QualityStatistics.Histogram?         _selectedHistogram;
        private          QualityStatistics.ProductionPeriod[] _trendRows = [];

        internal QualityReportDialog(QualityStatistics.Report report, Func<bool> authorized, Action<string, string, string>? audit = null, SpcSettingsStore? spcStore = null, Func<bool>? configureAuthorized = null, CapabilitySpecificationStore? recipeSpcStore = null)
        {
            _report              = report     ?? throw new ArgumentNullException(nameof(report));
            _authorized          = authorized ?? throw new ArgumentNullException(nameof(authorized));
            _audit               = audit;
            _spcStore            = spcStore;
            _recipeSpcStore      = recipeSpcStore;
            _configureAuthorized = configureAuthorized;

            if(!Authorized())
            {
                throw new UnauthorizedAccessException("目前沒有品質報表權限。");
            }
            InitializeComponent();
            var t = report.Totals;
            _summary.Text             = $"總量 {t.Total:N0}　　OK {t.OK:N0}　　NG {t.NG:N0}　　良率 {Percent(t.Yield)}\r\n" + $"錯誤 {t.Error:N0}　　逾時 {t.Timeout:N0}　　未檢測 {t.NotInspected:N0}　　平均週期 {Number(report.CycleTimeMs.Mean)} ms\r\n" + $"時區 {report.TimeZoneId}　　未分類 NG 工件 {report.UnclassifiedNgParts:N0}　　無法識別量測 {report.UnidentifiedMeasurements:N0}";
            _dailyGrid.RowCount       = report.DailyYield.Count;
            _paretoGrid.RowCount      = report.NgPareto.Count;
            _measurementGrid.RowCount = report.Measurements.Count;
            _capabilityGrid.RowCount  = report.Capabilities.Count;
            _dailyChart.SetSeries("每日總覽良率（全配方，%）", report.DailyYield.Select(x => x.Date.ToString("MM-dd", CultureInfo.InvariantCulture)), report.DailyYield.Select(x => x.Counts.Yield * 100), fixedMinimum: 0, fixedMaximum: 100);

            // 避免單一畫面數百個工具標籤重疊；表格及 CSV 保留全部資料。
            var top = report.NgPareto.Take(15).ToArray();
            _paretoChart.SetSeries($"NG 工具次數（前 {top.Length} / {report.NgPareto.Count} 項；橙線為累積比例）", top.Select(x => $"{x.Tool.ToolName} v{x.Tool.Recipe.RecipeVersion}"), top.Select(x => (double?)x.NgCount), bars: true, fixedMinimum: 0, cumulative: top.Select(x => x.CumulativeFraction));
            _trendRecipe.Items.AddRange(report.ProductionTrend.Select(x => x.Recipe).Distinct().Select(key => new RecipeChoice(key)).Cast<object>().ToArray());
            _period.Items.AddRange("每小時", "每日", "每週（週一）", "每月");
            _histogramSelector.Items.AddRange(report.Histograms.Select(h => new HistogramChoice(h)).Cast<object>().ToArray());
            _period.SelectedIndex = 1;

            if(_trendRecipe.Items.Count > 0)
            {
                _trendRecipe.SelectedIndex = 0;
            }

            if(_histogramSelector.Items.Count > 0)
            {
                _histogramSelector.SelectedIndex = 0;
            }
            TrendSelectionChanged(this, EventArgs.Empty);
            HistogramSelectionChanged(this, EventArgs.Empty);
            CapabilitySelectionChanged(this, EventArgs.Empty);
            _configureSpc.Visible       = _spcStore is not null;
            _configureRecipeSpc.Visible = _recipeSpcStore is not null;
            DialogSizing.FitToWorkingArea(this);
            UpdateConfigurationButton();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            if(!Authorized())
            {
                Revoke();
                return;
            }
            _authorizationTimer.Start();
        }

        private bool Authorized()
        {
            try
            {
                return _authorized();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private void AuthorizationTick(object? sender, EventArgs e)
        {
            if(!Authorized())
            {
                Revoke();
            }
            else
            {
                UpdateConfigurationButton();
            }
        }

        private void Revoke()
        {
            _revoked = true;
            _authorizationTimer.Stop();
            _tabs.Visible               = false;
            _summary.Text               = "品質報表權限已失效。";
            _export.Enabled             = false;
            _configureSpc.Enabled       = false;
            _configureRecipeSpc.Enabled = false;

            if(!_exporting && !_configuring)
            {
                Close();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_exporting || _configuring)
            {
                e.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        private void CloseClicked(object? sender, EventArgs e) => Close();

        private async void ExportClicked(object? sender, EventArgs e)
        {
            if(_exporting || _configuring || _reportInvalid || _revoked)
            {
                return;
            }

            if(!Authorized())
            {
                Revoke();
                return;
            }
            using var picker = new FolderBrowserDialog { Description = $"選擇報表父資料夾，將建立新子資料夾並匯出完整 {QualityStatistics.CsvFileCount} 份 CSV。", UseDescriptionForTitle = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            if(!Authorized())
            {
                Revoke();
                return;
            }
            string destination = Path.Combine(picker.SelectedPath, $"Quality-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            _exporting                  = true;
            _export.Enabled             = false;
            _configureSpc.Enabled       = false;
            _configureRecipeSpc.Enabled = false;
            _close.Enabled              = false;
            _status.Text                = "正在匯出完整報表…";

            try
            {
                await Task.Run(() => QualityStatistics.ExportCsv(destination, _report));
                _audit?.Invoke("QualityReportExport", destination, "Success");

                if(!_revoked)
                {
                    MessageBox.Show(this, $"已匯出 {QualityStatistics.CsvFileCount} 份 CSV：\r\n{destination}", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                try
                {
                    _audit?.Invoke("QualityReportExport", destination, "Failed: " + ex.Message);
                }
                catch(Exception auditError) when(auditError is not OutOfMemoryException)
                {
                    AppLog.For("Alarm", "QualityReport", "AUDIT_FAULT").Error(auditError, "品質報表匯出稽核失敗");
                }

                if(!_revoked)
                {
                    MessageBox.Show(this, ex.Message, "報表匯出失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                _exporting = false;

                if(_revoked || !Authorized())
                {
                    Revoke();
                }
                else
                {
                    _export.Enabled = true;
                    _close.Enabled  = true;
                    _status.Text    = "良率 = OK / (OK + NG)";
                    UpdateConfigurationButton();
                }
            }
        }

        private static string Number(double?  value) => value?.ToString("G6", CultureInfo.InvariantCulture) ?? "—";
        private static string Percent(double? value) => value?.ToString("P2", CultureInfo.InvariantCulture) ?? "—";

        private void TrendSelectionChanged(object? sender, EventArgs e)
        {
            if(_trendRecipe.SelectedItem is not RecipeChoice recipe || _period.SelectedIndex < 0)
            {
                _trendRows          = [];
                _trendGrid.RowCount = 0;
                _productionChart.Clear("完成產量", "沒有可用的配方紀錄");
                _yieldChart.Clear("良率 (%)", "沒有可用的配方紀錄");
                return;
            }
            var grain = (QualityStatistics.PeriodGranularity)_period.SelectedIndex;
            _trendRows          = _report.ProductionTrend.Where(x => x.Recipe == recipe.Key && x.Granularity == grain).ToArray();
            _trendGrid.RowCount = _trendRows.Length;
            _trendGrid.Invalidate();
            var labels = _trendRows.Select(x => x.Label).ToArray();
            _productionChart.SetSeries("完成產量（OK + NG）", labels, _trendRows.Select(x => (double?)x.Completed), bars: true, fixedMinimum: 0);
            _yieldChart.SetSeries("良率 (%)／僅有紀錄時段", labels, _trendRows.Select(x => x.Counts.Yield * 100), fixedMinimum: 0, fixedMaximum: 100, connectPoints: false);
        }

        private void TrendValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(e.RowIndex < 0 || e.RowIndex >= _trendRows.Length)
            {
                return;
            }
            var x = _trendRows[e.RowIndex];
            var c = x.Counts;

            e.Value = e.ColumnIndex switch
                      {
                          0     => x.Label,
                          1     => x.Completed,
                          2     => c.Total,
                          3     => c.OK,
                          4     => c.NG,
                          5     => c.Error,
                          6     => c.Timeout,
                          7     => c.NotInspected,
                          8     => Percent(c.Yield),
                          var _ => null,
                      };
        }

        private void HistogramSelectionChanged(object? sender, EventArgs e)
        {
            _selectedHistogram = (_histogramSelector.SelectedItem as HistogramChoice)?.Value;
            var h = _selectedHistogram;
            _histogramGrid.RowCount = h?.Bins.Count ?? 0;
            _histogramGrid.Invalidate();

            if(h is null)
            {
                _histogramInfo.Text = "沒有可用的量測樣本。";
                _histogramChart.Clear("Histogram", "沒有可用資料");
                return;
            }
            var k = h.Key;
            var m = k.Measurement;
            string Exact(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "—";
            _histogramInfo.Text = $"Recipe {m.Tool.Recipe.RecipeId:D} v{m.Tool.Recipe.RecipeVersion} / {m.Tool.Recipe.RecipeHash}\r\n" + $"工具 {m.Tool.ToolId:D} / {k.ToolVersion ?? "未記錄"}；{m.Measurement} ({m.Unit})；批號 {k.Lot}\r\n" + $"相機 {k.CameraId ?? "未記錄"}；格式 {k.PixelFormat ?? "未記錄"}；{k.Width}×{k.Height}，stride {k.Stride}；" + $"Nominal {Exact(k.Nominal)} / LSL {Exact(k.LowerLimit)} / USL {Exact(k.UpperLimit)}\r\n" + $"有效 {h.Samples.Count:N0}，無效 {h.InvalidParts:N0}，區間 {h.Bins.Count}。" + (k.MetadataComplete ? "依已記錄條件分組，仍需確認實際量測條件。" : "量測條件 metadata 不完整，僅供描述，不代表同一製程條件。");

            if(h.Bins.Count == 0)
            {
                _histogramChart.Clear("Histogram", "沒有有效樣本");
                return;
            }
            _histogramChart.SetSeries($"Histogram — {m.Measurement} ({m.Unit})", h.Bins.Select(b => $"{b.Lower.ToString("G4", CultureInfo.InvariantCulture)}–{b.Upper.ToString("G4", CultureInfo.InvariantCulture)}"), h.Bins.Select(b => (double?)b.Count), bars: true, fixedMinimum: 0, contiguousBars: true);
        }

        private void HistogramValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(_selectedHistogram is not { } h || e.RowIndex < 0 || e.RowIndex >= h.Bins.Count)
            {
                return;
            }
            var bin = h.Bins[e.RowIndex];

            e.Value = e.ColumnIndex switch
                      {
                          0     => e.RowIndex + 1,
                          1     => bin.Lower.ToString("R", CultureInfo.InvariantCulture),
                          2     => bin.Upper.ToString("R", CultureInfo.InvariantCulture),
                          3     => bin.UpperInclusive ? "是" : "否",
                          4     => bin.Count,
                          var _ => null,
                      };
        }

        private void DailyValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(e.RowIndex < 0 || e.RowIndex >= _report.DailyYield.Count)
            {
                return;
            }
            var x = _report.DailyYield[e.RowIndex];
            var c = x.Counts;

            e.Value = e.ColumnIndex switch
                      {
                          0     => x.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                          1     => c.Total,
                          2     => c.OK,
                          3     => c.NG,
                          4     => c.Error,
                          5     => c.Timeout,
                          6     => c.NotInspected,
                          7     => Percent(c.Yield),
                          8     => Number(x.CycleTimeMs.Mean),
                          var _ => null,
                      };
        }

        private void ParetoValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(e.RowIndex < 0 || e.RowIndex >= _report.NgPareto.Count)
            {
                return;
            }
            var x = _report.NgPareto[e.RowIndex];

            e.Value = e.ColumnIndex switch
                      {
                          0     => x.Tool.Recipe.RecipeId,
                          1     => x.Tool.Recipe.RecipeVersion,
                          2     => x.Tool.ToolId,
                          3     => x.Tool.ToolName,
                          4     => x.NgCount,
                          5     => x.DefectCount,
                          6     => Percent(x.Fraction),
                          7     => Percent(x.CumulativeFraction),
                          8     => x.Tool.Recipe.RecipeHash,
                          var _ => null,
                      };
        }

        private void MeasurementValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(e.RowIndex < 0 || e.RowIndex >= _report.Measurements.Count)
            {
                return;
            }
            var x = _report.Measurements[e.RowIndex];
            var k = x.Key;
            var v = x.Values;

            e.Value = e.ColumnIndex switch
                      {
                          0     => k.Tool.Recipe.RecipeId,
                          1     => k.Tool.Recipe.RecipeVersion,
                          2     => k.Tool.ToolId,
                          3     => k.Tool.ToolName,
                          4     => k.Measurement,
                          5     => k.Unit,
                          6     => v.Count,
                          7     => Number(v.Mean),
                          8     => Number(v.Minimum),
                          9     => Number(v.Maximum),
                          10    => Number(v.SampleStandardDeviation),
                          11    => x.ExpectedParts,
                          12    => x.InvalidParts,
                          13    => x.MissingParts,
                          14    => k.Tool.Recipe.RecipeHash,
                          var _ => null,
                      };
        }

        private void CapabilityValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(e.RowIndex < 0 || e.RowIndex >= _report.Capabilities.Count)
            {
                return;
            }
            var x = _report.Capabilities[e.RowIndex];
            var k = x.Key;

            e.Value = e.ColumnIndex switch
                      {
                          0     => k.Tool.Recipe.RecipeId,
                          1     => k.Tool.Recipe.RecipeVersion,
                          2     => k.Tool.ToolId,
                          3     => k.Tool.ToolName,
                          4     => k.Measurement,
                          5     => k.Unit,
                          6     => Number(x.LowerLimit),
                          7     => Number(x.UpperLimit),
                          8     => x.SampleCount,
                          9     => x.SubgroupCount,
                          10    => x.SubgroupSize,
                          11    => Number(x.WithinSigma),
                          12    => Number(x.OverallSigma),
                          13    => Number(x.Cp),
                          14    => Number(x.Cpk),
                          15    => Number(x.Pp),
                          16    => Number(x.Ppk),
                          17    => x.UnavailableReason ?? "可計算",
                          18    => x.MeasurementConditions,
                          19    => k.Tool.Recipe.RecipeHash,
                          20    => x.UnassignedSubgroupCount,
                          var _ => null,
                      };
        }

        private void CapabilitySelectionChanged(object? sender, EventArgs e)
        {
            UpdateConfigurationButton();
            int index = _capabilityGrid.CurrentCell?.RowIndex ?? -1;

            if(index < 0 || index >= _report.Capabilities.Count)
            {
                _spcTitle.Text = "沒有可用的量測特徵。";
                _xChart.Clear("X-bar 管制圖", "沒有子組資料");
                _rChart.Clear("R 管制圖", "沒有子組資料");
                return;
            }
            var    capability = _report.Capabilities[index];
            string name       = $"{capability.Key.Tool.ToolName} / {capability.Key.Measurement} ({capability.Key.Unit})";
            _spcTitle.Text = name + " — " + (capability.UnavailableReason ?? "製程能力已計算") + $"；未分組量測 {capability.UnassignedSubgroupCount:N0} 筆";

            if(capability.Chart is not { } chart)
            {
                _xChart.Clear("X-bar 管制圖", capability.UnavailableReason ?? "沒有子組資料");
                _rChart.Clear("R 管制圖", capability.UnavailableReason     ?? "沒有子組資料");
                return;
            }
            _xChart.SetSeries("X-bar 管制圖", chart.Points.Select(p => p.Id), chart.Points.Select(p => (double?)p.Mean), limits: (chart.XBarLower, chart.XBarCenter, chart.XBarUpper));
            _rChart.SetSeries("R 管制圖", chart.Points.Select(p => p.Id), chart.Points.Select(p => (double?)p.Range), limits: (chart.RangeLower, chart.RangeCenter, chart.RangeUpper));
        }

        private bool CanConfigure()
        {
            try
            {
                return !_revoked && Authorized() && _configureAuthorized?.Invoke() == true;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private void UpdateConfigurationButton()
        {
            if(_configureSpc is null || _configureRecipeSpc is null || _tabs is null || _capabilityGrid is null)
            {
                return;
            }
            int index = _capabilityGrid.CurrentCell?.RowIndex ?? -1;
            _configureSpc.Enabled       = _spcStore is not null       && !_exporting && !_configuring && !_reportInvalid && _tabs.SelectedTab == _capabilityTab && index                      >= 0 && index < _report.Capabilities.Count && _report.SpcSamples.ContainsKey(_report.Capabilities[index].Key) && CanConfigure();
            _configureRecipeSpc.Enabled = _recipeSpcStore is not null && !_exporting && !_configuring && !_reportInvalid && _tabs.SelectedTab == _capabilityTab && _report.Measurements.Count != 0 && CanConfigure();
        }

        // Explicit RequestId specifications override a Recipe-level specification only for the same complete key.
        // Recompute from the same immutable report samples, without changing the filter or losing other keys.
        private QualityStatistics.Report ReloadSpecifications(QualityStatistics.Report report)
        {
            if(_recipeSpcStore is not null)
            {
                report = QualityStatistics.ApplySpecifications(report, _recipeSpcStore.LoadForRecipes(report.Measurements.Select(x => x.Key.Tool.Recipe.RecipeId).Distinct()));
            }
            return _spcStore?.Apply(report) ?? report;
        }

        private async void ConfigureRecipeSpcClicked(object? sender, EventArgs e)
        {
            if(_recipeSpcStore is null || _exporting || _configuring || _reportInvalid || !CanConfigure())
            {
                return;
            }
            _configuring    = true;
            _export.Enabled = _configureSpc.Enabled = _configureRecipeSpc.Enabled = false;
            bool saved                              = false;

            try
            {
                var keys       = _report.Measurements.Select(x => x.Key).Distinct().ToArray();
                int overridden = keys.Count(key => _spcStore?.Load(key) is not null);

                if(overridden != 0)
                {
                    MessageBox.Show(this, $"目前有 {overridden} 項量測使用明確工件子組規格。仍可編輯全部 Recipe 規格；已設定明確工件子組的量測在本報表優先使用該規格。", Text);
                }
                var       specs  = _recipeSpcStore.LoadForRecipes(keys.Select(x => x.Tool.Recipe.RecipeId).Distinct());
                using var dialog = new CapabilitySpecificationDialog(keys, specs);

                if(dialog.ShowDialog(this) != DialogResult.OK || !CanConfigure())
                {
                    return;
                }
                string target = string.Join(",", keys.Select(x => x.Tool.Recipe.RecipeId.ToString("N")).Distinct());
                _audit?.Invoke("SpecificationsSave", target, "Requested");

                if(!CanConfigure())
                {
                    throw new UnauthorizedAccessException("SPC 規格編輯權限已失效。");
                }
                _recipeSpcStore.Save(dialog.Specifications);
                saved = true;

                try
                {
                    _audit?.Invoke("SpecificationsSave", target, "Success");
                }
                catch(Exception auditError) when(auditError is not OutOfMemoryException)
                {
                    AppLog.For("Alarm", "SPC", "AUDIT_FAULT").Error(auditError, "Recipe SPC 已儲存但稽核失敗");
                }
                var snapshot = _report;
                _report = await Task.Run(() => ReloadSpecifications(snapshot));

                if(_revoked)
                {
                    return;
                }
                _capabilityGrid.Invalidate();
                CapabilitySelectionChanged(this, EventArgs.Empty);
                _status.Text = "Recipe SPC 規格已儲存並重新計算；明確工件子組優先。";
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                if(saved)
                {
                    _reportInvalid           = true;
                    _capabilityGrid.RowCount = 0;
                    _status.Text             = "請重新開啟報表以載入已保存規格。";
                }

                if(!_revoked)
                {
                    MessageBox.Show(this, ex.Message, "Recipe SPC 規格", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                _configuring = false;

                if(_revoked || !Authorized())
                {
                    Revoke();
                }
                else
                {
                    _export.Enabled = !_reportInvalid;
                    UpdateConfigurationButton();
                }
            }
        }

        private void ReportTabChanged(object? sender, EventArgs e) => UpdateConfigurationButton();

        private async void ConfigureSpcClicked(object? sender, EventArgs e)
        {
            int index = _capabilityGrid.CurrentCell?.RowIndex ?? -1;

            if(_spcStore is null || _exporting || _configuring || _reportInvalid || index < 0 || index >= _report.Capabilities.Count || !CanConfigure())
            {
                return;
            }
            var key = _report.Capabilities[index].Key;

            if(!_report.SpcSamples.TryGetValue(key, out var samples))
            {
                return;
            }
            _configuring    = true;
            _export.Enabled = _configureSpc.Enabled = _configureRecipeSpc.Enabled = false;
            bool saved                              = false;

            try
            {
                using var dialog = new SpcSettingsDialog(key, samples, _spcStore, CanConfigure, _audit);
                dialog.ShowDialog(this);
                saved = dialog.Saved;

                if(!saved || _revoked)
                {
                    return;
                }
                _status.Text = "重新計算此篩選範圍的 SPC…";
                var snapshot = _report;
                _report = await Task.Run(() => ReloadSpecifications(snapshot));

                if(_revoked)
                {
                    return;
                }
                _capabilityGrid.Invalidate();
                CapabilitySelectionChanged(this, EventArgs.Empty);
                _status.Text = "SPC 設定已儲存，報表已更新。";
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                if(saved)
                {
                    // 設定已變更但重算失敗，不得繼續顯示或匯出舊能力指標。
                    _reportInvalid           = true;
                    _capabilityGrid.RowCount = 0;
                    _status.Text             = "SPC 設定已儲存，請重新開啟報表。";
                }

                if(!_revoked)
                {
                    MessageBox.Show(this, ex.Message, "SPC 設定", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                _configuring = false;

                if(_revoked || !Authorized())
                {
                    Revoke();
                }
                else
                {
                    _export.Enabled = !_reportInvalid;
                    UpdateConfigurationButton();
                }
            }
        }

        private sealed record RecipeChoice(QualityStatistics.RecipeKey Key)
        {
            public override string ToString() => $"{Key.RecipeId:D} / v{Key.RecipeVersion} / {Key.RecipeHash}";
        }

        private sealed record HistogramChoice(QualityStatistics.Histogram Value)
        {
            public override string ToString()
            {
                var key    = Value.Key;
                var metric = key.Measurement;
                return $"{metric.Tool.ToolName} / {metric.Measurement} ({metric.Unit}) | " + $"v{metric.Tool.Recipe.RecipeVersion} | 批號 {key.Lot} | {key.CameraId ?? "未記錄相機"} | " + $"{key.ToolVersion ?? "未記錄工具版本"} | {Value.Samples.Count} 件";
            }
        }
    }

    /// <summary>固定 Designer 控件；僅自繪統計資料，不建立子控件。</summary>
    internal sealed class QualityReportChart : Control
    {
        private bool                                         _bars;
        private bool                                         _connectPoints = true, _contiguousBars;
        private double[]?                                    _cumulative;
        private string[]                                     _labels = [];
        private (double Lower, double Center, double Upper)? _limits;
        private double?                                      _minimum,     _maximum;
        private string                                       _title  = "", _empty = "沒有可用資料";
        private double?[]                                    _values = [];

        public QualityReportChart()
        {
            DoubleBuffered = true;
            ResizeRedraw   = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            ForeColor = Color.FromArgb(33, 48, 62);
        }

        internal void Clear(string title, string reason)
        {
            SetSeries(title, [], []);
            _empty = reason;
            Invalidate();
        }

        internal void SetSeries(string title, IEnumerable<string> labels, IEnumerable<double?> values, bool bars = false, double? fixedMinimum = null, double? fixedMaximum = null, IEnumerable<double>? cumulative = null, (double Lower, double Center, double Upper)? limits = null, bool connectPoints = true, bool contiguousBars = false)
        {
            _title          = title;
            _empty          = "沒有可用資料";
            _labels         = labels.ToArray();
            _values         = values.Select(x => x is double d && double.IsFinite(d) ? x : null).ToArray();
            _bars           = bars;
            _connectPoints  = connectPoints;
            _contiguousBars = contiguousBars;
            _minimum        = fixedMinimum;
            _maximum        = fixedMaximum;
            _cumulative     = cumulative?.ToArray();
            _limits         = limits;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var text      = new SolidBrush(ForeColor);
            using var muted     = new SolidBrush(Color.FromArgb(100, 115, 130));
            using var titleFont = new Font(Font, FontStyle.Bold);
            g.DrawString(_title, titleFont, text, 8, 6);

            if(Width < 160 || Height < 110)
            {
                return;
            }
            var finite = _values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();

            if(finite.Length == 0)
            {
                g.DrawString(_empty, Font, muted, new RectangleF(12, 38, Width - 24, Height - 50));
                return;
            }
            float left = 65, right = Width - (_cumulative is null ? 14 : 52), top = 34, bottom = Height - 48;

            if(right <= left || bottom <= top)
            {
                return;
            }
            double low = _minimum ?? finite.Min(), high = _maximum ?? finite.Max();

            if(_limits is { } limits)
            {
                low  = Math.Min(low, limits.Lower);
                high = Math.Max(high, limits.Upper);
            }

            if(high <= low)
            {
                double pad = Math.Max(1, Math.Abs(low) * 0.05);
                low  -= pad;
                high += pad;
            }

            if(!double.IsFinite(high - low))
            {
                return;
            }
            float Y(double value) => bottom - (float)((value - low) / (high - low) * (bottom - top));
            float X(int    index) => _bars ? left + (index                                   + 0.5f) / _values.Length * (right - left) : _values.Length == 1 ? (left + right) / 2 : left + (float)index / (_values.Length - 1) * (right - left);
            using var grid   = new Pen(Color.FromArgb(220,       228, 235));
            using var data   = new Pen(Color.FromArgb(25,        107, 163), 2F);
            using var bar    = new SolidBrush(Color.FromArgb(63, 132, 183));
            using var point  = new SolidBrush(data.Color);
            using var alarm  = new Pen(Color.FromArgb(182, 63,  64), 1.5F) { DashStyle = DashStyle.Dash };
            using var center = new Pen(Color.FromArgb(34,  120, 78), 1.5F) { DashStyle = DashStyle.Dot };
            using var orange = new Pen(Color.FromArgb(211, 120, 33), 2F);

            for(int i = 0; i <= 4; i++)
            {
                double value = low + (high - low) * i / 4;
                float  y     = Y(value);
                g.DrawLine(grid, left, y, right, y);
                g.DrawString(value.ToString("G4", CultureInfo.InvariantCulture), Font, muted, 2, y - Font.Height / 2F);

                if(_cumulative is not null)
                {
                    g.DrawString($"{i * 25}%", Font, muted, right + 2, y - Font.Height / 2F);
                }
            }

            if(_limits is { } c)
            {
                g.DrawLine(alarm,  left, Y(c.Lower),  right, Y(c.Lower));
                g.DrawLine(alarm,  left, Y(c.Upper),  right, Y(c.Upper));
                g.DrawLine(center, left, Y(c.Center), right, Y(c.Center));
            }
            PointF?   last        = null, lastCumulative = null;
            float     barWidth    = Math.Max(1, (right - left) / _values.Length * (_contiguousBars ? 1F : 0.6F));
            int       stride      = Math.Max(1, (int)Math.Ceiling(_values.Length / Math.Max(1F, (right - left) / 90F)));
            using var labelFormat = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

            for(int i = 0; i < _values.Length; i++)
            {
                float x = X(i);

                if(_values[i] is double value)
                {
                    var current = new PointF(x, Y(value));

                    if(_bars)
                    {
                        g.FillRectangle(bar, x - barWidth / 2, current.Y, barWidth, Math.Max(0, bottom - current.Y));
                    }
                    else
                    {
                        if(_connectPoints && last is PointF previous)
                        {
                            g.DrawLine(data, previous, current);
                        }
                        bool outOfControl = _limits is { } ctl && (value < ctl.Lower || value > ctl.Upper);
                        g.FillEllipse(outOfControl ? Brushes.Firebrick : point, x - 2.5F, current.Y - 2.5F, 5, 5);
                    }
                    last = current;
                }
                else
                {
                    last = null; // 無效日不連線成假良率
                }

                if(_cumulative is not null && i < _cumulative.Length)
                {
                    var current = new PointF(x, bottom - (float)_cumulative[i] * (bottom - top));

                    if(lastCumulative is PointF previous)
                    {
                        g.DrawLine(orange, previous, current);
                    }
                    g.FillEllipse(Brushes.DarkOrange, x - 2, current.Y - 2, 4, 4);
                    lastCumulative = current;
                }

                if((i % stride == 0 || i == _values.Length - 1) && i < _labels.Length)
                {
                    g.DrawString(_labels[i], Font, muted, new RectangleF(x - 43, bottom + 4, 86, 23), labelFormat);
                }
            }

            if(_limits is { } legend)
            {
                g.DrawString($"LCL {legend.Lower:G5}  /  CL {legend.Center:G5}  /  UCL {legend.Upper:G5}", Font, muted, 8, Height - 18);
            }
        }
    }
}
