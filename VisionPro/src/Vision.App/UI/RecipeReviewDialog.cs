namespace VisionPro
{
    /// <summary>Read-only, same-product immutable version comparison.</summary>
    internal sealed partial class RecipeReviewDialog : Form
    {
        private readonly Func<bool>                            _authorized;
        private readonly Guid                                  _id;
        private readonly RecipeRepository                      _repository;
        private readonly PublishedRecipe                       _selected;
        private          IReadOnlyList<RecipeReviewDifference> _allDifferences = [];

        private IReadOnlyList<RecipeReviewField>      _allFields   = [];
        private IReadOnlyList<RecipeReviewDifference> _differences = [];
        private IReadOnlyList<RecipeReviewField>      _fields      = [];
        private bool                                  _loading;

        internal RecipeReviewDialog(RecipeRepository repository, PublishedRecipe selected, Func<bool> authorized)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _selected   = selected   ?? throw new ArgumentNullException(nameof(selected));
            _authorized = authorized ?? throw new ArgumentNullException(nameof(authorized));
            RequireAuthorized();
            RecipeRepository.VerifySnapshot(selected, production: true);
            _id = selected.Recipe.Id;
            InitializeComponent();

            _fieldsGrid.CellValueNeeded += (_, e) =>
            {
                if(e.RowIndex < 0 || e.RowIndex >= _fields.Count || !Allowed())
                {
                    return;
                }
                var f = _fields[e.RowIndex];

                e.Value = e.ColumnIndex switch
                          {
                              0     => f.Section,
                              1     => f.Parameter,
                              2     => f.Value,
                              var _ => null,
                          };
            };

            _diffGrid.CellValueNeeded += (_, e) =>
            {
                if(e.RowIndex < 0 || e.RowIndex >= _differences.Count || !Allowed())
                {
                    return;
                }
                var f = _differences[e.RowIndex];

                e.Value = e.ColumnIndex switch
                          {
                              0     => f.Section,
                              1     => f.Parameter,
                              2     => f.Before ?? "（不存在）",
                              3     => f.After  ?? "（不存在）",
                              var _ => null,
                          };
            };

            _current.SelectedIndexChanged += (_, _) =>
            {
                if(!_loading)
                {
                    Safe(RefreshView);
                }
            };

            _baseline.SelectedIndexChanged += (_, _) =>
            {
                if(!_loading)
                {
                    Safe(RefreshView);
                }
            };

            _query.TextChanged += (_, _) =>
            {
                if(!_loading)
                {
                    Safe(ApplyFilter);
                }
            };

            _authorizationTimer.Tick += (_, _) =>
            {
                if(Allowed())
                {
                    return;
                }
                _authorizationTimer.Stop();
                ClearView();
                Close();
            };
            _close.Click += (_, _) => Close();
            _loading     =  true;

            try
            {
                foreach(var version in repository.ListVersions(_id))
                {
                    var choice = new VersionChoice(version.Version, version.Product);
                    _current.Items.Add(choice);
                    _baseline.Items.Add(choice);
                }
                var current = _current.Items.Cast<VersionChoice>().FirstOrDefault(v => v.Version == selected.Recipe.Version) ?? throw new InvalidDataException("指定的已發佈配方不存在。");
                _current.SelectedItem = current;
                var prior = _baseline.Items.Cast<VersionChoice>().FirstOrDefault(v => v.Version < current.Version);
                _baseline.SelectedItem = prior ?? current;
            }
            finally
            {
                _loading = false;
            }
            RefreshView();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _authorizationTimer.Start();
        }

        private bool Allowed()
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

        private void RequireAuthorized()
        {
            if(!Allowed())
            {
                throw new UnauthorizedAccessException("配方版本檢視權限不足。");
            }
        }

        private void ClearView()
        {
            _allFields           = _fields            = [];
            _allDifferences      = _differences       = [];
            _fieldsGrid.RowCount = _diffGrid.RowCount = 0;
            _identity.Text       = "";
        }

        private void Safe(Action action)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                _loading = true;

                try
                {
                    ClearView();
                }
                finally
                {
                    _loading = false;
                }
                _status.Text = "讀取失敗：" + ex.Message;

                if(!Allowed())
                {
                    Close();
                }
            }
        }

        private PublishedRecipe LoadVersion(int version)
        {
            var item = _repository.LoadPublishedForArchive(_id, version);

            if(version == _selected.Recipe.Version && !string.Equals(item.Hash, _selected.Hash, StringComparison.Ordinal))
            {
                throw new InvalidDataException("指定歷史快照的 SHA-256 已改變。");
            }
            return item;
        }

        private void RefreshView()
        {
            RequireAuthorized();

            if(_current.SelectedItem is not VersionChoice current || _baseline.SelectedItem is not VersionChoice baseline)
            {
                return;
            }
            var item     = LoadVersion(current.Version);
            var previous = current.Version == baseline.Version ? item : LoadVersion(baseline.Version);
            _allFields      = RecipeReviewService.Fields(item);
            _allDifferences = RecipeReviewService.Compare(previous, item);
            RequireAuthorized();
            _identity.Text = $"Recipe {_id:N} · v{item.Recipe.Version} · SHA-256 {item.Hash}";
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            RequireAuthorized();
            string term = _query.Text.Trim();
            bool Contains(string? value) => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
            _fields              = term.Length                                                        == 0 ? _allFields : _allFields.Where(f => Contains(f.Section)           || Contains(f.Parameter) || Contains(f.Value)).ToArray();
            _differences         = term.Length                                                        == 0 ? _allDifferences : _allDifferences.Where(f => Contains(f.Section) || Contains(f.Parameter) || Contains(f.Before) || Contains(f.After)).ToArray();
            _fieldsGrid.RowCount = _fields.Count;
            _diffGrid.RowCount   = _differences.Count;
            _fieldsGrid.Invalidate();
            _diffGrid.Invalidate();
            _status.Text = $"參數 {_fields.Count:N0} / {_allFields.Count:N0}；差異 {_differences.Count:N0} / {_allDifferences.Count:N0}。比較依 Tool ID 及固定欄位，不修改配方。";
        }

        internal static void VerifyUi(RecipeRepository repository, PublishedRecipe first, PublishedRecipe second)
        {
            using var dialog = new RecipeReviewDialog(repository, second, () => true);
            dialog.CreateControl();

            if(dialog._fields.Count == 0 || dialog._differences.Count == 0 || !dialog._differences.Any(f => f.Parameter.Contains("門檻") && f.Before == "40" && f.After == "80"))
            {
                throw new InvalidDataException("配方版本視窗未顯示真實參數差異。");
            }
            dialog._query.Text = "門檻";

            if(dialog._differences.Count != 1 || dialog._fields.Count != 1)
            {
                throw new InvalidDataException("配方版本視窗關鍵字篩選錯誤。");
            }

            if(dialog.LoadVersion(first.Recipe.Version).Hash != first.Hash)
            {
                throw new InvalidDataException("配方版本視窗快照不符。");
            }
            using var bitmap = new Bitmap(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bitmap, dialog.ClientRectangle);
        }

        private sealed record VersionChoice(int Version, string Name)
        {
            public override string ToString() => $"v{Version} · {Name}";
        }
    }
}
