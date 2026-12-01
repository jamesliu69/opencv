using System.Globalization;

namespace VisionPro
{
    internal sealed partial class AiModelDialog : Form
    {
        private readonly string                   _actor;
        private readonly bool                     _allowRecipeBinding;
        private readonly Func<bool>               _authorized;
        private readonly AiTaskKind               _bindingTask;
        private readonly AiModelRepository        _repository;
        private          bool                     _closeRequested;
        private          CancellationTokenSource? _operation;
        private          string?                  _path;
        private          AiModelShape?            _shape;

        internal AiModelDialog(string dataRoot, string actor, Func<bool>? authorized = null, bool allowRecipeBinding = false, AiTaskKind? bindingTask = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(actor);
            _repository         = new AiModelRepository(Path.Combine(dataRoot, "AI"));
            _actor              = actor;
            _authorized         = authorized ?? (() => true);
            _allowRecipeBinding = allowRecipeBinding;
            _bindingTask        = bindingTask ?? AiTaskKind.Classification;
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);
            _taskKind.Items.AddRange("分類 [1,C]", "物件偵測 [1,N,6] XYXY", "語意分割 [1,C,H,W]", "異常偵測 [1,1]");
            _taskKind.SelectedIndex = (int)_bindingTask;
            ConfigureOutputKinds();
            _apply.Visible = allowRecipeBinding;

            _taskKind.SelectedIndexChanged += (_, _) =>
            {
                _path  = null;
                _shape = null;
                _fileInfo.Clear();
                ConfigureOutputKinds();
                UpdateControls();
            };
            _select.Click                  += async (_, _) => await SelectModelAsync();
            _import.Click                  += async (_, _) => await ImportAsync();
            _test.Click                    += async (_, _) => await TestAsync();
            _evaluate.Click                += async (_, _) => await EvaluateAsync();
            _annotate.Click                += (_,       _) => Annotate();
            _versions.SelectedIndexChanged += (_,       _) => ShowVersion();
            _stop.Click                    += (_,       _) => _operation?.Cancel();
            _close.Click                   += (_,       _) => Close();
            _apply.Click                   += async (_, _) => await ApplyAsync();

            Shown += async (_, _) => await RunAsync(async token =>
            {
                var items = await Task.Run(_repository.List, token);
                token.ThrowIfCancellationRequested();
                FillVersions(items, null);
            });
            UpdateControls();
        }

        internal AiModelVersion? SelectedModel { get; private set; }

        private AiModelVersion? CurrentVersion { get => _versions.SelectedItem as AiModelVersion; }

        private void ConfigureOutputKinds()
        {
            _outputKind.Items.Clear();

            switch((AiTaskKind)_taskKind.SelectedIndex)
            {
                case AiTaskKind.AnomalyDetection:
                    _outputKind.Items.Add("Anomaly score（非機率）");
                    break;
                case AiTaskKind.ObjectDetection:
                    _outputKind.Items.Add("Probabilities（機率）");
                    break;
                default:
                    _outputKind.Items.AddRange("Logits（Softmax）", "Probabilities（機率）");
                    break;
            }
            _outputKind.SelectedIndex = 0;
        }

        private async Task SelectModelAsync()
        {
            using var picker = new OpenFileDialog { Title = "選擇自含 ONNX 模型", Filter = "ONNX 模型|*.onnx", CheckFileExists = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            _path  = null;
            _shape = null;
            _fileInfo.Clear();
            AiTaskKind task = (AiTaskKind)_taskKind.SelectedIndex;

            await RunAsync(async token =>
            {
                var shape = await Task.Run(() => AiClassifier.Inspect(picker.FileName), token);
                token.ThrowIfCancellationRequested();

                if(shape.TaskKind != task)
                {
                    throw new InvalidDataException("模型 tensor 形狀與選定任務不符。");
                }
                _path      = picker.FileName;
                _shape     = shape;
                _name.Text = Path.GetFileNameWithoutExtension(_path);

                _fileInfo.Text = $"{Path.GetFileName(_path)}\r\n{shape.InputName}: [1,{shape.Channels},{shape.Height},{shape.Width}] float32\r\n"
                               + $"{shape.OutputName}: "
                               + task switch
                                 {
                                     AiTaskKind.ObjectDetection      => $"[1,{shape.CandidateCount},6] XYXY pixel-edge, probability, class index。請依模型類別順序填入標籤。",
                                     AiTaskKind.SemanticSegmentation => $"[1,{shape.Classes},{shape.OutputHeight},{shape.OutputWidth}] float32；{shape.Classes} 個標籤。",
                                     AiTaskKind.AnomalyDetection     => "[1,1] float32；分數 [0,1]，越大越異常；標籤順序：正常、異常。",
                                     var _                           => $"[1,{shape.Classes}] float32；{shape.Classes} 個標籤。",
                                 };

                if(task == AiTaskKind.AnomalyDetection)
                {
                    _labels.Text = "正常\r\n異常";
                }
                SetStatus("已讀取 ONNX tensor metadata，請確認前處理及模型商用授權。");
            });
        }

        private async Task ImportAsync()
        {
            if(_path is not { } path || _shape is not { } shape)
            {
                return;
            }

            if(!float.TryParse(_scale.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float scale) || !float.TryParse(_offset.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float offset))
            {
                SetStatus("Scale / Offset 請使用小數點或科學記號，例如 0.0039215686、0。", true);
                return;
            }

            if(_newVersion.Checked && CurrentVersion is null)
            {
                SetStatus("請選取要增加版本的模型。", true);
                return;
            }

            var settings = new AiModelSettings(shape.InputName, shape.OutputName, shape.Width, shape.Height, shape.Channels, scale, offset, shape.TaskKind switch
                                                                                                                                            {
                                                                                                                                                AiTaskKind.AnomalyDetection => AiOutputKind.AnomalyScore,
                                                                                                                                                AiTaskKind.ObjectDetection  => AiOutputKind.Probabilities,
                                                                                                                                                var _                       => (AiOutputKind)_outputKind.SelectedIndex,
                                                                                                                                            }, string.Join("\n", _labels.Lines.Select(line => line.Trim()))) { TaskKind = shape.TaskKind };
            string name = _name.Text.Trim(), license = _license.Text.Trim();
            Guid   id   = _newVersion.Checked ? CurrentVersion!.Id : Guid.NewGuid();

            await RunAsync(async token =>
            {
                var model = await Task.Run(() => _repository.Import(id, name, _actor, license, path, settings, token), token);
                FillVersions(await Task.Run(_repository.List), model);
                SetStatus($"已發布 {model.Name} v{model.Version}；模型及設定 SHA-256 已鎖定。");
            });
        }

        private async Task TestAsync()
        {
            if(CurrentVersion is not { } model)
            {
                return;
            }
            double confidence = 0.5, nms = 0.45;

            if((model.Settings.TaskKind is AiTaskKind.ObjectDetection or AiTaskKind.SemanticSegmentation && (!double.TryParse(_confidence.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out confidence) || !double.IsFinite(confidence) || confidence is < 0 or > 1)) || (model.Settings.TaskKind == AiTaskKind.ObjectDetection && (!double.TryParse(_nms.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out nms) || !double.IsFinite(nms) || nms is < 0 or > 1)))
            {
                SetStatus("Confidence / NMS 門檻須為 0–1 的數值。", true);
                return;
            }
            double maximum = .5;

            if(model.Settings.TaskKind == AiTaskKind.AnomalyDetection && !ReadMaximum(out maximum))
            {
                return;
            }
            using var picker = new OpenFileDialog { Title = "選擇 8-bit 測試影像", Filter = "影像|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm;*.tif;*.tiff|所有檔案|*.*", CheckFileExists = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            _result.Clear();
            _canvas.SetImage(null);

            await RunAsync(async token =>
            {
                var outcome = await Task.Run(() =>
                {
                    using var candidate = NativeInspector.Open(NativeCalibration.ReadImage(picker.FileName));

                    if(model.Settings.TaskKind == AiTaskKind.AnomalyDetection)
                    {
                        var  score    = AiClassifier.ScoreAnomaly(_repository, model, candidate, token);
                        bool accepted = AiAnomalyRules.IsAccepted(score, maximum);
                        return (detail: $"異常分數 {score.Score:G9}；最大允收 {maximum:G9}；{(accepted ? "OK" : "NG")}；{score.ElapsedMs:F2} ms。非機率。", preview: AiAnomalyRules.Render(candidate, score, maximum));
                    }

                    if(model.Settings.TaskKind == AiTaskKind.ObjectDetection)
                    {
                        var    detected = AiClassifier.Detect(_repository, model, candidate, token, confidenceThreshold: confidence, nmsThreshold: nms);
                        string detail   = $"偵測 {detected.Objects.Length} 個；{detected.ElapsedMs:F2} ms；Confidence {confidence:P0} / NMS IoU {nms:F2}\r\n" + string.Join("\r\n", detected.Objects.Select(o => $"{o.Label} {o.Confidence:P2}，XYWH {o.Bounds.X:F1}, {o.Bounds.Y:F1}, {o.Bounds.Width:F1}, {o.Bounds.Height:F1}"));
                        return (detail, preview: AiSpatialRules.RenderDetection(candidate, detected));
                    }

                    if(model.Settings.TaskKind == AiTaskKind.SemanticSegmentation)
                    {
                        var segmented = AiClassifier.Segment(_repository, model, candidate, token, confidenceThreshold: confidence);
                        var counts    = new int[segmented.ClassCount];
                        int unknown   = 0;

                        foreach(int cls in segmented.ClassIndices)
                        {
                            if(cls < 0)
                            {
                                unknown++;
                            }
                            else
                            {
                                counts[cls]++;
                            }
                        }

                        string detail = $"Mask {segmented.Width}×{segmented.Height}；{segmented.ElapsedMs:F2} ms；未知（洋紅）{unknown} 格\r\n"
                                      + string.Join("\r\n", model.Settings.Labels.Select((label, i) =>
                                        {
                                            var color = AiSpatialRules.ClassColor(i);
                                            return $"{label} #{color.R:X2}{color.G:X2}{color.B:X2}：{(double)counts[i] / segmented.ClassIndices.Length:P2}";
                                        }));
                        return (detail, preview: AiSpatialRules.RenderSegmentation(candidate, segmented));
                    }
                    var prediction = AiClassifier.Predict(_repository, model, candidate, token);
                    return (detail: $"類別：{prediction.Label}（index={prediction.ClassIndex}）\r\n" + $"Confidence：{prediction.Confidence:P2}；總推論時間：{prediction.ElapsedMs:F2} ms", preview: NativeInspector.Preview(candidate));
                }, token);

                if(token.IsCancellationRequested)
                {
                    outcome.preview.Dispose();
                    token.ThrowIfCancellationRequested();
                }
                _canvas.SetImage(outcome.preview);
                _result.Text = outcome.detail + "\r\n" + "分數非實測辨識準確率；測試不代表產品允收。";
                SetStatus("真實 CPU 推論完成。");
            });
        }

        private bool ReadMaximum(out double maximum)
        {
            if(double.TryParse(_anomalyMaximum.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out maximum) && double.IsFinite(maximum) && maximum is >= 0 and <= 1)
            {
                return true;
            }
            SetStatus("最大允收異常分數須為 0–1。", true);
            return false;
        }

        private void Annotate()
        {
            if(_operation is not null || CurrentVersion is not { } model || model.Settings.TaskKind is not (AiTaskKind.ObjectDetection or AiTaskKind.SemanticSegmentation))
            {
                return;
            }

            if(!_authorized())
            {
                SetStatus("AI 模型操作權限已失效。", true);
                return;
            }
            using var dialog = new AiSpatialAnnotationDialog(_repository, model, _authorized);
            dialog.ShowDialog(this);
            UpdateControls();
        }

        private async Task EvaluateAsync()
        {
            if(CurrentVersion is not { } model)
            {
                return;
            }

            if(model.Settings.TaskKind is AiTaskKind.ObjectDetection or AiTaskKind.SemanticSegmentation)
            {
                await EvaluateSpatialAsync(model);
                return;
            }
            double? threshold = null;

            if(model.Settings.TaskKind == AiTaskKind.AnomalyDetection)
            {
                if(!ReadMaximum(out double maximum))
                {
                    return;
                }
                threshold = maximum;
            }
            using var picker = new FolderBrowserDialog { Description = "選擇獨立標註資料集；子資料夾以類別 index 命名（0、1…）", UseDescriptionForTitle = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            string mapping = string.Join("\r\n", model.Settings.Labels.Take(30).Select((label, i) => $"{i}: {label}"));

            if(model.Settings.Labels.Length > 30)
            {
                mapping += "\r\n其餘 index 請核對模型完整標籤。";
            }

            if(MessageBox.Show(this, "請確認此資料集獨立於訓練及門檻調整、標籤已人工核對且具有合法本機使用權利。\r\n" + "分類使用 argmax；異常使用目前最大分數門檻。\r\n" + mapping, "確認獨立樣本", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }
            _result.Clear();
            _canvas.SetImage(null);

            await RunAsync(async token =>
            {
                var report = await Task.Run(() => AiModelEvaluation.Evaluate(_repository, model, picker.SelectedPath, true, threshold, token), token);
                token.ThrowIfCancellationRequested();

                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("AI 模型操作權限已失效。");
                }
                _result.Text = $"模型 {report.ModelId:N} v{report.ModelVersion}\r\nManifest {report.ManifestSha256}\r\n" + $"獨立樣本 {report.Samples.Count}；正確 {report.Correct}；Accuracy {report.Accuracy:P2}（僅本資料集）\r\n" + $"單次 CPU 推論含模型驗證/載入/前處理：mean {report.MeanElapsedMs:F2} / p95 {report.P95ElapsedMs:F2} / max {report.MaxElapsedMs:F2} ms\r\n" + "混淆矩陣（真值→預測；未列交叉格為 0）\r\n" + string.Join("\r\n", report.Confusion.Select(c => $"{c.ExpectedClass} → {c.PredictedClass}: {c.Count}")) + "\r\n每類真值樣本數：\r\n" + string.Join("\r\n", report.Labels.Select((label, i) => $"{i} {label}: {report.Samples.Count(s => s.ExpectedClass == i)}")) + "\r\n逐樣本（路徑 / 真值→預測 / 分數 / ms / SHA-256）：\r\n" + string.Join("\r\n", report.Samples.Select(s => $"{s.RelativePath} | {s.ExpectedClass}→{s.PredictedClass} | {s.Score:G9} | {s.ElapsedMs:F2} | {s.Sha256}"));
                SetStatus("獨立樣本評估完成；不代表客戶量產精度。");
            });
        }

        private async Task EvaluateSpatialAsync(AiModelVersion model)
        {
            bool   detection       = model.Settings.TaskKind == AiTaskKind.ObjectDetection;
            double confidence, nms = .45;

            if(!double.TryParse(_confidence.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out confidence) || !double.IsFinite(confidence) || confidence is < 0 or > 1 || (detection && (!double.TryParse(_nms.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out nms) || !double.IsFinite(nms) || nms is < 0 or > 1)))
            {
                SetStatus("Confidence / NMS 門檻須為 0–1 的數值。", true);
                return;
            }
            using var picker = new FolderBrowserDialog { Description = "選擇含 truth.xml、images" + (detection ? " 的獨立框標註資料集" : "、masks 的獨立像素標註資料集"), UseDescriptionForTitle = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            string mapping = string.Join("\r\n", model.Settings.Labels.Take(30).Select((label, i) => $"{i}: {label}"));

            if(model.Settings.Labels.Length > 30)
            {
                mapping += "\r\n其餘 index 請核對模型完整標籤。";
            }
            string contract = detection ? "原圖像素邊界框；IoU ≥ 0.50；NMS 後計算 AP50。" : "CSV 每格為類別 index，尺寸必須等於模型輸出網格；不自動縮放遮罩。";

            if(MessageBox.Show(this, "請確認所有標註已人工核對、資料獨立於訓練及門檻調整，且有合法本機使用權利。\r\n" + contract + "\r\n" + mapping, "確認獨立空間標註", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }
            _result.Clear();
            _canvas.SetImage(null);

            await RunAsync(async token =>
            {
                var report = await Task.Run(() => AiSpatialEvaluation.Evaluate(_repository, model, picker.SelectedPath, true, confidence, detection ? nms : null, token), token);
                token.ThrowIfCancellationRequested();

                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("AI 模型操作權限已失效。");
                }
                _result.Text = report.Describe();
                SetStatus("空間標註評估完成；不代表客戶量產精度。");
            });
        }

        private async Task ApplyAsync()
        {
            if(!_allowRecipeBinding || CurrentVersion is not { } model || model.Settings.TaskKind != _bindingTask)
            {
                return;
            }
            AiModelVersion? verified = null;

            await RunAsync(async token =>
            {
                var loaded = await Task.Run(() => _repository.Load(model.Id, model.Version), token);
                token.ThrowIfCancellationRequested();

                if(loaded != model)
                {
                    throw new InvalidDataException("模型版本內容已變更。");
                }

                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("AI 模型操作權限已失效。");
                }
                verified = loaded;
            });

            if(verified is not null && !IsDisposed && !_closeRequested)
            {
                SelectedModel = verified;
                DialogResult  = DialogResult.OK;
            }
        }

        private void FillVersions(IReadOnlyList<AiModelVersion> items, AiModelVersion? selected)
        {
            _versions.Items.Clear();

            foreach(var item in items.Where(m => !_allowRecipeBinding || m.Settings.TaskKind == _bindingTask))
            {
                int index = _versions.Items.Add(item);

                if(selected?.Id == item.Id && selected.Version == item.Version)
                {
                    _versions.SelectedIndex = index;
                }
            }

            if(_versions.SelectedIndex < 0 && _versions.Items.Count > 0)
            {
                _versions.SelectedIndex = 0;
            }
            ShowVersion();
        }

        private void ShowVersion()
        {
            _result.Clear();
            _canvas.SetImage(null);

            if(CurrentVersion is { } m)
            {
                var s = m.Settings;
                _versionInfo.Text = $"{m.Id:N} / v{m.Version} / {m.CreatedUtc:O}\r\n" + $"建立者：{m.Actor}\r\n授權：{m.License}\r\nONNX SHA-256：{m.Sha256}\r\n" + $"Manifest SHA-256：{m.ManifestSha256}\r\n" + $"{s.InputName} [1,{s.Channels},{s.Height},{s.Width}] float32；最近鄰縮放；" + $"RGB / BT.601 灰階；DN × {s.Scale.ToString("R", CultureInfo.InvariantCulture)} + {s.Offset.ToString("R", CultureInfo.InvariantCulture)}\r\n" + $"{s.TaskKind} / {s.OutputName} / {s.OutputKind}\r\n" + string.Join("\r\n", s.Labels.Select((label, index) => $"{index}: {label}"));
            }
            else
            {
                _versionInfo.Clear();
            }
            UpdateControls();
        }

        private async Task RunAsync(Func<CancellationToken, Task> action)
        {
            if(_operation is not null)
            {
                return;
            }
            using var operation = new CancellationTokenSource();
            _operation = operation;
            UpdateControls();

            try
            {
                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("AI 模型操作權限已失效。");
                }
                await action(operation.Token);
            }
            catch(OperationCanceledException)
            {
                SetStatus("作業已取消。");
            }
            catch(Exception ex)
            {
                SetStatus(ex.Message, true);
            }
            finally
            {
                _operation = null;
                UpdateControls();

                if(_closeRequested)
                {
                    Close();
                }
            }
        }

        private void SetStatus(string message, bool error = false)
        {
            _status.Text      = message;
            _status.ForeColor = error ? Color.Firebrick : Color.DarkSlateGray;
        }

        private void UpdateControls()
        {
            bool idle                                    = _operation is null;
            _select.Enabled              = _name.Enabled = _license.Enabled = _scale.Enabled = _offset.Enabled = _labels.Enabled = _newVersion.Enabled = _versions.Enabled = idle;
            _taskKind.Enabled            = idle && !_allowRecipeBinding;
            _outputKind.Enabled          = idle && (AiTaskKind)_taskKind.SelectedIndex is AiTaskKind.Classification or AiTaskKind.SemanticSegmentation;
            _confidenceLabel.Visible     = _confidence.Visible     = CurrentVersion?.Settings.TaskKind is AiTaskKind.ObjectDetection or AiTaskKind.SemanticSegmentation;
            _nmsLabel.Visible            = _nms.Visible            = CurrentVersion?.Settings.TaskKind == AiTaskKind.ObjectDetection;
            _anomalyMaximumLabel.Visible = _anomalyMaximum.Visible = CurrentVersion?.Settings.TaskKind == AiTaskKind.AnomalyDetection;
            _confidence.Enabled          = idle && CurrentVersion?.Settings.TaskKind is AiTaskKind.ObjectDetection or AiTaskKind.SemanticSegmentation;
            _nms.Enabled                 = idle && CurrentVersion?.Settings.TaskKind == AiTaskKind.ObjectDetection;
            _anomalyMaximum.Enabled      = idle && CurrentVersion?.Settings.TaskKind == AiTaskKind.AnomalyDetection;
            _evaluate.Enabled            = idle && CurrentVersion is not null;
            _annotate.Enabled            = idle && CurrentVersion?.Settings.TaskKind is AiTaskKind.ObjectDetection or AiTaskKind.SemanticSegmentation;
            _import.Enabled              = idle && _shape is not null;
            _test.Enabled                = idle && CurrentVersion is not null;
            _apply.Enabled               = idle && _allowRecipeBinding && CurrentVersion?.Settings.TaskKind == _bindingTask;
            _stop.Enabled                = !idle;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_operation is not null)
            {
                e.Cancel        = true;
                _closeRequested = true;
                _operation.Cancel();
                SetStatus("等待目前原生推論或檔案交易結束，再關閉。");
            }
            base.OnFormClosing(e);
        }
    }
}
