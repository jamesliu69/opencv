using System.Drawing.Drawing2D;

namespace VisionWorkbench;

/// <summary>讓主視窗識別仍在使用影像或寫入輸出的分頁。</summary>
internal interface IWorkbenchActivity
{
    /// <summary>表示分頁有尚未完成的背景工作。</summary>
    bool IsBusy { get; }
}

internal sealed class ImageView : Control
{
    /// <summary>保存由預覽自己持有的影像副本。</summary>
    private Bitmap? image;

    /// <summary>向繪圖呼叫端提供借用中的預覽影像。</summary>
    internal Bitmap? CurrentImage => image;

    /// <summary>開啟雙緩衝，避免縮放與拖曳時反覆清屏。</summary>
    internal ImageView()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(34, 40, 50);
        ForeColor = Color.WhiteSmoke;
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
    }

    /// <summary>替換預覽並釋放上一張影像，呼叫端可立即釋放來源。</summary>
    internal void SetImage(Bitmap? source)
    {
        var replacement = source is null ? null : (Bitmap)source.Clone();
        image?.Dispose();
        image = replacement;
        Invalidate();
    }

    /// <summary>把畫面位置換算成來源像素座標。拖曳出界時可選擇貼齊邊界。</summary>
    internal Point? ImagePoint(Point controlPoint, bool clamp = false)
    {
        if (image is null)
        {
            return null;
        }

        Rectangle area = Viewport();
        if (area.IsEmpty || (!clamp && !area.Contains(controlPoint)))
        {
            return null;
        }

        int x = Math.Clamp(controlPoint.X, area.Left, area.Right - 1);
        int y = Math.Clamp(controlPoint.Y, area.Top, area.Bottom - 1);
        int column = controlPoint.X >= area.Right ? image.Width - 1 : (int)(((long)x - area.Left) * image.Width / area.Width);
        int row = controlPoint.Y >= area.Bottom ? image.Height - 1 : (int)(((long)y - area.Top) * image.Height / area.Height);
        return new Point(column, row);
    }

    /// <summary>將裁切或檢區拖曳位置換算成半開矩形的邊界，允許終點等於影像寬高。</summary>
    internal Point? ImageBoundaryPoint(Point controlPoint, bool clamp = false)
    {
        if (image is null)
        {
            return null;
        }

        Rectangle area = Viewport();
        if (area.IsEmpty || (!clamp && !area.Contains(controlPoint)))
        {
            return null;
        }

        int x = Math.Clamp(controlPoint.X, area.Left, area.Right);
        int y = Math.Clamp(controlPoint.Y, area.Top, area.Bottom);
        return new Point(
            (int)Math.Round(((long)x - area.Left) * ((double)image.Width / area.Width)),
            (int)Math.Round(((long)y - area.Top) * ((double)image.Height / area.Height)));
    }

    /// <summary>把來源的半開像素矩形換算成畫面上對應的位置與尺寸。</summary>
    internal Rectangle ImageRectangle(Rectangle pixels)
    {
        if (image is null)
        {
            return Rectangle.Empty;
        }

        Rectangle area = Viewport();
        int left = area.X + (int)Math.Round(pixels.Left * ((double)area.Width / image.Width));
        int top = area.Y + (int)Math.Round(pixels.Top * ((double)area.Height / image.Height));
        int right = area.X + (int)Math.Round(pixels.Right * ((double)area.Width / image.Width));
        int bottom = area.Y + (int)Math.Round(pixels.Bottom * ((double)area.Height / image.Height));
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    /// <summary>維持來源比例，置中繪製影像並在預覽上觸發疊圖事件。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        if (image is not null)
        {
            Rectangle view = Viewport();
            if (!view.IsEmpty)
            {
                e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
                e.Graphics.DrawImage(image, view, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
            }
        }
        else
        {
            TextRenderer.DrawText(e.Graphics, "尚無影像", Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        base.OnPaint(e);
    }

    /// <summary>關閉預覽時釋放由控制項持有的影像。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            image?.Dispose();
            image = null;
        }

        base.Dispose(disposing);
    }

    /// <summary>計算影像在畫面內實際佔用的矩形。</summary>
    private Rectangle Viewport()
    {
        if (image is null || ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return Rectangle.Empty;
        }

        double scale = Math.Min((double)ClientSize.Width / image.Width, (double)ClientSize.Height / image.Height);
        var size = new Size(Math.Max(1, (int)Math.Round(image.Width * scale)),
            Math.Max(1, (int)Math.Round(image.Height * scale)));
        return new Rectangle((ClientSize.Width - size.Width) / 2, (ClientSize.Height - size.Height) / 2,
            size.Width, size.Height);
    }
}

internal static class Ui
{
    /// <summary>限制選圖視窗為工作台支援的 PNG 和 JPEG。</summary>
    internal const string ImageFilter = "支援的影像 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg";

    /// <summary>以標準選檔視窗取得一張現有影像。</summary>
    internal static string? PickImage(IWin32Window? owner = null) => ChooseFile(ImageFilter, owner);

    /// <summary>以標準選檔視窗取得既有檔案的完整路徑。</summary>
    internal static string? ChooseFile(string filter, IWin32Window? owner = null)
    {
        using var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true, RestoreDirectory = true };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    /// <summary>以標準選目錄視窗取得批次輸入目錄。</summary>
    internal static string? PickFolder(IWin32Window? owner = null)
    {
        using var dialog = new FolderBrowserDialog { ShowNewFolderButton = false };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    /// <summary>取得輸出路徑，由視窗詢問是否覆寫同名輸出。</summary>
    internal static string? SaveFile(string filter, string name, IWin32Window? owner = null)
    {
        using var dialog = new SaveFileDialog { Filter = filter, FileName = name, AddExtension = true, RestoreDirectory = true };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }
}
