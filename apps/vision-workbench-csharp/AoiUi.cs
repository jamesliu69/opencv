using System.Globalization;

namespace VisionWorkbench;

/// <summary>共用 AOI 分頁的表單、預覽與背景工作狀態。</summary>
internal abstract class AoiPaneBase : UserControl, IWorkbenchActivity
{
    /// <summary>左側可捲動參數表單、右側影像與底部執行狀態。</summary>
    protected readonly FlowLayoutPanel FormPanel = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(10) };
    protected readonly Panel ContentPanel = new() { Dock = DockStyle.Fill, Padding = new Padding(4) };
    protected readonly Label Status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, Padding = new Padding(10, 5, 10, 5), Text = "請載入影像或配方。" };
    protected bool Busy { get; private set; }

    /// <summary>讓主視窗在原生運算仍持有影像期間延後關閉。</summary>
    public bool IsBusy => Busy;

    /// <summary>以配置表保留預覽空間，讓參數超過高度時使用標準捲動。</summary>
    protected AoiPaneBase()
    {
        Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 390));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.Controls.Add(FormPanel, 0, 0);
        layout.Controls.Add(ContentPanel, 1, 0);
        layout.Controls.Add(Status, 0, 1);
        layout.SetColumnSpan(Status, 2);
        Controls.Add(layout);
    }

    /// <summary>新增可換行的短說明，避免長路徑撐大表單。</summary>
    protected Label Hint(string text)
    {
        var label = new Label { Text = text, AutoSize = true, MaximumSize = new Size(345, 0), Margin = new Padding(3, 4, 3, 8) };
        FormPanel.Controls.Add(label);
        return label;
    }

    /// <summary>將同一列的參數並排，寬度不足時換行。</summary>
    protected FlowLayoutPanel Row()
    {
        var row = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(350, 0), WrapContents = true, Margin = new Padding(0, 2, 0, 4) };
        FormPanel.Controls.Add(row);
        return row;
    }

    /// <summary>新增按鈕並統一把驗證或輸出錯誤顯示在狀態列。</summary>
    protected Button Button(Control parent, string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(85, 30), Margin = new Padding(2) };
        button.Click += (_, _) => Try(action);
        parent.Controls.Add(button);
        return button;
    }

    /// <summary>新增帶標籤的輸入欄，允收上限可留空。</summary>
    protected TextBox Field(Control parent, string text, string value, int width = 76)
    {
        var group = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(2) };
        group.Controls.Add(new Label { Text = text, AutoSize = true });
        var input = new TextBox { Text = value, Width = width, AccessibleName = text };
        group.Controls.Add(input);
        parent.Controls.Add(group);
        return input;
    }

    /// <summary>新增只能選擇既定功能的下拉選單。</summary>
    protected ComboBox Choice(Control parent, params string[] items)
    {
        var choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 108, Margin = new Padding(2) };
        choice.Items.AddRange(items);
        choice.SelectedIndex = 0;
        parent.Controls.Add(choice);
        return choice;
    }

    /// <summary>建立固定欄名的唯讀單選結果表格。</summary>
    protected ListView Table(params (string Text, int Width)[] columns)
    {
        var table = new ListView { Width = 345, Height = 145, View = View.Details, FullRowSelect = true, GridLines = true, MultiSelect = false, HideSelection = false };
        foreach (var column in columns) table.Columns.Add(column.Text, column.Width);
        FormPanel.Controls.Add(table);
        return table;
    }

    /// <summary>建立可切換的原圖、標註或統計圖預覽。</summary>
    protected static ImageView Preview(TabControl tabs, string title)
    {
        var page = new TabPage(title);
        var view = new ImageView { Dock = DockStyle.Fill };
        page.Controls.Add(view);
        tabs.TabPages.Add(page);
        return view;
    }

    /// <summary>在表單事件邊界顯示錯誤，保留使用者原有輸入。</summary>
    protected void Try(Action action)
    {
        if (Busy) return;
        try { action(); }
        catch (Exception error) { Status.Text = error.Message; }
    }

    /// <summary>在背景執行影像運算，期間鎖定表單，完成後才採用輸出。</summary>
    protected async void Work<T>(string message, Func<T> operation, Action<T> accept)
    {
        if (Busy) return;
        Busy = true;
        FormPanel.Enabled = false;
        Status.Text = message;
        try
        {
            T result = await Task.Run(operation);
            if (IsDisposed)
            {
                if (result is IDisposable disposable) disposable.Dispose();
                return;
            }
            accept(result);
        }
        catch (Exception error)
        {
            if (!IsDisposed) Status.Text = error.Message;
        }
        finally
        {
            Busy = false;
            if (!IsDisposed) FormPanel.Enabled = true;
        }
    }

    /// <summary>以不隱式截斷的方式讀取必填整數。</summary>
    protected static int Integer(TextBox input)
    {
        if (!int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            throw new ArgumentException($"{input.AccessibleName}須為整數。");
        return value;
    }

    /// <summary>空白上限代表不限，其餘內容依整數規則驗證。</summary>
    protected static int? OptionalInteger(TextBox input) => string.IsNullOrWhiteSpace(input.Text) ? null : Integer(input);

    /// <summary>空白代表尚未校正；其餘比例須為有限正數。</summary>
    protected static double? Scale(TextBox input)
    {
        if (string.IsNullOrWhiteSpace(input.Text)) return null;
        if (!double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) ||
            !double.IsFinite(scale) || scale is < 1e-9 or > 1e9)
            throw new ArgumentException("比例須為 10⁻⁹ 至 10⁹ 之間的 px/mm 數值。");
        return scale;
    }

    /// <summary>將畫面位置換算為可到達右下邊線的原圖邊界座標。</summary>
    protected static Point? BoundaryPoint(ImageView view, Point screen, bool clamp = false)
    {
        if (view.CurrentImage is not Bitmap image) return null;
        var area = view.ImageRectangle(new Rectangle(0, 0, image.Width, image.Height));
        if (area.Width == 0 || area.Height == 0 || (!clamp &&
            (screen.X < area.Left || screen.X > area.Right || screen.Y < area.Top || screen.Y > area.Bottom))) return null;
        return new Point(Math.Clamp((int)Math.Round((screen.X - (double)area.X) * image.Width / area.Width), 0, image.Width),
            Math.Clamp((int)Math.Round((screen.Y - (double)area.Y) * image.Height / area.Height), 0, image.Height));
    }

    /// <summary>將拖曳的兩點正規化成與 Python 相同的半開檢區。</summary>
    protected static Rectangle DragRectangle(Point first, Point last) => Rectangle.FromLTRB(
        Math.Min(first.X, last.X), Math.Min(first.Y, last.Y), Math.Max(first.X, last.X), Math.Max(first.Y, last.Y));
}
