namespace VisionPro
{
    internal sealed partial class AiSpatialAnnotationDialog : Form
    {
        private readonly Func<bool>                _authorized;
        private readonly Dictionary<string, Draft> _drafts = new(StringComparer.Ordinal);
        private readonly AiModelVersion            _model;
        private readonly AiModelRepository         _repository;
        private          Draft?                    _draft;
        private          AnnotationImage?          _image;
        private          bool                      _loading, _saved, _closeRequested;
        private          AnnotationMask?           _mask;
        private          CancellationTokenSource?  _operation;
        private          AiSpatialAnnotation?      _session;

        internal AiSpatialAnnotationDialog(AiModelRepository repository, AiModelVersion model, Func<bool> authorized)
        {
            _repository = repository;
            _model      = model;
            _authorized = authorized ?? throw new ArgumentNullException(nameof(authorized));

            if(model.Settings.TaskKind is not (AiTaskKind.ObjectDetection or AiTaskKind.SemanticSegmentation))
            {
                throw new ArgumentException("此模型不支援空間標註。", nameof(model));
            }
            InitializeComponent();
            _modelInfo.Text = $"{model.Name} / v{model.Version} / {model.Settings.TaskKind}";

            for(int i = 0; i < model.Settings.Labels.Length; i++)
                _classes.Items.Add($"{i}: {model.Settings.Labels[i]}");
            _classes.SelectedIndex = 0;
            bool detection = model.Settings.TaskKind == AiTaskKind.ObjectDetection;
            _boxPanel.Visible           =  detection;
            _maskPanel.Visible          =  !detection;
            _open.Click                 += (_, _) => OpenDataset();
            _files.SelectedIndexChanged += (_, _) => SelectImage();
            _boxes.SelectedIndexChanged += (_, _) => SelectBox();
            _canvas.BoxDrawn            += box => EditBox(box,              false);
            _add.Click                  += (_, _) => EditBox(Coordinates(), false);
            _update.Click               += (_, _) => EditBox(Coordinates(), true);
            _delete.Click               += (_, _) => DeleteBox();

            _negative.CheckedChanged += (_, _) =>
            {
                if(_loading || _draft is null)
                {
                    return;
                }

                if(!CheckAccess())
                {
                    RefreshDraft();
                    return;
                }

                if(_negative.Checked && _draft.Boxes.Count != 0)
                {
                    MessageBox.Show(this, "請先刪除所有框，再標記負樣本。");
                    RefreshDraft();
                    return;
                }
                _draft.Negative = _negative.Checked;
                Changed();
            };
            _masks.SelectedIndexChanged += (_,       _) => ImportMask();
            _confirm.Click              += (_,       _) => ConfirmImage();
            _save.Click                 += async (_, _) => await SaveAsync();

            _cancel.Click += (_, _) =>
            {
                if(_operation is not null)
                {
                    _operation.Cancel();
                }
                else
                {
                    Close();
                }
            };
            FormClosing += OnClosingRequested;
            Shown       += (_, _) => RefreshControls();
            RefreshControls();
        }

        private bool CheckAccess()
        {
            if(_authorized())
            {
                return true;
            }
            MessageBox.Show(this, "沒有標註操作權限。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        private void OpenDataset()
        {
            if(!CheckAccess())
            {
                return;
            }

            if(_drafts.Count != 0 && !_saved && MessageBox.Show(this, "放棄目前未存檔標註？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }
            using var picker = new FolderBrowserDialog { Description = "選擇包含 images 資料夾的新真值資料集；分割另需 masks CSV 資料夾。" };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                var shape   = AiClassifier.InspectModel(_repository.ReadVerifiedModel(_model));
                var session = new AiSpatialAnnotation(picker.SelectedPath, _model.Settings, shape.OutputWidth, shape.OutputHeight);
                _session = session;
                _saved   = false;
                _drafts.Clear();
                _loading = true;

                try
                {
                    _files.Items.Clear();
                    _masks.Items.Clear();
                    _files.Items.AddRange(session.Files);
                    _masks.Items.AddRange(session.MaskFiles);
                    _files.SelectedIndex = 0;
                }
                finally
                {
                    _loading = false;
                }
                SelectImage();
            }
            catch(Exception ex)
            {
                ShowError(ex);
            }
        }

        private void SelectImage()
        {
            if(_loading || _session is null)
            {
                return;
            }
            _image = null;
            _draft = null;
            _mask  = null;
            _canvas.SetImage(null);

            try
            {
                if(_files.SelectedItem is not string file)
                {
                    return;
                }
                (AnnotationImage info, Bitmap preview) = _session.OpenImage(file);

                if(_drafts.TryGetValue(file, out Draft? draft) && draft.Image != info)
                {
                    preview.Dispose();
                    _session.Unconfirm(file);
                    _drafts.Remove(file);
                    throw new InvalidDataException("原圖已變動；舊標註已取消確認，請重新選擇原圖。");
                }
                _canvas.SetImage(preview);
                _image = info;

                if(!_drafts.TryGetValue(file, out draft))
                {
                    _drafts.Add(file, draft = new Draft(info));
                }
                _draft     = draft;
                _x.Maximum = _width.Maximum  = info.Width;
                _y.Maximum = _height.Maximum = info.Height;

                if(draft.MaskFile is string maskFile)
                {
                    _mask = _session.OpenMask(maskFile);

                    if(_mask.Sha256 != draft.MaskHash)
                    {
                        _session.Unconfirm(file);
                        draft.MaskHash = _mask.Sha256;
                    }
                    _canvas.SetMask(_mask, _session.GridWidth, _session.GridHeight);
                }
            }
            catch(Exception ex)
            {
                if(_image is not null)
                {
                    _session.Unconfirm(_image.File);
                }
                _image = null;
                _draft = null;
                _mask  = null;
                _canvas.SetImage(null);
                ShowError(ex);
            }
            finally
            {
                RefreshDraft();
                RefreshControls();
            }
        }

        private Roi Coordinates() => new((int)_x.Value, (int)_y.Value, (int)_width.Value, (int)_height.Value);

        private void EditBox(Roi bounds, bool replace)
        {
            if(!CheckAccess() || _image is null || _draft is null || _saved || _operation is not null)
            {
                return;
            }
            int           index = replace ? _boxes.SelectedIndex : _draft.Boxes.Count;
            AnnotationBox box   = new(_classes.SelectedIndex, bounds);

            if(index < 0 || box.ClassIndex < 0 || !bounds.Fits(_image.Width, _image.Height) || (!replace && _draft.Boxes.Count >= 4096) || _draft.Boxes.Where((_, i) => i != index).Contains(box))
            {
                MessageBox.Show(this, "框必須在原圖內、類別有效且不可重複（最多 4096 框）。");
                return;
            }

            if(replace)
            {
                _draft.Boxes[index] = box;
            }
            else
            {
                _draft.Boxes.Add(box);
            }
            _draft.Negative = false;
            Changed(index);
        }

        private void DeleteBox()
        {
            if(!CheckAccess() || _draft is null || _boxes.SelectedIndex < 0 || _saved || _operation is not null)
            {
                return;
            }
            int index = _boxes.SelectedIndex;
            _draft.Boxes.RemoveAt(index);
            Changed(Math.Min(index, _draft.Boxes.Count - 1));
        }

        private void SelectBox()
        {
            if(_loading || _draft is null)
            {
                return;
            }
            int index = _boxes.SelectedIndex;

            if(index >= 0)
            {
                AnnotationBox box = _draft.Boxes[index];
                _classes.SelectedIndex = box.ClassIndex;
                _x.Value               = box.Bounds.X;
                _y.Value               = box.Bounds.Y;
                _width.Value           = box.Bounds.Width;
                _height.Value          = box.Bounds.Height;
            }
            _canvas.SetBoxes(_draft.Boxes, index);
            RefreshControls();
        }

        private void ImportMask()
        {
            if(_loading || _session is null || _draft is null || _image is null || _saved || _operation is not null)
            {
                return;
            }

            if(!CheckAccess())
            {
                RefreshDraft();
                return;
            }

            try
            {
                _mask           = _masks.SelectedItem is string file ? _session.OpenMask(file) : null;
                _draft.MaskFile = _mask?.File;
                _draft.MaskHash = _mask?.Sha256;
                _canvas.SetMask(_mask, _session.GridWidth, _session.GridHeight);
            }
            catch(Exception ex)
            {
                _mask           = null;
                _draft.MaskFile = null;
                _draft.MaskHash = null;
                _canvas.SetMask(null, 0, 0);
                ShowError(ex);
            }
            Changed();
        }

        private void Changed(int selection = -1)
        {
            if(_image is not null)
            {
                _session?.Unconfirm(_image.File);
            }
            RefreshDraft(selection);
            RefreshControls();
        }

        private void RefreshDraft(int selection = -1)
        {
            _loading = true;

            try
            {
                _boxes.Items.Clear();

                if(_draft is not null)
                {
                    for(int i = 0; i < _draft.Boxes.Count; i++)
                    {
                        AnnotationBox b = _draft.Boxes[i];
                        _boxes.Items.Add($"#{i + 1} / {b.ClassIndex}: {_model.Settings.Labels[b.ClassIndex]}  ({b.Bounds.X},{b.Bounds.Y}) {b.Bounds.Width}×{b.Bounds.Height}");
                    }
                    _boxes.SelectedIndex = selection >= 0 && selection < _boxes.Items.Count ? selection : -1;
                }
                _negative.Checked   = _draft?.Negative ?? false;
                _masks.SelectedItem = _draft?.MaskFile;
                _maskInfo.Text      = _mask is null ? "未匯入遮罩" : $"{_session!.GridWidth} × {_session.GridHeight}；" + string.Join(" / ", _mask.Classes.GroupBy(c => c).OrderBy(g => g.Key).Select(g => $"{g.Key}: {_model.Settings.Labels[g.Key]} ({g.Count()})"));
                _canvas.SetBoxes(_draft?.Boxes ?? [], _boxes.SelectedIndex);
            }
            finally
            {
                _loading = false;
            }
            SelectBox();
        }

        private void ConfirmImage()
        {
            if(!CheckAccess() || _session is null || _draft is null || _image is null || _saved)
            {
                return;
            }

            try
            {
                _session.Confirm(_image, _draft.Boxes, _draft.Negative, _mask);
                RefreshControls();
            }
            catch(Exception ex)
            {
                ShowError(ex);
            }
        }

        private async Task SaveAsync()
        {
            if(!CheckAccess() || _session is null || _saved || _operation is not null)
            {
                return;
            }

            if(MessageBox.Show(this, "確認全部標註為人工獨立真值、具有本機使用權利，並建立新的 truth.xml？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }
            AiSpatialAnnotation           session   = _session;
            using CancellationTokenSource operation = new();
            _operation = operation;
            RefreshControls();

            try
            {
                await Task.Run(() => session.Save(() => Invoke(() => !operation.IsCancellationRequested && _authorized()), operation.Token));
                _saved = true;
                MessageBox.Show(this, "truth.xml 已建立；原圖及遮罩未修改。");
            }
            catch(OperationCanceledException)
            {
                _status.Text = "已取消存檔。";
            }
            catch(Exception ex)
            {
                ShowError(ex);
            }
            finally
            {
                _operation = null;
                RefreshControls();

                if(_closeRequested)
                {
                    Close();
                }
            }
        }

        private void RefreshControls()
        {
            bool busy    = _operation is not null;
            bool editing = !busy && !_saved && _image is not null;
            _open.Enabled          = !busy;
            _files.Enabled         = !busy && _session is not null;
            _boxPanel.Enabled      = editing;
            _maskPanel.Enabled     = editing;
            _canvas.DrawingEnabled = editing && _model.Settings.TaskKind == AiTaskKind.ObjectDetection;
            _update.Enabled        = _delete.Enabled = editing && _boxes.SelectedIndex >= 0;
            _confirm.Enabled       = editing;
            _save.Enabled          = !busy && !_saved && _session is not null && _session.Reviewed == _session.Files.Length;
            _status.Text           = _session is null ? "選擇新資料集開始。" : $"已確認 {_session.Reviewed}/{_session.Files.Length} 張；" + (_image is null ? "未選影像" : $"{_image.File} ({_image.Width}×{_image.Height})：" + (_session.IsReviewed(_image.File) ? "已確認" : "未確認")) + (busy ? "；正在驗證並存檔..." : _saved ? "；已存檔" : "");
        }

        private void OnClosingRequested(object? sender, FormClosingEventArgs e)
        {
            if(_operation is not null)
            {
                e.Cancel        = true;
                _closeRequested = true;
                _operation.Cancel();
                return;
            }

            if(!_saved && _drafts.Count != 0 && MessageBox.Show(this, "放棄未存檔標註？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                e.Cancel        = true;
                _closeRequested = false;
            }
        }

        private void ShowError(Exception ex) => MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

        private sealed class Draft(AnnotationImage image)
        {
            internal AnnotationImage     Image    { get; } = image;
            internal List<AnnotationBox> Boxes    { get; } = [];
            internal bool                Negative { get; set; }
            internal string?             MaskFile { get; set; }
            internal string?             MaskHash { get; set; }
        }
    }
}
