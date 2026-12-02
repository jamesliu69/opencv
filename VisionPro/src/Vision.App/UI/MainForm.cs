using System.Diagnostics;
using System.Globalization;
using VisionPro.Security;
using VisionPro.UI;

namespace VisionPro
{
    internal sealed partial class MainForm : Form, IMessageFilter
    {
        private const    string                       ImageFilter      = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm|所有檔案|*.*";
        private const    int                          HistoryPageSize  = 200;
        private const    int                          ToolHistoryLimit = 50;
        private readonly AutoBackupCoordinator        _autoBackup;
        /// <summary>校正綁定下拉選單各項目對應的校正參照；索引 0 固定為「無」。</summary>
        private readonly List<CalibrationReference?>  _calibrationItems = [null];
        private readonly CalibrationRepository        _calibrations;
        /// <summary>依資料根目錄保存各 Recipe 的 SPC XML 規格。</summary>
        private readonly CapabilitySpecificationStore _capabilitySpecifications;
        private readonly string                       _dataRoot;

        private readonly List<Control> _engineInputs = [];

        private readonly List<InspectionRecord>  _history = [];
        private readonly HistoryReviewService    _historyReview;
        /// <summary>同步歷史紀錄、原圖及離線重檢的雙視窗。</summary>
        private readonly InspectionView          _historyView;
        private readonly LicensePolicy           _license;
        private readonly StorageMaintenanceStore _maintenanceStore;
        private readonly MesProductionOutbox     _mesOutbox;
        private readonly OcrDataRepository       _ocrData;
        private readonly List<Control>           _productionInputs = [];
        /// <summary>同步離線生產的全圖、局部放大與結果區域選取。</summary>
        private readonly InspectionView          _productionView;
        private readonly RecipePackage           _recipePackage;

        private readonly RecipeRepository       _recipes;
        private readonly ResultRepository       _results;
        private readonly Runtime                _runtime;
        private readonly SecurityStore          _security;
        private readonly List<InspectionTool[]> _toolRedo = [];
        private readonly List<InspectionTool[]> _toolUndo = [];
        private readonly List<InspectionTool>   _tools    = [];

        private ResultRepository.Filter _appliedFilter = new();
        private bool                    _autoSavePending;
        private bool                    _calibrationsListed;
        /// <summary>標記工程畫布目前呈現的工具，供切換工具時重設 ROI 選取索引。</summary>
        private Guid?                   _canvasToolId;
        private bool                    _closeRequested;
        private bool                    _dirty;
        private string?                 _draftBaselineHash;
        private long                    _draftEditTimestamp;

        /// <summary>記錄目前是否以所在螢幕的完整邊界無框顯示。</summary>
        private bool                        _fullscreen;
        private byte[]?                     _golden;
        private ResultRepository.Aggregate? _historyCounts;
        private bool                        _historyHasMore, _historyQueryActive, _loadingHistory;
        private int                         _historyOffset;

        private bool                        _inputSeen;
        private CancellationTokenSource?    _job;
        /// <summary>目前登入工作階段所管理長作業的取消來源；切換或失效時會替換並取消。</summary>
        private CancellationTokenSource     _sessionOperations = new();
        /// <summary>避免表單重複釋放時再次取消已釋放的工作階段權杖來源。</summary>
        private bool                        _sessionOperationsDisposed;
        private long                        _lastAutoBackupCheck;
        private StorageCapacityLevel?       _lastCapacityLevel;
        private long                        _lastCpuTimestamp;
        private double?                     _lastCycleMs;
        private TimeSpan                    _lastProcessorTime;
        /// <summary>目前生產結果對應的已保存 Request ID，供歷史精確查詢。</summary>
        private Guid?                       _lastProductionRequestId;
        private bool                        _loading;
        private TaskCompletionSource<bool>? _pauseGate;
        private string?                     _previewSource;
        /// <summary>退出全螢幕時還原的框線樣式。</summary>
        private FormBorderStyle             _previousBorderStyle;
        /// <summary>退出全螢幕時還原的一般視窗位置與尺寸。</summary>
        private Rectangle                   _previousBounds;
        /// <summary>記錄一般視窗最小尺寸所使用的 DPI，供跨螢幕還原時換算。</summary>
        private int                         _previousDpi;
        /// <summary>退出全螢幕時還原的一般視窗最小尺寸。</summary>
        private Size                        _previousMinimumSize;
        /// <summary>退出全螢幕時還原的視窗狀態、框線、位置與最小尺寸。</summary>
        private FormWindowState             _previousWindowState;
        private bool                        _productionJob;

        private Recipe       _recipe = NewRecipe();
        private bool         _refreshingCalibrations;
        private AuthSession? _session;
        private Guid?        _toolDragId;
        private Point?       _toolDragStart;

        /// <summary>初始化資料服務、主畫面與雙視窗操作；SPC 規格延後載入。</summary>
        internal MainForm(string dataRoot, SecurityStore security, AuthSession session, LicensePolicy license)
        {
            _license = license;
            InitializeComponent();
            _productionView = new InspectionView(this, _productionImage, _productionDetailImage, _productionFinding, _productionDetailHint);
            _historyView    = new InspectionView(this, _historyImage,    _historyDetailImage,    _historyFinding,    _historyDetailHint);

            _productionHistoryButton.Click += async (_, _) =>
            {
                try
                {
                    await OpenProductionHistoryAsync();
                }
                catch(Exception ex)
                {
                    ReportError(ex);
                }
            };
            Text      = "VisionPro | AOI 檢測工作台 | " + _license.Display;
            _security = security;
            _session  = session;
            _security.Require(_session, SecurityPermission.View);
            string            root   = _dataRoot = Path.GetFullPath(dataRoot);
            AiModelRepository models = new(Path.Combine(root, "AI"));
            _ocrData                  = new OcrDataRepository(Path.Combine(root,     "OCR"));
            _calibrations             = new CalibrationRepository(Path.Combine(root, "Calibration"));
            _recipes                  = new RecipeRepository(Path.Combine(root,      "Recipes"), models, _ocrData, _calibrations);
            _recipePackage            = new RecipePackage(_recipes, models, _ocrData);
            _maintenanceStore         = new StorageMaintenanceStore(root);
            _autoBackup               = new AutoBackupCoordinator(_maintenanceStore);
            _results                  = new ResultRepository(Path.Combine(root, "Results"), _maintenanceStore.Load);
            _capabilitySpecifications = new CapabilitySpecificationStore(root);
            _mesOutbox                = new MesProductionOutbox(root, _results);
            _runtime                  = new Runtime(_results, models, _mesOutbox, _ocrData);
            _historyReview            = new HistoryReviewService(_results, _recipes, _runtime);
            _engineInputs.AddRange([_loadDraftButton, _editCopyButton, _newRecipeButton, _wizardButton, _saveDraftButton, _publishButton, _loadPreviewButton, _loadGoldenButton, _clearGoldenButton, _importRecipeButton, _exportRecipeButton, _restoreRecipeButton, _addToolButton, _editToolButton, _removeToolButton, _moveUpButton, _moveDownButton, _wholeImageButton, _previewButton, _drafts, _enginePublished, _product, _part, _calibrationReference, _toolGrid]);
            _productionInputs.AddRange([_productionRecipes, _serial, _lot, _timeout, _inspectFileButton, _inspectFolderButton, _loopbackButton, _refreshRecipesButton]);
            _engineInputs.Add(_calibrationButton);
            _engineInputs.Add(_cameraButton);
            _engineInputs.Add(_acquisitionRequirementsButton);
            _engineInputs.Add(_aiModelsButton);
            _engineInputs.Add(_ocrDataButton);
            _engineInputs.Add(_planarCalibrationButton);
            _engineInputs.Add(_detachPlanarButton);
            _engineInputs.Add(_flowEditorButton);
            _engineInputs.Add(_subflowButton);

            _engineInputs.AddRange([
                _copyToolButton, _undoToolButton, _redoToolButton, _previewThroughButton, _previewSingleButton, _geometricRoiButton,
                _copyRecipeButton, _compareRecipeButton, _autoSaveDraft, _toolPreviewStage,
            ]);
            _productionInputs.Add(_modbusButton);
            _productionInputs.Add(_serialPortButton);
            _productionInputs.Add(_opcUaButton);
            _productionInputs.Add(_inspectSimulatorButton);
            _historyStatus.Items.Add("全部判定");

            foreach(InspectionStatus status in Enum.GetValues<InspectionStatus>())
            {
                _historyStatus.Items.Add(status);
            }
            _historyStatus.SelectedIndex = 0;
            _historyRecipe.Items.Add("全部配方");
            _historyRecipe.SelectedIndex = 0;
            LoadRecipe(_recipe, null);
            _product.TextChanged += (_, _) => MarkDirty();
            _part.TextChanged    += (_, _) => MarkDirty();
            _calibrationReference.Items.Add("無");
            _calibrationReference.SelectedIndex        =  0;
            _calibrationReference.SelectedIndexChanged += (_,        _) => CalibrationBindingChanged();
            _calibrationReference.DropDown             += (_,        _) => Safe(() => RefreshCalibrationBindings(_recipe.CalibrationReference, _recipe.Calibration));
            _engineImage.RegionDrawn                   += (roiIndex, region) => Safe(() => SetSelectedRegion(roiIndex, region));
            _toolGrid.SelectionChanged                 += (_,        _) => ShowSelectedRegion();

            _toolGrid.CellDoubleClick += (_, e) =>
            {
                if(e.RowIndex >= 0)
                {
                    Safe(EditTool);
                }
            };
            _toolGrid.AllowDrop =  true;
            _toolGrid.MouseDown += ToolGridMouseDown;
            _toolGrid.MouseMove += ToolGridMouseMove;
            _toolGrid.DragOver  += ToolGridDragOver;
            _toolGrid.DragDrop  += ToolGridDragDrop;
            _previewStop.Click  += (_, _) => _job?.Cancel();
            _batchStop.Click    += (_, _) => _job?.Cancel();

            _recover.Click += async (_, _) =>
            {
                _recover.Enabled = false;

                try
                {
                    Require(SecurityPermission.Inspect);
                    Audit("runtime-recover", "runtime", "requested");
                    await Task.Run(_runtime.Recover);
                    _batchInfo.Text = "待命";
                    SetFooter("檢測資料檔及原生影像核心健檢通過。");
                }
                catch(Exception ex)
                {
                    ReportError(ex);
                }
                finally
                {
                    UpdateBusy();
                }
            };

            _historyGrid.SelectionChanged += (_, _) =>
            {
                if(!_loadingHistory)
                {
                    Safe(() => ShowHistorySelection(false));
                }
            };
            _sessionButton.Click += (_, _) => Safe(ChangeSession);

            _usersButton.Click += (_, _) => Safe(() =>
            {
                Require(SecurityPermission.ManageUsers);
                SecurityDialogs.ManageUsers(this, _security, _session!);
                CheckSession();
            });

            _sessionTimer.Tick += async (_, _) =>
            {
                Safe(() =>
                {
                    CheckSession();
                    UpdateSystemStatus();
                    TryAutoSaveDraft();
                });

                try
                {
                    await TryAutoBackupAsync();
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {
                    ReportError(ex);
                }
            };

            Shown += (_, _) => Safe(() =>
            {
                Application.AddMessageFilter(this);
                _sessionTimer.Start();
                RefreshRecipes();
                RefreshHistory();
                ApplySession();
                SetFooter("離線模式 · 僅讀取影像檔案");
                UpdateSystemStatus();
            });
            UpdateBusy();
        }

        /// <summary>工程操作的確認和子視窗隨設定視窗置頂，其他入口仍以主視窗為父視窗。</summary>
        private Form EngineeringDialogOwner { get => _engineeringDialog.Visible ? _engineeringDialog : this; }

        public bool PreFilterMessage(ref Message message)
        {
            if(message.Msg is 0x0100 or 0x0104 or 0x0200 or 0x0201 or 0x0204 or 0x020A)
            {
                _inputSeen = true;
            }
            return false;
        }

        private static Recipe NewRecipe() => new(Guid.NewGuid(), 1, "", "", []);

        private ImageCanvas CurrentEngineCanvas() => _engineViews.SelectedIndex == 0 ? _engineImage : _previewImage;

        private void _loadDraftButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            LoadChoice(_drafts, true);
        });

        private void _editCopyButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            LoadChoice(_enginePublished, false);
        });

        private void _newRecipeButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            NewDraft();
        });

        private void _copyRecipeButton_Click(object? sender, EventArgs e) => Safe(CopyRecipe);

        private void _compareRecipeButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                return;
            }
            RecipeSummary selected = SelectedRecipe(_enginePublished) ?? throw new InvalidOperationException("請選擇已發佈配方。");
            ShowRecipeReview(_recipes.LoadPublishedForArchive(selected.Id, selected.Version));
        });

        private void _wizardButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            RunWizard();
        });

        private void _saveDraftButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            SaveDraft();
        });

        private void _publishButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            Publish();
        });

        private void _loadPreviewButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            LoadPreviewImage();
        });

        private void _loadGoldenButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            LoadGolden();
        });

        private void _clearGoldenButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            ClearGolden();
        });

        private void _importRecipeButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            ImportRecipe();
        });

        private void _exportRecipeButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            ExportRecipe();
        });

        private void _restoreRecipeButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            RestoreRecipe();
        });

        private void _calibrationButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);
            AuthSession             session  = _session!;
            using CalibrationDialog dialog   = new(_dataRoot, session.Username, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.EditRecipes), allowRecipeBinding: true);
            DialogResult            decision = dialog.ShowDialog(EngineeringDialogOwner);
            RefreshCalibrationBindings(_recipe.CalibrationReference, _recipe.Calibration);

            if(decision != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            CalibrationVersion? calibration = dialog.RecipeCalibration;
            ApplyCalibrationBinding(calibration is null ? null : new CalibrationReference(calibration.Id, calibration.Version), calibration);
        });

        private void ApplyCalibrationBinding(CalibrationReference? reference, CalibrationVersion? calibration)
        {
            AuthSession session = _session!;

            // 校正會改變影像座標系統，要求重新載入影像及檢查 ROI，避免顯示原座標。
            if(_golden is not null)
            {
                using VisionImage original = NativeInspector.Open(_golden);
                calibration?.RequireApplicable(original, DateTimeOffset.UtcNow);
            }
            CalibrationVersion? prior = _recipe.Calibration;

            if(prior is null && _recipe.CalibrationReference is { } oldReference)
            {
                try
                {
                    prior = ResolveCalibration(oldReference);
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    /* 舊參照失效時必須允許解除或重新綁定。 */
                }
            }
            bool planeChanged = prior is null != calibration is null || (prior is not null && calibration is not null && PlanarCalibrationRepository.Hash(CalibrationRepository.Payload(prior)) != PlanarCalibrationRepository.Hash(CalibrationRepository.Payload(calibration))) || (_recipe.CalibrationReference is not null && prior is null);
            _recipe = _recipe with { CalibrationReference = reference, Calibration = calibration, PlanarCalibration = planeChanged ? null : _recipe.PlanarCalibration };
            RefreshCalibrationBindings(reference, calibration);
            _previewSource = null;
            _engineImage.SetImage(null);
            _previewImage.SetImage(null);
            _engineResult.Clear();
            _sourceLabel.Text = "請重新載入測試影像並確認所有 ROI。";
            MarkDirty();
            _security.Audit(session, "RecipeCalibration", _recipe.Id.ToString("N"), calibration is null ? "Detached" : $"{calibration.Id:N}/v{calibration.Version}");
            SetFooter((calibration is null ? "已解除校正，請重新確認 ROI。" : $"已套用 {calibration.Name} v{calibration.Version}，請重新確認 ROI。") + (planeChanged ? " 平面 mm 校正需重新綁定。" : ""));
        }

        private void _addToolButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            AddTool();
        });

        private void _planarCalibrationButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測。");
            }
            byte[]              bytes     = _previewSource is not null ? Runtime.ReadImageBytes(_previewSource) : _golden ?? throw new InvalidOperationException("請先載入平面校正影像或基準圖，確認影像尺寸及座標。");
            using VisionImage   image     = NativeInspector.Open(bytes);
            DateTimeOffset      now       = DateTimeOffset.UtcNow;
            CalibrationVersion? intrinsic = EffectiveCalibration(_recipe);
            intrinsic?.RequireApplicable(image, now);
            PlanarImagePlane              plane      = intrinsic is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted;
            string                        identity   = intrinsic is null ? _recipe.PlanarCalibration?.PlaneIdentity ?? "" : PlanarCalibrationRepository.Hash(CalibrationRepository.Payload(intrinsic));
            AuthSession                   session    = _session!;
            PlanarCalibrationRepository   repository = new(Path.Combine(_dataRoot, "PlanarCalibration"));
            using PlanarCalibrationDialog dialog     = new(repository, session.Username, image.Width, image.Height, plane, identity, _recipe.PlanarCalibration?.Id, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.EditRecipes));

            if(dialog.ShowDialog(EngineeringDialogOwner) != DialogResult.OK || dialog.SelectedVersion is not { } planar)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            _recipe = _recipe with { PlanarCalibration = planar };
            MarkDirty();
            UpdateBusy();
            _security.Audit(session, "RecipePlanarCalibration", _recipe.Id.ToString("N"), $"{planar.Id:N}/v{planar.Version}");
            SetFooter($"已綁定 {planar.Name} v{planar.Version}；校正凸包外禁止 mm 量測。");
        });

        private void _detachPlanarButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測。");
            }
            _recipe = _recipe with { PlanarCalibration = null };
            MarkDirty();
            UpdateBusy();
            Audit("recipe-planar-calibration", _recipe.Id.ToString("N"), "detached");
            SetFooter("已解除平面校正；設定 mm 的工具需重新綁定校正才可發布。");
        });

        private void _editToolButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            EditTool();
        });

        private void _removeToolButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            RemoveTool();
        });

        private void _moveUpButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            MoveTool(-1);
        });

        private void _moveDownButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            MoveTool(1);
        });

        private void _wholeImageButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);
            SetSelectedRegion(null);
        });

        private void _geometricRoiButton_Click(object? sender, EventArgs e) => Safe(EditGeometricRoi);

        private void _flowEditorButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                return;
            }
            using FlowEditorDialog dialog = new(Snapshot());

            if(dialog.ShowDialog(EngineeringDialogOwner) != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            _recipe = _recipe with { FlowParallelism = dialog.Value.FlowParallelism };
            int selected = SelectedToolIndex();
            _tools.Clear();
            _tools.AddRange(dialog.Value.Tools);
            _toolUndo.Clear();
            _toolRedo.Clear();
            RefreshToolGrid(selected);
            MarkDirty();
            SetFooter(_recipe.FlowParallelism.HasValue ? "DAG 依賴、輸入及分支已套用；請預覽及驗證後發佈。" : "已切換線性流程；請預覽及驗證後發佈。");
        });

        private void _subflowButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                return;
            }
            AuthSession                 session = _session!;
            using SubflowTemplateDialog dialog  = new(_dataRoot, Snapshot(), _golden, session.Username, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.EditRecipes));

            if(dialog.ShowDialog(EngineeringDialogOwner) != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            _recipe = _recipe with { FlowParallelism = dialog.Value.FlowParallelism };
            _tools.Clear();
            _tools.AddRange(dialog.Value.Tools);
            _toolUndo.Clear();
            _toolRedo.Clear();
            RefreshToolGrid(_tools.Count - 1);
            MarkDirty();
            _security.Audit(session, "InsertSubflow", _recipe.Id.ToString("N"), "展開獨立 DAG 工具");
            SetFooter("子流程已展開至草稿，請預覽並驗證後發佈。");
        });

        private void _engineFitButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            CurrentEngineCanvas().FitImage();
        });

        private void _engineActualButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            CurrentEngineCanvas().ActualSize();
        });

        private void _histogramButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);

            if(_job is not null)
            {
                return;
            }
            using VisionImage image    = CurrentEngineCanvas().RetainNativeImage() ?? throw new InvalidOperationException("請先載入具備原始像素資料的影像。");
            InspectionTool?   selected = _engineViews.SelectedIndex == 0 && SelectedToolIndex() >= 0 ? _tools[SelectedToolIndex()] : null;

            if(selected?.Shapes is not null)
            {
                throw new InvalidOperationException("幾何 ROI 直方圖尚未支援遮罩；請選擇矩形 ROI 或全幅影像。");
            }
            Roi?                  roi    = selected?.Region;
            using HistogramDialog dialog = new(image, roi);
            dialog.ShowDialog(EngineeringDialogOwner);
        });

        private void _imageGeometryButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                return;
            }
            using VisionImage?        image  = CurrentEngineCanvas().RetainNativeImage();
            using ImageGeometryDialog dialog = new(image);
            dialog.ShowDialog(EngineeringDialogOwner);
        });

        private async void _previewButton_Click(object? sender, EventArgs e)
        {
            try
            {
                Require(SecurityPermission.View);
                Require(SecurityPermission.EditRecipes);
                await PreviewAsync();
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private async void _previewThroughButton_Click(object? sender, EventArgs e)
        {
            try
            {
                await PreviewSelectedAsync(single: false);
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private async void _previewSingleButton_Click(object? sender, EventArgs e)
        {
            try
            {
                await PreviewSelectedAsync(single: true);
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private void _copyToolButton_Click(object? sender, EventArgs e) => Safe(CopySelectedTool);
        private void _undoToolButton_Click(object? sender, EventArgs e) => Safe(() => RestoreToolEdit(_toolUndo, _toolRedo));
        private void _redoToolButton_Click(object? sender, EventArgs e) => Safe(() => RestoreToolEdit(_toolRedo, _toolUndo));

        private void _refreshRecipesButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            RefreshRecipes();
        });

        private async void _inspectFileButton_Click(object? sender, EventArgs e)
        {
            try
            {
                Require(SecurityPermission.View);
                await SelectProductionAsync(false);
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private async void _inspectFolderButton_Click(object? sender, EventArgs e)
        {
            try
            {
                Require(SecurityPermission.View);
                await SelectProductionAsync(true);
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private async void _inspectSimulatorButton_Click(object? sender, EventArgs e)
        {
            try
            {
                Require(SecurityPermission.Inspect);
                _license.Require(LicenseFeature.Camera);

                if(_job is not null || _runtime.State != RuntimeState.Ready)
                {
                    throw new InvalidOperationException("執行核心未就緒。");
                }
                RecipeSummary  selected = SelectedRecipe(_productionRecipes)        ?? throw new InvalidOperationException("請先選擇已發佈配方。");
                CameraSettings settings = new CameraSettingsStore(_dataRoot).Load() ?? throw new InvalidOperationException("請先於工程模式設定模擬相機。");

                if(settings.Mode is not (CameraMode.SimulatorFile or CameraMode.SimulatorFolder))
                {
                    throw new InvalidOperationException("量產僅允許明確設定的離線模擬來源；Windows Preview 非正式硬觸發來源。");
                }
                PublishedRecipe                   recipe = _recipes.LoadPublished(selected.Id, selected.Version);
                await using SimulatorCameraDevice device = new(settings);
                await RunProductionAsync(recipe, device, [], _serial.Text.Trim(), _lot.Text.Trim(), TimeSpan.FromSeconds((double)_timeout.Value));
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private void _loopbackButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            OpenLoopback();
        });

        private void _modbusButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.Inspect);
            _license.Require(LicenseFeature.Communication);

            if(_runtime.State != RuntimeState.Ready || _job is not null)
            {
                throw new InvalidOperationException("目前執行核心無法開始新的離線服務。");
            }
            RecipeSummary   selected = SelectedRecipe(_productionRecipes) ?? throw new InvalidOperationException("請先選擇已發佈配方。");
            PublishedRecipe recipe   = _recipes.LoadPublished(selected.Id, selected.Version);
            AuthSession     session  = _session!;

            // 每個不可變配方版本具有獨立且固定的本機站別日誌。
            string                     journal = Path.Combine(_dataRoot, "Recovery", "Modbus", selected.Id.ToString("N"), selected.Version.ToString(CultureInfo.InvariantCulture));
            using ModbusLoopbackDialog dialog  = new(journal, recipe, _runtime, TimeSpan.FromSeconds((double)_timeout.Value), () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.Communication) && _license.Allows(LicenseFeature.Inspect) && _security.IsAuthorized(session, SecurityPermission.Inspect), (action, target, outcome) => _security.Audit(session, action, target, outcome), session.Username);
            dialog.ShowDialog(this);
            UpdateBusy();

            if(_session is not null)
            {
                RefreshHistory();
            }
        });

        private void _productionFitButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            _productionImage.FitImage();
        });

        /// <summary>開啟具目前配方及權限檢查的 Serial 設定與連線對話框。</summary>
        private void _serialPortButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);
            Require(SecurityPermission.Inspect);
            _license.Require(LicenseFeature.Communication);

            if(_job is not null || _runtime.State != RuntimeState.Ready)
            {
                throw new InvalidOperationException("目前執行核心無法開始新的 Serial 工作階段。");
            }
            RecipeSummary?   selected = SelectedRecipe(_productionRecipes);
            PublishedRecipe? recipe   = selected is null ? null : _recipes.LoadPublished(selected.Id, selected.Version);
            AuthSession      session  = _session!;
            BeginJob();

            try
            {
                using SerialDialog dialog = new(_dataRoot, recipe, _runtime, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.EditRecipes) && _license.Allows(LicenseFeature.Inspect) && _license.Allows(LicenseFeature.Communication) && _security.IsAuthorized(session, SecurityPermission.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.Inspect), (action, target, outcome) => _security.Audit(session, action, target, outcome));
                dialog.ShowDialog(this);
            }
            finally
            {
                EndJob();
            }

            if(_session is not null)
            {
                RefreshHistory();
            }
        });

        private void _productionActualButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            _productionImage.ActualSize();
        });

        private void _opcUaButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.Inspect);
            _license.Require(LicenseFeature.Communication);

            if(_job is not null || _runtime.State != RuntimeState.Ready)
            {
                throw new InvalidOperationException("目前執行核心無法開始 OPC UA 離線模擬。");
            }
            RecipeSummary   selected = SelectedRecipe(_productionRecipes) ?? throw new InvalidOperationException("請先選擇已發布配方。");
            PublishedRecipe recipe   = _recipes.LoadPublished(selected.Id, selected.Version);
            AuthSession     session  = _session!;
            string          journal  = Path.Combine(_dataRoot, "Recovery", "OpcUa", selected.Id.ToString("N"), selected.Version.ToString(CultureInfo.InvariantCulture));
            BeginJob();

            try
            {
                using OpcUaLoopbackDialog dialog = new(journal, recipe, _runtime, TimeSpan.FromSeconds((double)_timeout.Value), () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.Communication) && _license.Allows(LicenseFeature.Inspect) && _security.IsAuthorized(session, SecurityPermission.Inspect), (action, target, outcome) => _security.Audit(session, action, target, outcome), session.Username);
                dialog.ShowDialog(this);
            }
            finally
            {
                EndJob();
            }

            if(_session is not null)
            {
                RefreshHistory();
            }
        });

        private void _multiCameraButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);

            if(_job is not null || _runtime.State != RuntimeState.Ready)
            {
                throw new InvalidOperationException("請先停止檢測與資料維護作業。");
            }
            AuthSession session = _session!;
            bool CanView() => ReferenceEquals(_session, session) && _license.IsValid && _security.IsAuthorized(session, SecurityPermission.View);
            BeginJob();

            try
            {
                using MultiCameraGroupDialog dialog = new(_dataRoot, _recipes, session.Username, () => CanView() && _license.Allows(LicenseFeature.Inspect) && _security.IsAuthorized(session, SecurityPermission.Inspect), CanView, () => CanView() && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers));
                dialog.ShowDialog(this);
            }
            finally
            {
                EndJob();
            }
        });

        private void _queryHistoryButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            ApplyHistoryFilter();
        });

        private void _resetHistoryButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            ResetHistoryFilter();
        });

        private void _refreshHistoryButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            RefreshHistory();
        });

        private async void _historyPreviousButton_Click(object? sender, EventArgs e)
        {
            try
            {
                await RefreshHistoryAsync(_appliedFilter, Math.Max(0, _historyOffset - HistoryPageSize), recount: false);
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private async void _historyNextButton_Click(object? sender, EventArgs e)
        {
            try
            {
                if(_historyHasMore)
                {
                    await RefreshHistoryAsync(_appliedFilter, checked(_historyOffset + HistoryPageSize), recount: false);
                }
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private void _historyCancelButton_Click(object? sender, EventArgs e)
        {
            if(_historyQueryActive)
            {
                _job?.Cancel();
            }
        }

        private async void _historyRecipeButton_Click(object? sender, EventArgs e)
        {
            try
            {
                if(_job is not null)
                {
                    return;
                }
                InspectionRecord record = _historyGrid.CurrentRow?.Tag as InspectionRecord ?? throw new InvalidOperationException("請選擇歷史紀錄。");
                await LoadHistoryDetailsAsync(showGolden: false);
                Require(SecurityPermission.View);
                PublishedRecipe snapshot = _recipes.LoadPublishedForArchive(record.RecipeId, record.RecipeVersion);

                if(snapshot.Hash != record.RecipeHash)
                {
                    throw new InvalidDataException("歷史配方快照不符。");
                }
                ShowRecipeReview(snapshot);
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private async void _historyGoldenButton_Click(object? sender, EventArgs e)
        {
            try
            {
                await LoadHistoryDetailsAsync(showGolden: true);
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private async void _historyReplayButton_Click(object? sender, EventArgs e)
        {
            try
            {
                await ReplayHistoryAsync();
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private void _historyTimelineButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);

            if(_job is not null)
            {
                return;
            }
            InspectionRecord            record  = _historyGrid.CurrentRow?.Tag as InspectionRecord ?? throw new InvalidOperationException("請選擇歷史紀錄。");
            AuthSession                 session = _session!;
            using HistoryTimelineDialog dialog  = new(_dataRoot, record, category => ReferenceEquals(_session, session) && _license.IsValid && _security.IsAuthorized(session, category == "Audit" ? SecurityPermission.ManageUsers : SecurityPermission.View));
            dialog.ShowDialog(this);
        });

        private void _dataRootBackupButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.ManageUsers);

            if(_job is not null || _runtime.State != RuntimeState.Ready)
            {
                throw new InvalidOperationException("完整備份需停止所有檢測及通訊作業。");
            }
            AuthSession session = _session!;
            BeginJob();
            CancellationTokenSource? maintenance = _job;
            _sessionTimer.Stop();

            try
            {
                using BackupDialog dialog = new(_dataRoot, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers), () => ReferenceEquals(_job, maintenance) && _runtime.State == RuntimeState.Ready && maintenance?.IsCancellationRequested == false, (action, target, outcome) => _security.Audit(session, action, target, outcome), suspendLogging: AppLog.SuspendForBackup);
                dialog.ShowDialog(this);
            }
            finally
            {
                EndJob();

                if(!IsDisposed)
                {
                    _sessionTimer.Start();
                }
            }
        });

        private void _storageMaintenanceButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.ManageUsers);

            if(_job is not null || _runtime.State is not (RuntimeState.Ready or RuntimeState.Faulted))
            {
                throw new InvalidOperationException("請先停止所有檢測及通訊。");
            }
            AuthSession session = _session!;
            BeginJob();

            try
            {
                using StorageMaintenanceDialog dialog = new(_maintenanceStore, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers));

                if(dialog.ShowDialog(this) == DialogResult.OK)
                {
                    Audit("storage-maintenance", "settings", "success");
                    _lastAutoBackupCheck = 0;
                    UpdateSystemStatus();
                    SetFooter("已儲存容量及自動備份設定；不會自動刪除既有資料。");
                }
            }
            finally
            {
                EndJob();
            }
        });

        private void _logRetentionButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.ManageUsers);

            if(_job is not null || _runtime.State != RuntimeState.Ready)
            {
                throw new InvalidOperationException("Log 維護需停止所有檢測與通訊作業。");
            }
            AuthSession session = _session!;
            BeginJob();
            CancellationTokenSource? maintenance = _job;
            _sessionTimer.Stop();

            try
            {
                LogRetentionPolicyStore  store  = new(_dataRoot);
                using LogRetentionDialog dialog = new(store, new LogRetentionService(store), () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers), () => ReferenceEquals(_job, maintenance) && _runtime.State == RuntimeState.Ready && maintenance?.IsCancellationRequested == false, (action, target, outcome) => _security.Audit(session, action, target, outcome), AppLog.SuspendForBackup);
                dialog.ShowDialog(this);
            }
            finally
            {
                EndJob();

                if(!IsDisposed)
                {
                    _sessionTimer.Start();
                }
            }
        });

        private void _artifactRetentionButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.ManageUsers);

            if(_job is not null || _runtime.State != RuntimeState.Ready)
            {
                throw new InvalidOperationException("資料封存需停止所有檢測與通訊作業。");
            }
            AuthSession session = _session!;
            BeginJob();
            CancellationTokenSource? maintenance = _job;
            _sessionTimer.Stop();

            try
            {
                using ArtifactRetentionDialog dialog = new(_results, new ArtifactRetentionPolicyStore(_dataRoot), () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers), () => ReferenceEquals(_job, maintenance) && _runtime.State == RuntimeState.Ready && maintenance?.IsCancellationRequested == false, (action, target, outcome) => _security.Audit(session, action, target, outcome));
                dialog.ShowDialog(this);
            }
            finally
            {
                EndJob();

                if(!IsDisposed)
                {
                    _sessionTimer.Start();
                }
            }
        });

        private async Task TryAutoBackupAsync()
        {
            if(_job is not null || _closeRequested || _dirty || _runtime.State != RuntimeState.Ready || _session?.Role != SecurityRole.Administrator || ActiveForm != this || !AppLog.IsInitialized)
            {
                return;
            }

            if(_lastAutoBackupCheck != 0 && Stopwatch.GetElapsedTime(_lastAutoBackupCheck) < TimeSpan.FromSeconds(30))
            {
                return;
            }
            _lastAutoBackupCheck = Stopwatch.GetTimestamp();
            AuthSession session = _session!;
            bool Authorized() => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers);

            if(!Authorized() || !_autoBackup.IsDue)
            {
                return;
            }
            BeginJob();
            CancellationTokenSource maintenance = _job!;
            _sessionTimer.Stop();
            _rootLayout.Enabled = false;

            try
            {
                Audit("automatic-backup", "data-root", "requested");
                SetFooter("自動完整備份進行中；所有寫入作業已暫停，關閉視窗可取消。");
                AutoBackupStatus? result = await Task.Run(() => _autoBackup.TryRunDue(Authorized, () => new HostMaintenanceLease(), () => ReferenceEquals(_job, maintenance) && _runtime.State == RuntimeState.Ready && !maintenance.IsCancellationRequested, AppLog.SuspendForBackup, maintenance.Token));

                if(result is not null)
                {
                    if(Authorized())
                    {
                        _security.Audit(session, "automatic-backup", "data-root", result.Succeeded ? "success" : "failed");
                    }
                    SetFooter(result.Detail);

                    if(!result.Succeeded)
                    {
                        _footer.ForeColor = StatusColor(InspectionStatus.ERROR);
                    }
                }
            }
            finally
            {
                _rootLayout.Enabled = true;
                EndJob();

                if(!IsDisposed && !_closeRequested)
                {
                    _sessionTimer.Start();
                }
            }
        }

        private void _exportHistoryButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            ExportHistory();
        });

        private void _backupHistoryButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            BackupHistory();
        });

        private async void _restoreHistoryButton_Click(object? sender, EventArgs e)
        {
            try
            {
                await RestoreHistoryAsync();
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private void _batchPause_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.Inspect);

            if(!_productionJob || _job is null || _job.IsCancellationRequested)
            {
                return;
            }

            if(_pauseGate is null)
            {
                _pauseGate       = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _batchPause.Text = "繼續";
                SetFooter("已要求暫停；當前工件完成保存後暫停。");
            }
            else
            {
                TaskCompletionSource<bool> signal = _pauseGate;
                _pauseGate       = null;
                _batchPause.Text = "暫停";
                signal.TrySetResult(true);
                SetFooter("繼續檢測。");
            }
        });

        private async void _qualityReportButton_Click(object? sender, EventArgs e)
        {
            try
            {
                await ShowQualityAsync();
            }
            catch(OperationCanceledException)
            {
                SetFooter("品質報表已取消");
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private void _retentionButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.ManageUsers);

            if(_job is not null || _runtime.State != RuntimeState.Ready)
            {
                throw new InvalidOperationException("資料維護只允許於 Runtime Ready 且沒有執行中作業時操作。");
            }
            AuthSession           session = _session!;
            using RetentionDialog dialog  = new(_results, new RetentionPolicyStore(Path.Combine(_dataRoot, "Config")), () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers), (action, target, outcome) => _security.Audit(session, action, target, outcome));
            dialog.ShowDialog(this);
            RefreshHistory();
        });

        private void _mesButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);
            _license.Require(LicenseFeature.Communication);

            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測。");
            }
            AuthSession     session = _session!;
            using MesDialog dialog  = new(_dataRoot, _results, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.Communication) && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.EditRecipes), (action, target, outcome) => _security.Audit(session, action, target, outcome));
            dialog.ShowDialog(this);
        });

        private void _auditExportButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.ManageUsers);
            _license.Require(LicenseFeature.ExportResults);
            SetFooter("已匯出操作稽核：" + _security.ExportAuditCsv(_session!));
        });

        /// <summary>開啟資料維護視窗；備份、還原與清理的操作權限由視窗依目前 session 角色限制。</summary>
        private void _maintenanceButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.ManageUsers);

            if(_job is not null || _runtime.State != RuntimeState.Ready)
            {
                throw new InvalidOperationException("請先停止檢測與資料維護作業。");
            }
            AuthSession session = _session!;
            BeginJob();

            try
            {
                using MaintenanceDialog dialog = new(() => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers), retention => _security.CompactAudit(session, retention).ToString(), () => _security.AuditProtectionStatus);
                dialog.ShowDialog(this);
            }
            finally
            {
                EndJob();
            }

            if(_session is not null)
            {
                RefreshHistory();
            }
        });

        private void _logViewerButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            bool CanRead(string category) => _license.IsValid && _security.IsAuthorized(_session, category == "Audit" ? SecurityPermission.ManageUsers : SecurityPermission.View);
            using LogViewer dialog = new(_dataRoot, CanRead);
            dialog.ShowDialog(this);
        });

        private void _resultImageButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            ShowHistorySelection(false);
        });

        private void _originalImageButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            ShowHistorySelection(true);
        });

        private void _historyFitButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            _historyImage.FitImage();
        });

        private void _historyActualButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.View);
            _historyImage.ActualSize();
        });

        /// <summary>切換無框全螢幕與原本的視窗狀態。</summary>
        private void Fullscreen_Click(object? sender, EventArgs e) => SetFullscreen(!_fullscreen);

        /// <summary>在工作台所在螢幕的完整工作區開啟工程設定，保留草稿和工作台頁籤。</summary>
        private void EngineeringSettings_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                return;
            }
            Rectangle workArea = DialogSizing.WorkingAreaOverride ?? Screen.FromControl(this).WorkingArea;
            DialogSizing.Fit(_engineeringDialog, workArea);
            _engineeringDialog.Bounds = workArea;
            _engineeringDialog.ShowDialog(this);
        });

        /// <summary>預覽執行中維持設定視窗，讓操作員可取消預覽或查看結果。</summary>
        private void EngineeringDialog_FormClosing(object? sender, FormClosingEventArgs e)
        {
            if(e.CloseReason is not (CloseReason.UserClosing or CloseReason.None) || _job is null || !_engineeringSettingsButton.Visible || !_license.Allows(LicenseFeature.EditRecipes))
            {
                return;
            }
            e.Cancel = true;
            SetFooter("請先等待預覽完成或取消預覽，再返回工作台。");
        }

        /// <summary>以 F11 切換全螢幕，或以 Esc 還原視窗。</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if(keyData == Keys.F11 || (keyData == Keys.Escape && _fullscreen))
            {
                SetFullscreen(!_fullscreen);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>保留還原狀態，並讓無框視窗完整覆蓋目前螢幕。</summary>
        private void SetFullscreen(bool enabled)
        {
            if(_fullscreen == enabled)
            {
                return;
            }

            if(enabled)
            {
                Screen screen = Screen.FromControl(this);
                _previousWindowState = WindowState;
                _previousBorderStyle = FormBorderStyle;
                _previousBounds      = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                _previousMinimumSize = MinimumSize;
                _previousDpi         = DeviceDpi;
                WindowState          = FormWindowState.Normal;
                FormBorderStyle      = FormBorderStyle.None;
                MinimumSize          = Size.Empty;
                Bounds               = screen.Bounds;
            }
            else
            {
                _fullscreen     = false;
                WindowState     = FormWindowState.Normal;
                FormBorderStyle = _previousBorderStyle;
                Bounds          = _previousBounds;
                MinimumSize     = new Size((int)Math.Round((double)_previousMinimumSize.Width * DeviceDpi / _previousDpi), (int)Math.Round((double)_previousMinimumSize.Height * DeviceDpi / _previousDpi));
                WindowState     = _previousWindowState;
            }
            _fullscreen            = enabled;
            _fullscreenButton.Text = enabled ? "離開全螢幕 (Esc)" : "全螢幕 (F11)";
        }

        /// <summary>第一次顯示前依 Windows 選定的螢幕進入無框全螢幕。</summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            SetFullscreen(true);
        }

        /// <summary>跨螢幕移動時，讓無框工作台重新覆蓋目的螢幕。</summary>
        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);

            if(_fullscreen)
            {
                Bounds = Screen.FromControl(this).Bounds;
            }
        }

        /// <summary>套用目的螢幕 DPI 後重新對齊實際螢幕邊界。</summary>
        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);

            if(_fullscreen)
            {
                Bounds = Screen.FromControl(this).Bounds;
            }
        }

        private void Safe(Action action)
        {
            try
            {
                action();
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        /// <summary>記錄操作錯誤並在狀態列提示。</summary>
        private void ReportError(Exception ex)
        {
            AppLog.For("Alarm", nameof(MainForm), "UI_ERROR").Error(ex, "操作失敗");
            SetFooter("錯誤：" + ex.Message, StatusColor(InspectionStatus.ERROR));
        }

        /// <summary>更新工作台操作訊息，以及開啟中的設定視窗提示。</summary>
        private void SetFooter(string text, Color? foreground = null)
        {
            _footer.ForeColor = foreground ?? StatusColor(InspectionStatus.NOT_INSPECTED);
            _footer.Text      = "  " + text;

            if(_engineeringDialog.Visible)
            {
                _engineeringStatus.ForeColor = _footer.ForeColor;
                _engineeringStatus.Text      = _footer.Text;
            }
        }

        /// <summary>更新系統狀態列及可辨識的設備或容量警示。</summary>
        private void UpdateSystemStatus()
        {
            using Process process = Process.GetCurrentProcess();
            long          now     = Stopwatch.GetTimestamp();
            TimeSpan      cpu     = process.TotalProcessorTime;
            double?       percent = _lastCpuTimestamp == 0 ? null : Math.Clamp((cpu - _lastProcessorTime).TotalSeconds / Math.Max(0.001, Stopwatch.GetElapsedTime(_lastCpuTimestamp, now).TotalSeconds) / Environment.ProcessorCount * 100, 0, 100);
            _lastCpuTimestamp  = now;
            _lastProcessorTime = cpu;
            RecipeSummary?       recipe        = SelectedRecipe(_productionRecipes);
            string               cycle         = _lastCycleMs is double ms ? $"{ms:F1} ms" : "—";
            StorageCapacityLevel capacityLevel = StorageCapacityLevel.Unknown;
            string               disk;

            try
            {
                StorageCapacity capacity = _results.Capacity;
                capacityLevel = capacity.Level;
                disk          = capacity.FreeBytes is long free ? $"{free / (1024d * 1024 * 1024):F1} GiB" : "未知";
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                disk = "容量設定異常";
            }

            if(_lastCapacityLevel != capacityLevel)
            {
                _lastCapacityLevel = capacityLevel;

                if(capacityLevel != StorageCapacityLevel.Normal)
                {
                    AppLog.For("Alarm", nameof(MainForm), "STORAGE_CAPACITY").Warning("磁碟容量狀態 {Level}", capacityLevel);
                }
            }

            disk += capacityLevel switch
                    {
                        StorageCapacityLevel.Warning  => "（預警）",
                        StorageCapacityLevel.Critical => "（不足）",
                        StorageCapacityLevel.Unknown  => "（禁止接收新工件）",
                        var _                         => "",
                    };
            string cpuText = percent is double usage ? $"{usage:F1}%" : "—";
            _systemStatus.Text = $"相機：離線檔案 | PLC/MES：未連接 | Runtime：{_runtime.State} | Recipe：{(recipe is null ? "—" : $"v{recipe.Version}")} | Cycle：{cycle} | 程序 CPU：{cpuText} | RAM：{process.WorkingSet64 / (1024d * 1024):F0} MiB | 磁碟：{disk} | {DateTime.Now:HH:mm:ss}";

            if(AppLog.WriteFailures != 0)
            {
                _systemStatus.Text += $" | Log 寫入異常：{AppLog.WriteFailures}";
            }
            _systemStatus.ForeColor = AppLog.WriteFailures != 0 || _runtime.State == RuntimeState.Faulted || capacityLevel is StorageCapacityLevel.Critical or StorageCapacityLevel.Unknown ? StatusColor(InspectionStatus.ERROR) : capacityLevel == StorageCapacityLevel.Warning ? StatusColor(InspectionStatus.TIMEOUT) : StatusColor(InspectionStatus.NOT_INSPECTED);
        }

        private void Require(SecurityPermission permission)
        {
            _security.Require(_session, permission);
            _license.RequireValid();

            if(permission == SecurityPermission.Inspect)
            {
                _license.Require(LicenseFeature.Inspect);
            }

            if(permission == SecurityPermission.EditRecipes)
            {
                _license.Require(LicenseFeature.EditRecipes);
            }

            if(permission == SecurityPermission.ManageUsers)
            {
                _license.Require(LicenseFeature.UserManagement);
            }
        }

        private void Audit(string action, string target, string outcome)
        {
            if(_session is null)
            {
                throw new UnauthorizedAccessException("請先登入。");
            }
            _security.Audit(_session, action, target, outcome);
        }

        /// <summary>更新授權與登入狀態；管理員工作階段失效時取消其長作業並切回內建 user。</summary>
        private void CheckSession()
        {
            bool touch = _inputSeen;
            _inputSeen = false;

            if(!_license.IsValid)
            {
                // Allow the accepted workpiece to finish; new work is rejected at cycle boundaries.
                Text = "VisionPro | " + _license.Display;
                SetFooter("授權失效；不再接受新工件或設定變更。請更新授權後重新啟動。");
                UpdateBusy();
            }

            if(_session is not null && !_security.IsAuthorized(_session, SecurityPermission.View, touch))
            {
                CancelSessionOperations();
                _session = null;
                _job?.Cancel();
                ClearLockedData();

                try
                {
                    _session = _security.StartUserSession();
                }
                finally
                {
                    ApplySession();
                }
                RefreshRecipes();
                RefreshHistory();
                SetFooter("登入已失效，已切回 user。");
            }
        }

        /// <summary>取消舊工作階段的長作業並建立供新工作階段使用的取消來源；舊來源仍可能被執行中的作業持有，因此只取消不立即釋放。</summary>
        private void CancelSessionOperations()
        {
            CancellationTokenSource previous = _sessionOperations;
            _sessionOperations = new CancellationTokenSource();
            previous.Cancel();
        }

        /// <summary>清除身分失效時的配方、檢測畫布及歷史查詢內容。</summary>
        private void ClearLockedData()
        {
            LoadRecipe(NewRecipe(), null);
            _previewSource    = null;
            _sourceLabel.Text = "測試影像：未設定";
            _engineImage.SetImage(null);
            ClearProductionResult();
            _productionStatus.Text      = "待命";
            _productionStatus.ForeColor = _batchInfo.ForeColor;
            _productionStatus.BackColor = Color.LemonChiffon;
            _batchInfo.Text             = "待命";
            _historyView.Clear();
            _historyImageTitle.Text = "全圖";
            _historyDetails.Clear();
            _history.Clear();
            _historyGrid.Rows.Clear();
            _historySerial.Clear();
            _historyLot.Clear();
            _historyRequest.Clear();
            _historyCamera.Clear();
            _historyRecipe.SelectedIndex = _historyRecipe.Items.Count > 0 ? 0 : -1;
            _historyFrom.Checked         = _historyTo.Checked = false;
            _historyStatus.SelectedIndex = 0;
            _appliedFilter               = new ResultRepository.Filter();
            _historyOffset               = 0;
            _historyHasMore              = false;
            _historyCounts               = null;
            _historySummary.Text         = "";
        }

        /// <summary>依目前身分更新設定入口、身分標示與可操作的按鈕。</summary>
        private void ApplySession()
        {
            bool signedIn = _session is not null;
            bool canEdit  = signedIn && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(_session, SecurityPermission.EditRecipes);
            _engineeringSettingsButton.Visible = canEdit;
            _tabs.Visible                      = signedIn;
            _account.Text                      = signedIn ? $"{_session!.Username} · {_session.Role}" : "工作台已鎖定";
            _sessionButton.Text                = _session is null or { Role: SecurityRole.Administrator } ? "切換為 user" : "切換為 admin";
            _usersButton.Visible               = signedIn && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(_session, SecurityPermission.ManageUsers);
            UpdateBusy();
        }

        /// <summary>切換 user 與管理員身分；驗證成功後取消舊工作階段長作業並更新目前身分。</summary>
        private void ChangeSession()
        {
            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測，再切換帳號。");
            }
            bool toUser = _session is null or { Role: SecurityRole.Administrator };

            if(toUser && !CanReplaceDraft())
            {
                return;
            }
            AuthSession? next = toUser ? _security.StartUserSession() : SecurityDialogs.SwitchToAdministrator(this, _security);

            if(next is null)
            {
                return;
            }
            AuthSession? previous = _session;
            CancelSessionOperations();
            _session = next;

            try
            {
                _security.Logout(previous);
            }
            finally
            {
                if(toUser && previous is not null)
                {
                    ClearLockedData();
                }
                ApplySession();
                RefreshRecipes();
                RefreshHistory();
            }
            SetFooter(toUser ? "已切回 user。" : "已切換為管理員。");
        }

        private void MarkDirty()
        {
            if(_loading)
            {
                return;
            }
            _dirty              = true;
            _draftEditTimestamp = Stopwatch.GetTimestamp();
            _autoSavePending    = true;
            UpdateVersion();
        }

        private void UpdateVersion() => _version.Text = $"草稿 v{_recipe.Version} / {_recipe.Id.ToString("N")[..8]}" + (_recipe.Calibration is { } calibration ? $" · 內參 v{calibration.Version}" : "") + (_recipe.CalibrationReference is { } reference ? $" · 綁定 v{reference.Version}" : "") + (_recipe.PlanarCalibration is { } planar ? $" · 平面 v{planar.Version}" : "") + (_dirty ? " · 未儲存" : "");

        private Recipe Snapshot() => _recipe with { Product = _product.Text.Trim(), PartNumber = _part.Text.Trim(), Tools = _tools.ToArray() };

        private Recipe Stamp(Recipe recipe)
        {
            string         actor = _session?.Username ?? throw new UnauthorizedAccessException("請先登入。");
            DateTimeOffset now   = DateTimeOffset.UtcNow;
            return recipe with { CreatedBy = recipe.CreatedBy ?? actor, CreatedAt = recipe.CreatedAt ?? now, ModifiedBy = actor, ModifiedAt = now };
        }

        private bool CanReplaceDraft() => !_dirty || MessageBox.Show(EngineeringDialogOwner, "目前有未儲存變更，確定捨棄？", "配方編輯", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

        private void LoadRecipe(Recipe recipe, byte[]? golden, string? draftHash = null)
        {
            // 先更新綁定選單：列校正失敗時不留下半套載入狀態。建構時的新草稿沒有參照，不碰校正目錄。
            if(_calibrationsListed || recipe.CalibrationReference is not null || recipe.Calibration is not null)
            {
                RefreshCalibrationBindings(recipe.CalibrationReference, recipe.Calibration);
            }
            _loading = true;

            try
            {
                _recipe            = recipe;
                _draftBaselineHash = draftHash;
                _autoSavePending   = false;
                _product.Text      = recipe.Product;
                _part.Text         = recipe.PartNumber;
                _tools.Clear();
                _tools.AddRange(recipe.Tools);
                _toolUndo.Clear();
                _toolRedo.Clear();
                _golden        = golden?.ToArray();
                _previewSource = null;
                _engineImage.SetImage(null);
                _sourceLabel.Text = "請載入測試影像。";
                UpdateGoldenLabel();
                RefreshToolGrid();
                _previewImage.SetImage(null);
                _engineResult.Clear();
                _dirty = false;
                UpdateVersion();
            }
            finally
            {
                _loading = false;
            }
        }

        private void NewDraft()
        {
            if(CanReplaceDraft())
            {
                LoadRecipe(NewRecipe(), null);
            }
        }

        private void CopyRecipe()
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                return;
            }
            Recipe source  = Snapshot();
            string product = source.Product.Length <= 196 ? source.Product + " 副本" : source.Product[..196] + " 副本";

            if(string.IsNullOrWhiteSpace(source.Product))
            {
                throw new ArgumentException("請先設定產品名稱。");
            }

            if(MessageBox.Show(EngineeringDialogOwner, $"將目前編輯內容複製為獨立產品「{product}」，保留原配方及其版本。確定？", "複製配方", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            Audit("recipe-copy", source.Id.ToString("N"), "requested");
            PublishedRecipe copy = _recipes.CopyDraft(source, _golden, _session!.Username, product);
            Audit("recipe-copy", copy.Recipe.Id.ToString("N"), "success");
            LoadRecipe(copy.Recipe, copy.GoldenSample, copy.Hash);
            RefreshRecipes();
            SetFooter("已建立獨立配方草稿，尚未發佈。");
        }

        private void ShowRecipeReview(PublishedRecipe snapshot)
        {
            Require(SecurityPermission.View);
            AuthSession              session = _session!;
            using RecipeReviewDialog dialog  = new(_recipes, snapshot, () => ReferenceEquals(_session, session) && _license.IsValid && _security.IsAuthorized(session, SecurityPermission.View));
            dialog.ShowDialog(EngineeringDialogOwner);
        }

        /// <summary>執行只建立單一 ROI 的快速設定精靈，並先明確告知多 ROI 不會轉入新配方。</summary>
        private void RunWizard()
        {
            if(_tools.Any(tool => tool.Regions is { Count: > 1 }) && MessageBox.Show(EngineeringDialogOwner, "快速設定精靈僅建立單一 ROI；目前多 ROI 工具不會轉入精靈建立的新配方。是否繼續？", "快速設定", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }

            if(!CanReplaceDraft())
            {
                return;
            }
            CalibrationReference?  calibrationReference = _recipe.CalibrationReference;
            using QuickSetupWizard wizard               = new(EffectiveCalibration(_recipe));

            if(wizard.ShowDialog(EngineeringDialogOwner) != DialogResult.OK || wizard.RecipeResult is null)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);

            // 精靈以綁定校正的前處理產生工具區域，草稿須帶著同一個參照才一致。
            LoadRecipe(wizard.RecipeResult with { CalibrationReference = calibrationReference, Calibration = _recipe.Calibration }, wizard.GoldenResult);
            MarkDirty();
            SetFooter("已建立精靈草稿，請確認參數後儲存或發佈。");
        }

        private void ImportRecipe()
        {
            if(!CanReplaceDraft())
            {
                return;
            }
            using OpenFileDialog dialog = new() { Filter = "VisionPro 配方|*.vrecipe", CheckFileExists = true };

            if(dialog.ShowDialog(EngineeringDialogOwner) != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            Audit("recipe-import", "portable-recipe", "requested");
            AuthSession     session = _session!;
            PublishedRecipe item;

            try
            {
                item = _recipePackage.ImportDraft(dialog.FileName, session.Username, info =>
                {
                    foreach(RecipePackageResource resource in info.Resources.Where(r => !r.Path.EndsWith("/manifest.xml", StringComparison.Ordinal)))
                    {
                        if(!ReferenceEquals(_session, session))
                        {
                            return false;
                        }
                        Require(SecurityPermission.EditRecipes);

                        if(MessageBox.Show(EngineeringDialogOwner, $"資源：{resource.Path}\r\nSHA-256：{resource.Sha256}\r\n" + $"原始權利聲明：{resource.LicenseDeclaration}\r\n匯出者聲明：{resource.RedistributionDeclaration}\r\n\r\n" + "完整性驗證不代表授權已獲法律審查。請確認來源、授權及商用使用權，並履行其授權及 NOTICE 義務。\r\n" + "只有您已確認具備合法匯入與使用權時才選擇「是」。", "確認配方資源授權", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        {
                            return false;
                        }
                    }
                    Require(SecurityPermission.EditRecipes);
                    return ReferenceEquals(_session, session);
                });
            }
            catch(OperationCanceledException)
            {
                SetFooter("已取消配方套件匯入。");
                return;
            }
            Audit("recipe-import", item.Recipe.Id.ToString("N"), "success");
            LoadRecipe(item.Recipe, item.GoldenSample, item.Hash);
            RefreshRecipes();
            SetFooter("配方套件及所需資源完整性驗證通過，已匯入為新草稿；尚未發佈。");
        }

        private void ExportRecipe()
        {
            RecipeSummary        item   = SelectedRecipe(_enginePublished) ?? throw new InvalidOperationException("請先選擇已發佈版本。");
            using SaveFileDialog dialog = new() { Filter = "VisionPro 配方|*.vrecipe", FileName = $"{item.Id:N}-v{item.Version}.vrecipe", OverwritePrompt = false };

            if(dialog.ShowDialog(EngineeringDialogOwner) != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            Audit("recipe-export", $"{item.Id:N}/v{item.Version}", "requested");
            AuthSession session = _session!;

            try
            {
                _recipePackage.ExportPublished(item.Id, item.Version, dialog.FileName, session.Username, resource =>
                {
                    if(!ReferenceEquals(_session, session))
                    {
                        return null;
                    }
                    Require(SecurityPermission.EditRecipes);

                    if(MessageBox.Show(EngineeringDialogOwner, $"資源：{resource.Path}\r\nSHA-256：{resource.Sha256}\r\n" + $"權利聲明：{resource.LicenseDeclaration}\r\n\r\n" + "請確認此資源的來源及合法商用、再散布權利，並履行授權及 NOTICE 義務。權利不明或受限的資料不得匯出。\r\n" + "選擇「是」即記錄您的明確權利聲明，不代表軟體已代為審查授權。", "確認資源商用及再散布權利", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    {
                        return null;
                    }
                    Require(SecurityPermission.EditRecipes);
                    return ReferenceEquals(_session, session) ? $"操作者 {session.Username} 於 {DateTimeOffset.UtcNow:O} 確認本資源具備合法商用及再散布權利，並負責履行授權及 NOTICE 義務。" : null;
                });
            }
            catch(OperationCanceledException)
            {
                SetFooter("已取消配方套件匯出。");
                return;
            }
            Audit("recipe-export", $"{item.Id:N}/v{item.Version}", "success");
            SetFooter("已匯出含 SHA-256、標準樣本、校正及鎖定 AI／OCR 資源的 ZIP 配方套件。");
        }

        private void RestoreRecipe()
        {
            RecipeSummary item = SelectedRecipe(_enginePublished) ?? throw new InvalidOperationException("請先選擇已發佈版本。");

            if(!CanReplaceDraft())
            {
                return;
            }

            if(MessageBox.Show(EngineeringDialogOwner, "將選定版本保存為同一配方的草稿，可能覆寫現有草稿。所有已發佈版本均會保留。確定？", "還原草稿", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            Audit("recipe-restore", $"{item.Id:N}/v{item.Version}", "requested");
            PublishedRecipe restored = _recipes.RestoreDraft(item.Id, item.Version, _session!.Username, overwriteDraft: true);
            Audit("recipe-restore", $"{item.Id:N}/v{item.Version}", "success");
            LoadRecipe(restored.Recipe, restored.GoldenSample, restored.Hash);
            RefreshRecipes();
            SetFooter("已還原草稿；生產版本未變更。");
        }

        private static RecipeSummary? SelectedRecipe(ComboBox box) => (box.SelectedItem as RecipeChoice)?.Item;

        private static void FillRecipes(ComboBox box, IReadOnlyList<RecipeSummary> items)
        {
            RecipeSummary? previous = SelectedRecipe(box);
            box.BeginUpdate();

            try
            {
                box.Items.Clear();

                foreach(RecipeSummary item in items)
                {
                    box.Items.Add(new RecipeChoice(item));
                }
                int match = previous is null ? -1 : items.ToList().FindIndex(x => x.Id == previous.Id && x.Version == previous.Version);
                box.SelectedIndex = match >= 0 ? match : box.Items.Count > 0 ? 0 : -1;
            }
            finally
            {
                box.EndUpdate();
            }
        }

        private void RefreshRecipes()
        {
            IReadOnlyList<RecipeSummary> drafts    = _recipes.ListDrafts();
            IReadOnlyList<RecipeSummary> published = _recipes.ListPublished();
            FillRecipes(_drafts,            drafts);
            FillRecipes(_enginePublished,   published);
            FillRecipes(_productionRecipes, published);
            RecipeSummary? previous = SelectedRecipe(_historyRecipe);
            _historyRecipe.BeginUpdate();

            try
            {
                _historyRecipe.Items.Clear();
                _historyRecipe.Items.Add("全部配方");

                foreach(RecipeSummary item in published)
                {
                    _historyRecipe.Items.Add(new RecipeChoice(item));
                }
                int match = previous is null ? -1 : published.ToList().FindIndex(x => x.Id == previous.Id && x.Version == previous.Version);
                _historyRecipe.SelectedIndex = match < 0 ? 0 : match + 1;
            }
            finally
            {
                _historyRecipe.EndUpdate();
            }
        }

        private void LoadChoice(ComboBox source, bool draft)
        {
            RecipeSummary selected = SelectedRecipe(source) ?? throw new InvalidOperationException("請先選擇配方。");

            if(!CanReplaceDraft())
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            PublishedRecipe item = draft ? _recipes.LoadDraft(selected.Id) : _recipes.LoadPublished(selected.Id, selected.Version);
            LoadRecipe(item.Recipe, item.GoldenSample, draft ? item.Hash : null);
            SetFooter(draft ? "已載入草稿" : "已載入已發佈版本的編輯副本");
        }

        private PublishedRecipe? StoreDraft(bool automatic = false)
        {
            Require(SecurityPermission.EditRecipes);
            Recipe  recipe       = Stamp(Snapshot());
            string? expectedHash = _draftBaselineHash;

            if(!automatic)
            {
                string? actualHash = _recipes.HasDraft(recipe.Id) ? _recipes.LoadDraft(recipe.Id).Hash : null;

                if(!string.Equals(expectedHash, actualHash, StringComparison.Ordinal))
                {
                    if(MessageBox.Show(EngineeringDialogOwner, "已有另一份草稿或原草稿已變更。確定以目前內容儲存？已發佈版本不受影響。", "草稿覆寫", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    {
                        return null;
                    }
                    Require(SecurityPermission.EditRecipes);
                    expectedHash = actualHash;
                }
            }
            string action = automatic ? "recipe-autosave" : "recipe-save";
            Audit(action, recipe.Id.ToString("N"), "requested");
            PublishedRecipe saved = _recipes.SaveDraftChecked(recipe, _golden, expectedHash);
            _recipe            = saved.Recipe;
            _draftBaselineHash = saved.Hash;
            _dirty             = false;
            _autoSavePending   = false;
            UpdateVersion();
            Audit(action, recipe.Id.ToString("N"), "success");
            return saved;
        }

        private void SaveDraft()
        {
            if(StoreDraft() is null)
            {
                return;
            }
            RefreshRecipes();
            SetFooter("草稿已儲存");
        }

        /// <summary>工程設定可編輯且閒置十秒後自動保存有效草稿；模態子視窗停用父窗期間暫緩。</summary>
        private void TryAutoSaveDraft()
        {
            if(!_autoSaveDraft.Checked || !_dirty || !_autoSavePending || _job is not null || _session is null || !_engineeringDialog.Visible || !_engineeringDialog.CanFocus || !_license.Allows(LicenseFeature.EditRecipes) || !_security.IsAuthorized(_session, SecurityPermission.EditRecipes) || Stopwatch.GetElapsedTime(_draftEditTimestamp) < TimeSpan.FromSeconds(10))
            {
                return;
            }
            _autoSavePending = false;

            if(string.IsNullOrWhiteSpace(_product.Text))
            {
                return;
            }

            try
            {
                if(StoreDraft(automatic: true) is null)
                {
                    return;
                }
                RefreshRecipes();
                SetFooter("已自動儲存有效草稿；未發佈。");
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                SetFooter("草稿尚未自動儲存：" + ex.Message);

                // Retry only after another user edit, not every UI timer tick.
            }
        }

        private void Publish()
        {
            Recipe recipe = Snapshot();

            if(MessageBox.Show(EngineeringDialogOwner, "發佈後此版本將鎖定，後續變更需發佈新版本。確定發佈？", "發佈配方", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }
            PublishCore(recipe);
        }

        private PublishedRecipe PublishCore(Recipe recipe)
        {
            Require(SecurityPermission.EditRecipes);
            _license.Require(LicenseFeature.PublishRecipes);
            recipe = Stamp(recipe);
            Audit("recipe-publish", recipe.Id.ToString("N"), "requested");
            PublishedRecipe published = _recipes.Publish(recipe, _golden, _session!.Username);
            Audit("recipe-publish", $"{recipe.Id:N}/v{published.Recipe.Version}", "success");
            LoadRecipe(published.Recipe, published.GoldenSample);
            RefreshRecipes();
            SetFooter($"已發佈 v{published.Recipe.Version} · {published.Hash}");
            return published;
        }

        private int SelectedToolIndex() => _toolGrid.CurrentRow?.Index ?? -1;

        /// <summary>更新工具清單，並以 ROI 數量或座標摘要呈現工具檢區。</summary>
        private void RememberToolEdit()
        {
            PushToolHistory(_toolUndo, _tools.ToArray());
            _toolRedo.Clear();
        }

        private static void PushToolHistory(List<InspectionTool[]> history, InspectionTool[] state)
        {
            if(history.Count >= ToolHistoryLimit)
            {
                history.RemoveAt(0);
            }
            history.Add(state);
        }

        private void RestoreToolEdit(List<InspectionTool[]> source, List<InspectionTool[]> destination)
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null || source.Count == 0)
            {
                return;
            }
            int selected = SelectedToolIndex();
            PushToolHistory(destination, _tools.ToArray());
            _tools.Clear();
            _tools.AddRange(source[^1]);
            source.RemoveAt(source.Count - 1);
            RefreshToolGrid(selected);
            MarkDirty();
        }

        private void CopySelectedTool()
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                return;
            }
            int index = SelectedToolIndex();

            if(index < 0 || index >= _tools.Count)
            {
                return;
            }

            if(_tools.Count >= 256)
            {
                throw new InvalidOperationException("每份配方最多 256 個工具。");
            }
            InspectionTool original = _tools[index];
            string         name     = original.Name.Length > 95 ? original.Name[..95] : original.Name;
            InspectionTool copy     = original with { Id = Guid.NewGuid(), Name = name + " 副本" };

            // Copy the inspection settings; a copied locator must not create a second
            // coordinate system implicitly.
            if(copy.Template is { } location)
            {
                copy = copy with { Template = location with { EstablishFixture = false } };
            }
            RememberToolEdit();
            _tools.Insert(index   + 1, copy);
            RefreshToolGrid(index + 1);
            MarkDirty();
        }

        private void UpdateToolHistoryButtons()
        {
            bool editable = _job is null && _session is not null && _session.Role is SecurityRole.Administrator or SecurityRole.Engineer && _license.Allows(LicenseFeature.EditRecipes);
            int  index    = SelectedToolIndex();
            bool selected = index >= 0 && index < _tools.Count;
            _copyToolButton.Enabled       = editable && selected && _tools.Count < 256;
            _undoToolButton.Enabled       = editable && _toolUndo.Count          > 0;
            _redoToolButton.Enabled       = editable && _toolRedo.Count          > 0;
            _previewThroughButton.Enabled = _previewSingleButton.Enabled = editable && selected && _tools[index].Enabled && _previewSource is not null;
            _geometricRoiButton.Enabled   = editable && selected && _previewSource is not null && RecipeRepository.SupportsGeometricRoi(_tools[index].Kind) && _tools[index].Alignment == AlignmentMode.Fixed && !_tools[index].UseFixture;
        }

        private void ToolGridMouseDown(object? sender, MouseEventArgs e)
        {
            _toolDragStart = null;
            _toolDragId    = null;
            int index = _toolGrid.HitTest(e.X, e.Y).RowIndex;

            if(e.Button == MouseButtons.Left && _job is null && _toolGrid.Enabled && index >= 0 && index < _tools.Count)
            {
                _toolDragStart = e.Location;
                _toolDragId    = _tools[index].Id;
            }
        }

        private void ToolGridMouseMove(object? sender, MouseEventArgs e)
        {
            if(e.Button != MouseButtons.Left || _toolDragStart is not { } start || _toolDragId is not { } id)
            {
                return;
            }
            Rectangle threshold = new(start.X - SystemInformation.DragSize.Width / 2, start.Y - SystemInformation.DragSize.Height / 2, SystemInformation.DragSize.Width, SystemInformation.DragSize.Height);

            if(threshold.Contains(e.Location))
            {
                return;
            }
            _toolDragStart = null;
            _toolDragId    = null;
            _toolGrid.DoDragDrop(new DataObject("VisionPro.ToolId", id.ToString("N")), DragDropEffects.Move);
        }

        private void ToolGridDragOver(object? sender, DragEventArgs e)
        {
            Point point = _toolGrid.PointToClient(new Point(e.X, e.Y));
            e.Effect = _job is null && _toolGrid.Enabled && e.Data?.GetDataPresent("VisionPro.ToolId") == true && _toolGrid.HitTest(point.X, point.Y).RowIndex >= 0 ? DragDropEffects.Move : DragDropEffects.None;
        }

        private void ToolGridDragDrop(object? sender, DragEventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null || e.Data?.GetData("VisionPro.ToolId") is not string value || !Guid.TryParseExact(value, "N", out Guid id))
            {
                return;
            }
            Point point  = _toolGrid.PointToClient(new Point(e.X, e.Y));
            int   from   = _tools.FindIndex(t => t.Id == id);
            int   target = _toolGrid.HitTest(point.X, point.Y).RowIndex;

            if(from < 0 || target < 0 || target >= _tools.Count || from == target)
            {
                return;
            }
            RememberToolEdit();
            InspectionTool tool = _tools[from];
            _tools.RemoveAt(from);
            _tools.Insert(target, tool);
            RefreshToolGrid(target);
            MarkDirty();
        });

        private void RefreshToolGrid(int selection = -1)
        {
            _toolTitle.Text = _recipe.FlowParallelism is { } parallelism ? $"檢測流程 · DAG（最多 {parallelism} 工具平行）" : "檢測流程 · 線性";
            _toolGrid.Rows.Clear();

            for(int i = 0; i < _tools.Count; i++)
            {
                InspectionTool tool = _tools[i];
                string         roi  = tool.Shapes is { } shapes ? $"{shapes.Length} 個幾何 ROI" : tool.Regions is { Count: > 1 } regions ? $"{regions.Count} 個 ROI" : tool.Region is { } r ? $"{r.X},{r.Y} / {r.Width}×{r.Height}" + (tool.UseFixture ? " (Fixture)" : "") : "全圖";
                string         kind = tool.Preprocessing is { } p ? PreprocessingRules.Describe(p.Kind).Name : ToolEditor.DisplayKind(tool.Kind);

                if(tool.Flow is { } node)
                {
                    kind += (node.Group.Length == 0 ? "" : $" [{node.Group}]") + $" · {node.Condition}";
                }
                _toolGrid.Rows.Add(i + 1, tool.Name, kind, tool.Enabled ? "是" : "否", roi);
            }

            if(_tools.Count > 0)
            {
                selection             = Math.Clamp(selection, 0, _tools.Count - 1);
                _toolGrid.CurrentCell = _toolGrid.Rows[selection].Cells[0];
            }
            ShowSelectedRegion();
        }

        /// <summary>將所選工具的完整 ROI 清單與目前索引同步至工程畫布。</summary>
        private void ShowSelectedRegion()
        {
            int index = SelectedToolIndex();
            RefreshToolPreviewChoices(index >= 0 && index < _tools.Count ? _tools[index] : null);
            _engineImage.SetRoiShapes(index >= 0 && index < _tools.Count ? _tools[index].Shapes : null);

            if(index >= 0 && index < _tools.Count)
            {
                InspectionTool tool = _tools[index];

                if(_canvasToolId != tool.Id)
                {
                    _canvasToolId                    = tool.Id;
                    _engineImage.SelectedRegionIndex = 0;
                }
                _engineImage.InspectionRegions = tool.Regions ?? (tool.Region is { } region ? [region] : []);
            }
            else
            {
                _canvasToolId                  = null;
                _engineImage.InspectionRegions = [];
            }
            _engineImage.EditRegion = _session?.Role is SecurityRole.Administrator or SecurityRole.Engineer && _job is null && index >= 0 && index < _tools.Count && _tools[index].Shapes is null && !(_tools[index].Preprocessing is { } preprocessing && PreprocessingRules.WholeImageOnly(preprocessing.Kind));
            UpdateToolHistoryButtons();
        }

        /// <summary>開啟具目前配方編輯權限的相機設定對話框並傳入稽核回呼。</summary>
        private void _cameraButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);
            _license.Require(LicenseFeature.Camera);

            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測。");
            }
            AuthSession        session = _session!;
            using CameraDialog dialog  = new(_dataRoot, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.Camera) && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.EditRecipes), (action, target, outcome) => _security.Audit(session, action, target, outcome));
            dialog.ShowDialog(EngineeringDialogOwner);
        });

        private void _acquisitionRequirementsButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測。");
            }
            AcquisitionRequirement? sample = null;

            if(_previewSource is not null)
            {
                using VisionImage image = NativeInspector.Open(Runtime.ReadImageBytes(_previewSource));
                sample = new AcquisitionRequirement(null, image.Width, image.Height, AcquisitionRules.FormatOf(image));
            }
            using AcquisitionRequirementsDialog dialog = new(Snapshot(), sample);

            if(dialog.ShowDialog(EngineeringDialogOwner) != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            _recipe = _recipe with { Acquisition = dialog.Acquisition, Lighting = dialog.Lighting };
            MarkDirty();
            SetFooter("已設定配方取像規格／人工光源；發布後才會套用至量產。");
        });

        /// <summary>開啟目前工程工作階段的 AI 模型管理並綁定稽核及取消權杖。</summary>
        private void _aiModelsButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測。");
            }
            AuthSession         session = _session!;
            using AiModelDialog dialog  = new(_dataRoot, session.Username, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.EditRecipes), audit: (action, target, outcome) => _security.Audit(session, action, target, outcome), sessionToken: _sessionOperations.Token);
            dialog.ShowDialog(EngineeringDialogOwner);
        });

        private void _ocrDataButton_Click(object? sender, EventArgs e) => Safe(() =>
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測。");
            }
            AuthSession         session = _session!;
            using OcrDataDialog dialog  = new(_ocrData, session.Username, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.EditRecipes));
            dialog.ShowDialog(EngineeringDialogOwner);
        });

        /// <summary>建立工具並載入其 ROI 清單編輯器。</summary>
        private void AddTool()
        {
            if(_tools.Count >= 256)
            {
                throw new InvalidOperationException("每份配方最多 256 個工具。");
            }
            InspectionTool   tool   = new(Guid.NewGuid(), $"工具 {_tools.Count + 1}", ToolKind.Bright, true, null, 128, 5, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            using ToolEditor dialog = CreateToolEditor(tool, _engineImage.SelectedRegionIndex);

            if(dialog.ShowDialog(EngineeringDialogOwner) != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            RememberToolEdit();
            _tools.Add(_recipe.FlowParallelism.HasValue ? dialog.Value with { Flow = new FlowNode([], null, null, FlowCondition.Always, null, "") } : dialog.Value);
            RefreshToolGrid(_tools.Count - 1);
            _engineImage.SelectedRegionIndex = Math.Max(0, dialog.SelectedRegionIndex);
            MarkDirty();
        }

        /// <summary>以固定控件編輯所選工具，並保留對話框中的 ROI 選取索引。</summary>
        private void EditTool()
        {
            if(_job is not null)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            int index = SelectedToolIndex();

            if(index < 0 || index >= _tools.Count)
            {
                return;
            }
            using ToolEditor dialog = CreateToolEditor(_tools[index], _engineImage.SelectedRegionIndex);

            if(dialog.ShowDialog(EngineeringDialogOwner) != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);

            if(dialog.Value == _tools[index])
            {
                return;
            }
            RememberToolEdit();
            _tools[index] = dialog.Value;
            int selectedRegion = dialog.SelectedRegionIndex;
            RefreshToolGrid(index);
            _engineImage.SelectedRegionIndex = Math.Max(0, selectedRegion);
            MarkDirty();
        }

        private ToolEditor CreateToolEditor(InspectionTool tool, int selectedRegionIndex = 0)
        {
            Require(SecurityPermission.EditRecipes);
            AuthSession session = _session!;
            return new ToolEditor(tool, _dataRoot, session.Username, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.EditRecipes), selectedRegionIndex);
        }

        private void RemoveTool()
        {
            int index = SelectedToolIndex();

            if(index < 0 || index >= _tools.Count)
            {
                return;
            }

            if(_tools.Any(t => t.Flow?.Dependencies.Contains(_tools[index].Id) == true))
            {
                throw new InvalidOperationException("此工具仍被 DAG 依賴；請先在流程編輯器解除依賴。");
            }
            RememberToolEdit();
            _tools.RemoveAt(index);
            RefreshToolGrid(index);
            MarkDirty();
        }

        private void MoveTool(int delta)
        {
            int index  = SelectedToolIndex();
            int target = index + delta;

            if(index < 0 || target < 0 || target >= _tools.Count)
            {
                return;
            }
            RememberToolEdit();
            (_tools[index], _tools[target]) = (_tools[target], _tools[index]);
            RefreshToolGrid(target);
            MarkDirty();
        }

        /// <summary>將工具範圍切換為全圖，清除原有單 ROI 或多 ROI 清單。</summary>
        private void SetSelectedRegion(Roi? region)
        {
            if(_job is not null)
            {
                return;
            }

            if(!_license.Allows(LicenseFeature.EditRecipes) || !_security.IsAuthorized(_session, SecurityPermission.EditRecipes, touch: true))
            {
                return;
            }
            int index = SelectedToolIndex();

            if(index < 0 || index >= _tools.Count)
            {
                return;
            }

            if(_tools[index].Region == region && _tools[index].Shapes is null && _tools[index].Regions is null)
            {
                return;
            }

            if(_tools[index].Shapes is { } shapes && shapes.Any(s => s.Locked))
            {
                throw new InvalidOperationException("幾何 ROI 仍有鎖定形狀；請先在 ROI 編輯器解鎖。");
            }

            if(region is null && _tools[index].UseFixture)
            {
                throw new InvalidOperationException("使用 Fixture 的工具必須保留 ROI。");
            }

            if(region is not null && _tools[index].Preprocessing is { } preprocessing && PreprocessingRules.WholeImageOnly(preprocessing.Kind))
            {
                throw new InvalidOperationException("此通道處理僅支援全圖。");
            }
            RememberToolEdit();
            _tools[index] = _tools[index] with { Region = region, Shapes = null, Regions = null };
            RefreshToolGrid(index);
            MarkDirty();
        }

        private void EditGeometricRoi()
        {
            Require(SecurityPermission.EditRecipes);

            if(_job is not null)
            {
                return;
            }
            int index = SelectedToolIndex();

            if(index < 0 || index >= _tools.Count)
            {
                return;
            }
            InspectionTool tool = _tools[index];

            if(!RecipeRepository.SupportsGeometricRoi(tool.Kind) || tool.UseFixture || tool.Alignment != AlignmentMode.Fixed)
            {
                throw new InvalidOperationException("幾何 ROI 目前支援固定座標亮區、暗區、基準差異，不可與 Fixture 或平移配準並用。");
            }
            using VisionImage     image       = _engineImage.RetainNativeImage() ?? throw new InvalidOperationException("請先載入實際測試影像。");
            CalibrationVersion?   calibration = EffectiveCalibration(_recipe);
            PlanarImagePlane      plane       = calibration is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted;
            using RoiEditorDialog dialog      = new(image, tool.Region, tool.Shapes, _recipe.PlanarCalibration, plane, PlaneIdentity(_recipe, plane, calibration));

            if(dialog.ShowDialog(EngineeringDialogOwner) != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            InspectionTool updated = tool with { Region = null, Regions = null, Shapes = dialog.Result };
            RecipeRepository.Validate(new Recipe(Guid.NewGuid(), 1, "ROI 設定", "", [updated]), null, false);
            RememberToolEdit();
            _tools[index] = updated;
            RefreshToolGrid(index);
            MarkDirty();
        }

        private static string? PlaneIdentity(Recipe recipe, PlanarImagePlane plane, CalibrationVersion? resolved = null) => plane == PlanarImagePlane.Undistorted && (resolved ?? recipe.Calibration) is { } calibration ? PlanarCalibrationRepository.Hash(CalibrationRepository.Payload(calibration)) : plane == PlanarImagePlane.Raw && recipe.PlanarCalibration is { Plane: PlanarImagePlane.Raw } planar ? planar.PlaneIdentity : null; // Explicit engineer declaration, not a physical optical measurement.

        private void ShowOutputImage(ImageCanvas canvas, InspectionOutput output, PublishedRecipe snapshot)
        {
            Recipe recipe = snapshot.Recipe;

            if(output.DisplayImage is { } image)
            {
                canvas.SetNativeImage(image, output.Overlay, recipe.PlanarCalibration, output.DisplayPlane, PlaneIdentity(recipe, output.DisplayPlane, snapshot.Calibration), output.Record.Timestamp, output.DisplayProcessed);
            }
            else
            {
                canvas.SetImage(output.Overlay is { } overlay ? new Bitmap(overlay) : null);
            }
        }

        /// <summary>依畫布回報索引新增或取代單一 ROI，並維持首項 Region 相容欄位。</summary>
        private void SetSelectedRegion(int roiIndex, Roi region)
        {
            if(_job is not null)
            {
                return;
            }

            if(!_license.Allows(LicenseFeature.EditRecipes) || !_security.IsAuthorized(_session, SecurityPermission.EditRecipes, touch: true))
            {
                return;
            }
            int toolIndex = SelectedToolIndex();

            if(toolIndex < 0 || toolIndex >= _tools.Count || roiIndex < 0 || roiIndex > 63)
            {
                return;
            }
            InspectionTool tool = _tools[toolIndex];

            if(tool.Shapes is { } shapes && shapes.Any(s => s.Locked))
            {
                throw new InvalidOperationException("幾何 ROI 仍有鎖定形狀；請先在 ROI 編輯器解鎖。");
            }
            Roi[] regions = tool.Regions?.ToArray() ?? (tool.Region is { } first ? [first] : []);

            if(roiIndex > regions.Length || (roiIndex == regions.Length && regions.Length == 64))
            {
                return;
            }

            if(roiIndex == regions.Length && regions.Length > 0 && !RecipeRepository.SupportsOrderedRegions(tool.Kind))
            {
                ShowSelectedRegion();
                throw new InvalidOperationException("此工具僅支援單一矩形 ROI。");
            }

            if(roiIndex == regions.Length)
            {
                regions = [.. regions, region];
            }
            else
            {
                regions[roiIndex] = region;
            }
            RememberToolEdit();
            _tools[toolIndex] = tool with { Region = regions[0], Shapes = null, Regions = regions.Length > 1 ? regions : null };
            RefreshToolGrid(toolIndex);
            _engineImage.SelectedRegionIndex = roiIndex;
            MarkDirty();
        }

        private static string? SelectImage(IWin32Window owner)
        {
            using OpenFileDialog dialog = new() { Filter = ImageFilter, CheckFileExists = true };
            return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
        }

        private void LoadPreviewImage()
        {
            string? file = SelectImage(EngineeringDialogOwner);

            if(file is null)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            ShowPreviewImage(file);
            _previewSource    = file;
            _sourceLabel.Text = "測試影像：" + Path.GetFileName(file);
        }

        /// <summary>依目前綁定的校正顯示測試影像；綁定時顯示去畸變結果，ROI 才會落在實際檢測的座標上。</summary>
        private void ShowPreviewImage(string file)
        {
            byte[]                bytes     = Runtime.ReadImageBytes(file);
            using VisionImage     native    = NativeInspector.Open(bytes);
            CalibrationReference? reference = _recipe.CalibrationReference;
            CalibrationVersion?   resolved  = ResolveCalibration(reference);

            if(resolved is not null)
            {
                RecipeRepository.ValidateCalibrationIdentity(_recipe, resolved);
            }
            using VisionImage? corrected = reference is not null ? Runtime.PrepareFrame(reference, resolved, native, DateTimeOffset.UtcNow) : _recipe.Calibration?.Undistort(native, DateTimeOffset.UtcNow);
            PlanarImagePlane   plane     = corrected is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted;
            _engineImage.SetNativeImage(corrected ?? native, calibration: _recipe.PlanarCalibration, plane: plane, planeIdentity: PlaneIdentity(_recipe, plane, resolved));
            _previewImage.SetImage(null);
            _engineViews.SelectedIndex = 0;
            _engineResult.Clear();
            ShowSelectedRegion();
        }

        /// <summary>目前下拉選單選取的校正參照；未選或選「無」時為 null。</summary>
        private CalibrationReference? SelectedCalibration()
        {
            int index = _calibrationReference.SelectedIndex;
            return index >= 0 && index < _calibrationItems.Count ? _calibrationItems[index] : null;
        }

        /// <summary>解析綁定參照為有效的校正版本；未綁定回傳 null，缺少或過期時擲出例外。</summary>
        private CalibrationVersion? ResolveCalibration(CalibrationReference? reference) => reference is null ? null : CalibrationBinding.Resolve(reference, _calibrations, DateTimeOffset.UtcNow);

        private CalibrationVersion? EffectiveCalibration(Recipe recipe)
        {
            CalibrationVersion? resolved = ResolveCalibration(recipe.CalibrationReference);

            if(resolved is not null)
            {
                RecipeRepository.ValidateCalibrationIdentity(recipe, resolved);
            }
            return resolved ?? recipe.Calibration;
        }

        /// <summary>為草稿快照附上已解析的校正，讓預覽與正式執行走同一套前處理。</summary>
        private PublishedRecipe Bind(PublishedRecipe snapshot)
        {
            CalibrationVersion? resolved = ResolveCalibration(snapshot.Recipe.CalibrationReference);

            if(resolved is not null)
            {
                RecipeRepository.ValidateCalibrationIdentity(snapshot.Recipe, resolved);
            }
            return snapshot with { Calibration = resolved };
        }

        /// <summary>重新列出已發布校正到綁定選單並選回指定參照；找不到的參照以提示項目保留，不靜默清除綁定。</summary>
        private void RefreshCalibrationBindings(CalibrationReference? selected, CalibrationVersion? embedded = null)
        {
            IReadOnlyList<CalibrationVersion> items = _calibrations.List();
            DateTimeOffset                    now   = DateTimeOffset.UtcNow;
            _refreshingCalibrations = true;

            try
            {
                _calibrationItems.Clear();
                _calibrationItems.Add(null);
                List<string> texts = new() { "無" };

                if(selected is null && embedded is not null)
                {
                    _calibrationItems.Add(null);
                    texts.Add($"內嵌校正：{embedded.Name} v{embedded.Version}");
                }

                foreach(CalibrationVersion item in items)
                {
                    _calibrationItems.Add(new CalibrationReference(item.Id, item.Version));
                    texts.Add($"{item.Name} v{item.Version} · 到期 {item.ExpiresUtc.ToLocalTime():yyyy-MM-dd}" + (now >= item.ExpiresUtc ? "（已過期）" : ""));
                }
                int index = selected is null ? embedded is null ? 0 : 1 : _calibrationItems.IndexOf(selected);

                if(selected is not null && index < 0)
                {
                    _calibrationItems.Add(selected);
                    texts.Add($"找不到 {selected.Id.ToString("N")[..8]} v{selected.Version}");
                    index = _calibrationItems.Count - 1;
                }
                _calibrationReference.BeginUpdate();

                try
                {
                    _calibrationReference.Items.Clear();

                    foreach(string text in texts)
                    {
                        _calibrationReference.Items.Add(text);
                    }
                    _calibrationReference.SelectedIndex = index;
                }
                finally
                {
                    _calibrationReference.EndUpdate();
                }

                // 下拉清單不受欄寬 280 px 限制，讓校正名稱、版本、到期日與過期註記可完整顯示。
                _calibrationReference.DropDownWidth = Math.Min(720, Math.Max(_calibrationReference.Width, texts.Max(text => TextRenderer.MeasureText(text, _calibrationReference.Font).Width) + SystemInformation.VerticalScrollBarWidth + 12));
                _calibrationsListed                 = true;
            }
            finally
            {
                _refreshingCalibrations = false;
            }
        }

        /// <summary>綁定變更時標記草稿變更，並以新幾何重繪已載入的測試影像，ROI 才會落在實際檢測座標。</summary>
        private void CalibrationBindingChanged()
        {
            if(_refreshingCalibrations || _loading)
            {
                return;
            }

            Safe(() =>
            {
                Require(SecurityPermission.EditRecipes);

                try
                {
                    CalibrationReference? selected = SelectedCalibration();

                    if(_calibrationReference.SelectedIndex == 1 && selected is null && _recipe.CalibrationReference is null)
                    {
                        return; // Explicit embedded snapshot entry.
                    }
                    ApplyCalibrationBinding(selected, ResolveCalibration(selected));
                }
                catch
                {
                    RefreshCalibrationBindings(_recipe.CalibrationReference, _recipe.Calibration);
                    throw;
                }
            });
        }

        private void LoadGolden()
        {
            string? file = SelectImage(EngineeringDialogOwner);

            if(file is null)
            {
                return;
            }
            Require(SecurityPermission.EditRecipes);
            byte[]            bytes  = Runtime.ReadImageBytes(file);
            using VisionImage native = NativeInspector.Open(bytes);
            EffectiveCalibration(_recipe)?.RequireApplicable(native, DateTimeOffset.UtcNow);
            _golden = bytes;
            UpdateGoldenLabel();
            MarkDirty();
        }

        private void ClearGolden()
        {
            if(_golden is null)
            {
                return;
            }
            _golden = null;
            UpdateGoldenLabel();
            MarkDirty();
        }

        private void UpdateGoldenLabel() => _goldenLabel.Text = _golden is null ? "標準樣本：未設定" : $"標準樣本：已載入 ({_golden.Length:N0} bytes)";

        private void BeginJob()
        {
            if(_job is not null)
            {
                throw new InvalidOperationException("已有檢測執行中。");
            }
            _job = new CancellationTokenSource();
            UpdateBusy();
        }

        private void EndJob()
        {
            _job?.Dispose();
            _job = null;

            if(_session is null)
            {
                ClearLockedData();
            }
            UpdateBusy();

            if(_closeRequested && !IsDisposed)
            {
                BeginInvoke(Close);
            }
        }

        /// <summary>依背景工作、授權與角色更新生產、工程和歷史操作狀態。</summary>
        private void UpdateBusy()
        {
            bool idle       = _job is null;
            bool canEdit    = _license.Allows(LicenseFeature.EditRecipes) && _session?.Role is SecurityRole.Administrator or SecurityRole.Engineer;
            bool canInspect = _license.Allows(LicenseFeature.Inspect)     && _session?.Role is SecurityRole.Administrator or SecurityRole.Engineer or SecurityRole.Operator;
            _engineeringSettingsButton.Enabled = idle && canEdit;

            if(!canEdit && _engineeringDialog.Visible)
            {
                _engineeringDialog.DialogResult = DialogResult.Cancel;
            }

            foreach(Control control in _engineInputs)
            {
                control.Enabled = idle && canEdit;
            }

            foreach(Control control in _productionInputs)
            {
                control.Enabled = idle && canInspect && _runtime.State == RuntimeState.Ready;
            }
            _recover.Enabled                 = idle && canInspect && _runtime.State == RuntimeState.Faulted;
            _sessionButton.Enabled           = idle;
            _usersButton.Enabled             = idle;
            _qualityReportButton.Enabled     = idle && _session is not null                 && _license.Allows(LicenseFeature.ExportResults);
            _cameraButton.Enabled            = idle && canEdit                              && _license.Allows(LicenseFeature.Camera);
            _inspectSimulatorButton.Enabled  = idle && canInspect                           && _runtime.State == RuntimeState.Ready && _license.Allows(LicenseFeature.Camera);
            _serialPortButton.Enabled        = idle && canInspect                           && canEdit                              && _runtime.State == RuntimeState.Ready && _license.Allows(LicenseFeature.Communication);
            _opcUaButton.Enabled             = idle && canInspect                           && _runtime.State                                         == RuntimeState.Ready && _license.Allows(LicenseFeature.Communication);
            _multiCameraButton.Enabled       = idle && _session is not null                 && _license.IsValid                                                             && _runtime.State == RuntimeState.Ready;
            _detachPlanarButton.Enabled      = idle && canEdit                              && _recipe.PlanarCalibration is not null;
            _retentionButton.Enabled         = idle && _runtime.State == RuntimeState.Ready && _session?.Role == SecurityRole.Administrator && _license.Allows(LicenseFeature.UserManagement);
            _logRetentionButton.Enabled      = _retentionButton.Enabled;
            _artifactRetentionButton.Enabled = _retentionButton.Enabled;
            _imageGeometryButton.Enabled     = idle && canEdit;
            _mesButton.Enabled               = idle && canEdit                                      && _license.Allows(LicenseFeature.Communication);
            _auditExportButton.Enabled       = idle && _session?.Role == SecurityRole.Administrator && _license.Allows(LicenseFeature.ExportResults);
            _maintenanceButton.Enabled       = idle && _session?.Role == SecurityRole.Administrator && _license.Allows(LicenseFeature.UserManagement) && _runtime.State == RuntimeState.Ready;
            _backupHistoryButton.Enabled     = idle && _session?.Role == SecurityRole.Administrator;
            _restoreHistoryButton.Enabled    = idle && _session?.Role == SecurityRole.Administrator;
            bool history = idle && _session is not null && _license.IsValid;

            foreach(Control control in _historyFilters.Controls)
            {
                control.Enabled = history;
            }
            _historyPreviousButton.Enabled    = history             && _historyOffset > 0;
            _historyNextButton.Enabled        = history             && _historyHasMore;
            _historyCancelButton.Enabled      = _historyQueryActive && _job is not null;
            _historyGrid.Enabled              = history;
            _productionHistoryButton.Enabled  = history && _lastProductionRequestId.HasValue;
            _refreshHistoryButton.Enabled     = history;
            _exportHistoryButton.Enabled      = history && _license.Allows(LicenseFeature.ExportResults);
            _dataRootBackupButton.Enabled     = history && _session?.Role == SecurityRole.Administrator && _license.Allows(LicenseFeature.UserManagement) && _runtime.State == RuntimeState.Ready;
            _storageMaintenanceButton.Enabled = history && _session?.Role == SecurityRole.Administrator && _license.Allows(LicenseFeature.UserManagement) && _runtime.State is RuntimeState.Ready or RuntimeState.Faulted;
            UpdateHistorySelectionButtons();
            _batchPause.Enabled  = _productionJob && !idle && _job?.IsCancellationRequested == false;
            _previewStop.Enabled = !idle          && _engineeringDialog.Visible;
            _batchStop.Enabled   = !idle;
            ShowSelectedRegion();
        }

        /// <summary>以選取工具、上游依賴及目前選取的影像階段執行工程預覽。</summary>
        private Task PreviewSelectedAsync(bool single)
        {
            Require(SecurityPermission.EditRecipes);
            int index = SelectedToolIndex();

            if(index < 0 || index >= _tools.Count || !_tools[index].Enabled)
            {
                throw new InvalidOperationException("請選擇已啟用的工具。");
            }
            InspectionTool selected = _tools[index];

            if(single && selected.UseFixture)
            {
                throw new InvalidOperationException("使用 Fixture 的工具需要上游定位；請使用逐步預覽。");
            }
            Recipe recipe = Snapshot();

            if(recipe.FlowParallelism.HasValue)
            {
                if(single && selected.Flow!.Dependencies.Length != 0)
                {
                    throw new InvalidOperationException("DAG 工具有上游依賴；請使用逐步預覽。");
                }
                recipe = single ? recipe with { FlowParallelism = null, Tools = [selected with { Flow = null }] } : recipe with { Tools = FlowRules.PreviewThrough(recipe, selected.Id) };
            }
            else
            {
                recipe = recipe with { Tools = single ? [selected] : _tools.Take(index + 1).ToArray() };
            }
            ToolPreviewChoice? choice = _toolPreviewStage.SelectedItem as ToolPreviewChoice;
            return PreviewAsync(recipe, selected.Id, single ? $"單工具 {selected.Name}" : $"逐步至 {selected.Name}", choice);
        }

        /// <summary>執行唯讀工程預覽並顯示影像及對應的完整量測判定。</summary>
        private async Task PreviewAsync(Recipe? selectedRecipe = null, Guid? selectedTool = null, string mode = "完整流程", ToolPreviewChoice? choice = null)
        {
            Require(SecurityPermission.EditRecipes);
            _license.Require(LicenseFeature.Inspect);

            if(_previewSource is null)
            {
                throw new InvalidOperationException("請先載入測試影像。");
            }
            PublishedRecipe draft = Bind(RecipeRepository.CreatePreview(selectedRecipe ?? Snapshot(), _golden));
            BeginJob();
            string label = choice?.Stage is not null ? $"{mode} · {choice.Name}" : mode;
            _engineResult.Text = $"{label}預覽中（不儲存草稿、不寫入生產歷史）…";
            _previewImage.SetImage(null);

            try
            {
                using InspectionOutput output = await _runtime.InspectAsync(draft, _previewSource, "PREVIEW", "", TimeSpan.FromSeconds(30), _job!.Token, persist: false, render: true, renderToolId: selectedTool, toolStage: choice?.Stage);
                Require(SecurityPermission.EditRecipes);
                ShowOutputImage(_previewImage, output, draft);
                _engineViews.SelectedIndex = 1;
                _engineResult.Text         = $"{label} · 離線工程預覽，不代表量產結果\r\n" + (choice?.Stage is not null && output.Overlay is null ? "本次執行未產生選取階段的影像。\r\n" : "") + FormatRecord(output.Record);
                SetFooter($"{label}預覽完成：{output.Record.Status}");
            }
            catch(OperationCanceledException) when(_job!.IsCancellationRequested)
            {
                _engineResult.Text = "預覽已取消";
                SetFooter("預覽已取消");
            }
            finally
            {
                EndJob();
            }
        }

        private async Task SelectProductionAsync(bool batch)
        {
            Require(SecurityPermission.Inspect);

            if(_job is not null)
            {
                return;
            }
            RecipeSummary   selected  = SelectedRecipe(_productionRecipes) ?? throw new InvalidOperationException("請先發佈並選擇生產配方。");
            PublishedRecipe published = _recipes.LoadPublished(selected.Id, selected.Version);
            string[]        files;
            IImageSource    source;

            if(batch)
            {
                using FolderBrowserDialog dialog = new() { Description = "選擇影像資料夾（僅檢測第一層）" };

                if(dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                FolderReplayImageSource replay = new(dialog.SelectedPath);
                files  = replay.Paths.ToArray();
                source = replay;

                if(files.Length == 0)
                {
                    throw new InvalidOperationException("資料夾內沒有支援的影像檔案。");
                }
            }
            else
            {
                string? file = SelectImage(this);

                if(file is null)
                {
                    return;
                }
                files  = [file];
                source = new FileImageSource(file);
            }
            string   serial  = _serial.Text.Trim();
            string   lot     = _lot.Text.Trim();
            TimeSpan timeout = TimeSpan.FromSeconds((double)_timeout.Value);
            await RunProductionAsync(published, source, files, serial, lot, timeout);
        }

        private void OpenLoopback()
        {
            Require(SecurityPermission.Inspect);
            _license.Require(LicenseFeature.Communication);

            if(_runtime.State != RuntimeState.Ready || _job is not null)
            {
                throw new InvalidOperationException("目前執行核心無法開始新的離線服務。");
            }
            RecipeSummary        selected     = SelectedRecipe(_productionRecipes) ?? throw new InvalidOperationException("請先選擇已發佈配方。");
            PublishedRecipe      recipe       = _recipes.LoadPublished(selected.Id, selected.Version);
            AuthSession          actorSession = _session!;
            using LoopbackDialog dialog       = new(Path.Combine(_dataRoot, "Recovery", "Requests"), recipe, _runtime, TimeSpan.FromSeconds((double)_timeout.Value), () => ReferenceEquals(_session, actorSession) && _license.Allows(LicenseFeature.Communication) && _license.Allows(LicenseFeature.Inspect) && _security.IsAuthorized(actorSession, SecurityPermission.Inspect), (action, target, outcome) => _security.Audit(actorSession, action, target, outcome), actorSession.Username);
            dialog.ShowDialog(this);
            UpdateBusy();

            if(_session is not null)
            {
                RefreshHistory();
            }
        }

        /// <summary>先保存開批計畫，再逐件檢測並依已提交結果結批，雙視窗保留最近完成工件。</summary>
        private async Task RunProductionAsync(PublishedRecipe recipe, IImageSource source, string[] files, string serialPrefix, string lot, TimeSpan timeout)
        {
            Require(SecurityPermission.Inspect);
            Audit("inspection-batch", $"{recipe.Recipe.Id:N}/v{recipe.Recipe.Version}", "requested");
            AuthSession session = _session!;
            string      actor   = session.Username;
            BeginJob();
            _productionJob = true;
            UpdateBusy();
            CancellationToken token = _job!.Token;
            int               ok    = 0, ng = 0, error = 0, done = 0;
            _progress.Maximum = files.Length;
            _progress.Value   = 0;
            ClearProductionResult();
            _productionStatus.ForeColor = _batchInfo.ForeColor;
            _productionStatus.BackColor = Color.LemonChiffon;
            _productionStatus.Text      = "等待結果";
            _batchInfo.Text             = "準備檢測";
            string                          batchState = "批次完成";
            ProductionBatchRepository       batches    = new(_dataRoot, _results);
            ProductionBatchRepository.Plan? batch      = null;
            ProductionBatchRepository.State completion = ProductionBatchRepository.State.Completed;

            try
            {
                if(source is SimulatorCameraDevice camera)
                {
                    _license.Require(LicenseFeature.Camera);
                    _batchInfo.Text = $"連線離線模擬相機 · {camera.CameraId}";
                    await camera.ConnectAsync(token);
                    files             = camera.CopyPaths();
                    _progress.Maximum = files.Length;
                }

                if(files.Length == 0)
                {
                    throw new InvalidOperationException("沒有可檢測的影像。");
                }
                batch = batches.Begin(recipe, lot, actor, source.CameraId, files, serialPrefix);
                _security.Audit(session, "production-batch-open", batch.Id.ToString("N"), "success");

                for(int i = 0; i < files.Length; i++)
                {
                    token.ThrowIfCancellationRequested();

                    while(_pauseGate is { } gate)
                    {
                        _runtime.PauseAtBoundary();

                        try
                        {
                            _batchInfo.Text = $"已暫停 · {done}/{files.Length} · OK {ok} / NG {ng} / 錯誤 {error}";
                            UpdateSystemStatus();
                            await gate.Task.WaitAsync(token);
                        }
                        finally
                        {
                            _runtime.ResumeFromPause();
                        }
                        token.ThrowIfCancellationRequested();
                    }
                    _license.Require(LicenseFeature.Inspect);

                    if(source is SimulatorCameraDevice)
                    {
                        _license.Require(LicenseFeature.Camera);
                    }
                    _security.Require(_session, SecurityPermission.Inspect, touch: false);
                    _batchInfo.Text = $"執行 {i + 1}/{files.Length} · {Path.GetFileName(files[i])}";
                    ProductionBatchRepository.Workpiece item   = batch.Workpieces[i];
                    using InspectionOutput              output = await _runtime.InspectAsync(recipe, source, files[i], item.Serial, lot, timeout, token, persist: true, render: true, actor: actor, requestId: item.RequestId);
                    done++;
                    _lastCycleMs = output.Record.ElapsedMs;
                    InspectionStatus status = output.Record.Status;

                    if(status == InspectionStatus.OK)
                    {
                        ok++;
                    }
                    else if(status == InspectionStatus.NG)
                    {
                        ng++;
                    }
                    else
                    {
                        error++;
                    }

                    if(!ReferenceEquals(_session, session))
                    {
                        batchState = "批次已停止";
                        completion = ProductionBatchRepository.State.Stopped;
                        break;
                    }
                    ShowOutputImage(_productionImage, output, recipe);
                    _productionView.LoadFindings(output.Record, output.Overlay is not null);
                    _lastProductionRequestId = output.Record.RequestId;
                    InspectionRecord record = output.Record;
                    _productionResult.Text      = $"序號：{record.Serial}   批號：{record.Lot}   v{record.RecipeVersion}   {record.ElapsedMs:F2} ms" + Environment.NewLine + string.Join("　", record.Tools.Select(tool => $"{tool.Name} · {tool.Status}")) + Environment.NewLine + Environment.NewLine + FormatRecord(record);
                    _productionStatus.Text      = status.ToString();
                    _productionStatus.ForeColor = StatusColor(status);

                    _productionStatus.BackColor = status switch
                                                  {
                                                      InspectionStatus.OK                           => Color.FromArgb(211, 241, 209),
                                                      InspectionStatus.NG or InspectionStatus.ERROR => Color.FromArgb(255, 218, 222),
                                                      var _                                         => Color.LemonChiffon,
                                                  };
                    _progress.Value = done;
                    _batchInfo.Text = $"{done}/{files.Length} · OK {ok} / NG {ng} / 錯誤 {error}";

                    if(status is not (InspectionStatus.OK or InspectionStatus.NG))
                    {
                        batchState = "檢測異常";
                        completion = ProductionBatchRepository.State.Faulted;
                        SetFooter($"檢測異常，批次已停止：{status}");
                        break;
                    }
                }

                if(token.IsCancellationRequested)
                {
                    batchState = "批次已停止";
                    completion = ProductionBatchRepository.State.Stopped;
                    SetFooter($"批次已停止，完成 {done}/{files.Length}");
                }
                else if(done == files.Length && error == 0)
                {
                    SetFooter($"批次完成：OK {ok} / NG {ng}");
                }
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested)
            {
                batchState = "批次已停止";
                completion = ProductionBatchRepository.State.Stopped;
                SetFooter($"批次已停止，完成 {done}/{files.Length}");
            }
            catch(Exception ex)
            {
                batchState = "檢測異常";
                completion = ProductionBatchRepository.State.Faulted;
                ClearProductionResult();
                _productionStatus.Text      = "ERROR";
                _productionStatus.ForeColor = StatusColor(InspectionStatus.ERROR);
                _productionStatus.BackColor = Color.FromArgb(255, 218, 222);
                _productionResult.Text      = ex.Message;
                throw;
            }
            finally
            {
                if(source is SimulatorCameraDevice camera)
                {
                    try
                    {
                        await camera.DisconnectAsync();
                    }
                    catch(Exception disconnectError)
                    {
                        ReportError(disconnectError);
                    }
                }
                _productionJob   = false;
                _pauseGate       = null;
                _batchPause.Text = "暫停";

                if(_productionStatus.Text == "等待結果")
                {
                    _productionStatus.Text = "未檢測";
                }
                _batchInfo.Text = $"{batchState} · {done}/{files.Length} · OK {ok} / NG {ng} / 錯誤 {error}";

                if(batch is not null)
                {
                    try
                    {
                        ProductionBatchRepository.Summary summary = await Task.Run(() => batches.Close(batch.Id, completion));
                        _security.Audit(session, "production-batch-close", batch.Id.ToString("N"), completion.ToString());
                        _batchInfo.Text = $"{batchState} · {summary.Display}";
                    }
                    catch(Exception closeError)
                    {
                        _batchInfo.Text = $"批次 {batch.Id:N} 結批未完成，保留開批計畫。";
                        ReportError(closeError);
                    }
                }
                EndJob();
                Safe(UpdateSystemStatus);

                if(_session is not null && !_closeRequested)
                {
                    try
                    {
                        await RefreshHistoryAsync(_appliedFilter, 0, recount: true);
                    }
                    catch(Exception historyError)
                    {
                        ReportError(historyError);
                    }
                }
            }
        }

        /// <summary>提供淺色生產與歷史區域使用的深色判定文字。</summary>
        private static Color StatusColor(InspectionStatus status) => status switch
                                                                     {
                                                                         InspectionStatus.OK                           => Color.FromArgb(0, 80, 0),
                                                                         InspectionStatus.NG or InspectionStatus.ERROR => Color.DarkRed,
                                                                         InspectionStatus.TIMEOUT                      => Color.FromArgb(112, 64, 0),
                                                                         var _                                         => Color.DarkSlateGray,
                                                                     };

        private static string FormatRecord(InspectionRecord record)
        {
            List<string> lines = new()
            {
                $"結果：{record.Status}   耗時：{record.ElapsedMs:F2} ms", $"時間：{record.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}", $"序號：{record.Serial}   批號：{record.Lot}", $"操作者：{record.Actor ?? "未記錄"}", $"配方：{record.RecipeId} / v{record.RecipeVersion}", $"配方 SHA-256：{record.RecipeHash}", $"來源：{record.Source}", $"影像 SHA-256：{record.SourceHash}", $"Request ID：{record.RequestId}", $"來源識別：{record.CameraId ?? "未記錄"} / Trigger ID：{record.TriggerId?.ToString() ?? "未記錄"}",
                record.Frame is { } frame ? $"Frame ID：{frame.FrameId} · {frame.Width}×{frame.Height} · {frame.PixelFormat} · Stride {frame.Stride}" : "未取得有效影像 Frame", record.Detail, "", "檢測工具",
            };

            foreach(ToolResult tool in record.Tools)
            {
                lines.Add($"{tool.Name} | {tool.Status} | {tool.ElapsedMs:F2} ms | {tool.Detail}");

                foreach(Finding finding in tool.Findings)
                {
                    lines.Add($"  ROI {finding.X},{finding.Y} {finding.Width}×{finding.Height}   面積 {finding.Area}");
                }

                foreach(ImageMeasurement measurement in tool.Measurements ?? [])
                {
                    lines.Add($"  {measurement.Name}: {measurement.Value:G9} {measurement.Unit}" + (measurement.Nominal.HasValue ? $" / Nominal {measurement.Nominal.Value:G9}" : "") + (measurement.LowerLimit.HasValue ? $" / 下限 {measurement.LowerLimit.Value:G9}" : "") + (measurement.UpperLimit.HasValue ? $" / 上限 {measurement.UpperLimit.Value:G9}" : "") + (measurement.Result.HasValue ? $" / {measurement.Result.Value}" : ""));
                }

                foreach(CodeObservation code in tool.Codes ?? [])
                {
                    lines.Add($"  QR: {code.Text ?? "未解碼"}  角點 {string.Join(" / ", code.Corners.Select(p => $"({p.X:F2},{p.Y:F2})"))}");
                }

                foreach(AiObjectObservation item in tool.AiObjects ?? [])
                {
                    lines.Add($"  AI {item.Label} ({item.ClassIndex}) {item.Confidence:P2} / {item.X:F2},{item.Y:F2} {item.Width:F2}×{item.Height:F2}");
                }

                foreach(DecodedBarcode code in tool.Barcodes ?? [])
                {
                    lines.Add($"  {code.Kind}: {code.Text}  解碼定位點 {string.Join(" / ", code.Points.Select(p => $"({p.X:F2},{p.Y:F2})"))}");
                }

                if(tool.Ocr is { } ocr)
                {
                    lines.Add($"  OCR: {ocr.Text} / 引擎信心 {ocr.MeanConfidence:P2}");

                    foreach(OcrWord word in ocr.Words)
                    {
                        lines.Add($"  文字框 {word.Text}: {word.Confidence:P2} / {word.Bounds.X},{word.Bounds.Y} {word.Bounds.Width}×{word.Bounds.Height}");
                    }
                }
            }
            return string.Join(Environment.NewLine, lines);
        }

        private async void RefreshHistory()
        {
            try
            {
                await RefreshHistoryAsync(_appliedFilter, 0, recount: true);
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private async Task RefreshHistoryAsync(ResultRepository.Filter filter, int offset, bool recount)
        {
            if(_session is null || _job is not null || _closeRequested)
            {
                return;
            }
            Require(SecurityPermission.View);
            AuthSession       session  = _session;
            InspectionRecord? selected = _historyGrid.CurrentRow?.Tag as InspectionRecord;
            _historyQueryActive = true;
            BeginJob();

            try
            {
                CancellationToken token = _job!.Token;
                SetFooter("背景查詢檢測歷史…");
                HistoryReviewPage          page   = await _historyReview.QueryAsync(filter, HistoryPageSize, offset, token);
                ResultRepository.Aggregate counts = recount || _historyCounts is null ? await _historyReview.CountAsync(filter, token) : _historyCounts;
                token.ThrowIfCancellationRequested();

                if(!ReferenceEquals(_session, session))
                {
                    throw new UnauthorizedAccessException("歷史查詢權限已失效。");
                }
                Require(SecurityPermission.View);
                _appliedFilter  = filter;
                _historyOffset  = page.Offset;
                _historyHasMore = page.HasMore;
                _historyCounts  = counts;
                long first = page.Records.Count == 0 ? 0 : (long)page.Offset + 1;
                long last  = (long)page.Offset + page.Records.Count;
                _historySummary.Text = $"符合 {counts.Total:N0} 筆（{first:N0}–{last:N0}；第 {page.Offset / HistoryPageSize + 1} 頁） · " + $"OK {counts.OK:N0} / NG {counts.NG:N0} / ERROR {counts.ERROR:N0} / TIMEOUT {counts.TIMEOUT:N0} / 未檢測 {counts.NOT_INSPECTED:N0} · " + $"良率（OK+NG）{(counts.Yield.HasValue ? counts.Yield.Value.ToString("P2") : "無有效樣本")}";
                StorageCapacity capacity = _results.Capacity;

                _storageInfo.Text = capacity.Level switch
                                    {
                                        StorageCapacityLevel.Critical => $"磁碟空間不足 {capacity.FreeBytes    / 1048576d:F0} MiB（低於 {capacity.MinimumBytes / 1048576d:F0} MiB）",
                                        StorageCapacityLevel.Warning  => $"容量預警：磁碟可用 {capacity.FreeBytes / 1048576d:F0} MiB（低於 {capacity.WarningBytes / 1048576d:F0} MiB）",
                                        StorageCapacityLevel.Unknown  => "磁碟容量無法取得 · 禁止接收新工件",
                                        var _                         => $"磁碟可用 {capacity.FreeBytes / (1024d * 1024 * 1024):F1} GiB",
                                    };

                _storageInfo.ForeColor = capacity.Level switch
                                         {
                                             StorageCapacityLevel.Critical or StorageCapacityLevel.Unknown => StatusColor(InspectionStatus.ERROR),
                                             StorageCapacityLevel.Warning                                  => StatusColor(InspectionStatus.TIMEOUT),
                                             var _                                                         => StatusColor(InspectionStatus.NOT_INSPECTED),
                                         };
                _loadingHistory = true;

                try
                {
                    _history.Clear();
                    _history.AddRange(page.Records);
                    _historyGrid.Rows.Clear();
                    int index = -1;

                    foreach(InspectionRecord record in _history)
                    {
                        int i = _historyGrid.Rows.Add(record.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), record.Serial, record.Lot, record.RecipeVersion, record.Status, record.ElapsedMs.ToString("F2"));
                        _historyGrid.Rows[i].Tag = record;
                        DataGridViewCellStyle statusStyle                      = _historyGrid.Rows[i].Cells[4].Style;
                        statusStyle.ForeColor = statusStyle.SelectionForeColor = StatusColor(record.Status);

                        if(record.RequestId == selected?.RequestId)
                        {
                            index = i;
                        }
                    }

                    if(_historyGrid.Rows.Count > 0)
                    {
                        _historyGrid.CurrentCell = _historyGrid.Rows[Math.Max(index, 0)].Cells[0];
                    }
                }
                finally
                {
                    _loadingHistory = false;
                }
                SetFooter("歷史查詢完成。");
            }
            catch(OperationCanceledException) when(_job?.IsCancellationRequested == true)
            {
                SetFooter("歷史查詢已取消；保留上一頁資料。");
            }
            finally
            {
                _historyQueryActive = false;
                EndJob();
            }

            if(!_closeRequested && _session is not null)
            {
                ShowHistorySelection(false);
            }
        }

        private void ApplyHistoryFilter()
        {
            string?         serial = string.IsNullOrWhiteSpace(_historySerial.Text) ? null : _historySerial.Text.Trim();
            string?         lot    = string.IsNullOrWhiteSpace(_historyLot.Text) ? null : _historyLot.Text.Trim();
            DateTimeOffset? from   = _historyFrom.Checked ? new DateTimeOffset(_historyFrom.Value) : null;
            DateTimeOffset? to     = _historyTo.Checked ? new DateTimeOffset(_historyTo.Value) : null;

            if(from >= to)
            {
                throw new ArgumentException("起始時間必須早於結束時間（不含）。");
            }
            Guid? requestId = null;

            if(!string.IsNullOrWhiteSpace(_historyRequest.Text))
            {
                if(!Guid.TryParse(_historyRequest.Text.Trim(), out Guid id) || id == Guid.Empty)
                {
                    throw new ArgumentException("Record／Request ID 格式無效。");
                }
                requestId = id;
            }
            RecipeSummary?          recipe = SelectedRecipe(_historyRecipe);
            ResultRepository.Filter filter = new(from, to, RecipeId: recipe?.Id, RecipeVersion: recipe?.Version, Serial: serial, Lot: lot, Status: _historyStatus.SelectedItem is InspectionStatus status ? status : null, RequestId: requestId, CameraId: string.IsNullOrWhiteSpace(_historyCamera.Text) ? null : _historyCamera.Text.Trim());
            ApplyHistoryFilterAsync(filter);
        }

        /// <summary>清除畫面上的查詢條件並重讀所有歷史紀錄。</summary>
        private void ResetHistoryFilter()
        {
            ClearHistoryFilterInputs();
            ApplyHistoryFilterAsync(new ResultRepository.Filter());
        }

        /// <summary>重設歷史查詢欄位，交由呼叫端決定要套用的條件。</summary>
        private void ClearHistoryFilterInputs()
        {
            _historySerial.Clear();
            _historyLot.Clear();
            _historyRequest.Clear();
            _historyCamera.Clear();
            _historyRecipe.SelectedIndex = 0;
            _historyFrom.Checked         = _historyTo.Checked = false;
            _historyStatus.SelectedIndex = 0;
        }

        private async void ApplyHistoryFilterAsync(ResultRepository.Filter filter)
        {
            try
            {
                await RefreshHistoryAsync(filter, 0, recount: true);
            }
            catch(Exception ex)
            {
                ReportError(ex);
            }
        }

        private void UpdateHistorySelectionButtons()
        {
            bool selected                                                 = _job is null && _session is not null && _license.IsValid && _historyGrid.CurrentRow?.Tag is InspectionRecord;
            _historyRecipeButton.Enabled   = _historyGoldenButton.Enabled = _resultImageButton.Enabled = _originalImageButton.Enabled = selected;
            _historyTimelineButton.Enabled = selected;
            _historyReplayButton.Enabled   = selected && _runtime.State == RuntimeState.Ready && _license.Allows(LicenseFeature.Inspect) && _session?.Role is SecurityRole.Administrator or SecurityRole.Engineer or SecurityRole.Operator;
        }

        /// <summary>載入所選歷史紀錄；只有疊圖的實際來源工具可提供自動定位。</summary>
        private void ShowHistorySelection(bool original)
        {
            UpdateHistorySelectionButtons();

            if(_job is not null || _session is null)
            {
                return;
            }
            Require(SecurityPermission.View);
            _historyView.Clear();
            _historyImageTitle.Text = "全圖";
            InspectionRecord? record = _historyGrid.CurrentRow?.Tag as InspectionRecord;

            if(record is null)
            {
                _historyDetails.Clear();
                return;
            }
            _historyDetails.Text = FormatRecord(record);

            try
            {
                ResultRepository.RecordArtifactStates states = _results.GetArtifactRetentionStates(record.RequestId) ?? throw new InvalidDataException("歷史紀錄已不存在或無法取得封存狀態。");
                _historyDetails.AppendText($"\r\n來源影像：{ArtifactStateText(states.Source)}；檢測 CSV：{ArtifactStateText(states.InspectionCsv)}；量測 CSV：{ArtifactStateText(states.MeasurementCsv)}");
                byte[]? bytes = original ? _results.ReadSource(record.RequestId) : _results.ReadOverlay(record.RequestId);

                if(!original && (bytes is null || bytes.Length == 0))
                {
                    bytes    = _results.ReadSource(record.RequestId);
                    original = true;

                    if(bytes is { Length: > 0 })
                    {
                        _historyDetails.AppendText(Environment.NewLine + "此紀錄沒有儲存疊圖，改顯示原始影像。");
                    }
                }

                if(bytes is null || bytes.Length == 0)
                {
                    _historyDetails.AppendText(Environment.NewLine + "無儲存的影像。");
                    return;
                }
                using VisionImage native = NativeInspector.Open(bytes);

                if(original)
                {
                    _historyImage.SetNativeImage(native);
                }
                else
                {
                    _historyImage.SetImage(NativeInspector.Preview(native));
                }
                _historyImageTitle.Text = original ? "全圖 · 原始影像" : "全圖 · 檢測疊圖";
                _historyView.LoadFindings(record, !original);
            }
            catch(Exception ex)
            {
                _historyDetails.AppendText(Environment.NewLine + "影像讀取失敗：" + ex.Message);
            }
        }

        private static string ArtifactStateText(RetainedArtifact.State? state) => state switch
                                                                                  {
                                                                                      RetainedArtifact.State.Hot                 => "原始檔",
                                                                                      RetainedArtifact.State.Retained            => "已驗證 ZIP 封存",
                                                                                      RetainedArtifact.State.RetainedWithHotCopy => "已驗證 ZIP／原始檔尚保留",
                                                                                      null                                       => "未保存",
                                                                                      var _                                      => "未知狀態",
                                                                                  };

        /// <summary>載入紀錄鎖定的配方，查看金樣本時同步清除原本的缺陷定位。</summary>
        private async Task LoadHistoryDetailsAsync(bool showGolden)
        {
            Require(SecurityPermission.View);
            InspectionRecord record = _historyGrid.CurrentRow?.Tag as InspectionRecord ?? throw new InvalidOperationException("請選擇歷史紀錄。");

            if(_job is not null)
            {
                return;
            }
            BeginJob();

            try
            {
                HistoryReviewDetails details = await _historyReview.LoadAsync(record.RequestId, _job!.Token);
                _job.Token.ThrowIfCancellationRequested();
                Require(SecurityPermission.View);
                Recipe recipe = details.Recipe.Recipe;
                _historyDetails.Text = FormatRecord(details.Record) + "\r\n\r\n當時不可變配方：" + $"\r\n產品：{recipe.Product} / 料號：{recipe.PartNumber}\r\n版本：{recipe.Version} / SHA-256：{details.Recipe.Hash}" + $"\r\n{details.ReplayBlockedReason ?? "配方校正與影像目前符合離線重檢前提。"}\r\n\r\n" + RecipeReviewService.Describe(details.Recipe);

                if(showGolden)
                {
                    _historyView.Clear();
                    _historyImageTitle.Text = "全圖 · 金樣本";

                    if(details.GoldenBytes is { } golden)
                    {
                        using VisionImage   image       = NativeInspector.Open(golden);
                        CalibrationVersion? calibration = details.Recipe.Calibration ?? recipe.Calibration;
                        using VisionImage?  corrected   = calibration is { } c && details.Record.Timestamp >= c.CreatedUtc && details.Record.Timestamp < c.ExpiresUtc ? c.Undistort(image, details.Record.Timestamp) : null;
                        PlanarImagePlane    plane       = corrected is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted;
                        _historyImage.SetNativeImage(corrected ?? image, calibration: recipe.PlanarCalibration, plane: plane, planeIdentity: PlaneIdentity(recipe, plane, calibration), asOf: details.Record.Timestamp);
                        _historyView.LoadFindings(details.Record, overlay: false);
                        SetFooter(corrected is null ? "當時 Golden Sample（原圖）。" : "當時 Golden Sample（套用鎖定的內參校正）。");
                    }
                    else
                    {
                        SetFooter("該配方沒有 Golden Sample。");
                    }
                }
                else
                {
                    SetFooter("已載入當時的 Recipe 完整設定（唯讀）。");
                }
            }
            finally
            {
                EndJob();
            }
        }

        /// <summary>離線重檢所選歷史工件，使用重檢影像更新雙視窗並保留原紀錄。</summary>
        private async Task ReplayHistoryAsync()
        {
            Require(SecurityPermission.View);
            Require(SecurityPermission.Inspect);

            if(_job is not null || _runtime.State != RuntimeState.Ready)
            {
                throw new InvalidOperationException("Runtime 未就緒。");
            }
            InspectionRecord original = _historyGrid.CurrentRow?.Tag as InspectionRecord ?? throw new InvalidOperationException("請選擇歷史紀錄。");
            string           actor    = _session!.Username;
            BeginJob();

            try
            {
                using HistoryReplayResult replay = await _historyReview.ReplayAsync(original.RequestId, TimeSpan.FromSeconds((double)_timeout.Value), _job!.Token, render: true, actor: actor);
                Require(SecurityPermission.View);

                // The replay service validates the exact historical snapshot. Preserve
                // native pixels from the actual replay stage, not the persisted bitmap.
                PublishedRecipe recipe = _recipes.LoadPublished(original.RecipeId, original.RecipeVersion);

                if(recipe.Hash != original.RecipeHash)
                {
                    throw new InvalidDataException("歷史配方完整性不符。");
                }
                ShowOutputImage(_historyImage, replay.Output, recipe);
                _historyImageTitle.Text = "全圖 · 離線重檢";
                _historyView.LoadFindings(replay.Output.Record, replay.Output.Overlay is not null);
                _historyDetails.Text = $"【離線重檢】{replay.Notice}\r\n原始 Request：{original.RequestId} / {original.Status}\r\n" + "\r\n【逐工具與量測比對】\r\n" + replay.Comparison + "\r\n\r\n" + FormatRecord(replay.Output.Record) + "\r\n\r\n【原始量產紀錄】\r\n" + FormatRecord(original);
                SetFooter($"離線重檢完成：{replay.Output.Record.Status}；未變更歷史紀錄。");
            }
            finally
            {
                EndJob();
            }
        }

        private void ExportHistory()
        {
            using SaveFileDialog dialog = new() { Filter = "CSV 檔案|*.csv", FileName = $"VisionPro-{DateTime.Now:yyyyMMdd-HHmmss}.csv", OverwritePrompt = false };

            if(dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            Require(SecurityPermission.View);
            _license.Require(LicenseFeature.ExportResults);
            Audit("history-export", "CSV", "requested");
            _results.ExportCsv(dialog.FileName, _appliedFilter);
            SetFooter("已匯出符合目前篩選條件的完整歷史資料：" + dialog.FileName);
            Audit("history-export", "CSV", "success");
        }

        /// <summary>讀取目前篩選結果、載入 Recipe 規格並顯示可重新分析的品質報表。</summary>
        private async Task ShowQualityAsync()
        {
            Require(SecurityPermission.View);
            _license.Require(LicenseFeature.ExportResults);

            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測。");
            }
            ResultRepository.Filter filter  = _appliedFilter;
            AuthSession             session = _session!;
            BeginJob();
            CancellationToken token = _job!.Token;

            try
            {
                SetFooter("品質報表計算中…");

                (QualityStatistics.Report Report, IReadOnlyList<QualityStatistics.CapabilitySpecification> Specifications, Guid[] RecipeIds) analysis = await Task.Run(() =>
                {
                    IReadOnlyList<InspectionRecord>                          records        = _results.ReadQualitySnapshot(filter, token);
                    Guid[]                                                   recipeIds      = records.Select(record => record.RecipeId).Distinct().ToArray();
                    IReadOnlyList<QualityStatistics.CapabilitySpecification> specifications = _capabilitySpecifications.LoadForRecipes(recipeIds);
                    QualityStatistics.Report                                 report         = QualityStatistics.Analyze(records, TimeZoneInfo.Local, specifications, token);
                    return (Report: report, Specifications: specifications, RecipeIds: recipeIds);
                }, token);
                SpcSettingsStore         spcStore = new(Path.Combine(_dataRoot, "Config", "Spc"));
                QualityStatistics.Report report   = await Task.Run(() => spcStore.Apply(analysis.Report, token), token);
                token.ThrowIfCancellationRequested();
                Require(SecurityPermission.View);
                _license.Require(LicenseFeature.ExportResults);
                using QualityReportDialog dialog = new(report, () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.ExportResults) && _security.IsAuthorized(session, SecurityPermission.View), (action, target, outcome) => _security.Audit(session, action, target, outcome), spcStore: spcStore, configureAuthorized: () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(session, SecurityPermission.EditRecipes), recipeSpcStore: _capabilitySpecifications);
                SetFooter("品質報表完成：" + report.Totals.Total.ToString("N0") + " 筆資料。");
                dialog.ShowDialog(this);
            }
            finally
            {
                EndJob();
            }
        }

        /// <summary>以目前管理員工作階段授權建立獨立 Results ZIP 備份。</summary>
        private void BackupHistory()
        {
            Require(SecurityPermission.ManageUsers);
            AuthSession session = _session!;
            bool Authorized() => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers);
            using SaveFileDialog dialog = new() { Filter = "檢測資料 ZIP 備份|*.zip", FileName = $"VisionPro-results-{DateTime.Now:yyyyMMdd-HHmmss}.zip", OverwritePrompt = false };

            if(dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            if(!Authorized())
            {
                throw new UnauthorizedAccessException("檢測資料備份僅限管理員。");
            }
            Audit("history-backup", "Results", "requested");
            _results.Backup(dialog.FileName, Authorized);
            Audit("history-backup", "Results", "success");
            SetFooter("已完成檢測資料 ZIP 備份及完整性檢查。");
        }

        /// <summary>驗證目前管理員工作階段並將 Results ZIP 還原至全新目錄。</summary>
        private async Task RestoreHistoryAsync()
        {
            Require(SecurityPermission.ManageUsers);
            AuthSession session = _session!;
            bool Authorized() => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(session, SecurityPermission.ManageUsers);

            if(_job is not null)
            {
                throw new InvalidOperationException("請先停止檢測。");
            }
            using OpenFileDialog archive = new() { Filter = "檢測資料 ZIP 備份|*.zip", CheckFileExists = true };

            if(archive.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            using FolderBrowserDialog folder = new() { Description = "選擇還原上層資料夾；將建立新目錄，不覆寫現有資料" };

            if(folder.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            if(!Authorized())
            {
                throw new UnauthorizedAccessException("檢測資料還原僅限管理員。");
            }
            string destination = Path.Combine(folder.SelectedPath, $"VisionPro-Restored-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            string activeRoot  = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(_dataRoot, "Results")));

            if(Path.GetFullPath(destination).StartsWith(activeRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("還原目錄不可位於現行 Results 內。");
            }
            Audit("history-restore", Path.GetFileName(archive.FileName), "requested");
            BeginJob();

            try
            {
                SetFooter("正在驗證備份及還原至新目錄…");
                await Task.Run(() => ResultRepository.Restore(archive.FileName, destination, Authorized));
                AppLog.For("Application", nameof(MainForm), "RESTORE_COMPLETE").Information("檢測資料還原完成：{Destination}", destination);
                Audit("history-restore", Path.GetFileName(destination), "success");
                SetFooter("已驗證並還原至：" + destination);
            }
            finally
            {
                EndJob();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_job is not null)
            {
                e.Cancel        = true;
                _closeRequested = true;
                _job.Cancel();
                SetFooter("正在取消檢測，結束後關閉。");
            }
            else if(_session is not null && !CanReplaceDraft())
            {
                _closeRequested = false;
                e.Cancel        = true;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _sessionTimer.Stop();
            _sessionTimer.Dispose();
            Application.RemoveMessageFilter(this);

            if(_session is not null)
            {
                try
                {
                    _security.Logout(_session);
                }
                catch(Exception ex)
                {
                    Trace.WriteLine(ex);
                }
                _session = null;
            }
            base.OnFormClosed(e);
        }

        /// <summary>取消目前工作階段長作業，並釋放不在控制項樹內的工程視窗。</summary>
        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                if(!_sessionOperationsDisposed)
                {
                    _sessionOperations.Cancel();
                    _sessionOperations.Dispose();
                    _sessionOperationsDisposed = true;
                }
                _engineeringDialog?.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class HostMaintenanceLease : IDisposable
        {
            public void Dispose()
            {
            }
        }

        private sealed record RecipeChoice(RecipeSummary Item)
        {
            public override string ToString() => $"{Item.Product} / {Item.PartNumber} · v{Item.Version} · {Item.Id.ToString("N")[..8]}";
        }
    }
}
