using System.Globalization;
using System.Text;

namespace VisionPro
{
    /// <summary>展示 caller 選定之原始／處理後影像的 DN 分布；不使用顯示 bitmap 計算。</summary>
    internal sealed partial class HistogramDialog : Form
    {
        private readonly VisionImage     _image;
        private readonly Roi             _region;
        private          ImageHistogram? _histogram;

        internal HistogramDialog(VisionImage image, Roi? roi = null)
        {
            ArgumentNullException.ThrowIfNull(image);
            _region = roi ?? new Roi(0, 0, image.Width, image.Height);

            if(!_region.Fits(image.Width, image.Height))
            {
                throw new ArgumentException("Histogram ROI 超出影像。", nameof(roi));
            }
            _image = NativePixelAccess.Retain(image);

            try
            {
                InitializeComponent();
                _channel.Items.Add(image.Channels == 1 ? "Mono / 通道 DN" : "Gray (BT.601 DN)");

                if(image.Channels == 3)
                {
                    _channel.Items.AddRange("Blue DN", "Green DN", "Red DN");
                }

                for(int bins = 1; bins <= 1 << image.BitDepth; bins *= 2)
                    _bins.Items.Add(bins);
                _channel.SelectedIndex        =  0;
                _bins.SelectedItem            =  256;
                _context.Text                 =  $"{image.Width} × {image.Height} px / {image.BitDepth}-bit / " + $"{(image.Channels == 1 ? "Mono／已提取通道" : "BGR")} ｜ ROI ({_region.X}, {_region.Y}, {_region.Width}, {_region.Height})";
                _channel.SelectedIndexChanged += (_, _) => RefreshHistogram();
                _bins.SelectedIndexChanged    += (_, _) => RefreshHistogram();
                _chart.Paint                  += (_, e) => DrawChart(e.Graphics, _chart.ClientRectangle);
                _export.Click                 += (_, _) => Export();
                _close.Click                  += (_, _) => Close();
                RefreshHistogram();
            }
            catch
            {
                _image.Dispose();
                throw;
            }
        }

        private void RefreshHistogram()
        {
            _histogram      = null;
            _export.Enabled = false;
            _chart.Invalidate();

            try
            {
                if(_channel.SelectedIndex < 0 || _bins.SelectedItem is not int bins)
                {
                    return;
                }
                var histogram = NativePreprocessing.Histogram(_image, _region, (HistogramChannel)_channel.SelectedIndex, bins);
                _histogram = histogram;
                long max = histogram.Counts.Max();
                _summary.Text   = $"像素總數：{histogram.PixelCount:N0} ｜ 分箱：{bins:N0} ｜ 每箱 {histogram.BinWidthDn} DN ｜ 最大箱計數：{max:N0}";
                _export.Enabled = true;
                _chart.Invalidate();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                _summary.Text = "Histogram 計算失敗：" + error.Message;
            }
        }

        private void DrawChart(Graphics graphics, Rectangle bounds)
        {
            graphics.Clear(SystemColors.Window);

            if(_histogram is not { } h || bounds.Width < 100 || bounds.Height < 80)
            {
                return;
            }
            var  plot = new Rectangle(82, 12, bounds.Width - 100, bounds.Height - 54);
            long max  = h.Counts.Max();

            if(max <= 0)
            {
                return;
            }
            using var grid       = new Pen(SystemColors.ControlLight);
            using var axis       = new Pen(SystemColors.ControlDarkDark);
            using var foreground = new SolidBrush(SystemColors.WindowText);

            using var bars = new SolidBrush(h.Channel switch
                                            {
                                                HistogramChannel.Blue  => Color.RoyalBlue,
                                                HistogramChannel.Green => Color.SeaGreen,
                                                HistogramChannel.Red   => Color.Firebrick,
                                                var _                  => Color.SlateGray,
                                            });
            using var format = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };

            for(int i = 0; i <= 4; i++)
            {
                float y = plot.Bottom - i * plot.Height / 4f;
                graphics.DrawLine(grid, plot.Left, y, plot.Right, y);
                graphics.DrawString((max * i / 4.0).ToString("N0", CultureInfo.InvariantCulture), Font, foreground, new RectangleF(0, y - 10, plot.Left - 4, 20), format);
            }
            int columns = Math.Min(plot.Width, h.Counts.Length);

            // 分箱數超過螢幕像素時，每個顯示欄取該範圍的最大單箱 count。
            // 原始 histogram 計數不合併，CSV 保留所有 bins。
            for(int x = 0; x < columns; x++)
            {
                int  start = (int)((long)x       * h.Counts.Length / columns);
                int  end   = (int)((long)(x + 1) * h.Counts.Length / columns);
                long peak  = 0;

                for(int bin = start; bin < end; bin++)
                    peak = Math.Max(peak, h.Counts[bin]);

                if(peak == 0)
                {
                    continue;
                }
                float left   = plot.Left + (float)x       * plot.Width / columns;
                float right  = plot.Left + (float)(x + 1) * plot.Width / columns;
                float height = Math.Max(1,                                           plot.Height * (float)((double)peak / max));
                graphics.FillRectangle(bars, left, plot.Bottom - height, Math.Max(1, right - left), height);
            }
            graphics.DrawLine(axis, plot.Left, plot.Top,    plot.Left,  plot.Bottom);
            graphics.DrawLine(axis, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
            graphics.DrawString("0 DN", Font, foreground, plot.Left, plot.Bottom                                                 + 5);
            string endText = ((1 << h.BitDepth)                                      - 1).ToString(CultureInfo.InvariantCulture) + " DN";
            graphics.DrawString(endText, Font, foreground, new RectangleF(plot.Right - 100, plot.Bottom + 5, 100, 20), format);
        }

        private void Export()
        {
            if(_histogram is not { } histogram)
            {
                return;
            }
            using var picker = new SaveFileDialog { Filter = "CSV 檔案|*.csv", FileName = "histogram.csv", OverwritePrompt = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                ExportCsv(histogram, picker.FileName);
                _summary.Text += " ｜ CSV 已匯出";
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                _summary.Text = "Histogram CSV 匯出失敗：" + error.Message;
            }
        }

        internal static void ExportCsv(ImageHistogram histogram, string path)
        {
            ArgumentNullException.ThrowIfNull(histogram);

            if(histogram.BitDepth is not (8 or 16) || !Enum.IsDefined(histogram.Channel) || histogram.Counts is not { Length: > 0 } || histogram.Counts.Length > 1 << histogram.BitDepth || (histogram.Counts.Length & (histogram.Counts.Length - 1)) != 0 || histogram.PixelCount <= 0 || histogram.Counts.Any(c => c < 0 || c > histogram.PixelCount) || histogram.Counts.Sum() != histogram.PixelCount)
            {
                throw new InvalidDataException("Histogram CSV 資料無效。");
            }
            string full = Path.GetFullPath(path);
            string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                using(var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using(var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true))
                    {
                        writer.WriteLine("Channel,BitDepth,Bin,LowerInclusiveDN,UpperExclusiveDN,Count,PixelCount");

                        for(int i = 0; i < histogram.Counts.Length; i++)
                            writer.WriteLine(FormattableString.Invariant($"{histogram.Channel},{histogram.BitDepth},{i},{i * histogram.BinWidthDn},{(i + 1) * histogram.BinWidthDn},{histogram.Counts[i]},{histogram.PixelCount}"));
                    }
                    stream.Flush(true);
                }
                File.Move(temp, full, overwrite: true);
            }
            finally
            {
                if(File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
    }
}
