namespace VisionPro
{
    internal sealed partial class OcrDataDialog : Form
    {
        private readonly string            _actor;
        private readonly Func<bool>        _authorized;
        private readonly OcrDataRepository _repository;
        private          bool              _busy;

        internal OcrDataDialog(OcrDataRepository repository, string actor, Func<bool>? authorized = null)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            ArgumentException.ThrowIfNullOrWhiteSpace(actor);
            _actor      = actor;
            _authorized = authorized ?? (() => true);
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);
            _layoutMode.Items.AddRange("單行", "單字", "文字區塊");
            _layoutMode.SelectedIndex      =  0;
            _pick.Click                    += (_,       _) => PickLanguage();
            _import.Click                  += async (_, _) => await ImportAsync();
            _versions.SelectedIndexChanged += (_,       _) => ShowVersion();
            _test.Click                    += async (_, _) => await TestAsync();
            _apply.Click                   += async (_, _) => await ApplyAsync();
            _close.Click                   += (_,       _) => Close();
            Shown                          += async (_, _) => await RunAsync(async () => FillVersions(await Task.Run(_repository.List), null));

            FormClosing += (_, e) =>
            {
                if(_busy)
                {
                    e.Cancel     = true;
                    _status.Text = "作業進行中，完成後即可關閉。";
                }
            };
            UpdateControls();
        }

        internal OcrDataVersion? SelectedVersion { get; private set; }

        private OcrDataVersion? Current { get => _versions.SelectedItem as OcrDataVersion; }

        private void PickLanguage()
        {
            using var picker = new OpenFileDialog { Filter = "Tesseract 語言資料|*.traineddata", CheckFileExists = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            _path.Text      = picker.FileName;
            _language.Text  = Path.GetFileNameWithoutExtension(picker.FileName);
            _rights.Checked = false;
        }

        private async Task ImportAsync()
        {
            string path = _path.Text, language = _language.Text.Trim(), declaration = _license.Text.Trim();

            if(!_rights.Checked)
            {
                _status.Text = "請確認已取得該語言資料的商用權利並填寫來源／授權聲明。";
                return;
            }

            await RunAsync(async () =>
            {
                RequireAuthorized();
                var value = await Task.Run(() => _repository.Import(path, language, declaration, _actor));
                FillVersions(await Task.Run(_repository.List), value);
                _status.Text = "資料已通過原生 OCR 引擎初始化並發布；授權聲明由匯入者負責。";
            });
        }

        private async Task TestAsync()
        {
            if(Current is not { } choice)
            {
                return;
            }
            using var picker = new OpenFileDialog { Filter = "影像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有檔案|*.*", CheckFileExists = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            string path    = picker.FileName, expected = _expected.Text;
            double minimum = (double)_minimumConfidence.Value;
            var    layout  = (OcrLayout)_layoutMode.SelectedIndex;

            await RunAsync(async () =>
            {
                RequireAuthorized();

                var tested = await Task.Run(() =>
                {
                    var       value  = Reload(choice);
                    using var image  = NativeInspector.Open(NativeCalibration.ReadImage(path));
                    var       result = IndustrialOcr.Recognize(image, null, value.DataDirectory, value.Language, value.DataSha256, layout);
                    var       bitmap = NativeInspector.Preview(image);

                    try
                    {
                        using var graphics = Graphics.FromImage(bitmap);
                        using var pen      = new Pen(Color.LimeGreen, 2);

                        foreach(var word in result.Words)
                            graphics.DrawRectangle(pen, word.Bounds);
                        return (result, bitmap);
                    }
                    catch
                    {
                        bitmap.Dispose();
                        throw;
                    }
                });
                var old = _preview.Image;
                _preview.Image = tested.bitmap;
                old?.Dispose();
                _result.Text = $"OCR：{tested.result.Text}\r\n平均信心：{tested.result.MeanConfidence:P2}\r\n" + (expected.Length == 0 ? "未設定比對字串（僅 OCR）" : $"OCV：{(tested.result.Matches(expected, minimum) ? "PASS" : "FAIL")}（Ordinal）") + "\r\n" + string.Join("\r\n", tested.result.Words.Select(w => $"{w.Text}：{w.Confidence:P2}，{w.Bounds}"));
                _status.Text = "離線全圖辨識完成。";
            });
        }

        private async Task ApplyAsync()
        {
            if(Current is not { } choice)
            {
                return;
            }
            OcrDataVersion? selected = null;

            await RunAsync(async () =>
            {
                RequireAuthorized();
                selected = await Task.Run(() => Reload(choice));
                RequireAuthorized();
            });

            if(selected is not null && _authorized())
            {
                SelectedVersion = selected;
                DialogResult    = DialogResult.OK;
            }
        }

        private OcrDataVersion Reload(OcrDataVersion choice)
        {
            var value = _repository.Load(choice.Language, choice.DataSha256);

            if(value.ManifestSha256 != choice.ManifestSha256)
            {
                throw new InvalidDataException("所選 OCR manifest 已變更，禁止使用。");
            }
            return value;
        }

        private void RequireAuthorized()
        {
            if(!_authorized())
            {
                throw new UnauthorizedAccessException("OCR 資料管理權限已失效。");
            }
        }

        private void FillVersions(IReadOnlyList<OcrDataVersion> items, OcrDataVersion? selected)
        {
            _versions.Items.Clear();
            _versions.Items.AddRange(items.Cast<object>().ToArray());

            if(items.Count > 0)
            {
                int index = selected is null ? -1 : items.ToList().FindIndex(x => x.Language == selected.Language && x.DataSha256 == selected.DataSha256);
                _versions.SelectedIndex = index >= 0 ? index : 0;
            }
            ShowVersion();
        }

        private void ShowVersion()
        {
            _info.Text = Current is { } v ? $"語言：{v.Language}\r\n資料 SHA-256：{v.DataSha256}\r\nManifest SHA-256：{v.ManifestSha256}\r\n" + $"匯入者：{v.Actor}，{v.CreatedUtc.ToLocalTime():g}\r\n來源檔名：{v.SourceFileName}\r\n授權聲明：{v.LicenseDeclaration}" : "";
            UpdateControls();
        }

        private void UpdateControls()
        {
            _pick.Enabled       = _import.Enabled   = _versions.Enabled          = _close.Enabled  = !_busy;
            _path.Enabled       = _language.Enabled = _license.Enabled           = _rights.Enabled = !_busy;
            _layoutMode.Enabled = _expected.Enabled = _minimumConfidence.Enabled = !_busy;
            _test.Enabled       = _apply.Enabled    = !_busy && Current is not null;
        }

        private async Task RunAsync(Func<Task> operation)
        {
            if(_busy)
            {
                return;
            }
            _busy        = true;
            _status.Text = "處理中…";
            UpdateControls();

            try
            {
                await operation();

                if(_status.Text == "處理中…")
                {
                    _status.Text = "完成。";
                }
            }
            catch(Exception ex)
            {
                _status.Text = "錯誤：" + ex.Message;
            }
            finally
            {
                _busy = false;
                UpdateControls();
            }
        }
    }
}
